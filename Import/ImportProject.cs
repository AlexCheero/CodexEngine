using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace CodexEngine.Import;

/// <summary>What importing needs of a project, from its codex.project.json: the keys <c>Content</c>, <c>Prefabs</c> and <c>Assemblies</c> the editor has too, and those below.</summary>
public sealed class ImportProject
{
    public const string FileName = "codex.project.json";

    sealed class FileJson
    {
        public string Name { get; set; }
        public string Content { get; set; } = "Content";
        public string Prefabs { get; set; } = "Content/Prefabs";
        /// <summary>The folders of source art. None: the project imports nothing.</summary>
        public string[] Sources { get; set; } = [];
        /// <summary>Where the textures of models go, in the content folder: one folder, since surfaces name them without one.</summary>
        public string ImportTextures { get; set; } = "Textures";
        /// <summary>Built assemblies with importers of the game's own, besides those in <see cref="Assemblies"/>.</summary>
        public string[] Importers { get; set; } = [];
        public string[] Assemblies { get; set; } = [];
        /// <summary>Assemblies that extend the editor: importers in them are found too.</summary>
        public string[] EditorAssemblies { get; set; } = [];
        /// <summary>The record of what was imported from what. Name a file that is committed when the imported content is too.</summary>
        public string ImportManifest { get; set; } = ".codex/import/manifest.json";
        /// <summary>Blender's program, for FBX and .blend; the variable CODEX_BLENDER comes before it, PATH after it.</summary>
        public string Blender { get; set; }
    }

    public string Name { get; init; }
    public string Root { get; init; }
    public string Content { get; init; }
    public string Prefabs { get; init; }
    public string[] Sources { get; init; } = [];
    /// <summary>From the content folder.</summary>
    public string TextureFolder { get; init; } = "Textures";
    public string Manifest { get; init; }
    public string Blender { get; init; }
    /// <summary>The project's own assemblies as its file names them.</summary>
    public string[] AssemblyFiles { get; init; } = [];
    /// <summary>What a run keeps for the next one, none of it needed: hashes, converted files.</summary>
    public string State => Path.Combine(Root, ".codex", "import");

    /// <param name="path">The folder or its codex.project.json.</param>
    public static ImportProject Load(string path)
    {
        path = Path.GetFullPath(path);
        if (Directory.Exists(path)) path = Path.Combine(path, FileName);
        if (!File.Exists(path)) throw new FileNotFoundException($"No {path}");
        FileJson file;
        try { file = JsonSerializer.Deserialize<FileJson>(File.ReadAllText(path), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
        string root = Path.GetDirectoryName(path);
        return new()
        {
            Root = root, Name = file.Name ?? Path.GetFileName(root), Content = Path.GetFullPath(Path.Combine(root, file.Content)), Prefabs = Path.GetFullPath(Path.Combine(root, file.Prefabs)),
            Sources = file.Sources.Select(s => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, s)))).ToArray(),
            TextureFolder = file.ImportTextures.Replace('\\', '/').Trim('/'), Manifest = Path.GetFullPath(Path.Combine(root, file.ImportManifest)),
            Blender = file.Blender, AssemblyFiles = file.Importers.Concat(file.Assemblies).Concat(file.EditorAssemblies).Distinct().Select(a => Path.GetFullPath(Path.Combine(root, a))).ToArray(),
        };
    }

    /// <summary>The first folder with a project's file, from this one up, or null.</summary>
    public static string Above(string folder)
    {
        for (var at = new DirectoryInfo(folder); at != null; at = at.Parent) if (File.Exists(Path.Combine(at.FullName, FileName))) return at.FullName;
        return null;
    }

    /// <summary>
    /// The project's assemblies, read from memory so that they can be built meanwhile. One not built yet is left out and named to
    /// <paramref name="missing"/>: content is often imported before the game is built.
    /// </summary>
    public List<Assembly> LoadAssemblies(Action<string> missing)
    {
        var folders = AssemblyFiles.Select(Path.GetDirectoryName).Distinct().ToArray();
        AssemblyLoadContext.Default.Resolving += (_, name) => folders.Select(f => Path.Combine(f, name.Name + ".dll")).FirstOrDefault(File.Exists) is { } dll ? Read(dll) : null;
        var loaded = new List<Assembly>();
        foreach (string dll in AssemblyFiles) if (File.Exists(dll)) loaded.Add(Read(dll)); else missing(dll);
        return loaded;
        // (one read already, by the editor, say, cannot be read a second time)
        static Assembly Read(string dll) => AssemblyLoadContext.Default.Assemblies.FirstOrDefault(a => a.GetName().Name == Path.GetFileNameWithoutExtension(dll)) ?? AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(File.ReadAllBytes(dll)));
    }

    /// <summary>A file as the manifest and messages name it: from the project's folder, with slashes.</summary>
    public string KeyOf(string path) => Path.GetRelativePath(Root, path).Replace('\\', '/');
    public string PathOf(string key) => Path.GetFullPath(Path.Combine(Root, key));
    /// <summary>The source folder a file is under, or null.</summary>
    public string SourceRootOf(string path) => Sources.FirstOrDefault(s => path.StartsWith(s + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
}
