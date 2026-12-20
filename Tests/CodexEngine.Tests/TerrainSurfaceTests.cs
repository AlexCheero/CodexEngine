using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Runtime.Terrains;
using N = System.Numerics;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>What stands on the terrain's one surface: its bodies, its rays, what is put on the ground, and the edits that move them.</summary>
static class TerrainSurfaceTests
{
    const int Cells = 64;

    /// <summary>Four tiles about the origin with hills and rough ground, steep in places.</summary>
    internal static Terrain Hills(float spacing = 2, int seed = 3)
    {
        var settings = new TerrainSettings { Spacing = spacing, Step = .01f, Base = -80, TileSamples = Cells + 1, Materials = [new() { Name = "grass" }, new() { Name = "rock" }] };
        var terrain = new Terrain(settings);
        var random = new Random(seed);
        var grid = new ushort[(2 * Cells + 1) * (2 * Cells + 1)];
        for (int i = 0; i < grid.Length; i++)
            grid[i] = (ushort)(8000 + 2500 * Math.Sin(i % (2 * Cells + 1) * .11) * Math.Cos(i / (2 * Cells + 1) * .07) + random.Next(-200, 201));
        for (int z = -1; z <= 0; z++) for (int x = -1; x <= 0; x++)
        {
            var heights = new ushort[(Cells + 1) * (Cells + 1)];
            for (int j = 0; j <= Cells; j++) for (int i = 0; i <= Cells; i++) heights[j * (Cells + 1) + i] = grid[((z + 1) * Cells + j) * (2 * Cells + 1) + (x + 1) * Cells + i];
            terrain.Add(x, z, heights);
        }
        return terrain;
    }

    static float Furthest(R.CollisionWorld world, Terrain terrain, int points)
    {
        var random = new Random(9);
        float half = terrain.Settings.TileSize, worst = 0;
        for (int k = 0; k < points; k++)
        {
            float x = (random.NextSingle() * 2 - 1) * half, z = (random.NextSingle() * 2 - 1) * half;
            Check.That(terrain.TryHeight(x, z, out float height), "a height");
            Check.That(world.Raycast(new R.Vector3(x, 200, z), new R.Vector3(0, -1, 0), out var hit, 400, 1 << 3, R.QueryTriggerInteraction.Ignore), $"a ray down at {x}, {z} meets the ground");
            worst = Math.Max(worst, MathF.Abs(hit.point.y - height));
        }
        return worst;
    }

    /// <summary>A ray cast down and the height query agree to a centimetre at 1,000 points, before and after an edit across four tiles.</summary>
    [Test]
    public static void ARayDownMeetsTheQuerysHeight()
    {
        foreach (float spacing in new[] { 2f, .5f })
        {
            var terrain = Hills(spacing);
            using var world = new R.CollisionWorld(new R.CollisionLayerPair(1, 3));
            using var bodies = new TerrainBodies(world, terrain, 3);
            bodies.Update();
            Check.That(bodies.Count == 4, $"{bodies.Count} bodies");
            float worst = Furthest(world, terrain, 1000);
            Check.That(worst <= .01f, $"at {spacing} m the ray is {worst} m off");
            var flat = new ushort[21 * 21]; Array.Fill(flat, (ushort)15000);
            terrain.SetSamples(-10, -10, 21, 21, flat);
            bodies.Update();
            worst = Furthest(world, terrain, 1000);
            Check.That(worst <= .01f, $"after an edit the ray is {worst} m off");
            terrain.Remove(0, 0);
            bodies.Update();
            Check.That(bodies.Count == 3 && !world.Raycast(new R.Vector3(5, 200, 5), new R.Vector3(0, -1, 0), out _, 400, 1 << 3, R.QueryTriggerInteraction.Ignore), "a tile that went took its body along");
        }
    }

    [Test]
    public static void UpdatingUnchangedGroundAllocatesNothing()
    {
        var terrain = Hills();
        using var world = new R.CollisionWorld(new R.CollisionLayerPair(1, 3));
        using var bodies = new TerrainBodies(world, terrain, 3);
        bodies.Update(); bodies.Update();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) bodies.Update();
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "nothing allocated");
    }

    /// <summary>The terrain's own ray: where it says it meets the ground the query gives that height, and nothing lay before it.</summary>
    [Test]
    public static void RaysMeetTheSurface()
    {
        var terrain = Hills();
        var random = new Random(4);
        float half = terrain.Settings.TileSize;
        int met = 0;
        for (int k = 0; k < 2000; k++)
        {
            var from = new N.Vector3((random.NextSingle() * 2 - 1) * half, 30 + random.NextSingle() * 60, (random.NextSingle() * 2 - 1) * half);
            var way = N.Vector3.Normalize(new N.Vector3(random.NextSingle() * 2 - 1, -random.NextSingle(), random.NextSingle() * 2 - 1));
            bool hit = terrain.TryRaycast(from, way, 600, out var at);
            if (hit)
            {
                met++;
                Check.That(terrain.TryHeight(at.X, at.Z, out float height) && MathF.Abs(at.Y - height) < .02f, $"ray {k} meets {at}, where the ground is at {height}");
            }
            float far = hit ? N.Vector3.Distance(from, at) - .1f : 600;
            for (float t = 0; t < far; t += .5f)
                if (terrain.TryHeight(from.X + way.X * t, from.Z + way.Z * t, out float height)) Check.That(from.Y + way.Y * t > height - .02f, $"ray {k} went through the ground {t} m on");
        }
        Check.That(met > 500, $"only {met} rays met the ground");
        Check.That(terrain.TryRaycast(new(3.3f, 200, -7.1f), -N.Vector3.UnitY, 400, out var below) && terrain.TryHeight(3.3f, -7.1f, out float under) && MathF.Abs(below.Y - under) < .005f, "straight down");
    }

    [Test]
    public static void RectanglesOfSamplesAreSetInEveryTile()
    {
        var one = Hills(); var other = Hills();
        var random = new Random(8);
        for (int k = 0; k < 60; k++)
        {
            int x = random.Next(-Cells - 5, Cells + 3), z = random.Next(-Cells - 5, Cells + 3), w = random.Next(1, 40), h = random.Next(1, 40);
            var samples = new ushort[w * h];
            for (int i = 0; i < samples.Length; i++) samples[i] = (ushort)random.Next(65536);
            one.SetSamples(x, z, w, h, samples);
            for (int i = 0; i < samples.Length; i++) other.SetSample(x + i % w, z + i / w, samples[i]);
        }
        foreach (var tile in one.Tiles) Check.That(tile.Heights.AsSpan().SequenceEqual(other.Tile(tile.X, tile.Z).Heights), $"tile {tile.X}_{tile.Z}");
        int was = one.Revision(0, 0), all = one.Changes;
        one.TrySample(3, 3, out ushort same);
        one.SetSamples(3, 3, 1, 1, [same]);
        Check.That(one.Revision(0, 0) == was && one.Changes == all, "the same numbers are no change");
    }

    [Test]
    public static void WeightsAreForTheTilesOwnMaterials()
    {
        var terrain = Hills();
        terrain.SetMaterials(0, 0, "grass", "rock");
        int was = terrain.MaterialRevision(0, 0);
        terrain.SetWeights(0, 0, 2, 3, 1, 1, [55, 200, 0, 0]);
        var weights = terrain.Tile(0, 0).Weights;
        int at = (3 * (Cells + 1) + 2) * 4;
        Check.That(weights[at] == 55 && weights[at + 1] == 200 && weights[0] == 255 && terrain.MaterialRevision(0, 0) != was, "the rest is the first material still");
        foreach (Action wrong in new Action[] { () => terrain.SetMaterials(0, 0, "lava"), () => terrain.SetWeights(0, 0, 0, 0, 1, 1, [1]), () => terrain.SetMaterials(9, 9, "rock") })
        {
            bool refused = false;
            try { wrong(); } catch (ArgumentException) { refused = true; }
            Check.That(refused, "a wrong list, size or tile is refused");
        }
    }

    [Test]
    public static void TheWholeTerrainIsOneImage()
    {
        var terrain = Hills(); var other = Hills(seed: 11);
        var image = TerrainImage.Export(terrain);
        Check.That(image.Width == 2 * Cells + 1 && image.Height == image.Width && image.BitDepth == 16, $"{image.Width} x {image.Height}");
        Check.That(R.PngImage.TryDecode(image.Encode(), out var read), "it is a PNG");
        TerrainImage.Import(other, read);
        foreach (var tile in terrain.Tiles) Check.That(tile.Heights.AsSpan().SequenceEqual(other.Tile(tile.X, tile.Z).Heights), $"tile {tile.X}_{tile.Z}");
        bool refused = false;
        try { TerrainImage.Import(other, new R.PngImage { Width = 2, Height = 2, BitDepth = 16, Data = new byte[8] }); } catch (InvalidDataException) { refused = true; }
        Check.That(refused, "one of another size is refused");
    }

    [Test]
    public static void WhatSnapsStandsOnTheGround()
    {
        var terrain = Hills();
        var at = new WorldTransform { Position = new(12.3f, 500, -20.2f), Rotation = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, 1.1f), Scale = 2 };
        var plain = at;
        Check.That(GroundSeat.TrySeat(terrain, new GroundSnap { Offset = .5f }, ref plain) && plain.Rotation == at.Rotation, "its turn stays");
        terrain.TryHeight(12.3f, -20.2f, out float height);
        Check.Near(plain.Position.Y, height + .5f, 1e-4f, "its height");
        var leaning = at;
        GroundSeat.TrySeat(terrain, new GroundSnap { Lean = true }, ref leaning);
        terrain.TryNormal(12.3f, -20.2f, out var normal);
        var up = N.Vector3.Transform(N.Vector3.UnitY, leaning.Rotation);
        Check.That(N.Vector3.Distance(up, normal) < 1e-4f, $"up is {up}, the ground's {normal}");
        var again = leaning;
        GroundSeat.TrySeat(terrain, new GroundSnap { Lean = true }, ref again);
        Check.That(MathF.Abs(N.Quaternion.Dot(again.Rotation, leaning.Rotation)) > .99999f, "seated again it does not turn");
        var off = at; off.Position.X = 9999;
        Check.That(!GroundSeat.TrySeat(terrain, default, ref off) && off.Position.Y == 500, "beyond the terrain it stays");
    }
}
