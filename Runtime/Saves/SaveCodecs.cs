using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CodexECS;

namespace CodexEngine.Saves;

/// <summary>One saved component type: its bytes out of an entity and onto one. Made by <see cref="SaveCodecs"/>.</summary>
public abstract class SaveCodec
{
    /// <summary>The type's full name: what a save file knows the component by.</summary>
    public string Name { get; private protected set; }
    public int Size { get; private protected set; }
    public Type Type { get; private protected set; }
    /// <summary>The attribute that marks the component (a game's own, when it derives one).</summary>
    public SavedAttribute Mark { get; internal set; }
    /// <summary>Its place in <see cref="SaveCodecs.All"/>, which is its number in a file written now.</summary>
    public int Index { get; internal set; }

    public abstract bool Has(EcsWorld world, int id);
    public abstract void Write(EcsWorld world, int id, BinaryWriter w);
    /// <summary>The bytes onto the entity; false (nothing written) when the game's check refuses the value.</summary>
    public abstract bool Read(EcsWorld world, int id, ReadOnlySpan<byte> bytes);
    public abstract void Remove(EcsWorld world, int id);
    /// <summary>The component of <paramref name="from"/> onto <paramref name="to"/> (replacing one there when
    /// <paramref name="overwrite"/>; else only when <paramref name="to"/> has none). Allocates nothing.</summary>
    public abstract void Copy(EcsWorld world, int from, int to, bool overwrite);
}

sealed class SaveCodec<T> : SaveCodec where T : unmanaged
{
    readonly FieldInfo[] handles;
    readonly Func<EcsWorld, object, bool> valid;

    public SaveCodec(Func<EcsWorld, object, bool> valid)
    {
        this.valid = valid;
        Type = typeof(T); Name = Type.FullName; Size = Unsafe.SizeOf<T>();
        handles = Array.FindAll(Type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), f => f.FieldType == typeof(Entity));
    }

    public override bool Has(EcsWorld world, int id) => world.Have<T>(id);
    public override void Remove(EcsWorld world, int id) { if (world.Have<T>(id)) world.Remove<T>(id); }

    public override void Write(EcsWorld world, int id, BinaryWriter w)
    {
        var value = world.Get<T>(id);
        // (handles mean nothing in another world: cleared)
        if (handles.Length > 0)
        {
            object boxed = value;
            foreach (var f in handles) f.SetValue(boxed, default(Entity));
            value = (T)boxed;
        }
        w.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1)));
    }

    public override bool Read(EcsWorld world, int id, ReadOnlySpan<byte> bytes)
    {
        T value = default;
        bytes.CopyTo(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1)));
        if (valid != null && !valid(world, value)) return false;
        if (world.Have<T>(id)) world.Get<T>(id) = value; else world.Add(id, value);
        return true;
    }

    public override void Copy(EcsWorld world, int from, int to, bool overwrite)
    {
        if (!world.Have<T>(from)) return;
        if (!world.Have<T>(to)) world.Add(to, world.Get<T>(from));
        else if (overwrite) world.Get<T>(to) = world.Get<T>(from);
    }
}

/// <summary>
/// Every component marked <see cref="SavedAttribute"/> in some assemblies, in the order of their names. Reflection, so made once at
/// load. A file lists the names and sizes it was written with: a type that has gone or changed size since is skipped on reading and
/// the rest still loads, so a component may be added or dropped without a new save version; one whose meaning changed at the same
/// size needs one.
/// </summary>
public sealed class SaveCodecs
{
    readonly SaveCodec[] all;
    readonly Dictionary<string, SaveCodec> byName = new();
    readonly Dictionary<Type, SaveCodec> byType = new();

    /// <param name="valid">Whether a component read from a file points at content this world has (null: all do). One that does not is
    /// not read, and what the entity had stays. Called at loads only, with the value boxed.</param>
    public SaveCodecs(Func<EcsWorld, object, bool> valid, params Assembly[] assemblies)
    {
        var list = new List<SaveCodec>();
        foreach (var assembly in assemblies)
            foreach (var type in assembly.GetTypes())
            {
                if (!type.IsValueType || type.GetCustomAttribute<SavedAttribute>() is not { } mark) continue;
                var codec = (SaveCodec)Activator.CreateInstance(typeof(SaveCodec<>).MakeGenericType(type), valid);
                codec.Mark = mark;
                list.Add(codec);
            }
        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        all = list.ToArray();
        for (int i = 0; i < all.Length; i++) { all[i].Index = i; byName[all[i].Name] = all[i]; byType[all[i].Type] = all[i]; }
    }

    /// <summary>All of them, by name.</summary>
    public ReadOnlySpan<SaveCodec> All => all;
    public SaveCodec Of<T>() where T : unmanaged => byType[typeof(T)];
    public bool TryFind(string name, out SaveCodec codec) => byName.TryGetValue(name, out codec);

    /// <summary>The ones the game's rule picks, in the same order.</summary>
    public SaveCodec[] Where(Predicate<SaveCodec> pick) => Array.FindAll(all, pick);
}
