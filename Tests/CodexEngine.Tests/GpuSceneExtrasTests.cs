using CodexEngine.Cameras;
using CodexEngine.Decals;
using CodexEngine.Lighting;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Terrains;
using CodexEngine.Waters;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

using N = System.Numerics;

/// <summary>What the stock frame draws beyond meshes: decals, water, particles, terrain, a sky.</summary>
static class GpuSceneExtrasTests
{
    /// <summary>A folder of a game's content for one test.</summary>
    internal static void InFolder(Action<string> act)
    {
        string folder = Path.Combine(Path.GetTempPath(), "codex-gpu-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { act(folder); } finally { Directory.Delete(folder, true); }
    }

    internal static void Png(string path, int width, int height, Func<int, int, Color> at)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var picture = GpuLab.Picture(width, height, at);
        using var file = File.Create(path);
        picture.SaveAsPng(file, width, height);
    }

    [Test(Gpu = true)]
    public static void DecalsLieOnTheSurfaceInsideTheirBox() => InFolder(folder =>
    {
        Png(Path.Combine(folder, "Decals", "mark.png"), 16, 16, (_, _) => Color.White);
        File.WriteAllText(Path.Combine(folder, "Decals", "a.decals.json"), """{ "Mark": { "Albedo": "mark.png" } }""");
        using var s = new GpuScene(extras: FrameExtras.Decals, content: folder);
        s.Put("floor", 0, 0, 0, new Color(128, 128, 128));
        var bare = s.Draw().Light();
        var pool = new DecalPool();
        s.World.SetService(pool);
        var mark = DecalMark.At("Mark", new(0, 0, 2), new(0, 1, 0), 1, 0, 0) with { Tint = new(1, 0, 0), Opacity = 1 };
        pool.Add(in mark);
        var light = s.Draw().Light();
        var on = s.Seen(light, 0, 0, 2); var beside = s.Seen(light, 2.5f, 0, 2);
        Check.That(on.X > .3f && on.Y < on.X * .1f, "red where it lies: " + on);
        Check.Near(beside.Y, s.Seen(bare, 2.5f, 0, 2).Y, .002f, "the floor beside it as it was");
        Check.That(s.Frame.Decals.Drawn == 1, "one drawn");
        // A wall across the box takes nothing past the angle where it fades.
        s.Put("box", 0, .5f, 1.95f, new Color(128, 128, 128));
        light = s.Draw().Light();
        var wall = s.Seen(light, 0, .15f, 2.45f, 0);
        Check.That(wall.Y > wall.X * .5f, "a side that turns away from it is left alone: " + wall);
        pool.Clear();
        light = s.Draw().Light();
        Check.That(s.Frame.Decals.Drawn == 0, "none left");
    });

    [Test(Gpu = true)]
    public static void AMeshThatRefusesALayerKeepsClean() => InFolder(folder =>
    {
        Png(Path.Combine(folder, "Decals", "mark.png"), 16, 16, (_, _) => Color.White);
        File.WriteAllText(Path.Combine(folder, "Decals", "a.decals.json"), """{ "Mark": { "Albedo": "mark.png" } }""");
        using var s = new GpuScene(extras: FrameExtras.Decals, content: folder);
        int floor = s.Put("floor", 0, 0, 0, new Color(128, 128, 128));
        int id = s.World.Create();
        s.World.Add(id, new Decal { Look = "Mark", HalfSize = new(1, 1, .5f), Tint = new(1, 0, 0), Opacity = 1, Layer = 3 });
        s.World.Add(id, GpuScene.Look(new(0, 0, 2), new(0, -1, 2)));
        float Green() => s.Seen(s.Draw().Light(), 0, 0, 2).Y;
        Check.That(Green() < .05f, "an entity's decal is drawn");
        s.World.Add(floor, new DecalRefusal { Layers = 1 << 3 });
        Check.That(Green() > .2f, "refused");
        s.World.Get<DecalRefusal>(floor).Layers = 1 << 2;
        Check.That(Green() < .05f, "another layer refused");
    });

    [Test(Gpu = true)]
    public static void ParticlesOfBothKindsShowTheSame()
    {
        // One still puff: no chance in it, so the GPU's and the CPU's must agree.
        Vector4[] Drawn(ParticleMode mode, ParticleBlend blend, ParticleLook look, bool sorted, out int alive)
        {
            using var s = new GpuScene(GpuScene.Plain with { SortedParticles = sorted }, FrameExtras.Particles);
            s.Frame.Backdrop = new Vector3(.2f);
            s.Frame.Particles.Mode = mode;
            var effect = new ParticleEffect();
            effect.Emitters.Add(new ParticleEmitter { Count = new(1), Life = new(1), Size = new(1), Look = look, Blend = blend, Color = Color.Red, Color2 = Color.Red, Softness = .2f, Lit = 0, AnyAngle = false });
            int n = s.Frame.Particles.Library.Set("puff", effect);
            s.Frame.Particles.Play(n, ParticleSpawn.At(new Vector3(0, 1, 0)));
            var light = s.Draw(3).Light();
            alive = s.Frame.Particles.Alive;
            var middle = s.Seen(light, 0, 1, 0);
            Check.That(blend == ParticleBlend.Alpha ? middle.X > .5f && middle.Y < .1f : middle.X > 1 && Math.Abs(middle.Y - .2f) < .02f, $"{mode}, {blend}, {look}: {middle}");
            Check.Near(s.Seen(light, 3, 1, 0).X, .2f, .01f, "nothing beside it");
            s.Draw(80);
            Check.That(s.Frame.Particles.Alive == 0, "gone after its life");
            return light;
        }
        foreach (var blend in new[] { ParticleBlend.Alpha, ParticleBlend.Additive })
            foreach (var look in new[] { ParticleLook.Puff, ParticleLook.Card })
            {
                var gpu = Drawn(ParticleMode.Gpu, blend, look, true, out int onGpu);
                var cpu = Drawn(ParticleMode.Cpu, blend, look, false, out int onCpu);
                Check.That(onGpu == 1 && onCpu == 1, "one each");
                if (look == ParticleLook.Card) continue;   // (a card's spin is by its own random numbers)
                for (int i = 0; i < gpu.Length; i++) Check.That(Vector4.Distance(gpu[i], cpu[i]) < .02f, $"{blend}, {look}, pixel {i}: {gpu[i]} on the GPU, {cpu[i]} on the CPU");
            }
    }

    [Test(Gpu = true)]
    public static void ParticlesFallBounceAndAreHiddenByWhatIsBeforeThem()
    {
        using var s = new GpuScene(extras: FrameExtras.Particles);
        s.Frame.Backdrop = Vector3.Zero;
        var effect = new ParticleEffect();
        effect.Emitters.Add(new ParticleEmitter
        {
            Count = new(200), Life = new(5), Size = new(.15f), Shape = ParticleShape.Box, Extent = new(1, .1f, .1f), Gravity = 9.81f, Collide = true, Bounce = 0, Friction = 1, Bounces = 0,
            Blend = ParticleBlend.Additive, Color = Color.White, Color2 = Color.White,
        });
        int n = s.Frame.Particles.Library.Set("rain", effect);
        s.Frame.Particles.Play(n, ParticleSpawn.At(new Vector3(0, 3, 0)) with { Ground = 0 });
        var first = s.Draw(2).Light();
        Check.That(s.Seen(first, 0, 3, 0, 2).Light() > .3f && s.Seen(first, 0, .1f, 0, 2).Light() < .01f, "above at first");
        var later = s.Draw(90).Light();
        Check.That(s.Seen(later, 0, 3, 0, 2).Light() < .01f && s.Seen(later, 0, .1f, 0, 1).Light() > .3f, "on the ground after a second and a half");
        s.Put("box", 0, 0, 3, scale: 3);
        s.World.Get<SunLight>(s.Sun).Intensity = 0; s.Frame.SkyColor = Vector3.Zero;
        Check.That(s.Seen(s.Draw().Light(), 0, .1f, 0, 1).Light() < .01f, "a box before them hides them");
    }

    [Test(Gpu = true)]
    public static void SortedParticlesShowTheNearestOnTop()
    {
        using var s = new GpuScene(extras: FrameExtras.Particles);
        var library = s.Frame.Particles.Library;
        int Puff(string name, Color color)
        {
            var effect = new ParticleEffect();
            effect.Emitters.Add(new ParticleEmitter { Count = new(1), Life = new(5), Size = new(1), Color = color, Color2 = color, Softness = .1f, Lit = 0 });
            return library.Set(name, effect);
        }
        int red = Puff("red", Color.Red), green = Puff("green", Color.Lime);
        // The near one was thrown first: by age alone the far one would lie on top.
        s.Frame.Particles.Play(green, ParticleSpawn.At(new Vector3(0, 1, 2)));
        s.Draw();
        for (int i = 0; i < 40; i++) s.Frame.Particles.Play(red, ParticleSpawn.At(new Vector3(0, 1, -2 - i * .01f)));
        var c = s.Seen(s.Draw(2).Light(), 0, 1, 2, 0);
        Check.That(c.Y > .5f && c.X < c.Y * .3f, "green over red: " + c);
        s.Frame.Quality = s.Frame.Quality with { SortedParticles = false };
        c = s.Seen(s.Draw().Light(), 0, 1, 2, 0);
        Check.That(c.X > .5f, "without sorting the last thrown lies on top: " + c);
    }

    [Test(Gpu = true)]
    public static void WaterCoversWhatLiesUnderIt()
    {
        using var s = new GpuScene(GpuScene.Plain with { WaterReflections = false, WaterDetail = 64 }, FrameExtras.Water);
        s.Frame.Backdrop = new Vector3(.1f, .2f, .4f);
        s.Put("floor", 0, -4, 0);
        s.Put("box", 0, 1, 0, new Color(255, 0, 0));
        var dry = s.Draw().Light();
        int water = s.World.Create();
        s.World.Add(water, new WaterSurface { SwellHeight = 0, Wind = 0, SwellLength = 10 });
        s.World.Add(water, new WaterLook { Absorption = new(2, .5f, .2f), Body = new(0, .02f, .05f), Murk = 1 });
        s.World.Add(water, new WorldTransform { Rotation = N.Quaternion.Identity, Scale = 1 });
        var wet = s.Draw(2).Light();
        var before = s.Seen(dry, -2, 0, 3); var after = s.Seen(wet, -2, 0, 3);
        Check.That(after.X < before.X * .3f && after.Z > after.X, $"four metres of water take the red out of the ground: {before} -> {after}");
        Check.That(s.Seen(wet, 0, 1.2f, .5f).X > .2f, "the box above it is still seen");
        Check.That(wet.All(c => float.IsFinite(c.Light())), "numbers all");
        // From under it everything is tinted.
        s.World.Get<WorldTransform>(water).Position = new(0, 6, 0);
        var under = s.Draw(2).Light();
        Check.That(s.Seen(under, -2, -4, -4).X < s.Seen(dry, -2, -4, -4).X * .5f, "under water the red goes first");
        // One with an end.
        s.World.Get<WorldTransform>(water).Position = default;
        s.World.Get<WaterSurface>(water).Size = new(2, 2);
        var pond = s.Draw(2).Light();
        Check.Near(s.Seen(pond, -4, -4, 0).X, s.Seen(dry, -4, -4, 0).X, .02f, "beside a pond the ground is dry");
    }

    [Test(Gpu = true)]
    public static void WavesMoveWithTheClockAlone()
    {
        using var s = new GpuScene(GpuScene.Plain with { WaterDetail = 96 }, FrameExtras.Water);
        s.Frame.Backdrop = new Vector3(.5f, .6f, .8f);
        int water = s.World.Create();
        s.World.Add(water, new WaterSurface { SwellHeight = .5f, Wind = 8, SwellLength = 8, Spread = .5f, Choppiness = .5f, Seed = 2 });
        s.World.Add(water, WaterLook.Sea);
        s.World.Add(water, new WorldTransform { Rotation = N.Quaternion.Identity, Scale = 1 });
        s.Frame.Delta = 0;
        s.Frame.Seconds = 5;
        var a = s.Draw(2).Light(); var same = s.Draw().Light();
        s.Frame.Seconds = 6;
        var later = s.Draw().Light();
        Check.That(a.Zip(same).All(p => Vector4.Distance(p.First, p.Second) < 1e-3f), "the same second, the same sea");
        Check.That(a.Zip(later).Count(p => Vector4.Distance(p.First, p.Second) > .01f) > 300, "a second later it has moved");
        float low = a.Where((_, i) => i / GpuScene.Width > 45).Min(c => c.Light()), high = a.Where((_, i) => i / GpuScene.Width > 45).Max(c => c.Light());
        Check.That(high > low * 1.3f, $"waves show: {low} to {high}");
    }

    static Terrain Ground(params string[] materials)
    {
        var settings = new TerrainSettings { Spacing = 1, Step = .01f, Base = -10, TileSamples = 65, Materials = [.. materials.Select(m => new TerrainMaterial { Name = m })] };
        var terrain = new Terrain(settings);
        for (int z = -1; z <= 0; z++)
            for (int x = -1; x <= 0; x++)
            {
                var tile = new TerrainTile { X = x, Z = z, Heights = new ushort[65 * 65], Materials = materials, Weights = new byte[65 * 65 * 4] };
                for (int j = 0; j < 65; j++)
                    for (int i = 0; i < 65; i++)
                    {
                        float wx = x * 64 + i, wz = z * 64 + j;
                        // Flat at 0 but for a ridge along x at z = -10, 4 m high.
                        tile.Heights[j * 65 + i] = (ushort) (1000 + 400 * MathF.Max(0, 1 - MathF.Abs(wz + 10) / 4));
                        // The first material left of x = 0, the second right of it.
                        tile.Weights[(j * 65 + i) * 4 + (wx < 0 ? 0 : 1)] = 255;
                    }
                terrain.Add(tile);
            }
        return terrain;
    }

    [Test(Gpu = true)]
    public static void TheTerrainStandsWhereItsHeightsSayInItsMaterials()
    {
        GpuScene Scene(Vector3 coarser) => new(with: f => f.Terrain = new TerrainRenderer(f.Gpu, f.Effect("Terrain"), Ground("a", "b"), (string _, TextureUse _) => null) { CoarserBelow = coarser });
        int coarse;
        using (var small = Scene(new(120, 60, 30))) coarse = small.Draw().Frame.Terrain.DrawnTriangles;
        // (in so small a picture the patches would be drawn coarsely, stepping over the ridge)
        using var s = Scene(Vector3.Zero);
        s.Frame.Backdrop = new Vector3(0, 0, 1);
        s.Frame.SkyColor = new Vector3(.3f);
        var light = s.Draw().Light();
        Check.That(coarse > 0 && coarse < s.Frame.Terrain.DrawnTriangles / 2, $"{coarse} triangles where patches are small on the screen, {s.Frame.Terrain.DrawnTriangles} at the finest");
        Vector3 Hue(Vector4 c) { var v = new Vector3(c.X, c.Y, c.Z); return v / (v.X + v.Y + v.Z); }
        Vector3 Expected(int material) { var c = TerrainRenderer.PlainColor(material).ToVector3(); c = new(MathF.Pow(c.X, 2.2f), MathF.Pow(c.Y, 2.2f), MathF.Pow(c.Z, 2.2f)); return c / (c.X + c.Y + c.Z); }
        Check.That(Vector3.Distance(Hue(s.Seen(light, -3, 0, 2)), Expected(0)) < .04f, $"left: {Hue(s.Seen(light, -3, 0, 2))}, expected {Expected(0)}");
        Check.That(Vector3.Distance(Hue(s.Seen(light, 3, 0, 2)), Expected(1)) < .04f, $"right: {Hue(s.Seen(light, 3, 0, 2))}, expected {Expected(1)}");
        Check.That(s.Seen(light, 0, 3.5f, -10).Z < .5f && s.Seen(light, 0, 5, -10).Z > .9f, $"the ridge ends 4 m up, sky above it: {s.Seen(light, 0, 3.5f, -10)}, {s.Seen(light, 0, 5, -10)}");
        Check.That(s.Frame.Terrain.DrawnPatches > 0 && s.Frame.Terrain.DrawnTriangles > 100, "patches counted");

        // A box over it leaves a shadow on it, and a dig shows.
        s.Put("box", 0, 2, 0, scale: 1.5f);
        light = s.Draw().Light();
        Check.That(s.Seen(light, -.4f, 0, .3f, 0).Light() < s.Seen(light, -3, 0, .3f, 0).Light() * .5f, "the shadow on the ground");
        s.World.Get<WorldTransform>(s.Camera) = GpuScene.Look(new(0, 2, 8), new(0, 2, 200));
        s.Draw();
        int ahead = s.Frame.Terrain.DrawnPatches;
        s.World.Get<WorldTransform>(s.Camera) = GpuScene.Look(new(0, 30, 8), new(0, 200, 8.1f));
        light = s.Draw().Light();
        Check.That(ahead > 0 && s.Frame.Terrain.DrawnPatches == 0 && light.All(c => c.Z > .9f), $"looking up from above their spheres no patch is drawn: {s.Frame.Terrain.DrawnPatches} of {ahead}, {light.Min(c => c.Z)}");
    }

    [Test(Gpu = true)]
    public static void TheCrossSkyShowsTheFaceLookedAt()
    {
        // 4 x 3 squares: the sides in the middle row (-X, +Z, +X, -Z), +Y over and -Y under the second.
        var faces = new Dictionary<(int, int), Color> { [(0, 1)] = Color.Red, [(1, 1)] = Color.Lime, [(2, 1)] = Color.Blue, [(3, 1)] = Color.Yellow, [(1, 0)] = Color.Cyan, [(1, 2)] = Color.Magenta };
        using var s = new GpuScene();
        using var cross = GpuLab.Picture(64, 48, (x, y) => faces.GetValueOrDefault((x / 16, y / 16), Color.Black));
        s.Frame.Sky = new CrossCubeSkybox(s.Frame.Gpu, s.Frame.Effect("CrossCubeSky"), cross, 0, Vector3.One);
        void Sees(N.Vector3 way, Color expected, string what)
        {
            s.World.Get<WorldTransform>(s.Camera) = GpuScene.Look(new(0, 2, 8), new N.Vector3(0, 2, 8) + way);
            var c = GpuLab.Around(s.Draw().Light(), GpuScene.Width, .5f, .5f);
            Check.That(Vector4.Distance(c, expected.ToVector4()) < .02f, $"{what}: {c} (expected {expected})");
        }
        Sees(new(1, 0, 0), Color.Blue, "+X"); Sees(new(-1, 0, 0), Color.Red, "-X");
        Sees(new(0, 0, 1), Color.Lime, "+Z"); Sees(new(0, 0, -1), Color.Yellow, "-Z");
        Sees(new(0, 1, .01f), Color.Cyan, "up"); Sees(new(0, -1, .01f), Color.Magenta, "down");
        s.Put("box", 0, 2, 5, new Color(0, 0, 0));
        s.World.Get<WorldTransform>(s.Camera) = GpuScene.Look(new(0, 2, 8), new(0, 2, 0));
        Check.That(GpuLab.Around(s.Draw().Light(), GpuScene.Width, .5f, .5f).Light() < .01f, "a black box stands before it");
    }
}
