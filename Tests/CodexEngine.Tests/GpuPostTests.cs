using CodexEngine.Accessibility;
using CodexEngine.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>Post-processing alone, on pictures made here.</summary>
static class GpuPostTests
{
    const int W = 64, H = 64;

    static RenderTarget2D Scene(Func<int, int, Vector4> at)
    {
        var target = new RenderTarget2D(GpuLab.Current, W, H, false, SurfaceFormat.Vector4, DepthFormat.None);
        var data = new Vector4[W * H];
        for (int i = 0; i < data.Length; i++) data[i] = at(i % W, i / W);
        target.SetData(data);
        return target;
    }

    static Color[] Shown(PostProcessing post, Texture2D scene, PostStack stack)
    {
        using var to = GpuLab.Target(W, H, SurfaceFormat.Color, DepthFormat.None);
        post.Render(scene, stack, to);
        return GpuLab.Pixels(to);
    }

    static PostProcessing Post()
    {
        var gpu = GpuLab.Device;
        for (int i = 0; i < 16; i++) gpu.SamplerStates[i] = SamplerState.LinearClamp;
        return new(gpu, Path.Combine(GpuScene.Content, "Post.cfx")) { LinearScene = true, Dither = false };
    }

    static int Encoded(float linear) => (int) MathF.Round(255 * (linear <= .0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - .055f));

    [Test(Gpu = true)]
    public static void AStackThatDoesNothingEncodesTheLight()
    {
        using var post = Post();
        float[] light = [0, .01f, .05f, .18f, .5f, .8f, 1, 4];
        using var scene = Scene((x, _) => new(light[x / 8], light[x / 8] * .5f, 0, 1));
        var p = Shown(post, scene, PostStack.Identity);
        for (int i = 0; i < 8; i++) GpuLab.Same(p[32 * W + i * 8 + 4], new Color(Encoded(Math.Min(light[i], 1)), Encoded(Math.Min(light[i] * .5f, 1)), 0), "light " + light[i], 2);
        post.LinearScene = false;
        using var encoded = Scene((_, _) => new(.4f, .6f, .8f, 1));
        GpuLab.Same(Shown(post, encoded, PostStack.Identity)[99], new Color(.4f, .6f, .8f), "an encoded scene comes through as it is", 2);
        post.EdgeSmoothing = true;
        GpuLab.Same(Shown(post, encoded, PostStack.Identity)[99], new Color(.4f, .6f, .8f), "smoothing leaves the plain alone", 2);
    }

    [Test(Gpu = true)]
    public static void ExposureContrastSaturationAndFilterDoAsTheySay()
    {
        using var post = Post();
        using var scene = Scene((_, _) => new(.2f, .1f, .05f, 1));
        Color With(Action<PostStack> change) { var s = PostStack.Identity; change(s); return Shown(post, scene, s)[W * 32 + 32]; }
        var plain = With(_ => { });
        GpuLab.Same(With(s => s.PostExposure = 1), new Color(Encoded(.4f), Encoded(.2f), Encoded(.1f)), "a stop up is twice the light", 2);
        var grey = With(s => s.Saturation = -100);
        Check.That(Math.Abs(grey.R - grey.G) <= 2 && Math.Abs(grey.G - grey.B) <= 2, "no saturation, no colour: " + grey);
        var vivid = With(s => s.Saturation = 50);
        Check.That(vivid.R - vivid.B > plain.R - plain.B, "more saturation");
        var filtered = With(s => s.ColorFilter = [0, 1, 1, 1]);
        Check.That(filtered.R <= 1 && Math.Abs(filtered.G - plain.G) <= 2, "a filter without red: " + filtered);
        var warm = With(s => s.Temperature = 60); var cold = With(s => s.Temperature = -60);
        Check.That(warm.R - warm.B > cold.R - cold.B + 5, $"warm {warm}, cold {cold}");
        foreach (int tonemap in new[] { 1, 2, 3 })
        {
            using var bright = Scene((x, _) => new(new Vector3(x * .25f), 1));
            var s = PostStack.Identity; s.Tonemap = tonemap;
            var p = Shown(post, bright, s);
            for (int x = 1; x < W; x++) Check.That(p[W * 32 + x].G >= p[W * 32 + x - 1].G, $"tonemap {tonemap} never falls: {p[W * 32 + x - 1]} {p[W * 32 + x]}");
            Check.That(p[W * 32 + 4].G < 255, $"tonemap {tonemap}: light of 1 is not yet white");
        }
    }

    [Test(Gpu = true)]
    public static void BloomGlowsRoundWhatIsBright()
    {
        using var post = Post();
        using var scene = Scene((x, y) => new(new Vector3(Math.Abs(x - 32) < 4 && Math.Abs(y - 32) < 4 ? 20 : 0), 1));
        int Beside(float intensity) { var s = PostStack.Identity; s.Bloom = [intensity, .9f, .7f, 65472]; return Shown(post, scene, s)[W * 32 + 42].G; }
        Check.That(Beside(0) == 0, "none without");
        int some = Beside(.2f), more = Beside(1);
        Check.That(some > 5 && more > some, $"glow beside the lamp: {some}, {more}");
        using var dim = Scene((x, y) => new(new Vector3(Math.Abs(x - 32) < 4 && Math.Abs(y - 32) < 4 ? .3f : 0), 1));
        var stack = PostStack.Identity; stack.Bloom = [1, .9f, .7f, 65472];
        Check.That(Shown(post, dim, stack)[W * 32 + 42].G == 0, "under the threshold nothing glows");
    }

    [Test(Gpu = true)]
    public static void VignetteDarkensCornersAndChromaSplitsEdges()
    {
        using var post = Post();
        using var white = Scene((_, _) => new(.5f, .5f, .5f, 1));
        var s = PostStack.Identity; s.Vignette = [.5f, .4f, 0, .5f, .5f];
        var p = Shown(post, white, s);
        Check.That(p[0].G < p[W * 32 + 32].G - 40 && Math.Abs(p[W * 32 + 32].G - Encoded(.5f)) <= 2, $"corner {p[0]}, middle {p[W * 32 + 32]}");
        using var bar = Scene((x, _) => new(new Vector3(x < 52 ? 0 : .8f), 1));
        s = PostStack.Identity; s.Chromatic = 1;
        p = Shown(post, bar, s);
        Check.That(p.Any(c => Math.Abs(c.R - c.B) > 40), "colours part at an edge off the middle");
        Check.That(!Shown(post, bar, PostStack.Identity).Any(c => Math.Abs(c.R - c.B) > 2), "and do not without");
    }

    [Test(Gpu = true)]
    public static void ExposureAdaptsToWhatIsSeen()
    {
        using var post = Post();
        var s = PostStack.Identity; s.ExposureRange = [-6, 6]; s.ExposureSpeed = [2, 2];
        using var dark = Scene((_, _) => new(.02f, .02f, .02f, 1));
        using var bright = Scene((_, _) => new(5, 5, 5, 1));
        post.FrameSeconds = 1 / 60f;
        int key = Encoded(.18f);
        int first = Shown(post, dark, s)[99].G;
        Check.That(Math.Abs(first - key) <= 3, $"the first frame takes the key at once: {first}, key {key}");
        int jump = Shown(post, bright, s)[99].G;
        Check.That(jump > 250, "into the light: white at first");
        for (int i = 0; i < 600; i++) post.Render(bright, s, null);
        int settled = Shown(post, bright, s)[99].G;
        Check.That(Math.Abs(settled - key) <= 3, $"after ten seconds the eye is used to it: {settled}");
        s.ExposureRange = [-1, 1];
        for (int i = 0; i < 600; i++) post.Render(dark, s, null);
        Check.That(Math.Abs(Shown(post, dark, s)[99].G - Encoded(.04f)) <= 3, "no further than the range lets it");
        GpuLab.Current.SetRenderTarget(null);
    }

    /// <summary>The steps of a fast screen's frames are small: they must not get lost before the exposure is there.</summary>
    [Test(Gpu = true)]
    public static void ExposureArrivesAtEveryFrameRate()
    {
        using var post = Post();
        var s = PostStack.Identity; s.ExposureRange = [-6, 6]; s.ExposureSpeed = [2, 2];
        using var dark = Scene((_, _) => new(.02f, .02f, .02f, 1));
        using var bright = Scene((_, _) => new(2, 2, 2, 1));
        foreach (int rate in new[] { 30, 240 })
        {
            post.FrameSeconds = 1f / rate;
            s.ExposureSpeed = [1e6f, 1e6f]; Shown(post, dark, s); s.ExposureSpeed = [2, 2];
            for (int i = 0; i < 6 * rate; i++) post.Render(bright, s, null);
            int settled = Shown(post, bright, s)[99].G;
            Check.That(Math.Abs(settled - Encoded(.18f)) <= 2, $"{rate} frames a second: {settled}, key {Encoded(.18f)}");
        }
        GpuLab.Current.SetRenderTarget(null);
    }

    /// <summary>The first frame has nothing to adapt from: what its target happens to hold (here what is no number) must not matter.</summary>
    [Test(Gpu = true)]
    public static void ExposureBeginsAnewWhateverWasThere()
    {
        using var post = Post();
        var s = PostStack.Identity; s.ExposureRange = [-6, 6];
        using var broken = Scene((_, _) => new(float.NaN, float.PositiveInfinity, 0, 1));
        using var good = Scene((_, _) => new(.02f, .02f, .02f, 1));
        Shown(post, broken, s); Shown(post, broken, s);
        Shown(post, good, PostStack.Identity);
        int first = Shown(post, good, s)[99].G;
        Check.That(Math.Abs(first - Encoded(.18f)) <= 2, $"switched off and on again: {first}, key {Encoded(.18f)}");
    }

    [Test(Gpu = true)]
    public static void OnlyWhatIsOutOfFocusBlurs()
    {
        using var post = Post();
        // Stripes; the left half 5 away, the right half 60.
        using var scene = Scene((x, _) => new(new Vector3(x / 2 % 2 == 0 ? .8f : 0), 1));
        using var depth = Scene((x, _) => new(0, 0, 0, x < 32 ? 5 : 60));
        post.Depth = depth;
        var s = PostStack.Identity; s.DepthOfField = [60, 0, 0, 10, 30];
        var p = Shown(post, scene, s);
        int Contrast(int from) => Enumerable.Range(from, 8).Max(x => p[W * 32 + x].G) - Enumerable.Range(from, 8).Min(x => p[W * 32 + x].G);
        Check.That(Contrast(8) > 200, "sharp in focus: " + Contrast(8));
        Check.That(Contrast(48) < Contrast(8) - 60, "soft beyond: " + Contrast(48));
        post.Depth = null;
        p = Shown(post, scene, s);
        Check.That(Contrast(48) > 200, "without depths it is left out");
    }

    [Test(Gpu = true)]
    public static void ATurnOfTheCameraStreaksThePicture()
    {
        using var post = Post();
        using var scene = Scene((x, _) => new(new Vector3(x is >= 30 and < 34 ? 1 : 0), 1));
        using var depth = Scene((_, _) => new(0, 0, 0, 10));
        post.Depth = depth;
        var projection = Matrix.CreatePerspectiveFieldOfView(1, 1, .1f, 100);
        var s = PostStack.Identity; s.MotionBlur = [1, .2f];
        int Lit(float turn)
        {
            post.Camera(Matrix.Identity, projection); Shown(post, scene, s);
            post.Camera(Matrix.CreateRotationY(turn), projection);
            return Shown(post, scene, s).Skip(W * 32).Take(W).Count(c => c.G > 10);
        }
        int still = Lit(0), turned = Lit(.12f);
        Check.That(still == 4, "a still camera leaves it sharp: " + still);
        Check.That(turned >= 7, "a turn draws it out: " + turned);
    }

    [Test(Gpu = true)]
    public static void ShaftsComeFromTheSunsSide()
    {
        using var post = Post();
        using var scene = Scene((x, y) => Math.Abs(x - 32) < 5 && Math.Abs(y - 8) < 5 ? new(20, 20, 20, 1) : new(0, 0, 0, .3f));
        post.Shafts = new(new Vector2(.5f, .125f), Vector3.One, .8f, 1);
        var p = Shown(post, scene, PostStack.Identity);
        post.Shafts = null;
        var without = Shown(post, scene, PostStack.Identity);
        Check.That(p[W * 24 + 32].G > without[W * 24 + 32].G + 5, $"a streak under the sun: {p[W * 24 + 32].G}, {without[W * 24 + 32].G} without");
        Check.That(p[W * 24 + 32].G > p[W * 60 + 32].G, "weaker further off");
    }

    [Test(Gpu = true)]
    public static void FlaresAreMirroredAboutTheMiddle()
    {
        using var post = Post();
        using var scene = Scene((x, y) => new(new Vector3(Math.Abs(x - 16) < 4 && Math.Abs(y - 16) < 4 ? 40 : 0), 1));
        var s = PostStack.Identity; s.Flare = [1, 1.2f, .55f, .42f];
        var p = Shown(post, scene, s); var without = Shown(post, scene, PostStack.Identity);
        int gained = 0;
        for (int y = 34; y < H; y++) for (int x = 34; x < W; x++) gained += p[y * W + x].G - without[y * W + x].G;
        Check.That(gained > 200, "light on the other side of the middle: " + gained);
    }

    [Test(Gpu = true)]
    public static void ColorAssistHelpsOrShows()
    {
        var gpu = GpuLab.Device;
        var settings = new AccessibilitySettings();
        using var assist = new ColorAssist(gpu, Path.Combine(GpuScene.Content, "ColorAssist.cfx"), settings);
        Check.That(!assist.Needed, "not for everybody");
        Color[] Through(Color left, Color right)
        {
            assist.Begin();
            gpu.Clear(left);
            gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None;
            GpuLab.DrawFlat(GpuLab.Quad(0, -1, 1, 1, .5f, right));
            assist.End();
            var p = new Color[64 * 48];
            gpu.GetBackBufferData(p);
            return [p[64 * 24 + 8], p[64 * 24 + 56]];
        }
        Color red = new(200, 60, 60), green = new(60, 140, 60);
        var same = Through(red, green);
        GpuLab.Same(same[0], red, "normal sight: as it was", 2); GpuLab.Same(same[1], green, "and the right", 2);
        settings.ColorVision = ColorVision.Deuteranopia;
        Check.That(assist.Needed, "needed now");
        assist.Simulate = true;
        var seen = Through(red, green);
        int Apart(Color[] c) => Math.Abs(c[0].R - c[1].R) + Math.Abs(c[0].G - c[1].G) + Math.Abs(c[0].B - c[1].B);
        Check.That(Apart(seen) < Apart(same), $"red and green lie closer to such an eye: {Apart(seen)}, {Apart(same)}");
        var grey = Through(new Color(120, 120, 120), Color.White);
        GpuLab.Same(grey[0], new Color(120, 120, 120), "greys stay grey", 4); GpuLab.Same(grey[1], Color.White, "white stays white", 4);
        assist.Simulate = false;
        var helped = Through(red, green);
        Check.That(helped[0] != same[0] || helped[1] != same[1], "helping changes the picture");
        settings.ColorVision = ColorVision.Normal; assist.Contrast = 1.5f;
        var strong = Through(new Color(60, 60, 60), new Color(200, 200, 200));
        Check.That(strong[0].G < 60 && strong[1].G > 200, $"more contrast: {strong[0]} {strong[1]}");
    }
}
