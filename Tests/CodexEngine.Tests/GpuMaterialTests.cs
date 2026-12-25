using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>Material files on the device: what they make of a surface, how draws go together, changes while it runs; and a mesh's own textures.</summary>
static class GpuMaterialTests
{
    static void Texture(string folder, string name, int size, Func<int, int, Color> at, TextureUse use = TextureUse.Colour)
    {
        var pixels = new byte[size * size * 4];
        for (int i = 0; i < size * size; i++) { var c = at(i % size, i / size); (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (c.R, c.G, c.B, c.A); }
        using var file = File.Create(Path.Combine(folder, name));
        TexturePreparation.Build(pixels, size, size, use).Write(file);
    }

    static void Scene(Action<string> files, Action<GpuScene, string> act, FrameExtras extras = FrameExtras.None, RenderQuality quality = null) => GpuSceneExtrasTests.InFolder(folder =>
    {
        files(folder);
        using var s = new GpuScene(quality, extras, folder, f => { f.Materials = new MaterialLibrary(f, folder); f.Backdrop = Vector3.Zero; });
        if (!s.Frame.Materials.Supported) { GpuLab.Skip("no texture table: no materials"); return; }
        act(s, folder);
    });

    static void File_(string folder, string name, string text) => File.WriteAllText(Path.Combine(folder, name + ".material.json"), text);

    static int Box(GpuScene s, string material, float x, float y = 1, float z = 0)
    {
        int id = s.Put("box", x, y, z);
        if (material != null) s.World.Add(id, GpuSkinnedTests.Override(material + ".material.json"));
        return id;
    }

    [Test(Gpu = true)]
    public static void AMaterialFadesByDots() => Scene(folder => File_(folder, "red", """{ "BaseColor": [1, 0, 0, 1] }"""), (s, folder) =>
    {
        int box = Box(s, "red", 0);
        s.World.Get<WorldTransform>(box).Scale = 6;
        s.World.Add(box, new DitheredFade { Shown = .25f });
        s.Draw(3);
        int drawn = 0;
        var light = s.Light();
        for (int y = 24; y < 40; y++) for (int x = 40; x < 56; x++) if (light[y * GpuScene.Width + x].X > .01f) drawn++;
        Check.That(drawn == 64, $"a quarter of 256 pixels: {drawn}");
    });

    [Test(Gpu = true)]
    public static void AMaterialGivesColourTextureAndCutout() => Scene(folder =>
    {
        File_(folder, "red", """{"Version": 2, "BaseColor": [1, 0, 0, 1], "Shading": "Unlit"}""");
        File_(folder, "picture", """{"Version": 2, "BaseColorMap": {"Texture": "halves.btex"}, "Shading": "Unlit"}""");
        File_(folder, "cut", """{"Version": 2, "BaseColorMap": {"Texture": "halves.btex"}, "Shading": "Unlit", "Alpha": "Mask", "AlphaCutoff": 0.5}""");
        File_(folder, "wrong", """{"Version": 2, "BaseColour": [1, 0, 0, 1]}""");
        Texture(folder, "halves.btex", 16, (x, _) => x < 8 ? new Color(0, 255, 0, 255) : new Color((byte) 0, (byte) 0, (byte) 255, (byte) 0));
    }, (s, _) =>
    {
        Box(s, "red", -3); int picture = Box(s, "picture", -1); Box(s, "cut", 1); Box(s, "wrong", 3);
        s.Draw(); s.Frame.Materials.LoadNow();
        Check.That(s.Frame.Materials.Waiting == 0, "all textures are there");
        var light = s.Draw().Light();
        Vector4 At(float x) => s.Seen(light, x, 1, .5f, 0);
        Check.That(Vector4.Distance(At(-3) with { W = 0 }, new(1, 0, 0, 0)) < .01f, $"red: {At(-3)}");
        // (the front face's u runs up the box)
        Vector4 low = s.Seen(light, -1, .75f, .5f, 0), high = s.Seen(light, -1, 1.25f, .5f, 0);
        var two = new[] { low, high };
        Check.That(two.Any(c => c.Y > .9f && c.Z < .1f) && two.Any(c => c.Z > .9f && c.Y < .1f), $"both halves: {low}, {high}");
        var cut = new[] { s.Seen(light, 1, .75f, .5f, 0), s.Seen(light, 1, 1.25f, .5f, 0) };
        Check.That(cut.Any(c => c.Y > .9f) && cut.Any(c => c.Z < .1f && c.Y < .1f), $"one half cut out: {cut[0]}, {cut[1]}");
        var odd = new HashSet<bool>();
        for (float y = .6f; y < 1.45f; y += .1f) { var c = s.Seen(light, 3, y, .5f, 0); odd.Add(c.X > .3f && c.X > c.Y * 3); }
        Check.That(odd.Contains(true), "one that cannot be read is magenta");
        Check.That(s.Frame.MaterialDraws.Surfaces == 0 || s.Frame.MaterialDraws.Draws <= s.Frame.MaterialDraws.Surfaces, "counted");
        s.World.Add(picture, new MaterialTweak { Color = new(0, 0, 0), Emissive = N.Vector3.One, Roughness = 1 });
        light = s.Draw().Light();
        Check.That(s.Seen(light, -1, 1, .5f).Light() < .01f, "one entity's own tint");
    });

    [Test(Gpu = true)]
    public static void MaterialsTakeTheLight() => Scene(folder =>
    {
        File_(folder, "matte", """{"Version": 2, "BaseColor": [0.5, 0.5, 0.5, 1]}""");
        File_(folder, "glow", """{"Version": 2, "BaseColor": [0, 0, 0, 1], "Emissive": [0, 2, 0]}""");
        File_(folder, "metal", """{"Version": 2, "BaseColor": [0.5, 0.5, 0.5, 1], "Metallic": 1, "Roughness": 0.1}""");
    }, (s, _) =>
    {
        Box(s, "matte", -2); Box(s, "glow", 0); Box(s, "metal", 2);
        var light = s.Draw().Light();
        // The sun stands overhead: the tops are lit, the fronts have the sky's light alone.
        float Top(float x) => s.Seen(light, x, 1.5f, .1f, 0).Light();
        float Front(float x) => s.Seen(light, x, 1, .5f, 0).Light();
        Check.That(Top(-2) > Front(-2) * 1.5f && Front(-2) > .01f, $"matte: {Top(-2)} above, {Front(-2)} before");
        Check.That(MathF.Abs(s.Seen(light, 0, 1, .5f, 0).Y - 2) < .15f, $"glow: {s.Seen(light, 0, 1, .5f, 0)}");
        Check.That(Top(2) < Top(-2), "a metal throws no light any way at all");
    });

    [Test(Gpu = true)]
    public static void AMirrorShowsTheSky() => Scene(folder =>
    {
        File_(folder, "mirror", """{"Version": 2, "BaseColor": [1, 1, 1, 1], "Metallic": 1, "Roughness": 0}""");
    }, (s, _) =>
    {
        Box(s, "mirror", 0, 0, 2);
        s.Frame.SkyColor = Vector3.Zero;
        s.World.Get<CodexEngine.Lighting.SunLight>(s.Sun).Intensity = 0;
        // (seen from above and before, the top throws the look on to -Z and up)
        float Dark = s.Seen(s.Draw().Light(), 0, .5f, 2, 0).Light();
        using var cube = EnvironmentCube.Uniform(s.Frame.Gpu, new(0, .5f, 0));
        s.Frame.Materials.Environment = cube;
        var seen = s.Seen(s.Draw().Light(), 0, .5f, 2, 0);
        Check.That(Dark < .02f && seen.Y > .3f && seen.X < .02f, $"nothing round it {Dark}, a green world {seen}");
        s.Frame.Materials.EnvironmentGain = .5f;
        Check.Near(seen.Y / 2, s.Seen(s.Draw().Light(), 0, .5f, 2, 0).Y, .03f, "half of it");
        s.Frame.Materials.Environment = null;
        using var sky = new ScatteredSky(s.Frame.Gpu);
        sky.Update(Vector3.Normalize(new(.3f, 1, .2f)));
        s.Frame.Materials.Sky = sky;
        seen = s.Seen(s.Draw().Light(), 0, .5f, 2, 0);
        Check.That(seen.Z > seen.X && seen.Z > .05f, $"a blue sky {seen}");
    });

    [Test(Gpu = true)]
    public static void AlikeSurfacesAreDrawnAtOnce() => Scene(folder =>
    {
        for (int i = 0; i < 6; i++) File_(folder, "m" + i, $$"""{"Version": 2, "BaseColor": [{{(i & 1)}}, {{(i >> 1 & 1)}}, {{(i >> 2 & 1)}}, 1], "Shading": "Unlit"}""");
    }, (s, _) =>
    {
        for (int i = 0; i < 6; i++) for (int k = 0; k < 8; k++) Box(s, "m" + i, i * 1.2f - 3, 3 - k * .5f, -k);
        var light = s.Draw().Light();
        for (int i = 0; i < 6; i++)
        {
            var c = s.Seen(light, i * 1.2f - 3, 3, .5f, 0);
            Check.That(Vector4.Distance(c with { W = 0 }, new(i & 1, i >> 1 & 1, i >> 2 & 1, 0)) < .02f, $"material {i}: {c}");
        }
        var draws = new MaterialDraws();
        draws.Begin(s.Frame, MaterialPass.Opaque, s.Frame.View * s.Frame.Jittered);
        for (int i = 0; i < s.Frame.Opaque.Count; i++) draws.Add(in s.Frame.Opaque.Items[i]);
        s.Frame.Gpu.SetRenderTarget(s.Frame.Scene);
        draws.End();
        s.Frame.Gpu.SetRenderTarget(null);
        Check.That(draws.Surfaces == s.Frame.Opaque.Count && draws.Surfaces >= 40 && draws.Draws == 1, $"{draws.Surfaces} surfaces of six materials in {draws.Draws} draws");
        draws.Dispose();
    });

    [Test(Gpu = true)]
    public static void GlassLiesOverWhatIsBehind() => Scene(folder =>
    {
        File_(folder, "red", """{"Version": 2, "BaseColor": [1, 0, 0, 1], "Shading": "Unlit"}""");
        File_(folder, "pane", """{"Version": 2, "BaseColor": [0, 0, 1, 0.5], "Alpha": "Blend", "Shading": "Unlit"}""");
    }, (s, _) =>
    {
        Box(s, "red", 0, 1, -2); int pane = Box(s, "pane", 0, 1, 1);
        var c = s.Seen(s.Draw().Light(), 0, 1, 1.5f, 0);
        Check.That(c.X > .2f && c.Z > .2f && c.Y < .01f, $"both: {c}");
        s.World.Delete(pane);
        Check.That(s.Seen(s.Draw().Light(), 0, 1, -1.5f, 0).Z < .01f, "the pane gone");
    });

    [Test(Gpu = true)]
    public static void ChangesShowWhileItRuns() => Scene(folder =>
    {
        File_(folder, "base", """{"Version": 2, "BaseColor": [1, 0, 0, 1], "Shading": "Unlit"}""");
        File_(folder, "child", """{"Version": 2, "Parent": "base.material.json"}""");
        File_(folder, "map", """{"Version": 2, "BaseColorMap": {"Texture": "t.btex"}, "Shading": "Unlit"}""");
        Texture(folder, "t.btex", 4, (_, _) => Color.Blue);
    }, (s, folder) =>
    {
        var materials = s.Frame.Materials;
        Box(s, "child", -1); Box(s, "map", 1);
        s.Draw(); materials.LoadNow();
        Vector4 At(float x) => s.Seen(s.Draw().Light(), x, 1, .5f, 0) with { W = 0 };
        Check.That(At(-1) == new Vector4(1, 0, 0, 0) && Vector4.Distance(At(1), new(0, 0, 1, 0)) < .01f, $"as the files say: {At(-1)} {At(1)}");
        int revision = materials.Revision;
        File_(folder, "base", """{"Version": 2, "BaseColor": [0, 1, 0, 1], "Shading": "Unlit"}""");
        Check.That(materials.Reload("base.material.json") && materials.Revision > revision && At(-1) == new Vector4(0, 1, 0, 0), "a parent changed");
        materials.Set("child.material.json", """{"Version": 2, "Parent": "base.material.json", "BaseColor": [1, 1, 0, 1]}""");
        Check.That(At(-1) == new Vector4(1, 1, 0, 0), "a text that is not saved");
        try { materials.Set("child.material.json", "{"); Check.That(false, "refused"); } catch (InvalidDataException) { }
        materials.Set("child.material.json", null);
        Check.That(At(-1) == new Vector4(0, 1, 0, 0), "and the file again");
        Texture(folder, "t.btex", 8, (_, _) => Color.White);
        Check.That(materials.Reload("t.btex"), "a texture of another size");
        materials.LoadNow();
        Check.That(Vector4.Distance(At(1), new(1, 1, 1, 0)) < .01f, $"{At(1)}");
        Check.That(!materials.Reload("other.btex") && !materials.Reload("other.material.json"), "nothing of ours");
        File.Delete(Path.Combine(folder, "t.btex"));
        materials.Reload("t.btex"); materials.LoadNow();
        var gone = At(1);
        Check.That(gone.Y < .1f, $"a missing colour is seen: {gone}");
        Check.That(materials.Reload("") && At(-1) == new Vector4(0, 1, 0, 0), "everything again");
        materials.LoadNow();
    });

    [Test(Gpu = true)]
    public static void MovingMaterialsAreNumbered() => Scene(folder => File_(folder, "red", """{"Version": 2, "BaseColor": [1, 0, 0, 1], "Shading": "Unlit"}"""), (s, _) =>
    {
        int box = Box(s, "red", 0);
        s.Draw(4);
        for (int i = 0; i < 4; i++) { s.World.Get<WorldTransform>(box).Position.X += .3f; s.Draw(); }
        var light = s.Draw().Light();
        Check.That(s.Seen(light, 1.2f, 1, .5f, 0).X > .8f && s.Frame.Motion != null, "drawn where it went");
    }, FrameExtras.Motion, RenderQuality.High);

    // ---------------------------------------------------------------- a mesh's own textures
    [Test(Gpu = true)]
    public static void AMeshesTextureIsReadCutAndRefreshed() => GpuSceneExtrasTests.InFolder(folder =>
    {
        var gpu = GpuLab.Device;
        Texture(folder, "leaf.btex", 16, (x, _) => new Color((byte) 0, (byte) 255, (byte) 0, (byte) (x < 8 ? 255 : 0)));
        using var meshes = new StaticMeshRenderer(gpu, Path.Combine(GpuScene.Content, "Surface.cfx"), folder, "StaticYard", "StaticFrame");
        var card = GpuScene.Shape([([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], Vector3.UnitZ)], uint.MaxValue, "leaf", .5f);
        using var batch = meshes.CreateBatch([(card, Matrix.Identity)]);
        Check.That(meshes.Uploaded("leaf") && !meshes.Uploaded("bark") && batch.Bounds.Radius >= 1.4f, "read as the batch was made");
        Color[] Draw()
        {
            using var target = GpuLab.Target(16, 16);
            gpu.SetRenderTarget(target); gpu.Clear(Color.Transparent);
            meshes.Camera(Matrix.Identity, Matrix.CreateOrthographic(2, 2, -1, 1), Vector3.UnitZ);
            Check.That(meshes.Visible(batch.Bounds) && !meshes.Visible(new(new(50, 0, 0), 1)), "in view");
            meshes.Draw(batch, Matrix.Identity, meshes.Material.Techniques["StaticYard"]);
            return GpuLab.Pixels(target);
        }
        int Drawn() => Draw().Count(c => c != Color.Transparent);
        Check.That(Drawn() is >= 100 and <= 156, $"half of it cut out: {Drawn()} of 256");
        Texture(folder, "leaf.btex", 16, (_, _) => new Color(0, 0, 255, 255));
        Check.That(meshes.RefreshTexture("Things/LEAF.png") && Drawn() == 256, "the file again, whole now");
        Texture(folder, "leaf.btex", 32, (_, _) => Color.Red);
        Check.That(!meshes.RefreshTexture("leaf") && !meshes.RefreshTexture("bark"), "another size, and one that is not there");
        batch.Dispose();
        meshes.ForgetTexture("leaf");
        Check.That(!meshes.Uploaded("leaf") && meshes.Texture("leaf").Width == 32, "let go, read anew");
    });

    [Test(Gpu = true)]
    public static void MapsStreamInBehindTheirStandIns() => GpuSceneExtrasTests.InFolder(folder =>
    {
        var gpu = GpuLab.Device;
        foreach (string name in new[] { "a_n", "b_n", "c_n" }) Texture(folder, name + ".btex", 8, (_, _) => new Color(128, 128, 255, 255), TextureUse.Normal);
        using var meshes = new StaticMeshRenderer(gpu, Path.Combine(GpuScene.Content, "Surface.cfx"), folder, "StaticYard", "StaticFrame");
        var none = meshes.Map("missing", StaticMeshRenderer.FlatNormal);
        var a = meshes.Map("a_n", StaticMeshRenderer.FlatNormal);
        Check.That(ReferenceEquals(meshes.Map("a_n", StaticMeshRenderer.FlatNormal), a) && a.Current == none.Current && a.Current != null, "flat until it comes");
        var b = meshes.Map("b_n", StaticMeshRenderer.FlatNormal);
        for (int i = 0; i < 2000 && (a.Current == none.Current || b.Current == none.Current); i++) { meshes.StreamMaps(1); Thread.Sleep(1); }
        Check.That(a.Current.Width == 8 && b.Current.Width == 8 && a.Current != b.Current, "both came");
        var c = meshes.Map("c_n", StaticMeshRenderer.FlatNormal);
        meshes.LoadMapsNow();
        Check.That(c.Current.Width == 8, "at once for a loading screen");
        for (int i = 0; i < 20; i++) { meshes.StreamMaps(); Thread.Sleep(1); }
        Check.That(c.Current.Width == 8, "and what the worker read of it besides is let go");
    });
}
