using System.Numerics;
using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.DevLink;

// What the editor sees and changes of the game's worlds. A component is known by its type's full name, an entity by its whole handle:
// one that has died since is told from the one that took its slot.
public sealed partial class DevLinkServer
{
    /// <summary>The most rows one answer has; the editor asks for more as they come into view.</summary>
    const int MostRows = 500;

    sealed class WorldView
    {
        public string Name;
        public EcsWorld World;
        public ComponentCatalog Components;
        public PrefabLibrary Prefabs;
        public readonly Dictionary<string, ComponentType> ByName = new(StringComparer.Ordinal);
        public readonly Dictionary<Type, ComponentType> ByType = new();
        /// <summary>By the prefab's entity: a list of thousands asks for the same few again and again.</summary>
        public readonly Dictionary<long, (string Prefab, string Path)> Origins = new();

        /// <summary>A component's type as the link handles it, or null when it holds references.</summary>
        public ComponentType Of(Type type)
        {
            if (ByType.TryGetValue(type, out var known)) return known;
            var made = type.IsGenericType ? null : ComponentType.Of(type);
            if (made != null) ByName[type.FullName] = made;
            return ByType[type] = made;
        }
    }

    readonly List<WorldView> worlds = new();
    readonly HashSet<Type> types = new();

    /// <summary>A world the editor may look into.</summary>
    /// <param name="components">The game's component types: those that can be added. Any other a world has can be seen and changed too, when it holds no references.</param>
    /// <param name="prefabs">To spawn from, and to tell which prefab an entity came from.</param>
    public void Add(string name, EcsWorld world, ComponentCatalog components, PrefabLibrary prefabs = null)
    {
        Remove(name);
        var view = new WorldView { Name = name, World = world, Components = components, Prefabs = prefabs };
        foreach (var type in components.Types) { view.ByName[type.Type.FullName] = type; view.ByType[type.Type] = type; }
        worlds.Add(view);
        tellPlay = true;
    }

    public void Remove(string name)
    {
        worlds.RemoveAll(w => w.Name == name);
        if (watchedWorld?.Name == name) { watchedWorld = null; watched = default; }
    }

    bool DoInWorld(string what, JsonObject ask, JsonObject reply)
    {
        switch (what)
        {
            case "entities": case "entity": case "set": case "remove": case "create": case "delete": case "spawn": case "select": case "watch": break;
            default: return false;
        }
        string named = Text(ask, "world", 200);
        var view = worlds.Find(w => w.Name == named) ?? throw new InvalidDataException($"no world {named}");
        var world = view.World;
        if (world.IsLocked) throw new InvalidOperationException("the link was pumped from inside a tick: call Pump between ticks");
        // (jobs left over by a tick, should there be any)
        if (world.NeedsSync) world.Sync();
        switch (what)
        {
            case "entities": List(view, ask, reply); break;
            case "entity": Describe(view, Entity(ask, "e"), reply); break;
            case "set":
            {
                int id = Entity(ask, "e");
                var type = Component(view, ask);
                var value = ask["value"] as JsonObject ?? throw new InvalidDataException("no value");
                Finite(value);
                // (only the fields sent change: the others are what the game has made of them meanwhile)
                type.Set(world, id, ComponentJson.Read(value, type.Have(world, id) && !type.IsTag ? type.Get(world, id) : type.Default()));
                // (moved at once, also while no tick runs; a body a game keeps for it follows as the game has it)
                if (type.Type == typeof(LocalTransform)) Transforms.Update(world, id);
                break;
            }
            case "remove": { int id = Entity(ask, "e"); var type = Component(view, ask); if (type.Have(world, id)) type.Remove(world, id); break; }
            case "create":
            {
                int parent = ask["parent"]?.GetValue<long>() is { } p && p != 0 ? Entity(ask, "parent") : 0, id = world.Create();
                world.Add(id, new Name { Value = "New" });
                world.Add(id, ComponentMeta<LocalTransform>.GetDefault());
                if (parent != 0) world.SetParent(id, parent);
                reply["e"] = world.GetById(id).Val;
                break;
            }
            case "delete": world.Delete(Entity(ask, "e")); break;
            case "spawn":
            {
                string key = Text(ask, "prefab", 500);
                if (view.Prefabs == null || !view.Prefabs.Keys().Contains(key)) throw new InvalidDataException($"no prefab {key} in this world's library");
                int id = view.Prefabs.Spawn(world, key);
                if (ask["at"] is JsonArray { Count: 3 } at)
                {
                    Finite(at);
                    var place = new Vector3(at[0].GetValue<float>(), at[1].GetValue<float>(), at[2].GetValue<float>());
                    if (!world.Have<LocalTransform>(id)) world.Add(id, ComponentMeta<LocalTransform>.GetDefault());
                    world.Get<LocalTransform>(id).Position = place;
                    Transforms.Update(world, id);
                }
                reply["e"] = world.GetById(id).Val;
                break;
            }
            case "select":
                Picked?.Invoke(world, world.GetById(Entity(ask, "e")), ask["focus"]?.GetValue<bool>() == true);
                break;
            case "watch":
                watchedWorld = null; watchedText = null; watchedDue = 0;
                if (ask["e"]?.GetValue<long>() is not { } wanted || wanted == 0) break;
                watchedEvery = (long)(1000 / Math.Clamp(ask["rate"]?.GetValue<double>() ?? 10, .2, 30));
                (watchedWorld, watched) = (view, new Entity(wanted));
                break;
        }
        return true;

        int Entity(JsonObject from, string name)
        {
            var entity = new Entity(from[name].GetValue<long>());
            return world.IsEntityValid(entity) ? entity.GetId() : throw new InvalidDataException("that entity is not there any more");
        }
    }

    static ComponentType Component(WorldView view, JsonObject ask)
    {
        string name = Text(ask, "component", 500);
        if (view.ByName.TryGetValue(name, out var type) && type.Type != typeof(Hierarchy)) return type;
        throw new InvalidDataException(name == typeof(Hierarchy).FullName ? "the tree is not a component to write" : $"no component {name}");
    }

    /// <summary>JSON may hold numbers no float does (1e999): they would come in as infinity.</summary>
    static void Finite(JsonNode node)
    {
        if (node is JsonObject fields) foreach (var (_, value) in fields) Finite(value);
        else if (node is JsonArray list) foreach (var value in list) Finite(value);
        else if (node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number && !(Math.Abs(v.GetValue<double>()) <= float.MaxValue))
            throw new InvalidDataException("a number out of range");
    }

    // ---------------------------------------------------------------- the list
    void List(WorldView view, JsonObject ask, JsonObject reply)
    {
        var world = view.World;
        long parentHandle = ask["parent"]?.GetValue<long>() ?? 0;
        string text = Text(ask, "text", 200).Trim(), component = Text(ask, "component", 200).Trim();
        int skip = Math.Max(0, ask["skip"]?.GetValue<int>() ?? 0), take = Math.Clamp(ask["take"]?.GetValue<int>() ?? 200, 1, MostRows), at = 0, alive = 0;
        var rows = new JsonArray();
        bool searching = text.Length > 0 || component.Length > 0;
        var having = new List<int>();
        if (component.Length > 0)
            foreach (var type in ComponentMapping.CallDispatchers.Keys) if (type.Name.Contains(component, StringComparison.OrdinalIgnoreCase)) having.Add(ComponentMapping.GetIdForType(type));

        void Row(int id)
        {
            if (at++ < skip || rows.Count >= take) return;
            var row = new JsonObject { ["e"] = world.GetById(id).Val, ["title"] = Title(view, id) };
            if (world.ChildCount(id) is > 0 and var children) row["children"] = children;
            if (OriginOf(view, id, out string prefab, out string path) && path.IndexOf('/') < 0 && (world.ParentOf(id) == 0 || !SamePrefab(view, id))) row["prefab"] = prefab;
            rows.Add(row);
        }

        if (parentHandle != 0)
        {
            var parent = new Entity(parentHandle);
            if (!world.IsEntityValid(parent)) throw new InvalidDataException("that entity is not there any more");
            foreach (int id in world.ChildrenOf(parent.GetId())) Row(id);
        }
        else
        {
            var words = world.LiveAliveWords;
            for (int w = 0; w < words.Length; w++)
                for (ulong bits = words[w]; bits != 0; bits &= bits - 1)
                {
                    int id = (w << 6) + BitOperations.TrailingZeroCount(bits);
                    if (id == 0) continue;
                    alive++;
                    if (!searching) { if (world.ParentOf(id) == 0) Row(id); continue; }
                    if (component.Length > 0 && !HasAny(world, having, id)) continue;
                    if (text.Length > 0 && text != id.ToString() && !Title(view, id).Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
                    Row(id);
                }
            reply["alive"] = alive;
        }
        reply["rows"] = rows;
        reply["total"] = at;
    }

    static bool HasAny(EcsWorld world, List<int> components, int id)
    {
        foreach (int component in components) if (world.Have(component, id)) return true;
        return false;
    }

    /// <summary>Its name, or what it came from, or the first of its components: something to know it by.</summary>
    string Title(WorldView view, int id)
    {
        var world = view.World;
        if (world.Have<Name>(id) && !world.Get<Name>(id).Value.IsEmpty) return world.Get<Name>(id).Value.ToString();
        if (OriginOf(view, id, out string prefab, out string path)) return prefab[(prefab.LastIndexOf('/') + 1)..] + (path.Contains('/') || SamePrefab(view, id) ? " " + path : "");
        world.GetTypesForId(id, types);
        string first = types.Where(t => t != typeof(Hierarchy) && !t.IsGenericType && t != typeof(LocalTransform) && t != typeof(WorldTransform)).Select(t => t.Name).Order(StringComparer.Ordinal).FirstOrDefault();
        return first == null ? $"entity {id}" : $"{first} {id}";
    }

    static bool OriginOf(WorldView view, int id, out string prefab, out string path)
    {
        prefab = path = null;
        if (view.Prefabs == null || !view.World.Have<FromPrefab>(id)) return false;
        var source = view.World.Get<FromPrefab>(id).Source;
        if (view.Origins.TryGetValue(source.Val, out var known)) { (prefab, path) = known; return true; }
        if (!view.Prefabs.TryOrigin(source, out prefab, out path)) return false;
        view.Origins[source.Val] = (prefab, path);
        return true;
    }

    /// <summary>Its parent came from the same prefab: it is a part, not a copy of its own.</summary>
    static bool SamePrefab(WorldView view, int id) =>
        view.World.ParentOf(id) is not 0 and var up && OriginOf(view, id, out string mine, out _) && OriginOf(view, up, out string its, out _) && mine == its;

    // ---------------------------------------------------------------- one entity
    void Describe(WorldView view, int id, JsonObject reply)
    {
        var world = view.World;
        reply["e"] = world.GetById(id).Val;
        reply["title"] = Title(view, id);
        if (world.ParentOf(id) is not 0 and var parent) { reply["parent"] = world.GetById(parent).Val; reply["parentTitle"] = Title(view, parent); }
        if (OriginOf(view, id, out string prefab, out string path)) { reply["prefab"] = prefab; reply["path"] = path; }
        if (world.Have<FromScene>(id)) { var scene = world.Get<FromScene>(id); reply["stable"] = scene.StableId; reply["scene"] = scene.Scene; }
        world.GetTypesForId(id, types);
        var components = new JsonObject();
        var hidden = new List<string>();
        foreach (var type in types.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            if (type == typeof(Hierarchy)) continue;
            if (view.Of(type) is not { } known) { hidden.Add(PipelineStages.NameOf(type)); continue; }
            var value = known.Get(world, id);
            var json = ComponentJson.Write(value) as JsonObject ?? new JsonObject();
            var entry = new JsonObject { ["value"] = json };
            foreach (var field in ComponentJson.FieldsOf(type))
            {
                if (field.FieldType != typeof(Entity)) continue;
                var link = (Entity)field.GetValue(value);
                var links = entry["links"] as JsonObject;
                if (links == null) entry["links"] = links = new JsonObject();
                bool there = world.IsEntityValid(link);
                links[field.Name] = new JsonObject { ["e"] = there ? link.Val : 0, ["title"] = there ? Title(view, link.GetId()) : link.IsNull() ? "none" : "gone" };
            }
            components[type.FullName] = entry;
        }
        reply["components"] = components;
        reply["hidden"] = new JsonArray(hidden.Select(h => (JsonNode)h).ToArray());
    }

    WorldView watchedWorld;
    Entity watched;
    string watchedText;
    long watchedEvery, watchedDue;

    /// <summary>The entity the editor's inspector shows, whenever it is another than was sent last, but not more often than asked for.</summary>
    void Watch(long now)
    {
        if (watchedWorld == null || now < watchedDue) return;
        watchedDue = now + watchedEvery;
        var message = new JsonObject { ["type"] = "entity", ["world"] = watchedWorld.Name, ["e"] = watched.Val };
        bool there = watchedWorld.World.IsEntityValid(watched);
        if (there) Describe(watchedWorld, watched.GetId(), message); else message["gone"] = true;
        string text = message.ToJsonString();
        if (text != watchedText && served.Send(message, spare: true)) watchedText = text;
        if (!there) watchedWorld = null;
    }
}
