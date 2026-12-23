using System.Runtime.InteropServices;

namespace CodexEngine.Runtime.Terrains;

/// <summary>How the finer cells of a tile lie in its coarse ones, for what draws the ground and what collides with it; and the diagonals that fit a shape best.</summary>
public static class GroundDetail
{
    /// <summary>Whether the first and the second triangle of fine cell (p, q) of a cell lie in the cell's first one: by their middles, in thirds of a fine cell.</summary>
    public static (bool First, bool Second) InFirst(bool turned, int split, int p, int q) =>
        turned ? (3 * (p + q) + 2 <= 3 * split, 3 * (p + q) + 4 <= 3 * split) : (3 * p + 2 >= 3 * q + 1, 3 * p + 1 >= 3 * q + 2);

    /// <summary>The offset at a fine sample of a tile's own, 0 to its cells times the split; 0 where the tile is not finer.</summary>
    public static short OffsetIn(TerrainSettings settings, TerrainTile tile, int i, int j)
    {
        if (tile.Detail == null) return 0;
        int span = settings.BlockSamples - 1, across = settings.BlocksAcross;
        for (int k = 0; k < 4; k++)
        {
            int bx = i / span - (k & 1), bz = j / span - (k >> 1), li = i - bx * span, lj = j - bz * span;
            if (bx >= 0 && bz >= 0 && bx < across && bz < across && li <= span && lj <= span && tile.Detail[bz * across + bx] is { } offsets) return offsets[lj * (span + 1) + li];
        }
        return 0;
    }

    /// <summary>The coarse surface at a fine sample of a tile's own, in steps, on the cell it is in (the last one on the far edge).</summary>
    public static float CoarseIn(TerrainSettings settings, TerrainTile tile, int i, int j)
    {
        int split = settings.Detail, n = settings.TileSamples, ci = Math.Min(i / split, n - 2), cj = Math.Min(j / split, n - 2), at = cj * n + ci;
        float a = (i - ci * split) / (float)split, b = (j - cj * split) / (float)split;
        var h = tile.Heights;
        var cells = tile.Cells;
        bool turned = cells.IsEmpty ? settings.Turned : (cells[cj * (n - 1) + ci] & GroundCell.Turned) != 0;
        return Blend(h[at], h[at + 1], h[at + n], h[at + n + 1], a, b, turned);
    }

    /// <summary>What a cell's corners give at a place in it (0 to 1), as its triangles do.</summary>
    public static float Blend(float v00, float v10, float v01, float v11, float a, float b, bool turned) =>
        turned ? a + b <= 1 ? v00 * (1 - a - b) + v10 * a + v01 * b : v11 * (a + b - 1) + v01 * (1 - a) + v10 * (1 - b)
        : a >= b ? v00 * (1 - a) + v10 * (a - b) + v11 * b : v00 * (1 - b) + v01 * (b - a) + v11 * a;

    /// <summary>
    /// Cuts each cell along the diagonal whose middle is nearer to the smooth surface through the samples round it, so that ridges and
    /// valleys run along the cut instead of across it; where both are as near, the terrain's own. Into the first painted layer of diagonals.
    /// Returns how many cells changed.
    /// </summary>
    public static int FitDiagonals(Terrain terrain)
    {
        // (it changes no height: one tile does not depend on what was done to another)
        int changed = 0;
        foreach (var (x, z) in terrain.Tiles.Select(t => (t.X, t.Z)).ToArray()) changed += FitDiagonals(terrain, x, z);
        return changed;
    }

    /// <summary>The same for one loaded tile. Those beside it must be loaded too: where one is not, the ground is taken to go on as steep.</summary>
    public static int FitDiagonals(Terrain terrain, int tileX, int tileZ)
    {
        var settings = terrain.Settings;
        var declared = Array.Find(settings.Layers, l => l.Shape == TerrainLayerSettings.Diagonals && !l.Derived) ?? throw new InvalidOperationException($"the terrain has no layer with \"Shape\": \"{TerrainLayerSettings.Diagonals}\" to paint");
        var layer = terrain.Layer(declared.Name);
        int cells = settings.TileSamples - 1, changed = 0;
        for (int z = tileZ * cells; z < (tileZ + 1) * cells; z++)
            for (int x = tileX * cells; x < (tileX + 1) * cells; x++)
            {
                // A cubic through four samples is, in its middle, 9/16 of the inner two less 1/16 of the outer two.
                double middle = 0;
                for (int j = -1; j <= 2; j++) for (int i = -1; i <= 2; i++) middle += (i is 0 or 1 ? 9 : -1) * (j is 0 or 1 ? 9 : -1) * Sample(x, z, i, j) / 256.0;
                double plain = Math.Abs((Sample(x, z, 0, 0) + Sample(x, z, 1, 1)) / 2.0 - middle), turned = Math.Abs((Sample(x, z, 1, 0) + Sample(x, z, 0, 1)) / 2.0 - middle);
                bool other = settings.Turned ? plain < turned - .25 : turned < plain - .25;
                layer.TryCell(x, z, out byte was);
                if (was != 0 == other) continue;
                layer.SetCell(x, z, other ? (byte)1 : (byte)0);
                changed++;
            }
        return changed;

        // (beyond the ground's end it goes on as steep)
        double Sample(int x, int z, int i, int j)
        {
            if (terrain.TrySample(x + i, z + j, out ushort there)) return there;
            int ni = Math.Clamp(i, 0, 1), nj = Math.Clamp(j, 0, 1);
            terrain.TrySample(x + ni, z + nj, out ushort near);
            terrain.TrySample(x + (i == ni ? ni : 1 - ni), z + (j == nj ? nj : 1 - nj), out ushort far);
            return 2.0 * near - far;
        }
    }

    // ---------------------------------------------------------------- collision
    /// <summary>
    /// A tile's collision in metres from its corner, made on any thread: a field of heights when its cells are all cut one way and
    /// nothing is missing or finer, else a mesh. Null: there is nothing left of it.
    /// </summary>
    public static PreparedShape Shape(TerrainSettings settings, TerrainTile tile)
    {
        byte[] cut = Terrain.CutOf(settings, tile);
        int n = settings.TileSamples, cells = n - 1;
        float spacing = settings.SpacingMillimetres / 1000f;
        const byte Matters = GroundCell.Turned | GroundCell.Open;
        int first = cut == null ? 0 : cut[0] & Matters;
        bool even = tile.Detail == null && n >= 4 && (first & GroundCell.Open) == 0;
        if (cut != null) foreach (byte cell in cut) even &= (cell & Matters) == first;
        if (even)
        {
            var heights = new float[n * n];
            for (int i = 0; i < heights.Length; i++) heights[i] = settings.HeightOf(tile.Heights[i]);
            return PreparedShape.HeightField(heights, n, spacing, first == GroundCell.Turned);
        }

        var positions = new List<float>(3 * n * n);
        var indices = new List<int>(6 * cells * cells);
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) { positions.Add(i * spacing); positions.Add(settings.HeightOf(tile.Heights[j * n + i])); positions.Add(j * spacing); }
        int side = settings.BlockCells, across = settings.BlocksAcross, split = settings.Detail;
        for (int j = 0; j < cells; j++)
            for (int i = 0; i < cells; i++)
            {
                if (tile.Detail?[j / side * across + i / side] != null) continue;
                int flags = cut?[j * cells + i] ?? 0, a = j * n + i;
                Cell(indices, a, a + 1, a + n, a + n + 1, (flags & GroundCell.Turned) != 0, (flags & GroundCell.FirstOpen) == 0, (flags & GroundCell.SecondOpen) == 0);
            }
        for (int block = 0; block < tile.Detail?.Length; block++)
        {
            if (tile.Detail[block] is not { } offsets) continue;
            int fine = settings.BlockSamples, bi = block % across * side, bj = block / across * side, from = positions.Count / 3;
            for (int j = 0; j < fine; j++)
                for (int i = 0; i < fine; i++)
                {
                    positions.Add((bi + i / (float)split) * spacing);
                    positions.Add((float)(settings.Base + (CoarseIn(settings, tile, bi * split + i, bj * split + j) + offsets[j * fine + i]) * (double)settings.Step));
                    positions.Add((bj + j / (float)split) * spacing);
                }
            Cells(settings, cut, bi, bj, GroundCell.FirstOpen, GroundCell.SecondOpen, indices, from);
        }
        return PreparedShape.Mesh(CollectionsMarshal.AsSpan(positions), CollectionsMarshal.AsSpan(indices), 1e-6f);
    }

    /// <summary>The triangles of a finer block whose points begin at <paramref name="from"/>, without those of coarse triangles that have the bits.</summary>
    /// <param name="cellX">The block's first cell in the tile.</param>
    public static void Cells(TerrainSettings settings, ReadOnlySpan<byte> cut, int cellX, int cellZ, byte first, byte second, List<int> indices, int from)
    {
        int split = settings.Detail, side = settings.BlockCells, fine = settings.BlockSamples, cells = settings.TileSamples - 1;
        for (int j = 0; j < side; j++)
            for (int i = 0; i < side; i++)
            {
                int flags = cut.IsEmpty ? 0 : cut[(cellZ + j) * cells + cellX + i];
                bool turned = (flags & GroundCell.Turned) != 0, one = (flags & first) == 0, two = (flags & second) == 0;
                for (int q = 0; q < split; q++)
                    for (int p = 0; p < split; p++)
                    {
                        int a = from + (j * split + q) * fine + i * split + p;
                        var (inFirst, secondInFirst) = InFirst(turned, split, p, q);
                        Cell(indices, a, a + 1, a + fine, a + fine + 1, turned, inFirst ? one : two, secondInFirst ? one : two);
                    }
            }
    }

    /// <summary>A cell's triangles that are there, facing up. Its corners: (i, j), (i + 1, j), (i, j + 1), (i + 1, j + 1).</summary>
    public static void Cell(List<int> indices, int a, int b, int d, int c, bool turned, bool first, bool second)
    {
        if (first) { indices.Add(a); indices.Add(turned ? d : c); indices.Add(b); }
        if (second) { indices.Add(turned ? b : a); indices.Add(d); indices.Add(c); }
    }
}
