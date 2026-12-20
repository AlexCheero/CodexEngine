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
/// neighbour is drawn at another level.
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

    public static ushort[] Indices(int side, int level)
    {
        int step = StepOf(side, level), row = side + 1;
        var list = new List<ushort>();
        void Add(int a, int b, int c) { list.Add((ushort)a); list.Add((ushort)b); list.Add((ushort)c); }
        for (int z = 0; z < side; z += step)
            for (int x = 0; x < side; x += step)
            {
                // (the diagonal of Runtime.Terrains.Terrain)
                int a = z * row + x, b = a + step, d = a + step * row, c = d + step;
                Add(a, c, b); Add(a, d, c);
            }
        for (int k = 0; k < 4 * side; k += step)
        {
            var (x0, z0) = Edge(side, k); var (x1, z1) = Edge(side, k + step);
            int a = z0 * row + x0, b = z1 * row + x1, under = row * row + k, next = row * row + (k + step) % (4 * side);
            Add(a, b, next); Add(a, next, under);
        }
        return list.ToArray();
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
    public static (Vector3 Min, Vector3 Max) Fill(Terrain terrain, TerrainTile tile, int firstX, int firstZ, int side, Span<TerrainPoint> points)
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
        float skirt = SkirtOf(settings, tile.Heights, firstX, firstZ, side);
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
