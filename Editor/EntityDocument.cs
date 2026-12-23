using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// An open prefab or scene: a tree of live entities in a world of its own, the selected ones, and the steps to undo. The
/// entities' components are the document; its files are written from them. It has one or more <b>parts</b>, a part being a
/// file, and a step of undo keeps the text of just those parts it changed.
/// </summary>
public abstract class EntityDocument
{
    const int MostSteps = 300;
    /// <summary>The texts all steps may hold together (letters).</summary>
    const long MostText = 128 << 20;

    /// <summary>What was selected, the texts the parts changed had before (null: the part was not there), and what else changed, or null.</summary>
    protected sealed record Step(string[] Selection, Dictionary<string, string> Texts, ISideStep Side)
    {
        public long Size => Texts.Values.Sum(t => (long)(t?.Length ?? 0)) + (Side?.Size ?? 0) / sizeof(char);
    }

    protected readonly EditorProject project;
    protected readonly List<Step> undo = new(), redo = new();
    /// <summary>The parts' texts as of the last step, and as saved. A part that is not there has none.</summary>
    protected readonly Dictionary<string, string> current = new(StringComparer.OrdinalIgnoreCase), saved = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> unsaved = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> selection = new();
    protected int settled;
    /// <summary>What changed besides the parts since the last step.</summary>
    ISideStep side;

    protected EntityDocument(EditorProject project, string key) { this.project = project; Key = key; }

    public string Key { get; protected set; }
    public abstract EcsWorld World { get; }
    public abstract int Root { get; }
    /// <summary>Counts every change.</summary>
    public int Revision { get; protected set; }

    // ---------------------------------------------------------------- what a kind of document does its own way
    public abstract SourceNode NodeOf(int id);
    /// <summary>The entity at a path, or 0.</summary>
    public abstract int Find(string path);
    /// <summary>An entity is about to change or has changed: its part has to be looked at when the change is a step.</summary>
    protected abstract void Touched(int id);
    /// <summary>Works out the world transforms that depend on an entity.</summary>
    protected abstract void Moved(int id);
    /// <summary>The texts now of the parts touched since the last time, and of no others.</summary>
    protected abstract Dictionary<string, string> TakeTouched();
    /// <summary>Makes parts what their texts say; one that is wrong throws and changes nothing. Returns their texts as they are then.</summary>
    protected abstract Dictionary<string, string> Restore(Dictionary<string, string> texts);
    /// <summary>The nodes of some of the document's own entities, each with those below it.</summary>
    protected abstract List<List<PrefabNode>> Branches(List<int> tops);
    /// <summary>Makes new entities from branches, each under a parent, and returns their paths.</summary>
    protected abstract List<string> Make(List<(int Parent, List<PrefabNode> Branch)> branches);
    protected abstract void Take(List<int> tops);
    /// <summary>Puts a node in the place of an entity and all below it, with the same id.</summary>
    protected abstract void Replace(int id, PrefabNode node);
    /// <summary>Components that say where an entity is in this document: they stay here when it becomes a prefab.</summary>
    protected virtual bool StaysHere(string component) => false;
    /// <summary>Parts a step needs that are not loaded are, before it is undone.</summary>
    protected virtual void Need(IEnumerable<string> parts) { }
    /// <summary>Other entities that go with some when these are deleted.</summary>
    protected virtual List<int> Along(List<int> tops) => [];
    /// <summary>Why an entity cannot be changed now, or null.</summary>
    public virtual string Locked(int id) => null;
    /// <summary>The entities that are seen; only those that can be clicked on with <paramref name="pick"/>.</summary>
    public virtual IEnumerable<int> Shown(bool pick = false) => All();

    /// <summary>Why nothing can hang under an entity, though it may be changed itself; or null.</summary>
    protected virtual string Closed(int parent) => null;
    void FreeFor(int parent) { Free(parent); if (Closed(parent) is { } why) throw new InvalidOperationException(why); }

    protected void Free(int id) { if (Locked(id) is { } why) throw new InvalidOperationException(why); }

    /// <summary>Writes the files; over one changed by something else only with <paramref name="force"/>.</summary>
    public abstract (bool Done, string Say) Save(bool force);
    /// <summary>Reads the files again; what was here can be had back with undo.</summary>
    public abstract string Reload();
    /// <summary>Takes up nested prefabs saved since: what is changed here stays changed.</summary>
    public abstract void Refresh();
    /// <summary>It nests this prefab or is made from it.</summary>
    public abstract bool Uses(string prefab);

    // ---------------------------------------------------------------- reading
    public IEnumerable<int> All()
    {
        yield return Root;
        foreach (int id in World.DescendantsOf(Root)) yield return id;
    }

    public string Title(int id) => World.Have<Name>(id) && !World.Get<Name>(id).Value.IsEmpty ? World.Get<Name>(id).Value.ToString() : "entity " + NodeOf(id).Path;

    /// <summary>The names of an entity's components that differ from its nested prefab's, the removed ones included.</summary>
    public HashSet<string> ChangedHere(int id)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var node = NodeOf(id);
        if (node.Base is not { } was) return found;
        var changed = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal); var removed = new List<string>();
        SourceNode.Differences(was, node.ComponentsOf(World, id, project.Components), changed, removed);
        found.UnionWith(changed.Keys); found.UnionWith(removed);
        return found;
    }

    // ---------------------------------------------------------------- the selection
    /// <summary>The selected entity's path: the last one picked when there are several. Set, it is the only one.</summary>
    public string Selected { get => selection[^1]; set { selection.Clear(); selection.Add(value); } }
    /// <summary>The selected entities' paths, in the order they were picked; never empty.</summary>
    public IReadOnlyList<string> Selection => selection;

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
        if (all.Count < 2) return all;
        var set = all.ToHashSet();
        return all.Where(id =>
        {
            for (int up = World.ParentOf(id); up != 0; up = World.ParentOf(up)) if (set.Contains(up)) return false;
            return true;
        }).ToList();
    }

    /// <summary>Picks these and no others; those that are not there are left out, and with none it is the root.</summary>
    public void Select(params IReadOnlyList<string> paths)
    {
        var there = paths.Where(p => Find(p) != 0).ToArray();
        selection.Clear();
        if (there.Length > 0) selection.AddRange(there); else selection.Add(NodeOf(Root).Path);
    }

    /// <summary>One of the file's own entities below the root: those of a nested prefab are its file's.</summary>
    public bool CanLeave(int id) => id != Root && !NodeOf(id).Inside;
    /// <summary>It can be deleted, from here at least.</summary>
    public virtual bool CanDelete(int id) => CanLeave(id);
    /// <summary>It came with a nested prefab, as a part of it.</summary>
    public virtual bool IsPart(int id) => NodeOf(id).Inside;

    // ---------------------------------------------------------------- changing
    public virtual void Set(int id, ComponentType type, object value) { Free(id); type.Set(World, id, value); Changed(id); }
    public void Remove(int id, ComponentType type) { Free(id); type.Remove(World, id); Changed(id); }

    /// <summary>A component as the nested prefab has it.</summary>
    public void Revert(int id, ComponentType type)
    {
        if (NodeOf(id).Base is not { } was) return;
        Free(id);
        if (was.TryGetValue(type.Name, out var json)) type.Set(World, id, ComponentJson.Read(json, type.Default())); else type.Remove(World, id);
        Changed(id);
    }

    protected void Changed(int id) { Revision++; Touched(id); Moved(id); }

    /// <summary>What is shown is another, and nothing to undo or to save.</summary>
    protected void Looks()
    {
        bool still = settled == Revision;
        Revision++;
        if (still) settled = Revision;
    }

    /// <summary>Something besides the parts was changed: with what they change until the next <see cref="Settle"/> it is one step. Null: nothing was.</summary>
    public void Changed(ISideStep step)
    {
        if (step == null) return;
        if (side != null) Settle();
        side = step;
        Revision++;
    }

    /// <summary>Puts an entity somewhere in the document's space.</summary>
    public void Place(int id, in WorldTransform at)
    {
        World.GetOrAddComponent<LocalTransform>(id) = Transforms.Relative(World, World.ParentOf(id), in at);
        Changed(id);
    }

    /// <summary>Where the selected entities are, for <see cref="Carry"/>.</summary>
    public virtual List<(int Id, WorldTransform At)> Grab()
    {
        var tops = Tops();
        tops.ForEach(Free);
        return tops.ConvertAll(id => (id, World.Get<WorldTransform>(id)));
    }

    /// <summary>Puts entities where they were when grabbed, turned and sized about <paramref name="pivot"/>, which goes to <paramref name="to"/> (the document's space).</summary>
    public virtual void Carry(List<(int Id, WorldTransform At)> grabbed, N.Vector3 pivot, N.Vector3 to, N.Quaternion turn, float size)
    {
        foreach (var (id, was) in grabbed)
        {
            var at = was;
            at.Position = to + N.Vector3.Transform((was.Position - pivot) * size, turn);
            if (!turn.IsIdentity) at.Rotation = N.Quaternion.Normalize(turn * was.Rotation);
            at.Scale = was.Scale * size;
            Place(id, in at);
        }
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
        moved.ForEach(Free);
        FreeFor(parent);
        foreach (int id in moved)
        {
            Touched(id);
            Transforms.SetParentKeepingPlace(World, id, parent);
            Changed(id);
        }
        return true;
    }

    protected static PrefabNode NewNode(int id, string name) => new()
    {
        Id = id, Components = { ["Name"] = ComponentJson.Write(new Name { Value = name }).AsObject(), ["LocalTransform"] = new JsonObject() },
    };

    /// <summary>A new entity under another, or a prefab there; it is selected.</summary>
    public void AddChild(int parent, string prefab = null)
    {
        FreeFor(parent);
        var node = NewNode(1, prefab == null ? "New" : prefab[(prefab.LastIndexOf('/') + 1)..]);
        node.Prefab = prefab;
        var made = Make([(parent, [node])]);
        Revision++;
        Select(made);
    }

    /// <summary>Deletes the selected entities with what is below them. False, and nothing done, when one of them has to stay.</summary>
    public bool Delete()
    {
        var tops = Tops();
        if (!tops.TrueForAll(CanDelete)) return false;
        var up = NodeOf(World.ParentOf(tops[^1])).Path;
        tops.AddRange(Along(tops));
        tops.ForEach(Free);
        Take(tops);
        Revision++;
        Select(up);
        return true;
    }

    /// <summary>Copies the selected entities with what is below them; the copies are selected. False when one of them cannot be.</summary>
    public virtual bool Duplicate()
    {
        var tops = Tops();
        if (!tops.TrueForAll(CanLeave)) return false;
        tops.ForEach(Free);
        var branches = Branches(tops);
        var made = Make(tops.Select((id, i) => (World.ParentOf(id), branches[i])).ToList());
        Revision++;
        Select(made);
        return true;
    }

    /// <summary>The ids of the document's own entities below one of them.</summary>
    public HashSet<string> Below(int id) => Branches([id])[0].Skip(1).Select(n => n.Id.ToString()).ToHashSet();

    /// <summary>
    /// Writes an entity and all below it as a prefab of its own and nests that here in its place. The place and turn stay here,
    /// the new prefab's root is at its origin. The file is written at once: what is nested is read from there. Undo leaves it.
    /// </summary>
    public bool MakePrefab(int id, string key)
    {
        if (!CanLeave(id)) return false;
        Free(id);
        var branch = Branches([id])[0];
        int free = 1;
        var made = new PrefabFile { Nodes = PrefabFile.Copies(branch, ref free) };
        var here = new PrefabNode { Id = branch[0].Id, Parent = branch[0].Parent, Prefab = key };
        var root = made.Nodes[0];
        root.Parent = "";
        foreach (string name in root.Components.Keys.Where(StaysHere).ToArray()) { here.Components[name] = root.Components[name]; root.Components.Remove(name); }
        if (World.Have<LocalTransform>(id))
        {
            var at = World.Get<LocalTransform>(id);
            here.Components["LocalTransform"] = ComponentJson.Write(at).AsObject();
            root.Components["LocalTransform"] = ComponentJson.Write(new LocalTransform { Rotation = N.Quaternion.Identity, Scale = at.Scale }).AsObject();
        }
        made.Save(project.Prefabs.PathOf(key));
        var path = NodeOf(id).Path;
        Replace(id, here);
        Revision++;
        Select(path);
        return true;
    }

    // ---------------------------------------------------------------- undo
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public virtual bool Dirty => unsaved.Count > 0 || Revision != settled;
    /// <summary>The parts with changes that are not saved.</summary>
    public IReadOnlyCollection<string> Unsaved => unsaved;
    /// <summary>Another number after each change of <see cref="Unsaved"/>.</summary>
    public int UnsavedChanges { get; private set; }

    /// <summary>Takes down a part's text as it is now.</summary>
    protected void Now(string part, string text)
    {
        current[part] = text;
        if (text == saved.GetValueOrDefault(part) ? unsaved.Remove(part) : unsaved.Add(part)) UnsavedChanges++;
    }

    /// <summary>A part was read from its file. No step: there is nothing to undo.</summary>
    protected void Read(string part, string text)
    {
        saved[part] = text;
        Now(part, text);
    }

    /// <summary>A part as it is in its file is let go.</summary>
    protected void Forget(string part) { current.Remove(part); saved.Remove(part); if (unsaved.Remove(part)) UnsavedChanges++; }

    /// <summary>Takes down the parts' texts as they are in the files.</summary>
    protected void Saved(IEnumerable<KeyValuePair<string, string>> texts)
    {
        saved.Clear();
        foreach (var (part, text) in texts) saved[part] = text;
        unsaved.Clear(); UnsavedChanges++;
        foreach (string part in current.Keys.Union(saved.Keys).ToArray()) Now(part, current.GetValueOrDefault(part));
    }

    /// <summary>Once a frame with nothing held: a change becomes one step.</summary>
    public void Settle()
    {
        if (Revision == settled) return;
        settled = Revision;
        var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (part, text) in TakeTouched())
        {
            var was = current.GetValueOrDefault(part);
            if (text == was) continue;
            before[part] = was;
            Now(part, text);
        }
        if (before.Count == 0 && side == null) return;
        undo.Add(new(selection.ToArray(), before, side));
        side = null;
        long held = 0;
        for (int i = undo.Count - 1; i >= 0; i--)
            if ((held += undo[i].Size) > MostText && i < undo.Count - 1 || undo.Count - i > MostSteps) { undo.RemoveRange(0, i + 1); break; }
        redo.Clear();
    }

    public void Undo() => Back(undo, redo);
    public void Redo() => Back(redo, undo);

    void Back(List<Step> from, List<Step> to)
    {
        Settle();
        if (from.Count == 0) return;
        var step = from[^1];
        Need(step.Texts.Keys);
        step.Side?.Ready();
        var now = new Step(selection.ToArray(), step.Texts.Keys.ToDictionary(p => p, p => current.GetValueOrDefault(p), StringComparer.OrdinalIgnoreCase), step.Side);
        // (it may name a prefab deleted since: then nothing is undone)
        var texts = step.Texts.Count > 0 ? Restore(step.Texts) : step.Texts;
        step.Side?.Swap();
        from.RemoveAt(from.Count - 1);
        to.Add(now);
        foreach (var (part, text) in texts) Now(part, text);
        settled = ++Revision;
        Select(step.Selection);
    }

    /// <summary>Another key for a prefab that the document's texts name.</summary>
    protected void Rename(string old, string now)
    {
        foreach (var texts in new[] { current, saved }.Concat(undo.Concat(redo).Select(s => s.Texts)))
            foreach (string part in texts.Keys.ToArray()) texts[part] = PrefabFiles.Renamed(texts[part], old, now);
    }
}
