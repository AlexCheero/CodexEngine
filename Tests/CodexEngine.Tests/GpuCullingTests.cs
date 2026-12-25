using CodexEngine.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>What the GPU leaves out, and instances kept in pages: read back from the buffers it writes.</summary>
static class GpuCullingTests
{
    struct Thing
    {
        public Matrix World;
        public static readonly VertexDeclaration Layout = new(
            new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1), new VertexElement(16, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 2),
            new VertexElement(32, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 3), new VertexElement(48, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 4));
    }

    static readonly Matrix Projection = Matrix.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1, .1f, 100);
    static readonly BoundingSphere Unit = new(Vector3.Zero, 1);

    static VertexBuffer Things(params Vector3[] places)
    {
        var buffer = new VertexBuffer(GpuLab.Current, Thing.Layout, places.Length, BufferUsage.None);
        buffer.SetData(Array.ConvertAll(places, p => new Thing { World = Matrix.CreateTranslation(p) }));
        return buffer;
    }

    static uint[][] Arguments(GpuInstanceCulling culling)
    {
        var words = new uint[culling.Draws * 5];
        culling.Arguments.GetData<uint>(words);
        return [.. words.Chunk(5)];
    }

    static Vector3[] Kept(GpuInstanceCulling culling, int group, int view, uint count)
    {
        var all = new Thing[culling.Output.VertexCount];
        culling.Output.GetData(all);
        return [.. all.Skip(culling.OutputOffset(group, view)).Take((int) count).Select(t => t.World.Translation).OrderBy(p => p.X).ThenBy(p => p.Z)];
    }

    [Test(Gpu = true)]
    public static void EachViewKeepsWhatItsVolumeTouches()
    {
        _ = GpuLab.Device;
        using var culling = new GpuInstanceCulling(GpuLab.Current, Thing.Layout);
        // The first three of one model, the others of a second: before the eye, behind it, at the edge; far left, before, past the far plane.
        using var things = Things(new(0, 0, -10), new(0, 0, 10), new(11, 0, -10), new(-30, 0, -10), new(5, 0, -20), new(0, 0, -103));
        culling.Begin(2);
        culling.SetView(0, Projection);
        culling.SetView(1, Matrix.CreateRotationY(MathF.PI) * Projection);
        int first = culling.AddGroup(Unit, 0, 3), second = culling.AddGroup(Unit, 3, 3);
        culling.AddDraw(first, 0, 36, 7, 2); culling.AddDraw(first, 0, 12, 100);
        culling.AddDraw(second, 0, 6, 0); culling.AddDraw(first, 1, 36, 7, 2);
        Check.That(culling.Cull(things) && culling.Draws == 4, "culled");
        var a = Arguments(culling);
        Check.That(a[0].SequenceEqual(new uint[] { 36, 2, 7, 2, 0 }) && a[1].SequenceEqual(new uint[] { 12, 2, 100, 0, 0 }), $"the first model in view 0: {string.Join(" ", a[0])}, {string.Join(" ", a[1])}");
        Check.That(a[2][1] == 1 && a[3][1] == 1, $"the second there {a[2][1]}, the first in view 1 {a[3][1]}");
        Check.That(Kept(culling, first, 0, 2).SequenceEqual([new(0, 0, -10), new(11, 0, -10)]), "the one ahead and the one at the edge");
        Check.That(Kept(culling, second, 0, 1)[0] == new Vector3(5, 0, -20) && Kept(culling, first, 1, 1)[0] == new Vector3(0, 0, 10), "each its own");
        culling.Begin(1);
        Check.That(!culling.Cull(things), "nothing described, nothing drawn");
    }

    [Test(Gpu = true)]
    public static void ManyInstancesAreCountedAsOnTheCpu()
    {
        _ = GpuLab.Device;
        var random = new Random(4);
        var places = Enumerable.Range(0, 5000).Select(_ => new Vector3(random.NextSingle() * 120 - 60, random.NextSingle() * 120 - 60, random.NextSingle() * -120)).ToArray();
        using var culling = new GpuInstanceCulling(GpuLab.Current, Thing.Layout);
        using var things = Things(places);
        culling.Begin(1);
        culling.SetView(0, Projection);
        int g = culling.AddGroup(Unit, 0, places.Length);
        culling.SetInstanceBounds(17, new BoundingSphere(Vector3.Zero, float.PositiveInfinity));
        culling.AddDraw(g, 0, 3, 0);
        culling.Cull(things);
        var frustum = new BoundingFrustum(Projection);
        Plane[] sides = [frustum.Near, frustum.Far, frustum.Left, frustum.Right, frustum.Top, frustum.Bottom];
        // (those within a hair of a plane may go either way)
        bool Inside(Vector3 p, float r) => sides.All(s => s.DotCoordinate(p) <= r);
        uint count = Arguments(culling)[0][1];
        int least = 0, most = 0;
        for (int i = 0; i < places.Length; i++) { if (i == 17 || Inside(places[i], .999f)) least++; if (i == 17 || Inside(places[i], 1.001f)) most++; }
        Check.That(count >= least && count <= most && count > 500 && count < 4000, $"{count} kept, {least} to {most} expected");
        Check.That(Kept(culling, g, 0, count).Distinct().Count() == count, "each once");
    }

    [Test(Gpu = true)]
    public static void RunsLieTogetherAndAHeldInstanceIsDrawnOnce()
    {
        _ = GpuLab.Device;
        using var culling = new GpuInstanceCulling(GpuLab.Current, Thing.Layout) { AbsoluteInstances = true };
        using var things = Things(new(0, 0, -10), new(6, 0, -10));
        culling.Begin(2);
        culling.SetView(0, Projection); culling.SetView(1, Projection);
        // View 0 holds whole what is within 4 of the axis.
        culling.SetHolding(0, [new(1, 0, 0, 4), new(-1, 0, 0, 4), new(0, 1, 0, 4), new(0, -1, 0, 4)]);
        culling.SetHeldBy(1, 1);
        int a = culling.AddGroup(Unit, 0, 1), b = culling.AddGroup(Unit, 1, 1);
        int d0 = culling.AddDraw(a, 0, 3, 0, run: 1), d1 = culling.AddDraw(a, 1, 3, 1, run: 0), d2 = culling.AddDraw(b, 0, 3, 2, run: 1), d3 = culling.AddDraw(b, 1, 3, 3, run: 0);
        culling.Cull(things);
        var args = Arguments(culling);
        Check.That(culling.Run(0) == (0, 2) && culling.Run(1) == (2, 2) && culling.Run(5) == (0, 0), "a run after the other");
        Check.That(args[culling.PlaceOf(d0)][1] == 1 && args[culling.PlaceOf(d2)][1] == 1, "view 0 draws both");
        Check.That(args[culling.PlaceOf(d1)][1] == 0 && args[culling.PlaceOf(d3)][1] == 1, "view 1 leaves out what view 0 holds whole");
        Check.That(args[culling.PlaceOf(d3)][4] == culling.OutputOffset(b, 1) && args[culling.PlaceOf(d3)][2] == 3, "each names its first instance");
    }

    [Test(Gpu = true)]
    public static void AnInstanceBehindAWallIsLeftOut()
    {
        var gpu = GpuLab.Device;
        const int size = 64;
        // Eye depth in alpha: a wall 10 away over the left half, sky over the right.
        using var depths = new Texture2D(gpu, size, size, false, SurfaceFormat.HalfVector4);
        depths.SetData([.. Enumerable.Range(0, size * size).Select(i => new Microsoft.Xna.Framework.Graphics.PackedVector.HalfVector4(0, 0, 0, i % size < size / 2 ? 10 : ScreenSpaceAmbientOcclusion.SkyDepth))]);
        using var pyramid = new DepthPyramid(gpu);
        Check.That(!pyramid.Valid, "nothing before the first");
        pyramid.Build(depths, Matrix.Identity, Projection);
        Check.That(pyramid.Valid && pyramid.Levels == 6 && pyramid.Width == size, "half after half to one texel");
        var table = pyramid.LevelTable;
        var values = new float[(int) (table[^1].X + 1)];
        pyramid.Buffer.GetData<float>(values);
        Check.That(values[0] == 10 && values[31] == ScreenSpaceAmbientOcclusion.SkyDepth && values[^1] == ScreenSpaceAmbientOcclusion.SkyDepth, "each texel the farthest under it");

        using var culling = new GpuInstanceCulling(gpu, Thing.Layout);
        using var things = Things(new(-8, 0, -20), new(8, 0, -20), new(-4, 0, -6), new(-8, 3, -20));
        uint Drawn(bool occluded, bool valid)
        {
            if (!valid) pyramid.Invalidate();
            culling.Begin(1);
            culling.SetView(0, Projection);
            culling.SetOcclusion(pyramid);
            int g = culling.AddGroup(Unit, 0, 4, occluded);
            culling.AddDraw(g, 0, 3, 0);
            culling.Cull(things);
            return Arguments(culling)[0][1];
        }
        Check.That(Drawn(false, true) == 4, "a group that is not to be hidden");
        Check.That(Drawn(true, true) == 2, "those before the wall and beside it");
        Check.That(Drawn(true, false) == 4, "without a valid picture all of them");
    }

    [Test(Gpu = true)]
    public static void PagesFillByCellAndAreSeenByCell()
    {
        var gpu = GpuLab.Device;
        using var pages = new InstancePages<string, Vector4>(gpu, new VertexDeclaration(new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1)), 10, 4);
        for (int i = 0; i < 6; i++) pages.Add("shell", new Vector4(i), new BoundingSphere(new(1 + i, 1, -15), .5f));
        pages.Add("shell", new Vector4(100), new BoundingSphere(new(1, 1, 55), .5f));
        pages.Add("stone", new Vector4(200), new BoundingSphere(new(1, 1, -15), .5f));
        Check.That(pages.Count == 8 && pages.Pages.Count == 4, $"{pages.Pages.Count} pages: a full one, its next, another cell, another key");
        Check.That(pages.Pages[0].Count == 4 && pages.Pages[1].Count == 2, "four a page");
        // Three together do not fit in the two places left... of a page with two: they go into one of their own.
        pages.Add("shell", [new Vector4(7), new Vector4(8), new Vector4(9)], new BoundingSphere(new(1, 1, -15), .5f));
        Check.That(pages.Pages.Count == 5 && pages.Pages[4].Count == 3 && pages.Pages[1].Count == 2, "a run is kept together");
        Check.That(pages.Pages[0].Bounds.Contains(new Vector3(1, 1, -15)) == ContainmentType.Contains && pages.Pages[0].Bounds.Contains(new Vector3(4, 1, -15)) == ContainmentType.Contains, "bounds hold them");
        var seen = new List<InstancePages<string, Vector4>.Page>();
        pages.Select(seen, new BoundingFrustum(Projection));
        Check.That(seen.Count == 4 && seen.All(p => p.Bounds.Center.Z < 0), "the cell behind is not seen");
        pages.Select(seen, new BoundingFrustum(Projection), Vector3.Zero, 5);
        Check.That(seen.Count == 0, "nor what is too far");
        GpuDeviceTests.Throws<ArgumentOutOfRangeException>(() => pages.Add("shell", new Vector4[5], default), "more than a page");
    }
}
