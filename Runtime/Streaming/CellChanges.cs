using System.Runtime.InteropServices;

namespace CodexEngine.Streaming;

/// <summary>
/// The cells a <see cref="WorldStreamer{T}"/> brought in and took out, noted until the simulation acts on them. Cells finish loading in
/// whatever order the workers get to them; a simulation that must run the same every time notes them here from its
/// <see cref="ICellSource{T}.Activate"/> and <see cref="ICellSource{T}.Deactivate"/>, sorts them after the streamer's update and opens and closes
/// them in that order, at a point of the tick it chooses. The payload of a retired cell is still whole: whoever closes it releases it.
/// Only for the thread that calls the streamer's update; allocates nothing once its lists have grown.
/// </summary>
public sealed class CellChanges<T>(int capacity = 64)
{
    readonly List<(CellKey Key, T Cell)> activated = new(capacity), retired = new(capacity);
    static readonly Comparison<(CellKey Key, T Cell)> ByKey = static (a, b) =>
        a.Key.Level != b.Key.Level ? a.Key.Level.CompareTo(b.Key.Level) : a.Key.Z != b.Key.Z ? a.Key.Z.CompareTo(b.Key.Z) : a.Key.X.CompareTo(b.Key.X);

    public void Activate(CellKey key, T cell) => activated.Add((key, cell));
    public void Retire(CellKey key, T cell) => retired.Add((key, cell));

    /// <summary>The cells activated since <see cref="Clear"/>: as they came, or by their keys after <see cref="Sort"/>. One that was retired again meanwhile is in both lists.</summary>
    public ReadOnlySpan<(CellKey Key, T Cell)> Activated => CollectionsMarshal.AsSpan(activated);
    /// <summary>The cells retired since <see cref="Clear"/>.</summary>
    public ReadOnlySpan<(CellKey Key, T Cell)> Retired => CollectionsMarshal.AsSpan(retired);

    /// <summary>Puts both lists in the order of the keys: level, then Z, then X.</summary>
    public void Sort()
    {
        CollectionsMarshal.AsSpan(activated).Sort(ByKey);
        CollectionsMarshal.AsSpan(retired).Sort(ByKey);
    }

    /// <summary>Forgets them, once they were acted on.</summary>
    public void Clear() { activated.Clear(); retired.Clear(); }
}
