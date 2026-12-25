using CodexEngine.Lighting;
using CodexEngine.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>The renderer's parts a game binds to its own effects: the sky's light, probes, bounced light, reflections, waves.</summary>
static class GpuPartsTests
{
    static RenderTarget2D asked;

    /// <summary>What a technique of the tests' own effect answers for one place and way.</summary>
    static Vector4 Ask(Effect effect, string technique, Vector3 place, Vector3 facing)
    {
        var gpu = GpuLab.Current;
        asked ??= GpuLab.Target(2, 2, SurfaceFormat.Vector4, DepthFormat.None);
        gpu.SetRenderTarget(asked);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
        effect.CurrentTechnique = effect.Techniques[technique];
        effect.Parameters["Place"].SetValue(place); effect.Parameters["Facing"].SetValue(facing);
        effect.CurrentTechnique.Passes[0].Apply();
        VertexPositionColorTexture Corner(float x, float y) => new(new(x, y, .5f), Color.White, new(x * .5f + .5f, .5f - y * .5f));
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, [Corner(-1, 1), Corner(3, 1), Corner(-1, -3)], 0, 1);
        return GpuLab.Values(asked)[0];
    }

    [Test(Gpu = true)]
    public static void TheSkyIsBlueAboveAndRedAtSunset()
    {
        var gpu = GpuLab.Device;
        if (GpuLabShader.Parts is not { } effect) return;
        using var sky = new ScatteredSky(gpu);
        Vector4 At(Vector3 way) => Ask(effect, "Sky", default, way);
        sky.Bind(effect, 1);
        Check.That(At(Vector3.Up) == new Vector4(0, 0, 0, 1), "none before the first");
        sky.Update(Vector3.Normalize(new(1, 1, 0)));
        sky.Bind(effect, 1);
        var up = At(Vector3.Up);
        Check.That(up.Z > up.Y && up.Y > up.X && up.X > 0, $"blue by day: {up}");
        Check.That(At(new(1, 1, 0)).Light() > At(new(-1, 1, 0)).Light(), "brighter toward the sun");
        sky.Bind(effect, .5f);
        Check.Near(up.Z / 2, At(Vector3.Up).Z, up.Z * .01f, "by half");
        sky.Update(Vector3.Normalize(new(1, .02f, 0)));
        sky.Bind(effect, 1);
        var low = At(new(1, .03f, 0));
        Check.That(low.X > low.Z && At(Vector3.Up).Light() < up.Light(), $"red round a low sun: {low}");
        sky.Update(Vector3.Down);
        sky.Bind(effect, 1);
        Check.That(At(Vector3.Up).Light() < up.Light() * .02f, "dark at night");
    }

    [Test(Gpu = true)]
    public static void ProbesGiveTheLightOfThePlaceAndSide()
    {
        var gpu = GpuLab.Device;
        if (GpuLabShader.Parts is not { } effect) return;
        // 3 x 2 x 2 probes a step of 2 apart: lit from above by their x, from below a tenth of it, +X by their z.
        var lobes = new Vector3[3 * 2 * 2 * 6];
        for (int z = 0, i = 0; z < 2; z++) for (int y = 0; y < 2; y++) for (int x = 0; x < 3; x++, i += 6)
        { lobes[i] = new(0, 0, z * 5); lobes[i + 2] = new(x * 50, 0, 0); lobes[i + 3] = new(x * 5, 0, 0); }
        using var probes = new IrradianceProbes(gpu, new(10, 0, 0), 2, 3, 2, 2, lobes);
        probes.Bind(effect);
        Vector3 At(Vector3 p, Vector3 n) { var v = Ask(effect, "Probes", p, n); return new(v.X, v.Y, v.Z); }
        Check.Near(100, At(new(14, 1, 1), Vector3.Up).X, .5f, "at the last"); Check.Near(10, At(new(14, 0, 0), Vector3.Down).X, .1f, "from below");
        Check.Near(5, At(new(10, 0, 2), Vector3.Right).Z, .1f, "its side"); Check.Near(0, At(new(10, 0, 2), Vector3.Left).Z, .01f, "and not the other");
        Check.Near(100, At(new(99, 50, 50), Vector3.Up).X, .5f, "beyond the grid its edge");
        float between = At(new(13, 0, 0), Vector3.Up).X;
        Check.That(between > 50 && between < 100, $"between two: {between}");
        Check.Near(50, At(new(14, 0, 0), new(0, 1, 1)).X, 1, "halfway round");
    }

    [Test(Gpu = true)]
    public static void ProbesPlacedAnywhereAreLaidOnAGrid() => GpuSceneExtrasTests.InFolder(folder =>
    {
        var gpu = GpuLab.Device;
        string path = Path.Combine(folder, "a.lightprobes");
        using (var w = new BinaryWriter(File.Create(path)))
        {
            w.Write(0x42504C43); w.Write(3);
            foreach (var (p, light) in new[] { (new Vector3(0, 0, 0), 1f), (new Vector3(20, 1, 0), 3f), (new Vector3(0, 0, 9), 7f) })
            {
                w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
                for (int i = 0; i < 18; i++) w.Write(light);
            }
        }
        if (GpuLabShader.Parts is not { } effect) return;
        using var probes = IrradianceProbes.Read(gpu, path, 21);
        probes.Bind(effect);
        Check.Near(1, Ask(effect, "Probes", new(0, 0, 0), Vector3.Up).X, .05f, "at the first"); Check.Near(3, Ask(effect, "Probes", new(20, 1, 0), Vector3.Up).X, .1f, "at the second");
        Check.Near(7, Ask(effect, "Probes", new(0, 0, 9), Vector3.Left).X, .2f, "at the third");
        File.WriteAllBytes(path, new byte[8]);
        GpuDeviceTests.Throws<InvalidDataException>(() => IrradianceProbes.Read(gpu, path), "no probes' file");
    });

    [Test(Gpu = true)]
    public static void AWallThrowsItsColourOnTheFloor()
    {
        var gpu = GpuLab.Device;
        if (GpuLabShader.Parts is not { } effect) return;
        const int size = 64;
        var view = Matrix.CreateLookAt(new(0, 2, 6), new(0, 1, 0), Vector3.Up);
        var projection = Matrix.CreatePerspectiveFieldOfView(1, 1, .1f, 100);
        var rays = new ViewRays(view, projection);
        var eye = new Vector3(0, 2, 6);
        // A dark floor at y = 0 and before it, at z = 0, a red wall that shines (or does not).
        HalfVector4[] light = new HalfVector4[size * size], depth = new HalfVector4[size * size];
        void Paint(float shine)
        {
            for (int i = 0; i < light.Length; i++)
            {
                var way = rays.FromEye(new((i % size + .5f) / size, (i / size + .5f) / size), 1);
                float wall = -eye.Z / way.Z, floor = way.Y < 0 ? -eye.Y / way.Y : float.MaxValue;
                bool isWall = wall < floor;
                depth[i] = new(0, 0, 0, MathF.Min(wall, floor));
                light[i] = isWall ? new(shine, 0, 0, 1) : new(0, 0, 0, 1);
            }
        }
        using var picture = new Texture2D(gpu, size, size, false, SurfaceFormat.HalfVector4);
        using var depths = new Texture2D(gpu, size, size, false, SurfaceFormat.HalfVector4);
        using var bounced = new BouncedLight(gpu) { Reach = 3 };
        effect.Parameters["Before"].SetValue(view * projection);
        Vector4 At(float z) => Ask(effect, "Bounced", new(0, 0, z), Vector3.Up);
        void Gather(float shine, int frames)
        {
            Paint(shine); picture.SetData(light); depths.SetData(depth);
            for (int i = 0; i < frames; i++) bounced.Gather(picture, depths, view, projection);
            bounced.Bind(effect);
        }
        bounced.Bind(effect);
        Check.That(At(.5f).X == 0, "none before the first");
        Gather(2, 12);
        var near = At(.4f); var far = At(2.6f);
        Check.That(near.X > .03f && near.Y == 0 && near.X > far.X * 2, $"red by the wall {near}, less away from it {far}");
        bounced.Bind(effect, 0);
        Check.That(At(.4f).X == 0, "no share of it");
        Gather(0, 1);
        // (what the frames before remember is held to what the neighbours show now, or a car would leave its light behind it)
        Check.That(At(.4f).X < 1e-3f, $"gone with the wall's shine: {At(.4f).X}");
        bounced.Reset(); bounced.Bind(effect);
        Check.That(At(.4f).X == 0, "a cut: none until the next frame");
        Gather(2, 1);
        Check.That(At(.4f).X > .02f, "which has it whole at once");
        effect.Parameters["BouncedMap"].SetValue((Texture) null);
    }

    [Test(Gpu = true)]
    public static void ReflectionsShowWhatStandsRound()
    {
        var gpu = GpuLab.Device;
        if (GpuLabShader.Parts is not { } effect) return;
        using var around = new LocalReflections(gpu, 32) { RefreshFrames = 20 };
        var place = new Vector3(5, 1, 5);
        // A box of six colours 10 m off, drawn into each face.
        Color[] sides = [Color.Red, Color.Cyan, Color.Lime, Color.Magenta, Color.Blue, Color.Yellow];
        int whole = 0;
        void Face()
        {
            around.BeginFace();
            gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.Default; gpu.RasterizerState = RasterizerState.CullNone;
            var flat = GpuLab.Flat;
            flat.World = flat.View = Matrix.Identity; flat.Projection = around.ViewProjection;
            for (int f = 0; f < 6; f++)
            {
                var (n, u) = EnvironmentCube.FaceAxes(f);
                var v = Vector3.Cross(n, u);
                VertexPositionColor P(float a, float b) => new(around.Place + (n + u * a + v * b) * 10, new Color(sides[f].R, sides[f].G, sides[f].B, (byte) (255 * 16 / 26)));
                flat.CurrentTechnique.Passes[0].Apply();
                gpu.DrawUserPrimitives(PrimitiveType.TriangleList, [P(-1, -1), P(1, -1), P(1, 1), P(-1, -1), P(1, 1), P(-1, 1)], 0, 2);
            }
            if (around.EndFace()) whole++;
        }
        around.Bind(effect);
        Check.That(!around.Ready && Ask(effect, "Reflected", place, Vector3.Up).W == 0, "none before the first is whole");
        for (int i = 0; i < 6; i++) { Check.That(around.Next(place + new Vector3(i * .1f, 0, 0)), $"face {i} is due"); Check.That(around.Place == place, "from one place"); Face(); }
        Check.That(around.Ready && whole == 1 && !around.Next(place + Vector3.Right), "whole, and good for a while");
        around.Bind(effect);
        effect.Parameters["Roughness"].SetValue(0f);
        for (int f = 0; f < 6; f++)
        {
            var seen = Ask(effect, "Reflected", place + new Vector3(1, 0, 0), EnvironmentCube.FaceAxes(f).Forward);
            Check.That(Vector4.Distance(seen, new(sides[f].ToVector3(), 1)) < .02f, $"side {f}: {seen}, expected {sides[f]}");
        }
        var slanted = new Vector3(1, .95f, 0);
        Check.That(Ask(effect, "Reflected", place, slanted).Y < .01f, "a smooth one shows an edge");
        effect.Parameters["Roughness"].SetValue(1f);
        var rough = Ask(effect, "Reflected", place, slanted);
        Check.That(rough.X > rough.Y && rough.Y > .02f, $"a rough surface mixes them: {rough}");
        Check.That(Ask(effect, "Reflected", place + new Vector3(60, 0, 0), Vector3.Up).W is > .4f and < .6f && Ask(effect, "Reflected", place + new Vector3(200, 0, 0), Vector3.Up).W == 0, "less and less farther off");
        Check.That(around.Next(place + new Vector3(3, 0, 0)), "the eye went on");
        Face();
        Check.That(around.Ready && around.Next(place + new Vector3(200, 0, 0)) && !around.Ready, "a jump drops it");
        for (int i = 0; i < 6; i++) { around.Next(place + new Vector3(200, 0, 0)); Face(); }
        int frames = 0;
        while (!around.Next(place + new Vector3(200, 0, 0))) frames++;
        Check.That(frames is > 10 and <= 20, $"drawn again after {frames} frames though still");
        around.Reset();
        Check.That(!around.Ready, "reset");
        effect.Parameters["ReflectionCube"].SetValue((Texture) null);
    }

    [Test(Gpu = true)]
    public static void WavesTileAndRunWithTheClock()
    {
        var gpu = GpuLab.Device;
        using var waves = new WaterWaves(gpu, new(1, 0), seed: 3);
        using var water = new Effect(gpu, File.ReadAllBytes(Path.Combine(GpuScene.Content, "Water.cfx")));
        var map = water.Parameters["WaterWavesMap"];
        waves.Bind(water, .2f);
        Check.That(map.GetValueTexture2D() == null && water.Parameters["WaterWavesTile"].GetValueVector4().Y == 0, "none before the first");
        Vector4[] At(double seconds) { waves.Update(seconds); gpu.SetRenderTarget(null); waves.Bind(water, .2f); return GpuLab.Values(map.GetValueTexture2D()); }
        var first = At(0);
        int size = (int) MathF.Sqrt(first.Length);
        Check.That(first.Max(v => v.Light()) > first.Min(v => v.Light()) + .1f, "waves");
        float seam = 0, inside = 0;
        for (int y = 0; y < size; y++) { seam += Vector4.Distance(first[y * size], first[y * size + size - 1]); inside += Vector4.Distance(first[y * size + 100], first[y * size + 101]); }
        Check.That(seam < inside * 2, $"the tile meets itself: {seam} across the seam, {inside} inside");
        // The mean square of the two slopes together is one, whatever the seed.
        Check.That(At(1).Zip(first).Sum(p => Vector4.Distance(p.First, p.Second)) > 1, "they run");
        Check.That(At(0).SequenceEqual(first), "the same at the same time");
        waves.Bind(water, 0);
        Check.That(map.GetValueTexture2D() == null, "no slope, no map");
    }

    [Test(Gpu = true)]
    public static void AProbeCapturesWhatIsDrawnRoundIt()
    {
        var gpu = GpuLab.Device;
        int calls = 0;
        var faces = EnvironmentCube.Capture(gpu, (target, forward, up) =>
        {
            gpu.SetRenderTarget(target);
            gpu.Clear(ClearOptions.Target, new Vector4(MathF.Max(forward.X, 0) * 2, MathF.Max(forward.Y, 0) * 100, calls, 1), 1, 0);
            Check.That(target.Width == EnvironmentCube.Size && MathF.Abs(Vector3.Dot(forward, up)) < 1e-6f, "a square with an up");
            calls++;
        });
        int s = EnvironmentCube.Size * EnvironmentCube.Size;
        Check.That(calls == 6 && faces.Length == 6 * s, "six");
        Check.That(faces[0] == new Vector3(2, 0, 0) && faces[2 * s + 5] == new Vector3(0, 64, 2) && faces[5 * s] == new Vector3(0, 0, 5), "each its own, no brighter than 64");
        using var cube = EnvironmentCube.Create(gpu, EnvironmentCube.Convolve(faces));
        var texels = new HalfVector4[s];
        cube.GetData(CubeMapFace.PositiveX, texels);
        Check.That(cube.LevelCount == 8 && texels[7].ToVector4() == new Vector4(2, 0, 0, 1), "uploaded");
        using var plain = EnvironmentCube.Uniform(gpu, new(.25f, .5f, 1));
        var one = new HalfVector4[1];
        plain.GetData(CubeMapFace.NegativeZ, one);
        Check.That(one[0].ToVector4() == new Vector4(.25f, .5f, 1, 1), "one colour");
        using var sky = EnvironmentCube.FromCross(gpu, [.. Enumerable.Repeat((byte) 255, 64 * 48 * 4)], 64, 48, 30, Vector3.One);
        sky.GetData(CubeMapFace.PositiveY, 7, null, one, 0, 1);
        Check.That(MathF.Abs(one[0].ToVector4().X - 1) < .01f, "a white sky");
    }

    [Test(Gpu = true)]
    public static void HeightsComeFromTheImagesLightAndShade() => GpuSceneExtrasTests.InFolder(folder =>
    {
        var gpu = GpuLab.Device;
        string At(string name) => Path.Combine(folder, name + ".png");
        GpuSceneExtrasTests.Png(At("a"), 32, 32, (x, _) => x < 16 ? Color.Black : Color.White);
        GpuSceneExtrasTests.Png(At("b"), 32, 32, (_, _) => new Color(128, 128, 128));
        GpuSceneExtrasTests.Png(At("c"), 16, 16, (_, _) => Color.White);
        GpuSceneExtrasTests.Png(At("d"), 24, 24, (_, _) => Color.White);
        var said = new List<string>();
        using (var made = ReliefTexture.FromColours(gpu, [At("a"), At("b")], said.Add))
        {
            Check.That(made.Width == 32 && made.LevelCount == 6 && made.Format == SurfaceFormat.Rgba64 && said.Count == 0, "32 x 32 with its levels");
            var texels = new Rgba64[32 * 32];
            made.GetData(texels);
            var dark = texels[16 * 32 + 8].ToVector4(); var light = texels[16 * 32 + 24].ToVector4(); var edge = texels[16 * 32 + 16].ToVector4();
            Check.That(dark.X == 0 && light.X > .999f && edge.X > .5f && edge.X < 1 && MathF.Abs(light.Y - .502f) < .001f && light.Z == 0 && light.W == 1, $"{dark} {edge} {light}");
            var last = new Rgba64[1];
            made.GetData(5, null, last, 0, 1);
            Check.Near(.5f, last[0].ToVector4().X, .01f, "the mean of all");
        }
        Check.That(ReliefTexture.FromColours(gpu, [At("a"), At("none")], said.Add) == null && said.Count == 0, "a missing one is not told of");
        Check.That(ReliefTexture.FromColours(gpu, [At("a"), At("c")], said.Add) == null && said.Count == 1 && said[0].Contains("16"), "two sizes are");
        Check.That(ReliefTexture.FromColours(gpu, [At("d")], said.Add) == null && said.Count == 2, "and a side that is no power of two");
    });
}
