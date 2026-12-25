using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>Meshes with bones: their file, the picture they make with a pose, and the materials they wear.</summary>
static class GpuSkinnedTests
{
    /// <summary>A flat strip in the plane z = 0, 1 wide and 2 high from the origin up: its lower half follows bone 1, its upper bone 2.</summary>
    static SkinnedPartSource Strip(float left, N.Vector4 tint, string texture = "", float cutoff = 0)
    {
        var part = new SkinnedPartSource
        {
            Texture = texture, Tint = tint, Cutoff = cutoff, Bones = [1, 2], Bind = [N.Matrix4x4.Identity, N.Matrix4x4.CreateTranslation(0, -1, 0)],
            Positions = [new(left, 0, 0), new(left + 1, 0, 0), new(left, 1, 0), new(left + 1, 1, 0), new(left, 1, 0), new(left + 1, 1, 0), new(left, 2, 0), new(left + 1, 2, 0)],
            Joints = new byte[32], Indices = [0, 1, 3, 0, 3, 2, 4, 5, 7, 4, 7, 6],
        };
        part.Normals = [.. Enumerable.Repeat(N.Vector3.UnitZ, 8)]; part.Weights = [.. Enumerable.Repeat(N.Vector4.UnitX, 8)];
        part.Uvs = [.. part.Positions.Select(p => new N.Vector2(p.X - left, p.Y / 2))];
        for (int v = 4; v < 8; v++) part.Joints[v * 4] = 1;
        return part;
    }

    static readonly Matrix View = Matrix.CreateLookAt(new(0, 1, 5), new(0, 1, 0), Vector3.Up), Projection = Matrix.CreateOrthographic(4, 4, .1f, 10);

    static void With(IReadOnlyList<SkinnedPartSource> sources, Action<GraphicsDevice, SkinnedMeshRenderer, SkinnedMeshRenderer.Part[], StaticMeshRenderer> act, Action<string> content = null) =>
        GpuSceneExtrasTests.InFolder(folder =>
        {
            var gpu = GpuLab.Device;
            content?.Invoke(folder);
            string path = Path.Combine(folder, "man" + SkinnedModelFile.Extension);
            using (var file = File.Create(path)) SkinnedModelFile.Write(file, ["root", "hip", "chest"], sources);
            using var surfaces = new StaticMeshRenderer(gpu, Path.Combine(GpuScene.Content, "Surface.cfx"), folder, "StaticYard", "StaticFrame");
            using var skinned = new SkinnedMeshRenderer(gpu, Path.Combine(GpuScene.Content, "Character.cfx"), "AnimatedPreview", "AnimatedFrame");
            var data = SkinnedModelFile.Read(path, surfaces, out var bones);
            Check.That(bones.SequenceEqual(["root", "hip", "chest"]) && data.Length == sources.Count, "the file's bones and parts");
            while (SkinnedMeshRenderer.UploadNextTexture(data, surfaces)) { }
            var parts = skinned.UploadParts(data, surfaces);
            try { act(gpu, skinned, parts, surfaces); }
            finally { foreach (var p in parts) p.Dispose(); }
        });

    /// <summary>The picture (32 x 32 over 4 x 4 m, its middle 1 m up), where nothing is drawn: transparent.</summary>
    static Func<float, float, Color> Draw(GraphicsDevice gpu, Action act)
    {
        using var target = GpuLab.Target(32, 32);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Transparent);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.Default; gpu.RasterizerState = RasterizerState.CullNone;
        act();
        var pixels = GpuLab.Pixels(target);
        return (x, y) => pixels[(int) ((3 - y) * 8) * 32 + (int) ((x + 2) * 8)];
    }

    static readonly Matrix[] Rest = [Matrix.Identity, Matrix.Identity, Matrix.CreateTranslation(0, 1, 0)];

    [Test(Gpu = true)]
    public static void VerticesFollowTheirBones() => With([Strip(-.5f, new(1, 0, 0, 1))], (gpu, skinned, parts, _) =>
    {
        Check.That(parts[0].Bones.SequenceEqual([1, 2]) && parts[0].Bounds.Min == new Vector3(-.5f, 0, 0) && parts[0].Bounds.Max == new Vector3(.5f, 2, 0), "the part as written");
        Check.That(parts[0].Bind[1] == Matrix.CreateTranslation(0, -1, 0), $"its bind: {parts[0].Bind[1]}");
        var at = Draw(gpu, () => skinned.Draw(parts, Rest, Matrix.Identity, View * Projection, new(0, 1, 5), false));
        Check.That(at(0, .5f).R > 60 && at(0, 1.5f).R > 60 && at(0, 2.5f).A == 0 && at(-1, .5f).A == 0, "at rest it stands as it was made");
        // The upper half laid down to the right, round the joint in the middle.
        Matrix[] bent = [Matrix.Identity, Matrix.Identity, Matrix.CreateRotationZ(-MathHelper.PiOver2) * Matrix.CreateTranslation(0, 1, 0)];
        at = Draw(gpu, () => skinned.Draw(parts, bent, Matrix.Identity, View * Projection, new(0, 1, 5), false));
        Check.That(at(0, .25f).R > 60 && at(0, 1.8f).A == 0 && at(.8f, 1.2f).R > 60 && at(-.4f, 1.2f).A == 0, "bent at the chest");
        at = Draw(gpu, () => skinned.Draw(parts, Rest, Matrix.CreateTranslation(1, 0, 0), View * Projection, new(0, 1, 5), false));
        Check.That(at(1, .5f).R > 60 && at(0, .5f).A == 0, "and placed in the world");
        parts[0].TintScale = new(0, 1, 1, 1);
        at = Draw(gpu, () => skinned.Draw(parts, Rest, Matrix.Identity, View * Projection, new(0, 1, 5), false));
        Check.That(at(0, .5f).R == 0 && at(0, .5f).A == 255 && parts[0].BaseTint == new Vector4(1, 0, 0, 1), "recoloured");
        at = Draw(gpu, () => skinned.Draw(parts, Rest, Matrix.Identity, View * Projection, new(0, 1, 5), true));
        Check.That(at(0, .5f).A != 0, "the inspected frame draws too");
    });

    [Test(Gpu = true)]
    public static void EachPartHasItsTextureAndCutoff() => With(
        [Strip(-1, N.Vector4.One, "leaf", .5f), Strip(0, new(0, 1, 0, 1))],
        (gpu, skinned, parts, surfaces) =>
        {
            Check.That(surfaces.Uploaded("leaf"), "its texture");
            var at = Draw(gpu, () => skinned.Draw(parts, Rest, Matrix.Identity, View * Projection, new(0, 1, 5), false));
            Check.That(at(-.9f, 1).B > 60 && at(-.9f, 1).G == 0 && at(-.1f, 1).A == 0, $"blue where it is not cut out: {at(-.9f, 1)}, {at(-.1f, 1)}");
            Check.That(at(.5f, 1).G > 60 && at(.5f, 1).B == 0, "the other its own colour");
        },
        folder => { using var file = File.Create(Path.Combine(folder, "leaf.btex")); TexturePreparation.Build([.. Enumerable.Range(0, 64).SelectMany(i => new byte[] { 0, 0, 255, (byte) (i % 8 < 4 ? 255 : 0) })], 8, 8, TextureUse.Colour).Write(file); });

    [Test(Gpu = true)]
    public static void AFileThatIsNoneOfItsKindIsRefused() => GpuSceneExtrasTests.InFolder(folder =>
    {
        string path = Path.Combine(folder, "a.skin");
        using var good = new MemoryStream();
        SkinnedModelFile.Write(good, ["a", "b", "c"], [Strip(0, N.Vector4.One)]);
        var bytes = good.ToArray();
        void Refused(byte[] file, string says)
        {
            File.WriteAllBytes(path, file);
            try { SkinnedModelFile.Read(path, null, _ => null, out _); }
            catch (InvalidDataException e) { Check.That(e.Message.Contains(path) && e.Message.Contains(says), e.Message); return; }
            Check.That(false, $"refused with {says}");
        }
        Refused([1, .. bytes[1..]], "not a skinned model"); Refused([.. bytes[..4], 9, .. bytes[5..]], "version 9"); Refused(bytes[..8], "");
        var many = Strip(0, N.Vector4.One);
        many.Bones = new int[SkinnedMeshRenderer.MaxPartBones + 1]; many.Bind = new N.Matrix4x4[many.Bones.Length];
        GpuDeviceTests.Throws<InvalidDataException>(() => SkinnedModelFile.Write(new MemoryStream(), [], [many]), "too many bones");
    });

    [Test(Gpu = true)]
    public static void ABodyWearsMaterials() => GpuSceneExtrasTests.InFolder(folder =>
    {
        File.WriteAllText(Path.Combine(folder, "blue.material.json"), """{"Version": 2, "BaseColor": [0, 0, 1, 1], "Shading": "Unlit"}""");
        File.WriteAllText(Path.Combine(folder, "glass.material.json"), """{"Version": 2, "BaseColor": [1, 0, 0, 0.5], "Alpha": "Blend", "Shading": "Unlit"}""");
        using var s = new GpuScene(with: f => f.Materials = new MaterialLibrary(f, folder));
        if (!s.Frame.Materials.Supported) { GpuLab.Skip("no texture table: no materials"); return; }
        s.Draw();
        var gpu = s.Frame.Gpu;
        using var skinned = new SkinnedMeshRenderer(gpu, Path.Combine(GpuScene.Content, "Character.cfx"), "AnimatedPreview", "AnimatedFrame");
        string path = Path.Combine(folder, "man.skin");
        using (var file = File.Create(path)) SkinnedModelFile.Write(file, ["root", "hip", "chest"], [Strip(-1, new(0, 1, 0, 1)), Strip(0, new(0, 1, 0, 1))]);
        var parts = skinned.UploadParts(SkinnedModelFile.Read(path, s.Frame.Meshes, out _), s.Frame.Meshes);
        var set = s.Frame.Materials.For("man.skin", Override("blue.material.json", 1));
        var plain = new MaterialTweak { Color = N.Vector3.One, Emissive = N.Vector3.One, Roughness = 1 };
        var viewProjection = View * Projection;
        var at = Draw(gpu, () =>
        {
            skinned.Wear(s.Frame, set, MaterialPass.Opaque, viewProjection, Vector3.One, 1, plain);
            skinned.Draw(parts, Rest, Matrix.Identity, viewProjection, new(0, 1, 5), false);
        });
        Check.That(at(-.5f, .5f).G > 60 && at(.5f, .5f).B > 60 && at(.5f, .5f).G == 0, $"the second surface is blue: {at(-.5f, .5f)}, {at(.5f, .5f)}");
        var glass = s.Frame.Materials.For("man.skin", Override("glass.material.json", 0));
        at = Draw(gpu, () =>
        {
            skinned.Wear(s.Frame, glass, MaterialPass.Opaque, viewProjection, Vector3.One, 1, plain);
            skinned.Draw(parts, Rest, Matrix.Identity, viewProjection, new(0, 1, 5), false);
        });
        Check.That(at(-.5f, .5f).A == 0 && at(.5f, .5f).G > 60, "what is seen through is left out of the solid pass");
        at = Draw(gpu, () =>
        {
            skinned.Wear(s.Frame, glass, MaterialPass.Glass, viewProjection, Vector3.One, 1, plain);
            skinned.DrawBlended(parts, Rest, Matrix.Identity, viewProjection, new(0, 1, 5), skinned.Material.Techniques["AnimatedPreview"]);
        });
        Check.That(at(-.5f, .5f).R > 60 && at(.5f, .5f).G == 0, $"and drawn in the other: {at(-.5f, .5f)}");
        foreach (var p in parts) p.Dispose();
    });

    internal static MaterialOverride Override(string material, int slot = -1)
    {
        var o = new MaterialOverride();
        if (slot < 0) o.Material = material; else o.Slots[slot] = material;
        return o;
    }
}
