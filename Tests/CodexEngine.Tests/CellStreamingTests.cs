using System.Collections.Concurrent;
using CodexEngine.Rendering;
using CodexEngine.Streaming;
using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

using N = System.Numerics;

/// <summary>Cells coming and going round a focus, and the ground they carry with them, without a device.</summary>
static class CellStreamingTests
{
    /// <summary>Cells 0 to 9 each way on the finest level, and the coarse ones over them.</summary>
    sealed class Source : ICellSource<string>
    {
        public readonly CellChanges<string> Changes = new(1);
        public readonly ConcurrentQueue<CellKey> Loaded = new();
        /// <summary>Workers wait here while it is not set.</summary>
        public readonly ManualResetEventSlim Go = new(true);
        public CellKey? Broken;
        public bool Exists(CellKey key) => key.X >= 0 && key.Z >= 0 && key.X < 10 >> 2 * key.Level && key.Z < 10 >> 2 * key.Level;
        public string Load(CellKey key, CancellationToken cancel)
        {
            Go.Wait(cancel);
            // (the workers finish out of order)
            Thread.Sleep((key.X * 7 + key.Z * 3) % 4);
            if (key == Broken) throw new InvalidDataException("broken");
            Loaded.Enqueue(key);
            return key.ToString();
        }
        public int Activate(CellKey key, string cell) { Changes.Activate(key, cell); return 1; }
        public void Deactivate(CellKey key, string cell) => Changes.Retire(key, cell);
        public void Discard(CellKey key, string cell) { }
    }

    static StreamingSettings Settings(float inner = 0) => new()
    {
        Levels = [new(10, 15, 25), new(40, 60, 80) { InnerRadius = inner }], Workers = 3, ActivationBudget = 2, Lookahead = 1,
    };

    /// <summary>After an update that waits, all the focus wants is in, and nothing more than its rings can hold.</summary>
    [Test]
    public static void AnUpdateCanWaitForAllCells()
    {
        var source = new Source();
        using var streamer = new WorldStreamer<string>(source, Settings());
        for (int i = 0; i < 12; i++)
        {
            var foci = new StreamingFocus[] { new(new(5 + i * 6, 0, 35), new(6, 0, 0)), new(new(95, 0, 95), default) { Reach = 1 } };
            Check.That(streamer.UpdateUntilReady(foci, 20_000) && streamer.AllReady(foci), $"step {i} is ready");
            for (int z = 0; z < 10; z++)
                for (int x = 0; x < 10; x++)
                {
                    var key = new CellKey(x, z, 0);
                    float d = Math.Min(streamer.Distance(key, foci[0].Position), streamer.Distance(key, foci[0].Position + foci[0].Velocity)), other = streamer.Distance(key, foci[1].Position);
                    if (d <= 15 || other <= 1) Check.That(streamer.IsActive(key), $"step {i}: {key} is in");
                    if (d > 25 && other > 25f / 15) Check.That(!streamer.IsActive(key), $"step {i}: {key} is out");
                }
        }
    }

    [Test]
    public static void NotReadyWhileACellLoads()
    {
        var source = new Source();
        using var streamer = new WorldStreamer<string>(source, Settings());
        var at = new N.Vector3(45, 0, 45);
        source.Go.Reset();
        streamer.Update(at, default);
        Check.That(!streamer.AllReady(at), "nothing is in yet");
        Check.That(!streamer.UpdateUntilReady([new(at, default)], 3), "it gives up");
        source.Go.Set();
        Check.That(streamer.UpdateUntilReady([new(at, default)], 20_000), "then they come");
        Check.That(streamer.AllReady(new N.Vector3(-500, 0, -500)), "where the world has nothing there is nothing to wait for");
    }

    /// <summary>A cell that cannot be read never comes, and one that a finer level covers is not waited for.</summary>
    [Test]
    public static void FailedAndCoveredCells()
    {
        var source = new Source { Broken = new(4, 4, 0) };
        using (var streamer = new WorldStreamer<string>(source, Settings()))
            Check.That(!streamer.UpdateUntilReady([new(new(45, 0, 45), default)], 200), "the broken cell is missed");
        source = new Source();
        using (var streamer = new WorldStreamer<string>(source, Settings(inner: 1000)))
        {
            Check.That(streamer.UpdateUntilReady([new(new(45, 0, 45), default)], 20_000), "ready");
            foreach (var (key, _) in streamer.Active) Check.That(key.Level == 0, $"{key} is covered");
        }
    }

    [Test]
    public static void ChangesComeInTheOrderOfTheirKeys()
    {
        var source = new Source();
        var streamer = new WorldStreamer<string>(source, Settings());
        streamer.UpdateUntilReady([new(new(45, 0, 45), default)], 20_000);
        source.Changes.Sort();
        var came = source.Changes.Activated.ToArray();
        Check.That(came.Length == streamer.Active.Count && source.Changes.Retired.Length == 0, "each that came");
        Check.That(came.Select(c => c.Key).SequenceEqual(came.Select(c => c.Key).OrderBy(k => k.Level).ThenBy(k => k.Z).ThenBy(k => k.X)), "level, Z, X");
        Check.That(came.All(c => c.Cell == c.Key.ToString()), "each with its own");
        source.Changes.Clear();
        Check.That(source.Changes.Activated.Length == 0, "cleared");
        streamer.Dispose();
        source.Changes.Sort();
        var went = source.Changes.Retired.ToArray();
        Check.That(went.SequenceEqual(came), "all are given back at the end, in the same order");
    }

    [Test]
    public static void StorageGivesBackWhatItWasGiven()
    {
        var storage = new CellStorage<byte[]>(2);
        Check.That(storage.Take() == null, "empty at first");
        byte[] a = new byte[1], b = new byte[2], c = new byte[4];
        storage.Return(a); storage.Return(b); storage.Return(c);
        Check.That(storage.Measure(static x => x.Length) == (3, 2), "no more than two wait");
        Check.That(storage.Take() == b && storage.Take() == a && storage.Take() == null, "the last first");
    }

    static (int X, int Z) Place(int i, int row) => (i % row, i / row);

    /// <summary>Every block covers its own part of the cell once, all triangles turned one way; the skirt closes round the border.</summary>
    [Test]
    public static void BlocksCoverTheCell()
    {
        const int quads = 12, blocks = 4, side = quads / blocks, row = quads + 1;
        var ground = new CellGround(quads, blocks);
        var indices = ground.Indices;
        Check.That(ground.BlockIndexCount * blocks * blocks == ground.SkirtStart && ground.SkirtStart + ground.SkirtIndexCount == indices.Length, "the counts add up");
        for (int block = 0; block < blocks * blocks; block++)
        {
            long area = 0;
            for (int t = block * ground.BlockIndexCount; t < (block + 1) * ground.BlockIndexCount; t += 3)
            {
                var (a, b, c) = (Place(indices[t], row), Place(indices[t + 1], row), Place(indices[t + 2], row));
                foreach (var p in new[] { a, b, c })
                    Check.That(p.X >= block % blocks * side && p.X <= (block % blocks + 1) * side && p.Z >= block / blocks * side && p.Z <= (block / blocks + 1) * side, $"block {block} keeps to its part");
                long twice = (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
                Check.That(twice == -1, "half a quad, turned as the others");
                area -= twice;
            }
            Check.That(area == 2 * side * side, $"block {block} is whole");
        }
        Check.That(ground.Edge.Length == 4 * quads && ground.Edge.ToArray().Distinct().Count() == 4 * quads, "each point of the border once");
        for (int i = 0; i < ground.Edge.Length; i++)
        {
            var (a, b) = (Place(ground.Edge[i], row), Place(ground.Edge[(i + 1) % ground.Edge.Length], row));
            Check.That(Math.Abs(a.X - b.X) + Math.Abs(a.Z - b.Z) == 1, "one after the other");
            int t = ground.SkirtStart + i * 6, under = ground.GridPoints + i, next = ground.GridPoints + (i + 1) % ground.Edge.Length;
            Check.That(indices.Slice(t, 6).SequenceEqual(new[] { ground.Edge[i], ground.Edge[(i + 1) % ground.Edge.Length], under, ground.Edge[(i + 1) % ground.Edge.Length], next, under }), "two triangles under each piece");
        }
        try { _ = new CellGround(10, 4); } catch (ArgumentException) { return; }
        Check.That(false, "10 quads are not 4 blocks");
    }

    [Test]
    public static void ACellCanLeaveTrianglesOut()
    {
        const int quads = 4;
        var ground = new CellGround(quads);
        var cut = new byte[quads * quads];
        Check.That(ground.Without(cut, 1, 2).AsSpan().SequenceEqual(ground.Indices), "nothing left out: the shared triangles, as they lie");
        cut[5] = 1; cut[6] = 2; cut[7] = 3;
        var own = ground.Without(cut, 1, 2);
        Check.That(own.Length == ground.Indices.Length - 4 * 3, "four triangles fewer");
        // (quad 5 is the second of the second row: a, b, c, d = 6, 7, 11, 12)
        Check.That(own.AsSpan(5 * 6, 3).SequenceEqual(new[] { 7, 11, 12 }), "of the first quad the second stays");
        Check.That(own.AsSpan(5 * 6 + 3, 3).SequenceEqual(new[] { 7, 12, 8 }), "of the second the first");
        Check.That(own.AsSpan(own.Length - ground.SkirtIndexCount).SequenceEqual(ground.Indices[ground.SkirtStart..]), "the skirt is whole");
    }

    /// <summary>The ground to collide with runs on under the neighbours, sinking, and level where there is none.</summary>
    [Test]
    public static void SolidGroundRunsOnUnderTheNeighbours()
    {
        const int quads = 4, skirt = 2, across = quads + 1 + 2 * skirt;
        const float step = 2, slope = .1f;
        // One slope over all cells: a height is what its place says.
        static float At(int x, int z) => x + 10 * z;
        static float[] Cell(int cx, int cz)
        {
            var h = new float[(quads + 1) * (quads + 1)];
            for (int z = 0; z <= quads; z++) for (int x = 0; x <= quads; x++) h[z * (quads + 1) + x] = At(cx * quads + x, cz * quads + z);
            return h;
        }
        var asked = new List<(int, int)>();
        var positions = new List<float> { 1, 2, 3 };
        var indices = new List<int>();
        CellGround.AddSolid(positions, indices, Cell(0, 0), quads, step, new(100, 200), skirt, slope, (dx, dz) => { asked.Add((dx, dz)); return dx > 0 ? null : Cell(dx, dz); });
        Check.That(positions.Count == 3 + 3 * across * across && indices.Count == 6 * (across - 1) * (across - 1), "all of it is there");
        Check.That(asked.Count == 8 && asked.Distinct().Count() == 8, "each neighbour asked for once");
        Check.That(indices.Min() == 1 && indices.Max() == across * across, "after what the mesh had");
        for (int z = -skirt; z <= quads + skirt; z++)
            for (int x = -skirt; x <= quads + skirt; x++)
            {
                int i = 3 + 3 * ((z + skirt) * across + x + skirt);
                int off = Math.Max(Math.Max(-x, x - quads), Math.Max(-z, z - quads));
                float expected = off <= 0 ? At(x, z) : x > quads ? At(quads, Math.Clamp(z, 0, quads)) : At(x, z) - off * step * slope;
                Check.Near(positions[i], 100 + x * step, .001f, "x"); Check.Near(positions[i + 2], 200 + z * step, .001f, "z");
                Check.Near(positions[i + 1], expected, .001f, $"height at {x}, {z}");
            }
    }

    [Test]
    public static void PointsOfACellToDraw()
    {
        const int quads = 4, points = (quads + 1) * (quads + 1);
        var ground = new CellGround(quads, 2);
        var heights = new float[points];
        var weights = new byte[4 * points];
        for (int i = 0; i < points; i++) { heights[i] = i % (quads + 1); weights[4 * i + 1] = (byte)i; }
        var mesh = new CellGroundMesh(ground, new(10, 20), 1, heights, weights, 3, drawSkirt: false);
        Check.That(mesh.Points.Length == ground.Points && mesh.Lowest == 0 && mesh.Highest == quads && mesh.IndexCount == ground.SkirtStart, "its counts");
        var middle = mesh.Points[2 * (quads + 1) + 2];
        Check.That(middle.Position == new Vector3(12, 2, 22) && middle.Weights.G == 12, "a point");
        Check.That((middle.Normal - Vector3.Normalize(new Vector3(-1, 1, 0))).Length() < 1e-5f, "it leans away from the rise");
        for (int i = 0; i < ground.Edge.Length; i++)
            Check.That(mesh.Points[points + i].Position == mesh.Points[ground.Edge[i]].Position - new Vector3(0, 3, 0), "the skirt hangs from the border");
        Check.That(new CellGroundMesh(ground, default, 1, heights, weights, 3, drawSkirt: true).IndexCount == ground.Indices.Length, "with its skirt");
        Check.That(new CellGroundMesh(ground, default, 1, heights, weights, 3, drawSkirt: true, own: new int[9]).IndexCount == 9, "its own triangles");
        // (nothing of a device's to let go of)
        mesh.Dispose();
    }

    /// <summary>A coarse cell's ground is drawn in runs of the blocks whose finer cells are not in; a run starts in view.</summary>
    [Test]
    public static void ACoarseCellIsDrawnWhereNoFinerOneIsIn()
    {
        // (looking down on X 0 to 100, Z 0 to 100)
        var frustum = new BoundingFrustum(Matrix.CreateLookAt(new(50, 100, 50), new(50, 0, 50), new(0, 0, -1)) * Matrix.CreateOrthographic(100, 100, 1, 200));
        List<(int, int)> Runs(CellBounds bounds, ulong covered)
        {
            var runs = new List<(int, int)>();
            for (int at = 0; bounds.NextRun(covered, frustum, ref at, out int first, out int count); ) runs.Add((first, count));
            return runs;
        }
        var bounds = new CellBounds(new(0, 0), 100, -1, 1, 4);
        Check.That(bounds.Children.Length == 16 && bounds.Children[6].Min == new Vector3(50, -1, 25) && bounds.Children[6].Max == new Vector3(75, 1, 50), "a child's box");
        Check.That(Runs(bounds, 0).SequenceEqual([(0, 16)]), "all in one");
        Check.That(Runs(bounds, 0xFFFF).Count == 0, "nothing under finer cells");
        Check.That(Runs(bounds, 0b0000_0110_0000_0001).SequenceEqual([(1, 8), (11, 5)]), "round the finer cells");
        // Moved so that only its first column is in view: a run starts there and goes on.
        var aside = new CellBounds(new(80, 0), 100, -1, 1, 4);
        Check.That(Runs(aside, 0b0000_0000_0001_0000).SequenceEqual([(0, 4), (8, 8)]), "the block out of view at the start of a run is not drawn");
        Check.That(aside.Shows(0, 0, frustum) && !aside.Shows(1, 0, frustum) && !aside.Shows(0, 1, frustum), "a part shows when it is in view and not covered");
        aside.Include(new(95, 0, 10), 20, 1);
        Check.That(aside.Shows(0, 1, frustum) && aside.Whole.Min.X == 75 && aside.Whole.Min.Z == -10, "a thing that reaches out widens both boxes");
        var fine = new CellBounds(new(0, 0), 10, 0, 1);
        fine.Include(new(0, 5, 0), 1, 0);
        Check.That(fine.Children == null && fine.Whole.Max.Y == 6, "a cell of the finest level has one box");
    }
}
