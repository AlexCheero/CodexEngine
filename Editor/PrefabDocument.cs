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
    readonly List<(string[] Selection, string Text)> undo = new(), redo = new();
    readonly List<string> selection = new();
    string current, saved, onDisk;
    int settled;

    public string Key { get; private set; }
    public EcsWorld World { get; private set; }
    public int Root { get; private set; }
    /// <summary>Counts every change.</summary>
    public int Revision { get; private set; }
    /// <summary>The selected entity's path: the last one picked when there are several. Set, it is the only one.</summary>
    public string Selected { get => selection[^1]; set { selection.Clear(); selection.Add(value); } }
    /// <summary>The selected entities' paths, in the order they were picked; never empty.</summary>
    public IReadOnlyList<string> Selection => selection;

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

    // ---------------------------------------------------------------- the selection
    /// <summary>Picks one more entity, or lets go of one picked (the last one stays).</summary>
    public void Pick(string path)
    {
        if (!selection.Contains(path)) selection.Add(path);
        else if (selection.Count > 1) selection.Remove(path);
    }

    /// <summary>The selected entities, the last one picked last.</summary>
    public List<int> Picked() => selection.Select(Find).Where(id => id != 0).ToList();

    /// <summary>The selected entities that are not below another selected one: what moves or goes takes along what is below it.</summary>
    public List<int> Tops()
    {
        var all = Picked();
        return all.Where(id => !all.Exists(other => other != id && World.IsWithin(id, other))).ToList();
    }

    void Select(IReadOnlyList<string> paths)
    {
        var there = paths.Where(p => Find(p) != 0).ToArray();
        selection.Clear();
        if (there.Length > 0) selection.AddRange(there); else selection.Add(nodes[Root].Path);
    }

    /// <summary>One of the file's own entities below the root: those of a nested prefab are its file's.</summary>
    public bool CanLeave(int id) => id != Root && !nodes[id].Inside;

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

    /// <summary>Where the selected entities are, for <see cref="Carry"/>.</summary>
    public List<(int Id, WorldTransform At)> Grab() => Tops().Select(id => (id, World.Get<WorldTransform>(id))).ToList();

    /// <summary>Puts entities where they were when grabbed, turned and sized about <paramref name="pivot"/>, which goes to <paramref name="to"/> (the prefab's space).</summary>
    public void Carry(List<(int Id, WorldTransform At)> grabbed, System.Numerics.Vector3 pivot, System.Numerics.Vector3 to, System.Numerics.Quaternion turn, float size)
    {
        foreach (var (id, was) in grabbed)
        {
            var at = was;
            at.Position = to + System.Numerics.Vector3.Transform((was.Position - pivot) * size, turn);
            if (!turn.IsIdentity) at.Rotation = System.Numerics.Quaternion.Normalize(turn * was.Rotation);
            at.Scale = was.Scale * size;
            Put(id, in at);
        }
        Changed();
    }

    void Put(int id, in WorldTransform to)
    {
        int parent = World.ParentOf(id);
        var above = parent != 0 ? World.Get<WorldTransform>(parent) : new WorldTransform { Rotation = System.Numerics.Quaternion.Identity, Scale = 1 };
        World.GetOrAddComponent<LocalTransform>(id) = Transforms.Relative(in above, in to);
    }

    /// <summary>
    /// Hangs the selected entities under another, each staying where it is; one below another selected one goes along with that.
    /// False, and nothing done, when one of them cannot hang there or all do already.
    /// </summary>
    public bool Reparent(int parent)
    {
        var tops = Tops();
        if (!tops.TrueForAll(id => CanLeave(id) && !World.IsWithin(parent, id))) return false;
        // (in the tree's order, not the one they were picked in)
        var moved = new List<int>();
        foreach (int id in World.DescendantsOf(Root)) if (tops.Contains(id) && World.ParentOf(id) != parent) moved.Add(id);
        if (moved.Count == 0) return false;
        foreach (int id in moved)
        {
            var at = World.Get<WorldTransform>(id);
            World.SetParent(id, parent);
            Put(id, in at);
        }
        Changed();
        return true;
    }

    /// <summary>Changes the tree by way of the file: entities made or deleted.</summary>
    void Rebuild(PrefabFile file, params IReadOnlyList<string> select)
    {
        Open(file);
        Revision++;
        Select(select);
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

    /// <summary>Copies of a branch's nodes with ids of their own from <paramref name="free"/> on; what the first hangs under stays.</summary>
    static List<PrefabNode> Copies(List<PrefabNode> branch, ref int free)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        // (copies: the nodes' text read again)
        var copies = PrefabFile.Parse(new PrefabFile { Nodes = branch }.ToText()).Nodes;
        foreach (var n in copies) ids[n.Id.ToString()] = free++;
        for (int i = 0; i < copies.Count; i++)
        {
            var n = copies[i];
            n.Id = ids[n.Id.ToString()];
            if (i == 0) continue;
            int cut = n.Parent.IndexOf('/');
            n.Parent = ids[cut < 0 ? n.Parent : n.Parent[..cut]] + (cut < 0 ? "" : n.Parent[cut..]);
        }
        return copies;
    }

    /// <summary>Deletes the selected entities with what is below them. False, and nothing done, when one of them has to stay.</summary>
    public bool Delete()
    {
        var tops = Tops();
        if (!tops.TrueForAll(CanLeave)) return false;
        var file = ToFile();
        var up = nodes[World.ParentOf(tops[^1])].Path;
        foreach (int id in tops)
            foreach (var n in Branch(file, nodes[id].Path)) file.Nodes.Remove(n);
        Rebuild(file, up);
        return true;
    }

    /// <summary>Copies the selected entities with what is below them; the copies are selected. False when one of them cannot be.</summary>
    public bool Duplicate()
    {
        var tops = Tops();
        if (!tops.TrueForAll(CanLeave)) return false;
        var file = ToFile();
        int free = file.FreeId();
        var made = new List<string>();
        foreach (int id in tops)
        {
            var copies = Copies(Branch(file, nodes[id].Path), ref free);
            file.Nodes.AddRange(copies);
            made.Add(copies[0].Id.ToString());
        }
        Rebuild(file, made);
        return true;
    }

    /// <summary>The ids of the file's entities below one of them.</summary>
    public HashSet<string> Below(int id) => Branch(ToFile(), nodes[id].Path).Skip(1).Select(n => n.Id.ToString()).ToHashSet();

    /// <summary>
    /// Writes an entity and all below it as a prefab of its own and nests that here in its place. The place and turn stay here,
    /// the new prefab's root is at its origin. The file is written at once: what is nested is read from there. Undo leaves it.
    /// </summary>
    public bool MakePrefab(int id, string key)
    {
        if (!CanLeave(id)) return false;
        var file = ToFile();
        var branch = Branch(file, nodes[id].Path);
        int free = 1;
        var made = new PrefabFile { Nodes = Copies(branch, ref free) };
        var here = new PrefabNode { Id = branch[0].Id, Parent = branch[0].Parent, Prefab = key };
        made.Nodes[0].Parent = "";
        if (World.Have<LocalTransform>(id))
        {
            var at = World.Get<LocalTransform>(id);
            here.Components["LocalTransform"] = ComponentJson.Write(at).AsObject();
            made.Nodes[0].Components["LocalTransform"] = ComponentJson.Write(new LocalTransform { Rotation = System.Numerics.Quaternion.Identity, Scale = at.Scale }).AsObject();
        }
        file.Nodes[file.Nodes.IndexOf(branch[0])] = here;
        foreach (var n in branch) file.Nodes.Remove(n);
        made.Save(project.Prefabs.PathOf(key));
        Rebuild(file, here.Id.ToString());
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
        undo.Add((selection.ToArray(), current));
        if (undo.Count > MostSteps) undo.RemoveAt(0);
        redo.Clear();
        current = now;
    }

    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);

    void Step(List<(string[] Selection, string Text)> from, List<(string[] Selection, string Text)> to)
    {
        Settle();
        if (from.Count == 0) return;
        var (selected, text) = from[^1];
        var now = selection.ToArray();
        // (it may name a prefab deleted since: then nothing is undone)
        Rebuild(PrefabFile.Parse(text), selected);
        from.RemoveAt(from.Count - 1);
        to.Add((now, current));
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
        Rebuild(PrefabFile.Parse(text), selection.ToArray());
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
        Rebuild(PrefabFile.Parse(current), selection.ToArray());
        current = Text();
        if (!dirty) saved = current;
        settled = Revision;
    }

    /// <summary>It nests this prefab or is made from it.</summary>
    public bool Uses(string key) => nodes.Values.Any(n => n.Prefab == key);

    /// <summary>A prefab got another key (its files are changed already): this one, or one it uses, then in the undo steps too.</summary>
    public void Renamed(string old, string now)
    {
        Settle();
        if (Key == old) { Key = now; return; }
        // (what the disk should hold is changed as the disk was: a change made outside still shows as one)
        onDisk = PrefabFiles.Renamed(onDisk, old, now);
        saved = PrefabFiles.Renamed(saved, old, now);
        current = PrefabFiles.Renamed(current, old, now);
        foreach (var steps in new[] { undo, redo })
            for (int i = 0; i < steps.Count; i++) steps[i] = (steps[i].Selection, PrefabFiles.Renamed(steps[i].Text, old, now));
        if (!Uses(old)) return;
        Rebuild(PrefabFile.Parse(current), selection.ToArray());
        settled = Revision;
    }

    /// <summary>The file's text with what is not saved yet.</summary>
    public string Now() { Settle(); return current; }

    /// <summary>The text to keep when closing unsaved, or null.</summary>
    public string Pending() { Settle(); return Dirty ? current : null; }
}
