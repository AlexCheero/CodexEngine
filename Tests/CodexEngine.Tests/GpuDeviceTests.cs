using System.Reflection;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>The device itself: clears, the backbuffer, presenting, targets, viewports.</summary>
static class GpuDeviceTests
{
    static Color[] Backbuffer(GraphicsDevice gpu)
    {
        var pixels = new Color[gpu.PresentationParameters.BackBufferWidth * gpu.PresentationParameters.BackBufferHeight];
        gpu.GetBackBufferData(pixels);
        return pixels;
    }

    [Test(Gpu = true)]
    public static void AClearColoursTheBackbufferAndItsReadBack()
    {
        var gpu = GpuLab.Device;
        Check.That(!string.IsNullOrEmpty(gpu.AdapterName()), "the GPU has a name");
        gpu.Clear(Color.CornflowerBlue);
        foreach (var p in Backbuffer(gpu)) GpuLab.Same(p, Color.CornflowerBlue, "every pixel", 0);
    }

    [Test(Gpu = true)]
    public static void TheBackbufferIsReadInPartAndOnlyWhatWasAskedForIsWritten()
    {
        var gpu = GpuLab.Device;
        gpu.Clear(Color.Black);
        gpu.Viewport = new Viewport(10, 5, 4, 4);
        GpuLab.DrawQuad(Color.Red);
        var part = new Color[8 * 6 + 10];
        Array.Fill(part, Color.Magenta);
        gpu.GetBackBufferData(new Rectangle(8, 4, 8, 6), part, 0, 48);
        for (int y = 0; y < 6; y++)
            for (int x = 0; x < 8; x++)
                Check.That(part[y * 8 + x] == (x is >= 2 and < 6 && y is >= 1 and < 5 ? Color.Red : Color.Black), $"the part's pixel {x}, {y}: {part[y * 8 + x]}");
        for (int i = 48; i < part.Length; i++) Check.That(part[i] == Color.Magenta, "what lies past the elements asked for stays as it was");
    }

    [Test(Gpu = true)]
    public static void PresentingGoesOnFrameAfterFrameAndKeepsTheBackbuffer()
    {
        var gpu = GpuLab.Device;
        for (int i = 0; i < 12; i++)
        {
            gpu.Clear(new Color(i * 20, 0, 0));
            GpuLab.DrawFlat(GpuLab.Quad(-1, -1, 0, 1, .5f, Color.Lime));
            gpu.Present();
            if (i % 5 != 4) continue;
            var pixels = Backbuffer(gpu);
            GpuLab.Same(pixels[0], Color.Lime, "the drawn half");
            GpuLab.Same(pixels[63], new Color(i * 20, 0, 0), "the cleared half");
        }
        gpu.Clear(Color.Black);
        gpu.Present(new Rectangle(0, 0, 32, 32), new Rectangle(4, 4, 20, 20), IntPtr.Zero);
        GpuLab.Same(Backbuffer(gpu)[0], Color.Black, "after a present of a part");
    }

    [Test(Gpu = true)]
    public static void AResetChangesTheBackbuffersSizeAndSamples()
    {
        var gpu = GpuLab.Device;
        int resets = 0;
        EventHandler<EventArgs> count = (_, _) => resets++;
        gpu.DeviceReset += count;
        var before = gpu.PresentationParameters.Clone();
        try
        {
            var other = before.Clone();
            other.BackBufferWidth = 100; other.BackBufferHeight = 30; other.MultiSampleCount = 4;
            gpu.Reset(other);
            Check.That(resets == 1 && gpu.Viewport.Width == 100 && gpu.Viewport.Height == 30, "the viewport follows");
            gpu.Clear(Color.Blue);
            gpu.RasterizerState = RasterizerState.CullNone;
            GpuLab.DrawFlat(new(new(-1, -1, .5f), Color.White), new(new(-1, 1, .5f), Color.White), new(new(1, -1, .5f), Color.White));
            var pixels = Backbuffer(gpu);
            GpuLab.Same(pixels[29 * 100], Color.White, "in the triangle");
            GpuLab.Same(pixels[99], Color.Blue, "out of it");
            if (gpu.PresentationParameters.MultiSampleCount > 1)
                Check.That(pixels.Any(p => p.R is > 20 and < 235), "its edge is smoothed by the samples");
            else GpuLab.Skip("a multisampled backbuffer");
            gpu.Present();
        }
        finally { gpu.Reset(before); gpu.DeviceReset -= count; }
        gpu.Clear(Color.Green);
        Check.That(Backbuffer(gpu).Length == 64 * 48 && Backbuffer(gpu)[^1] == Color.Green, "back to the size before");
    }

    /// <summary>
    /// A restored or resized window rebuilds its swapchain inside a present, before that present's own work is submitted: the device must
    /// not take that work for finished, or the next writes go into buffers the GPU still reads. Asked of the device's own count, as a
    /// software driver waits for the GPU in every present and so shows no harm.
    /// </summary>
    [Test(Gpu = true)]
    public static void APresentThatRebuildsTheSwapchainDoesNotTakeItsOwnWorkForFinished()
    {
        var gpu = GpuLab.Device;
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var type = typeof(GraphicsDevice).Assembly.GetType("CodexEngine.Framework.Vulkan.VulkanDevice", true);
        var device = type.GetProperty("Current", Any).GetValue(null);
        T Of<T>(string field) => (T) type.GetField(field, Any).GetValue(device);
        foreach (bool rebuild in new[] { false, true })
        {
            if (rebuild) gpu.Reset(gpu.PresentationParameters.Clone());
            Check.That(!rebuild || Of<bool>("swapchainStale"), "a reset leaves the swapchain to the next present");
            GpuLab.DrawQuad(Color.Red);
            long presented = Of<long>("recordingSerial");
            gpu.Present();
            Check.That(!rebuild || !Of<bool>("swapchainStale"), "the present rebuilt it");
            Check.That(Of<long>("completedSerial") < presented, (rebuild ? "with" : "without") + " a rebuild: what was just handed to the GPU is not finished");
        }
    }

    /// <summary>A fence nothing will ever signal stands for a driver that hangs: the wait must come back, and the device go on.</summary>
    [Test(Gpu = true)]
    public static void AWaitForTheGpuEnds()
    {
        var gpu = GpuLab.Device;
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var type = typeof(GraphicsDevice).Assembly.GetType("CodexEngine.Framework.Vulkan.VulkanDevice", true);
        var owner = type.GetProperty("Current", Any).GetValue(null);
        var device = (Device) type.GetField("device", Any).GetValue(owner);
        var fence = device.CreateFence(new VkFenceCreateInfo(), null);
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool signalled = (bool) type.GetMethod("Signalled", Any).Invoke(owner, [fence, 200]);
            Check.That(!signalled && clock.ElapsedMilliseconds is >= 150 and < 5000, $"it gave up in time: {signalled}, {clock.ElapsedMilliseconds} ms");
        }
        finally { device.DestroyFence(fence, null); }
        type.GetMethod("WaitIdle", Any).Invoke(owner, null);
        gpu.Clear(Color.Green);
        Check.That(Backbuffer(gpu)[0] == Color.Green, "the device still draws");
    }

    [Test(Gpu = true)]
    public static void DepthAndStencilClearsAreTheirOwn()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(8, 8);
        gpu.SetRenderTarget(target);
        gpu.Clear(ClearOptions.Target | ClearOptions.DepthBuffer | ClearOptions.Stencil, Color.Black, .5f, 3);
        GpuLab.DrawQuad(Color.Red, .6f);
        GpuLab.DrawFlat(GpuLab.Quad(-1, 0, 1, 1, .4f, Color.Lime));
        // Within a pass too, when draws were already made: only the depth goes back.
        gpu.Clear(ClearOptions.DepthBuffer, Color.White, 1, 0);
        GpuLab.DrawFlat(GpuLab.Quad(-1, -1, 0, 1, .9f, Color.Blue));
        gpu.DepthStencilState = new DepthStencilState { StencilEnable = true, StencilFunction = CompareFunction.Equal, ReferenceStencil = 3, DepthBufferEnable = false };
        GpuLab.DrawFlat(GpuLab.Quad(0, -1, 1, 0, .5f, Color.Yellow));
        gpu.Clear(ClearOptions.Stencil, Color.White, 1, 4);
        GpuLab.DrawQuad(Color.White);
        var p = GpuLab.Pixels(target);
        GpuLab.Same(p[0], Color.Blue, "behind the first depth, before the second");
        GpuLab.Same(p[7], Color.Lime, "the colour stayed through the depth clear");
        GpuLab.Same(p[63], Color.Yellow, "the stencil stayed through it, and went with its own clear");
    }

    [Test(Gpu = true)]
    public static void TheViewportPlacesAndTheScissorCuts()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(32, 32);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        gpu.Viewport = new Viewport(16, 0, 16, 16);
        GpuLab.DrawFlat(GpuLab.Quad(-1, 0, 1, 1, .5f, Color.Red));
        gpu.Viewport = new Viewport(0, 0, 32, 32);
        using var scissors = new RasterizerState { ScissorTestEnable = true };
        gpu.RasterizerState = scissors;
        gpu.ScissorRectangle = new Rectangle(2, 20, 5, 4);
        GpuLab.DrawQuad(Color.Lime);
        gpu.RasterizerState = RasterizerState.CullCounterClockwise;
        var p = GpuLab.Pixels(target);
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
                GpuLab.Same(p[y * 32 + x], x >= 16 && y < 8 ? Color.Red : x is >= 2 and < 7 && y is >= 20 and < 24 ? Color.Lime : Color.Black, $"pixel {x}, {y}");
    }

    [Test(Gpu = true)]
    public static void TheViewportsDepthRangeSqueezesDepths()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(4, 4);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        gpu.Viewport = new Viewport(0, 0, 4, 4) { MinDepth = .5f, MaxDepth = 1 };
        GpuLab.DrawQuad(Color.Red, .1f);      // at .55
        gpu.Viewport = new Viewport(0, 0, 4, 4);
        GpuLab.DrawQuad(Color.Blue, .7f);     // behind it
        GpuLab.Same(GpuLab.Pixels(target)[5], Color.Red, "the squeezed one is at .55");
        gpu.SetRenderTarget(target);
        GpuLab.DrawQuad(Color.Lime, .52f);
        GpuLab.Same(GpuLab.Pixels(target)[5], Color.Lime, "and not nearer");
    }

    [Test(Gpu = true)]
    public static void EveryTopologyDraws()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(16, 16);
        VertexPositionColor V(float x, float y) => new(new Vector3(x, y, .5f), Color.White);
        int Lit(PrimitiveType type, int count, params VertexPositionColor[] corners)
        {
            gpu.SetRenderTarget(target);
            gpu.Clear(Color.Black);
            GpuLab.Flat.World = GpuLab.Flat.View = GpuLab.Flat.Projection = Matrix.Identity;
            GpuLab.Flat.CurrentTechnique.Passes[0].Apply();
            gpu.DrawUserPrimitives(type, corners, 0, count);
            return GpuLab.Pixels(target).Count(p => p.R > 128);
        }
        gpu.RasterizerState = RasterizerState.CullNone;
        Check.That(Lit(PrimitiveType.TriangleList, 2, V(-1, 1), V(1, 1), V(-1, -1), V(-1, -1), V(1, 1), V(1, -1)) == 256, "a list of triangles covers the target");
        Check.That(Lit(PrimitiveType.TriangleStrip, 2, V(-1, 1), V(1, 1), V(-1, -1), V(1, -1)) == 256, "a strip covers it");
        Check.That(Lit(PrimitiveType.LineList, 1, V(-1, .06f), V(1, .06f)) is 15 or 16, "a line across");
        Check.That(Lit(PrimitiveType.LineStrip, 2, V(-1, .06f), V(.06f, .06f), V(.06f, -1)) is >= 14 and <= 18, "a bent line");
        Check.That(Lit(PrimitiveType.PointListEXT, 3, V(-.9f, .9f), V(.1f, .1f), V(.9f, -.9f)) == 3, "points");
        gpu.RasterizerState = RasterizerState.CullCounterClockwise;
    }

    [Test(Gpu = true)]
    public static void AMultisampledTargetResolvesWhenItIsLeft()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(32, 32, samples: 4);
        if (target.MultiSampleCount < 2) { GpuLab.Skip("multisampling"); return; }
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        gpu.RasterizerState = RasterizerState.CullNone;
        GpuLab.DrawFlat(new(new(-1, -1, .5f), Color.White), new(new(-1, 1, .5f), Color.White), new(new(1, -.9f, .5f), Color.White));
        var p = GpuLab.Pixels(target);
        Check.That(p[31 * 32].R > 250 && p[31].R < 5, "inside and outside");
        Check.That(p.Count(c => c.R is > 40 and < 215) > 5, "between them the edge is grey");
    }

    /// <summary>Draws to a target of four samples reach those of the blend state's mask; one of one sample takes no mask.</summary>
    [Test(Gpu = true)]
    public static void AMaskChoosesTheSamples()
    {
        var gpu = GpuLab.Device;
        try
        {
            foreach (int samples in new[] { 0, 4 })
            {
                using var target = GpuLab.Target(4, 4, samples: samples);
                if (samples > 0 && target.MultiSampleCount != 4) { GpuLab.Skip("multisampling"); return; }
                foreach (var (mask, light) in new[] { (-1, 255), (1, 64), (6, 128), (15, 255), (14, 191), (0, 0), (16, 0) })
                {
                    gpu.SetRenderTarget(target);
                    gpu.Clear(Color.Black);
                    using var blend = new BlendState { ColorSourceBlend = Blend.One, AlphaSourceBlend = Blend.One, ColorDestinationBlend = Blend.Zero, AlphaDestinationBlend = Blend.Zero, MultiSampleMask = mask };
                    gpu.BlendState = blend;
                    GpuLab.DrawQuad(Color.White);
                    gpu.BlendState = BlendState.Opaque;
                    int expected = samples == 0 ? 255 : light;
                    GpuLab.Same(GpuLab.Pixels(target)[5], new Color(expected, expected, expected, 255), $"mask {mask} of {samples} samples", 2);
                }
            }
        }
        finally { gpu.BlendState = BlendState.Opaque; }
    }

    /// <summary>A target left in a texture slot reads as black while it is drawn to, and as its picture again after.</summary>
    [Test(Gpu = true)]
    public static void ATargetIsNotReadWhileItIsDrawnTo()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(4, 4);
        using var other = GpuLab.Target(4, 4);
        using var effect = new BasicEffect(gpu) { TextureEnabled = true, Texture = target };
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Lime);
        void Draw(RenderTarget2D to, Color expected, string what)
        {
            gpu.SetRenderTarget(to);
            gpu.Clear(Color.Blue);
            effect.CurrentTechnique.Passes[0].Apply();
            gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 1, 1), 0, 2);
            GpuLab.Same(GpuLab.Pixels(to)[5], expected, what);
        }
        Draw(other, Color.Lime, "elsewhere it is read");
        Draw(target, Color.Black, "in itself it reads as black");
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Red);
        Draw(other, Color.Red, "and is read again");
        gpu.Textures[0] = null;
    }

    [Test(Gpu = true)]
    public static void ATargetsMipsFollowItsPictureWhenItIsLeft()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(16, 16, mips: true);
        Check.That(target.LevelCount == 5, "levels down to one pixel");
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        GpuLab.DrawFlat(GpuLab.Quad(-1, -1, 0, 1, .5f, Color.White));
        gpu.SetRenderTarget(null);
        var small = new Color[4];
        target.GetData(3, null, small, 0, 4);
        GpuLab.Same(small[0], Color.White, "the left of the third level");
        GpuLab.Same(small[1], Color.Black, "its right");
        var one = new Color[1];
        target.GetData(4, null, one, 0, 1);
        Check.That(one[0].R is > 100 and < 155, "the last is the mean: " + one[0]);
    }

    [Test(Gpu = true)]
    public static void ACubesFacesAreTargetsOfTheirOwn()
    {
        var gpu = GpuLab.Device;
        using var cube = new RenderTargetCube(gpu, 8, true, SurfaceFormat.Color, DepthFormat.Depth24);
        for (int face = 0; face < 6; face++)
        {
            gpu.SetRenderTarget(cube, (CubeMapFace) face);
            gpu.Clear(Color.Black);
            GpuLab.DrawFlat(GpuLab.Quad(-1, 0, 1, 1, .5f, new Color(40 * face + 40, 0, 0)));
        }
        gpu.SetRenderTarget(null);
        var data = new Color[64];
        for (int face = 0; face < 6; face++)
        {
            cube.GetData((CubeMapFace) face, data);
            GpuLab.Same(data[0], new Color(40 * face + 40, 0, 0), "the top of face " + face);
            GpuLab.Same(data[63], Color.Black, "its bottom");
            var last = new Color[1];
            cube.GetData((CubeMapFace) face, 3, null, last, 0, 1);
            Check.Near(last[0].R, 20 * face + 20, 3, "the smallest level of face " + face);
        }
    }

    [Test(Gpu = true)]
    public static void FourTargetsAreDrawnAtOnce()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        using RenderTarget2D a = GpuLab.Target(8, 8), b = GpuLab.Target(8, 8), c = GpuLab.Target(8, 8), d = GpuLab.Target(8, 8, SurfaceFormat.Vector4);
        gpu.SetRenderTargets(a, b, c, d);
        Check.That(gpu.GetRenderTargets().Length == 4, "all four are bound");
        gpu.Clear(Color.Black);
        // The third takes blue only in its own mask, the second nothing.
        gpu.BlendState = new BlendState { ColorWriteChannels1 = ColorWriteChannels.None, ColorWriteChannels2 = ColorWriteChannels.Blue };
        lab.CurrentTechnique = lab.Techniques["Targets"];
        lab.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 1, 1), 0, 2);
        gpu.BlendState = BlendState.Opaque;
        GpuLab.Same(GpuLab.Pixels(a)[9], new Color(255, 0, 0, 255), "the first");
        GpuLab.Same(GpuLab.Pixels(b)[9], Color.Black, "the second, masked");
        GpuLab.Same(GpuLab.Pixels(c)[9], new Color(0, 0, 255, 255), "the third");
        var v = GpuLab.Values(d);
        Check.Near(v[0].X, 1 / 16f, 1e-4f, "the fourth keeps numbers: u");
        Check.Near(v[63].Y, 15 / 16f, 1e-4f, "v grows downwards");
    }

    [Test(Gpu = true)]
    public static void ATargetIsReadByTheNextPassAndKeptWhenBoundAgain()
    {
        var gpu = GpuLab.Device;
        using var first = GpuLab.Target(8, 8);
        using var second = GpuLab.Target(8, 8);
        using var batch = new SpriteBatch(gpu);
        gpu.SetRenderTarget(first);
        gpu.Clear(Color.Red);
        gpu.SetRenderTarget(second);
        gpu.Clear(Color.Black);
        batch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, DepthStencilState.None, null);
        batch.Draw(first, new Rectangle(0, 0, 4, 8), Color.White);
        batch.End();
        gpu.SetRenderTarget(first);
        GpuLab.DrawFlat(GpuLab.Quad(0, -1, 1, 1, .5f, Color.Blue));
        var p = GpuLab.Pixels(second);
        GpuLab.Same(p[0], Color.Red, "what the first held");
        GpuLab.Same(p[7], Color.Black, "past the sprite");
        p = GpuLab.Pixels(first);
        GpuLab.Same(p[0], Color.Red, "kept (PreserveContents)");
        GpuLab.Same(p[7], Color.Blue, "drawn after");
    }

    [Test(Gpu = true)]
    public static void MistakesWithTargetsAreRefused()
    {
        var gpu = GpuLab.Device;
        var target = GpuLab.Target(8, 8);
        gpu.SetRenderTarget(target);
        Throws<InvalidOperationException>(gpu.Present, "presenting while a target is bound");
        Throws<InvalidOperationException>(target.Dispose, "disposing of a bound target");
        gpu.SetRenderTarget(null);
        target.Dispose();
        Check.That(target.IsDisposed, "disposed once it is free");
        Throws<ObjectDisposedException>(() => gpu.SetRenderTarget(target), "binding a disposed target");
        Throws<ObjectDisposedException>(() => target.GetData(new Color[64]), "reading a disposed target");
    }

    internal static void Throws<T>(Action act, string what) where T : Exception
    {
        try { act(); }
        catch (T) { return; }
        throw new TestFailure(what + " should have thrown " + typeof(T).Name);
    }

    [Test(Gpu = true)]
    public static void TimersMeasureWithoutWaiting()
    {
        var gpu = GpuLab.Device;
        if (!GpuTimer.IsSupported(gpu)) { GpuLab.Skip("GPU timestamps"); return; }
        using var timer = new GpuTimer(gpu);
        int read = 0;
        for (int i = 0; i < 6; i++)
        {
            Check.That(timer.Begin(), "a slot is free");
            gpu.Clear(Color.Black);
            GpuLab.DrawQuad(Color.White);
            timer.End();
            gpu.Present();
            while (timer.TryRead(out double ms)) { read++; Check.That(ms >= 0 && ms < 60000, "a time: " + ms); }
        }
        Backbuffer(gpu);   // waits for the GPU
        while (timer.TryRead(out _)) read++;
        Check.That(read == 6, "every measurement is read once: " + read);
        for (int i = 0; i < 8; i++) { Check.That(timer.Begin(), "eight may wait"); timer.End(); }
        Check.That(!timer.Begin(), "the ninth is not measured");
    }

    [Test(Gpu = true)]
    public static void AnOcclusionQueryCountsWhatPassesTheDepthTest()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(16, 16);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        GpuLab.DrawFlat(GpuLab.Quad(-1, -1, 0, 1, .3f, Color.Red));
        using var behind = new OcclusionQuery(gpu);
        using var across = new OcclusionQuery(gpu);
        using var hidden = new OcclusionQuery(gpu);
        behind.Begin();
        GpuLab.DrawQuad(Color.Blue, .6f);
        behind.End();
        hidden.Begin();
        GpuLab.DrawFlat(GpuLab.Quad(-1, -1, 0, 1, .5f, Color.Lime));
        hidden.End();
        // One that stays open while everything recorded is run (a read back) goes on counting after it.
        across.Begin();
        GpuLab.DrawFlat(GpuLab.Quad(0, 0, 1, 1, .5f, Color.Lime));
        GpuLab.Pixels(target);
        gpu.SetRenderTarget(target);
        GpuLab.DrawFlat(GpuLab.Quad(0, -1, 1, 0, .5f, Color.Lime));
        across.End();
        GpuDeviceTests.Throws<InvalidOperationException>(() => _ = across.PixelCount, "a count asked for before the GPU was given the work");
        GpuLab.Pixels(target);   // runs everything and waits for it
        Check.That(behind.PixelCount == 128, "the half not covered: " + behind.PixelCount);
        Check.That(hidden.PixelCount == 0, "all behind: " + hidden.PixelCount);
        Check.That(across.PixelCount == 128, "both parts together: " + across.PixelCount);
        Check.That(behind.IsComplete && across.IsComplete, "complete once read");
        behind.Begin();
        behind.End();
        GpuLab.Pixels(target);
        Check.That(behind.PixelCount == 0, "used again it starts from nothing");
    }
}
