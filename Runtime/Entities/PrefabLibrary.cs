using CodexECS;

namespace CodexEngine.Runtime.Entities;

/// <summary>
/// The prefabs of a folder, by key (the file's path under it without the ending). A prefab is a tree of entities, and it is
/// one in memory too: each, when first asked for, is made in <see cref="World"/>, a world of its own that nothing simulates,
/// where its data is read with the same <c>Get</c>, <c>ChildrenOf</c> and <c>WorldTransform</c> as any entity's.
/// <see cref="Spawn"/> copies it into a live world.
/// </summary>
public sealed class PrefabLibrary
{
    readonly Dictionary<string, Prefab> loaded = new(StringComparer.Ordinal);
    public readonly string Folder;
    public readonly ComponentCatalog Components;
    public readonly EcsWorld World = new();

    public PrefabLibrary(string folder, ComponentCatalog components) { Folder = Path.GetFullPath(folder); Components = components; }

    public string PathOf(string key) => Path.Combine(Folder, key.Replace('/', Path.DirectorySeparatorChar) + PrefabFile.Extension);
    public bool Has(string key) => loaded.ContainsKey(key) || File.Exists(PathOf(key));

    public string[] Keys()
    {
        if (!Directory.Exists(Folder)) return [];
        var keys = Directory.GetFiles(Folder, "*" + PrefabFile.Extension, SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Folder, f).Replace('\\', '/')[..^PrefabFile.Extension.Length]).ToArray();
        Array.Sort(keys, StringComparer.Ordinal);
        return keys;
    }

    public Prefab Get(string key)
    {
        if (loaded.TryGetValue(key, out var p)) return p;
        return loaded[key] = new Prefab(this, key, Resolve(PrefabFile.Load(PathOf(key)), key));
    }

    /// <summary>A prefab from nodes made in code, in place of one read from a file: nothing is written.</summary>
    public Prefab Make(string key, PrefabFile file) => loaded[key] = new Prefab(this, key, Resolve(file, key));

    /// <summary>Forgets what was read, so changed files are read again. What was spawned stays as it is.</summary>
    public void Reload()
    {
        foreach (var p in loaded.Values) World.Delete(p.Root);
        loaded.Clear();
    }

    public int Spawn(EcsWorld world, string key) => Get(key).Spawn(world);

    /// <summary>A file with the prefabs in it opened out, level by level: the root first, parents before children, each one's children together.</summary>
    public List<PrefabPart> Resolve(PrefabFile file, string key) => Resolve(file, [key]);

    List<PrefabPart> Resolve(PrefabFile file, List<string> within)
    {
        string At(string what) => $"{string.Join(" > ", within)}: {what}";
        var parts = new List<PrefabPart>();
        var parents = new List<string>();
        foreach (var node in file.Nodes)
        {
            var path = node.Id.ToString();
            if (node.Prefab == null)
            {
                var own = new PrefabPart { Path = path };
                own.Change(node.Components, []);
                parts.Add(own); parents.Add(node.Parent);
                continue;
            }
            if (within.Contains(node.Prefab)) throw new InvalidDataException(At($"{node.Prefab} is inside itself"));
            var inner = Resolve(PrefabFile.Load(PathOf(node.Prefab)), [.. within, node.Prefab]);
            for (int i = 0; i < inner.Count; i++)
            {
                var p = inner[i];
                parents.Add(i == 0 ? node.Parent : inner[p.Parent].Path);
                // (paths are rewritten on the way: a parent comes before its children)
                if (i == 0) { p.Path = path; p.Prefab = node.Prefab; p.Bases.Insert(0, node.Prefab); p.Inside = false; }
                else { p.Path = path + "/" + p.Path; p.Prefab = null; p.Inside = true; }
                p.Base = PrefabPart.Copy(p.Components);
                parts.Add(p);
            }
            inner[0].Change(node.Components, node.Removed);
            foreach (var change in node.Inside)
                // (one for an entity the nested prefab no longer has says nothing any more)
                inner.Find(p => p.Path == path + "/" + change.Node)?.Change(change.Components, change.Removed);
        }

        var children = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < parts.Count; i++)
        {
            if (!children.TryGetValue(parents[i], out var list)) children[parents[i]] = list = new();
            list.Add(i);
        }
        if (!children.TryGetValue("", out var roots) || roots.Count != 1) throw new InvalidDataException(At($"{roots?.Count ?? 0} roots, a prefab has one"));
        var order = new List<PrefabPart>(parts.Count);
        parts[roots[0]].Parent = -1;
        order.Add(parts[roots[0]]);
        for (int i = 0; i < order.Count; i++)
            if (children.TryGetValue(order[i].Path, out var below))
                foreach (int c in below) { parts[c].Parent = i; order.Add(parts[c]); }
        if (order.Count != parts.Count) throw new InvalidDataException(At($"{parts.Count - order.Count} entities hang under none of the others"));
        return order;
    }
}

/// <summary>A prefab ready to spawn.</summary>
public sealed class Prefab
{
    readonly struct Part(IComponentDefault[] defaults, BitMask mask, int parent)
    {
        public readonly IComponentDefault[] Defaults = defaults;
        public readonly BitMask Mask = mask;
        /// <summary>Its parent among the spawned parts, or -1.</summary>
        public readonly int Parent = parent;
    }

    public readonly string Key;
    /// <summary>The prefab this one is made from: its root is that one's root with changes. Null for most.</summary>
    public readonly string Base;
    /// <summary><see cref="Base"/>, what that is made from and so on, the nearest first.</summary>
    public readonly string[] Bases;
    readonly Part[] spawned;
    // Everything below the root lies in one allocation group, apart from the roots: a root's big components then do not
    // leave gaps the size of them beside each child.
    readonly BitMask below;
    readonly int[] ids;

    /// <summary>The library's world, where the prefab's entities are.</summary>
    public readonly EcsWorld World;

    /// <summary>The prefab's own root in <see cref="PrefabLibrary.World"/>, and all its entities there, the root first.</summary>
    public readonly int Root;
    public readonly int[] Entities;

    internal Prefab(PrefabLibrary library, string key, List<PrefabPart> parts)
    {
        Key = key;
        Base = parts[0].Prefab;
        Bases = parts[0].Bases.ToArray();
        World = library.World;
        var all = new Part[parts.Count];
        var values = new List<(ComponentType Type, object Value)>[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            values[i] = new();
            foreach (var (name, json) in parts[i].Components)
            {
                var type = library.Components.Find(name) ?? throw new InvalidDataException($"{key}, entity {parts[i].Path}: no component called {name}");
                try { values[i].Add((type, ComponentJson.Read(json, type.Default()))); }
                catch (Exception e) when (e is InvalidOperationException or FormatException or InvalidDataException or ArgumentOutOfRangeException)
                { throw new InvalidDataException($"{key}, entity {parts[i].Path}, {name}: {e.Message}", e); }
            }
            all[i] = Make(values[i], parts[i].Parent);
        }
        Entities = new int[all.Length];
        Build(library.World, all, Group(all), Entities);
        Root = Entities[0];
        Transforms.Update(library.World, Root);

        // What becomes an entity when spawned: not the PrefabOnly ones, nor what is below them.
        var kept = new List<Part>();
        var to = new int[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            bool skip = i > 0 && (to[parts[i].Parent] < 0 || library.World.Have<PrefabOnly>(Entities[i]));
            to[i] = skip ? -1 : kept.Count;
            if (skip) continue;
            values[i].Add((null, new FromPrefab { Source = library.World.GetById(Entities[i]) }));
            kept.Add(Make(values[i], i == 0 ? -1 : to[parts[i].Parent]));
        }
        spawned = kept.ToArray();
        below = Group(spawned);
        ids = new int[spawned.Length];
    }

    static Part Make(List<(ComponentType Type, object Value)> values, int parent)
    {
        var mask = new BitMask();
        var defaults = new IComponentDefault[values.Count];
        for (int i = 0; i < defaults.Length; i++)
        {
            defaults[i] = values[i].Type?.Prototype(values[i].Value) ?? new ComponentDefault<FromPrefab>((FromPrefab)values[i].Value);
            mask.Set(defaults[i].TypeId);
        }
        return new Part(defaults, mask, parent);
    }

    static BitMask Group(Part[] parts)
    {
        var mask = new BitMask();
        mask.Set(ComponentMeta<Hierarchy>.Id);
        for (int i = 1; i < parts.Length; i++) mask.Set(in parts[i].Mask);
        return mask;
    }

    /// <summary>
    /// Makes the prefab's entities in a live world, linked as in the prefab, the children in consecutive slots, and returns
    /// the root. Allocates nothing of its own; not from several threads at once.
    /// </summary>
    public int Spawn(EcsWorld world)
    {
        Build(world, spawned, in below, ids);
        return ids[0];
    }

    static void Build(EcsWorld world, Part[] parts, in BitMask group, int[] ids)
    {
        ids[0] = world.CreateWithComponents(in parts[0].Mask);
        world.CreateConsecutive(ids.AsSpan(1), in group);
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                world.AddComponents(ids[i], in parts[i].Mask);
                world.SetParent(ids[i], ids[parts[i].Parent]);
            }
            foreach (var d in parts[i].Defaults) d.Apply(world, ids[i]);
        }
    }

    /// <summary>A component of the root: the data every copy of the prefab shares.</summary>
    public ref T Get<T>() where T : struct, IComponent => ref World.Get<T>(Root);
    public bool Have<T>() where T : struct, IComponent => World.Have<T>(Root);

    /// <summary>An entity of the prefab by its <see cref="Name"/> (0: none), in <see cref="PrefabLibrary.World"/>. For load time.</summary>
    public int Find(string name)
    {
        var wanted = Symbol.Of(name);
        foreach (int id in Entities) if (World.Have<Name>(id) && World.Get<Name>(id).Value == wanted) return id;
        return 0;
    }
}
