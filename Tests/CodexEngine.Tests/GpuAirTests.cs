using CodexEngine.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;

namespace CodexEngine.Tests;

/// <summary>Light in the air and the cloud deck, drawn by the tests' own effect: its air is even and its sky empty, so what should come out is known.</summary>
static class GpuAirTests
{
    [Test(Gpu = true)]
    public static void TheAirsLightIsAddedAsFarAsTheEyeSees()
    {
        var gpu = GpuLab.Device;
        if (GpuLabShader.Air is not { } effect) return;
        const int size = 64, edge = 33;
        // Near things (10 m) left of a column that lies within a texel of the half-size light, far ones (100 m) right of it.
        using var surfaces = new Texture2D(gpu, size, size, false, SurfaceFormat.HalfVector4);
        surfaces.SetData(Enumerable.Range(0, size * size).Select(i => new HalfVector4(0, 0, 0, i % size < edge ? 10 : 100)).ToArray());
        using var scene = new RenderTarget2D(gpu, size, size, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        gpu.SetRenderTarget(scene); gpu.Clear(new Color(0, 0, 255, 128));
        effect.Parameters["HalfSize"].SetValue(new Vector2(size / 2));
        gpu.BlendState = BlendState.Additive; gpu.DepthStencilState = DepthStencilState.DepthRead; gpu.RasterizerState = RasterizerState.CullClockwise;
        using var light = new VolumetricLight(gpu, effect, 0, 1) { Strength = 2, Reach = 50 };
        light.Draw(scene, surfaces, Vector3.Forward);
        Check.That(gpu.BlendState == BlendState.Additive && gpu.DepthStencilState == DepthStencilState.DepthRead && gpu.RasterizerState == RasterizerState.CullClockwise, "the states are put back");
        Check.That(gpu.GetRenderTargets().Single().RenderTarget == scene && gpu.Textures[0] == null && gpu.Textures[1] == null, "the scene stays bound, the maps do not");
        gpu.SetRenderTarget(null);
        var drawn = GpuLab.Values(scene);
        Vector4 At(int x) => drawn[20 * size + x];
        // .01 a metre, twice as strong: 10 m give .2, and 50 m (its reach) give 1.
        Check.Near(.2f, At(5).X, .01f, "near"); Check.Near(1, At(60).X, .02f, "far, up to its reach");
        Check.Near(.2f, At(edge - 2).X, .03f, "no bright fringe before the edge"); Check.Near(1, At(edge + 1).X, .03f, "nor a dark one after it");
        Check.Near(1.2f, At(5).Z, .01f, "over what was drawn"); Check.Near(.5f, At(5).W, .01f, "the target's alpha is kept");

        light.Strength = 0; light.Draw(scene, surfaces, Vector3.Forward);
        gpu.SetRenderTarget(null);
        Check.That(GpuLab.Values(scene).SequenceEqual(drawn), "none at strength 0");
    }

    static Vector4[] Sky(Effect effect, VolumetricClouds clouds, Vector3 eye, Vector3 way, CloudWeather weather, bool on = true)
    {
        var gpu = effect.GraphicsDevice;
        using var target = new RenderTarget2D(gpu, 32, 32, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        gpu.SetRenderTarget(target); gpu.Clear(new Color(0, 0, 0, 128));
        effect.Parameters["Eye"].SetValue(eye); effect.Parameters["ViewForward"].SetValue(way);
        clouds.Bind(weather, eye, on); clouds.Draw();
        Check.That(gpu.BlendState == BlendState.Opaque && gpu.DepthStencilState == DepthStencilState.Default, "opaque again");
        gpu.SetRenderTarget(null);
        var drawn = GpuLab.Values(target);
        Check.That(drawn.All(p => MathF.Abs(p.W - .5f) < .01f), "the target's alpha is kept");
        return drawn;
    }

    [Test(Gpu = true)]
    public static void CloudsAreSeenFromBelowWithinAndAbove()
    {
        var gpu = GpuLab.Device;
        if (GpuLabShader.Air is not { } effect) return;
        using var clouds = new VolumetricClouds(gpu, effect);
        var closed = new CloudWeather(new(100, 50), 1, 1);
        float Light(Vector4[] p) => p.Average(c => c.Light());
        var below = Sky(effect, clouds, Vector3.Zero, Vector3.Up, closed);
        Check.That(clouds is { Near: false, Inside: 0, BaseY: 900, TopY: 1550 } && below.All(p => p.X > .01f), $"a closed sky from below: {below.Min(p => p.X)}");
        Check.That(Light(Sky(effect, clouds, Vector3.Zero, Vector3.Up, closed with { Cover = 0 })) < Light(below) * .3f, "an open one");
        Check.That(Sky(effect, clouds, Vector3.Zero, Vector3.Up, closed, on: false).All(p => p.X == 0), "none when they are off");
        Check.That(Sky(effect, clouds, Vector3.Zero, Vector3.Down, closed).All(p => p.X == 0), "nor below the eye");

        var within = Sky(effect, clouds, new(0, 1225, 0), Vector3.Up, closed);
        Check.That(clouds is { Near: true, Inside: 1 } && within.All(p => p.X == 0) && within.Average(p => p.Y) > .01f, "inside, the near pass");
        clouds.Bind(closed, new(0, 945, 0)); Check.Near(.5f, clouds.Inside, 1e-4f, "halfway in the murk");
        clouds.Bind(closed with { Thickness = 0 }, new(0, 700, 0)); Check.That(clouds is { Near: true, Inside: 0, TopY: 1160 }, "just under a thin deck");
        Check.That(Sky(effect, clouds, new(0, 3000, 0), Vector3.Down, closed).Average(p => p.Y) > .01f && Sky(effect, clouds, new(0, 3000, 0), Vector3.Up, closed).All(p => p.Y == 0), "above it, looking down and up");
    }

    [Test(Gpu = true)]
    public static void CloudsThrowTheirShadow()
    {
        var gpu = GpuLab.Device;
        if (GpuLabShader.Air is not { } effect) return;
        using var clouds = new VolumetricClouds(gpu, effect);
        using var target = new RenderTarget2D(gpu, 64, 64, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        float[] Sun(float cover, float dark)
        {
            clouds.BindShadow(effect, new CloudWeather(default, cover, .5f), dark);
            gpu.SetRenderTarget(target); gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
            effect.CurrentTechnique = effect.Techniques["Shade"]; effect.CurrentTechnique.Passes[0].Apply();
            gpu.DrawUserPrimitives(PrimitiveType.TriangleList, new VertexPositionTexture[] { new(new(-1, 1, 0), new(0, 0)), new(new(3, 1, 0), new(2, 0)), new(new(-1, -3, 0), new(0, 2)) }, 0, 1);
            gpu.SetRenderTarget(null);
            return GpuLab.Values(target).Select(p => p.X).ToArray();
        }
        Check.That(Sun(1, 0).All(l => l == 1), "none asked for");
        var closed = Sun(1, .75f); var open = Sun(0, .75f);
        Check.Near(.25f, closed.Min(), .01f, "as dark as asked"); Check.That(closed.Average() < .7f, $"most of the ground: {closed.Average()}");
        Check.That(open.Average() > .95f && open.Max() <= 1.001f, $"an open sky leaves the light: {open.Average()}");
        Check.That(Sun(.5f, .75f) is var half && half.Max() > 1.05f && half.Min() < .5f, "in broken cloud the gaps give some back");
    }
}
