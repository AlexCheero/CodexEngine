using System.Globalization;
using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Scenes;

/// <summary>
/// A scene's folder, read and written with no device and no window: scene.json (the root, its settings and what has no other
/// place), cells/x_z.scene.json and layers/name.scene.json, or layers/name/x_z.scene.json for a layer a tool cut into cells, each a <see cref="PrefabFile"/> whose topmost entities hang under
/// the scene's root. What is loaded is live entities in <see cref="World"/>, a world of the scene's own that nothing
/// simulates; change them there and <see cref="Save"/>. For tools and bakes: a game loads what its bake makes of it.
/// </summary>
public sealed class SceneSource
{
    public const string Extension = ".scene.json", MainFile = "scene.json";

    /// <summary>A loaded file: its name under the scene's folder, its members besides the nodes, and its text as written from what was read.</summary>
    sealed class Part
    {
        public string File;
        public JsonObject Members = new();
        public string Text;
        /// <summary>The file as it was when last read or written here, null when there was none.</summary>
        public string OnDisk;
        /// <summary>For a cell's file.</summary>
        public (int X, int Z)? Cell;
        /// <summary>For a layer's file: as it was read.</summary>
        public PrefabFile Nodes;
        public bool Generated => Nodes != null && IsGenerated(Nodes);
    }

    /// <summary>At the top of a layer's file: a tool writes it, and nothing here does.</summary>
    public const string GeneratedMember = "Generated";
    static bool IsGenerated(PrefabFile file) => file.Members[GeneratedMember]?.GetValueKind() == System.Text.Json.JsonValueKind.True;

    readonly string folder;
    readonly PrefabLibrary prefabs;
    // (file names: two that differ in case only are one file on some disks)
    readonly Dictionary<string, Part> parts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<int, SourceNode> nodes = new();
    /// <summary>The file's own entities by their id in the scene.</summary>
    readonly Dictionary<int, int> byId = new();
    /// <summary>The layers' files scene.json nests, and the entities that do.</summary>
    readonly Dictionary<string, int> nests = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The nested prefabs with changes to entities that are gone.</summary>
    readonly HashSet<int> lost = new();
    readonly List<(int X, int Z)> cells = new();
    readonly List<string> layers = new();
    /// <summary>The cells that have a file of their own; the others have only parts of layers.</summary>
    readonly HashSet<(int X, int Z)> own = new();
    /// <summary>The files of layers cut into cells, by the cell, and the names of these layers.</summary>
    readonly Dictionary<(int X, int Z), List<string>> cut = new();
    readonly SortedSet<string> cutLayers = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The cell size the files on disk are cut by.</summary>
    float cutBy;
    /// <summary>The root's path, for other threads too.</summary>
    volatile string rootPath;
    /// <summary>Counts what makes a file read before it wrong: files written, prefabs changed.</summary>
    volatile int version;

    public string Name { get; }
    /// <summary>The side of a source cell (<see cref="SceneGrid"/> on the root), 0 for a scene without cells.</summary>
    public float CellSize => World.Have<SceneGrid>(Root) && World.Get<SceneGrid>(Root).CellSize is > 0 and var size ? size : 0;
    /// <summary>The cells that have a file, of their own or a part of a layer, loaded or not, by X and then Z.</summary>
    public IReadOnlyList<(int X, int Z)> Cells => cells;
    /// <summary>The layers that have a file, loaded or not. Those cut into cells are in <see cref="LayersInCells"/>.</summary>
    public IReadOnlyList<string> Layers => layers;
    /// <summary>
    /// The layers a tool cut into cells: layers/name/x_z.scene.json, each with <see cref="GeneratedMember"/>. They come and go with the cells. The part
    /// of one in a cell is called name/x_z, and is what <see cref="Override"/> and the like take.
    /// </summary>
    public IReadOnlyCollection<string> LayersInCells => cutLayers;
    /// <summary>The cell size the files on disk are cut by: another one than <see cref="CellSize"/> until that is saved.</summary>
    public float CellSizeOfFiles => cutBy;
    public EcsWorld World { get; } = new();
    public int Root { get; private set; }
    /// <summary>The id the next new entity takes.</summary>
    public int NextId { get; private set; }

    SceneSource(string folder, PrefabLibrary prefabs)
    {
        this.folder = Path.GetFullPath(folder); this.prefabs = prefabs;
        Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(this.folder));
    }

    /// <summary>Reads scene.json and finds the cells and layers; loads none of them.</summary>
    public static SceneSource Open(string folder, PrefabLibrary prefabs)
    {
        var scene = new SceneSource(folder, prefabs);
        scene.FindFiles();
        string path = scene.PathOf(MainFile), text = File.ReadAllText(path);
        scene.About(MainFile, () => scene.TakeMain(PrefabFile.Parse(text)));
        var part = scene.parts[MainFile];
        part.OnDisk = text;
        // (of what was in it, as in LoadFile)
        var tops = new List<int>();
        foreach (int id in scene.World.ChildrenOf(scene.Root)) tops.Add(id);
        part.Text = scene.TextOf(part, tops);
        scene.cutBy = scene.CellSize;
        return scene;
    }

    /// <summary>A new scene with nothing but its root. There are no files until <see cref="Save"/>.</summary>
    public static SceneSource Create(string folder, PrefabLibrary prefabs)
    {
        var scene = new SceneSource(folder, prefabs);
        var root = new PrefabNode { Id = 1, Components = { [nameof(Entities.Name)] = new JsonObject { ["Value"] = scene.Name }, [nameof(LocalTransform)] = new JsonObject() } };
        scene.TakeMain(new PrefabFile { Nodes = [root], NextId = 2 });
        return scene;
    }

    /// <summary>The scenes below a folder, by their own folders' paths under it.</summary>
    public static string[] Keys(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var keys = Directory.GetFiles(folder, MainFile, SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, Path.GetDirectoryName(f)).Replace('\\', '/')).Where(k => k != ".").ToArray();
        Array.Sort(keys, StringComparer.Ordinal);
        return keys;
    }

    /// <summary>The files of a scene that are there, by their names under its folder, scene.json first.</summary>
    public static List<string> FilesOf(string folder)
    {
        var files = new List<string>();
        if (File.Exists(Path.Combine(folder, MainFile))) files.Add(MainFile);
        foreach (string sub in new[] { "cells", "layers" })
            if (Directory.Exists(Path.Combine(folder, sub)))
                files.AddRange(Directory.GetFiles(Path.Combine(folder, sub), "*" + Extension).Select(f => sub + "/" + Path.GetFileName(f)).Order(StringComparer.Ordinal));
        if (Directory.Exists(Path.Combine(folder, "layers")))
            foreach (string layer in Directory.GetDirectories(Path.Combine(folder, "layers")).Order(StringComparer.Ordinal))
                files.AddRange(Directory.GetFiles(layer, "*" + Extension).Select(f => "layers/" + Path.GetFileName(layer) + "/" + Path.GetFileName(f)).Order(StringComparer.Ordinal));
        return files;
    }

    void FindFiles()
    {
        cells.Clear(); layers.Clear(); own.Clear(); cut.Clear(); cutLayers.Clear();
        foreach (string file in FilesOf(folder))
            if (CellIn(file) is { } cell) own.Add(cell);
            else if (PartIn(file) is { } part)
            {
                if (!cut.TryGetValue(part, out var list)) cut[part] = list = new();
                list.Add(file);
                cutLayers.Add(WholeLayer(LayerIn(file)));
            }
            else if (LayerIn(file) is { } layer) layers.Add(layer);
        if (layers.Find(cutLayers.Contains) is { } twice) throw new InvalidDataException($"{PathOf(LayerFile(twice))}: the layer is there in cells too, in the folder layers/{twice}");
        cells.AddRange(own.Union(cut.Keys));
        cells.Sort();
        layers.Sort(StringComparer.Ordinal);
    }

    /// <summary>The cell a file is for, or null.</summary>
    (int X, int Z)? CellIn(string file)
    {
        if (!file.StartsWith("cells/", StringComparison.Ordinal)) return null;
        return Numbers(file["cells/".Length..^Extension.Length]) ?? throw new InvalidDataException($"{PathOf(file)}: a cell's file is called <x>_<z>{Extension}");
    }

    /// <summary>The cell a part of a layer is for, or null: the file is no such part.</summary>
    (int X, int Z)? PartIn(string file)
    {
        if (LayerIn(file) is not { } layer || layer.IndexOf('/') is var cut && cut < 0) return null;
        return Numbers(layer[(cut + 1)..]) ?? throw new InvalidDataException($"{PathOf(file)}: the file of a layer's cell is called <x>_<z>{Extension}");
    }

    static (int X, int Z)? Numbers(string name)
    {
        var numbers = name.Split('_');
        return numbers.Length == 2 && int.TryParse(numbers[0], CultureInfo.InvariantCulture, out int x) && int.TryParse(numbers[1], CultureInfo.InvariantCulture, out int z) && CellFile(x, z) == $"cells/{name}{Extension}" ? (x, z) : null;
    }

    /// <summary>The name of the layer that <paramref name="layer"/> is a part of; itself for one that is whole.</summary>
    public static string WholeLayer(string layer) => layer?.IndexOf('/') is > 0 and var cut ? layer[..cut] : layer;

    static string LayerIn(string file) => file.StartsWith("layers/", StringComparison.Ordinal) ? file["layers/".Length..^Extension.Length] : null;

    /// <summary>Does something with a file's contents; what is wrong with them is said with its path.</summary>
    void About(string file, Action act)
    {
        try { act(); }
        catch (FileNotFoundException e) { throw new FileNotFoundException($"{PathOf(file)}: {e.Message}", e.FileName, e); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or InvalidOperationException or FormatException) { throw new InvalidDataException($"{PathOf(file)}: {e.Message}", e); }
    }

    string PathOf(string file) => Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));
    string Disk(string file) => File.Exists(PathOf(file)) ? File.ReadAllText(PathOf(file)) : null;
    static string CellFile(int x, int z) => string.Create(CultureInfo.InvariantCulture, $"cells/{x}_{z}{Extension}");
    static string LayerFile(string name) => $"layers/{name}{Extension}";
    /// <summary>The file of a cell or a layer, by its name under the scene's folder, and back: null for any other.</summary>
    public static string FileOfCell(int x, int z) => CellFile(x, z);
    public static string FileOfLayer(string name) => LayerFile(name);
    /// <summary>The file of a layer's part in a cell, for a tool that cuts its layer into cells.</summary>
    public static string FileOfLayer(string name, int x, int z) => LayerFile(string.Create(CultureInfo.InvariantCulture, $"{name}/{x}_{z}"));
    public static string LayerOf(string file) => LayerIn(file);
    public (int X, int Z)? CellOfFile(string file) => CellIn(file);
    /// <summary>The cell a file is of, be it the cell's own or a layer's part in it; null for scene.json, a whole layer, and what is called otherwise.</summary>
    public static (int X, int Z)? CellUnder(string file)
    {
        if (!file.EndsWith(Extension, StringComparison.Ordinal)) return null;
        string name = file.StartsWith("cells/", StringComparison.Ordinal) ? file["cells/".Length..^Extension.Length]
            : LayerIn(file) is { } layer && layer.IndexOf('/') is > 0 and var cut ? layer[(cut + 1)..] : null;
        return name == null ? null : Numbers(name);
    }
    /// <summary>The scene's folder.</summary>
    internal string Folder => folder;

    // ---------------------------------------------------------------- loading
    /// <summary>A cell's or a layer's file read, its prefabs opened out and its components worked out: all but the entities, which <see cref="Take"/> makes.</summary>
    public sealed class Reading
    {
        public string File { get; internal init; }
        internal string OnDisk, Text, Root;
        internal int Version;
        internal PrefabFile Nodes;
        internal List<Group> Groups;
        /// <summary>How many entities the file has itself, without those of the prefabs.</summary>
        public int Count => Nodes.Nodes.Count;
    }

    /// <summary>Makes a cell's entities, with those layers have in it, and returns the topmost. What is loaded stays as it is, and is not returned; one with no file is an error.</summary>
    public IReadOnlyList<int> LoadCell(int x, int z)
    {
        var tops = new List<int>();
        foreach (string file in FilesIn(x, z)) tops.AddRange(LoadFile(file));
        return tops;
    }

    /// <summary>A cell's files: its own, if it has one or there is nothing else, and the parts of layers in it.</summary>
    public IReadOnlyList<string> FilesIn(int x, int z)
    {
        var parts = cut.GetValueOrDefault((x, z));
        return parts == null ? [CellFile(x, z)] : own.Contains((x, z)) || this.parts.ContainsKey(CellFile(x, z)) ? [CellFile(x, z), .. parts] : parts;
    }
    public IReadOnlyList<int> LoadLayer(string name) => LoadFile(LayerFile(name));
    public void LoadAll()
    {
        foreach (var (x, z) in cells) LoadCell(x, z);
        foreach (string layer in layers) LoadLayer(layer);
    }

    /// <summary>All of a cell is loaded.</summary>
    public bool IsLoaded(int x, int z)
    {
        bool mine = parts.ContainsKey(CellFile(x, z));
        if (cut.GetValueOrDefault((x, z)) is not { } list) return mine;
        if (!mine && own.Contains((x, z))) return false;
        foreach (string file in list) if (!parts.ContainsKey(file)) return false;
        return true;
    }
    /// <summary>Something of a cell is loaded.</summary>
    public bool IsPartlyLoaded(int x, int z)
    {
        if (parts.ContainsKey(CellFile(x, z))) return true;
        if (cut.GetValueOrDefault((x, z)) is { } list) foreach (string file in list) if (parts.ContainsKey(file)) return true;
        return false;
    }
    /// <summary>One of the scene's files is loaded.</summary>
    public bool IsFileLoaded(string file) => parts.ContainsKey(file);
    /// <summary>The scene has this file of a cell or a layer, loaded or not.</summary>
    public bool HasFile(string file) => CellIn(file) is { } cell ? own.Contains(cell) : PartIn(file) is { } part ? cut.GetValueOrDefault(part)?.Contains(file, StringComparer.OrdinalIgnoreCase) == true
        : LayerIn(file) is { } layer && layers.Contains(layer, StringComparer.OrdinalIgnoreCase);
    public bool IsLoaded(string layer) => parts.ContainsKey(LayerFile(layer));

    /// <summary>The slow half of <see cref="LoadFile"/>, from any thread: the scene is not touched.</summary>
    public Reading ReadFile(string file) => Read(file);

    Reading Read(string name)
    {
        var reading = new Reading { File = name, Root = rootPath, Version = version };
        reading.OnDisk = File.ReadAllText(PathOf(name));
        About(name, () =>
        {
            reading.Nodes = PrefabFile.Parse(reading.OnDisk);
            (reading.Groups, reading.Text) = Opened(reading.Nodes, name, reading.Root);
        });
        return reading;
    }

    /// <summary>The trees of a cell's or a layer's file, ready to be made, and what they would be written as.</summary>
    (List<Group>, string) Opened(PrefabFile nodes, string name, string root)
    {
        var ids = new HashSet<int>();
        foreach (var n in nodes.Nodes) Check(n, int.MaxValue, ids);
        var groups = GroupsOf(nodes, name, root, null);
        var read = new Dictionary<string, PrefabFile>(StringComparer.Ordinal);
        var written = new List<PrefabNode>();
        foreach (var group in groups)
        {
            // (the scene's root stands in as the file's: the tree is then a prefab like any other, and hangs under the real one)
            var file = new PrefabFile { Nodes = [new PrefabNode { Id = HeadOf(root) }, .. group.Nodes] };
            group.Made = Ready(file, name, read, out var resolved);
            written.AddRange(SourceNode.Write(Walked(resolved, group.Made)));
        }
        // What the entities would be written as: of what was in the file, not of what belongs in it. Something in the
        // wrong file shows as a change, and is moved.
        return (groups, new PrefabFile { Members = nodes.Members, Nodes = written }.ToText());
    }

    /// <summary>The entities of a tree as they would be read back from the world, all but its root, in the order the world walks them.</summary>
    IEnumerable<(SourceNode, string, SortedDictionary<string, JsonObject>)> Walked(List<PrefabPart> parts, Made made)
    {
        var below = new List<int>[parts.Count];
        for (int i = 1; i < parts.Count; i++) (below[parts[i].Parent] ??= new()).Add(i);
        var left = new Stack<int>();
        void Push(int of) { if (below[of] is { } list) for (int i = list.Count - 1; i >= 0; i--) left.Push(list[i]); }
        Push(0);
        while (left.TryPop(out int i))
        {
            var components = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var (name, json) in parts[i].Components)
                components[name] = prefabs.Components.Find(name) is { } type ? ComponentJson.Write(ComponentJson.Read(json, type.Default())).AsObject() : (JsonObject)json.DeepClone();
            yield return (made.Nodes[i], parts[parts[i].Parent].Path, components);
            Push(i);
        }
    }

    /// <summary>Makes the entities of one of the scene's files, by its name under the folder, and returns the topmost; none if it is loaded.</summary>
    public IReadOnlyList<int> LoadFile(string name) => parts.ContainsKey(name) ? [] : Take(Read(name));

    /// <summary>The quick half of <see cref="LoadFile"/>: makes the entities of a file read. One that has changed since is read again.</summary>
    public IReadOnlyList<int> Take(Reading read)
    {
        if (parts.ContainsKey(read.File)) return [];
        if (read.Version != version || read.Root != rootPath) read = Read(read.File);
        About(read.File, () =>
        {
            bool generated = LayerIn(read.File) != null && IsGenerated(read.Nodes);
            CheckPart(read.File, read.Nodes);
            foreach (var n in read.Nodes.Nodes)
            {
                if (n.Id >= NextId && !generated) throw NotBelow(n.Id, NextId);
                if (byId.TryGetValue(n.Id, out int other) && !IsOf(other, read.File)) throw Taken(n.Id, FileOf(other));
            }
        });
        var tops = new List<int>(read.Groups.Count);
        // (a layer scene.json nests has its entities there)
        if (!nests.ContainsKey(read.File)) foreach (var group in read.Groups)
        {
            int top = Place(group.Made, Root);
            Transforms.Update(World, top);
            tops.Add(top);
        }
        parts[read.File] = new Part { File = read.File, Cell = CellIn(read.File), Members = read.Nodes.Members, OnDisk = read.OnDisk, Text = read.Text, Nodes = LayerIn(read.File) == null ? null : read.Nodes };
        return tops;
    }

    /// <summary>A part of a layer is a tool's: by hand an entity goes to the cell it stands in.</summary>
    void CheckPart(string file, PrefabFile nodes) { if (!IsGenerated(nodes) && PartIn(file) != null) throw new InvalidDataException($"only a generated layer can be cut into cells: it does not say \"{GeneratedMember}\": true"); }

    static InvalidDataException NotBelow(int id, int next) => new($"entity {id}: ids go from 1 to below the scene's NextId, {next}");
    static InvalidDataException Taken(int id, string by) => new($"entity {id}: the id is taken by one of {by}");

    void TakeMain(PrefabFile file)
    {
        int next = NextIdIn(file);
        var ids = new HashSet<int>();
        foreach (var n in file.Nodes) Check(n, next, ids);
        foreach (string layer in NestsOf(file)) Check(LayerNodes(layer), layer, ids);
        var made = Ready(file, MainFile);
        Root = Place(made, 0);
        rootPath = nodes[Root].Path;
        NextId = next;
        parts[MainFile] = new Part { File = MainFile, Members = file.Members };
        Transforms.Update(World, Root);
    }

    static int NextIdIn(PrefabFile file) => file.NextId ?? throw new InvalidDataException("no NextId, the id the scene's next new entity takes");

    static void Check(PrefabNode n, int next, HashSet<int> ids)
    {
        if (n.Id <= 0 || n.Id >= next) throw NotBelow(n.Id, next);
        if (!ids.Add(n.Id)) throw new InvalidDataException($"entity {n.Id}: the id is there twice");
    }

    // ---------------------------------------------------------------- generated layers
    /// <summary>The layer's file that a node nests, or null: none, or a prefab.</summary>
    static string NestedLayer(PrefabNode n) => n.Prefab?.EndsWith(Extension, StringComparison.Ordinal) == true && LayerIn(n.Prefab) != null ? n.Prefab : null;

    /// <summary>The layers' files that scene.json nests, each once.</summary>
    static HashSet<string> NestsOf(PrefabFile main)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in main.Nodes) if (NestedLayer(n) is { } layer && !found.Add(layer)) throw new InvalidDataException($"entity {n.Id} is {layer}, which is nested already");
        return found;
    }

    /// <summary>The ids of a layer's entities are the scene's too.</summary>
    static void Check(PrefabFile layer, string name, HashSet<int> ids)
    {
        foreach (var n in layer.Nodes) if (!ids.Add(n.Id)) throw new InvalidDataException($"entity {n.Id} of {name}: the id is there twice");
    }

    /// <summary>A layer's nodes as its file has them.</summary>
    PrefabFile LayerNodes(string file)
    {
        if (parts.TryGetValue(file, out var part) && part.Nodes != null) return part.Nodes;
        if (!File.Exists(PathOf(file))) throw new FileNotFoundException($"it nests {file}, which is not there", PathOf(file));
        return PrefabFile.Load(PathOf(file));
    }

    /// <summary>A layer's file as a prefab: its topmost entities under one that stands for the scene's root.</summary>
    static PrefabFile AsPrefab(PrefabFile layer, string file, string root)
    {
        GroupsOf(layer, file, root, null);
        var stand = new PrefabNode { Id = HeadOf(root), Components = { [nameof(Entities.Name)] = new JsonObject { ["Value"] = LayerIn(file) }, [nameof(LocalTransform)] = new JsonObject() } };
        return new() { Nodes = [stand, .. layer.Nodes] };
    }

    /// <summary>It is part of a layer's file, where the scene nests that.</summary>
    bool IsOf(int id, string layer) => nodes[id].Layer is { } file && file.Equals(layer, StringComparison.OrdinalIgnoreCase);

    /// <summary>The id an entity has in the file it was written in, a nested layer's too; 0 for one that came with a prefab.</summary>
    static int OwnId(SourceNode node)
    {
        if (!node.Inside) return int.Parse(node.Path);
        int cut = node.Path.IndexOf('/');
        return node.Layer != null && node.Path.IndexOf('/', cut + 1) < 0 ? int.Parse(node.Path.AsSpan(cut + 1)) : 0;
    }

    /// <summary>One of a nested layer's own entities: changed and deleted here, and written as a change in scene.json.</summary>
    public bool IsOverridable(int id) => nodes[id] is { Inside: true, Layer: not null } node && OwnId(node) != 0;

    /// <summary>A layer that is loaded and that a tool writes (<see cref="GeneratedMember"/>). Nothing here writes its file.</summary>
    public bool IsGenerated(string layer) => parts.TryGetValue(LayerFile(layer), out var part) ? part.Generated : cutLayers.Contains(WholeLayer(layer));

    /// <summary>The parts of a layer cut into cells that the scene has changes to.</summary>
    public IEnumerable<string> PartsOverridden(string layer) => nests.Keys.Select(LayerIn).Where(l => l.Contains('/') && WholeLayer(l).Equals(layer, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal);

    /// <summary>The entity that nests a layer, with the scene's changes to it; 0: none does.</summary>
    public int OverrideOf(string layer) => nests.GetValueOrDefault(LayerFile(layer));

    /// <summary>One of the layers scene.json nests has this prefab in it.</summary>
    public bool NestsWith(string prefab) => nests.Keys.Any(f => LayerNodes(f).Nodes.Exists(n => n.Prefab == prefab));

    /// <summary>Nothing here writes this part: a tool does, or the changes to it are in scene.json.</summary>
    bool IsFixed(Part part) => part.Generated || nests.ContainsKey(part.File);

    /// <summary>
    /// Lets a generated layer be changed here: scene.json gets an entity that nests the layer's file as a prefab, and keeps
    /// the changes. The layer's entities are made anew below it, with the same stable ids. Returns that entity.
    /// </summary>
    public int Override(string layer)
    {
        string file = LayerFile(layer);
        if (nests.TryGetValue(file, out int there)) return there;
        if (!IsGenerated(layer)) throw new InvalidOperationException($"{Name}: the layer {layer} is not a generated one: change it itself");
        Rewrite(main =>
        {
            int id = Free(NextId, 1);
            main.Nodes.Add(new PrefabNode { Id = id, Parent = rootPath, Prefab = file });
            main.NextId = id + 1;
        });
        return nests[file];
    }

    /// <summary>Gives up all the scene's changes to a generated layer: it is as its tool wrote it.</summary>
    public void DropOverrides(string layer) => Rewrite(main =>
    {
        if (NestOf(main, layer) is { } nest) foreach (var n in main.Branch(nest.Id)) main.Nodes.Remove(n);
    });

    /// <summary>An entity of a nested layer that was deleted here is there again (one of its <see cref="SourceNode.Gone"/>).</summary>
    public void PutBack(string layer, string path) => Rewrite(main =>
        NestOf(main, layer)?.Inside.RemoveAll(c => c.Node == path && c.Removed.Contains(PrefabChange.Everything)));

    static PrefabNode NestOf(PrefabFile main, string layer) => main.Nodes.Find(n => NestedLayer(n)?.Equals(LayerFile(layer), StringComparison.OrdinalIgnoreCase) == true);

    void Rewrite(Action<PrefabFile> change)
    {
        var main = PrefabFile.Parse(Texts([MainFile])[MainFile]);
        change(main);
        Restore(new Dictionary<string, string> { [MainFile] = main.ToText() });
    }

    /// <summary>The loaded entities that nest a prefab or a layer and change something it no longer has (<see cref="SourceNode.Lost"/>).</summary>
    public IReadOnlyCollection<int> WithLost => lost;

    /// <summary>Gives up a change to an entity that is gone.</summary>
    public void DropLost(int id, PrefabChange change)
    {
        if (nodes[id].Lost is not { } all || !all.Remove(change) || all.Count > 0) return;
        nodes[id].Lost = null;
        lost.Remove(id);
    }

    /// <summary>The topmost entities of a nested layer, each with its nodes as they would be in the layer's file with the scene's changes made there.</summary>
    internal List<(int Id, List<PrefabNode> Nodes)> Overridden(int nest)
    {
        string file = nodes[nest].Layer;
        return GroupsOf(Laid(nest), file, rootPath, null).ConvertAll(g => (byId[g.Top], g.Nodes));
    }

    PrefabFile Laid(int nest)
    {
        // (a copy: what was read stays as it is)
        var layer = PrefabFile.Parse(LayerNodes(nodes[nest].Layer).ToText());
        var written = SourceNode.Write(World, prefabs.Components, nodes, Trees([nest]));
        layer.Lay(written[0].Inside);
        foreach (var n in written.Skip(1))
        {
            if (n.Parent.StartsWith(written[0].Id + "/", StringComparison.Ordinal)) n.Parent = n.Parent[(n.Parent.IndexOf('/') + 1)..];
            layer.Nodes.Add(n);
        }
        return layer;
    }

    /// <summary>The first of so many ids in a row that no loaded entity has: a tool's layer may use any.</summary>
    int Free(int from, int count)
    {
        for (int i = 0; i < count; i++) if (byId.ContainsKey(from + i)) { from += i + 1; i = -1; }
        return from;
    }

    /// <summary>One of the root's children in a file, with the nodes below it: those to be made, or the entity that is as they say.</summary>
    internal sealed class Group
    {
        public int Top;
        public List<PrefabNode> Nodes = new();
        public int Entity;
        public Made Made;
    }

    /// <summary>A file's nodes by the one of the root's children they are or hang under. Those of the root itself go to <paramref name="ofRoot"/>, in scene.json; elsewhere there can be none.</summary>
    static List<Group> GroupsOf(PrefabFile file, string name, string root, List<PrefabNode> ofRoot)
    {
        var found = new List<Group>();
        var byNode = file.Nodes.DistinctBy(n => n.Id).ToDictionary(n => n.Id);
        var byTop = new Dictionary<int, Group>();
        foreach (var n in file.Nodes)
        {
            // Up to the one right under the root, or the root with what is inside it when it is a nested prefab.
            var top = n;
            for (int steps = 0; top.Parent != root && !(ofRoot != null && (top.Parent == "" || HeadOf(top.Parent) == HeadOf(root))); steps++)
                if (!byNode.TryGetValue(HeadOf(top.Parent), out top) || steps > file.Nodes.Count)
                    throw new InvalidDataException($"entity {n.Id}: its parent is \"{n.Parent}\", which is neither the scene's root (\"{root}\") nor in this file");
            if (top.Parent != root) { ofRoot.Add(n); continue; }
            if (!byTop.TryGetValue(top.Id, out var group)) { byTop[top.Id] = group = new Group { Top = top.Id }; found.Add(group); }
            group.Nodes.Add(n);
        }
        return found;
    }

    /// <summary>
    /// Makes the entities of files' texts (null: a file with nothing). What goes to those files now is taken out for it, apart
    /// from the trees that are the same; those stay the entities they are, unless they nest a prefab and all that do are
    /// wanted <paramref name="again"/>. Nothing of the scene is changed until all is read: a text that is wrong leaves it as
    /// it was. Returns each file's topmost entities in the order the file has them.
    /// </summary>
    Dictionary<string, List<int>> Put(IReadOnlyDictionary<string, string> texts, bool again)
    {
        var sorted = Sorted();
        string root = nodes[Root].Path;
        int next = NextId;
        var files = new Dictionary<string, PrefabFile>(StringComparer.OrdinalIgnoreCase);
        var groups = new Dictionary<string, List<Group>>(StringComparer.OrdinalIgnoreCase);
        List<PrefabNode> rootNodes = null;
        foreach (var (name, text) in texts.OrderBy(t => t.Key == MainFile ? 0 : 1))
            About(name, () =>
            {
                var file = files[name] = text == null ? new PrefabFile() : PrefabFile.Parse(text);
                if (name == MainFile) next = NextIdIn(file);
                if (text != null) CheckPart(name, file);
            });

        // The layers scene.json nests are made there. One that is now and was not, or the other way, goes along.
        if (!files.ContainsKey(MainFile) && files.Keys.Any(nests.ContainsKey)) files[MainFile] = PrefabFile.Parse(TextNow(MainFile, sorted));
        var nested = new HashSet<string>(nests.Keys, StringComparer.OrdinalIgnoreCase);
        if (files.TryGetValue(MainFile, out var main))
        {
            About(MainFile, () => nested = NestsOf(main));
            foreach (var part in parts.Values)
                if (part.Nodes != null && part.Text != null && !files.ContainsKey(part.File) && nests.ContainsKey(part.File) != nested.Contains(part.File))
                    files[part.File] = IsFixed(part) ? part.Nodes : PrefabFile.Parse(TextNow(part.File, sorted));
        }
        var read = new Dictionary<string, PrefabFile>(StringComparer.Ordinal);
        var ids = new HashSet<int>();
        foreach (string name in nested)
            About(MainFile, () =>
            {
                if (texts.TryGetValue(name, out string text) && text == null) throw new FileNotFoundException($"it nests {name}, which is not there", PathOf(name));
                var layer = files.GetValueOrDefault(name) ?? LayerNodes(name);
                read[name] = AsPrefab(layer, name, root);
                if (main != null && !files.ContainsKey(name)) Check(layer, name, ids);
            });

        foreach (var (name, file) in files)
            About(name, () =>
            {
                int below = LayerIn(name) != null && IsGenerated(file) ? int.MaxValue : next;
                foreach (var n in file.Nodes)
                {
                    Check(n, below, ids);
                    if (byId.TryGetValue(n.Id, out int other) && !IsOf(other, name) && FileOf(other) is var its && !files.ContainsKey(its)) throw Taken(n.Id, its);
                }
                if (nested.Contains(name)) { groups[name] = new(); return; }
                if (name == MainFile) rootNodes = new();
                groups[name] = GroupsOf(file, name, root, name == MainFile ? rootNodes : null);
                if (name == MainFile && !rootNodes.Exists(n => n.Parent == "" && n.Id.ToString() == root)) throw new InvalidDataException($"no root with the id {root}");
            });

        // What is to go, and what is the same.
        var goes = new List<int>();
        List<int> rootOwn = null;
        var now = new Dictionary<int, int>();
        foreach (string name in files.Keys)
            foreach (int id in sorted.GetValueOrDefault(name) ?? [])
                if (!nodes[id].Inside) now[int.Parse(nodes[id].Path)] = id;
        foreach (var group in groups.Values.SelectMany(g => g))
            if (now.TryGetValue(group.Top, out int id) && !group.Nodes.Exists(n => again && n.Prefab != null || NestedLayer(n) is { } layer && files.ContainsKey(layer)) && Same(group.Nodes, Trees([id]))) { group.Entity = id; now.Remove(group.Top); }
        goes.AddRange(now.Values);
        if (rootNodes != null)
        {
            rootOwn = (sorted.GetValueOrDefault(MainFile) ?? []).Where(id => nodes[id].Inside).ToList();
            if (Same(rootNodes, [Root, .. Trees(rootOwn)]) && !(again && rootNodes.Exists(n => n.Prefab != null))) rootNodes = null;
        }

        Made madeRoot = null;
        if (rootNodes != null) About(MainFile, () => madeRoot = Ready(new PrefabFile { Nodes = rootNodes }, MainFile, read, out _));
        foreach (var (name, list) in groups)
            About(name, () =>
            {
                // (the scene's root stands in as the file's: the tree is then a prefab like any other, and hangs under the real one)
                foreach (var group in list) if (group.Entity == 0) group.Made = Ready(new PrefabFile { Nodes = [new PrefabNode { Id = HeadOf(root) }, .. group.Nodes] }, name, read, out _);
            });

        // From here on nothing fails.
        foreach (int id in goes) Delete(id);
        NextId = next;
        if (madeRoot != null)
        {
            foreach (int id in rootOwn) Remove(id);
            foreach (var type in prefabs.Components.Types) if (type.Have(World, Root)) type.Remove(World, Root);
            World.AddComponents(Root, in madeRoot.Parts[0].Mask);
            Place(madeRoot, Root);
            nodes[Root] = madeRoot.Nodes[0];
            rootPath = nodes[Root].Path;
            byId[HeadOf(root)] = Root;
        }
        var placed = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, list) in groups)
        {
            if (!parts.TryGetValue(name, out var part)) parts[name] = part = new Part { File = name, Cell = CellIn(name) };
            part.Members = files[name].Members;
            if (LayerIn(name) != null) part.Nodes = files[name];
            var tops = placed[name] = new();
            foreach (var group in list)
            {
                if (group.Entity == 0)
                {
                    group.Entity = Place(group.Made, Root);
                    if (madeRoot == null) Transforms.Update(World, group.Entity);
                }
                else World.SetParent(group.Entity, Root);   // (in the file's order)
                tops.Add(group.Entity);
            }
        }
        if (madeRoot != null) Transforms.Update(World, Root);
        return placed;
    }

    bool Same(List<PrefabNode> wanted, List<int> ids) =>
        new PrefabFile { Nodes = wanted }.ToText() == new PrefabFile { Nodes = SourceNode.Write(World, prefabs.Components, nodes, ids) }.ToText();

    static int HeadOf(string path) => int.TryParse(path.Split('/')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0;

    /// <summary>A tree read and resolved, ready to be made in the world.</summary>
    internal sealed record Made(Prefab.Part[] Parts, List<SourceNode> Nodes);

    Made Ready(PrefabFile file, string name) => Ready(file, name, new(StringComparer.Ordinal), out _);

    /// <summary>The same from any thread, for several trees of a file: <paramref name="known"/> are the prefabs' files read so far.</summary>
    Made Ready(PrefabFile file, string name, Dictionary<string, PrefabFile> known, out List<PrefabPart> read)
    {
        foreach (var n in file.Nodes)
        {
            if (NestedLayer(n) is not { } nest) continue;
            string top = file.Nodes.Find(r => r.Parent == "")?.Id.ToString();
            if (name != MainFile || n.Parent != top) throw new InvalidDataException($"entity {n.Id} is {nest}: a layer is nested in {MainFile} only, right under the root");
            if (!known.ContainsKey(nest)) known[nest] = AsPrefab(LayerNodes(nest), nest, top);
        }
        read = prefabs.Resolve(file, name, known);
        // (a tool need not write the layer on each: the file says it)
        if (read.Count > 1 && LayerIn(name) is { } layer && !read[1].Components.ContainsKey(nameof(SceneLayer)))
            read[1].Components[nameof(SceneLayer)] = new JsonObject { [nameof(SceneLayer.Name)] = WholeLayer(layer) };
        var made = read.ConvertAll(p => SourceNode.Of(p, prefabs.Components));
        if (made.Count > 1 && PartIn(name) != null) made[1].Part = name;
        if (name == MainFile)
        {
            var layers = made.Where(n => !n.Inside && n.Prefab?.EndsWith(Extension, StringComparison.Ordinal) == true).ToDictionary(n => n.Path, n => n.Prefab);
            if (layers.Count > 0) foreach (var n in made) n.Layer = layers.GetValueOrDefault(n.Path.Split('/')[0]);
        }
        return new(Prefab.Read(prefabs.Components, name, read), made);
    }

    /// <summary>Makes a tree's entities; the first of them is <paramref name="root"/> when that is not 0. Returns the first one made.</summary>
    int Place(Made made, int root)
    {
        var ids = Prefab.MakeIn(World, made.Parts, root);
        int first = root == 0 ? 0 : 1;
        for (int i = first; i < ids.Length; i++)
        {
            var node = nodes[ids[i]] = made.Nodes[i];
            if (OwnId(node) is not 0 and var own) byId[own] = ids[i];
            if (node is { Inside: false, Layer: not null }) nests[node.Layer] = ids[i];
            if (node.Lost != null) lost.Add(ids[i]);
        }
        return ids.Length > first ? ids[first] : 0;
    }

    /// <summary>
    /// Takes a cell's entities out of the world, but for the parts of layers that scene.json nests. Refused when something in it is not saved.
    /// </summary>
    public void Unload(int x, int z) { foreach (string file in FilesIn(x, z).ToArray()) if (!nests.ContainsKey(file)) Unload(file); }

    /// <summary>
    /// The same for one file of a cell. A caller that knows there is nothing that is not saved gives the topmost entities that go to it: they are
    /// not looked for and compared then.
    /// </summary>
    public void Unload(string name, IReadOnlyList<int> saved = null)
    {
        if (!parts.TryGetValue(name, out var part)) return;
        var tops = saved ?? Sorted().GetValueOrDefault(name) ?? [];
        if (saved == null && TextOf(part, tops) != part.Text) throw new InvalidOperationException($"{Name}: {name} has changes that are not saved");
        foreach (int id in tops) Delete(id);
        parts.Remove(name);
    }

    // ---------------------------------------------------------------- reading
    /// <summary>What an entity is in the file: its path, the prefab it is.</summary>
    public SourceNode NodeOf(int id) => nodes[id];

    /// <summary>One of the scene files' own entities by its id there, or 0 when it is not loaded.</summary>
    public int Find(int id) => byId.GetValueOrDefault(id);

    /// <summary>
    /// The number an entity keeps on every run and in whichever file it is: its id in the scene; for an entity inside a nested
    /// prefab a hash of the nested one's id and the path inside, which is negative, so never one of the ids. Those of a generated
    /// layer keep theirs when the scene nests it.
    /// </summary>
    public int StableIdOf(int id)
    {
        string path = nodes[id].Path;
        if (nodes[id] is { Inside: true, Layer: not null }) path = path[(path.IndexOf('/') + 1)..];
        int cut = path.IndexOf('/');
        return cut < 0 ? int.Parse(path) : StableId(int.Parse(path.AsSpan(0, cut)), path.AsSpan(cut + 1));
    }

    /// <summary>The same for the entity at a path inside the nested prefab <paramref name="own"/> is.</summary>
    internal static int StableId(int own, ReadOnlySpan<char> inside)
    {
        // FNV-1a, then mixed: neighbouring paths differ in few bits. (string.GetHashCode is another one in every process)
        Span<char> digits = stackalloc char[12];
        own.TryFormat(digits, out int count, provider: CultureInfo.InvariantCulture);
        digits[count++] = '/';
        uint hash = 2166136261;
        foreach (char c in digits[..count]) hash = (hash ^ c) * 16777619;
        foreach (char c in inside) hash = (hash ^ c) * 16777619;
        hash ^= hash >> 16; hash *= 0x85ebca6b; hash ^= hash >> 13; hash *= 0xc2b2ae35; hash ^= hash >> 16;
        return (int)(hash | 0x80000000);
    }

    /// <summary>
    /// It is only looked at: a mesh, and neither it nor anything above it has a component the game copies when it spawns
    /// (null: it copies all), so it is no part of something that lives. Its name and what says where it stands do not count.
    /// </summary>
    public bool IsScenery(int id, Func<Type, bool> copied)
    {
        if (copied == null || !World.Have<MeshRef>(id)) return false;
        for (int at = id; at != 0 && (at == id || at != Root); at = World.ParentOf(at)) if (Lives(at, copied)) return false;
        return true;
    }

    /// <summary>It has one of these components, besides those that only name and place things.</summary>
    internal bool Lives(int id, Func<Type, bool> copied)
    {
        foreach (var type in prefabs.Components.Types) if (!Places(type.Type) && type.Have(World, id) && copied(type.Type)) return true;
        return false;
    }

    static bool Places(Type type) => type == typeof(Name) || type == typeof(LocalTransform) || type == typeof(WorldTransform) || type == typeof(PrefabOnly)
        || type == typeof(SceneLayer) || type == typeof(SymmetryOf) || type == typeof(GroundSnap) || type == typeof(SceneGrid) || type == typeof(Terrains.TerrainRef);

    /// <summary>The nodes of the root itself, with those inside it when it is a nested prefab.</summary>
    internal List<PrefabNode> RootNodes()
    {
        var tops = new List<int>();
        foreach (int id in World.ChildrenOf(Root)) if (nodes[id].Inside) tops.Add(id);
        return SourceNode.Write(World, prefabs.Components, nodes, [Root, .. Trees(tops)]);
    }

    internal PrefabLibrary Prefabs => prefabs;

    /// <summary>What is wrong with a file that could not be loaded, a line for each entity; with none found it is something else.</summary>
    internal List<string> Wrong(string file)
    {
        var wrong = new List<string>();
        PrefabFile read;
        try { read = PrefabFile.Load(PathOf(file)); }
        catch (Exception e) when (e is IOException or InvalidDataException) { return wrong; }
        var seen = new HashSet<int>();
        foreach (var n in read.Nodes)
        {
            if (!seen.Add(n.Id)) wrong.Add($"{PathOf(file)}: entity {n.Id}: the id is there twice");
            else if (byId.TryGetValue(n.Id, out int other) && !IsOf(other, file) && FileOf(other) is var by && by != file) wrong.Add($"{PathOf(file)}: {Taken(n.Id, by).Message}");
            if (n.Prefab != null && NestedLayer(n) == null && !File.Exists(prefabs.PathOf(n.Prefab))) wrong.Add($"{PathOf(file)}: entity {n.Id} is the prefab {n.Prefab}, which is not there");
        }
        return wrong;
    }

    /// <summary>
    /// The file an entity is saved to, under the scene's folder. What stands right under the scene's root goes to its
    /// <see cref="SceneLayer"/>'s, else to the cell it is in, else to scene.json; everything below it goes along.
    /// </summary>
    public string FileOf(int id)
    {
        if (id == Root) return MainFile;
        while (World.ParentOf(id) is var up && up != Root) id = up != 0 ? up : throw new InvalidOperationException($"{Name}: entity {id} is not under the scene's root");
        // (a root that is a nested prefab has that one's entities under it too)
        if (nodes[id].Inside || nodes[id].Layer != null) return MainFile;
        if (nodes[id].Part is { } part) return part;
        if (World.Have<SceneLayer>(id) && World.Get<SceneLayer>(id).Name is { IsEmpty: false } layer)
        {
            string name = layer.ToString();
            if (LayerName(name) != name)
                throw new InvalidDataException($"{Name}, entity {nodes[id].Path}: a layer is a file's name, \"{name}\" cannot be one");
            if (cutLayers.Contains(name)) throw new InvalidDataException($"{Name}, entity {nodes[id].Path}: the layer {name} is generated: what is put in it would be lost");
            return LayerFile(name);
        }
        return CellOf(id) is { } cell ? CellFile(cell.X, cell.Z) : MainFile;
    }

    /// <summary>A layer's name with what cannot be in a file's name taken out; empty for no layer.</summary>
    public static string LayerName(string typed) => string.Concat(typed.Select(c => BadInNames.Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');

    // (those no system takes, whichever this one is: a scene is moved between them)
    static readonly System.Buffers.SearchValues<char> BadInNames = System.Buffers.SearchValues.Create("/\\:*?\"<>|" + string.Concat(Enumerable.Range(0, 32).Select(i => (char)i)));

    /// <summary>The cell one of the topmost entities stands in, or null without cells. From the local transforms: the world ones may be waiting.</summary>
    (int X, int Z)? CellOf(int top)
    {
        if (CellSize is var size && size == 0) return null;
        var at = new WorldTransform { Rotation = System.Numerics.Quaternion.Identity, Scale = 1 };
        if (World.Have<LocalTransform>(Root)) at = Transforms.Compose(in at, in World.Get<LocalTransform>(Root));
        if (World.Have<LocalTransform>(top)) at = Transforms.Compose(in at, in World.Get<LocalTransform>(top));
        return ((int)MathF.Floor(at.Position.X / size), (int)MathF.Floor(at.Position.Z / size));
    }

    // ---------------------------------------------------------------- changing
    /// <summary>
    /// Makes a new entity under another, with all of the prefab it nests if the node names one. It takes
    /// <see cref="NextId"/>: the node's own id and parent are not read.
    /// </summary>
    public int Add(PrefabNode node, int parent) => Add([node], parent);

    /// <summary>Makes a tree of new entities, such as <see cref="BranchOf"/> gives; each takes a new id. Returns the first.</summary>
    public int Add(List<PrefabNode> branch, int parent)
    {
        int next = Free(NextId, branch.Count);
        int made = AddAs(PrefabFile.Copies(branch, ref next), parent);
        NextId = next;
        return made;
    }

    int AddAs(List<PrefabNode> branch, int parent)
    {
        branch[0].Parent = "0";
        int made = Place(Ready(new PrefabFile { Nodes = [new PrefabNode { Id = 0 }, .. branch] }, $"{Name}, under {nodes[parent].Path}"), parent);
        Transforms.Update(World, made);
        return made;
    }

    /// <summary>The nodes of one of the scene's own entities and of all below it, as a file has them.</summary>
    public List<PrefabNode> BranchOf(int id) => IsOverridable(id) ? Laid(nests[nodes[id].Layer]).Branch(OwnId(nodes[id])) : SourceNode.Write(World, prefabs.Components, nodes, Trees([id]));

    /// <summary>Puts another entity with the same id in the place of one and all below it. Returns the new one.</summary>
    public int Replace(int id, PrefabNode node)
    {
        int parent = World.ParentOf(id);
        var copy = PrefabFile.Parse(new PrefabFile { Nodes = [node] }.ToText()).Nodes[0];
        copy.Id = int.Parse(nodes[id].Path); copy.Parent = "0";
        // (read first: a prefab that is not there leaves the old one)
        var made = Ready(new PrefabFile { Nodes = [new PrefabNode { Id = 0 }, copy] }, Name);
        Delete(id);
        int now = Place(made, parent);
        Transforms.Update(World, now);
        return now;
    }

    /// <summary>
    /// Deletes an entity with all below it. One inside a nested prefab, or the root, stays: they are not the scene's to delete.
    /// One of a nested layer's goes from the scene, which scene.json remembers.
    /// </summary>
    public void Delete(int id)
    {
        if (IsOverridable(id))
        {
            (nodes[nests[nodes[id].Layer]].Gone ??= new()).Add(nodes[id].Path[(nodes[id].Path.IndexOf('/') + 1)..]);
            Remove(id);
            return;
        }
        if (id == Root || nodes[id].Inside) throw new InvalidOperationException($"{Name}: entity {nodes[id].Path} is not one of the scene's own");
        Remove(id);
    }

    void Remove(int id)
    {
        Forget(id);
        foreach (int below in World.DescendantsOf(id)) Forget(below);
        World.Delete(id);
    }

    void Forget(int id)
    {
        nodes.Remove(id, out var node);
        if (OwnId(node) is not 0 and var own) byId.Remove(own);
        if (node is { Inside: false, Layer: not null }) nests.Remove(node.Layer);
        lost.Remove(id);
    }

    // ---------------------------------------------------------------- saving
    /// <summary>The topmost entities by the file they go to, in the order they hang under the root.</summary>
    Dictionary<string, List<int>> Sorted()
    {
        var found = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (int id in World.ChildrenOf(Root))
        {
            if (!nodes.ContainsKey(id)) throw new InvalidOperationException($"{Name}: an entity under the root was not made by the scene ({nameof(Add)})");
            string file = FileOf(id);
            if (!found.TryGetValue(file, out var list)) found[file] = list = new();
            list.Add(id);
        }
        return found;
    }

    /// <summary>These entities and all below them, parents before children.</summary>
    List<int> Trees(IEnumerable<int> tops)
    {
        var all = new List<int>();
        foreach (int top in tops)
        {
            all.Add(top);
            foreach (int id in World.DescendantsOf(top)) all.Add(id);
        }
        return all;
    }

    string TextOf(Part part, IReadOnlyList<int> tops)
    {
        var ids = Trees(tops);
        bool main = part.File == MainFile;
        if (main) ids.Insert(0, Root);
        var file = new PrefabFile { Members = part.Members, Nodes = SourceNode.Write(World, prefabs.Components, nodes, ids) };
        if (main) file.NextId = NextId;
        return file.ToText();
    }

    /// <summary>What a file would be written as now: null when it would not be there, as a cell's with nothing in it.</summary>
    string TextNow(string name, Dictionary<string, List<int>> sorted)
    {
        var tops = sorted.GetValueOrDefault(name) ?? [];
        parts.TryGetValue(name, out var part);
        if (part != null && IsFixed(part)) return part.Text;
        if (tops.Count > 0 || name == MainFile) return TextOf(part ?? new Part { File = name }, tops);
        if (part?.Text == null) return null;
        // (a cell's that had nothing in it to begin with is left alone)
        string empty = TextOf(part, tops);
        return part.Cell == null || empty == part.Text ? empty : null;
    }

    /// <summary>
    /// What files would be written as now, by name; null for one that would not be there. Null for <paramref name="files"/>:
    /// all that are loaded or that something loaded goes to.
    /// </summary>
    public Dictionary<string, string> Texts(IReadOnlyCollection<string> files = null)
    {
        var sorted = Sorted();
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in files ?? parts.Keys.Union(sorted.Keys, StringComparer.OrdinalIgnoreCase).ToArray()) texts[name] = TextNow(name, sorted);
        return texts;
    }

    /// <summary>What a loaded file had in it when it was last read or written, as <see cref="Texts"/> would write it. Null: no such file.</summary>
    public string SavedText(string file) => parts.GetValueOrDefault(file)?.Text;

    /// <summary>
    /// Makes what goes to these files what their texts say, as <see cref="Texts"/> gave them: a step back for an editor. A tree
    /// that is the same stays the entities it is. A text that is wrong changes nothing. Writes no file.
    /// </summary>
    public void Restore(IReadOnlyDictionary<string, string> texts) => Put(texts, again: false);

    /// <summary>Takes up nested prefabs changed on disk since. What is changed here stays changed, and that is no change to save.</summary>
    public void Refresh()
    {
        version++;
        var texts = Texts();
        var same = parts.Values.Where(p => p.Text == texts[p.File]).ToArray();
        Put(texts, again: true);
        texts = Texts();
        foreach (var part in same) part.Text = texts[part.File];
        foreach (var part in parts.Values) if (part.Text != null && IsFixed(part)) part.Text = Opened(part.Nodes, part.File, rootPath).Item2;
    }

    /// <summary>Those of some files that are not on disk as they were last read or written here.</summary>
    public IReadOnlyList<string> ChangedOutside(IEnumerable<string> files) => files.Where(f => Disk(f) != parts.GetValueOrDefault(f)?.OnDisk).ToArray();

    /// <summary>Reads the scene's files again, in place of what is loaded. Cells that are not loaded are too, unless <paramref name="all"/> is false.</summary>
    public void Reload(bool all = true)
    {
        version++;
        var there = FilesOf(folder);
        if (!all) there.RemoveAll(f => (CellIn(f) ?? PartIn(f)) != null && !parts.ContainsKey(f));
        if (!there.Contains(MainFile)) throw new FileNotFoundException($"no {PathOf(MainFile)}", PathOf(MainFile));
        var texts = there.Union(parts.Keys, StringComparer.OrdinalIgnoreCase).ToDictionary(f => f, Disk, StringComparer.OrdinalIgnoreCase);
        foreach (string file in there) CellIn(file);
        var placed = Put(texts, again: true);
        foreach (var (name, text) in texts)
        {
            var part = parts[name];
            part.OnDisk = text;
            part.Text = text == null ? null : IsFixed(part) ? Opened(part.Nodes, name, rootPath).Item2 : TextOf(part, placed[name]);
        }
        FindFiles();
        cutBy = CellSize;
    }

    /// <summary>The files were changed by a tool, the same way each (a prefab's new key): what is remembered of them is too.</summary>
    public void Rewritten(Func<string, string> text)
    {
        version++;
        foreach (var part in parts.Values)
        {
            part.Text = text(part.Text); part.OnDisk = text(part.OnDisk);
            if (part.Nodes != null) part.Nodes = PrefabFile.Parse(text(part.Nodes.ToText()));
        }
    }

    /// <summary>
    /// Writes the files whose entities changed, each entity to the file it belongs to now (<see cref="FileOf"/>), and deletes
    /// those of cells with nothing left in them. A file nothing changed in is not touched. Loads what it has to: the cell
    /// something moved to, or every file when the cell size changed. A generated layer is never written; one that was changed
    /// without <see cref="Override"/> is refused. Returns the files written and deleted.
    /// </summary>
    public IReadOnlyList<string> Save()
    {
        if (CellSize != cutBy) LoadAll();
        Dictionary<string, List<int>> sorted;
        bool more;
        do
        {
            more = false;
            sorted = Sorted();
            foreach (string name in sorted.Keys)
            {
                if (parts.ContainsKey(name)) continue;
                if (File.Exists(PathOf(name))) { LoadFile(name); more = true; }
                else parts[name] = new Part { File = name, Cell = CellIn(name) };
            }
        }
        while (more);
        foreach (var part in parts.Values)
            if (IsFixed(part) && part.Text != null && (nests.ContainsKey(part.File) ? sorted.ContainsKey(part.File) : TextOf(part, sorted.GetValueOrDefault(part.File) ?? []) != part.Text))
                throw new InvalidDataException($"{Name}: the layer {LayerIn(part.File)} is generated, and something in it is changed: that would be lost. {nameof(Override)} it first");

        // All texts first: what cannot be written then leaves every file as it was.
        var changed = new List<(Part Part, string Text)>();
        foreach (var part in parts.Values)
        {
            string text = TextNow(part.File, sorted);
            if (text != part.Text) changed.Add((part, text));
        }
        // scene.json first, as the others' ids are below its NextId; what is deleted last.
        changed.Sort((a, b) => (Rank(a), a.Part.File).CompareTo((Rank(b), b.Part.File)));
        static int Rank((Part Part, string Text) c) => c.Text == null ? 2 : c.Part.File == MainFile ? 0 : 1;
        version++;
        foreach (var (part, text) in changed)
        {
            if (text != null) PrefabFile.SaveText(PathOf(part.File), text);
            else { File.Delete(PathOf(part.File)); parts.Remove(part.File); }
            part.Text = part.OnDisk = text;
            if (part.Cell is { } cell)
            {
                if (text == null) { own.Remove(cell); if (!cut.ContainsKey(cell)) cells.Remove(cell); continue; }
                own.Add(cell);
                if (cells.BinarySearch(cell) is < 0 and var at) cells.Insert(~at, cell);
            }
            else if (part.File != MainFile)
            {
                string layer = part.File["layers/".Length..^Extension.Length];
                if (!layers.Contains(layer, StringComparer.OrdinalIgnoreCase)) { layers.Add(layer); layers.Sort(StringComparer.Ordinal); }
            }
        }
        cutBy = CellSize;
        return changed.Select(c => c.Part.File).ToArray();
    }
}
