using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Editor;

/// <summary>What the editor keeps about an entity besides its components: where it came from in the file.</summary>
public sealed class EditorNode
{
    public string Path;
    /// <summary>The prefab it is the root of, when it is one nested here.</summary>
    public string Prefab;
    /// <summary>Part of a nested prefab: its components can be changed here, the tree it is in cannot.</summary>
    public bool Inside;
    /// <summary>The nested prefab's own components, to tell what is changed here; null for this file's entities.</summary>
    public Dictionary<string, JsonObject> Base;
    /// <summary>Components no loaded assembly has, kept as they were read.</summary>
    public Dictionary<string, JsonObject> Unknown = new(StringComparer.Ordinal);
}

/// <summary>
/// An open prefab: a tree of live entities in a world of its own. The entities' components are the document; the file is
/// written from them, and undo goes by the file's text.
/// </summary>
public sealed class PrefabDocument
{
    const int MostSteps = 300;
    readonly EditorProject project;
    readonly Dictionary<int, EditorNode> nodes = new();
    readonly List<(string Selected, string Text)> undo = new(), redo = new();
    string current, saved, onDisk;
    int settled;

    public readonly string Key;
    public EcsWorld World { get; private set; }
    public int Root { get; private set; }
    /// <summary>Counts every change.</summary>
    public int Revision { get; private set; }
    /// <summary>The selected entity's path.</summary>
    public string Selected = "";

    public PrefabDocument(EditorProject project, string key, string unsaved = null)
    {
        this.project = project; Key = key;
        onDisk = Disk();
        Open(onDisk != null ? PrefabFile.Parse(onDisk) : Fresh(key));
        current = Text();
        // (a new prefab has no file yet: there is something to save)
        saved = onDisk == null ? null : current;
        settled = Revision;
        if (unsaved != null) { Open(PrefabFile.Parse(unsaved)); Revision++; }
        Selected = nodes[Root].Path;
    }

    static PrefabFile Fresh(string key)
    {
        var file = new PrefabFile();
        file.Nodes.Add(NewNode(1, "", key[(key.LastIndexOf('/') + 1)..]));
        return file;
    }

    static PrefabNode NewNode(int id, string parent, string name) => new()
    {
        Id = id, Parent = parent,
        Components = { ["Name"] = ComponentJson.Write(new Name { Value = name }).AsObject(), ["LocalTransform"] = new JsonObject() },
    };

    string FilePath => project.Prefabs.PathOf(Key);
    string Disk() => File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;

    // ---------------------------------------------------------------- the file and the world
    void Open(PrefabFile file)
    {
        var parts = project.Prefabs.Resolve(file, Key);
        var world = new EcsWorld();
        var ids = new int[parts.Count];
        var made = new Dictionary<int, EditorNode>();
        for (int i = 0; i < ids.Length; i++)
        {
            var part = parts[i];
            int id = ids[i] = world.Create();
            world.Add<Hierarchy>(id);
            var node = made[id] = new EditorNode { Path = part.Path, Prefab = part.Prefab, Inside = part.Inside };
            foreach (var (name, json) in part.Components)
                if (project.Components.Find(name) is { } type) type.Set(world, id, ComponentJson.Read(json, type.Default()));
                else node.Unknown[name] = (JsonObject)json.DeepClone();
            if (part.Base != null)
            {
                // (written the way ours are, so equal values compare equal)
                node.Base = new(StringComparer.Ordinal);
                foreach (var (name, json) in part.Base)
                    node.Base[name] = project.Components.Find(name) is { } type ? ComponentJson.Write(ComponentJson.Read(json, type.Default())).AsObject() : json;
            }
            if (i > 0) world.SetParent(id, ids[part.Parent]);
        }
        // (only now: a file that cannot be read leaves the document as it was)
        World = world; Root = ids[0];
        nodes.Clear();
        foreach (var (id, node) in made) nodes[id] = node;
        Transforms.Update(World, Root);
    }

    public PrefabFile ToFile()
    {
        var file = new PrefabFile();
        var nested = new Dictionary<string, PrefabNode>(StringComparer.Ordinal);
        void Put(int id)
        {
            var node = nodes[id];
            var components = ComponentsOf(id);
            if (node.Inside)
            {
                var change = new PrefabChange { Node = node.Path[(node.Path.IndexOf('/') + 1)..] };
                Differences(node.Base, components, change.Components, change.Removed);
                if (change.Components.Count + change.Removed.Count > 0) nested[node.Path[..node.Path.IndexOf('/')]].Inside.Add(change);
                return;
            }
            int parent = World.ParentOf(id);
            var to = new PrefabNode { Id = int.Parse(node.Path), Parent = parent == 0 ? "" : nodes[parent].Path, Prefab = node.Prefab };
            if (node.Prefab == null) to.Components = components;
            else { Differences(node.Base, components, to.Components, to.Removed); nested[node.Path] = to; }
            file.Nodes.Add(to);
        }
        Put(Root);
        foreach (int id in World.DescendantsOf(Root)) Put(id);
        return file;
    }

    SortedDictionary<string, JsonObject> ComponentsOf(int id)
    {
        var all = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var type in project.Components.Types) if (type.Have(World, id)) all[type.Name] = ComponentJson.Write(type.Get(World, id)).AsObject();
        foreach (var (name, json) in nodes[id].Unknown) all[name] = (JsonObject)json.DeepClone();
        return all;
    }

    static void Differences(Dictionary<string, JsonObject> was, SortedDictionary<string, JsonObject> now, SortedDictionary<string, JsonObject> changed, List<string> removed)
    {
        foreach (var name in was.Keys.Order(StringComparer.Ordinal)) if (!now.ContainsKey(name)) removed.Add(name);
        foreach (var (name, value) in now)
        {
            if (!was.TryGetValue(name, out var before)) { changed[name] = value; continue; }
            var fields = new JsonObject();
            foreach (var (field, v) in value) if (!JsonNode.DeepEquals(v, before[field])) fields[field] = v?.DeepClone();
            if (fields.Count > 0) changed[name] = fields;
        }
    }

    string Text() => ToFile().ToText();

    // ---------------------------------------------------------------- reading
    public EditorNode NodeOf(int id) => nodes[id];
    /// <summary>The entity at a path, or 0.</summary>
    public int Find(string path)
    {
        foreach (var (id, node) in nodes) if (node.Path == path) return id;
        return 0;
    }
    public string Title(int id) => World.Have<Name>(id) && !World.Get<Name>(id).Value.IsEmpty ? World.Get<Name>(id).Value.ToString() : "entity " + nodes[id].Path;

    /// <summary>The names of an entity's components that differ from its nested prefab's, the removed ones included.</summary>
    public HashSet<string> ChangedHere(int id)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (nodes[id].Base is not { } was) return found;
        var changed = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal); var removed = new List<string>();
        Differences(was, ComponentsOf(id), changed, removed);
        found.UnionWith(changed.Keys); found.UnionWith(removed);
        return found;
    }

    // ---------------------------------------------------------------- changing
    public void Set(int id, ComponentType type, object value) { type.Set(World, id, value); Changed(); }
    public void Remove(int id, ComponentType type) { type.Remove(World, id); Changed(); }

    /// <summary>A component as the nested prefab has it.</summary>
    public void Revert(int id, ComponentType type)
    {
        if (nodes[id].Base is not { } was) return;
        if (was.TryGetValue(type.Name, out var json)) type.Set(World, id, ComponentJson.Read(json, type.Default())); else type.Remove(World, id);
        Changed();
    }

    void Changed() { Revision++; Transforms.Update(World, Root); }

    /// <summary>Puts an entity at a place in the prefab's space, its turn and size kept.</summary>
    public void MoveTo(int id, System.Numerics.Vector3 place)
    {
        var to = World.Get<WorldTransform>(id);
        to.Position = place;
        Put(id, to);
        Changed();
    }

    void Put(int id, in WorldTransform to)
    {
        int parent = World.ParentOf(id);
        var above = parent != 0 ? World.Get<WorldTransform>(parent) : new WorldTransform { Rotation = System.Numerics.Quaternion.Identity, Scale = 1 };
        World.GetOrAddComponent<LocalTransform>(id) = Transforms.Relative(in above, in to);
    }

    /// <summary>Hangs an entity under another, staying where it is. False when that cannot be.</summary>
    public bool Reparent(int id, int parent)
    {
        if (id == Root || nodes[id].Inside || World.ParentOf(id) == parent || World.IsWithin(parent, id)) return false;
        var at = World.Get<WorldTransform>(id);
        World.SetParent(id, parent);
        Put(id, in at);
        Changed();
        return true;
    }

    /// <summary>Changes the tree by way of the file: entities made or deleted.</summary>
    void Rebuild(PrefabFile file, string select)
    {
        Open(file);
        Revision++;
        Selected = Find(select) != 0 ? select : nodes[Root].Path;
    }

    public void AddChild(int parent, string prefab = null)
    {
        var file = ToFile();
        var node = NewNode(file.FreeId(), nodes[parent].Path, prefab == null ? "New" : prefab[(prefab.LastIndexOf('/') + 1)..]);
        node.Prefab = prefab;
        file.Nodes.Add(node);
        Rebuild(file, node.Id.ToString());
    }

    static bool Under(string path, string ancestor) => path == ancestor || path.StartsWith(ancestor + "/", StringComparison.Ordinal);

    /// <summary>The file's nodes that are or hang under one of its entities.</summary>
    static List<PrefabNode> Branch(PrefabFile file, string path)
    {
        var branch = new List<PrefabNode>();
        foreach (var n in file.Nodes)   // (parents come first)
            if (n.Id.ToString() == path || branch.Exists(b => Under(n.Parent, b.Id.ToString()))) branch.Add(n);
        return branch;
    }

    public bool Delete(int id)
    {
        if (id == Root || nodes[id].Inside) return false;
        var file = ToFile();
        var up = nodes[World.ParentOf(id)].Path;
        foreach (var n in Branch(file, nodes[id].Path)) file.Nodes.Remove(n);
        Rebuild(file, up);
        return true;
    }

    public bool Duplicate(int id)
    {
        if (id == Root || nodes[id].Inside) return false;
        var file = ToFile();
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int free = file.FreeId();
        // (copies of the nodes: the file's text read again)
        var copies = Branch(PrefabFile.Parse(file.ToText()), nodes[id].Path);
        foreach (var n in copies) ids[n.Id.ToString()] = free++;
        for (int i = 0; i < copies.Count; i++)
        {
            var n = copies[i];
            n.Id = ids[n.Id.ToString()];
            if (i == 0) continue;
            int cut = n.Parent.IndexOf('/');
            n.Parent = ids[cut < 0 ? n.Parent : n.Parent[..cut]] + (cut < 0 ? "" : n.Parent[cut..]);
        }
        file.Nodes.AddRange(copies);
        Rebuild(file, copies[0].Id.ToString());
        return true;
    }

    // ---------------------------------------------------------------- undo and the file
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public bool Dirty => current != saved || Revision != settled;

    /// <summary>Once a frame with nothing held: a change becomes one step.</summary>
    public void Settle()
    {
        if (Revision == settled) return;
        settled = Revision;
        var now = Text();
        if (now == current) return;
        undo.Add((Selected, current));
        if (undo.Count > MostSteps) undo.RemoveAt(0);
        redo.Clear();
        current = now;
    }

    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);

    void Step(List<(string Selected, string Text)> from, List<(string Selected, string Text)> to)
    {
        Settle();
        if (from.Count == 0) return;
        var (selected, text) = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add((Selected, current));
        Rebuild(PrefabFile.Parse(text), selected);
        current = text;
        settled = Revision;
    }

    /// <summary>Writes the file; over one changed by something else only with <paramref name="force"/>.</summary>
    public (bool Done, string Say) Save(bool force)
    {
        Settle();
        if (!force && Disk() != onDisk) return (false, $"{Key} was changed outside the editor: SAVE again to overwrite it, or RELOAD");
        try { PrefabFile.Parse(current).Save(FilePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (false, "not saved: " + e.Message); }
        saved = current;
        onDisk = Disk();
        return (true, "saved " + FilePath);
    }

    /// <summary>Reads the file again; what was here can be had back with undo.</summary>
    public string Reload()
    {
        Settle();
        if (Disk() is not { } text) return "no file yet";
        Rebuild(PrefabFile.Parse(text), Selected);
        Settle();
        saved = current; onDisk = text;
        return "read " + FilePath;
    }

    /// <summary>It has other prefabs inside.</summary>
    public bool Nests => nodes.Values.Any(n => n.Prefab != null);

    /// <summary>Takes up nested prefabs saved since: what is changed here stays changed.</summary>
    public void Refresh()
    {
        Settle();
        bool dirty = Dirty;
        Rebuild(PrefabFile.Parse(current), Selected);
        current = Text();
        if (!dirty) saved = current;
        settled = Revision;
    }

    /// <summary>The text to keep when closing unsaved, or null.</summary>
    public string Pending() { Settle(); return Dirty ? current : null; }
}
