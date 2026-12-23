using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using CodexECS;
using CodexEngine.Numbers;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Saves;

namespace CodexEngine.DevLink;

/// <summary>
/// A world's entities taken over into a newly built run of the game: written before the game ends, read once the next one has set itself up
/// (Docs/PlayInEditor.md). Carried are the components a prefab can hold (<see cref="ComponentCatalog"/>) and those marked
/// <see cref="SavedAttribute"/>, field by field with their names: a field added since has its default, one gone or of another type is left
/// out. Links between entities, the tree, and <see cref="Symbol"/>s are carried as what they mean. What systems make for themselves
/// (bodies, handles, pools) is not: they make it again from the components, as for anything spawned. What a scene spawned
/// (<see cref="FromScene"/>) is not made a second time: its values go onto the same entity of the new run, which has to have loaded that
/// part of the scene. Not a save format: for one developer's next minute.
/// </summary>
public sealed class WorldCarry
{
    const uint Magic = 0x59525243; // "CRRY"
    const int Version = 2;
    /// <summary>More than this many of anything is damage, not a world.</summary>
    const int Most = 1 << 26;

    abstract class Carrier
    {
        public string Name;
        public int Size;
        public FieldPlace[] Places;
        /// <summary>Goes along with an entity that is carried, and is no reason to carry one: its place, worked out or driven.</summary>
        public bool Along;
        public abstract bool Has(EcsWorld world, int id);
        public abstract void Read(EcsWorld world, int id, Span<byte> to);
        public abstract void Write(EcsWorld world, int id, ReadOnlySpan<byte> from);
        public abstract void Default(Span<byte> to);
        public abstract void Remove(EcsWorld world, int id);
    }

    sealed class Carrier<T> : Carrier where T : unmanaged, IComponent
    {
        public Carrier() { Name = typeof(T).FullName; Size = System.Runtime.CompilerServices.Unsafe.SizeOf<T>(); Places = FieldLayout.Of(typeof(T)); }
        public override bool Has(EcsWorld world, int id) => world.Have<T>(id);
        public override void Remove(EcsWorld world, int id) => world.Remove<T>(id);
        public override void Read(EcsWorld world, int id, Span<byte> to) { if (ComponentMeta<T>.IsTag) to.Clear(); else MemoryMarshal.Write(to, in world.Get<T>(id)); }
        public override void Default(Span<byte> to) => MemoryMarshal.Write(to, ComponentMeta<T>.IsTag ? default : ComponentMeta<T>.GetDefault());
        public override void Write(EcsWorld world, int id, ReadOnlySpan<byte> from)
        {
            var value = MemoryMarshal.Read<T>(from);
            if (!world.Have<T>(id)) world.Add(id, value);
            else if (!ComponentMeta<T>.IsTag) world.Get<T>(id) = value;
        }
    }

    readonly EcsWorld world;
    readonly SortedDictionary<string, Carrier> carriers = new(StringComparer.Ordinal);
    readonly IReadOnlyList<ISaved> services;
    readonly PrefabLibrary prefabs;

    /// <param name="components">The game's component types.</param>
    /// <param name="prefabs">The world's library: entities keep which prefab they came from. Null: they lose it.</param>
    /// <param name="services">Services with state that a save keeps; carried the same way.</param>
    /// <param name="carried">Leaves types out: one that holds a handle no other run understands. Null: none.</param>
    /// <param name="marked">Assemblies whose <see cref="SavedAttribute"/> components are carried although no prefab can hold them.</param>
    public WorldCarry(EcsWorld world, ComponentCatalog components, PrefabLibrary prefabs = null, IReadOnlyList<ISaved> services = null, Func<Type, bool> carried = null, params Assembly[] marked)
    {
        this.world = world;
        this.prefabs = prefabs;
        this.services = services ?? [];
        carriers.Add(typeof(WorldTransform).FullName, new Carrier<WorldTransform> { Along = true });
        foreach (var type in components.Types.Select(t => t.Type)
            .Concat(marked.SelectMany(a => a.GetTypes()).Where(t => t.IsValueType && t.IsDefined(typeof(SavedAttribute)) && typeof(IComponent).IsAssignableFrom(t))))
            if (!carriers.ContainsKey(type.FullName) && carried?.Invoke(type) != false)
                carriers.Add(type.FullName, (Carrier)Activator.CreateInstance(typeof(Carrier<>).MakeGenericType(type)));
    }

    // ---------------------------------------------------------------- writing
    /// <summary>Between ticks: all entities with a carried component. Returns how many.</summary>
    public int Save(Stream to)
    {
        var memory = new MemoryStream();
        var w = new BinaryWriter(memory);
        w.Write(Magic); w.Write(Version);
        var all = carriers.Values.ToArray();
        w.Write(all.Length);
        foreach (var c in all)
        {
            w.Write(c.Name); w.Write(c.Size); w.Write(c.Places.Length);
            foreach (var p in c.Places) { w.Write(p.Path); w.Write(p.Type.FullName); w.Write(p.Offset); w.Write(p.Size); }
        }
        var ids = Carried(all);
        w.Write(ids.Count);
        var bytes = new byte[all.Length == 0 ? 0 : all.Max(c => c.Size)];
        foreach (int id in ids)
        {
            w.Write(world.GetById(id).Val);
            int parent = world.ParentOf(id);
            w.Write(parent == 0 ? 0 : world.GetById(parent).Val);
            var from = world.Have<FromScene>(id) ? world.Get<FromScene>(id) : default;
            w.Write(world.Have<FromScene>(id)); w.Write(from.Scene); w.Write(from.StableId);
            string key = "", path = "";
            if (prefabs == null || !world.Have<FromPrefab>(id) || !prefabs.TryOrigin(world.Get<FromPrefab>(id).Source, out key, out path)) key = path = "";
            w.Write(key); w.Write(path);
            w.Write(all.Count(c => c.Has(world, id)));
            for (int i = 0; i < all.Length; i++)
            {
                var c = all[i];
                if (!c.Has(world, id)) continue;
                var value = bytes.AsSpan(0, c.Size);
                c.Read(world, id, value);
                w.Write(i);
                w.Write(value);
                // (a symbol's number is this run's only)
                foreach (var p in c.Places) if (p.Type == typeof(Symbol)) w.Write(MemoryMarshal.Read<Symbol>(value[p.Offset..]).ToString());
            }
        }
        w.Write(services.Count);
        foreach (var service in services)
        {
            var part = new MemoryStream();
            using (var pen = new BinaryWriter(part, Encoding.UTF8, leaveOpen: true)) service.Save(world, pen);
            w.Write(service.SaveKey); w.Write((int)part.Length); w.Write(part.GetBuffer().AsSpan(0, (int)part.Length));
        }
        w.Flush();
        w.Write(Hashing.Bytes(memory.GetBuffer().AsSpan(0, (int)memory.Length)));
        w.Flush();
        to.Write(memory.GetBuffer().AsSpan(0, (int)memory.Length));
        return ids.Count;
    }

    /// <summary>The entities to carry, parents before their children and children in their order; what is above a carried one is with it.</summary>
    List<int> Carried(Carrier[] all)
    {
        var wanted = new HashSet<int>();
        var tops = new List<int>();
        foreach (int id in Alive())
        {
            if (!Wanted(all, id)) continue;
            for (int up = id; up != 0 && wanted.Add(up); up = world.ParentOf(up)) if (world.ParentOf(up) == 0) tops.Add(up);
        }
        var ids = new List<int>(wanted.Count);
        foreach (int top in tops)
        {
            ids.Add(top);
            foreach (int id in world.DescendantsOf(top)) if (wanted.Contains(id)) ids.Add(id);
        }
        return ids;
    }

    bool Wanted(Carrier[] all, int id) => Array.Exists(all, c => !c.Along && c.Has(world, id));

    List<int> Alive()
    {
        var ids = new List<int>();
        var words = world.LiveAliveWords;
        for (int w = 0; w < words.Length; w++)
            for (ulong bits = words[w]; bits != 0; bits &= bits - 1)
                if ((w << 6) + System.Numerics.BitOperations.TrailingZeroCount(bits) is > 0 and var id) ids.Add(id);
        return ids;
    }

    // ---------------------------------------------------------------- reading
    sealed class OldType
    {
        public string Name;
        public int Size;
        public Carrier Now;
        /// <summary>What to copy: from where in the old bytes, to where in the new ones; and the symbols, in the old order (-1: gone).</summary>
        public readonly List<(int From, int To, int Size)> Copies = new();
        public readonly List<int> Symbols = new();
        public readonly List<int> Links = new();
    }

    sealed record Read(long Id, long Parent, (int Scene, int Stable)? Scene, string Prefab, string Path, List<(OldType Type, byte[] Value)> Components);

    /// <summary>
    /// Puts what was carried in the place of what is there: entities the new run made at its start that hold a carried component go, with
    /// what is below them; those of a scene and the others stay. The whole file is read before the world is touched.
    /// </summary>
    /// <returns>What came over and what could not, for a line in the log.</returns>
    /// <exception cref="InvalidDataException">The file is damaged or of another version; the world is as it was.</exception>
    public string Load(Stream from)
    {
        var memory = new MemoryStream();
        from.CopyTo(memory);
        var all = memory.ToArray();
        if (all.Length < 20 || BitConverter.ToUInt64(all, all.Length - 8) != Hashing.Bytes(all.AsSpan(0, all.Length - 8))) throw new InvalidDataException("the state carried over is cut short or changed");
        var r = new BinaryReader(new MemoryStream(all, 0, all.Length - 8, writable: false));
        var lost = new List<string>();
        List<Read> entities;
        OldType[] types;
        var parts = new List<(string Key, byte[] Bytes)>();
        try
        {
            if (r.ReadUInt32() != Magic || r.ReadInt32() != Version) throw new InvalidDataException("the state carried over is of another version of the engine");
            types = new OldType[Count(r)];
            for (int i = 0; i < types.Length; i++) types[i] = ReadType(r, lost);
            entities = new List<Read>();
            for (int n = Count(r); n > 0; n--) entities.Add(ReadEntity(r, types));
            for (int n = Count(r); n > 0; n--) parts.Add((r.ReadString(), Bytes(r, r.ReadInt32())));
        }
        catch (Exception e) when (e is EndOfStreamException or FormatException or ArgumentException or OverflowException or IndexOutOfRangeException) { throw new InvalidDataException("the state carried over is damaged: " + e.Message, e); }

        var carried = carriers.Values.ToArray();
        var ofScenes = new Dictionary<(int, int), int>();
        foreach (int id in Alive())
            if (!world.IsIdValid(id)) continue;
            else if (world.Have<FromScene>(id)) ofScenes[(world.Get<FromScene>(id).Scene, world.Get<FromScene>(id).StableId)] = id;
            else if (Wanted(carried, id)) world.Delete(id);
        // (an entity made at the start may have had one of a scene below it)
        foreach (var (at, id) in ofScenes.ToArray()) if (!world.IsIdValid(id)) ofScenes.Remove(at);

        var now = new Dictionary<long, Entity>(entities.Count);
        var known = types.Where(t => t.Now is { Along: false }).Select(t => t.Now).ToArray();
        int missing = 0;
        foreach (var e in entities)
        {
            int id;
            if (e.Scene is { } place)
            {
                if (!ofScenes.TryGetValue(place, out id)) { missing++; continue; }
                now[e.Id] = world.GetById(id);
                // (taken off while it played; one the old build did not know stays)
                foreach (var c in known) if (c.Has(world, id) && !e.Components.Exists(p => p.Type.Now == c)) c.Remove(world, id);
                continue;
            }
            now[e.Id] = world.GetById(id = world.Create());
            if (e.Parent != 0 && now.TryGetValue(e.Parent, out var parent)) world.SetParent(id, parent.GetId());
            if (Source(e) is { } source) world.Add(id, new FromPrefab { Source = source });
        }
        foreach (var e in entities)
        {
            if (!now.TryGetValue(e.Id, out var entity)) continue;
            int id = entity.GetId();
            foreach (var (type, value) in e.Components)
            {
                foreach (int at in type.Links) MemoryMarshal.Write(value.AsSpan(at), now.GetValueOrDefault(MemoryMarshal.Read<Entity>(value.AsSpan(at)).Val));
                type.Now.Write(world, id, value);
            }
            // (what it hung on is not there: it stays where it was)
            if (e.Parent != 0 && e.Scene == null && world.ParentOf(id) == 0 && world.Have<LocalTransform>(id) && world.Have<WorldTransform>(id))
            {
                var place = world.Get<WorldTransform>(id);
                world.Get<LocalTransform>(id) = new() { Position = place.Position, Rotation = place.Rotation, Scale = place.Scale };
            }
        }
        if (missing > 0) lost.Add($"{missing} entities of scenes, or of parts of them, that are not loaded");
        foreach (var (key, bytes) in parts)
        {
            var service = services.FirstOrDefault(s => s.SaveKey == key);
            if (service == null) { lost.Add("service " + key); continue; }
            using var reader = new BinaryReader(new MemoryStream(bytes));
            try { service.Load(world, reader, 0); }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException) { lost.Add($"service {key} ({e.Message})"); }
        }
        return $"{entities.Count - missing} entities carried over" + (lost.Count > 0 ? "; not: " + string.Join(", ", lost) : "");
    }

    /// <summary>The entity of the prefab world it came from, in this run's library; null when the prefab is gone or changed there.</summary>
    Entity? Source(Read e)
    {
        if (prefabs == null || e.Prefab.Length == 0 || !prefabs.Has(e.Prefab)) return null;
        try
        {
            var prefab = prefabs.Get(e.Prefab);
            int at = Array.IndexOf(prefab.Paths, e.Path);
            return at < 0 ? null : prefabs.World.GetById(prefab.Sources[at]);
        }
        catch (Exception x) when (x is IOException or InvalidDataException or InvalidOperationException) { return null; }
    }

    static int Count(BinaryReader r) => r.ReadInt32() is >= 0 and <= Most and var n ? n : throw new InvalidDataException("a count that makes no sense");
    static byte[] Bytes(BinaryReader r, int size)
    {
        if (size < 0 || size > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException("a length past the end");
        return r.ReadBytes(size);
    }

    OldType ReadType(BinaryReader r, List<string> lost)
    {
        var type = new OldType { Name = r.ReadString(), Size = Count(r) };
        carriers.TryGetValue(type.Name, out type.Now);
        if (type.Now == null) lost.Add(type.Name);
        var there = type.Now?.Places.ToDictionary(p => p.Path, StringComparer.Ordinal);
        for (int n = Count(r); n > 0; n--)
        {
            string path = r.ReadString(), kind = r.ReadString();
            int offset = r.ReadInt32(), size = r.ReadInt32();
            if (offset < 0 || size < 0 || offset + (long)size > type.Size) throw new InvalidDataException($"{type.Name}.{path} lies outside its component");
            bool same = false;
            FieldPlace to = default;
            if (there != null) same = there.TryGetValue(path, out to) && to.Type.FullName == kind && to.Size == size;
            if (there != null && !same) lost.Add($"{type.Name}.{path}");
            if (kind == typeof(Symbol).FullName) type.Symbols.Add(same ? to.Offset : -1);
            else if (same)
            {
                type.Copies.Add((offset, to.Offset, size));
                if (to.Type == typeof(Entity)) type.Links.Add(to.Offset);
            }
        }
        return type;
    }

    static Read ReadEntity(BinaryReader r, OldType[] types)
    {
        var read = new Read(r.ReadInt64(), r.ReadInt64(), Of(r.ReadBoolean(), r.ReadInt32(), r.ReadInt32()), r.ReadString(), r.ReadString(), new());
        static (int, int)? Of(bool scene, int number, int stable) => scene ? (number, stable) : null;
        for (int n = Count(r); n > 0; n--)
        {
            var type = types[r.ReadInt32()];
            var old = Bytes(r, type.Size);
            byte[] value = null;
            if (type.Now != null)
            {
                value = new byte[type.Now.Size];
                type.Now.Default(value);
                foreach (var (from, to, size) in type.Copies) old.AsSpan(from, size).CopyTo(value.AsSpan(to));
                read.Components.Add((type, value));
            }
            foreach (int at in type.Symbols)
            {
                string text = r.ReadString();
                if (at >= 0) MemoryMarshal.Write(value.AsSpan(at), Symbol.Of(text));
            }
        }
        return read;
    }
}
