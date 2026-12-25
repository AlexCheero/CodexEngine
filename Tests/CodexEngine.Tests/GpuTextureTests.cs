using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;

namespace CodexEngine.Tests;

/// <summary>Textures of every kind and format: what is written comes back, and is what a shader samples.</summary>
static class GpuTextureTests
{
    static byte[] Noise(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    static int Bytes(SurfaceFormat format, int w, int h, int d = 1)
    {
        bool blocks = Texture.GetBlockSizeSquaredEXT(format) == 16;
        return (blocks ? (w + 3) / 4 * ((h + 3) / 4) : w * h) * d * Texture.GetFormatSizeEXT(format);
    }

    /// <summary>Numbers a float format would not keep bit for bit (NaN) are left out.</summary>
    static byte[] Data(SurfaceFormat format, int length, int seed)
    {
        var data = Noise(length, seed);
        if (format is SurfaceFormat.Single or SurfaceFormat.Vector2 or SurfaceFormat.Vector4) for (int i = 3; i < length; i += 4) data[i] = 0x3F;
        if (format is SurfaceFormat.HalfSingle or SurfaceFormat.HalfVector2 or SurfaceFormat.HalfVector4 or SurfaceFormat.HdrBlendable) for (int i = 1; i < length; i += 2) data[i] = 0x3C;
        return data;
    }

    [Test(Gpu = true)]
    public static void EveryFormatGivesBackEveryLevelAsWritten()
    {
        var gpu = GpuLab.Device;
        foreach (var format in Enum.GetValues<SurfaceFormat>())
        {
            using var texture = new Texture2D(gpu, 16, 8, true, format);
            Check.That(texture.LevelCount == 5, "levels");
            var written = new byte[5][];
            // Whole blocks, so the levels smaller than one are left out for the compressed.
            int levels = Texture.GetBlockSizeSquaredEXT(format) == 16 ? 2 : 5;
            for (int level = 0; level < levels; level++)
            {
                int w = Math.Max(1, 16 >> level), h = Math.Max(1, 8 >> level);
                written[level] = Data(format, Bytes(format, w, h), level + 1);
                texture.SetData(level, null, written[level], 0, written[level].Length);
            }
            for (int level = 0; level < levels; level++)
            {
                var read = new byte[written[level].Length];
                texture.GetData(level, null, read, 0, read.Length);
                Check.That(read.AsSpan().SequenceEqual(written[level]), $"{format}, level {level}");
            }
        }
    }

    [Test(Gpu = true)]
    public static void CompressedLevelsSmallerThanABlockHoldOne()
    {
        var gpu = GpuLab.Device;
        foreach (var format in new[] { SurfaceFormat.Dxt1, SurfaceFormat.Dxt5, SurfaceFormat.Bc7EXT })
        {
            using var texture = new Texture2D(gpu, 8, 8, true, format);
            for (int level = 0; level < 4; level++)
            {
                int blocks = Math.Max(1, (8 >> level) / 4);
                var data = Noise(blocks * blocks * Texture.GetFormatSizeEXT(format), level);
                texture.SetData(level, null, data, 0, data.Length);
                var read = new byte[data.Length];
                texture.GetData(level, null, read, 0, read.Length);
                Check.That(read.AsSpan().SequenceEqual(data), $"{format}, level {level}");
            }
        }
    }

    [Test(Gpu = true)]
    public static void PartsAreWrittenAndReadInPlace()
    {
        var gpu = GpuLab.Device;
        using var texture = GpuLab.Solid(Color.Black, 8);
        var part = new[] { Color.White, Color.Red, Color.Lime, Color.Blue, Color.Yellow, Color.White };
        texture.SetData(0, new Rectangle(3, 5, 2, 2), part, 1, 4);
        var all = GpuLab.Pixels(texture);
        Check.That(all[5 * 8 + 3] == Color.Red && all[5 * 8 + 4] == Color.Lime && all[6 * 8 + 3] == Color.Blue && all[6 * 8 + 4] == Color.Yellow, "in their places");
        Check.That(all.Count(c => c != Color.Black) == 4, "and nowhere else");
        var back = new Color[6];
        texture.GetData(0, new Rectangle(3, 5, 2, 2), back, 1, 4);
        Check.That(back[1] == Color.Red && back[4] == Color.Yellow && back[0] == default && back[5] == default, "read into the middle of an array");
    }

    [Test(Gpu = true)]
    public static void MistakesWithTextureDataAreRefused()
    {
        var gpu = GpuLab.Device;
        using var texture = new Texture2D(gpu, 8, 8);
        GpuDeviceTests.Throws<ArgumentOutOfRangeException>(() => texture.SetData(new Color[63]), "too little to write");
        GpuDeviceTests.Throws<ArgumentException>(() => texture.SetData(new Vector4[64]), "elements larger than a texel");
        GpuDeviceTests.Throws<ArgumentNullException>(() => texture.SetData<Color>(null), "nothing");
        GpuDeviceTests.Throws<InvalidOperationException>(() => texture.SetData(1, null, new Color[16], 0, 16), "a level it has not");
        GpuDeviceTests.Throws<ArgumentException>(() => _ = new Texture2D(gpu, 6, 8, false, SurfaceFormat.Dxt1), "half blocks");
        GpuDeviceTests.Throws<ArgumentOutOfRangeException>(() => _ = new Texture2D(gpu, 0, 8), "no width");
        using var volume = new Texture3D(gpu, 4, 4, 4, false, SurfaceFormat.Color);
        GpuDeviceTests.Throws<ArgumentException>(() => volume.SetData(0, 0, 0, 5, 4, 0, 4, new Color[100], 0, 100), "a box past the edge");
    }

    [Test(Gpu = true)]
    public static void ReadingIntoTooSmallAnArrayIsRefused()
    {
        var gpu = GpuLab.Device;
        using var texture = GpuLab.Solid(Color.Red, 8);
        GpuDeviceTests.Throws<ArgumentOutOfRangeException>(() => texture.GetData(new Color[63]), "a picture into 63 of its 64 texels");
        GpuDeviceTests.Throws<ArgumentOutOfRangeException>(() => texture.GetData(0, new Rectangle(0, 0, 4, 4), new Color[20], 0, 15), "a part into 15 of its 16");
        using var cube = new TextureCube(gpu, 8, false, SurfaceFormat.Color);
        GpuDeviceTests.Throws<ArgumentOutOfRangeException>(() => cube.GetData(CubeMapFace.PositiveX, new Color[63]), "a cube's face");
        using var volume = new Texture3D(gpu, 4, 4, 4, false, SurfaceFormat.Color);
        GpuDeviceTests.Throws<ArgumentOutOfRangeException>(() => volume.GetData(new Color[63]), "a volume");
    }

    [Test(Gpu = true)]
    public static void WritingTooLittleOfACubeOrAVolumeIsRefused()
    {
        var gpu = GpuLab.Device;
        using var cube = new TextureCube(gpu, 8, false, SurfaceFormat.Color);
        GpuDeviceTests.Throws<ArgumentOutOfRangeException>(() => cube.SetData(CubeMapFace.PositiveX, new Color[63]), "a cube's face");
        using var volume = new Texture3D(gpu, 4, 4, 4, false, SurfaceFormat.Color);
        GpuDeviceTests.Throws<ArgumentOutOfRangeException>(() => volume.SetData(new Color[63]), "a volume");
    }

    [Test(Gpu = true)]
    public static void AVolumeKeepsItsSlicesBoxesAndLevels()
    {
        var gpu = GpuLab.Device;
        using var volume = new Texture3D(gpu, 4, 8, 4, true, SurfaceFormat.Color);
        Check.That(volume.LevelCount == 4, "levels by its longest side");
        var data = new Color[128];
        for (int i = 0; i < 128; i++) data[i] = new Color(i, 255 - i, 7);
        volume.SetData(data);
        var small = new Color[2 * 4 * 2];
        for (int i = 0; i < small.Length; i++) small[i] = new Color(9, i, 9);
        volume.SetData(1, 0, 0, 2, 4, 0, 2, small, 0, small.Length);
        volume.SetData(0, 1, 2, 3, 4, 3, 4, [Color.Red, Color.Red, Color.Red, Color.Red], 0, 4);
        var read = new Color[128];
        volume.GetData(read);
        for (int z = 0; z < 4; z++)
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 4; x++)
                {
                    int i = (z * 8 + y) * 4 + x;
                    Check.That(read[i] == (z == 3 && y is 2 or 3 && x is 1 or 2 ? Color.Red : data[i]), $"texel {x}, {y}, {z}: {read[i]}");
                }
        var back = new Color[16];
        volume.GetData(1, 0, 0, 2, 4, 0, 2, back, 0, 16);
        Check.That(back.SequenceEqual(small), "the second level");
    }

    [Test(Gpu = true)]
    public static void ACubeKeepsItsFacesAndLevelsApart()
    {
        var gpu = GpuLab.Device;
        using var cube = new TextureCube(gpu, 8, true, SurfaceFormat.Color);
        for (int face = 0; face < 6; face++)
            for (int level = 0; level < 4; level++)
                cube.SetData((CubeMapFace) face, level, null, [.. Enumerable.Repeat(new Color(face * 40, level * 60, 1), (8 >> level) * (8 >> level))], 0, (8 >> level) * (8 >> level));
        cube.SetData(CubeMapFace.NegativeY, 0, new Rectangle(1, 2, 2, 1), [Color.White, Color.White], 0, 2);
        for (int face = 0; face < 6; face++)
            for (int level = 0; level < 4; level++)
            {
                var read = new Color[(8 >> level) * (8 >> level)];
                cube.GetData((CubeMapFace) face, level, null, read, 0, read.Length);
                bool written = face == (int) CubeMapFace.NegativeY && level == 0;
                for (int i = 0; i < read.Length; i++)
                    Check.That(read[i] == (written && i is 17 or 18 ? Color.White : new Color(face * 40, level * 60, 1)), $"face {face}, level {level}, texel {i}");
            }
    }

    /// <summary>The colour a shader gets from the texture's first texel, through a target of numbers.</summary>
    static Vector4 Sampled(Texture2D texture)
    {
        var gpu = GpuLab.Current;
        using var target = GpuLab.Target(1, 1, SurfaceFormat.Vector4, DepthFormat.None);
        gpu.SetRenderTarget(target);
        gpu.BlendState = BlendState.Opaque;
        gpu.SamplerStates[0] = SamplerState.PointClamp;
        using var effect = new BasicEffect(gpu) { TextureEnabled = true, Texture = texture };
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 1, 1), 0, 2);
        return GpuLab.Values(target)[0];
    }

    [Test(Gpu = true)]
    public static void AShaderReadsEveryUncompressedFormatByItsChannels()
    {
        var gpu = GpuLab.Device;
        void One<T>(SurfaceFormat format, T texel, Vector4 expected, float tolerance = .002f) where T : struct
        {
            using var texture = new Texture2D(gpu, 1, 1, false, format);
            texture.SetData([texel]);
            var read = Sampled(texture);
            Check.That(Vector4.Distance(read, expected) <= tolerance, $"{format}: {read} (expected {expected})");
        }
        One(SurfaceFormat.Color, new Color(51, 102, 204, 128), new Vector4(.2f, .4f, .8f, 128 / 255f));
        One(SurfaceFormat.ColorBgraEXT, 0x80_33_66_CCu, new Vector4(.2f, .4f, .8f, 128 / 255f));
        One(SurfaceFormat.ColorSrgbEXT, new Color(188, 0, 255, 128), new Vector4(.5029f, 0, 1, 128 / 255f));
        One(SurfaceFormat.Bgr565, new Bgr565(1, .5f, 0), new Vector4(1, .508f, 0, 1), .01f);
        One(SurfaceFormat.Bgra5551, new Bgra5551(1, .5f, 0, 1), new Vector4(1, .516f, 0, 1), .01f);
        One(SurfaceFormat.Bgra4444, new Bgra4444(1, .6f, .2f, .4f), new Vector4(1, .6f, .2f, .4f));
        One(SurfaceFormat.NormalizedByte2, new NormalizedByte2(-1, .5f), new Vector4(-1, .504f, 0, 1), .005f);
        One(SurfaceFormat.NormalizedByte4, new NormalizedByte4(-1, 1, 0, .5f), new Vector4(-1, 1, 0, .504f), .005f);
        One(SurfaceFormat.Rgba1010102, new Rgba1010102(.25f, .5f, .75f, 1), new Vector4(.25f, .5f, .75f, 1));
        One(SurfaceFormat.Rg32, new Rg32(.25f, .75f), new Vector4(.25f, .75f, 0, 1));
        One(SurfaceFormat.Rgba64, new Rgba64(.1f, .2f, .3f, .4f), new Vector4(.1f, .2f, .3f, .4f));
        One(SurfaceFormat.Alpha8, new Alpha8(.6f), new Vector4(0, 0, 0, .6f));
        One(SurfaceFormat.ByteEXT, (byte) 51, new Vector4(.2f, 0, 0, 1));
        One(SurfaceFormat.UShortEXT, (ushort) 32768, new Vector4(.5f, 0, 0, 1));
        One(SurfaceFormat.Single, -12.5f, new Vector4(-12.5f, 0, 0, 1));
        One(SurfaceFormat.Vector2, new Vector2(3, -4), new Vector4(3, -4, 0, 1));
        One(SurfaceFormat.Vector4, new Vector4(3, -4, 5, 6), new Vector4(3, -4, 5, 6));
        One(SurfaceFormat.HalfSingle, new HalfSingle(2.5f), new Vector4(2.5f, 0, 0, 1));
        One(SurfaceFormat.HalfVector2, new HalfVector2(2.5f, -8), new Vector4(2.5f, -8, 0, 1));
        One(SurfaceFormat.HalfVector4, new HalfVector4(1, 2, 4, 8), new Vector4(1, 2, 4, 8));
    }

    [Test(Gpu = true)]
    public static void AShaderReadsCompressedBlocks()
    {
        var gpu = GpuLab.Device;
        Vector4 Block(SurfaceFormat format, params byte[] block)
        {
            using var texture = new Texture2D(gpu, 4, 4, false, format);
            texture.SetData(block);
            return Sampled(texture);
        }
        // Two colours, red (565: F800) before black, every texel the first.
        byte[] red = [0x00, 0xF8, 0, 0, 0, 0, 0, 0];
        var got = Block(SurfaceFormat.Dxt1, red);
        Check.That(Vector4.Distance(got, new Vector4(1, 0, 0, 1)) < .01f, "BC1: " + got);
        got = Block(SurfaceFormat.Dxt3, [0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, .. red]);
        Check.That(Vector4.Distance(got, new Vector4(1, 0, 0, 8 / 15f)) < .01f, "BC2: " + got);
        got = Block(SurfaceFormat.Dxt5, [0x40, 0, 0, 0, 0, 0, 0, 0, .. red]);
        Check.That(Vector4.Distance(got, new Vector4(1, 0, 0, 64 / 255f)) < .01f, "BC3: " + got);
    }

    [Test(Gpu = true)]
    public static void EveryTargetFormatIsClearedAndRead()
    {
        var gpu = GpuLab.Device;
        foreach (var format in new[] { SurfaceFormat.Color, SurfaceFormat.ColorSrgbEXT, SurfaceFormat.Single, SurfaceFormat.HalfSingle, SurfaceFormat.HalfVector2, SurfaceFormat.HalfVector4, SurfaceFormat.HdrBlendable, SurfaceFormat.Vector4 })
        {
            using var target = GpuLab.Target(4, 4, format);
            Check.That(target.Format == format, format + " is drawable");
            gpu.SetRenderTarget(target);
            gpu.Clear(ClearOptions.Target, new Vector4(.5f, .25f, 1, 1), 1, 0);
            var v = GpuLab.Values(target)[5];
            Check.Near(v.X, format == SurfaceFormat.ColorSrgbEXT ? 188 / 255f : .5f, .003f, format + ", red");
            if (format is SurfaceFormat.Color or SurfaceFormat.HalfVector4 or SurfaceFormat.Vector4) Check.Near(v.Y, .25f, .003f, format + ", green");
        }
        using var fallback = GpuLab.Target(4, 4, SurfaceFormat.Bgr565);
        Check.That(fallback.Format == SurfaceFormat.Color, "a format that cannot be drawn into becomes Color");
    }

    [Test(Gpu = true)]
    public static void ATextureWrittenBetweenTwoDrawsIsOldForTheFirstAndNewForTheSecond()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(4, 1);
        using var texture = GpuLab.Solid(Color.Red);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        using var effect = new BasicEffect(gpu) { TextureEnabled = true, Texture = texture };
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, -.5f, 1), 0, 2);
        texture.SetData([Color.Lime]);
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-.5f, -1, 0, 1), 0, 2);
        // The pass stays applied: nothing says that a written texture needs it again.
        texture.SetData([Color.Blue]);
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(0, -1, .5f, 1), 0, 2);
        var p = GpuLab.Pixels(target);
        Check.That(p[0] == Color.Red, "the first draw keeps what it was given: " + p[0]);
        Check.That(p[1] == Color.Lime, "the second has the new: " + p[1]);
        Check.That(p[2] == Color.Blue, "and the third, without the pass applied again: " + p[2]);
    }

    [Test(Gpu = true)]
    public static void APartWrittenAfterADrawKeepsTheRest()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(4, 4);
        using var texture = new Texture2D(gpu, 4, 4, true, SurfaceFormat.Color);
        for (int level = 0; level < 3; level++) texture.SetData(level, null, [.. Enumerable.Repeat(new Color(level * 50 + 10, 0, 0), 16 >> (2 * level))], 0, 16 >> (2 * level));
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        using var effect = new BasicEffect(gpu) { TextureEnabled = true, Texture = texture };
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 1, 1), 0, 2);
        texture.SetData(0, new Rectangle(0, 0, 1, 1), [Color.White], 0, 1);
        var p = GpuLab.Pixels(texture);
        Check.That(p[0] == Color.White && p[1].R == 10 && p[15].R == 10, "one texel new, the others kept");
        var last = new Color[1];
        texture.GetData(2, null, last, 0, 1);
        Check.That(last[0].R == 110, "and the levels");
        Check.That(GpuLab.Pixels(target)[0].R == 10, "the draw before had the old one");
    }

    [Test(Gpu = true)]
    public static void PicturesGoThroughPngAndJpegStreams()
    {
        var gpu = GpuLab.Device;
        using var texture = GpuLab.Picture(16, 8, (x, y) => new Color(x * 16, y * 32, 128, y == 0 ? 0 : 255));
        using var png = new MemoryStream();
        texture.SaveAsPng(png, 16, 8);
        png.Position = 0;
        using var back = Texture2D.FromStream(gpu, png);
        var p = GpuLab.Pixels(back);
        Check.That(back.Width == 16 && back.Height == 8, "its size");
        Check.That(p[0] == default, "what cannot be seen has no colour");
        for (int i = 16; i < 128; i++) Check.That(p[i] == new Color(i % 16 * 16, i / 16 * 32, 128), "PNG keeps every bit");
        using var jpeg = new MemoryStream();
        using var plain = GpuLab.Solid(new Color(200, 100, 50), 16);
        plain.SaveAsJpeg(jpeg, 8, 8);
        jpeg.Position = 0;
        using var lossy = Texture2D.FromStream(gpu, jpeg);
        Check.That(lossy.Width == 8, "saved at the size asked for");
        GpuLab.Same(GpuLab.Pixels(lossy)[9], new Color(200, 100, 50), "JPEG is near", 6);
        png.Position = 0;
        using var scaled = Texture2D.FromStream(gpu, png, 8, 8, false);
        Check.That(scaled.Width == 8 && scaled.Height == 4, "fitted into the size asked for");
    }

    [Test(Gpu = true)]
    public static void ATexturesDataIsReadRightAfterManyFrames()
    {
        // Old images and staging go back to the device in the frames between: what lives on must not be touched by it.
        var gpu = GpuLab.Device;
        using var kept = GpuLab.Solid(Color.Orange, 16);
        for (int i = 0; i < 20; i++)
        {
            using (var brief = GpuLab.Solid(new Color(i, i, i), 64)) { }
            gpu.Present();
        }
        Check.That(GpuLab.Pixels(kept).All(c => c == Color.Orange), "as written");
    }
}
