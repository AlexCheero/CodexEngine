using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexEngine.Runtime.Entities;

/// <summary>
/// One entity of a prefab's file. What it is, its name and transform included, is in <see cref="Components"/>; the rest is
/// only its place in the tree. With <see cref="Prefab"/> it stands for another prefab's root, with all below that: then
/// Components holds just the fields that differ here, and <see cref="Inside"/> what differs further down.
/// </summary>
public sealed class PrefabNode
{
    public int Id;
    /// <summary>The path of the entity it hangs under: "4", or "4/2" for entity 2 inside the prefab that entity 4 is; empty for the root.</summary>
    public string Parent = "";
    /// <summary>The other prefab's key, or null.</summary>
    public string Prefab;
    public SortedDictionary<string, JsonObject> Components = new(StringComparer.Ordinal);
    /// <summary>Components the other prefab's root has and this one does not.</summary>
    public List<string> Removed = new();
    public List<PrefabChange> Inside = new();
}

/// <summary>What one entity of a nested prefab has different here.</summary>
public sealed class PrefabChange
{
    /// <summary>In <see cref="Removed"/>: the whole entity is not there, nor what is below it.</summary>
    public const string Everything = "*";

    /// <summary>The entity's path inside the nested prefab.</summary>
    public string Node = "";
    public SortedDictionary<string, JsonObject> Components = new(StringComparer.Ordinal);
    public List<string> Removed = new();
}

/// <summary>A prefab as its file (&lt;key&gt;.prefab.json) has it: entities with their components, parents before children.</summary>
public sealed class PrefabFile
{
    public const string Extension = ".prefab.json";
    public const int Version = 1;
    public List<PrefabNode> Nodes = new();
    /// <summary>What the file has at its top besides the version and the nodes, kept and written back as it was.</summary>
    public JsonObject Members = new();

    /// <summary>In a scene's main file: the id its next new entity takes. Null in a prefab.</summary>
    public int? NextId
    {
        get => Members["NextId"]?.GetValue<int>();
        set { if (value is { } id) Members["NextId"] = id; else Members.Remove("NextId"); }
    }

    public static PrefabFile Load(string path)
    {
        try { return Parse(File.ReadAllText(path)); }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or FormatException) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    public static PrefabFile Parse(string text)
    {
        var root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).AsObject();
        int version = root["Version"]?.GetValue<int>() ?? 0;
        if (version != Version) throw new InvalidDataException($"prefab version {version}, this reads {Version}");
        var file = new PrefabFile();
        foreach (var (name, value) in root) if (name is not ("Version" or "Nodes")) file.Members[name] = value?.DeepClone();
        foreach (var n in root["Nodes"].AsArray())
        {
            var node = new PrefabNode { Id = n["Id"].GetValue<int>(), Parent = n["Parent"]?.GetValue<string>() ?? "", Prefab = n["Prefab"]?.GetValue<string>() };
            Read(n, node.Components, node.Removed);
            if (n["Inside"] is JsonObject inside)
                foreach (var (path, change) in inside)
                {
                    var c = new PrefabChange { Node = path };
                    Read(change, c.Components, c.Removed);
                    node.Inside.Add(c);
                }
            file.Nodes.Add(node);
        }
        return file;
    }

    static void Read(JsonNode from, SortedDictionary<string, JsonObject> components, List<string> removed)
    {
        if (from["Components"] is JsonObject all) foreach (var (name, value) in all) components[name] = (JsonObject)value.DeepClone();
        if (from["Removed"] is JsonArray gone) foreach (var name in gone) removed.Add(name.GetValue<string>());
    }

    static void Write(JsonObject to, SortedDictionary<string, JsonObject> components, List<string> removed)
    {
        var all = new JsonObject();
        foreach (var (name, value) in components) all[name] = value.DeepClone();
        if (all.Count > 0) to["Components"] = all;
        if (removed.Count > 0) to["Removed"] = new JsonArray(removed.Select(r => (JsonNode)r).ToArray());
    }

    public string ToText()
    {
        var nodes = new JsonArray();
        foreach (var n in Nodes)
        {
            var o = new JsonObject { ["Id"] = n.Id };
            if (n.Parent != "") o["Parent"] = n.Parent;
            if (n.Prefab != null) o["Prefab"] = n.Prefab;
            Write(o, n.Components, n.Removed);
            if (n.Inside.Count > 0)
            {
                var inside = new JsonObject();
                foreach (var c in n.Inside) { var change = new JsonObject(); Write(change, c.Components, c.Removed); inside[c.Node] = change; }
                o["Inside"] = inside;
            }
            nodes.Add(o);
        }
        var all = new JsonObject { ["Version"] = Version };
        foreach (var (name, value) in Members) all[name] = value?.DeepClone();
        all["Nodes"] = nodes;
        return ComponentJson.Text(all);
    }

    public void Save(string path) => SaveText(path, ToText());

    /// <summary>Writes a file's text: all of it or, when that fails, nothing.</summary>
    public static void SaveText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, path, true);
    }

    /// <summary>The nodes that are or hang under one of the file's entities, that one first.</summary>
    public List<PrefabNode> Branch(int id)
    {
        var branch = new List<PrefabNode>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in Nodes)   // (parents come first)
            if (n.Id == id || ids.Contains(n.Parent.Split('/')[0])) { branch.Add(n); ids.Add(n.Id.ToString()); }
        return branch;
    }

    /// <summary>Copies of a branch's nodes with ids of their own from <paramref name="free"/> on; what the first hangs under stays.</summary>
    public static List<PrefabNode> Copies(List<PrefabNode> branch, ref int free)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        // (copies: the nodes' text read again)
        var copies = Parse(new PrefabFile { Nodes = branch }.ToText()).Nodes;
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

    /// <summary>
    /// Makes changes as another file has them of this one's entities, where it is nested, part of the nodes themselves. Those
    /// for entities that are not here do nothing.
    /// </summary>
    internal void Lay(List<PrefabChange> changes)
    {
        var byId = Nodes.ToDictionary(n => n.Id.ToString(), StringComparer.Ordinal);
        var gone = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            int cut = change.Node.IndexOf('/');
            if (!byId.TryGetValue(cut < 0 ? change.Node : change.Node[..cut], out var node)) continue;
            if (cut < 0 && change.Removed.Contains(PrefabChange.Everything)) gone.Add(change.Node);
            else if (cut < 0) Lay(node.Components, node.Prefab == null ? null : node.Removed, change);
            else if (node.Inside.Find(c => c.Node == change.Node[(cut + 1)..]) is { } same) Lay(same.Components, same.Removed, change);
            else
            {
                var added = new PrefabChange { Node = change.Node[(cut + 1)..] };
                Lay(added.Components, added.Removed, change);
                node.Inside.Add(added);
            }
        }
        // (parents come first)
        if (gone.Count > 0) Nodes.RemoveAll(n => gone.Contains(n.Id.ToString()) || n.Parent != "" && gone.Contains(n.Parent.Split('/')[0]) && gone.Add(n.Id.ToString()));
    }

    /// <param name="removed">What these components take away from others, or null: they are all there is.</param>
    static void Lay(SortedDictionary<string, JsonObject> components, List<string> removed, PrefabChange change)
    {
        foreach (string name in change.Removed)
        {
            components.Remove(name);
            if (removed != null && !removed.Contains(name)) removed.Add(name);
        }
        foreach (var (name, value) in change.Components)
            if (!components.TryGetValue(name, out var has)) components[name] = (JsonObject)value.DeepClone();
            else foreach (var (field, v) in value) has[field] = v?.DeepClone();
    }

    /// <summary>An id no entity of the file has.</summary>
    public int FreeId() => Nodes.Count == 0 ? 1 : Nodes.Max(n => n.Id) + 1;
}

/// <summary>An entity of a prefab with the nested ones opened out: its components as JSON.</summary>
public sealed class PrefabPart
{
    /// <summary>Its path: the ids down the nesting, "4" or "4/2".</summary>
    public string Path;
    /// <summary>Its parent's index among the parts, or -1.</summary>
    public int Parent;
    /// <summary>The prefab this entity is the root of, where the file nests one, or null.</summary>
    public string Prefab;
    /// <summary>That prefab and the ones its root is made from in turn, the nearest first.</summary>
    public List<string> Bases = new();
    /// <summary>It belongs to a nested prefab (and is not its root).</summary>
    public bool Inside;
    public Dictionary<string, JsonObject> Components = new(StringComparer.Ordinal);
    /// <summary>For an entity of a nested prefab: its components before this file's changes, else null.</summary>
    public Dictionary<string, JsonObject> Base;
    /// <summary>For the root of a nested prefab: this file's changes to entities it does not have (any more). Null: none.</summary>
    public List<PrefabChange> Lost;
    /// <summary>For the root of a nested prefab: the paths in it of the entities this file leaves out. Null: none.</summary>
    public List<string> Gone;

    internal static Dictionary<string, JsonObject> Copy(Dictionary<string, JsonObject> from)
    {
        var to = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (name, value) in from) to[name] = (JsonObject)value.DeepClone();
        return to;
    }

    /// <summary>Lays changes over the components: the fields given, the rest as it was.</summary>
    internal void Change(SortedDictionary<string, JsonObject> components, List<string> removed)
    {
        foreach (var name in removed) Components.Remove(name);
        foreach (var (name, value) in components)
            if (!Components.TryGetValue(name, out var has)) Components[name] = (JsonObject)value.DeepClone();
            else foreach (var (field, v) in value) has[field] = v?.DeepClone();
    }
}
