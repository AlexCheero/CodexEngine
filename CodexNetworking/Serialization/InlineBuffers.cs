using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CodexNetworking.Serialization
{
// Fixed-capacity inline buffers for variable-length unmanaged data inside components (playbook 4.8). BufferN<T> holds N items in
// place plus a count, so it is unmanaged, captured and hashed with its component. Use:
// `ref var route = ref brains[id].Route; route.Add(lane); foreach (ref var l in route.Live()) ...`.
// Choose N and T so that N * sizeof(T) is a multiple of 4 (no gap before Count).
// All follow one pattern: change them together. On the wire the count goes first and only the used items after it ([NetCount];
// Pad is never sent), so an empty buffer costs a few bits. InlineN<T> is the plain array, without a count.

[InlineArray(2)] public struct Inline2<T> where T : unmanaged { T _item; }
/// <summary>Up to 2 items in place and how many are used.</summary>
[StructLayout(LayoutKind.Sequential)] public struct Buffer2<T> where T : unmanaged { public const int Capacity = 2; [NetCount(nameof(Count))] public Inline2<T> Items; [NetRange(0, Capacity)] public int Count; public int Pad; }

[InlineArray(4)] public struct Inline4<T> where T : unmanaged { T _item; }
/// <summary>Up to 4 items in place and how many are used.</summary>
[StructLayout(LayoutKind.Sequential)] public struct Buffer4<T> where T : unmanaged { public const int Capacity = 4; [NetCount(nameof(Count))] public Inline4<T> Items; [NetRange(0, Capacity)] public int Count; public int Pad; }

[InlineArray(6)] public struct Inline6<T> where T : unmanaged { T _item; }
/// <summary>Up to 6 items in place and how many are used.</summary>
[StructLayout(LayoutKind.Sequential)] public struct Buffer6<T> where T : unmanaged { public const int Capacity = 6; [NetCount(nameof(Count))] public Inline6<T> Items; [NetRange(0, Capacity)] public int Count; public int Pad; }

[InlineArray(8)] public struct Inline8<T> where T : unmanaged { T _item; }
/// <summary>Up to 8 items in place and how many are used.</summary>
[StructLayout(LayoutKind.Sequential)] public struct Buffer8<T> where T : unmanaged { public const int Capacity = 8; [NetCount(nameof(Count))] public Inline8<T> Items; [NetRange(0, Capacity)] public int Count; public int Pad; }

[InlineArray(16)] public struct Inline16<T> where T : unmanaged { T _item; }
/// <summary>Up to 16 items in place and how many are used.</summary>
[StructLayout(LayoutKind.Sequential)] public struct Buffer16<T> where T : unmanaged { public const int Capacity = 16; [NetCount(nameof(Count))] public Inline16<T> Items; [NetRange(0, Capacity)] public int Count; public int Pad; }

[InlineArray(24)] public struct Inline24<T> where T : unmanaged { T _item; }
/// <summary>Up to 24 items in place and how many are used.</summary>
[StructLayout(LayoutKind.Sequential)] public struct Buffer24<T> where T : unmanaged { public const int Capacity = 24; [NetCount(nameof(Count))] public Inline24<T> Items; [NetRange(0, Capacity)] public int Count; public int Pad; }

/// <summary>32 items in place, no count, for what keeps its own cursor (a ring).</summary>
[InlineArray(32)] public struct Inline32<T> where T : unmanaged { T _item; }

[InlineArray(40)] public struct Inline40<T> where T : unmanaged { T _item; }
/// <summary>Up to 40 items in place and how many are used.</summary>
[StructLayout(LayoutKind.Sequential)] public struct Buffer40<T> where T : unmanaged { public const int Capacity = 40; [NetCount(nameof(Count))] public Inline40<T> Items; [NetRange(0, Capacity)] public int Count; public int Pad; }

[InlineArray(64)] public struct Inline64<T> where T : unmanaged { T _item; }
/// <summary>Up to 64 items in place and how many are used.</summary>
[StructLayout(LayoutKind.Sequential)] public struct Buffer64<T> where T : unmanaged { public const int Capacity = 64; [NetCount(nameof(Count))] public Inline64<T> Items; [NetRange(0, Capacity)] public int Count; public int Pad; }

[InlineArray(96)] public struct Inline96<T> where T : unmanaged { T _item; }
/// <summary>Up to 96 items in place and how many are used.</summary>
[StructLayout(LayoutKind.Sequential)] public struct Buffer96<T> where T : unmanaged { public const int Capacity = 96; [NetCount(nameof(Count))] public Inline96<T> Items; [NetRange(0, Capacity)] public int Count; public int Pad; }

/// <summary>192 items in place, no count (a table indexed by a content list's place).</summary>
[InlineArray(192)] public struct Inline192<T> where T : unmanaged { T _item; }

public static class Buffers
{
    /// <summary>All 2 slots, used or not.</summary>
    public static Span<T> All<T>(this ref Buffer2<T> b) where T : unmanaged => b.Items;
    /// <summary>The used items, in order.</summary>
    public static Span<T> Live<T>(this ref Buffer2<T> b) where T : unmanaged => ((Span<T>)b.Items)[..b.Count];
    /// <summary>Appends; false (nothing changed) when full.</summary>
    public static bool Add<T>(this ref Buffer2<T> b, in T item) where T : unmanaged { if (b.Count >= 2) return false; b.Items[b.Count++] = item; return true; }
    /// <summary>Removes the item at the index, keeping the order of the rest; the freed slot is cleared.</summary>
    public static void RemoveAt<T>(this ref Buffer2<T> b, int index) where T : unmanaged { Span<T> s = b.Items; s[(index + 1)..b.Count].CopyTo(s[index..]); s[--b.Count] = default; }
    /// <summary>Empties it and clears every slot (cleared bytes keep equal worlds hashing equal).</summary>
    public static void Clear<T>(this ref Buffer2<T> b) where T : unmanaged { ((Span<T>)b.Items).Clear(); b.Count = 0; }

    /// <summary>All 4 slots, used or not.</summary>
    public static Span<T> All<T>(this ref Buffer4<T> b) where T : unmanaged => b.Items;
    /// <summary>The used items, in order.</summary>
    public static Span<T> Live<T>(this ref Buffer4<T> b) where T : unmanaged => ((Span<T>)b.Items)[..b.Count];
    /// <summary>Appends; false (nothing changed) when full.</summary>
    public static bool Add<T>(this ref Buffer4<T> b, in T item) where T : unmanaged { if (b.Count >= 4) return false; b.Items[b.Count++] = item; return true; }
    /// <summary>Removes the item at the index, keeping the order of the rest; the freed slot is cleared.</summary>
    public static void RemoveAt<T>(this ref Buffer4<T> b, int index) where T : unmanaged { Span<T> s = b.Items; s[(index + 1)..b.Count].CopyTo(s[index..]); s[--b.Count] = default; }
    /// <summary>Empties it and clears every slot (cleared bytes keep equal worlds hashing equal).</summary>
    public static void Clear<T>(this ref Buffer4<T> b) where T : unmanaged { ((Span<T>)b.Items).Clear(); b.Count = 0; }

    /// <summary>All 6 slots, used or not.</summary>
    public static Span<T> All<T>(this ref Buffer6<T> b) where T : unmanaged => b.Items;
    /// <summary>The used items, in order.</summary>
    public static Span<T> Live<T>(this ref Buffer6<T> b) where T : unmanaged => ((Span<T>)b.Items)[..b.Count];
    /// <summary>Appends; false (nothing changed) when full.</summary>
    public static bool Add<T>(this ref Buffer6<T> b, in T item) where T : unmanaged { if (b.Count >= 6) return false; b.Items[b.Count++] = item; return true; }
    /// <summary>Removes the item at the index, keeping the order of the rest; the freed slot is cleared.</summary>
    public static void RemoveAt<T>(this ref Buffer6<T> b, int index) where T : unmanaged { Span<T> s = b.Items; s[(index + 1)..b.Count].CopyTo(s[index..]); s[--b.Count] = default; }
    /// <summary>Empties it and clears every slot (cleared bytes keep equal worlds hashing equal).</summary>
    public static void Clear<T>(this ref Buffer6<T> b) where T : unmanaged { ((Span<T>)b.Items).Clear(); b.Count = 0; }

    /// <summary>All 8 slots, used or not.</summary>
    public static Span<T> All<T>(this ref Buffer8<T> b) where T : unmanaged => b.Items;
    /// <summary>The used items, in order.</summary>
    public static Span<T> Live<T>(this ref Buffer8<T> b) where T : unmanaged => ((Span<T>)b.Items)[..b.Count];
    /// <summary>Appends; false (nothing changed) when full.</summary>
    public static bool Add<T>(this ref Buffer8<T> b, in T item) where T : unmanaged { if (b.Count >= 8) return false; b.Items[b.Count++] = item; return true; }
    /// <summary>Removes the item at the index, keeping the order of the rest; the freed slot is cleared.</summary>
    public static void RemoveAt<T>(this ref Buffer8<T> b, int index) where T : unmanaged { Span<T> s = b.Items; s[(index + 1)..b.Count].CopyTo(s[index..]); s[--b.Count] = default; }
    /// <summary>Empties it and clears every slot (cleared bytes keep equal worlds hashing equal).</summary>
    public static void Clear<T>(this ref Buffer8<T> b) where T : unmanaged { ((Span<T>)b.Items).Clear(); b.Count = 0; }

    /// <summary>All 16 slots, used or not.</summary>
    public static Span<T> All<T>(this ref Buffer16<T> b) where T : unmanaged => b.Items;
    /// <summary>The used items, in order.</summary>
    public static Span<T> Live<T>(this ref Buffer16<T> b) where T : unmanaged => ((Span<T>)b.Items)[..b.Count];
    /// <summary>Appends; false (nothing changed) when full.</summary>
    public static bool Add<T>(this ref Buffer16<T> b, in T item) where T : unmanaged { if (b.Count >= 16) return false; b.Items[b.Count++] = item; return true; }
    /// <summary>Removes the item at the index, keeping the order of the rest; the freed slot is cleared.</summary>
    public static void RemoveAt<T>(this ref Buffer16<T> b, int index) where T : unmanaged { Span<T> s = b.Items; s[(index + 1)..b.Count].CopyTo(s[index..]); s[--b.Count] = default; }
    /// <summary>Empties it and clears every slot (cleared bytes keep equal worlds hashing equal).</summary>
    public static void Clear<T>(this ref Buffer16<T> b) where T : unmanaged { ((Span<T>)b.Items).Clear(); b.Count = 0; }

    /// <summary>All 24 slots, used or not.</summary>
    public static Span<T> All<T>(this ref Buffer24<T> b) where T : unmanaged => b.Items;
    /// <summary>The used items, in order.</summary>
    public static Span<T> Live<T>(this ref Buffer24<T> b) where T : unmanaged => ((Span<T>)b.Items)[..b.Count];
    /// <summary>Appends; false (nothing changed) when full.</summary>
    public static bool Add<T>(this ref Buffer24<T> b, in T item) where T : unmanaged { if (b.Count >= 24) return false; b.Items[b.Count++] = item; return true; }
    /// <summary>Removes the item at the index, keeping the order of the rest; the freed slot is cleared.</summary>
    public static void RemoveAt<T>(this ref Buffer24<T> b, int index) where T : unmanaged { Span<T> s = b.Items; s[(index + 1)..b.Count].CopyTo(s[index..]); s[--b.Count] = default; }
    /// <summary>Empties it and clears every slot (cleared bytes keep equal worlds hashing equal).</summary>
    public static void Clear<T>(this ref Buffer24<T> b) where T : unmanaged { ((Span<T>)b.Items).Clear(); b.Count = 0; }

    /// <summary>All 40 slots, used or not.</summary>
    public static Span<T> All<T>(this ref Buffer40<T> b) where T : unmanaged => b.Items;
    /// <summary>The used items, in order.</summary>
    public static Span<T> Live<T>(this ref Buffer40<T> b) where T : unmanaged => ((Span<T>)b.Items)[..b.Count];
    /// <summary>Appends; false (nothing changed) when full.</summary>
    public static bool Add<T>(this ref Buffer40<T> b, in T item) where T : unmanaged { if (b.Count >= 40) return false; b.Items[b.Count++] = item; return true; }
    /// <summary>Removes the item at the index, keeping the order of the rest; the freed slot is cleared.</summary>
    public static void RemoveAt<T>(this ref Buffer40<T> b, int index) where T : unmanaged { Span<T> s = b.Items; s[(index + 1)..b.Count].CopyTo(s[index..]); s[--b.Count] = default; }
    /// <summary>Empties it and clears every slot (cleared bytes keep equal worlds hashing equal).</summary>
    public static void Clear<T>(this ref Buffer40<T> b) where T : unmanaged { ((Span<T>)b.Items).Clear(); b.Count = 0; }

    /// <summary>All 64 slots, used or not.</summary>
    public static Span<T> All<T>(this ref Buffer64<T> b) where T : unmanaged => b.Items;
    /// <summary>The used items, in order.</summary>
    public static Span<T> Live<T>(this ref Buffer64<T> b) where T : unmanaged => ((Span<T>)b.Items)[..b.Count];
    /// <summary>Appends; false (nothing changed) when full.</summary>
    public static bool Add<T>(this ref Buffer64<T> b, in T item) where T : unmanaged { if (b.Count >= 64) return false; b.Items[b.Count++] = item; return true; }
    /// <summary>Removes the item at the index, keeping the order of the rest; the freed slot is cleared.</summary>
    public static void RemoveAt<T>(this ref Buffer64<T> b, int index) where T : unmanaged { Span<T> s = b.Items; s[(index + 1)..b.Count].CopyTo(s[index..]); s[--b.Count] = default; }
    /// <summary>Empties it and clears every slot (cleared bytes keep equal worlds hashing equal).</summary>
    public static void Clear<T>(this ref Buffer64<T> b) where T : unmanaged { ((Span<T>)b.Items).Clear(); b.Count = 0; }

    /// <summary>All 96 slots, used or not.</summary>
    public static Span<T> All<T>(this ref Buffer96<T> b) where T : unmanaged => b.Items;
    /// <summary>The used items, in order.</summary>
    public static Span<T> Live<T>(this ref Buffer96<T> b) where T : unmanaged => ((Span<T>)b.Items)[..b.Count];
    /// <summary>Appends; false (nothing changed) when full.</summary>
    public static bool Add<T>(this ref Buffer96<T> b, in T item) where T : unmanaged { if (b.Count >= 96) return false; b.Items[b.Count++] = item; return true; }
    /// <summary>Removes the item at the index, keeping the order of the rest; the freed slot is cleared.</summary>
    public static void RemoveAt<T>(this ref Buffer96<T> b, int index) where T : unmanaged { Span<T> s = b.Items; s[(index + 1)..b.Count].CopyTo(s[index..]); s[--b.Count] = default; }
    /// <summary>Empties it and clears every slot (cleared bytes keep equal worlds hashing equal).</summary>
    public static void Clear<T>(this ref Buffer96<T> b) where T : unmanaged { ((Span<T>)b.Items).Clear(); b.Count = 0; }
}
}
