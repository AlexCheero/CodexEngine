using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Tests;

/// <summary>Ground changed by hand kept apart from ground a generator makes: the sum, what overlaps, the answers, the files.</summary>
static class TerrainHandTests
{
    const int N = 17;

    sealed class Place : IDisposable
    {
        public readonly string Folder = Path.Combine(Path.GetTempPath(), "codex-terrain-hand-test-" + Guid.NewGuid().ToString("N"));
        /// <summary>Read anew: only what the files hold counts.</summary>
        public TerrainFiles Files => new(Folder);

        public Place(int across = 1, int detail = 0)
        {
            var files = TerrainFiles.Create(Folder, Settings(detail));
            for (int x = 0; x < across; x++) files.Save(Ground(x, 0, 1000));
        }

        public void Dispose() { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }
    }

    static TerrainSettings Settings(int detail) => new()
    {
        Spacing = 1, Step = .01f, Base = -10, TileSamples = N, Levels = [0], Detail = detail == 0 ? new TerrainSettings().Detail : detail,
        Materials = [.. new[] { "grass", "rock", "sand", "mud", "snow", "ash" }.Select(n => new TerrainMaterial { Name = n })],
        Layers = [new() { Name = "cover", Cell = 1, Values = new() { ["low"] = 1 } }, new() { Name = "road", Cell = 1, Derived = true }],
    };

    static TerrainTile Ground(int x, int z, ushort height, params string[] materials)
    {
        var heights = new ushort[N * N]; Array.Fill(heights, height);
        return new() { X = x, Z = z, Heights = heights, Materials = materials.Length > 0 ? materials : ["grass"], Layers = new byte[2][] };
    }

    static void Edit(TerrainFiles files, int x, Action<TerrainTile> change) { var tile = files.Load(x, 0); change(tile); files.Save(tile); }

    static byte[] All(params byte[] weights) { var all = new byte[N * N * 4]; for (int i = 0; i < all.Length; i++) all[i] = weights[i % 4]; return all; }

    static bool Refuses(Action what) { try { what(); return false; } catch (InvalidOperationException) { return true; } }

    [Test]
    public static void TheSumIsTheGroundWithTheHandsEdits()
    {
        using var p = new Place();
        p.Files.StartHand();
        string before = Convert.ToHexString(File.ReadAllBytes(Path.Combine(p.Folder, "h_0_0.r16")));
        Edit(p.Files, 0, t => { t.Heights[40] = 1500; t.Weights = All(255, 0, 0, 0); t.Materials = ["grass", "rock"]; t.Weights[80] = 55; t.Weights[81] = 200; t.Layers[0] = new byte[(N - 1) * (N - 1)]; t.Layers[0][7] = 1; });
        Check.That(Convert.ToHexString(File.ReadAllBytes(Path.Combine(p.Folder, "h_0_0.r16"))) == before, "the generated heights stay as they were");
        var files = p.Files;
        var sum = files.Load(0, 0);
        int rock = Array.IndexOf(sum.Materials, "rock");
        Check.That(sum.Heights[40] == 1500 && sum.Heights[41] == 1000, "the height by hand, and the others generated");
        Check.That(rock >= 0 && sum.Weights[4 * 20 + rock] == 200, "the material by hand");
        Check.That(sum.Layers[0][7] == 1 && files.LoadLayer("cover", 0, 0)[7] == 1, "the painted layer by hand");
        var below = files.LoadGenerated(0, 0);
        Check.That(below.Heights[40] == 1000 && below.Layers[0]?[7] is null or 0, "without the hand layer it is as generated");
        Edit(p.Files, 0, t => { t.Heights[40] = 1000; t.Weights = null; t.Materials = ["grass"]; t.Layers[0][7] = 0; });
        Check.That(p.Files.TilesByHand.Count == 0, "changed back it is no edit any more");
    }

    [Test]
    public static void WithoutAHandLayerAllIsAsBefore()
    {
        using var p = new Place();
        Edit(p.Files, 0, t => t.Heights[40] = 1500);
        Check.That(p.Files.LoadGenerated(0, 0).Heights[40] == 1500 && !Directory.Exists(Path.Combine(p.Folder, TerrainFiles.HandFolder)), "a save goes to the tile's own files");
        Check.That(Refuses(() => p.Files.WriteGenerated([Ground(0, 0, 900)])), "generated ground does not go over it");
        Check.That(p.Files.Load(0, 0).Heights[40] == 1500, "nothing was written");
        p.Files.WriteGenerated([Ground(0, 0, 900)], over: true);
        Check.That(p.Files.Load(0, 0).Heights[40] == 900, "unless that is asked for");
    }

    [Test]
    public static void NewGroundKeepsTheEditsAndListsOverlaps()
    {
        using var p = new Place();
        p.Files.StartHand();
        Edit(p.Files, 0, t => { t.Heights[40] = 1500; t.Heights[100] = 1200; });
        Check.That(p.Files.WriteGenerated([Ground(0, 0, 1000)]) is { Written: 0, Overlaps.Count: 0 }, "the same ground is not written");

        var next = Ground(0, 0, 1000); next.Heights[40] = 1100; next.Heights[41] = 1300;
        var report = p.Files.WriteGenerated([next]);
        var sum = p.Files.Load(0, 0);
        Check.That(sum.Heights[40] == 1500 && sum.Heights[41] == 1300 && sum.Heights[100] == 1200, "new ground, and the edits over it");
        Check.That(report is { Written: 1, ByHand: 1, Overlaps.Count: 1 } && report.Overlaps[0] is { Part: HandPart.Heights, Count: 1 }, "only the one over changed ground is listed");
        Check.Near(report.Overlaps[0].Most, 1, .001f, "by how much, in metres");
        Edit(p.Files, 0, t => t.Heights[200] = 1400);
        Check.That(p.Files.Overlaps().Count == 1, "it stays listed when something else is changed");
        Edit(p.Files, 0, t => t.Heights[40] = 1600);
        Check.That(p.Files.Overlaps().Count == 0, "changed by hand anew it is settled");
    }

    [Test]
    public static void OverlapsAreAnswered()
    {
        foreach (var (answer, height) in new[] { (HandAnswer.Keep, 1500), (HandAnswer.Drop, 1100), (HandAnswer.Carry, 1600) })
        {
            using var p = new Place();
            p.Files.StartHand();
            Edit(p.Files, 0, t => { t.Heights[40] = 1500; t.Heights[100] = 1200; });
            var next = Ground(0, 0, 1000); next.Heights[40] = 1100;
            p.Files.WriteGenerated([next]);
            Check.That(Refuses(() => p.Files.Fold()), "no folding while something waits for an answer");
            Check.That(p.Files.Answer(answer) == 1 && p.Files.Overlaps().Count == 0, $"{answer}: nothing waits any more");
            var sum = p.Files.Load(0, 0);
            Check.That(sum.Heights[40] == height && sum.Heights[100] == 1200, $"{answer}: {sum.Heights[40]}, and the other edit is as it was");
            Check.That(p.Files.Fold() == 1 && !p.Files.HasHand, "folded");
            Check.That(p.Files.LoadGenerated(0, 0).Heights.AsSpan().SequenceEqual(sum.Heights), "the ground is the sum then");
        }
    }

    [Test]
    public static void AnEdgeIsAnsweredInBothTiles()
    {
        foreach (var answer in Enum.GetValues<HandAnswer>())
        {
            using var p = new Place(2);
            p.Files.StartHand();
            Edit(p.Files, 0, t => t.Heights[5 * N + N - 1] = 1500);
            Edit(p.Files, 1, t => t.Heights[5 * N] = 1500);
            Check.That(p.Files.WriteGenerated([Ground(0, 0, 1100), Ground(1, 0, 1100)]).Overlaps.Count == 2, "it is listed in both");
            p.Files.Answer(answer, [(0, 0)]);
            var files = p.Files;
            var terrain = new Terrain(files.Settings);
            terrain.Add(files.Load(0, 0)); terrain.Add(files.Load(1, 0));
            Check.That(files.Overlaps().Count == 0, $"{answer}: one answer for both");
        }
    }

    [Test]
    public static void ATileBesideAnEditIsMadeToMeetIt()
    {
        using var p = new Place();
        p.Files.StartHand();
        Edit(p.Files, 0, t => t.Heights[5 * N + N - 1] = 1500);
        p.Files.WriteGenerated([Ground(0, 0, 1000), Ground(1, 0, 1000)]);
        var files = p.Files;
        var terrain = new Terrain(files.Settings);
        terrain.Add(files.Load(0, 0)); terrain.Add(files.Load(1, 0));
        Check.That(files.Load(1, 0).Heights[5 * N] == 1500, "the new tile has the edge by hand");
    }

    [Test]
    public static void MaterialsAreKeptByName()
    {
        using var p = new Place();
        p.Files.StartHand();
        Edit(p.Files, 0, t => { t.Materials = ["grass", "rock"]; t.Weights = All(255, 0, 0, 0); t.Weights[0] = 0; t.Weights[1] = 255; });
        var next = Ground(0, 0, 1000, "rock", "grass"); next.Weights = All(0, 255, 0, 0);
        Check.That(p.Files.WriteGenerated([next]).Overlaps.Count == 0, "the same ground in another order is no overlap");
        var sum = p.Files.Load(0, 0);
        Check.That(sum.Weights[Array.IndexOf(sum.Materials, "rock")] == 255, "rock is rock still");

        // Four others that all show: there is no room for it.
        next = Ground(0, 0, 1000, "grass", "sand", "mud", "snow"); next.Weights = All(64, 64, 64, 63);
        var report = p.Files.WriteGenerated([next]);
        Check.That(report.Overlaps.Count == 1 && report.Overlaps[0].Why != null, "what finds no room is listed with the reason");
        Check.That(p.Files.WriteGenerated([Ground(0, 0, 1000)]).Overlaps.Count == 0 && p.Files.Load(0, 0) is var back && back.Weights[Array.IndexOf(back.Materials, "rock")] == 255, "and is there again once it does");
    }

    [Test]
    public static void ATileTakenAwayKeepsItsEdits()
    {
        using var p = new Place(2);
        p.Files.StartHand();
        Edit(p.Files, 1, t => t.Heights[40] = 1500);
        var report = p.Files.WriteGenerated([Ground(0, 0, 1000)], whole: true);
        Check.That(report is { Deleted: 1, Overlaps.Count: 1 } && report.Overlaps[0] is { TileX: 1, Why: not null } && !p.Files.Has(1, 0), "its edits are listed");
        p.Files.WriteGenerated([Ground(0, 0, 1000), Ground(1, 0, 1000)]);
        Check.That(p.Files.Load(1, 0).Heights[40] == 1500 && p.Files.Overlaps().Count == 0, "and over it again when it is back");
    }

    [Test]
    public static void WhatWasChangedBeforeBecomesTheHandLayer()
    {
        using var p = new Place();
        Edit(p.Files, 0, t => t.Heights[40] = 1500);
        Check.That(p.Files.StartHand([Ground(0, 0, 1000)]) == 1, "one tile was changed");
        Check.That(p.Files.LoadGenerated(0, 0).Heights[40] == 1000 && p.Files.Load(0, 0).Heights[40] == 1500, "the ground and the edit are apart");
    }

    [Test]
    public static void DerivedLayersAreTheGenerators()
    {
        using var p = new Place();
        p.Files.StartHand();
        var tile = Ground(0, 0, 1000); tile.Layers[1] = new byte[(N - 1) * (N - 1)]; tile.Layers[1][3] = 1;
        p.Files.WriteGenerated([tile]);
        Check.That(p.Files.LoadLayer("road", 0, 0)[3] == 1, "written with the tile");
        p.Files.WriteGenerated([Ground(0, 0, 1100)]);
        Check.That(p.Files.LoadLayer("road", 0, 0)[3] == 1, "left alone where the generator gives none");
    }

    [Test]
    public static void AStampIsAnotherAfterAnEdit()
    {
        using var p = new Place();
        p.Files.StartHand();
        ulong first = p.Files.StampOf(0, 0);
        p.Files.SaveLayer("road", 0, 0, Enumerable.Repeat((byte)1, (N - 1) * (N - 1)).ToArray());
        Check.That(p.Files.StampOf(0, 0) == first && p.Files.StampOf(5, 5) == 0, "a baked layer that shapes nothing does not count");
        Edit(p.Files, 0, t => t.Heights[40] = 1500);
        Check.That(p.Files.StampOf(0, 0) != first, "an edit by hand does");
    }

    [Test]
    public static void BuffersComeBack()
    {
        using var p = new Place();
        var buffers = new TerrainBuffers();
        var files = p.Files;
        var tile = files.Load(0, 0, buffers);
        var heights = tile.Heights;
        buffers.Return(tile);
        Check.That(tile.Heights == null && ReferenceEquals(files.Load(0, 0, buffers).Heights, heights), "the next tile is read into the same array");
    }
}
