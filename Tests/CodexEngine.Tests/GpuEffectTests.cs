using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>Effects: parameters as a shader sees them, passes, clones, samplers, BasicEffect's features.</summary>
static class GpuEffectTests
{
    [Test(Gpu = true)]
    public static void EveryKindOfParameterReachesTheShader()
    {
        if (GpuLabShader.Effect is not { } shared) return;
        var gpu = GpuLab.Device;
        using var lab = shared.Clone();
        using var results = new StorageBuffer(gpu, 16 * 13, false);
        Vector4[] Read()
        {
            gpu.SetStorageBuffer(1, results);
            lab.Techniques["Parameters"].Passes[0].Dispatch(1);
            var read = new Vector4[13];
            results.GetData<Vector4>(read);
            return read;
        }
        var r = Read();
        Check.That(r[0].X == 3 && r[1] == new Vector4(1, 2, 3, 0), "initial values stand in the shader's source: " + r[0] + " " + r[1]);

        var turn = Matrix.CreateFromYawPitchRoll(.3f, .7f, -1.1f);
        var square = turn * Matrix.CreateTranslation(5, 6, 7);
        var p = lab.Parameters;
        p["Single"].SetValue(-2.5f);
        p["Two"].SetValue(new Vector2(4, 5));
        p["Three"].SetValue(new Vector3(6, 7, 8));
        p["Four"].SetValue(new Vector4(9, 10, 11, 12));
        p["Whole"].SetValue(-17);
        p["Flag"].SetValue(true);
        p["Square"].SetValue(square);
        p["Turn"].SetValue(turn);
        p["Squares"].SetValue([Matrix.CreateScale(2), Matrix.Identity, square]);
        p["Singles"].SetValue([1f, 2f, 3f]);
        p["Twos"].SetValue([new Vector2(1, 2), new Vector2(3, 4), new Vector2(5, 6)]);
        p["Threes"].SetValue([new Vector3(1, 2, 3), new Vector3(4, 5, 6)]);
        p["Fours"].SetValue([new Vector4(1), new Vector4(4, 5, 6, 7)]);
        r = Read();
        void Is(int at, Vector4 expected, string what) => Check.That(Vector4.Distance(r[at], expected) < 1e-4f, $"{what}: {r[at]} (expected {expected})");
        var point = new Vector3(1, 2, 3);
        Is(0, new Vector4(-2.5f, 4, 5, 0), "a number and a pair");
        Is(1, new Vector4(6, 7, 8, 0), "three");
        Is(2, new Vector4(9, 10, 11, 12), "four");
        Is(3, new Vector4(-17, 1, 0, 0), "a whole number and a flag");
        Is(4, new Vector4(Vector3.Transform(point, square), 1), "a 4x4 matrix");
        Is(5, new Vector4(Vector3.TransformNormal(point, turn), 0), "a 3x3 matrix");
        Is(7, new Vector4(2, 4, 6, 1), "the first of an array of matrices");
        Is(8, new Vector4(Vector3.Transform(point, square), 1), "its last");
        Is(9, new Vector4(1, 2, 3, 0), "an array of numbers");
        Is(10, new Vector4(1, 2, 5, 6), "of pairs");
        Is(11, new Vector4(4, 5, 6, 0), "of threes");
        Is(12, new Vector4(4, 5, 6, 7), "of fours");

        Check.That(p["Single"].GetValueSingle() == -2.5f && p["Whole"].GetValueInt32() == -17 && p["Flag"].GetValueBoolean(), "read back: numbers");
        Check.That(p["Two"].GetValueVector2() == new Vector2(4, 5) && p["Three"].GetValueVector3() == new Vector3(6, 7, 8) && p["Four"].GetValueVector4() == new Vector4(9, 10, 11, 12), "vectors");
        Check.That(p["Square"].GetValueMatrix() == square && p["Squares"].GetValueMatrixArray(3)[2] == square, "matrices");
        Check.That(p["Singles"].GetValueSingleArray(3).SequenceEqual([1f, 2f, 3f]) && p["Threes"].GetValueVector3Array(2)[1] == new Vector3(4, 5, 6), "arrays");
        p["Square"].SetValueTranspose(square);
        Check.That(p["Square"].GetValueMatrixTranspose() == square && p["Square"].GetValueMatrix() == Matrix.Transpose(square), "transposed both ways");
        // One element through the parameter's own collection.
        p["Fours"].Elements[1].SetValue(new Vector4(-1, -2, -3, -4));
        r = Read();
        Is(12, new Vector4(-1, -2, -3, -4), "an element set by itself");
        Check.That(p["NoSuch"] == null && p[-1] == null && p[p.Count] == null, "an unknown name or number has no parameter");
    }

    [Test(Gpu = true)]
    public static void ACloneStartsWithTheValuesAndGoesItsOwnWay()
    {
        if (GpuLabShader.Effect is not { } shared) return;
        var gpu = GpuLab.Device;
        using var first = shared.Clone();
        using var picture = GpuLab.Solid(Color.Red);
        first.Parameters["Single"].SetValue(8f);
        first.Parameters["Picture"].SetValue(picture);
        first.CurrentTechnique = first.Techniques["Level"];
        using var second = first.Clone();
        Check.That(second.CurrentTechnique.Name == "Level" && second.Parameters["Single"].GetValueSingle() == 8 && second.Parameters["Picture"].GetValueTexture2D() == picture, "values, texture, technique");
        second.Parameters["Single"].SetValue(9f);
        Check.That(first.Parameters["Single"].GetValueSingle() == 8, "the first keeps its own");
        GpuDeviceTests.Throws<InvalidOperationException>(() => first.CurrentTechnique = second.Techniques[0], "a technique of another effect");
        GpuDeviceTests.Throws<InvalidOperationException>(() => first.Techniques["Targets"].Passes[0].Apply(), "a pass outside the current technique");
        GpuDeviceTests.Throws<InvalidOperationException>(() => _ = new Effect(gpu, new byte[64]), "bytes that are no effect");
    }

    static Color Drawn(Effect effect, int pass = 0)
    {
        var gpu = GpuLab.Current;
        using var target = GpuLab.Target(2, 2);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Magenta);
        effect.CurrentTechnique.Passes[pass].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 1, 1), 0, 2);
        return GpuLab.Pixels(target)[0];
    }

    [Test(Gpu = true)]
    public static void TechniquesHaveTheirPassesByNumberAndName()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        _ = GpuLab.Device;
        lab.CurrentTechnique = lab.Techniques["TwoPasses"];
        Check.That(lab.CurrentTechnique.Passes.Count == 2 && lab.CurrentTechnique.Passes["Green"] == lab.CurrentTechnique.Passes[1], "by name");
        Check.That(Drawn(lab) == new Color(255, 0, 0) && Drawn(lab, 1) == new Color(0, 255, 0), "each draws its own");
    }

    [Test(Gpu = true)]
    public static void VolumesCubesAndLevelsAreSampledWhereTheShaderAsks()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        using var volume = new Texture3D(gpu, 1, 1, 4, false, SurfaceFormat.Color);
        volume.SetData([Color.Red, Color.Lime, Color.Blue, Color.White]);
        gpu.SamplerStates[17] = SamplerState.PointClamp;
        lab.CurrentTechnique = lab.Techniques["Volume"];
        lab.Parameters["Volume"].SetValue(volume);
        lab.Parameters["Level"].SetValue(.6f);
        gpu.SamplerStates[1] = SamplerState.PointClamp;
        Check.That(Drawn(lab) == Color.Blue, "the third slice of four");

        using var cube = new TextureCube(gpu, 2, false, SurfaceFormat.Color);
        Color[] faces = [Color.Red, Color.Lime, Color.Blue, Color.Yellow, Color.Cyan, Color.White];
        for (int i = 0; i < 6; i++) cube.SetData((CubeMapFace) i, [faces[i], faces[i], faces[i], faces[i]]);
        lab.CurrentTechnique = lab.Techniques["Cube"];
        lab.Parameters["Cube"].SetValue(cube);
        Vector3[] ways = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
        using var target = GpuLab.Target(1, 1);
        for (int i = 0; i < 6; i++)
        {
            gpu.SetRenderTarget(target);
            gpu.Clear(Color.Magenta);
            var corners = GpuStateTests.Textured(-1, -1, 1, 1);
            for (int k = 0; k < corners.Length; k++) corners[k].Color = new Color(ways[i] * .5f + new Vector3(.5f));
            lab.CurrentTechnique.Passes[0].Apply();
            gpu.DrawUserPrimitives(PrimitiveType.TriangleList, corners, 0, 2);
            Check.That(GpuLab.Pixels(target)[0] == faces[i], "the face towards " + ways[i]);
        }

        using var levels = new Texture2D(gpu, 4, 4, true, SurfaceFormat.Color);
        for (int level = 0; level < 3; level++) levels.SetData(level, null, [.. Enumerable.Repeat(faces[level], 16 >> 2 * level)], 0, 16 >> 2 * level);
        lab.CurrentTechnique = lab.Techniques["Level"];
        lab.Parameters["Picture"].SetValue(levels);
        for (int level = 0; level < 3; level++)
        {
            lab.Parameters["Level"].SetValue((float) level);
            Check.That(Drawn(lab) == faces[level], "level " + level);
        }
        foreach (string name in new[] { "Volume", "Cube", "Picture" }) lab.Parameters[name].SetValue((Texture) null);
    }

    [Test(Gpu = true)]
    public static void AVertexShaderReadsATexture()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        using var heights = new Texture2D(gpu, 1, 1, false, SurfaceFormat.Single);
        heights.SetData([1f]);
        lab.CurrentTechnique = lab.Techniques["Moved"];
        lab.Parameters["Heights"].SetValue(heights);
        using var target = GpuLab.Target(4, 4);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        lab.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 1, 0), 0, 2);
        var p = GpuLab.Pixels(target);
        Check.That(p[0] == Color.White && p[15] == Color.Black, "the lower half went up by one");
        lab.Parameters["Heights"].SetValue((Texture) null);
    }

    [Test(Gpu = true)]
    public static void ASamplerTheEffectNamesWinsOverTheDevices()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        using var halves = GpuLab.Picture(2, 1, (x, _) => x == 0 ? Color.Black : Color.White);
        lab.CurrentTechnique = lab.Techniques["Forced"];
        lab.Parameters["Forced"].SetValue(halves);
        gpu.SamplerStates[3] = SamplerState.LinearWrap;
        using var target = GpuLab.Target(8, 1);
        gpu.SetRenderTarget(target);
        lab.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 1, 1), 0, 2);
        Check.That(GpuLab.Pixels(target).All(c => c.R is 0 or 255), "points, though the device's filter is linear");
        lab.Parameters["Forced"].SetValue((Texture) null);
    }

    struct Placed(Vector4 place)
    {
        public Vector4 Place = place;
        public Color Tint = Color.White;
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
            new VertexElement(16, VertexElementFormat.Color, VertexElementUsage.Color, 1));
    }

    [Test(Gpu = true)]
    public static void DrawsOfOneCallTakeTheirOwnTexturesFromTheTable()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        if (!gpu.SupportsTextureTable()) { GpuLab.Skip("the texture table"); return; }
        using Texture2D red = GpuLab.Solid(Color.Red), green = GpuLab.Solid(Color.Lime), blue = GpuLab.Solid(Color.Blue);
        int[] places = [.. new[] { red, green, blue }.Select(t => gpu.TextureTablePlace(t, SamplerState.PointClamp))];
        Check.That(places.Distinct().Count() == 3 && gpu.TextureTablePlace(green, SamplerState.PointClamp) == places[1], "a place each, and it stays");
        using var target = GpuLab.Target(3, 1);
        GpuDeviceTests.Throws<ArgumentException>(() => gpu.TextureTablePlace(target, SamplerState.PointClamp), "a target in the table");
        using var mesh = new VertexBuffer(gpu, VertexPositionColorTexture.VertexDeclaration, 6, BufferUsage.WriteOnly);
        mesh.SetData(GpuStateTests.Textured(-1, -1, 1, 1));
        using var indices = new IndexBuffer(gpu, IndexElementSize.SixteenBits, 6, BufferUsage.WriteOnly);
        indices.SetData(new short[] { 0, 1, 2, 3, 4, 5 });
        using var instances = new VertexBuffer(gpu, Placed.Declaration, 3, BufferUsage.WriteOnly);
        instances.SetData([.. Enumerable.Range(0, 3).Select(i => new Placed(new Vector4((i - 1) * 2 / 3f, 0, 1 / 3f, 1)))]);
        using var arguments = new StorageBuffer(gpu, 60, false, indirect: true);
        arguments.SetData<uint>([6, 1, 0, 0, 0, 6, 1, 0, 0, 1, 6, 1, 0, 0, 2]);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        gpu.SetVertexBuffers(new VertexBufferBinding(mesh), new VertexBufferBinding(instances, 0, 1));
        gpu.Indices = indices;
        lab.CurrentTechnique = lab.Techniques["Table"];
        lab.Parameters["Fours"].SetValue([new Vector4(places[2], places[0], places[1], 0), default]);
        lab.CurrentTechnique.Passes[0].Apply();
        gpu.DrawIndexedInstancedIndirect(PrimitiveType.TriangleList, arguments, 0, 3);
        var p = GpuLab.Pixels(target);
        Check.That(p[0] == Color.Blue && p[1] == Color.Red && p[2] == Color.Lime, string.Join(" ", p));
    }

    static VertexPositionNormalTexture[] Facing(Vector3 normal) =>
        [.. GpuStateTests.Textured(-1, -1, 1, 1).Select(v => new VertexPositionNormalTexture(v.Position, normal, v.TextureCoordinate))];

    static Color Lit(BasicEffect effect, Vector3 normal)
    {
        var gpu = GpuLab.Current;
        using var target = GpuLab.Target(2, 2);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, Facing(normal), 0, 2);
        return GpuLab.Pixels(target)[0];
    }

    [Test(Gpu = true)]
    public static void BasicEffectLightsByTheAngleOfItsLamps()
    {
        var gpu = GpuLab.Device;
        using var effect = new BasicEffect(gpu) { LightingEnabled = true, AmbientLightColor = new Vector3(.1f), SpecularColor = Vector3.Zero };
        effect.DirectionalLight0.Enabled = true;
        effect.DirectionalLight0.Direction = -Vector3.UnitZ;
        effect.DirectionalLight0.DiffuseColor = new Vector3(.8f, 0, 0);
        effect.DirectionalLight1.Enabled = effect.DirectionalLight2.Enabled = false;
        GpuLab.Same(Lit(effect, Vector3.UnitZ), new Color(.9f, .1f, .1f), "straight on");
        GpuLab.Same(Lit(effect, Vector3.Normalize(new Vector3(1, 0, 1))), new Color(.1f + .8f * MathF.Sqrt(.5f), .1f, .1f), "at 45 degrees");
        GpuLab.Same(Lit(effect, -Vector3.UnitZ), new Color(.1f, .1f, .1f), "turned away: what is around only");
        effect.DirectionalLight1.Enabled = true;
        effect.DirectionalLight1.Direction = -Vector3.UnitZ;
        effect.DirectionalLight1.DiffuseColor = new Vector3(0, .5f, 0);
        GpuLab.Same(Lit(effect, Vector3.UnitZ), new Color(.9f, .6f, .1f), "a second lamp adds");
        effect.World = Matrix.CreateScale(1, 1, .5f) * Matrix.CreateRotationZ(MathHelper.PiOver2);
        GpuLab.Same(Lit(effect, Vector3.UnitZ), new Color(.9f, .6f, .1f), "a scaled world keeps the normal's length");
        effect.EmissiveColor = new Vector3(0, 0, .5f);
        GpuLab.Same(Lit(effect, -Vector3.UnitZ), new Color(.1f, .1f, .6f), "and it shines by itself", 2);
    }

    [Test(Gpu = true)]
    public static void BasicEffectsFogTendsToItsColour()
    {
        var gpu = GpuLab.Device;
        using var effect = new BasicEffect(gpu) { FogEnabled = true, FogColor = new Vector3(0, 0, 1), FogStart = 10, FogEnd = 30, DiffuseColor = new Vector3(1, 0, 0) };
        effect.Projection = Matrix.CreateOrthographic(2, 2, 0, 100);
        Color At(float distance) { effect.World = Matrix.CreateTranslation(0, 0, -distance - .5f); return Lit(effect, Vector3.UnitZ); }
        GpuLab.Same(At(5), new Color(255, 0, 0), "before it starts");
        GpuLab.Same(At(20), new Color(128, 0, 128), "half way", 2);
        GpuLab.Same(At(40), new Color(0, 0, 255), "past its end");
    }

    [Test(Gpu = true)]
    public static void BasicEffectMultipliesTextureVertexAndMaterialColours()
    {
        var gpu = GpuLab.Device;
        using var texture = GpuLab.Solid(new Color(255, 128, 255));
        using var effect = new BasicEffect(gpu) { Texture = texture, DiffuseColor = new Vector3(.5f, 1, 1) };
        GpuLab.Same(Drawn(effect), new Color(128, 255, 255), "the material alone");
        effect.TextureEnabled = true;
        GpuLab.Same(Drawn(effect), new Color(128, 128, 255), "with the texture");
        effect.Alpha = .5f;
        GpuLab.Same(Drawn(effect), new Color(64, 64, 128, 128), "alpha is multiplied in", 2);
        using var clone = (BasicEffect) effect.Clone();
        Check.That(clone.TextureEnabled && clone.Alpha == .5f, "a clone has its settings");
        GpuLab.Same(Drawn(clone), new Color(64, 64, 128, 128), "and draws the same", 2);
    }
}
