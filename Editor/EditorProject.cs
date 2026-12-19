using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Editor;

/// <summary>
/// The project being edited, from its codex.project.json: where its prefabs and content are and which assemblies hold its
/// components. All the editor knows about a game.
/// </summary>
public sealed class EditorProject
{
    public const string FileName = "codex.project.json";

    sealed class FileJson
    {
        public string Name { get; set; }
        /// <summary>The built assemblies with component types.</summary>
        public string[] Assemblies { get; set; } = [];
        /// <summary>The project Tools/EditProject.ps1 builds first, so those assemblies are there and current.</summary>
        public string Build { get; set; }
        public string Prefabs { get; set; } = "Content/Prefabs";
        public string Content { get; set; } = "Content";
        /// <summary>The folder of its particle effects.</summary>
        public string Particles { get; set; } = "Content/Particles";
        /// <summary>Folders with textures, besides a Textures folder next to a mesh's own.</summary>
        public string[] Textures { get; set; } = [];
    }

    public readonly string Root, Name, Content, Particles;
    public readonly string[] Textures;
    public readonly ComponentCatalog Components;
    /// <summary>The game's own assemblies, as the file lists them.</summary>
    public readonly Assembly[] Assemblies;
    readonly string[] assemblyFolders;
    public readonly PrefabLibrary Prefabs;

    public EditorProject(string path)
    {
        path = Path.GetFullPath(path);
        if (Directory.Exists(path)) path = Path.Combine(path, FileName);
        if (!File.Exists(path)) throw new FileNotFoundException($"No {path}");
        Root = Path.GetDirectoryName(path);
        var file = JsonSerializer.Deserialize<FileJson>(File.ReadAllText(path), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        Name = file.Name ?? Path.GetFileName(Root);
        Content = Path.Combine(Root, file.Content);
        Particles = Path.Combine(Root, file.Particles);
        Textures = file.Textures.Select(t => Path.Combine(Root, t)).ToArray();

        // Read from memory, so the game can be built again while the editor is open.
        var folders = assemblyFolders = file.Assemblies.Select(a => Path.GetDirectoryName(Path.Combine(Root, a))).Distinct().ToArray();
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            foreach (var folder in folders)
            {
                var dll = Path.Combine(folder, name.Name + ".dll");
                if (File.Exists(dll)) return Load(dll);
            }
            return null;
        };
        Assemblies = file.Assemblies.Select(a =>
        {
            var dll = Path.Combine(Root, a);
            return File.Exists(dll) ? Load(dll) : throw new FileNotFoundException($"No {dll}: build the game first");
        }).ToArray();
        Components = new ComponentCatalog(Assemblies);
        Prefabs = new PrefabLibrary(Path.Combine(Root, file.Prefabs), Components);
    }

    static Assembly Load(string dll) => AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(File.ReadAllBytes(dll)));

    /// <summary>The symbols built with an assembly, or null. Those read from memory have no place of their own: the game's folders.</summary>
    public string SymbolsOf(Assembly assembly)
    {
        string[] folders = assembly.Location.Length > 0 ? [Path.GetDirectoryName(assembly.Location)] : assemblyFolders;
        return folders.Select(f => Path.Combine(f, assembly.GetName().Name + ".pdb")).FirstOrDefault(File.Exists);
    }

    /// <summary>Where changes not saved when the editor closed wait for its next start.</summary>
    public string Unsaved => Path.Combine(Root, ".codex", "unsaved");

    /// <summary>Where particle effects not saved when the editor closed wait for its next start.</summary>
    public string UnsavedParticles => Path.Combine(Root, ".codex", "unsaved-particles");

    /// <summary>Where the files of prefabs deleted in the editor go.</summary>
    public string Deleted => Path.Combine(Root, ".codex", "deleted");

    /// <summary>The content files of an ending, as components name them.</summary>
    public string[] Assets(string extension)
    {
        if (assets.TryGetValue(extension, out var known)) return known;
        var found = Directory.Exists(Content) ? Directory.GetFiles(Content, "*" + extension, SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Content, f).Replace('\\', '/')).ToArray() : [];
        Array.Sort(found, StringComparer.OrdinalIgnoreCase);
        return assets[extension] = found;
    }
    readonly Dictionary<string, string[]> assets = new();
}
