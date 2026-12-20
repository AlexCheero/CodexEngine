using System.Numerics;
using CodexEngine.Editor;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Tests;

/// <summary>The terrain mode's work without its window: brushes, symmetry, undo, what is kept in files.</summary>
static class TerrainEditingTests
{
    /// <summary>A project with a scene, deleted afterwards.</summary>
    sealed class Place : IDisposable
    {
        public readonly string Folder = Path.Combine(Path.GetTempPath(), "codex-terrain-editing-test-" + Guid.NewGuid().ToString("N"));
        public readonly EditorProject Project;
        public string Ground => Path.Combine(Project.Scenes, "map", "terrain");
        public string Pending => Path.Combine(Folder, "pending");

        public Place()
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, EditorProject.FileName), "{}");
            Project = new EditorProject(Folder);
        }

        public ComponentType Type<T>() => Project.Components.Find(typeof(T).Name);

        /// <summary>Flat ground, 128 m a side in four tiles.</summary>
        public SceneDocument Map(float spacing = 1, int across = 2, int cells = 64)
        {
            var d = new SceneDocument(Project, "map");
            d.NewTerrain(Settings(spacing, cells), across);
            d.Settle();
            return d;
        }

        public void Dispose() => Directory.Delete(Folder, true);
    }

    static TerrainSettings Settings(float spacing, int cells) => new()
    {
        Spacing = spacing, Step = .01f, Base = -200, TileSamples = cells + 1, Levels = [0, 6, 12],
        Materials = [.. new[] { "grass", "rock", "sand", "mud", "snow" }.Select(n => new TerrainMaterial { Name = n })],
        Layers = [new() { Name = "cover", Cell = 2, Values = new() { ["low"] = 1, ["high"] = 2 } }, new() { Name = "walk", Cell = 1, Derived = true }],
    };

    static Terrain Flat(int across = 2)
    {
        var terrain = new Terrain(Settings(1, 64));
        var flat = new ushort[65 * 65]; Array.Fill(flat, terrain.Settings.SampleOf(0));
        for (int z = -across / 2; z < across / 2; z++) for (int x = -across / 2; x < across / 2; x++) terrain.Add(new TerrainTile { X = x, Z = z, Heights = (ushort[])flat.Clone(), Materials = ["grass"] });
        return terrain;
    }

    static TerrainStep Stroke(Terrain terrain, TerrainBrush brush, Symmetry symmetry, Vector2 from, Vector2? to = null, float seconds = 1)
    {
        var stroke = new TerrainStroke(terrain, brush, symmetry, from);
        if (brush.Kind == BrushKind.Ramp) stroke.Press(to.Value, 0);
        else
        {
            // (as the editor does, frame by frame)
            int frames = (int)(seconds * 30);
            for (int i = 1; i <= frames; i++) stroke.Press(Vector2.Lerp(from, to ?? from, (float)i / frames), seconds / frames);
        }
        Check.That(stroke.Refused == null, $"{brush.Kind}: {stroke.Refused}");
        return stroke.Finish();
    }

    /// <summary>The height to the millimetre (a step of .01 is not exact, so 0 is not either).</summary>
    static float At(Terrain terrain, float x, float z) { Check.That(terrain.TryHeight(x, z, out float height), $"ground at {x}, {z}"); return MathF.Round(height, 3); }

    /// <summary>All there is in a terrain, to compare.</summary>
    static string Picture(Terrain terrain) => string.Join('|', terrain.Tiles.OrderBy(t => (t.X, t.Z)).Select(t =>
        $"{t.X}_{t.Z} {Of(System.Runtime.InteropServices.MemoryMarshal.AsBytes(t.Heights.AsSpan()))} {string.Join(',', t.Materials)} {Of(t.Weights)} {Of(t.Layers[0] ?? new byte[32 * 32])}"));
    static string Of(ReadOnlySpan<byte> bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..12];

    [Test]
    public static void BrushesShapeTheGround()
    {
        var terrain = Flat();
        var off = new Symmetry(SymmetryKind.Off);
        Stroke(terrain, new() { Kind = BrushKind.Raise, Radius = 10, Strength = 5 }, off, new(0, 0));
        Check.Near(At(terrain, 0, 0), 5, .02f, "a second at 5 m/s lifts 5 m");
        Check.That(At(terrain, 8, 0) is > .1f and < 4.9f && At(terrain, 10, 0) == 0 && At(terrain, 20, 0) == 0, "it fades to its edge");
        Stroke(terrain, new() { Kind = BrushKind.Lower, Radius = 10, Strength = 5 }, off, new(0, 0));
        Check.Near(At(terrain, 0, 0), 0, .03f, "lowered again");

        Stroke(terrain, new() { Kind = BrushKind.Height, Radius = 10, Strength = 10, Height = 7, Falloff = 0 }, off, new(-30, 0), seconds: 3);
        Check.Near(At(terrain, -30, 0), 7, .02f, "a set height");
        Check.That(At(terrain, -41, 0) == 0, "with a hard edge");
        Stroke(terrain, new() { Kind = BrushKind.Flatten, Radius = 5, Strength = 10, Falloff = 0 }, off, new(-30, 0), new(-18, 0), seconds: 3);
        Check.Near(At(terrain, -18, 0), 7, .02f, "carried on from under the first click");
        float before = At(terrain, -30, 10) - At(terrain, -30, 11);
        Stroke(terrain, new() { Kind = BrushKind.Smooth, Radius = 8, Strength = 10 }, off, new(-30, 10), seconds: 2);
        Check.That(At(terrain, -30, 10) - At(terrain, -30, 11) < before / 2, "a step is smoothed");

        Stroke(terrain, new() { Kind = BrushKind.Noise, Radius = 20, Strength = 5 }, off, new(30, 30));
        float low = float.MaxValue, high = float.MinValue;
        for (int x = 20; x < 40; x++) { low = Math.Min(low, At(terrain, x, 30)); high = Math.Max(high, At(terrain, x, 30)); }
        Check.That(low < -.2f && high > .2f, $"hills and hollows: {low} to {high}");

        ushort[] slope = [0, 65535, 0, 65535];
        Stroke(terrain, new() { Kind = BrushKind.Stamp, Radius = 8, Strength = 4, Falloff = 0, Stamp = slope, StampWidth = 2 }, off, new(30, -30));
        Check.Near(At(terrain, 30, -30), 2, .02f, "the picture's middle"); Check.Near(At(terrain, 38, -30), 4, .02f, "its white side"); Check.Near(At(terrain, 22, -23), 0, .02f, "its black one");
    }

    [Test]
    public static void ASlowStrokeAddsUp()
    {
        var terrain = Flat();
        var stroke = new TerrainStroke(terrain, new() { Kind = BrushKind.Raise, Radius = 5, Strength = .1f, Falloff = 0 }, default, new(3, 3));
        // (each frame lifts less than half a step of the samples)
        for (int i = 0; i < 600; i++) stroke.Press(new(3, 3), 1 / 60f);
        Check.Near(At(terrain, 3, 3), 1, .011f, "ten seconds at 10 cm/s");
    }

    [Test]
    public static void LevelsRampsAndCliffs()
    {
        var terrain = Flat();
        Stroke(terrain, new() { Kind = BrushKind.Plateau, Radius = 15, Height = 12, Falloff = .2f }, default, new(-30, 0), new(-25, 0));
        Check.That(At(terrain, -30, 0) == 12 && At(terrain, -25, 5) == 12, "on the level to the centimetre");
        Stroke(terrain, new() { Kind = BrushKind.Ramp, Radius = 4, Falloff = 0 }, default, new(-20, 0), new(10, 0));
        for (int x = -20; x <= 10; x += 3) Check.Near(At(terrain, x, 2), 12 * (10 - x) / 30f, .011f, $"an even slope at {x}");
        Check.That(At(terrain, 0, 6) == 0, "as wide as it is");

        // (a slope from 0 to 6 becomes a step, and what is on a level stays)
        Stroke(terrain, new() { Kind = BrushKind.Ramp, Radius = 12, Falloff = 0 }, default, new(40, 20), new(40.001f, 20));
        for (int x = 20; x <= 40; x++) for (int z = 20; z <= 40; z++) terrain.SetSample(x, z, terrain.Settings.SampleOf(6 * (x - 20) / 20f));
        Stroke(terrain, new() { Kind = BrushKind.Cliff, Radius = 9, Strength = 10, Falloff = 0 }, default, new(30, 30), seconds: 2);
        Check.That(At(terrain, 28, 30) < .1f && At(terrain, 32, 30) > 5.9f, $"{At(terrain, 28, 30)} and {At(terrain, 32, 30)}");

        Stroke(terrain, new() { Kind = BrushKind.Plateau, Radius = 3, Falloff = 0 }, default, new(0, 0));
        Check.That(At(terrain, 0, 0) is 0 or 6, "the nearest of the levels");
        var bare = new TerrainStroke(new Terrain(new TerrainSettings()), new() { Kind = BrushKind.Plateau }, default, default);
        Check.That(bare.Refused != null, "without levels it says so");
    }

    /// <summary>Every brush leaves a symmetric ground symmetric to the bit.</summary>
    [Test]
    public static void SymmetryIsExact()
    {
        foreach (var symmetry in new Symmetry[] { new(SymmetryKind.MirrorX), new(SymmetryKind.MirrorZ), new(SymmetryKind.Both), new(SymmetryKind.Turns, 2), new(SymmetryKind.Turns, 4) })
        {
            var terrain = Flat();
            ushort[] picture = [0, 40000, 65535, 9000, 5000, 60000, 30000, 100, 0];
            foreach (var kind in new[] { BrushKind.Raise, BrushKind.Noise, BrushKind.Stamp, BrushKind.Smooth, BrushKind.Plateau, BrushKind.Ramp, BrushKind.Cliff, BrushKind.Flatten, BrushKind.Lower, BrushKind.Height, BrushKind.Material, BrushKind.Layer })
            {
                // (over the middle too, where the images meet)
                var step = Stroke(terrain, new() { Kind = kind, Radius = 14, Strength = 6, Height = 6, Stamp = picture, StampWidth = 3, Name = kind == BrushKind.Layer ? "cover" : "rock", Value = 2 }, symmetry, new(7.3f, 3.9f), new(25.7f, 11.2f));
                Check.That(step != null, $"{kind} did something");
                for (int z = -64; z <= 64; z++)
                    for (int x = -64; x <= 64; x++)
                    {
                        terrain.TrySample(x, z, out ushort here);
                        for (int k = 1; k < symmetry.Count; k++)
                        {
                            var there = symmetry.Image(k, new(x, z));
                            terrain.TrySample((int)there.X, (int)there.Y, out ushort other);
                            Check.That(here == other, $"{symmetry} {kind}: {here} at {x}, {z}, {other} at {there}");
                        }
                    }
                var cover = terrain.Layer("cover");
                for (int z = -32; z < 32; z++)
                    for (int x = -32; x < 32; x++)
                        for (int k = 1; k < symmetry.Count; k++)
                        {
                            var there = symmetry.Image(k, new(x * 2 + 1, z * 2 + 1));
                            Check.That(cover.At(x * 2 + 1, z * 2 + 1) == cover.At(there.X, there.Y), $"{symmetry} {kind}: the layer at {x}, {z}");
                        }
            }
            foreach (var tile in terrain.Tiles) Check.That(tile.Weights != null && tile.Materials.SequenceEqual(["grass", "rock"]), "painted in all four tiles");
        }
        var three = new Symmetry(SymmetryKind.Turns, 3);
        Check.That(Vector2.Distance(three.Back(1, three.Image(1, new(5, 8))), new(5, 8)) < 1e-5f, "there and back");
    }

    /// <summary>A step holds the rectangles that changed, undoes and does again to the bit, across the tiles' edges.</summary>
    [Test]
    public static void StepsHoldWhatChanged()
    {
        var terrain = Flat();
        Stroke(terrain, new() { Kind = BrushKind.Noise, Radius = 60, Strength = 9 }, default, default);
        foreach (var kind in new[] { BrushKind.Raise, BrushKind.Material, BrushKind.Layer })
        {
            string was = Picture(terrain);
            var step = Stroke(terrain, new() { Kind = kind, Radius = 6, Strength = 5, Name = kind == BrushKind.Layer ? "cover" : "sand", Value = 1 }, default, new(0, 2), new(4, 0));
            string now = Picture(terrain);
            Check.That(was != now, $"{kind} did something");
            if (kind != BrushKind.Material) Check.That(step.Size < 2000, $"{kind} holds {step.Size} bytes, not four tiles");
            step.Swap(); Check.That(Picture(terrain) == was, $"{kind} undone");
            step.Swap(); Check.That(Picture(terrain) == now, $"{kind} done again");
            step.Swap(); Check.That(Picture(terrain) == was, $"{kind} undone again");
        }
        Check.That(Stroke(terrain, new() { Kind = BrushKind.Raise }, default, new(500, 500)) == null, "beside the ground is no step");
    }

    [Test]
    public static void ATileHasFourMaterials()
    {
        var terrain = Flat();
        TerrainStroke Paint(string name, Vector2 at)
        {
            var stroke = new TerrainStroke(terrain, new() { Kind = BrushKind.Material, Name = name, Radius = 5, Strength = 100, Falloff = 0 }, default, at);
            stroke.Press(at, 1); stroke.Finish();
            return stroke;
        }
        foreach (var (name, x) in new[] { ("rock", 10f), ("sand", 25f), ("mud", 40f) }) Check.That(Paint(name, new(x, 10)).Refused == null, name);
        var tile = terrain.Tile(0, 0);
        Check.That(tile.Materials.SequenceEqual(["grass", "rock", "sand", "mud"]) && terrain.Tile(-1, 0).Materials.Length == 1, "the tile's list gains them");
        Check.That(tile.Weights.AsSpan((10 * 65 + 25) * 4, 4).SequenceEqual((byte[])[0, 0, 255, 0]), "sand where sand is");
        string was = Picture(terrain);
        Check.That(Paint("snow", new(20, 40)).Refused?.Contains("grass, rock, sand, mud") == true && Picture(terrain) == was, "a fifth is refused with the reason");
        // (one painted away makes room)
        Check.That(Paint("grass", new(40, 10)).Refused == null && Paint("snow", new(20, 40)).Refused == null && tile.Materials[3] == "snow", "one that shows nowhere gives way");
        for (int i = 0; i < tile.Weights.Length; i += 4) Check.That(tile.Weights[i] + tile.Weights[i + 1] + tile.Weights[i + 2] + tile.Weights[i + 3] == 255, "weights are shares");
    }

    /// <summary>Entities that stand on the ground go along with it, in the stroke's own step.</summary>
    [Test]
    public static void WhatSnapsGoesAlongInOneStep()
    {
        using var place = new Place();
        var d = place.Map();
        d.AddChild(d.Root); string snaps = d.Selected;
        d.Place(d.Find(snaps), new WorldTransform { Position = new(5, 0, 5), Rotation = Quaternion.Identity, Scale = 1 });
        d.Set(d.Find(snaps), place.Type<GroundSnap>(), new GroundSnap { Offset = .5f });
        d.AddChild(d.Root); string stays = d.Selected;
        d.Settle();
        var step = Stroke(d.Terrain.Terrain, new() { Kind = BrushKind.Raise, Radius = 10, Strength = 3 }, default, new(5, 5));
        Check.That(d.Stroke(step) == 1, "one entity moved");
        d.Settle();
        Check.Near(d.World.Get<WorldTransform>(d.Find(snaps)).Position.Y, At(d.Terrain.Terrain, 5, 5) + .5f, 1e-4f, "it stands on the hill");
        Check.That(d.World.Get<WorldTransform>(d.Find(stays)).Position.Y == 0, "the other stays");
        d.Undo();
        Check.That(d.World.Get<WorldTransform>(d.Find(snaps)).Position.Y == 0 && At(d.Terrain.Terrain, 5, 5) == 0, "one undo takes both back");
        d.Redo();
        Check.That(d.World.Get<WorldTransform>(d.Find(snaps)).Position.Y > 3 && At(d.Terrain.Terrain, 5, 5) > 2.9f, "and one redo");
    }

    [Test]
    public static void ItIsSavedReadAgainAndKept()
    {
        using var place = new Place();
        var d = place.Map();
        Check.That(d.Dirty && !File.Exists(Path.Combine(place.Ground, "terrain.json")), "new, in no file");
        d.Undo(); Check.That(d.Terrain == null, "undone there is none"); d.Redo();
        Check.That(d.Save(false).Done && !d.Dirty && Directory.GetFiles(place.Ground, "h_*.r16").Length == 4, "four tiles written");

        // A stroke in one tile, undone and done again, then saved: that tile's files alone.
        void Raise(Vector2 at) { d.Stroke(Stroke(d.Terrain.Terrain, new() { Kind = BrushKind.Raise, Radius = 5, Strength = 3 }, default, at)); d.Settle(); }
        Raise(new(30, 30));
        Check.That(d.Dirty, "a stroke is a change");
        d.Undo(); Check.That(!d.Dirty, "undone it is as saved"); d.Redo();
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var said = d.Save(false);
        Check.That(said.Done && said.Say.Contains("1 tiles"), said.Say);

        // Left unsaved: the next start has it.
        Raise(new(-30, 30));
        string wanted = Picture(d.Terrain.Terrain);
        Check.That(d.KeepPending(place.Pending), "kept");
        var next = new SceneDocument(place.Project, "map", place.Pending);
        Check.That(Picture(next.Terrain.Terrain) == wanted && next.Dirty, "taken up, and not saved still");
        SceneDocument.DropPending(place.Pending);
        Check.That(!Directory.Exists(Path.Combine(place.Pending, "terrain")), "dropped");

        // Changed outside: SAVE asks first; RELOAD reads it, and undo brings back what was here.
        File.SetLastWriteTimeUtc(Path.Combine(place.Ground, "h_0_0.r16"), old);
        Check.That(d.Save(false) is { Done: false } asked && asked.Say.Contains("h_0_0.r16"), "it says which");
        d.Reload();
        Check.That(!d.Dirty && At(d.Terrain.Terrain, -30, 30) == 0 && At(d.Terrain.Terrain, 30, 30) > 2.9f, "as in the files");
        d.Undo();
        Check.That(Picture(d.Terrain.Terrain) == wanted && d.Dirty, "undo brings it back");
        Check.That(d.Save(true).Done, "saved over");
        Check.That(Picture(new SceneDocument(place.Project, "map").Terrain.Terrain) == wanted, "read from the files it is the same");

        // A lost file says so, and the scene opens.
        File.Delete(Path.Combine(place.Ground, "terrain.json"));
        var broken = new SceneDocument(place.Project, "map");
        Check.That(broken.Terrain == null && broken.TerrainProblem != null, "a problem, not a failure");
    }

    /// <summary>
    /// A map like MassFrontier's from nothing: 512 m, the middle 256 m playable, a start plateau on each side, three ramps, all mirrored.
    /// </summary>
    [Test]
    public static void AMapIsMadeFromNothing()
    {
        using var place = new Place();
        var d = place.Map(spacing: 2, across: 4);
        var terrain = d.Terrain.Terrain;
        Check.That(TerrainImage.Extent(terrain) is (-128, -128, 257, 257), "512 m");
        var mirror = new Symmetry(SymmetryKind.MirrorX);
        void Do(TerrainBrush brush, Vector2 from, Vector2? to = null, float seconds = 1) { d.Stroke(Stroke(terrain, brush, mirror, from, to, seconds)); d.Settle(); }
        // Hills round the playable part, a start plateau mirrored, a middle one; a ramp from each start, and one on the middle's side.
        Do(new() { Kind = BrushKind.Noise, Radius = 60, Strength = 12, Grain = 40 }, new(190, -200), new(190, 200), 4);
        Do(new() { Kind = BrushKind.Plateau, Radius = 34, Height = 12, Falloff = .1f }, new(90, 0));
        Do(new() { Kind = BrushKind.Plateau, Radius = 26, Height = 6, Falloff = .1f }, new(0, 70), new(14, 70));
        Do(new() { Kind = BrushKind.Ramp, Radius = 8, Falloff = .2f }, new(62, 0), new(26, 0));
        Do(new() { Kind = BrushKind.Ramp, Radius = 8, Falloff = .2f }, new(0, 48), new(0, 20));
        Check.That(At(terrain, 90, 0) == 12 && At(terrain, -90, 0) == 12 && At(terrain, 0, 70) == 6 && At(terrain, 0, 0) == 0, "two starts and a middle");
        // (each ramp can be walked: no step steeper than it)
        foreach (var (a, b) in new[] { (new Vector2(62, 0), new Vector2(26, 0)), (new(-62, 0), new(-26, 0)), (new(0, 48), new(0, 20)) })
            for (float t = 0; t < 1; t += .05f)
            {
                var p = Vector2.Lerp(a, b, t); var q = Vector2.Lerp(a, b, t + .05f);
                Check.That(MathF.Abs(At(terrain, p.X, p.Y) - At(terrain, q.X, q.Y)) / Vector2.Distance(p, q) < .5f, $"the ramp at {p}");
            }
        for (int z = -128; z <= 128; z++)
            for (int x = 0; x <= 128; x++)
            {
                terrain.TrySample(x, z, out ushort right); terrain.TrySample(-x, z, out ushort left);
                Check.That(left == right, $"mirrored at {x}, {z}");
            }
        string made = Picture(terrain);
        for (int i = 0; i < 5; i++) d.Undo();
        Check.That(At(terrain, 90, 0) == 0 && At(terrain, 190, 0) == 0, "back to nothing");
        for (int i = 0; i < 5; i++) d.Redo();
        Check.That(Picture(terrain) == made, "and all of it again");
        Check.That(d.Save(false).Done && Picture(new SceneDocument(place.Project, "map").Terrain.Terrain) == made, "saved and read");
    }
}
