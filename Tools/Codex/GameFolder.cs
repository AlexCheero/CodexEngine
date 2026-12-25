using System.Security;
using System.Text.Json;
using System.Xml.Linq;

namespace CodexEngine.Tools;

/// <summary>A game on this PC: its folder and what its codex.project.json says (Docs/GameLayout.md).</summary>
public sealed class GameFolder
{
    public const string FileName = "codex.project.json", LocalName = "codex.local.props", EngineName = "Engine";

    sealed class FileJson
    {
        public sealed class ExportJson { public string Project { get; set; } }
        public string Name { get; set; }
        public string Build { get; set; }
        public string BuildEditor { get; set; }
        public string Content { get; set; } = "Content";
        public string Prefabs { get; set; } = "Content/Prefabs";
        public string Scenes { get; set; } = "Content/Scenes";
        public string Particles { get; set; } = "Content/Particles";
        public string[] Sources { get; set; } = [];
        public string ImportManifest { get; set; } = ".codex/import/manifest.json";
        public string Bake { get; set; }
        public string Play { get; set; }
        public string Rebuild { get; set; }
        public ExportJson Export { get; set; }
    }

    readonly FileJson file;
    public string Root { get; }
    public string Name => file.Name ?? Path.GetFileName(Root);
    /// <summary>The simulation's project, from the game's folder.</summary>
    public string Build => file.Build;
    public string BuildEditor => file.BuildEditor;
    /// <summary>The project of the program, which brings the simulation with it.</summary>
    public string Program => file.Export?.Project ?? file.Build;
    public bool Exports => file.Export?.Project != null;
    public string Content => file.Content;
    public string Prefabs => file.Prefabs;
    public string Scenes => file.Scenes;
    public string Particles => file.Particles;
    public string[] Sources => file.Sources ?? [];
    public string ImportManifest => file.ImportManifest;
    public string Bake => file.Bake;
    public string Play => file.Play;
    public string Rebuild => file.Rebuild;
    /// <summary>The folders of content and source art: what an artist changes. From the game's folder, with slashes.</summary>
    public string[] ArtFolders => [.. Sources.Append(Content).Select(f => f.Replace('\\', '/').Trim('/')).Distinct(StringComparer.OrdinalIgnoreCase)];
    /// <summary>The engine the game pins: its submodule.</summary>
    public string OwnEngine => Path.Combine(Root, EngineName);

    GameFolder(string root, FileJson file) { Root = root; this.file = file; }

    /// <param name="path">The game's folder.</param>
    public static GameFolder Load(string path)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), name = Path.Combine(root, FileName);
        if (!File.Exists(name)) throw new InvalidDataException($"{root} has no {FileName}, so it is no game codex knows (Docs/GameLayout.md)");
        try
        {
            return new(root, JsonSerializer.Deserialize<FileJson>(File.ReadAllText(name), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                ?? throw new InvalidDataException($"{name} is empty"));
        }
        catch (JsonException e) { throw new InvalidDataException($"{name}: {e.Message}", e); }
    }

    /// <summary>The game a folder lies in, or null.</summary>
    public static string Above(string folder)
    {
        for (var at = new DirectoryInfo(folder); at != null; at = at.Parent) if (File.Exists(Path.Combine(at.FullName, FileName))) return at.FullName;
        return null;
    }

    string LocalFile => Path.Combine(Root, LocalName);

    /// <summary>The engine checkout the game is linked to, or null: it builds with its own.</summary>
    public string Linked
    {
        get
        {
            if (!File.Exists(LocalFile)) return null;
            try { return XDocument.Load(LocalFile).Descendants("CodexEngineRoot").FirstOrDefault()?.Value is { Length: > 0 } root ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(Uri.UnescapeDataString(root))) : null; }
            catch (System.Xml.XmlException e) { throw new InvalidDataException($"{LocalFile}: {e.Message}", e); }
        }
    }

    /// <summary>From now on the game builds with that checkout. Only this PC knows: the file is not committed.</summary>
    public void Link(string engine)
    {
        // (what means something to MSBuild is written as its escapes; a condition, so that a build told otherwise is)
        string root = engine.Replace('\\', '/').TrimEnd('/') + "/";
        foreach (char c in "%$@;*?'()") root = root.Replace(c.ToString(), "%" + ((int)c).ToString("X2"));
        Shell.Write(LocalFile, $"""
            <Project>
              <!-- Written by "codex link": this PC builds the game with another engine checkout than the one it pins. "codex unlink" takes it away. -->
              <PropertyGroup>
                <CodexEngineRoot Condition="'$(CodexEngineRoot)' == ''">{SecurityElement.Escape(root)}</CodexEngineRoot>
              </PropertyGroup>
            </Project>

            """);
        LocalSolution.Write(this, engine);
    }

    public void Unlink()
    {
        File.Delete(LocalFile);
        LocalSolution.Delete(this);
    }

    /// <summary>The commit of the engine the game's last commit pins, or null when it has none.</summary>
    public string Pin => Shell.TryGit(Root, "rev-parse", "--verify", "--quiet", "HEAD:" + EngineName) is { Good: true } r ? r.Output.Trim() : null;
}
