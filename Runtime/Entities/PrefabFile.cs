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
        return ComponentJson.Text(new JsonObject { ["Version"] = Version, ["Nodes"] = nodes });
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, ToText());
        File.Move(temporary, path, true);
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
