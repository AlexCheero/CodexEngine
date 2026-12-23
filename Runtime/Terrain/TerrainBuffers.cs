namespace CodexEngine.Runtime.Terrains;

/// <summary>
/// The grids of tiles that were let go, for the next ones loaded: an editor or a game that flies over a large terrain then makes no new
/// arrays once it has as many as it shows. From any thread.
/// </summary>
public sealed class TerrainBuffers
{
    /// <summary>The most arrays of one size kept.</summary>
    const int Most = 24;
    readonly Dictionary<int, Stack<ushort[]>> heights = new();
    readonly Dictionary<int, Stack<byte[]>> bytes = new();

    /// <summary>An array of that length. What is in it is not cleared.</summary>
    public ushort[] Heights(int length) => Take(heights, length);
    public byte[] Bytes(int length) => Take(bytes, length);

    /// <summary>
    /// Takes a tile's grids back, which is empty then: nobody may have them any more. (The offsets of its finer blocks are left alone: steps of
    /// undo hold those themselves.)
    /// </summary>
    public void Return(TerrainTile tile)
    {
        Give(heights, tile.Heights);
        Give(bytes, tile.Weights); Give(bytes, tile.Cut);
        foreach (var layer in tile.Layers ?? []) Give(bytes, layer);
        tile.Heights = null; tile.Weights = tile.Cut = null; tile.Layers = null; tile.Detail = null;
    }

    static T[] Take<T>(Dictionary<int, Stack<T[]>> from, int length)
    {
        lock (from) return from.TryGetValue(length, out var kept) && kept.TryPop(out var array) ? array : new T[length];
    }

    static void Give<T>(Dictionary<int, Stack<T[]>> to, T[] array)
    {
        if (array == null || array.Length == 0) return;
        lock (to)
        {
            if (!to.TryGetValue(array.Length, out var kept)) to[array.Length] = kept = new();
            if (kept.Count < Most) kept.Push(array);
        }
    }
}
