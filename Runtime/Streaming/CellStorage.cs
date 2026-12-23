namespace CodexEngine.Streaming;

/// <summary>
/// Large things cells hold (their arrays, above all) that no cell holds any more, for the next loads to fill again, so that
/// streaming allocates no such storage once warm. A streamer's workers take them while the simulation gives them back: any thread may call.
/// </summary>
/// <param name="most">At most this many wait; what is given back beyond them is left to the collector.</param>
public sealed class CellStorage<T>(int most) where T : class
{
    readonly Stack<T> free = new();

    /// <summary>The one given back last, or null: there is none, make one.</summary>
    public T Take() { lock (free) return free.Count > 0 ? free.Pop() : null; }

    /// <summary>Gives one back that nobody uses any more.</summary>
    public void Return(T item) { lock (free) if (free.Count < most) free.Push(item); }

    /// <summary>How many wait, and what they hold as <paramref name="size"/> measures it (for an overlay or a check).</summary>
    public (long Bytes, int Count) Measure(Func<T, long> size)
    {
        long bytes = 0;
        lock (free) { foreach (var item in free) bytes += size(item); return (bytes, free.Count); }
    }
}
