using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Lighting;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Entities;
using Foundry.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

using N = System.Numerics;

/// <summary>A small world drawn by the stock frame: the camera looks along -Z from (0, 2, 8), meshes are made here and named by <see cref="Shapes"/>.</summary>
sealed class GpuScene : IDisposable
{
    public const int Width = 96, Height = 64;
    public readonly EcsWorld World = new();
    public readonly FrameContext Frame;
    public readonly PipelineHost Host;
    public readonly RenderTarget2D Output;
    public readonly int Camera, Sun;
    /// <summary>The meshes of the scenes by name. A colour after a colon ("box:FF0000FF", as Color.PackedValue in hex) tints the vertices.</summary>
    public readonly Dictionary<string, Geometry> Shapes = new() { ["floor"] = Floor(20), ["box"] = Box(1), ["glass"] = Box(1, 0x80FFFFFF) };

    public static string Content => Path.Combine(AppContext.BaseDirectory, "Content");

    /// <summary>The plainest tier: no shadows of local lights, no smoothing, no occlusion.</summary>
    public static readonly RenderQuality Plain = new() { ShadowResolution = 512, ShadowCascades = 1, ShadowFilter = 2 };

    public GpuScene(RenderQuality quality = null, FrameExtras extras = FrameExtras.None, string content = null, Action<FrameContext> with = null)
    {
        var gpu = GpuLab.Device;
        Frame = new FrameContext(gpu, Content, Content) { Quality = quality ?? Plain, Delta = 1 / 60f };
        Frame.Library = new MeshLibrary(name => Frame.Meshes.CreateBatch([(Shapes[name], Matrix.Identity)]));
        Frame.LightWorlds.Add(World);
        Output = GpuLab.Target(Width, Height, SurfaceFormat.Color, DepthFormat.None);
        Frame.Output = Output;
        Frame.MakeShadows(20, 40);
        StockFrame.Extend(Frame, extras, content);
        with?.Invoke(Frame);
        World.SetService(Frame);
        World.SetService(new CameraTarget { Width = Width, Height = Height });
        Host = new PipelineHost(World, StockFrame.Default(extras));
        Camera = World.Create();
        World.Add(Camera, new Camera { FieldOfView = MathF.PI / 3, Near = .1f, Far = 200 });
        World.Add<WorldTransform>(Camera, Look(new(0, 2, 8), new(0, 1, 0)));
        World.Add<ActiveCamera>(Camera);
        Sun = World.Create();
        World.Add(Sun, new SunLight { Color = N.Vector3.One, Intensity = 1 });
        World.Add(Sun, Look(new(0, 0, 0), new(0, -1, 0)));
        StockFrame.Apply(Host, Frame.Quality);
        StockFrame.Check(Host);
    }

    /// <summary>A transform at a place whose -Z looks at another.</summary>
    public static WorldTransform Look(N.Vector3 from, N.Vector3 at)
    {
        var way = N.Vector3.Normalize(at - from);
        var up = MathF.Abs(way.Y) > .99f ? N.Vector3.UnitZ : N.Vector3.UnitY;
        N.Matrix4x4.Invert(N.Matrix4x4.CreateLookAt(from, at, up), out var world);
        return new() { Position = from, Rotation = N.Quaternion.CreateFromRotationMatrix(world), Scale = 1 };
    }

    public int Put(string mesh, float x, float y, float z, Color? tint = null, float opacity = 1, float scale = 1)
    {
        var t = (tint ?? Color.White).ToVector3();
        int id = World.Create();
        World.Add(id, new MeshRef { Mesh = mesh, Tint = new(t.X, t.Y, t.Z), Opacity = opacity });
        World.Add(id, new WorldTransform { Position = new(x, y, z), Rotation = N.Quaternion.Identity, Scale = scale });
        return id;
    }

    public GpuScene Draw(int frames = 1)
    {
        for (int i = 0; i < frames; i++)
        {
            Host.Tick(ESystemCategory.LateUpdate);
            Host.Tick(ESystemCategory.Draw);
            Frame.Seconds += Frame.Delta;
        }
        return this;
    }

    /// <summary>The linear light of the scene, before post-processing.</summary>
    public Vector4[] Light() => GpuLab.Values(Frame.Scene);
    public Color[] Picture() => GpuLab.Pixels(Output);

    /// <summary>Where a point of the world is in the picture, in parts of it.</summary>
    public Vector2 At(float x, float y, float z)
    {
        var clip = Vector4.Transform(new Vector4(x, y, z, 1), Frame.View * Frame.Projection);
        return new(clip.X / clip.W * .5f + .5f, .5f - clip.Y / clip.W * .5f);
    }

    /// <summary>The light round where a point of the world shows.</summary>
    public Vector4 Seen(Vector4[] light, float x, float y, float z, int reach = 1) { var p = At(x, y, z); return GpuLab.Around(light, Width, p.X, p.Y, reach); }

    public static Geometry Floor(float half) => Shape([([new(-half, 0, -half), new(half, 0, -half), new(half, 0, half), new(-half, 0, half)], Vector3.Up)], uint.MaxValue);

    public static Geometry Box(float side, uint color = uint.MaxValue)
    {
        float h = side / 2;
        var faces = new List<(Vector3[], Vector3)>();
        foreach (var n in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ })
        {
            var u = MathF.Abs(n.Y) > .5f ? Vector3.UnitX : Vector3.UnitY;
            var v = Vector3.Cross(n, u);
            faces.Add(([(n - u - v) * h, (n + u - v) * h, (n + u + v) * h, (n - u + v) * h], n));
        }
        return Shape(faces, color);
    }

    public static Geometry Shape(IReadOnlyList<(Vector3[] Corners, Vector3 Normal)> faces, uint color, string texture = "", float cutoff = 0)
    {
        int n = faces.Count * 4;
        float[] p = new float[n * 3], m = new float[n * 3], t = new float[n * 4], uv = new float[n * 2];
        var colors = new uint[n]; var indices = new int[faces.Count * 6];
        for (int f = 0; f < faces.Count; f++)
        {
            for (int c = 0; c < 4; c++)
            {
                int i = f * 4 + c;
                var at = faces[f].Corners[c]; var normal = faces[f].Normal; var tangent = Vector3.Normalize(faces[f].Corners[1] - faces[f].Corners[0]);
                (p[i * 3], p[i * 3 + 1], p[i * 3 + 2]) = (at.X, at.Y, at.Z);
                (m[i * 3], m[i * 3 + 1], m[i * 3 + 2]) = (normal.X, normal.Y, normal.Z);
                (t[i * 4], t[i * 4 + 1], t[i * 4 + 2], t[i * 4 + 3]) = (tangent.X, tangent.Y, tangent.Z, 1);
                (uv[i * 2], uv[i * 2 + 1]) = (c is 1 or 2 ? 1 : 0, c >= 2 ? 1 : 0);
                colors[i] = color;
            }
            int[] corners = [0, 1, 2, 0, 2, 3];
            for (int i = 0; i < 6; i++) indices[f * 6 + i] = f * 4 + corners[i];
        }
        return new(p, m, t, uv, colors, indices, [new DrawSurface(0, indices.Length, texture, cutoff)]);
    }

    public void Dispose()
    {
        GpuLab.Current.SetRenderTarget(null);
        Host.Dispose();
        Frame.Dispose();
        Output.Dispose();
    }
}

/// <summary>The stock frame (Rendering/Frame) drawing a small scene: what must be true of the picture.</summary>
static class GpuSceneTests
{
    [Test(Gpu = true)]
    public static void MeshesStandWhereTheyAreInTheirColours()
    {
        using var s = new GpuScene();
        s.Frame.Backdrop = new Vector3(0, 0, .5f);
        s.Put("box", 0, 1, 0, new Color(255, 0, 0));
        int gone = s.Put("box", 3, 1, 0, new Color(0, 255, 0));
        var light = s.Draw().Light();
        var red = s.Seen(light, 0, 1, .5f); var green = s.Seen(light, 3, 1, .5f);
        Check.That(red.X > .1f && red.Y < .01f && red.Z < .01f, "the red box: " + red);
        Check.That(green.Y > .1f && green.X < .01f, "the green one: " + green);
        var back = s.Seen(light, -3, 1, .5f);
        Check.That(Math.Abs(back.Z - .5f) < .01f && back.X < .01f && back.W == 1, "the backdrop between, its alpha 1: " + back);
        s.World.Delete(gone);
        light = s.Draw().Light();
        Check.That(s.Seen(light, 3, 1, .5f).Z > .4f, "taken away, it is not drawn");
        s.World.Get<WorldTransform>(s.Camera) = GpuScene.Look(new(0, 2, 8), new(0, 2, 20));
        light = s.Draw().Light();
        Check.That(light.All(c => c.Z > .4f && c.X < .01f), "looking away there is the backdrop alone");
    }

    [Test(Gpu = true)]
    public static void AShadowIsDarkerThanTheGroundBesideIt()
    {
        foreach (int cascades in new[] { 1, 3 })
        {
            using var s = new GpuScene(GpuScene.Plain with { ShadowCascades = cascades, ShadowFilter = cascades + 1 });
            s.Put("floor", 0, 0, 0);
            s.Put("box", 0, 2, 0, scale: 1.5f);
            var light = s.Draw().Light();
            float under = s.Seen(light, 0, 0, .3f, 0).Light(), beside = s.Seen(light, 3, 0, 0).Light();
            // Full sun and sky beside it, the sky alone under it.
            Check.Near(beside, 1 + s.Frame.SkyColor.Y, .06f, $"{cascades} cascades: in the sun");
            Check.Near(under, s.Frame.SkyColor.Y, .06f, $"{cascades} cascades: in the shadow");
            s.Host.Switch<SunShadowPass>(ESystemCategory.Draw, false);
            light = s.Draw().Light();
            Check.Near(s.Seen(light, 0, 0, .3f, 0).Light(), beside, .02f, "without the pass nothing is shadowed");
        }
    }

    [Test(Gpu = true)]
    public static void TheSunTurnsWithItsEntity()
    {
        using var s = new GpuScene();
        s.Put("box", 0, 1, 0, scale: 2);
        s.World.Get<WorldTransform>(s.Sun) = GpuScene.Look(new(0, 0, 0), new(0, 0, -1));
        float front = s.Seen(s.Draw().Light(), 0, 1, 1).Light();
        s.World.Get<WorldTransform>(s.Sun) = GpuScene.Look(new(0, 0, 0), new(0, 0, 1));
        float back = s.Seen(s.Draw().Light(), 0, 1, 1).Light();
        Check.That(front > back + .8f, $"the side towards the sun {front}, turned away {back}");
        s.World.Get<SunLight>(s.Sun).Intensity = 3;
        s.World.Get<WorldTransform>(s.Sun) = GpuScene.Look(new(0, 0, 0), new(0, 0, -1));
        Check.That(s.Seen(s.Draw().Light(), 0, 1, 1).Light() > front + 1.8f, "three times as strong");
    }

    [Test(Gpu = true)]
    public static void LocalLightsReachAsFarAsTheirRangeAndCastShadows()
    {
        using var s = new GpuScene(GpuScene.Plain with { LocalShadows = 2, LocalShadowResolution = 256, LocalShadowFaces = 12 });
        s.World.Get<SunLight>(s.Sun).Intensity = 0;
        s.Frame.SkyColor = Vector3.Zero;
        s.Put("floor", 0, 0, 0);
        var dark = s.Draw().Light();
        Check.That(s.Seen(dark, 0, 0, 0).Light() < .001f, "no light at all");
        int lamp = s.World.Create();
        s.World.Add(lamp, LocalLight.Point(new(0, 2, 0), new(4, 2, 0), 4));
        var lit = s.Draw().Light();
        var under = s.Seen(lit, 0, 0, 0); var off = s.Seen(lit, 2, 0, 0); var beyond = s.Seen(lit, 5, 0, 0);
        Check.That(under.X > .3f && Math.Abs(under.X - 2 * under.Y) < .02f && under.Z < .001f, "under the lamp, in its colour: " + under);
        Check.That(off.X < under.X * .6f && off.X > .01f, "less further off: " + off);
        Check.That(beyond.X < .001f, "nothing past its range: " + beyond);

        // A box between the lamp and the floor, with and without the light casting.
        s.Put("box", 0, 1, 0, scale: .6f);
        s.World.Get<LocalLight>(lamp).Traits |= LightTraits.CastsShadows;
        // (its shadow on the floor in front of the box, where the camera sees it)
        var shadowed = s.Draw(3).Light();
        s.World.Get<LocalLight>(lamp).Traits = LightTraits.None;
        var plain = s.Draw(3).Light();
        float with = s.Seen(shadowed, 0, 0, .45f, 0).X, without = s.Seen(plain, 0, 0, .45f, 0).X;
        Check.That(with < without * .4f, $"in the box's shadow {with}, without shadows {without}");
        Check.Near(s.Seen(shadowed, 2, 0, 0).X, s.Seen(plain, 2, 0, 0).X, .03f, "elsewhere the same");

        // A spot lights its cone only.
        s.World.Get<LocalLight>(lamp) = LocalLight.Spot(new(2, 2, 0), new(0, -1, 0), new(4, 4, 4), 6, 40, 30);
        var spot = s.Draw().Light();
        Check.That(s.Seen(spot, 2, 0, 0).X > .3f && s.Seen(spot, 4, 0, 0).X < .001f, "a spot's cone");
    }

    [Test(Gpu = true)]
    public static void ManyLightsAreFoundInTheirClusters()
    {
        using var s = new GpuScene();
        s.World.Get<SunLight>(s.Sun).Intensity = 0;
        s.Frame.SkyColor = Vector3.Zero;
        s.Put("floor", 0, 0, 0);
        for (int i = 0; i < 121; i++)
        {
            int id = s.World.Create();
            s.World.Add(id, LocalLight.Point(new(i % 11 * 2 - 10, .5f, i / 11 * 2 - 16), i % 2 == 0 ? new(1, 0, 0) : new(0, 1, 0), 1));
        }
        var light = s.Draw().Light();
        Check.That(s.Frame.Lights.Visible is > 40 and <= 121, "those in view: " + s.Frame.Lights.Visible);
        foreach (int i in new[] { 82, 83, 92, 93, 94, 104 })
        {
            var c = s.Seen(light, i % 11 * 2 - 10, 0, i / 11 * 2 - 16, 0);
            Check.That(i % 2 == 0 ? c.X > .3f && c.Y < .05f : c.Y > .3f && c.X < .05f, $"under light {i}: {c}");
        }
        Check.That(s.Seen(light, 1, 0, -1, 0).Light() < .02f, "dark between them");
    }

    [Test(Gpu = true)]
    public static void GlassLetsWhatIsBehindThrough()
    {
        using var s = new GpuScene();
        s.Frame.Backdrop = new Vector3(1, 0, 0);
        s.Put("box", 0, 1, 0, new Color(0, 0, 255), opacity: .5f, scale: 2);
        var c = s.Seen(s.Draw().Light(), 0, 1, 1);
        Check.That(c.X is > .15f and < .6f && c.Z > .02f && c.Y < .01f, "half the red behind, some blue: " + c);
        // The nearer covers the further whatever order they came in.
        foreach (bool nearFirst in new[] { true, false })
        {
            using var two = new GpuScene();
            two.Frame.Backdrop = Vector3.Zero;
            void Near() => two.Put("box", 0, 1, 2, new Color(0, 255, 0), .9f);
            void Far() => two.Put("box", 0, 1, -2, new Color(255, 0, 0), .9f);
            if (nearFirst) { Near(); Far(); } else { Far(); Near(); }
            var p = two.Seen(two.Draw().Light(), 0, 1, 2.5f);
            Check.That(p.Y > p.X * 3, $"the near one on top (near first: {nearFirst}): {p}");
        }
    }

    [Test(Gpu = true)]
    public static void CornersAreDarkerWithOcclusion()
    {
        float Corner(bool on, out float open)
        {
            using var s = new GpuScene(GpuScene.Plain with { AmbientOcclusion = on });
            s.World.Get<SunLight>(s.Sun).Intensity = 0;
            s.Frame.OcclusionRadius = 1; s.Frame.OcclusionStrength = 1;
            s.Put("floor", 0, 0, 0);
            s.Put("box", 0, 1.5f, -1, scale: 3);
            var light = s.Draw().Light();
            open = s.Seen(light, 0, 0, 4).Light();
            return s.Seen(light, 0, 0, .65f, 0).Light();
        }
        float plain = Corner(false, out float plainOpen), dark = Corner(true, out float darkOpen);
        Check.That(dark < plain * .9f, $"where wall and floor meet: {dark} with, {plain} without");
        Check.Near(darkOpen, plainOpen, plainOpen * .05f, "open ground is left alone");
    }

    [Test(Gpu = true)]
    public static void SmoothingOverTimeSettlesOnSmoothEdges()
    {
        using var s = new GpuScene(GpuScene.Plain with { TemporalSmoothing = true });
        s.Frame.Backdrop = Vector3.Zero;
        int box = s.Put("box", 0, 1, 0, scale: 2);
        s.World.Get<WorldTransform>(box).Rotation = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitZ, .3f);
        s.Draw(40);
        var smooth = GpuLab.Values(s.Frame.Shown);
        Check.That(s.Frame.Shown != s.Frame.Scene, "the resolved picture is shown");
        float full = GpuLab.Around(smooth, GpuScene.Width, .5f, .5f).Light();
        int between = smooth.Count(c => c.Light() > full * .15f && c.Light() < full * .8f);
        s.Host.Switch<TemporalResolvePass>(ESystemCategory.Draw, false);
        StockFrame.Apply(s.Host, GpuScene.Plain);
        var hard = s.Draw().Light();
        int jagged = hard.Count(c => c.Light() > full * .15f && c.Light() < full * .8f);
        Check.That(between > jagged + 20, $"{between} pixels between light and dark, {jagged} without");
        Check.Near(GpuLab.Around(hard, GpuScene.Width, .5f, .5f).Light(), full, full * .03f, "inside, the same light");
        Check.That(smooth.All(c => float.IsFinite(c.Light())), "numbers all");
    }

    [Test(Gpu = true)]
    public static void MovingObjectsLeaveNoTrail()
    {
        // A box slides over a black backdrop: where it was, history must not remain once it is gone from there.
        float Trail(FrameExtras extras)
        {
            using var s = new GpuScene(GpuScene.Plain with { TemporalSmoothing = true }, extras);
            s.Frame.Backdrop = Vector3.Zero;
            int box = s.Put("box", -2, 1, 0);
            s.Draw(10);
            for (int i = 0; i < 12; i++) { s.World.Get<WorldTransform>(box).Position.X += .3f; s.Draw(); }
            var shown = GpuLab.Values(s.Frame.Shown);
            Check.That(s.Seen(shown, s.World.Get<WorldTransform>(box).Position.X, 1, .5f, 0).Light() > .1f, extras + ": it is seen where it is");
            return s.Seen(shown, -1.5f, 1, .5f).Light();
        }
        Check.That(Trail(FrameExtras.None) < .01f && Trail(FrameExtras.Motion) < .01f, "nothing where it was");
    }

    [Test(Gpu = true)]
    public static void MultisamplingSmoothsEdges()
    {
        int Between(int samples)
        {
            using var s = new GpuScene(GpuScene.Plain with { MultiSampleCount = samples });
            s.Frame.Backdrop = Vector3.Zero;
            int box = s.Put("box", 0, 1, 0, scale: 2);
            s.World.Get<WorldTransform>(box).Rotation = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitZ, .3f);
            var light = s.Draw().Light();
            float full = GpuLab.Around(light, GpuScene.Width, .5f, .5f).Light();
            return light.Count(c => c.Light() > full * .15f && c.Light() < full * .8f);
        }
        int four = Between(4), one = Between(0);
        Check.That(four > one + 20, $"{four} with four samples, {one} with one");
    }

    [Test(Gpu = true)]
    public static void ThePictureFillsItsAreaOnly()
    {
        using var s = new GpuScene();
        var gpu = s.Frame.Gpu;
        gpu.SetRenderTarget(s.Output);
        gpu.Clear(Color.Magenta);
        s.Frame.Backdrop = new Vector3(0, .5f, 0);
        s.Frame.Area = new Rectangle(16, 8, 48, 32);
        var p = s.Draw().Picture();
        Check.That(s.Frame.Scene.Width == 48 && s.Frame.Scene.Height == 32, "a scene as large as the area");
        for (int i = 0; i < p.Length; i++)
        {
            bool inside = s.Frame.Area.Contains(i % GpuScene.Width, i / GpuScene.Width);
            Check.That(inside ? p[i].G > 100 && p[i].R < 20 : p[i] == Color.Magenta, $"pixel {i % GpuScene.Width}, {i / GpuScene.Width}: {p[i]}");
        }
    }

    [Test(Gpu = true)]
    public static void AnOrthographicViewDrawsToo()
    {
        using var s = new GpuScene(GpuScene.Plain with { AmbientOcclusion = true, TemporalSmoothing = true }, FrameExtras.All);
        s.World.Get<Camera>(s.Camera).OrthographicHeight = 6;
        s.Frame.Backdrop = Vector3.Zero;
        s.Put("box", 0, 1, 0);
        var light = s.Draw(2).Light();
        Check.That(s.Seen(light, 0, 1, .5f, 0).Light() > .1f, "the box");
        int covered = light.Count(c => c.Light() > .1f);
        // 1 m of 6 high in 64 pixels, seen a little from above: about 11 x 12.
        Check.That(covered is > 90 and < 180, "of its size: " + covered);
    }
}
