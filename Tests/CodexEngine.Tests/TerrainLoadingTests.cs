using System.Numerics;
using CodexEngine.Editor;
using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Tests;

/// <summary>A terrain of which only the tiles near the view are loaded: whatever is done to the others is done to them all the same.</summary>
static class TerrainLoadingTests
{
    const int Cells = 32, Across = 8;

    sealed class Place : IDisposable
    {
        public readonly string Folder = Path.Combine(Path.GetTempPath(), "codex-terrain-loading-test-" + Guid.NewGuid().ToString("N"));

        /// <summary>Flat ground of 8 by 8 tiles of 32 m, the middle at the origin.</summary>
        public Place()
        {
            Directory.CreateDirectory(Folder);
            TerrainDocument.New(Folder, "ground", new TerrainSettings
            {
                Spacing = 1, Step = .01f, Base = -200, TileSamples = Cells + 1, Levels = [0, 6],
                Materials = [.. new[] { "grass", "rock" }.Select(n => new TerrainMaterial { Name = n })],
                Layers = [new() { Name = "cover", Cell = 1 }, new() { Name = "Diagonal", Cell = 1, Shape = TerrainLayerSettings.Diagonals }],
            }, Across).Save();
        }

        public TerrainDocument Open(bool streams = true, string pending = null) => TerrainDocument.Open(Folder, "ground", pending, streams);
        public void Dispose() => Directory.Delete(Folder, true);
    }

    static TerrainStep Raise(TerrainDocument d, Vector2 at, Symmetry symmetry = default, BrushKind kind = BrushKind.Raise)
    {
        var stroke = new TerrainStroke(d.Terrain, new() { Kind = kind, Radius = 6, Strength = 5, Falloff = 0, Name = kind == BrushKind.Layer ? "cover" : "rock", Value = 1 }, symmetry, at, d.Need);
        stroke.Press(at, 1);
        Check.That(stroke.Refused == null, stroke.Refused);
        return stroke.Finish();
    }

    /// <summary>The view stands still until nothing more is read, and what is far away is let go.</summary>
    static void Look(TerrainDocument d, Vector3 at, float reach = 40)
    {
        for (int i = 0; i < 5000; i++) { d.Stream(at, at, reach); if (i > Across * Across && !d.Loading) return; Thread.Sleep(1); }
        Check.That(false, "it never comes to rest");
    }

    static float At(TerrainDocument d, float x, float z) { d.NeedAt(x, z); Check.That(d.Terrain.TryHeight(x, z, out float height), $"ground at {x}, {z}"); return height; }

    /// <summary>All the ground there is in the files, as the document has them.</summary>
    static string Whole(TerrainDocument d) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(d.Export().Data));

    [Test]
    public static void OnlyWhatIsNearIsLoaded()
    {
        using var p = new Place();
        var d = p.Open();
        Check.That(d.Terrain.Tiles.Count == 0 && d.AllTiles.Count == Across * Across, "none at first, all known");
        Look(d, new(100, 0, 100));
        int near = d.Terrain.Tiles.Count;
        Check.That(near is > 4 and < Across * Across && d.Terrain.Tile(3, 3) != null && d.Terrain.Tile(-4, -4) == null, $"{near} near the view");
        Check.That(!d.Dirty, "loading is no change");
        Look(d, new(-100, 0, -100));
        Check.That(d.Terrain.Tile(3, 3) == null && d.Terrain.Tile(-4, -4) != null, "they come and go with it");
        d.StopStreaming();
        Check.That(p.Open(streams: false).Terrain.Tiles.Count == Across * Across, "without streaming all are");
    }

    [Test]
    public static void WhatIsNotSavedStays()
    {
        using var p = new Place();
        var d = p.Open();
        Raise(d, new(100, 100));
        Look(d, new(-100, 0, -100));
        Check.That(d.Terrain.Tile(3, 3) != null && d.Dirty, "a tile with a stroke is not let go");
        d.Save();
        Look(d, new(-100, 0, -100));
        Check.That(d.Terrain.Tile(3, 3) == null && !d.Dirty, "saved it is");
        Check.Near(At(d, 100, 100), 5, .02f, "and read again it has the stroke");
        d.StopStreaming();
    }

    [Test]
    public static void AStrokeOverABorderLoadsAllItsTiles()
    {
        foreach (var kind in new[] { BrushKind.Raise, BrushKind.Material, BrushKind.Layer, BrushKind.Smooth })
        {
            using var p = new Place();
            var d = p.Open(); var all = p.Open(streams: false);
            Raise(d, new(33, 34)); Raise(all, new(33, 34));
            Raise(d, new(32, 32), kind: kind); Raise(all, new(32, 32), kind: kind);
            foreach (var (x, z) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
            {
                var (a, b) = (d.Terrain.Tile(x, z), all.Terrain.Tile(x, z));
                Check.That(a != null && a.Heights.AsSpan().SequenceEqual(b.Heights) && a.Materials.SequenceEqual(b.Materials) && a.Weights.AsSpan().SequenceEqual(b.Weights) && a.Layers[0].AsSpan().SequenceEqual(b.Layers[0]), $"{kind}: tile {x}_{z} as with all loaded");
            }
            d.Save();
            Check.That(Whole(p.Open(streams: false)) == Whole(all), $"{kind}: saved the tiles fit together");
        }
    }

    [Test]
    public static void ImagesReachTilesFarAway()
    {
        using var p = new Place();
        var d = p.Open();
        Raise(d, new(100, 100), new Symmetry(SymmetryKind.Both));
        foreach (var (x, z) in new[] { (100, 100), (-100, 100), (100, -100), (-100, -100) })
        {
            Check.That(d.Terrain.TryHeight(x, z, out float height), $"loaded at {x}, {z}");
            Check.Near(height, 5, .02f, "lifted there too");
        }
    }

    [Test]
    public static void StepsGoBackOverTilesLetGo()
    {
        using var p = new Place();
        var d = p.Open();
        string flat = Whole(d);
        var step = Raise(d, new(96, 96));
        string raised = Whole(d);
        d.Save();
        Look(d, new(-100, 0, -100));
        Check.That(d.Terrain.Tile(3, 3) == null, "its tiles are gone");
        step.Swap();
        Check.That(d.Terrain.Tile(3, 3) != null && d.Dirty && Whole(d) == flat, "undone all the same");
        step.Swap();
        Check.That(!d.Dirty && Whole(d) == raised, "and done again it is as saved");
        d.StopStreaming();
    }

    [Test]
    public static void AStepThatCannotBeLoadedChangesNothing()
    {
        using var p = new Place();
        var d = p.Open();
        var step = Raise(d, new(96, 96));
        d.Save();
        Look(d, new(-100, 0, -100));
        d.StopStreaming();
        File.WriteAllBytes(Path.Combine(p.Folder, "ground", "h_3_3.r16"), [1, 2, 3]);
        bool said = false;
        try { step.Swap(); } catch (InvalidDataException) { said = true; }
        Check.That(said && !d.Dirty, "it is said, and none of its tiles is changed");
    }

    [Test]
    public static void PicturesHoldTheWholeGround()
    {
        using var p = new Place();
        var d = p.Open();
        var picture = d.Export();
        Check.That(picture.Width == Across * Cells + 1 && d.Terrain.Tiles.Count == 0, "all of it, none stays loaded");
        // (one sample on a corner of four tiles)
        picture.Data[2 * (160 * picture.Width + 160)] ^= 1;
        var step = d.Import(picture);
        Check.That(d.Terrain.Tiles.Count == 4 && Whole(d) == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(picture.Data)), "only the tiles that differ are loaded");
        step.Swap();
        Check.That(!d.Dirty, "undone");
        Check.That(d.Import(d.Export()) == null, "the same picture changes nothing");
    }

    [Test]
    public static void DiagonalsAreFittedTileByTile()
    {
        using var p = new Place();
        var d = p.Open(streams: false);
        for (int z = -100; z < 100; z++) for (int x = -100; x < 100; x++) d.Terrain.SetSample(x, z, (ushort)(20000 + 300 * Math.Abs((x + z & 31) - 16)));
        d.Save();
        var streamed = p.Open();
        var (all, _) = d.FitDiagonals(); var (some, step) = streamed.FitDiagonals();
        Check.That(all > 0 && all == some, $"{all} cells with all loaded, {some} with few");
        streamed.Save(); d = p.Open(streams: false);
        Check.That(d.FitDiagonals().Changed == 0, "nothing was passed over");
        step.Swap();
        Check.That(streamed.Dirty, "one step for the whole");
    }

    [Test]
    public static void WhatWasLeftUnsavedIsTakenUp()
    {
        using var p = new Place();
        var d = p.Open();
        Raise(d, new(100, 100));
        string left = Path.Combine(p.Folder, "pending"), raised = Whole(d);
        d.KeepPending(left);
        var next = p.Open(pending: left);
        Check.That(next.Dirty && next.Terrain.Tiles.Count < 9 && Whole(next) == raised, "only its tiles, not saved still");
        next.Save();
        Check.That(!next.Dirty && Whole(p.Open()) == raised, "saved");
    }

    [Test]
    public static void StrokesGoToTheHandLayer()
    {
        using var p = new Place();
        var d = p.Open();
        d.StartHand();
        var step = Raise(d, new(96, 96));
        d.Save();
        var files = new TerrainFiles(Path.Combine(p.Folder, "ground"));
        Check.That(d.HasHand && d.TilesByHand == files.TilesByHand.Count && files.TilesByHand.Count > 0 && Array.TrueForAll(files.LoadGenerated(3, 3).Heights, h => h == files.LoadGenerated(0, 0).Heights[0]), "the generated ground stays flat");
        Check.Near(At(p.Open(), 100, 100), 5, .02f, "and is read with the stroke");
        step.Swap(); d.Save();
        Check.That(d.TilesByHand == 0, "undone and saved nothing is by hand");
        step.Swap(); d.Save();
        // The generator lifts everything by a metre.
        files = new TerrainFiles(Path.Combine(p.Folder, "ground"));
        files.WriteGenerated(files.Tiles.ToArray().Select(t => { var tile = files.LoadGenerated(t.X, t.Z); for (int i = 0; i < tile.Heights.Length; i++) tile.Heights[i] += 100; return tile; }));
        Check.That(d.ChangedOutside().Count > 0, "the editor sees it");
        d.Reload();
        while (d.Overlaps == null) Thread.Sleep(1);
        Check.That(d.Overlaps.Count > 0, "and lists what lies over other ground");
        var back = d.Answer(HandAnswer.Carry);
        while (d.Overlaps == null) Thread.Sleep(1);
        Check.That(d.Overlaps.Count == 0 && back != null, "until it is answered");
        Check.Near(At(d, 100, 100), 6, .02f, "carried along");
        d.Fold();
        Check.That(!d.HasHand && !d.Dirty, "folded");
        Check.Near(At(p.Open(), 100, 100), 6, .02f, "the ground is the same");
    }
}
