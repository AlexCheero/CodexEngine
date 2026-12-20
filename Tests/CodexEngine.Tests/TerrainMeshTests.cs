using CodexEngine.Rendering;
using CodexEngine.Runtime.Terrains;
using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

/// <summary>The triangles the ground is drawn with, at every level of detail, without a device.</summary>
static class TerrainMeshTests
{
    static TerrainPoint[] Patch(Terrain terrain, int tileX, int tileZ, int px, int pz, out Vector3 min, out Vector3 max)
    {
        var points = new TerrainPoint[TerrainMesh.PointsOf(32)];
        (min, max) = TerrainMesh.Fill(terrain, terrain.Tile(tileX, tileZ), px * 32, pz * 32, 32, points);
        return points;
    }

    [Test]
    public static void TheFinestLevelIsTheSurface()
    {
        var terrain = TerrainSurfaceTests.Hills();
        var points = Patch(terrain, -1, 0, 1, 1, out var min, out var max);
        var indices = TerrainMesh.Indices(32, 0);
        var random = new Random(2);
        float size = terrain.Settings.TileSize;
        for (int t = 0; t < 32 * 32 * 2; t++)
        {
            var a = points[indices[t * 3]].Position; var b = points[indices[t * 3 + 1]].Position; var c = points[indices[t * 3 + 2]].Position;
            float u = random.NextSingle(), v = random.NextSingle();
            if (u + v > 1) (u, v) = (1 - u, 1 - v);
            var p = a + (b - a) * u + (c - a) * v;
            Check.That(terrain.TryHeight(p.X - size, p.Z, out float height) && MathF.Abs(height - p.Y) < .005f, $"triangle {t} is {p.Y - height} m off");
            Check.That(p.Y >= min.Y - .001f && p.Y <= max.Y + .001f, "inside the box");
        }
    }

    /// <summary>Each level covers the patch once, uses only points it has, and fits 16 bits.</summary>
    [Test]
    public static void EveryLevelCoversThePatch()
    {
        foreach (int side in new[] { 2, 8, 32 })
            for (int level = 0; level < TerrainMesh.Levels; level++)
            {
                var indices = TerrainMesh.Indices(side, level);
                int step = TerrainMesh.StepOf(side, level), quads = side / step, row = side + 1;
                Check.That(indices.Length == (quads * quads * 2 + 4 * quads * 2) * 3 && indices.All(i => i < TerrainMesh.PointsOf(side)), $"side {side} level {level}");
                long area = 0;
                for (int t = 0; t < quads * quads * 2; t++)
                {
                    (int x, int z) P(int i) => (indices[t * 3 + i] % row, indices[t * 3 + i] / row);
                    var (a, b, c) = (P(0), P(1), P(2));
                    long twice = (b.x - a.x) * (c.z - a.z) - (b.z - a.z) * (c.x - a.x);
                    Check.That(twice < 0, "all turned one way");
                    area -= twice;
                }
                Check.That(area == 2 * side * side, "no overlap and no hole");
            }
    }

    /// <summary>Where two patches meet, at any two levels, the skirts reach below the other's edge: no gap shows.</summary>
    [Test]
    public static void SkirtsCloseTheCracks()
    {
        var terrain = TerrainSurfaceTests.Hills();
        // (beside each other inside a tile, and in two tiles)
        foreach (var (left, right) in new[] { ((0, 0), (1, 0)), ((-1, 1), (0, 1)) })
        {
            (int, int) TileOf(int p) => p < 0 ? (-1, p + 2) : (0, p);
            var (lt, lp) = TileOf(left.Item1); var (rt, rp) = TileOf(right.Item1);
            var west = Patch(terrain, lt, 0, lp, left.Item2, out _, out _); var east = Patch(terrain, rt, 0, rp, right.Item2, out _, out _);
            for (int one = 0; one < TerrainMesh.Levels; one++)
                for (int two = 0; two < TerrainMesh.Levels; two++)
                    for (float z = 0; z < 32; z += .25f)
                    {
                        var (a, underA) = Edge(west, one, 32, z); var (b, underB) = Edge(east, two, 0, z);
                        Check.That(a >= b ? underA < b : underB < a, $"levels {one} and {two} at {z}: {a} down to {underA}, {b} down to {underB}");
                    }
        }

        // (the edge at a column of the patch, and the skirt's lower end, as drawn at a level)
        static (float Top, float Under) Edge(TerrainPoint[] points, int level, int x, float z)
        {
            int step = TerrainMesh.StepOf(32, level), from = (int)z / step * step, ring = 33 * 33;
            float t = (z - from) / step;
            // (the ring runs along z = 0, down x = 32, back along z = 32 and up x = 0)
            int Skirt(int j) => ring + (x == 32 ? 32 + j : (128 - j) % 128);
            return (MathHelper.Lerp(points[from * 33 + x].Position.Y, points[(from + step) * 33 + x].Position.Y, t),
                MathHelper.Lerp(points[Skirt(from)].Position.Y, points[Skirt(from + step)].Position.Y, t));
        }
    }

    /// <summary>The light does not break at a tile's edge: both tiles have the same normals there.</summary>
    [Test]
    public static void NormalsAgreeAcrossTiles()
    {
        var terrain = TerrainSurfaceTests.Hills();
        var west = Patch(terrain, -1, 0, 1, 0, out _, out _); var east = Patch(terrain, 0, 0, 0, 0, out _, out _);
        for (int z = 0; z <= 32; z++) Check.That(west[z * 33 + 32].Normal.Equals(east[z * 33].Normal), $"at {z}");
    }
}
