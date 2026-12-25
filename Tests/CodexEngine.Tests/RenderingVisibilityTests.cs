using CodexECS;
using CodexEngine.Rendering;
using Microsoft.Xna.Framework;
using N = System.Numerics;
using SphereTests = CodexEngine.Runtime.SphereTests;

namespace CodexEngine.Tests;

/// <summary>What the CPU leaves out of a frame: the occluders' small depth image, the grid of still things, spheres against volumes.</summary>
static class RenderingVisibilityTests
{
    static readonly Matrix View = Matrix.CreateLookAt(Vector3.Zero, Vector3.Forward, Vector3.Up);
    static readonly Matrix Projection = Matrix.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 16 / 9f, .1f, 500);
    static readonly BoundingFrustum Frustum = new(View * Projection);
    static readonly OccluderMesh Square = new([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3]);

    static Occluder Wall(float x, float y, float z, float half, float turn = 0) => new()
    {
        Mesh = Square, World = Matrix.CreateScale(half) * Matrix.CreateRotationY(turn) * Matrix.CreateTranslation(x, y, z),
        Bounds = new(new(x, y, z), half * 1.4143f),
    };

    static OcclusionBuffer Built(params Occluder[] walls)
    {
        var buffer = new OcclusionBuffer();
        buffer.Build(walls, View, Projection, Frustum, Vector3.Zero);
        return buffer;
    }

    /// <summary>The same with the vectors and without.</summary>
    static bool Hidden(OcclusionBuffer buffer, BoundingSphere sphere)
    {
        bool wide = buffer.Hidden(sphere);
        SphereTests.ForceScalar = true;
        try { Check.That(buffer.Hidden(sphere) == wide, $"with vectors {wide}, without the other, for {sphere}"); }
        finally { SphereTests.ForceScalar = false; }
        return wide;
    }

    [Test]
    public static void OnlyWhatIsWhollyBehindAWallIsHidden()
    {
        var buffer = Built(Wall(0, 0, -10, 5));
        Check.That(buffer.Occluders == 1 && buffer.Triangles == 2, "the wall is drawn");
        Check.That(Hidden(buffer, new(new(0, 0, -20), 1)) && Hidden(buffer, new(new(5, 4, -20), 1)) && Hidden(buffer, new(new(0, 0, -100), 20)), "behind it");
        Check.That(!Hidden(buffer, new(new(0, 0, -5), 1)) && !Hidden(buffer, new(new(0, 0, -10), 1)), "before it, and in it");
        Check.That(!Hidden(buffer, new(new(10, 0, -20), 1)) && !Hidden(buffer, new(new(20, 0, -20), 1)), "looking out past its edge, and beside it");
        Check.That(!Hidden(buffer, new(Vector3.Zero, 1)) && !Hidden(buffer, new(new(0, 0, 20), 1)), "round the eye, and behind it");
    }

    [Test]
    public static void WithoutOccludersNothingIsHidden()
    {
        var buffer = Built();
        Check.That(buffer.Occluders == 0 && !buffer.Hidden(new(new(0, 0, -20), 1)), "none");
        // (one hidden before is not so any more)
        buffer.Build([Wall(0, 0, -10, 5)], View, Projection, Frustum, Vector3.Zero);
        Check.That(buffer.Hidden(new(new(0, 0, -20), 1)), "a wall comes");
        buffer.Build([], View, Projection, Frustum, Vector3.Zero);
        Check.That(!buffer.Hidden(new(new(0, 0, -20), 1)), "and goes");
        Check.That(Built(Wall(0, 0, -10, .2f)).Occluders == 0, "too small to be worth it");
        Check.That(Built(Wall(0, 0, 10, 5)).Occluders == 0, "out of view");
    }

    [Test]
    public static void TheBudgetGoesToWhatCoversMostForItsTriangles()
    {
        var buffer = new OcclusionBuffer { TriangleBudget = 3 };
        buffer.Build([Wall(-10, 0, -40, 5), Wall(0, 0, -10, 5)], View, Projection, Frustum, Vector3.Zero);
        Check.That(buffer.Occluders == 1 && buffer.Triangles == 2 && buffer.Hidden(new(new(0, 0, -20), 1)), "the nearer wall is taken");
    }

    [Test]
    public static void WhatIsHiddenIsHiddenInTruth()
    {
        // Never hides what a ray reaches: the wrong way round costs a hole in the picture.
        var random = new Random(8);
        var walls = Enumerable.Range(0, 12).Select(_ => Wall(random.NextSingle() * 40 - 20, random.NextSingle() * 16 - 8, -10 - random.NextSingle() * 30, 2 + random.NextSingle() * 6, random.NextSingle() * 2 - 1)).ToArray();
        var buffer = Built(walls);
        bool Reached(Vector3 p)
        {
            var way = p;
            foreach (var wall in walls)
            {
                var back = Matrix.Invert(wall.World);
                var a = Vector3.Transform(Vector3.Zero, back); var b = Vector3.Transform(way, back);
                if (a.Z * b.Z >= 0) continue;
                var at = Vector3.Lerp(a, b, a.Z / (a.Z - b.Z));
                if (MathF.Abs(at.X) < 1 && MathF.Abs(at.Y) < 1) return false;
            }
            return true;
        }
        int hidden = 0;
        for (int i = 0; i < 3000; i++)
        {
            var sphere = new BoundingSphere(new(random.NextSingle() * 80 - 40, random.NextSingle() * 40 - 20, -5 - random.NextSingle() * 80), .3f + random.NextSingle() * 2);
            if (!Hidden(buffer, sphere)) continue;
            hidden++;
            for (int k = 0; k < 20; k++)
            {
                var d = Vector3.Normalize(new(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f));
                var p = sphere.Center + d * sphere.Radius;
                // (a slit between two walls narrower than the image's pixel is lost in it: a point is in sight when the pixel round it is)
                float pixel = -p.Z * 2 * 16 / 9 / 256;
                bool open = true;
                for (int side = 0; side < 9 && open; side++) open = Reached(p + new Vector3((side % 3 - 1) * pixel, (side / 3 - 1) * pixel, 0));
                Check.That(!open, $"a point of {sphere} is in sight: {p}");
            }
        }
        Check.That(hidden > 100, $"{hidden} hidden");
    }

    [Test]
    public static void ThreadsDrawTheSameImage()
    {
        var random = new Random(3);
        var walls = Enumerable.Range(0, 40).Select(_ => Wall(random.NextSingle() * 60 - 30, random.NextSingle() * 30 - 15, -10 - random.NextSingle() * 40, 1 + random.NextSingle() * 5)).ToArray();
        using var jobs = new JobScheduler(3);
        var one = Built(walls);
        var many = new OcclusionBuffer();
        many.Build(walls, View, Projection, Frustum, Vector3.Zero, jobs);
        for (int i = 0; i < 2000; i++)
        {
            var sphere = new BoundingSphere(new(random.NextSingle() * 80 - 40, random.NextSingle() * 40 - 20, -random.NextSingle() * 80), random.NextSingle() * 2);
            Check.That(one.Hidden(sphere) == many.Hidden(sphere), $"{sphere}");
        }
    }

    static VisibilityItem Item(float x, float z, float radius = 1, float reach = 0, VisibilityTraits traits = VisibilityTraits.Caster, Vector3 coarser = default) =>
        new() { Bounds = new(new(x, 0, z), radius), MaxDistance = reach, Traits = traits, CoarserBelow = coarser };

    static int[] Seen(VisibilityGrid grid) => [.. Enumerable.Range(0, grid.Cells).SelectMany(c => grid.SeenIn(c).ToArray()).Order()];
    static int[] Casters(VisibilityGrid grid) => [.. Enumerable.Range(0, grid.Cells).SelectMany(c => grid.CastersIn(c).ToArray()).Order()];
    static bool Are(int[] found, params int[] expected) => found.SequenceEqual(expected);

    [Test]
    public static void TheGridSeesWhatTheViewDoes()
    {
        var grid = new VisibilityGrid([Item(0, -20), Item(0, 20), Item(2, -21), Item(0, -60, reach: 50), Item(0, -45, reach: 50), Item(200, -20)], 10);
        Check.That(grid.Items == 6 && grid.Cells == 6, $"{grid.Cells} cells");
        grid.Cull(new VisibilityView { Frustum = Frustum });
        Check.That(Are(Seen(grid), 0, 2, 4) && grid.SeenCount == 3, $"seen {string.Join(" ", Seen(grid))}");
        Check.That(Casters(grid).Length == 0, "no casters asked for");
        grid.Hide(2, true);
        grid.Cull(new VisibilityView { Frustum = Frustum });
        Check.That(Are(Seen(grid), 0, 4), "one hidden");
        grid.Hide(2, false);
        grid.Cull(new VisibilityView { Frustum = Frustum });
        Check.That(Are(Seen(grid), 0, 2, 4), "and shown again");
        for (int c = 0; c < grid.Cells; c++)
            foreach (int i in grid.ItemsIn(c)) Check.That(grid.CellBounds(c).Contains(new BoundingSphere(new(i switch { 0 => 0, 1 => 0, 2 => 2, 5 => 200, _ => 0 }, 0, i switch { 0 => -20, 1 => 20, 2 => -21, 3 => -60, 4 => -45, _ => -20 }), .99f)) == ContainmentType.Contains, "a cell's bounds hold its items");
    }

    [Test]
    public static void SizeOnTheScreenChoosesTheLevel()
    {
        var levels = new Vector3(40, 20, 10);
        var grid = new VisibilityGrid([Item(0, -10, coarser: levels), Item(0, -30, coarser: levels), Item(0, -70, coarser: levels), Item(0, -150, coarser: levels), Item(0, -400, coarser: levels), Item(0, -70), Item(0, -70, coarser: new(40, 0, 0))], 1000);
        grid.Cull(new VisibilityView { Frustum = Frustum, PixelScale = 1000, MinPixels = 4, CasterVolume = Frustum });
        var at = new Dictionary<int, byte>();
        for (int i = 0; i < grid.SeenIn(0).Length; i++) at[grid.SeenIn(0)[i]] = grid.LevelsIn(0)[i];
        for (int c = 1; c < grid.Cells; c++) for (int i = 0; i < grid.SeenIn(c).Length; i++) at[grid.SeenIn(c)[i]] = grid.LevelsIn(c)[i];
        Check.That(at.Count == 6 && grid.TooSmallCount == 1 && !at.ContainsKey(4), $"{at.Count} seen, {grid.TooSmallCount} too small");
        Check.That(at[0] == 0 && at[1] == 1 && at[2] == 2 && at[3] == 3, $"levels {at[0]} {at[1]} {at[2]} {at[3]}");
        Check.That(at[5] == 0 && at[6] == 1, "one without levels, one with a single one");
        Check.That(Casters(grid).Length == 7, "too small to be seen may still cast");
    }

    [Test]
    public static void CastersAreFoundByVolumeOrByQuestion()
    {
        var grid = new VisibilityGrid([Item(0, -20), Item(0, 20), Item(0, 24, traits: VisibilityTraits.None), Item(5, 20, reach: 10), Item(300, 0)], 10);
        var volume = new BoundingFrustum(Matrix.CreateLookAt(new(0, 50, 0), Vector3.Zero, Vector3.Forward) * Matrix.CreateOrthographic(100, 100, 1, 100));
        grid.Cull(new VisibilityView { Frustum = Frustum, CasterVolume = volume });
        Check.That(Are(Seen(grid), 0) && Are(Casters(grid), 0, 1), $"casters {string.Join(" ", Casters(grid))}");
        grid.Cull(new VisibilityView { Frustum = Frustum, Casts = s => volume.Intersects(s) });
        Check.That(Are(Casters(grid), 0, 1), "the same by a question");
        for (int c = 0; c < grid.Cells; c++)
            for (int i = 0; i < grid.CastersIn(c).Length; i++) Check.That(grid.ItemsIn(c)[grid.CasterSlotsIn(c)[i]] == grid.CastersIn(c)[i], "slots");
    }

    [Test]
    public static void WhatMovesInItsCellGoesWithTheCell()
    {
        // 25 m to the side at 20 m away: out of view, but its neighbour in the cell is in it.
        var grid = new VisibilityGrid([Item(30, -20), Item(60, -20, traits: VisibilityTraits.Unbounded | VisibilityTraits.Caster, reach: 5), Item(60, -20)], 100);
        grid.Cull(new VisibilityView { Frustum = Frustum, CasterVolume = Frustum, PixelScale = 100, MinPixels = 1 });
        Check.That(Are(Seen(grid), 0, 1) && Are(Casters(grid), 0, 1), $"{string.Join(" ", Seen(grid))}; {string.Join(" ", Casters(grid))}");
    }

    [Test]
    public static void WhatOccludersHideIsCounted()
    {
        var buffer = Built(Wall(0, 0, -10, 6));
        var grid = new VisibilityGrid([Item(0, -20), Item(1, -20), Item(0, -5), Item(30, -20), Item(0, -30), Item(32, -30, 2)], 10);
        grid.Cull(new VisibilityView { Frustum = Frustum, Occlusion = buffer });
        Check.That(Are(Seen(grid), 2, 3, 5) && grid.OccludedCount == 3, $"{string.Join(" ", Seen(grid))}, {grid.OccludedCount} hidden");
    }

    [Test]
    public static void ThreadsSeeTheSame()
    {
        var random = new Random(5);
        var items = Enumerable.Range(0, 4000).Select(_ => Item(random.NextSingle() * 400 - 200, random.NextSingle() * 400 - 200, random.NextSingle() * 3, random.Next(2) * 100, coarser: new(30, 20, 10))).ToArray();
        VisibilityGrid a = new([.. items]), b = new([.. items]), c = new([.. items]);
        var view = new VisibilityView { Frustum = Frustum, PixelScale = 500, MinPixels = 3, CasterVolume = Frustum };
        using var jobs = new JobScheduler(3);
        a.Cull(view); b.Cull(view, jobs, 1);
        SphereTests.ForceScalar = true;
        try { c.Cull(view); } finally { SphereTests.ForceScalar = false; }
        Check.That(a.SeenCount > 200 && a.SeenCount == b.SeenCount && a.TooSmallCount == b.TooSmallCount, $"{a.SeenCount} and {b.SeenCount}");
        for (int i = 0; i < a.Cells; i++)
            foreach (var other in new[] { b, c })
                Check.That(a.SeenIn(i).SequenceEqual(other.SeenIn(i)) && a.LevelsIn(i).SequenceEqual(other.LevelsIn(i)) && a.CastersIn(i).SequenceEqual(other.CastersIn(i)), "in the same order");
        // ... and the same as one at a time.
        var expected = Enumerable.Range(0, items.Length).Where(i =>
        {
            float d = items[i].Bounds.Center.Length();
            return Frustum.Intersects(items[i].Bounds) && (items[i].MaxDistance <= 0 || d <= items[i].MaxDistance) && (d <= items[i].Bounds.Radius || items[i].Bounds.Radius / d * 500 >= 3);
        }).ToArray();
        Check.That(Seen(a).SequenceEqual(expected), $"{a.SeenCount}, one at a time {expected.Length}");
    }

    [Test]
    public static void SpheresAreCulledAsTheVolumesWould()
    {
        var random = new Random(6);
        var bounds = Enumerable.Range(0, 1003).Select(_ => new BoundingSphere(new(random.NextSingle() * 60 - 30, random.NextSingle() * 60 - 30, random.NextSingle() * 60 - 40), random.NextSingle() * 4)).ToArray();
        var set = SphereCulling.SetOf(bounds);
        var culled = new int[set.Padded];
        SphereCulling.CullByFrustum(set, Frustum, culled);
        for (int i = 0; i < bounds.Length; i++) Check.That(culled[i] == 0 == Frustum.Intersects(bounds[i]), $"{bounds[i]} and the frustum");
        Array.Clear(culled);
        var ball = new BoundingSphere(new(3, 4, -5), 12);
        SphereCulling.CullBySphere(set, ball, culled);
        for (int i = 0; i < bounds.Length; i++) Check.That(culled[i] == 0 == ball.Intersects(bounds[i]), $"{bounds[i]} and the ball");
    }

    [Test]
    public static void ACellsBoxesGrowRoundWhatStandsInIt()
    {
        var cell = new CellBounds(new(0, -40), 40, 0, 5, 2);
        Check.That(cell.Children.Length == 4 && cell.Children[1].Min == new Vector3(20, 0, -40) && cell.Children[2].Max == new Vector3(20, 5, 0), "z * across + x");
        cell.Include(new(39, 10, -30), 3, 1);
        Check.That(cell.Whole.Max == new Vector3(42, 13, 0) && cell.Children[1].Max == new Vector3(42, 13, -20) && cell.Children[0].Max.Y == 5, "its own and the whole");
        new CellBounds(default, 10, 0, 1).Include(new(20, 0, 0), 1, 3);
        // Looking along -z from the origin 90 degrees up and down, 121 across: all four are in view.
        int at = 0;
        Check.That(cell.NextRun(0, Frustum, ref at, out int first, out int count) && first == 0 && count == 4 && !cell.NextRun(0, Frustum, ref at, out _, out _), "all in one run");
        at = 0;
        Check.That(cell.NextRun(0b0010, Frustum, ref at, out first, out count) && first == 0 && count == 1, "up to the one that is in");
        Check.That(cell.NextRun(0b0010, Frustum, ref at, out first, out count) && first == 2 && count == 2, "and on after it");
        at = 0;
        Check.That(!cell.NextRun(0b1111, Frustum, ref at, out _, out count) && count == 0, "nothing where all are in");
        var away = new BoundingFrustum(Matrix.CreateLookAt(new(0, 0, 10), new(0, 0, 20), Vector3.Up) * Projection);
        Check.That(!cell.Shows(0, 0, away) && cell.Shows(0, 0, Frustum), "behind the eye");
    }
}
