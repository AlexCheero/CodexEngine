using System.Runtime.CompilerServices;

namespace CodexEngine.Numbers;

/// <summary>
/// Stable hashes and the random numbers made of them: the same in every process and on every machine, unlike
/// <c>HashCode.Combine</c> or <c>string.GetHashCode</c>. A simulation needs no generator with a state for one decision about one
/// entity: it is <see cref="Roll"/> of (seed, stable id, tick, purpose), the same whatever order or thread asks and after a
/// rollback. The purpose is an enum of the game's own with 32-bit values (each decision its own number; changing one changes
/// every outcome drawn with it). The mixer is the SplitMix64 finaliser.
/// </summary>
public static class Hashing
{
    const ulong Golden = 0x9E3779B97F4A7C15UL;

    /// <summary>The SplitMix64 finaliser.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>A child seed: the same parent and salt always give the same child, different salts unrelated ones.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Of(ulong parent, uint salt) => Mix(parent + Golden * (salt + 1UL));

    /// <summary>FNV-1a 64 over the UTF-16 code units of the text, low byte then high byte. Load time only.</summary>
    public static ulong Text(string s)
    {
        ulong h = 0xCBF29CE484222325UL;
        foreach (char c in s)
        {
            h ^= (byte)c; h *= 0x100000001B3UL;
            h ^= (byte)(c >> 8); h *= 0x100000001B3UL;
        }
        return h;
    }

    /// <summary>FNV-1a 64 over bytes: whether a file is whole, whether two blocks are the same. Not against tampering.</summary>
    public static ulong Bytes(ReadOnlySpan<byte> bytes)
    {
        ulong h = 0xCBF29CE484222325UL;
        foreach (byte b in bytes) { h ^= b; h *= 0x100000001B3UL; }
        return h;
    }

    /// <summary>64 random bits for one decision: what (purpose) about whom (stable id) at which tick, in this session (seed).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Roll<TPurpose>(uint seed, uint stableId, int tick, TPurpose purpose) where TPurpose : unmanaged, Enum =>
        Of(Of(Of(seed, stableId), (uint)tick), Number(purpose));

    /// <summary>A number in [0, 1) for one decision.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Unit<TPurpose>(uint seed, uint stableId, int tick, TPurpose purpose) where TPurpose : unmanaged, Enum =>
        (Roll(seed, stableId, tick, purpose) >> 40) / 16777216f;

    /// <summary>A whole number in [lo, hiExclusive) for one decision; hiExclusive must be above lo.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Range<TPurpose>(uint seed, uint stableId, int tick, TPurpose purpose, int lo, int hiExclusive) where TPurpose : unmanaged, Enum =>
        lo + (int)((Roll(seed, stableId, tick, purpose) >> 33) % (ulong)(hiExclusive - lo));

    /// <summary>A stable id for something a level cell spawns: (cell, kind, index within the cell).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint CellId<TPurpose>(int cellX, int cellZ, TPurpose kind, int index) where TPurpose : unmanaged, Enum =>
        (uint)Of(Of(((ulong)(uint)cellX << 32) | (uint)cellZ, Number(kind)), (uint)index);

    /// <summary>A stable id for something an entity spawns: (parent's stable id, kind, the parent's counter).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ChildId<TPurpose>(uint parent, TPurpose kind, uint counter) where TPurpose : unmanaged, Enum => (uint)Of(Of(parent, Number(kind)), counter);

    // (the size is known when the method is compiled, so nothing of this is left of a 32-bit enum)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint Number<TPurpose>(TPurpose purpose) where TPurpose : unmanaged, Enum =>
        Unsafe.SizeOf<TPurpose>() == 4 ? Unsafe.As<TPurpose, uint>(ref purpose) : Unsafe.SizeOf<TPurpose>() == 2 ? Unsafe.As<TPurpose, ushort>(ref purpose)
        : Unsafe.SizeOf<TPurpose>() == 1 ? Unsafe.As<TPurpose, byte>(ref purpose) : (uint)Unsafe.As<TPurpose, ulong>(ref purpose);
}
