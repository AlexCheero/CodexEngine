using System.Text.Json;

namespace CodexEngine.Tools;

/// <summary>
/// The games of this PC and the engine checkout they share: <c>codex.workspace.json</c>, in a folder above both. It belongs to the PC and to no
/// repository, so the engine names no game.
/// </summary>
public sealed class Workspace
{
    public const string FileName = "codex.workspace.json";

    sealed class FileJson
    {
        /// <summary>The checkout that is worked in.</summary>
        public string Engine { get; set; }
        public List<string> Games { get; set; } = [];
        /// <summary>Where "codex publish" puts what artists get: a folder they see too.</summary>
        public string Bundles { get; set; }
    }

    readonly FileJson file;
    readonly string path;

    Workspace(string path, FileJson file) { this.path = path; this.file = file; }

    public string Root => Path.GetDirectoryName(path);
    /// <summary>The shared checkout's full path.</summary>
    public string Engine => Full(file.Engine);
    public IReadOnlyList<string> Games => file.Games.Select(Full).ToArray();
    public string Bundles => file.Bundles == null ? null : Full(file.Bundles);

    string Full(string from) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Root, from)));

    /// <summary>The first above one of the folders, or null.</summary>
    public static Workspace Find(params string[] folders)
    {
        foreach (string folder in folders)
            for (var at = new DirectoryInfo(folder); at != null; at = at.Parent)
                if (Path.Combine(at.FullName, FileName) is var path && File.Exists(path)) return Load(path);
        return null;
    }

    static Workspace Load(string path)
    {
        try
        {
            var file = JsonSerializer.Deserialize<FileJson>(File.ReadAllText(path), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (file?.Engine == null) throw new InvalidDataException($"{path} names no \"Engine\"");
            file.Games ??= [];
            return new(path, file);
        }
        catch (JsonException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    /// <summary>A new one beside an engine checkout. It is written when a game is added.</summary>
    public static Workspace Beside(string engine) => new(Path.Combine(Path.GetDirectoryName(engine), FileName), new() { Engine = Path.GetFileName(engine) });

    public void Add(string game)
    {
        game = GameFolder.Load(game).Root;
        if (Games.Any(g => Same(g, game))) return;
        file.Games.Add(Path.GetRelativePath(Root, game).Replace('\\', '/'));
        Save();
    }

    /// <summary>Takes it off the list; its folder stays.</summary>
    public bool Remove(string game)
    {
        game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(game));
        if (file.Games.RemoveAll(g => Same(Full(g), game)) == 0) return false;
        Save();
        return true;
    }

    /// <summary>A game by its folder, its folder's name or its own.</summary>
    public string Named(string name)
    {
        if (Directory.Exists(name) && File.Exists(Path.Combine(name, GameFolder.FileName))) return Path.GetFullPath(name);
        return Games.FirstOrDefault(g => Path.GetFileName(g).Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? Games.FirstOrDefault(g => File.Exists(Path.Combine(g, GameFolder.FileName)) && GameFolder.Load(g).Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The engine checkout a folder lies in, or null.</summary>
    public static string EngineAbove(string folder)
    {
        for (var at = new DirectoryInfo(folder); at != null; at = at.Parent) if (File.Exists(Path.Combine(at.FullName, "CodexEngine.sln"))) return at.FullName;
        return null;
    }

    /// <summary>Both paths name one folder.</summary>
    public static bool Same(string a, string b) => a.Equals(b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    void Save() => Shell.Write(path, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }) + "\n");
}
