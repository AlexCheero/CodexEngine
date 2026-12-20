namespace CodexEngine.Runtime.Terrains;

/// <summary>
/// The ground as it is drawn from far away: for each tile another one of the same place with fewer samples, its heights those of the
/// fine one's or lower. It has no layers, no finer blocks and no holes, and nothing stands on it.
/// </summary>
public static class FarGround
{
    /// <summary>The settings of the coarser ground. A tile keeps its size and at least two cells a side, so the last levels of a small one are alike.</summary>
    /// <param name="by">How many of the fine cells' sides one of its is: a power of two.</param>
    public static TerrainSettings Settings(TerrainSettings fine, int by)
    {
        by = Math.Min(by, (fine.TileSamples - 1) / 2);
        return new()
        {
            Spacing = fine.SpacingMillimetres * by / 1000f, Step = fine.Step, Base = fine.Base, TileSamples = (fine.TileSamples - 1) / by + 1,
            Turned = fine.Turned, Materials = fine.Materials, Other = fine.Other,
        };
    }

    /// <summary>A tile for the coarser settings. Its neighbours must be loaded if they are there at all, or their edges do not fit.</summary>
    public static TerrainTile Tile(Terrain fine, TerrainSettings far, TerrainTile tile)
    {
        int cells = fine.Settings.TileSamples - 1, by = cells / (far.TileSamples - 1), n = far.TileSamples;
        var made = new TerrainTile { X = tile.X, Z = tile.Z, Heights = new ushort[n * n], Materials = tile.Materials, Weights = tile.Weights == null ? null : new byte[4 * n * n] };
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int at = j * by * (cells + 1) + i * by;
                made.Heights[j * n + i] = Lowest(fine, tile.X * cells + i * by, tile.Z * cells + j * by, by, tile.Heights[at]);
                if (made.Weights != null) Array.Copy(tile.Weights, 4 * at, made.Weights, 4 * (j * n + i), 4);
            }
        return made;
    }

    /// <summary>The height at a sample, or where something else is drawn in the ground's place the lowest round it: a road then still lies on top.</summary>
    static ushort Lowest(Terrain fine, int x, int z, int by, ushort here)
    {
        bool hidden = false;
        for (int j = z - by; j < z + by && !hidden; j++) for (int i = x - by; i < x + by && !hidden; i++) hidden = (fine.CellAt(i, j) & GroundCell.Hidden) != 0;
        if (!hidden) return here;
        for (int j = z - by; j <= z + by; j++) for (int i = x - by; i <= x + by; i++) if (fine.TrySample(i, j, out ushort other) && other < here) here = other;
        return here;
    }
}
