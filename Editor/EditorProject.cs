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
        /// <summary>The built assemblies with extensions of the editor (Docs/Editor.md, "Extensions"). None of them goes into the game.</summary>
        public string[] EditorAssemblies { get; set; } = [];
        /// <summary>The project Tools/EditProject.ps1 builds first, so those assemblies are there and current.</summary>
        public string Build { get; set; }
        // (BuildEditor, the project of the EditorAssemblies, is only for that script; Export is read by CodexEngine.Export.ExportSettings)
        public string Prefabs { get; set; } = "Content/Prefabs";
        public string Content { get; set; } = "Content";
        /// <summary>The folder of its scenes, each a folder in it.</summary>
        public string Scenes { get; set; } = "Content/Scenes";
        /// <summary>The folder of its particle effects.</summary>
        public string Particles { get; set; } = "Content/Particles";
        /// <summary>Its Gum project (.gumx). None: the first under the content folder.</summary>
        public string Ui { get; set; }
        /// <summary>The command that bakes a scene, run in the project's folder with {scene} and {at} filled in. None: the stock bake.</summary>
        public string Bake { get; set; }
        /// <summary>The far levels the stock bake makes when its command line names none (--far): the smallest radius in each, in metres.</summary>
        public float[] Far { get; set; }
        /// <summary>The command that starts the game in a scene at a place, the same way.</summary>
        public string Play { get; set; }
        /// <summary>The command that builds what Play starts, for a restart with the state kept (Docs/PlayInEditor.md): with -p:CodexDevLink=true.</summary>
        public string Rebuild { get; set; }
        /// <summary>The command that starts the game so that .NET puts changed code into it while it runs: dotnet watch ... run.</summary>
        public string Watch { get; set; }
        /// <summary>Folders with textures, besides a Textures folder next to a mesh's own.</summary>
        public string[] Textures { get; set; } = [];
        /// <summary>The folder in the content where imports put the textures of models (Docs/AssetImport.md).</summary>
        public string ImportTextures { get; set; } = "Textures";
    }

    public readonly string Root, Name, Content, Particles, Scenes;
    /// <summary>The Gum project of its screens, or null.</summary>
    public readonly string Layouts;
    public readonly string[] Textures;
    readonly string ImportTextures;
    /// <summary>The project's commands, or null (<see cref="ProjectCommand"/>).</summary>
    public readonly string Bake, Play, Rebuild, Watch;
    /// <summary>An artist's copy: its programs came built (Docs/Artists.md), and there is no engine here to build them with. <see cref="Rebuild"/> and <see cref="Watch"/> are null.</summary>
    public readonly bool IsBundle;
    /// <summary>The stock bake's far levels, or null: none (<see cref="Runtime.Scenes.SceneFar.Smallest"/>).</summary>
    public readonly float[] Far;
    public readonly ComponentCatalog Components;
    /// <summary>The game's own assemblies, as the file lists them.</summary>
    public readonly Assembly[] Assemblies;
    /// <summary>The files of the assemblies that extend the editor: full paths, perhaps not there.</summary>
    public readonly string[] EditorAssemblies;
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
        Scenes = Path.Combine(Root, file.Scenes);
        ImportTextures = Path.Combine(Content, file.ImportTextures);
        Far = file.Far is { Length: > 0 } ? file.Far : null;
        IsBundle = File.Exists(Path.Combine(Root, ".codex", "bundle.installed.json"));
        Bake = file.Bake; Play = file.Play; Rebuild = IsBundle ? null : file.Rebuild; Watch = IsBundle ? null : file.Watch;
        Layouts = file.Ui != null ? Path.Combine(Root, file.Ui) : Assets(".gumx").FirstOrDefault() is { } gum ? Path.Combine(Content, gum) : null;
        Textures = file.Textures.Select(t => Path.Combine(Root, t)).ToArray();

        // Read from memory, so the game can be built again while the editor is open.
        EditorAssemblies = file.EditorAssemblies.Select(a => Path.GetFullPath(Path.Combine(Root, a))).ToArray();
        var folders = assemblyFolders = file.Assemblies.Concat(file.EditorAssemblies).Select(a => Path.GetDirectoryName(Path.Combine(Root, a))).Distinct().ToArray();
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
            if (!File.Exists(dll)) throw new FileNotFoundException($"No {dll}: build the game first");
            EngineCheck.Require(dll, Root);
            return Load(dll);
        }).ToArray();
        // (what the check does not see: a member that is gone, or a library of the game's that does not fit)
        try { Components = new ComponentCatalog(Assemblies); }
        catch (Exception e) when (e is TypeLoadException or MissingMemberException) { throw EngineCheck.Mismatch(Root, e.Message, e); }
        Prefabs = new PrefabLibrary(Path.Combine(Root, file.Prefabs), Components);
    }

    /// <summary>Reads an assembly of the project's, or gives the one read already.</summary>
    public static Assembly LoadOnce(string dll) => AssemblyLoadContext.Default.Assemblies.FirstOrDefault(a => a.GetName().Name == Path.GetFileNameWithoutExtension(dll)) ?? Load(dll);

    static Assembly Load(string dll) => AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(File.ReadAllBytes(dll)));

    /// <summary>The symbols built with an assembly, or null. Those read from memory have no place of their own: the game's folders.</summary>
    public string SymbolsOf(Assembly assembly)
    {
        string[] folders = assembly.Location.Length > 0 ? [Path.GetDirectoryName(assembly.Location)] : assemblyFolders;
        return folders.Select(f => Path.Combine(f, assembly.GetName().Name + ".pdb")).FirstOrDefault(File.Exists);
    }

    /// <summary>Where the stock bake writes a scene.</summary>
    public string BakedOf(string scene) => Path.Combine(Content, "Baked", "Scenes", scene.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Where changes not saved when the editor closed wait for its next start.</summary>
    public string Unsaved => Path.Combine(Root, ".codex", "unsaved");

    /// <summary>Where the state of a running game waits for its next build, and where profiles are saved.</summary>
    public string LiveState => Path.Combine(Root, ".codex", "live", "state.bin");
    public string Profiles => Path.Combine(Root, ".codex", "profiles");

    /// <summary>Where scenes not saved when the editor closed wait for its next start.</summary>
    public string UnsavedScenes => Path.Combine(Root, ".codex", "unsaved-scenes");

    /// <summary>Where the editor keeps how something is shown: never part of the game's files.</summary>
    string ViewFile(string name) => Path.Combine(Root, ".codex", "view", name.Replace('/', Path.DirectorySeparatorChar) + ".json");

    /// <summary>What was kept by a name, or a new one; one that cannot be read is no loss.</summary>
    public T KeptView<T>(string name) where T : new()
    {
        try { return File.Exists(ViewFile(name)) ? JsonSerializer.Deserialize<T>(File.ReadAllText(ViewFile(name))) ?? new T() : new T(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new T(); }
    }

    public void KeepView<T>(string name, T value)
    {
        try { PrefabFile.SaveText(ViewFile(name), JsonSerializer.Serialize(value)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("editor: " + e.Message); }
    }

    /// <summary>Where particle effects not saved when the editor closed wait for its next start.</summary>
    public string UnsavedParticles => Path.Combine(Root, ".codex", "unsaved-particles");

    /// <summary>Where notes on clips and state machines not saved when the editor closed wait for its next start.</summary>
    public string UnsavedAnimations => Path.Combine(Root, ".codex", "unsaved-animations");
    /// <summary>Where materials not saved when the editor closed wait for its next start.</summary>
    public string UnsavedMaterials => Path.Combine(Root, ".codex", "unsaved-materials");

    /// <summary>Where shader graphs not saved when the editor closed wait for its next start, and where the sources made of graphs are kept.</summary>
    public string UnsavedGraphs => Path.Combine(Root, ".codex", "unsaved-graphs");
    public string GraphSources => Path.Combine(Root, ".codex", "graphs");

    /// <summary>Where pipelines not saved when the editor closed wait for its next start.</summary>
    public string UnsavedPipelines => Path.Combine(Root, ".codex", "unsaved-pipelines");

    /// <summary>Where timelines not saved when the editor closed wait for its next start.</summary>
    public string UnsavedTimelines => Path.Combine(Root, ".codex", "unsaved-timelines");

    /// <summary>Where screens not saved when the editor closed wait for its next start.</summary>
    public string UnsavedLayouts => Path.Combine(Root, ".codex", "unsaved-ui");

    /// <summary>Where the files of prefabs deleted in the editor go.</summary>
    public string Deleted => Path.Combine(Root, ".codex", "deleted");

    /// <summary>The content files of an ending, as components name them.</summary>
    public string[] Assets(string extension)
    {
        if (assets.TryGetValue(extension, out var known)) return known;
        // (no ending: the field names a folder)
        var found = Directory.Exists(Content) ? (extension == "" ? Directory.GetDirectories(Content, "*", SearchOption.AllDirectories)
            : Directory.GetFiles(Content, "*" + extension, SearchOption.AllDirectories)).Select(f => Path.GetRelativePath(Content, f).Replace('\\', '/')).ToArray() : [];
        Array.Sort(found, StringComparer.OrdinalIgnoreCase);
        return assets[extension] = found;
    }
    readonly Dictionary<string, string[]> assets = new();

    /// <summary>The content folder has other files than before: <see cref="Assets"/> looks again.</summary>
    public void ForgetAssets() => assets.Clear();

    /// <summary>The file of a texture a mesh names, or null: beside the mesh's folder, in the project's texture folders, or where imports put them.</summary>
    /// <param name="mesh">The mesh's full path.</param>
    public string TextureFile(string mesh, string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        // (a texture's name may carry a mark for the game after a bar)
        var stem = Path.GetFileNameWithoutExtension(name.Split('|')[0]);
        foreach (var folder in Textures.Prepend(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(mesh), "..", "Textures"))).Append(ImportTextures))
            foreach (var ending in new[] { ".btex", ".png" })
                if (Path.Combine(folder, stem + ending) is var path && File.Exists(path)) return path;
        return null;
    }

    /// <summary>A file of that ending was made or deleted: they are looked for again.</summary>
    public void AssetsChanged(string extension) => assets.Remove(extension);
}
