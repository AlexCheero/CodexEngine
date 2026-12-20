using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Editor;

/// <summary>An open prefab: an <see cref="EntityDocument"/> of one part, its file.</summary>
public sealed class PrefabDocument : EntityDocument
{
    /// <summary>The one part's name.</summary>
    const string Whole = "";
    readonly Dictionary<int, SourceNode> nodes = new();
    readonly Dictionary<string, int> byPath = new(StringComparer.Ordinal);
    EcsWorld world;
    int root;
    string onDisk;
    /// <summary>What the file has besides its nodes.</summary>
    JsonObject members = new();

    public override EcsWorld World => world;
    public override int Root => root;

    public PrefabDocument(EditorProject project, string key, string unsaved = null) : base(project, key)
    {
        onDisk = Disk();
        Open(onDisk != null ? PrefabFile.Parse(onDisk) : new PrefabFile { Nodes = [NewNode(1, key[(key.LastIndexOf('/') + 1)..])] });
        // (a new prefab has no file yet: there is something to save)
        if (onDisk != null) saved[Whole] = Text();
        Now(Whole, Text());
        settled = Revision;
        if (unsaved != null) { Open(PrefabFile.Parse(unsaved)); Revision++; }
        Select([]);
    }

    string FilePath => project.Prefabs.PathOf(Key);
    string Disk() => File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;

    // ---------------------------------------------------------------- the file and the world
    void Open(PrefabFile file)
    {
        var parts = project.Prefabs.Resolve(file, Key);
        var fresh = new EcsWorld();
        var ids = new int[parts.Count];
        var made = new Dictionary<int, SourceNode>();
        for (int i = 0; i < ids.Length; i++)
        {
            var part = parts[i];
            int id = ids[i] = fresh.Create();
            fresh.Add<Hierarchy>(id);
            made[id] = SourceNode.Of(part, project.Components);
            foreach (var (name, json) in part.Components)
                if (project.Components.Find(name) is { } type) type.Set(fresh, id, ComponentJson.Read(json, type.Default()));
            if (i > 0) fresh.SetParent(id, ids[part.Parent]);
        }
        // (only now: a file that cannot be read leaves the document as it was)
        world = fresh; root = ids[0]; members = file.Members;
        nodes.Clear(); byPath.Clear();
        foreach (var (id, node) in made) { nodes[id] = node; byPath[node.Path] = id; }
        Transforms.Update(world, root);
    }

    public PrefabFile ToFile() => new()
    {
        Members = members,
        Nodes = SourceNode.Write(World, project.Components, nodes, All()),
    };

    string Text() => ToFile().ToText();

    public override SourceNode NodeOf(int id) => nodes[id];
    public override int Find(string path) => byPath.GetValueOrDefault(path);

    // ---------------------------------------------------------------- changing
    protected override void Touched(int id) { }
    protected override void Moved(int id) => Transforms.Update(World, Root);
    protected override Dictionary<string, string> TakeTouched() => new() { [Whole] = Text() };
    protected override Dictionary<string, string> Restore(Dictionary<string, string> texts) { Open(PrefabFile.Parse(texts[Whole])); return TakeTouched(); }

    // (the tree is changed by way of the file)
    protected override List<List<PrefabNode>> Branches(List<int> tops)
    {
        var file = ToFile();
        return tops.ConvertAll(id => file.Branch(int.Parse(nodes[id].Path)));
    }

    protected override List<string> Make(List<(int Parent, List<PrefabNode> Branch)> branches)
    {
        var file = ToFile();
        int free = file.FreeId();
        var made = new List<string>();
        foreach (var (parent, branch) in branches)
        {
            var copies = PrefabFile.Copies(branch, ref free);
            copies[0].Parent = nodes[parent].Path;
            file.Nodes.AddRange(copies);
            made.Add(copies[0].Id.ToString());
        }
        Open(file);
        return made;
    }

    protected override void Take(List<int> tops)
    {
        var file = ToFile();
        foreach (int id in tops)
            foreach (var n in file.Branch(int.Parse(nodes[id].Path))) file.Nodes.Remove(n);
        Open(file);
    }

    protected override void Replace(int id, PrefabNode node)
    {
        var file = ToFile();
        var branch = file.Branch(int.Parse(nodes[id].Path));
        file.Nodes[file.Nodes.IndexOf(branch[0])] = node;
        foreach (var n in branch) file.Nodes.Remove(n);
        Open(file);
    }

    // ---------------------------------------------------------------- the file
    public override (bool Done, string Say) Save(bool force)
    {
        Settle();
        if (!force && Disk() != onDisk) return (false, $"{Key} was changed outside the editor: SAVE again to overwrite it, or RELOAD");
        try { PrefabFile.SaveText(FilePath, current[Whole]); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (false, "not saved: " + e.Message); }
        Saved(current.ToArray());
        onDisk = Disk();
        return (true, "saved " + FilePath);
    }

    public override string Reload()
    {
        Settle();
        if (Disk() is not { } text) return "no file yet";
        var selected = Selection.ToArray();
        Open(PrefabFile.Parse(text));
        Revision++;
        Select(selected);
        Settle();
        Saved(current.ToArray());
        onDisk = text;
        return "read " + FilePath;
    }

    /// <summary>It has other prefabs inside.</summary>
    public bool Nests => nodes.Values.Any(n => n.Prefab != null);
    public override bool Uses(string prefab) => nodes.Values.Any(n => n.Prefab == prefab);

    public override void Refresh()
    {
        Settle();
        bool dirty = Dirty;
        Again();
        if (!dirty) Saved(current.ToArray());
    }

    void Again()
    {
        var selected = Selection.ToArray();
        Open(PrefabFile.Parse(current[Whole]));
        settled = ++Revision;
        Select(selected);
        Now(Whole, Text());
    }

    /// <summary>A prefab got another key (its files are changed already): this one, or one it uses, then in the undo steps too.</summary>
    public void Renamed(string old, string now)
    {
        Settle();
        if (Key == old) { Key = now; return; }
        // (what the disk should hold is changed as the disk was: a change made outside still shows as one)
        onDisk = PrefabFiles.Renamed(onDisk, old, now);
        Rename(old, now);
        if (Uses(old)) Again();
        else Now(Whole, current[Whole]);
    }

    /// <summary>The file's text with what is not saved yet.</summary>
    public string Now() { Settle(); return current[Whole]; }

    /// <summary>The text to keep when closing unsaved, or null.</summary>
    public string Pending() { Settle(); return Dirty ? current[Whole] : null; }
}
