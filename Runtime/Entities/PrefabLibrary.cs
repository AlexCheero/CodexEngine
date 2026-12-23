using CodexECS;

namespace CodexEngine.Runtime.Entities;

/// <summary>
/// The prefabs of a folder, by key (the file's path under it without the ending). A prefab is a tree of entities, and it is
/// one in memory too: each, when first asked for, is made in <see cref="World"/>, a world of its own that nothing simulates,
/// where its data is read with the same <c>Get</c>, <c>ChildrenOf</c> and <c>WorldTransform</c> as any entity's.
/// <see cref="Prefab.Spawn(EcsWorld)"/> copies it into a live world.
/// </summary>
public sealed class PrefabLibrary
{
    readonly Dictionary<string, Prefab> loaded = new(StringComparer.Ordinal);
    public readonly string Folder;
    public readonly ComponentCatalog Components;
    public readonly EcsWorld World = new();

    /// <summary>Which component types a copy gets; the others are only read from the prefab. Null: all of them.</summary>
    internal readonly Func<Type, bool> Copied;

    /// <param name="copied">Which component types a spawned copy gets (a game's live state, say); the rest are only read from
    /// the prefab, and an entity with nothing to copy, in it or below it, is not made. Null: everything is copied.</param>
    public PrefabLibrary(string folder, ComponentCatalog components, Func<Type, bool> copied = null) { Folder = Path.GetFullPath(folder); Components = components; Copied = copied; }

    public string PathOf(string key) => Path.Combine(Folder, key.Replace('/', Path.DirectorySeparatorChar) + PrefabFile.Extension);
    public bool Has(string key) => loaded.ContainsKey(key) || File.Exists(PathOf(key));

    /// <summary>It was asked for before, or made.</summary>
    internal bool Loaded(string key) => loaded.ContainsKey(key);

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

    /// <summary>Which prefab a spawned entity's <see cref="FromPrefab"/> means, and which entity of it by its path in the file. For tools: it looks through all that are loaded.</summary>
    public bool TryOrigin(Entity source, out string key, out string path)
    {
        key = path = null;
        if (source.IsNull() || !World.IsEntityValid(source)) return false;
        foreach (var prefab in loaded.Values)
        {
            int at = Array.IndexOf(prefab.Sources, source.GetId());
            if (at < 0) continue;
            (key, path) = (prefab.Key, prefab.Paths[at]);
            return true;
        }
        return false;
    }

    /// <summary>A prefab read and its values worked out: all but its entities, which <see cref="Take"/> makes.</summary>
    internal sealed record Reading(string Key, List<PrefabPart> Parts, List<(ComponentType Type, object Value)>[] Values);

    /// <summary>The slow half of <see cref="Get"/>, from any thread. Null for <paramref name="file"/>: the key's own.</summary>
    internal Reading Read(string key, PrefabFile file, Dictionary<string, PrefabFile> known)
    {
        var parts = Resolve(file ?? PrefabFile.Load(PathOf(key)), key, known);
        return new(key, parts, Prefab.ValuesOf(Components, key, parts, unknown: false));
    }

    /// <summary>The quick half, on the library's thread. One that is loaded already stays.</summary>
    internal Prefab Take(Reading read) => loaded.TryGetValue(read.Key, out var p) ? p : loaded[read.Key] = new Prefab(this, read.Key, read.Parts, read.Values);

    /// <summary>A file with the prefabs in it opened out, level by level: the root first, parents before children, each one's children together.</summary>
    /// <remarks>Reads files only: from any thread.</remarks>
    public List<PrefabPart> Resolve(PrefabFile file, string key) => Resolve(file, key, new(StringComparer.Ordinal));

    /// <summary>The same for several files in turn: a nested prefab's file is read once for all that share <paramref name="read"/>.</summary>
    internal List<PrefabPart> Resolve(PrefabFile file, string key, Dictionary<string, PrefabFile> read) => Resolve(file, [key], read);

    List<PrefabPart> Resolve(PrefabFile file, List<string> within, Dictionary<string, PrefabFile> read)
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
            if (!read.TryGetValue(node.Prefab, out var nested))
            {
                if (!File.Exists(PathOf(node.Prefab))) throw new FileNotFoundException(At($"entity {path} is the prefab {node.Prefab}, which is not there"), PathOf(node.Prefab));
                read[node.Prefab] = nested = PrefabFile.Load(PathOf(node.Prefab));
            }
            var inner = Resolve(nested, [.. within, node.Prefab], read);
            for (int i = 0; i < inner.Count; i++)
            {
                var p = inner[i];
                parents.Add(i == 0 ? node.Parent : inner[p.Parent].Path);
                // (paths are rewritten on the way: a parent comes before its children)
                if (i == 0) { p.Path = path; p.Prefab = node.Prefab; p.Bases.Insert(0, node.Prefab); p.Inside = false; }
                else { p.Path = path + "/" + p.Path; p.Prefab = null; p.Inside = true; }
                p.Base = PrefabPart.Copy(p.Components);
                // (what is lost inside the nested one is for its own file to say)
                p.Lost = null; p.Gone = null;
                parts.Add(p);
            }
            inner[0].Change(node.Components, node.Removed);
            if (node.Inside.Count == 0) continue;
            var byPath = inner.ToDictionary(p => p.Path, StringComparer.Ordinal);
            foreach (var change in node.Inside)
                // (one for an entity the nested prefab no longer has says nothing, and is kept to be told of)
                if (!byPath.TryGetValue(path + "/" + change.Node, out var changed)) (inner[0].Lost ??= new()).Add(change);
                else if (change.Removed.Contains(PrefabChange.Everything)) (inner[0].Gone ??= new()).Add(change.Node);
                else changed.Change(change.Components, change.Removed);
            if (inner[0].Gone is { } gone) LeaveOut(inner, gone, parts, parents);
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

    /// <summary>Takes entities of the nested prefab that was read last, with all below them, out of the parts.</summary>
    static void LeaveOut(List<PrefabPart> inner, List<string> gone, List<PrefabPart> parts, List<string> parents)
    {
        int first = parts.Count - inner.Count;
        var paths = gone.Select(g => inner[0].Path + "/" + g).ToHashSet(StringComparer.Ordinal);
        var above = parents.GetRange(first, inner.Count);
        parts.RemoveRange(first, inner.Count); parents.RemoveRange(first, inner.Count);
        for (int i = 0; i < inner.Count; i++)
        {
            if (paths.Contains(above[i])) paths.Add(inner[i].Path);
            if (paths.Contains(inner[i].Path)) continue;
            parts.Add(inner[i]); parents.Add(above[i]);
        }
    }
}

/// <summary>A prefab ready to spawn.</summary>
public sealed class Prefab
{
    internal readonly struct Part(IComponentDefault[] defaults, BitMask mask, int parent)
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

    internal Prefab(PrefabLibrary library, string key, List<PrefabPart> parts, List<(ComponentType Type, object Value)>[] read = null)
    {
        Key = key;
        Base = parts[0].Prefab;
        Bases = parts[0].Bases.ToArray();
        World = library.World;
        var values = read ?? ValuesOf(library.Components, key, parts, unknown: false);
        Entities = MakeIn(library.World, PartsOf(values, parts));
        Root = Entities[0];
        Transforms.Update(library.World, Root);

        // What becomes an entity when spawned: not the PrefabOnly ones, nor what is below them, nor what has nothing to copy.
        bool link = library.Copied?.Invoke(typeof(FromPrefab)) ?? true;
        var holds = new bool[parts.Count];
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            if (library.Copied != null) values[i].RemoveAll(v => !library.Copied(v.Type.Type));
            holds[i] |= library.Copied == null || values[i].Count > 0;
            if (i > 0 && holds[i] && !library.World.Have<PrefabOnly>(Entities[i])) holds[parts[i].Parent] = true;
        }
        var kept = new List<Part>();
        var paths = new List<string>();
        var sources = new List<int>();
        var to = new int[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            bool skip = i > 0 && (!holds[i] || to[parts[i].Parent] < 0 || library.World.Have<PrefabOnly>(Entities[i]));
            to[i] = skip ? -1 : kept.Count;
            if (skip) continue;
            if (link) values[i].Add((null, new FromPrefab { Source = library.World.GetById(Entities[i]) }));
            kept.Add(Make(values[i], i == 0 ? -1 : to[parts[i].Parent]));
            paths.Add(parts[i].Path);
            sources.Add(Entities[i]);
        }
        Paths = paths.ToArray();
        Sources = sources.ToArray();
        spawned = kept.ToArray();
        below = Group(spawned);
        ids = new int[spawned.Length];
    }

    /// <summary>The components of each part as values. One no assembly has is an error, or left out with <paramref name="unknown"/>.</summary>
    internal static List<(ComponentType Type, object Value)>[] ValuesOf(ComponentCatalog components, string key, List<PrefabPart> parts, bool unknown)
    {
        var values = new List<(ComponentType Type, object Value)>[parts.Count];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = new();
            foreach (var (name, json) in parts[i].Components)
            {
                var type = components.Find(name);
                if (type == null && unknown) continue;
                if (type == null) throw new InvalidDataException($"{key}, entity {parts[i].Path}: no component called {name}");
                try { values[i].Add((type, ComponentJson.Read(json, type.Default()))); }
                catch (Exception e) when (e is InvalidOperationException or FormatException or InvalidDataException or ArgumentOutOfRangeException)
                { throw new InvalidDataException($"{key}, entity {parts[i].Path}, {name}: {e.Message}", e); }
            }
        }
        return values;
    }

    static Part[] PartsOf(List<(ComponentType Type, object Value)>[] values, List<PrefabPart> parts)
    {
        var all = new Part[values.Length];
        for (int i = 0; i < all.Length; i++) all[i] = Make(values[i], parts[i].Parent);
        return all;
    }

    /// <summary>Parts of a file read and ready to be made in a world that is not the library's, without the components no assembly has.</summary>
    internal static Part[] Read(ComponentCatalog components, string key, List<PrefabPart> parts) => PartsOf(ValuesOf(components, key, parts, unknown: true), parts);

    /// <summary>Makes all the parts' entities, none left out, and returns them. With <paramref name="root"/> that entity is the first one.</summary>
    internal static int[] MakeIn(EcsWorld world, Part[] parts, int root = 0)
    {
        var ids = new int[parts.Length];
        Build(world, parts, Group(parts), ids, root);
        return ids;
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

    /// <summary>The same, with an entity that is there already as the root: it gets the components it does not have, and those it has the prefab's values.</summary>
    public void Spawn(EcsWorld world, int root)
    {
        world.AddComponents(root, in spawned[0].Mask);
        Build(world, spawned, in below, ids, root);
    }

    /// <summary>Gives an entity that is there the root's components it does not have, with the prefab's values; those it has keep theirs. Nothing below the root is made.</summary>
    public void Complete(EcsWorld world, int id)
    {
        foreach (var d in spawned[0].Defaults)
        {
            if (world.Have(d.TypeId, id)) continue;
            world.AddComponent(d.TypeId, id);
            d.Apply(world, id);
        }
    }

    /// <summary>The entities the last <see cref="Spawn(EcsWorld)"/> made, the root first, and what each is in the prefab: its path.</summary>
    internal ReadOnlySpan<int> Spawned => ids;
    internal readonly string[] Paths;
    /// <summary>The same in the library's world.</summary>
    internal readonly int[] Sources;

    /// <summary>How many entities a copy is.</summary>
    public int SpawnCount => spawned.Length;

    /// <summary>
    /// Every copy's root starts with this component too: for what a game works out from the prefab when it loads it. One the
    /// prefab itself has stays as it is there. For load time.
    /// </summary>
    public void Give<T>(in T value) where T : struct, IComponent
    {
        ref var root = ref spawned[0];
        if (root.Mask.Check(ComponentMeta<T>.Id)) return;
        var mask = root.Mask;
        mask.Set(ComponentMeta<T>.Id);
        root = new Part([.. root.Defaults, new ComponentDefault<T>(value)], mask, -1);
    }

    static void Build(EcsWorld world, Part[] parts, in BitMask group, int[] ids, int root = 0)
    {
        ids[0] = root != 0 ? root : world.CreateWithComponents(in parts[0].Mask);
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
