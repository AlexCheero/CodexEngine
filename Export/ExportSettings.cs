using System.Text.Json;
using System.Text.Json.Serialization;
using CodexEngine.Import;

namespace CodexEngine.Export;

/// <summary>What happens to the scenes among the content.</summary>
public enum SceneExport
{
    /// <summary>The scenes' source files stay out, and each one's stock bake (<c>Baked/Scenes/&lt;scene&gt;</c>) must be there.</summary>
    Baked,
    /// <summary>The source files stay out. The game bakes its own way, so name what that makes under <c>Required</c>.</summary>
    Own,
    /// <summary>They go along: the game reads them.</summary>
    Source,
}

/// <summary>How the game comes by the Visual C++ runtime its native libraries need.</summary>
public enum VcRuntimeExport
{
    /// <summary>It is named among the requirements: the player, or the store's installer, installs Microsoft's package.</summary>
    Require,
    /// <summary>Its libraries are copied beside the program, out of an installed Visual Studio's folder of files that may be given away.</summary>
    AppLocal,
}

/// <summary>The part <c>Export</c> of codex.project.json. Paths are from the project's folder unless said otherwise.</summary>
public sealed class ExportSettings
{
    /// <summary>The project of the game's program. None: <c>Build</c>.</summary>
    public string Project { get; set; }
    /// <summary>The folder the game is put in; what an export left there is replaced. None: <c>Export/&lt;Executable&gt;</c>.</summary>
    public string Out { get; set; }
    public string Configuration { get; set; } = "Release";

    /// <summary>What Windows shows of the program. None: <c>Name</c>.</summary>
    public string Product { get; set; }
    /// <summary>None: the one in the program's project.</summary>
    public string Version { get; set; }
    public string Company { get; set; }
    public string Copyright { get; set; }
    public string Description { get; set; }
    /// <summary>The program's file name without ending. None: its assembly's.</summary>
    public string Executable { get; set; }
    /// <summary>The folder, in <see cref="Out"/>, that holds everything but the program and what a player reads. Empty: all of it lies beside the program.</summary>
    public string Folder { get; set; } = "Game";
    /// <summary>
    /// A command that signs a file, with <c>{file}</c> in it: run for the program and each library that has no signature yet. None: nothing is signed,
    /// and Windows warns players of an unknown maker. Secrets belong into environment variables, not here.
    /// </summary>
    public string Sign { get; set; }
    /// <summary>A .png (square, best 256 or larger) or an .ico. None: the project's own.</summary>
    public string Icon { get; set; }
    /// <summary>The program keeps its console window.</summary>
    public bool Console { get; set; }
    /// <summary>The debug symbols are kept, in a folder of their own beside the game's (<c>&lt;Out&gt;-symbols</c>), never in it.</summary>
    public bool Symbols { get; set; }
    public bool Zip { get; set; }

    /// <summary>The content is copied by the rules below. False: the game's own publish puts it there, and only <see cref="Exclude"/> and <see cref="Required"/> are applied.</summary>
    public bool CopyContent { get; set; } = true;
    /// <summary>Where the content goes, from <see cref="Folder"/>.</summary>
    public string ContentFolder { get; set; } = "Content";
    /// <summary>Content files that go along, as patterns from the content folder (<see cref="FilePatterns"/>).</summary>
    public string[] Include { get; set; } = ["**"];
    /// <summary>Content files that stay out, besides those of <see cref="ToolFiles"/>.</summary>
    public string[] Exclude { get; set; } = [];
    /// <summary>Also takes the files of tools (<see cref="ToolFiles"/>) along.</summary>
    public bool KeepToolFiles { get; set; }
    /// <summary>None: <c>Own</c> for a project with a <c>Bake</c> of its own, else <c>Baked</c>.</summary>
    public SceneExport? Scenes { get; set; }
    /// <summary>Patterns of which each must match a content file that goes along: what bakes and tools make.</summary>
    public string[] Required { get; set; } = [];
    /// <summary>Patterns, from <see cref="Folder"/>, of files the publish made that are not for players.</summary>
    public string[] Remove { get; set; } = [];

    /// <summary>Licence files of what the game itself brings, or patterns of them.</summary>
    public string[] Notices { get; set; } = [];
    public VcRuntimeExport VcRuntime { get; set; }
    /// <summary>For <see cref="VcRuntimeExport.AppLocal"/>: the folder with its libraries (<c>...\VC\Redist\MSVC\&lt;version&gt;\x64\Microsoft.VC143.CRT</c>). None: looked for.</summary>
    public string VcRuntimeFolder { get; set; }
    /// <summary>Commands run in the project's folder before anything else: the game's bakes.</summary>
    public string[] Before { get; set; } = [];
    /// <summary>More MSBuild properties for the publish.</summary>
    public Dictionary<string, string> Properties { get; set; } = new();

    /// <summary>What tools leave among content and no game reads.</summary>
    public static readonly string[] ToolFiles =
    [
        "*.psd", "*.psb", "*.xcf", "*.kra", "*.aseprite", "*.blend", "*.blend1", "*.fbx", "*.max", "*.ma", "*.mb", "*.spp", "*.sbs", "*.import.json", "import.json",
        "*.bak", "*.tmp", "*.orig", "*~", ".*", ".*/**", "**/.*/**", "Thumbs.db", "desktop.ini", "*.slang", "*.py", "*.pdb",
    ];

    sealed class FileJson
    {
        public string Build { get; set; }
        public string Bake { get; set; }
        public string Scenes { get; set; } = "Content/Scenes";
        public ExportSettings Export { get; set; }
    }

    static readonly JsonSerializerOptions Json = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    /// <summary>The scenes' folder, full path.</summary>
    [JsonIgnore] public string ScenesFolder { get; private set; }

    /// <summary>Reads a project's settings, with what is left out filled in from the rest of its file.</summary>
    public static ExportSettings Load(ImportProject project)
    {
        string path = Path.Combine(project.Root, ImportProject.FileName), text = File.ReadAllText(path);
        FileJson file;
        try
        {
            file = JsonSerializer.Deserialize<FileJson>(text, Json);
            Unknown(text);
        }
        catch (JsonException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
        var its = file.Export ?? new();
        its.Project ??= file.Build;
        its.Product ??= project.Name;
        its.Scenes ??= file.Bake != null ? SceneExport.Own : SceneExport.Baked;
        its.ScenesFolder = Path.GetFullPath(Path.Combine(project.Root, file.Scenes));
        return its;
    }

    /// <summary>A misspelt key would do nothing, and be found out by a player.</summary>
    static void Unknown(string text)
    {
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (!document.RootElement.TryGetProperty("Export", out var export) || export.ValueKind != JsonValueKind.Object) return;
        foreach (var key in export.EnumerateObject())
            if (typeof(ExportSettings).GetProperty(key.Name) is not { CanWrite: true } known || known.IsDefined(typeof(JsonIgnoreAttribute), false)) throw new InvalidDataException($"\"Export\" has no \"{key.Name}\"");
    }
}
