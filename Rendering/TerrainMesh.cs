using System.Runtime.InteropServices;
using CodexEngine.Runtime.Terrains;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;

namespace CodexEngine.Rendering;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct TerrainPoint : IVertexType
{
    /// <summary>From the tile's corner; the height is the world's.</summary>
    public Vector3 Position;
    public NormalizedShort4 Normal;
    public Color Weights;
    internal static readonly VertexDeclaration Layout = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.NormalizedShort4, VertexElementUsage.Normal, 0),
        new VertexElement(20, VertexElementFormat.Color, VertexElementUsage.Color, 0));
    readonly VertexDeclaration IVertexType.VertexDeclaration => Layout;
}

/// <summary>
/// The triangles of a patch of ground, worked out without a device. A patch is a square of the tile's cells with a point on each
/// sample, at every level of detail: a coarser one leaves points out. Round it hangs a skirt, which covers the gap where a
/// neighbour is drawn at another level. A patch with cells of its own kind (<see cref="GroundCell"/>) has indices of its own for the finest
/// level, and with something left out of it for the others too: a coarser triangle cannot follow a hole's edge. Finer blocks are
/// a mesh beside it, drawn with the finest level.
/// </summary>
internal static class TerrainMesh
{
    public const int Levels = 4;

    /// <summary>The cells along a patch's side: 32, or the whole of a smaller tile.</summary>
    public static int SideOf(int tileSamples) => Math.Min(32, tileSamples - 1);
    /// <summary>The points of a patch: its samples row by row, then the skirt's round the edge.</summary>
    public static int PointsOf(int side) => (side + 1) * (side + 1) + 4 * side;
    /// <summary>How many cells one quad spans at a level.</summary>
    public static int StepOf(int side, int level) => Math.Min(1 << level, side);

    /// <summary>The point at a place along the edge, 0 to 4 * side, round once.</summary>
    static (int X, int Z) Edge(int side, int at)
    {
        at %= 4 * side;
        int along = at % side;
        return (at / side) switch { 0 => (along, 0), 1 => (side, along), 2 => (side - along, side), _ => (0, side - along) };
    }

    public static ushort[] Indices(int side, int level, bool turned = false)
    {
        int step = StepOf(side, level), row = side + 1;
        var list = new List<ushort>();
        void Add(int a, int b, int c) { list.Add((ushort)a); list.Add((ushort)b); list.Add((ushort)c); }
        for (int z = 0; z < side; z += step)
            for (int x = 0; x < side; x += step)
            {
                // (the diagonal of Runtime.Terrains.Terrain)
                int a = z * row + x, b = a + step, d = a + step * row, c = d + step;
                if (turned) { Add(a, d, b); Add(b, d, c); } else { Add(a, c, b); Add(a, d, c); }
            }
        for (int k = 0; k < 4 * side; k += step)
        {
            var (x0, z0) = Edge(side, k); var (x1, z1) = Edge(side, k + step);
            int a = z0 * row + x0, b = z1 * row + x1, under = row * row + k, next = row * row + (k + step) % (4 * side);
            Add(a, b, next); Add(a, next, under);
        }
        return list.ToArray();
    }

    /// <summary>
    /// The indices of a patch whose cells are not all as the terrain cuts them, at the finest level: without what is hidden, and
    /// (<paramref name="fine"/>) without the cells of finer blocks. Null: the patch has no such cell and the common ones do.
    /// </summary>
    /// <param name="hides">Something is hidden: the patch is drawn so at every level.</param>
    public static ushort[] Own(TerrainSettings settings, TerrainTile tile, int firstX, int firstZ, int side, bool fine, out bool hides)
    {
        hides = false;
        var cells = tile.Cells;
        int across = settings.TileSamples - 1, row = side + 1, block = settings.BlockCells, blocks = settings.BlocksAcross, plain = settings.Turned ? GroundCell.Turned : 0;
        var blocksOfTile = fine ? tile.Detail : null;
        bool own = false;
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                int flags = cells.IsEmpty ? 0 : cells[(firstZ + z) * across + firstX + x];
                hides |= (flags & GroundCell.Hidden) != 0;
                own |= (flags & (GroundCell.Turned | GroundCell.Hidden)) != plain || Finer(x, z);
            }
        if (!own) return null;
        var list = new List<int>(side * side * 6 + 24 * side);
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                if (Finer(x, z)) continue;
                int flags = cells.IsEmpty ? 0 : cells[(firstZ + z) * across + firstX + x], a = z * row + x;
                GroundDetail.Cell(list, a, a + 1, a + row, a + row + 1, (flags & GroundCell.Turned) != 0, (flags & GroundCell.FirstHidden) == 0, (flags & GroundCell.SecondHidden) == 0);
            }
        for (int k = 0; k < 4 * side; k++)
        {
            // (no skirt under what is not drawn; a finer block that is lifted at the edge has its own)
            int along = k % side, way = k / side;
            var (x, z) = way switch { 0 => (along, 0), 1 => (side - 1, along), 2 => (side - 1 - along, side - 1), _ => (0, side - 1 - along) };
            int flags = cells.IsEmpty ? 0 : cells[(firstZ + z) * across + firstX + x];
            if ((flags & EdgeTriangle(way, (flags & GroundCell.Turned) != 0, GroundCell.FirstHidden, GroundCell.SecondHidden)) != 0) continue;
            if (Finer(x, z) && Lifted(settings, tile, firstX + x, firstZ + z, way)) continue;
            var (x0, z0) = Edge(side, k); var (x1, z1) = Edge(side, k + 1);
            int a = z0 * row + x0, b = z1 * row + x1, under = row * row + k, next = row * row + (k + 1) % (4 * side);
            list.Add(a); list.Add(b); list.Add(next); list.Add(a); list.Add(next); list.Add(under);
        }
        return list.ConvertAll(i => (ushort)i).ToArray();

        bool Finer(int x, int z) => blocksOfTile?[(firstZ + z) / block * blocks + (firstX + x) / block] != null;
    }

    /// <summary>Which of a cell's triangles has its side to the north (0), east, south or west: that one's bit.</summary>
    static byte EdgeTriangle(int way, bool turned, byte first, byte second) => way switch { 0 => first, 1 => turned ? second : first, 2 => second, _ => turned ? first : second };

    /// <summary>Whether a finer block has an offset on its side (north, east, south, west), by one of its cells.</summary>
    static bool Lifted(TerrainSettings settings, TerrainTile tile, int cellX, int cellZ, int way)
    {
        var offsets = tile.Detail[cellZ / settings.BlockCells * settings.BlocksAcross + cellX / settings.BlockCells];
        int n = settings.BlockSamples;
        for (int k = 0; k < n; k++) if (offsets[Side(n, way, k)] != 0) return true;
        return false;
    }

    /// <summary>A sample on a side of a finer block, going round as the patch's edge does.</summary>
    static int Side(int n, int way, int k) => way switch { 0 => k, 1 => k * n + n - 1, 2 => (n - 1) * n + n - 1 - k, _ => (n - 1 - k) * n };

    /// <summary>The finer blocks of a patch as one mesh: points of every block one after the other, indices that start from the first of their own block's, and how many indices each has.</summary>
    public static bool Finer(Terrain terrain, TerrainTile tile, int firstX, int firstZ, int side, float skirt, List<TerrainPoint> points, List<int> indices, List<(int Point, int Points, int Index, int Triangles)> blocks)
    {
        points.Clear(); indices.Clear(); blocks.Clear();
        if (tile.Detail == null) return false;
        var settings = terrain.Settings;
        int cells = settings.BlockCells, n = settings.BlockSamples, split = settings.Detail, across = settings.TileSamples - 1, samples = settings.TileSamples;
        float spacing = settings.SpacingMillimetres / 1000f, part = spacing / split;
        for (int bz = firstZ / cells; bz < (firstZ + side) / cells; bz++)
            for (int bx = firstX / cells; bx < (firstX + side) / cells; bx++)
            {
                if (tile.Detail[bz * settings.BlocksAcross + bx] is not { } offsets) continue;
                int first = points.Count, start = indices.Count, fx = bx * cells * split, fz = bz * cells * split;
                int worldX = tile.X * across * split + fx, worldZ = tile.Z * across * split + fz;
                for (int j = 0; j < n; j++)
                    for (int i = 0; i < n; i++)
                    {
                        int ci = Math.Min((fx + i) / split, across - 1), cj = Math.Min((fz + j) / split, across - 1), at = cj * samples + ci;
                        float a = (fx + i - ci * split) / (float)split, b = (fz + j - cj * split) / (float)split;
                        bool turned = tile.Cells.IsEmpty ? settings.Turned : (tile.Cells[cj * across + ci] & GroundCell.Turned) != 0;
                        // (the coarse ground's light, bent by how the offsets rise: where there are none nothing shows)
                        Vector3 n00 = Level(ci, cj), n10 = Level(ci + 1, cj), n01 = Level(ci, cj + 1), n11 = Level(ci + 1, cj + 1);
                        float slopeX = GroundDetail.Blend(n00.X, n10.X, n01.X, n11.X, a, b, turned), slopeZ = GroundDetail.Blend(n00.Z, n10.Z, n01.Z, n11.Z, a, b, turned);
                        slopeX -= (terrain.Offset(worldX + i + 1, worldZ + j) - terrain.Offset(worldX + i - 1, worldZ + j)) * settings.Step / (2 * part);
                        slopeZ -= (terrain.Offset(worldX + i, worldZ + j + 1) - terrain.Offset(worldX + i, worldZ + j - 1)) * settings.Step / (2 * part);
                        points.Add(new TerrainPoint
                        {
                            Position = new((fx + i) * part, (float)(settings.Base + (GroundDetail.CoarseIn(settings, tile, fx + i, fz + j) + offsets[j * n + i]) * (double)settings.Step), (fz + j) * part),
                            Normal = new(new Vector4(Vector3.Normalize(new(slopeX, 1, slopeZ)), 0)),
                            Weights = tile.Weights is not { } w ? new Color(255, 0, 0, 0) : new Color(Weight(w, at, samples, 0, a, b, turned), Weight(w, at, samples, 1, a, b, turned), Weight(w, at, samples, 2, a, b, turned), Weight(w, at, samples, 3, a, b, turned)),
                        });
                    }
                GroundDetail.Cells(settings, tile.Cells, bx * cells, bz * cells, GroundCell.FirstHidden, GroundCell.SecondHidden, indices, 0);
                // The skirt of a side on the patch's edge, where it is lifted from the line the next patch may draw.
                for (int way = 0; way < 4; way++)
                {
                    bool edge = way switch { 0 => bz * cells == firstZ, 1 => (bx + 1) * cells == firstX + side, 2 => (bz + 1) * cells == firstZ + side, _ => bx * cells == firstX };
                    if (!edge || !Lifted(settings, tile, bx * cells, bz * cells, way)) continue;
                    int most = 0, under = points.Count - first;
                    for (int k = 0; k < n; k++) most = Math.Max(most, Math.Abs((int)offsets[Side(n, way, k)]));
                    for (int k = 0; k < n; k++)
                    {
                        var point = points[first + Side(n, way, k)];
                        point.Position.Y -= skirt + most * settings.Step;
                        points.Add(point);
                    }
                    for (int k = 0; k + 1 < n; k++)
                    {
                        int along = k / split, cx = bx * cells + way switch { 0 => along, 1 => cells - 1, 2 => cells - 1 - along, _ => 0 }, cz = bz * cells + way switch { 0 => 0, 1 => along, 2 => cells - 1, _ => cells - 1 - along };
                        int flags = tile.Cells.IsEmpty ? 0 : tile.Cells[cz * across + cx];
                        if ((flags & EdgeTriangle(way, (flags & GroundCell.Turned) != 0, GroundCell.FirstHidden, GroundCell.SecondHidden)) != 0) continue;
                        int a = Side(n, way, k), b = Side(n, way, k + 1);
                        indices.Add(a); indices.Add(b); indices.Add(under + k + 1); indices.Add(a); indices.Add(under + k + 1); indices.Add(under + k);
                    }
                }
                if (indices.Count > start) blocks.Add((first, points.Count - first, start, (indices.Count - start) / 3));
                else points.RemoveRange(first, points.Count - first);
            }
        return blocks.Count > 0;

        // (a normal with its y made 1: what is left is the slope)
        Vector3 Level(int i, int j) { var normal = NormalAt(terrain, tile, i, j); return normal / normal.Y; }
        static int Weight(byte[] w, int at, int samples, int channel, float a, float b, bool turned) =>
            (int)(GroundDetail.Blend(w[at * 4 + channel], w[(at + 1) * 4 + channel], w[(at + samples) * 4 + channel], w[(at + samples + 1) * 4 + channel], a, b, turned) + .5f);
    }

    /// <summary>How far the finer blocks of a patch reach above and below its coarse surface, in metres.</summary>
    static (float Below, float Above) Reach(TerrainSettings settings, TerrainTile tile, int firstX, int firstZ, int side)
    {
        if (tile.Detail == null) return (0, 0);
        int low = 0, high = 0, cells = settings.BlockCells;
        for (int bz = firstZ / cells; bz < (firstZ + side) / cells; bz++)
            for (int bx = firstX / cells; bx < (firstX + side) / cells; bx++)
                if (tile.Detail[bz * settings.BlocksAcross + bx] is { } offsets)
                    foreach (short offset in offsets) { low = Math.Min(low, offset); high = Math.Max(high, offset); }
        return (-low * settings.Step, high * settings.Step);
    }

    /// <summary>How far down the skirt must hang so that no pair of levels, here and beyond the edge, leaves a gap under it.</summary>
    public static float SkirtOf(TerrainSettings settings, ushort[] heights, int firstX, int firstZ, int side)
    {
        int n = settings.TileSamples;
        float most = 0;
        for (int level = 1; level < Levels; level++)
        {
            int step = StepOf(side, level);
            for (int k = 0; k < 4 * side; k += step)
            {
                float from = Sample(k), to = Sample(k + step);
                for (int i = 1; i < step; i++) most = MathF.Max(most, MathF.Abs(Sample(k + i) - (from + (to - from) * i / step)));
            }
        }
        return (2 * most + 1) * settings.Step + .02f * settings.Spacing;

        float Sample(int at) { var (x, z) = Edge(side, at); return heights[(firstZ + z) * n + firstX + x]; }
    }

    /// <summary>Fills a patch's points, and returns the box round them without the skirt.</summary>
    public static (Vector3 Min, Vector3 Max) Fill(Terrain terrain, TerrainTile tile, int firstX, int firstZ, int side, Span<TerrainPoint> points) => Fill(terrain, tile, firstX, firstZ, side, points, out _);

    /// <param name="skirt">How far down it hangs.</param>
    /// <param name="deeper">How much farther than it has to for this terrain alone.</param>
    public static (Vector3 Min, Vector3 Max) Fill(Terrain terrain, TerrainTile tile, int firstX, int firstZ, int side, Span<TerrainPoint> points, out float skirt, float deeper = 0)
    {
        var settings = terrain.Settings;
        int n = settings.TileSamples, row = side + 1;
        float spacing = settings.SpacingMillimetres / 1000f, low = float.MaxValue, high = float.MinValue;
        for (int z = 0; z <= side; z++)
            for (int x = 0; x <= side; x++)
            {
                int i = firstX + x, j = firstZ + z, at = j * n + i;
                float height = settings.HeightOf(tile.Heights[at]);
                low = MathF.Min(low, height); high = MathF.Max(high, height);
                points[z * row + x] = new TerrainPoint
                {
                    Position = new(i * spacing, height, j * spacing), Normal = new(new Vector4(NormalAt(terrain, tile, i, j), 0)),
                    Weights = tile.Weights is { } w ? new Color(w[at * 4], w[at * 4 + 1], w[at * 4 + 2], w[at * 4 + 3]) : new Color(255, 0, 0, 0),
                };
            }
        var (below, above) = Reach(settings, tile, firstX, firstZ, side);
        low -= below; high += above;
        // (an offset on an edge is there only when the blocks on both sides are finer: the neighbour's are known here)
        skirt = SkirtOf(settings, tile.Heights, firstX, firstZ, side) + below + deeper;
        for (int k = 0; k < 4 * side; k++)
        {
            var (x, z) = Edge(side, k);
            ref var point = ref points[row * row + k];
            point = points[z * row + x];
            point.Position.Y -= skirt;
        }
        return (new(firstX * spacing, low, firstZ * spacing), new((firstX + side) * spacing, high, (firstZ + side) * spacing));
    }

    /// <summary>The smooth normal at a sample, from its four neighbours, those in the next tile too where it is loaded.</summary>
    static Vector3 NormalAt(Terrain terrain, TerrainTile tile, int i, int j)
    {
        int n = terrain.Settings.TileSamples, at = j * n + i, here = tile.Heights[at], across = 2, along = 2;
        int west = i > 0 ? tile.Heights[at - 1] : Beyond(-1, 0, ref across), east = i < n - 1 ? tile.Heights[at + 1] : Beyond(1, 0, ref across);
        int north = j > 0 ? tile.Heights[at - n] : Beyond(0, -1, ref along), south = j < n - 1 ? tile.Heights[at + n] : Beyond(0, 1, ref along);
        float rise = terrain.Settings.Step * 1000 / terrain.Settings.SpacingMillimetres;
        return Vector3.Normalize(new(-(east - west) * rise / across, 1, -(south - north) * rise / along));

        // (at the terrain's end the slope is that of the one cell there is)
        int Beyond(int dx, int dz, ref int span)
        {
            if (terrain.TrySample(tile.X * (n - 1) + i + dx, tile.Z * (n - 1) + j + dz, out ushort found)) return found;
            span = 1;
            return here;
        }
    }
}
