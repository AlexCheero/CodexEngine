using System.Text.Json.Nodes;
using CodexECS;

namespace CodexEngine.Runtime.Entities;

/// <summary>
/// What is kept about an entity opened from a prefab or scene file besides its components: where it came from in the file.
/// With it the file can be written back from the entities.
/// </summary>
public sealed class SourceNode
{
    public string Path;
    /// <summary>The prefab it is the root of, when it is one nested here.</summary>
    public string Prefab;
    /// <summary>Part of a nested prefab: its components can be changed here, the tree it is in cannot.</summary>
    public bool Inside;
    /// <summary>The nested prefab's own components, to tell what is changed here; null for this file's entities.</summary>
    public Dictionary<string, JsonObject> Base;
    /// <summary>
    /// For the root of a nested prefab: changes to entities it no longer has, or null. They do nothing, and are written back
    /// until they are taken out here: should the entity come back, so does its change.
    /// </summary>
    public List<PrefabChange> Lost;
    /// <summary>For the root of a nested prefab: the paths in it of entities left out here, or null.</summary>
    public List<string> Gone;
    /// <summary>
    /// In a scene: the file of the generated layer this is (<see cref="Inside"/> is false then) or is part of, where the scene
    /// nests that to keep changes to it. Null for all else.
    /// </summary>
    public string Layer;
    /// <summary>On the topmost entities of a layer that is cut into cells: the file they are from. It stays theirs wherever they stand.</summary>
    public string Part;
    /// <summary>Components no loaded assembly has, kept as they were read.</summary>
    public Dictionary<string, JsonObject> Unknown = new(StringComparer.Ordinal);

    public static SourceNode Of(PrefabPart part, ComponentCatalog components)
    {
        var node = new SourceNode { Path = part.Path, Prefab = part.Prefab, Inside = part.Inside, Lost = part.Lost, Gone = part.Gone };
        foreach (var (name, json) in part.Components)
            if (components.Find(name) == null) node.Unknown[name] = (JsonObject)json.DeepClone();
        if (part.Base == null) return node;
        // (written the way ours are, so equal values compare equal)
        node.Base = new(StringComparer.Ordinal);
        foreach (var (name, json) in part.Base)
            node.Base[name] = components.Find(name) is { } type ? ComponentJson.Write(ComponentJson.Read(json, type.Default())).AsObject() : json;
        return node;
    }

    /// <summary>An entity's components as JSON, the unknown ones too.</summary>
    public SortedDictionary<string, JsonObject> ComponentsOf(EcsWorld world, int id, ComponentCatalog components)
    {
        var all = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var type in components.Types) if (type.Have(world, id)) all[type.Name] = ComponentJson.Write(type.Get(world, id)).AsObject();
        foreach (var (name, json) in Unknown) all[name] = (JsonObject)json.DeepClone();
        return all;
    }

    /// <summary>What components differ from others: the fields changed, the components added, and those removed.</summary>
    public static void Differences(Dictionary<string, JsonObject> was, SortedDictionary<string, JsonObject> now, SortedDictionary<string, JsonObject> changed, List<string> removed)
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

    /// <summary>
    /// The nodes of a file from live entities, parents before children. Those of a nested prefab become changes of its node,
    /// so its root has to be among <paramref name="ids"/> too.
    /// </summary>
    public static List<PrefabNode> Write(EcsWorld world, ComponentCatalog catalog, IReadOnlyDictionary<int, SourceNode> nodes, IEnumerable<int> ids) =>
        Write(ids.Select(id => (nodes[id], world.ParentOf(id) is not 0 and var parent ? nodes[parent].Path : "", nodes[id].ComponentsOf(world, id, catalog))));

    /// <summary>The same from entities' components, each with its parent's path.</summary>
    internal static List<PrefabNode> Write(IEnumerable<(SourceNode Node, string Parent, SortedDictionary<string, JsonObject> Components)> entities)
    {
        var written = new List<PrefabNode>();
        var nested = new Dictionary<string, PrefabNode>(StringComparer.Ordinal);
        var lost = new List<(PrefabNode, List<PrefabChange>)>();
        foreach (var (node, parent, components) in entities)
        {
            if (node.Inside)
            {
                int cut = node.Path.IndexOf('/');
                var change = new PrefabChange { Node = node.Path[(cut + 1)..] };
                Differences(node.Base, components, change.Components, change.Removed);
                if (change.Components.Count + change.Removed.Count > 0) nested[node.Path[..cut]].Inside.Add(change);
                continue;
            }
            var to = new PrefabNode { Id = int.Parse(node.Path), Parent = parent, Prefab = node.Prefab };
            if (node.Prefab == null) to.Components = components;
            else { Differences(node.Base, components, to.Components, to.Removed); nested[node.Path] = to; }
            written.Add(to);
            if (node.Lost != null) lost.Add((to, node.Lost));
            if (node.Gone != null) lost.Add((to, node.Gone.ConvertAll(g => new PrefabChange { Node = g, Removed = { PrefabChange.Everything } })));
        }
        // (after the others, whichever order the file had)
        foreach (var (to, changes) in lost) to.Inside.AddRange(changes);
        return written;
    }
}
