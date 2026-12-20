using CodexEngine.Editor;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Runtime.Terrains;
using N = System.Numerics;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>Ground whose cells are cut either way, with holes and with finer blocks: the query, the rays, the bodies and the picture are one surface.</summary>
static class GroundDetailTests
{
    const int Cells = 32;

    static TerrainSettings Settings(bool turned = false, int detail = 4) => new()
    {
        Spacing = 1, Step = .01f, Base = -80, TileSamples = Cells + 1, Turned = turned, Detail = detail, Materials = [new() { Name = "grass" }, new() { Name = "rock" }],
        Layers =
        [
            new() { Name = "hole", Cell = 1, Shape = TerrainLayerSettings.Holes, Values = new() { ["Covered"] = 3, ["Open"] = 12 } },
            new() { Name = "diagonal", Cell = 1, Shape = TerrainLayerSettings.Diagonals },
        ],
    };

    /// <summary>Four rough tiles about the origin, all samples of a world grid.</summary>
    static Terrain Rough(TerrainSettings settings, int seed = 5)
    {
        var terrain = new Terrain(settings);
        for (int z = -1; z <= 0; z++)
            for (int x = -1; x <= 0; x++)
            {
                var heights = new ushort[(Cells + 1) * (Cells + 1)];
                for (int i = 0; i < heights.Length; i++) heights[i] = At(x * Cells + i % (Cells + 1), z * Cells + i / (Cells + 1));
                terrain.Add(new TerrainTile { X = x, Z = z, Heights = heights, Materials = ["grass", "rock"] });
            }
        return terrain;

        ushort At(int x, int z) => (ushort)(8000 + 300 * Math.Sin(x * .31) * Math.Cos(z * .23) + new Random((x + 500) * 4099 + (z + 500) * 31 + seed).Next(-60, 61));
    }

    /// <summary>Cells cut at random, some triangles covered or open, and some blocks finer, two of them side by side across a tile's edge.</summary>
    static Terrain Everything(bool turned)
    {
        var terrain = Rough(Settings(turned));
        var random = new Random(11);
        for (int k = 0; k < 900; k++) terrain.Layer("diagonal").SetCell(random.Next(-Cells, Cells), random.Next(-Cells, Cells), 1);
        for (int k = 0; k < 300; k++) terrain.Layer("hole").SetCell(random.Next(-Cells, Cells), random.Next(-Cells, Cells), (byte)(1 << random.Next(4)));
        foreach (var (x, z) in new[] { (-1, 0), (0, 0), (0, 1), (2, 2), (-3, -4) }) Check.That(terrain.AddDetail(x, z), "a finer block");
        for (int z = -4 * 32; z <= 4 * 32; z++) for (int x = -4 * 32; x <= 4 * 32; x++) terrain.SetOffset(x, z, (short)random.Next(-25, 26));
        return terrain;
    }

    [Test]
    public static void BodiesRaysAndQueriesAgree()
    {
        foreach (var terrain in new[] { Everything(false), Everything(true), Rough(Settings(turned: true, detail: 0)) })
        {
            using var world = new R.CollisionWorld(new R.CollisionLayerPair(1, 3));
            using var bodies = new TerrainBodies(world, terrain, 3);
            bodies.Update();
            var random = new Random(9);
            int ground = 0, open = 0;
            for (int k = 0; k < 4000; k++)
            {
                float x = (random.NextSingle() * 2 - 1) * Cells, z = (random.NextSingle() * 2 - 1) * Cells;
                // (a ray on a triangle's very edge may meet the one beside it)
                float a = x - MathF.Floor(x), b = z - MathF.Floor(z);
                if (MathF.Abs(a - b) < .01f || MathF.Abs(a + b - 1) < .01f || a is < .01f or > .99f || b is < .01f or > .99f) continue;
                bool there = terrain.TryHeight(x, z, out float height);
                bool hit = world.Raycast(new R.Vector3(x, 200, z), new R.Vector3(0, -1, 0), out var met, 400, 1 << 3, R.QueryTriggerInteraction.Ignore);
                bool seen = terrain.TryRaycast(new(x, 200, z), -N.Vector3.UnitY, 400, out var at);
                Check.That(there == hit && there == seen, $"at {x}, {z}: the query {there}, the body {hit}, the ray {seen}");
                Check.That(terrain.Covers(x, z) && terrain.TryRaycast(new(x, 200, z), -N.Vector3.UnitY, 400, out _, holes: false), "ground a brush can fill");
                if (!there) { open++; continue; }
                ground++;
                Check.That(MathF.Abs(met.point.y - height) < .01f && MathF.Abs(at.Y - height) < .01f, $"at {x}, {z}: {height}, the body {met.point.y}, the ray {at.Y}");
                terrain.TryNormal(x, z, out var up);
                Check.That(MathF.Abs(up.X - met.normal.x) + MathF.Abs(up.Z - met.normal.z) < .06f, $"the normal at {x}, {z}: {up}, the body's {met.normal}");
            }
            Check.That(ground > 2500 && (open > 50 || terrain.Settings.Detail == 0), $"{ground} on the ground, {open} in holes");
        }
    }

    /// <summary>Rays on a slant stop at the first place where the query has ground above them.</summary>
    [Test]
    public static void SlantedRaysStopAtTheSurface()
    {
        var terrain = Everything(false);
        var random = new Random(4);
        int met = 0;
        for (int k = 0; k < 1000; k++)
        {
            var from = new N.Vector3((random.NextSingle() * 2 - 1) * Cells, 15 + random.NextSingle() * 10, (random.NextSingle() * 2 - 1) * Cells);
            var way = N.Vector3.Normalize(new N.Vector3(random.NextSingle() * 2 - 1, -random.NextSingle() - .1f, random.NextSingle() * 2 - 1));
            if (!terrain.TryRaycast(from, way, 200, out var at)) continue;
            met++;
            // (on an edge of a hole the query may fall to its other side)
            if (terrain.TryHeight(at.X, at.Z, out float height)) Check.That(MathF.Abs(at.Y - height) < .03f, $"ray {k} meets {at}, where the ground is at {height}");
        }
        Check.That(met > 300, $"only {met} rays met the ground");
    }

    [Test]
    public static void WholeNumbersGiveTheSameHeight()
    {
        foreach (bool turned in new[] { false, true })
        {
            var terrain = Everything(turned);
            var random = new Random(3);
            for (int k = 0; k < 3000; k++)
            {
                int x = random.Next(-Cells * 1000, Cells * 1000), z = random.Next(-Cells * 1000, Cells * 1000);
                bool one = terrain.TryHeight(x / 1000f, z / 1000f, out float height), two = terrain.TryHeightSteps(x, z, out long steps);
                int a = ((x % 1000) + 1000) % 1000, b = ((z % 1000) + 1000) % 1000;
                if (Math.Abs(a - b) < 3 || Math.Abs(a + b - 1000) < 3) continue;
                Check.That(one == two && (!one || Math.Abs(terrain.Settings.Base + steps * (double)terrain.Settings.Step - height) < .011), $"at {x}, {z}: {height} and {steps}");
            }
        }
    }

    /// <summary>At the finest level the picture is the surface, with nothing in covered or open cells, whatever each block is.</summary>
    [Test]
    public static void ThePictureIsTheSurface()
    {
        foreach (bool turned in new[] { false, true })
        {
            var terrain = Everything(turned);
            foreach (var tile in terrain.Tiles)
            {
                const int Side = 32;
                var points = new TerrainPoint[TerrainMesh.PointsOf(Side)];
                TerrainMesh.Fill(terrain, tile, 0, 0, Side, points, out float skirt);
                var near = TerrainMesh.Own(terrain.Settings, tile, 0, 0, Side, true, out bool hides);
                Check.That(near != null && hides, "a patch of its own");
                var fine = new List<TerrainPoint>(); var indices = new List<int>(); var blocks = new List<(int Point, int Points, int Index, int Triangles)>();
                Check.That(TerrainMesh.Finer(terrain, tile, 0, 0, Side, skirt, fine, indices, blocks) == (tile.Detail != null), "finer where it is");
                double area = 0;
                for (int i = 0; i < near.Length; i += 3) One(points[near[i]], points[near[i + 1]], points[near[i + 2]]);
                foreach (var block in blocks)
                    for (int i = block.Index; i < block.Index + block.Triangles * 3; i += 3)
                        One(fine[block.Point + indices[i]], fine[block.Point + indices[i + 1]], fine[block.Point + indices[i + 2]]);
                double wanted = 0;
                foreach (byte cell in tile.Cells) wanted += ((cell & GroundCell.FirstHidden) == 0 ? .5 : 0) + ((cell & GroundCell.SecondHidden) == 0 ? .5 : 0);
                Check.That(Math.Abs(area - wanted) < .01, $"tile {tile.X}_{tile.Z}: {area} square metres drawn of {wanted}");

                void One(TerrainPoint a, TerrainPoint b, TerrainPoint c)
                {
                    var (p, q, r) = (a.Position, b.Position, c.Position);
                    double flat = ((q.Z - p.Z) * (r.X - p.X) - (q.X - p.X) * (r.Z - p.Z)) / 2;
                    // (a skirt hangs straight down)
                    if (Math.Abs(flat) < 1e-6) return;
                    Check.That(flat > 0, "it faces up");
                    area += flat;
                    var middle = (p + q + r) / 3;
                    Check.That(terrain.TryHeight(middle.X + tile.X * Cells, middle.Z + tile.Z * Cells, out float height) && MathF.Abs(height - middle.Y) < .006f, $"a triangle at {middle} is {middle.Y - height} m off");
                }
            }
        }
    }

    [Test]
    public static void AFinerBlockMeetsWhatIsNot()
    {
        var terrain = Rough(Settings());
        Check.That(terrain.AddDetail(0, 0) && !terrain.AddDetail(0, 0) && terrain.HasDetail(0, 0) && !terrain.HasDetail(1, 0), "one block");
        Check.That(terrain.SetOffset(5, 5, 40) && terrain.SetOffset(32, 5, 40) && !terrain.SetOffset(40, 5, 40), "inside, on its edge, outside");
        Check.That(terrain.Offset(5, 5) == 40 && terrain.Offset(32, 5) == 0, "its edge stays with the coarse ground");
        Check.That(terrain.AddDetail(1, 0) && terrain.SetOffset(32, 5, 40) && terrain.Offset(32, 5) == 40, "between two finer blocks it is free");
        int was = terrain.Revision(0, 0);
        Check.That(terrain.RemoveDetail(1, 0) && terrain.Offset(32, 5) == 0 && terrain.Offset(5, 5) == 40 && terrain.Revision(0, 0) != was, "until one of them goes");
        Check.That(terrain.RemoveDetail(0, 0) && terrain.Tile(0, 0).Detail == null, "none left");
    }

    /// <summary>A ridge that runs across the terrain's own diagonal is cut along it.</summary>
    [Test]
    public static void DiagonalsFollowARidge()
    {
        foreach (bool turned in new[] { false, true })
        {
            var terrain = Rough(Settings(turned, detail: 0));
            for (int z = -Cells; z <= Cells; z++) for (int x = -Cells; x <= Cells; x++) terrain.SetSample(x, z, (ushort)(9000 - 100 * Math.Abs(x + z)));
            int changed = GroundDetail.FitDiagonals(terrain);
            for (int x = -Cells + 2; x < Cells - 2; x++) Check.That((terrain.CellAt(x, -x - 1) & GroundCell.Turned) != 0, $"the ridge's cell at {x}");
            Check.That(terrain.TryHeight(3.5f, -3.5f, out float top) && MathF.Abs(top - 10) < .01f, $"its crest is level: {top}");
            Check.That(changed > 0 == !turned || changed == 0, $"{changed} cells changed");
            Check.That(GroundDetail.FitDiagonals(terrain) == 0, "done again nothing changes");
        }
    }

    [Test]
    public static void FilesAndBakedTilesKeepIt()
    {
        string folder = Path.Combine(Path.GetTempPath(), "codex-ground-detail-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var terrain = Everything(true);
            var weights = new byte[(Cells + 1) * (Cells + 1) * 4];
            for (int i = 0; i < weights.Length; i += 4) { weights[i] = (byte)(i / 4 % 256); weights[i + 1] = (byte)(255 - weights[i]); }
            terrain.SetWeights(0, 0, 0, 0, Cells + 1, Cells + 1, weights);
            var files = TerrainFiles.Create(folder, terrain.Settings);
            foreach (var tile in terrain.Tiles) files.Save(tile);
            var read = new TerrainFiles(folder);
            foreach (var tile in terrain.Tiles)
            {
                Same(tile, read.Load(tile.X, tile.Z));
                Same(tile, BakedTile.Parse(terrain.Settings, tile.X, tile.Z, BakedTile.ToBytes(terrain.Settings, tile), "a tile"));
            }
            terrain.RemoveDetail(2, 2);
            terrain.RemoveDetail(0, 0); terrain.RemoveDetail(0, 1);
            files.Save(terrain.Tile(0, 0));
            Check.That(!File.Exists(Path.Combine(folder, "detail_0_0.fine")) && new TerrainFiles(folder).Load(0, 0).Detail == null, "no file for a tile that is not finer");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

        static void Same(TerrainTile one, TerrainTile two)
        {
            Check.That(one.Heights.AsSpan().SequenceEqual(two.Heights) && one.Materials.SequenceEqual(two.Materials) && (one.Weights ?? []).AsSpan().SequenceEqual(two.Weights ?? []), "heights and materials");
            for (int i = 0; i < one.Layers.Length; i++) Check.That((one.Layers[i] ?? new byte[Cells * Cells]).AsSpan().SequenceEqual(two.Layers[i] ?? new byte[Cells * Cells]), "layers");
            for (int i = 0; i < Math.Max(one.Detail?.Length ?? 0, two.Detail?.Length ?? 0); i++) Check.That(one.Detail[i].AsSpan().SequenceEqual(two.Detail[i]), $"block {i}");
        }
    }

    /// <summary>A finer brush leaves the coarse samples, is undone to the bit, and PLAIN takes the blocks away again.</summary>
    [Test]
    public static void FinerBrushes()
    {
        var terrain = Rough(Settings());
        var samples = terrain.Tiles.Select(t => (ushort[])t.Heights.Clone()).ToArray();
        TerrainStep Stroke(TerrainBrush brush, float seconds)
        {
            var stroke = new TerrainStroke(terrain, brush, default, new(0, 0));
            Check.That(stroke.Refused == null, stroke.Refused);
            for (int i = 0; i < seconds * 30; i++) stroke.Press(new(0, 0), 1 / 30f);
            return stroke.Finish();
        }
        terrain.TryHeight(.25f, .25f, out float before);
        var step = Stroke(new() { Kind = BrushKind.Raise, Fine = true, Radius = 1.5f, Strength = 1 }, 1);
        Check.That(terrain.TryHeight(.25f, .25f, out float after) && MathF.Abs(after - before - 1) < .02f, $"lifted by {after - before}");
        Check.That(terrain.Tiles.Select(t => t.Heights).Zip(samples).All(p => p.First.AsSpan().SequenceEqual(p.Second)), "the coarse samples are as they were");
        Check.That(terrain.HasDetail(0, 0) && terrain.HasDetail(-1, -1) && !terrain.HasDetail(1, 0), "only the blocks it touched");
        Check.That(step.Ground().Any(), "what stands there is put back on the ground");
        step.Swap();
        Check.That(!terrain.HasDetail(0, 0) && terrain.TryHeight(.25f, .25f, out after) && after == before, "undone");
        step.Swap();
        Check.That(terrain.TryHeight(.25f, .25f, out after) && MathF.Abs(after - before - 1) < .02f, "done again");
        Stroke(new() { Kind = BrushKind.Plain, Radius = 4, Strength = 10, Falloff = 0 }, 3);
        Check.That(terrain.Tiles.All(t => t.Detail == null) && terrain.TryHeight(.25f, .25f, out after) && after == before, "plain again");
        Check.That(new TerrainStroke(terrain, new() { Kind = BrushKind.Raise, Fine = true, Radius = 100 }, default, default).Refused != null, "too big a brush");
        Check.That(new TerrainStroke(Rough(Settings(detail: 0)), new() { Kind = BrushKind.Raise, Fine = true }, default, default).Refused != null, "where nothing can be finer");
    }

    [Test]
    public static void WrongSettingsAreRefused()
    {
        bool Refused(Action<TerrainSettings> change)
        {
            var settings = Settings();
            change(settings);
            try { TerrainSettings.Parse(settings.ToJson()); return false; }
            catch (InvalidDataException) { return true; }
        }
        Check.That(!Refused(_ => { }) && Refused(s => s.Detail = 3) && Refused(s => s.Layers[0].Cell = 2) && Refused(s => s.Layers[0].Shape = "Gap"), "each is named");
        Check.That(!new TerrainSettings().ToJson().Contains("Detail") && !new TerrainSettings().ToJson().Contains("Turned"), "ground without them says nothing of them");
    }
}
