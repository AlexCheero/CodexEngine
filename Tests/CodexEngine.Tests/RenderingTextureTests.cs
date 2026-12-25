using CodexEngine.Rendering;
using CodexEngine.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>Textures made off the device: their levels in the space they average in, BC7, the .btex file and the cache of it.</summary>
static class RenderingTextureTests
{
    static byte[] Pixels(int w, int h, Func<int, int, (int R, int G, int B, int A)> at)
    {
        var p = new byte[w * h * 4];
        for (int y = 0, i = 0; y < h; y++)
            for (int x = 0; x < w; x++, i += 4) { var c = at(x, y); (p[i], p[i + 1], p[i + 2], p[i + 3]) = ((byte) c.R, (byte) c.G, (byte) c.B, (byte) c.A); }
        return p;
    }

    internal static void InFolder(Action<string> what)
    {
        string folder = Path.Combine(Path.GetTempPath(), "codex-rendering-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { what(folder); } finally { Directory.Delete(folder, true); }
    }

    // ---------------------------------------------------------------- BC7, read back by the format's own rules (modes 5 and 6)
    static byte[] Decode(byte[] blocks, int w, int h)
    {
        var pixels = new byte[w * h * 4];
        int[] fine = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64], coarse = [0, 21, 43, 64];
        int across = Math.Max(1, (w + 3) / 4);
        for (int b = 0; b < blocks.Length / 16; b++)
        {
            var bits = new System.Collections.BitArray(blocks.AsSpan(b * 16, 16).ToArray());
            int at = 0;
            int Take(int n) { int v = 0; for (int i = 0; i < n; i++) if (bits[at++]) v |= 1 << i; return v; }
            int mode = 0;
            while (Take(1) == 0) mode++;
            var texel = new int[16, 4];
            static int Mix(int a, int c, int weight) => (a * (64 - weight) + c * weight + 32) >> 6;
            if (mode == 6)
            {
                var e = new int[2, 4];
                for (int c = 0; c < 4; c++) for (int k = 0; k < 2; k++) e[k, c] = Take(7) << 1;
                for (int k = 0; k < 2; k++) { int p = Take(1); for (int c = 0; c < 4; c++) e[k, c] |= p; }
                for (int t = 0; t < 16; t++) { int weight = fine[Take(t == 0 ? 3 : 4)]; for (int c = 0; c < 4; c++) texel[t, c] = Mix(e[0, c], e[1, c], weight); }
            }
            else
            {
                Check.That(mode == 5, $"mode {mode}");
                int turned = Take(2);
                var e = new int[2, 4];
                for (int c = 0; c < 3; c++) for (int k = 0; k < 2; k++) { int v = Take(7); e[k, c] = v << 1 | v >> 6; }
                for (int k = 0; k < 2; k++) e[k, 3] = Take(8);
                for (int t = 0; t < 16; t++) { int weight = coarse[Take(t == 0 ? 1 : 2)]; for (int c = 0; c < 3; c++) texel[t, c] = Mix(e[0, c], e[1, c], weight); }
                for (int t = 0; t < 16; t++) texel[t, 3] = Mix(e[0, 3], e[1, 3], coarse[Take(t == 0 ? 1 : 2)]);
                if (turned > 0) for (int t = 0; t < 16; t++) (texel[t, turned - 1], texel[t, 3]) = (texel[t, 3], texel[t, turned - 1]);
            }
            Check.That(at == 128, "a whole block");
            for (int t = 0; t < 16; t++)
            {
                int x = b % across * 4 + t % 4, y = b / across * 4 + t / 4;
                if (x < w && y < h) for (int c = 0; c < 4; c++) pixels[(y * w + x) * 4 + c] = (byte) texel[t, c];
            }
        }
        return pixels;
    }

    static double Error(byte[] a, byte[] b) => Math.Sqrt(a.Zip(b).Average(p => (double) (p.First - p.Second) * (p.First - p.Second)));

    [Test]
    public static void Bc7KeepsThePicture()
    {
        var flat = Pixels(8, 8, (_, _) => (200, 30, 90, 255));
        Check.That(Error(flat, Decode(Bc7.Encode(flat, 8, 8), 8, 8)) <= 1, "one colour");
        var ramp = Pixels(32, 32, (x, y) => (x * 8, 255 - x * 8, x * 4 + 60, 255));
        Check.That(Error(ramp, Decode(Bc7.Encode(ramp, 32, 32), 32, 32)) < 2, $"a ramp: {Error(ramp, Decode(Bc7.Encode(ramp, 32, 32), 32, 32)):F2} off");
        // Colour and coverage that have nothing to do with each other.
        var cut = Pixels(16, 16, (x, y) => (x % 4 * 60, x % 4 * 60, x % 4 * 60, y % 2 * 255));
        Check.That(Error(cut, Decode(Bc7.Encode(cut, 16, 16), 16, 16)) < 8, $"a cutout: {Error(cut, Decode(Bc7.Encode(cut, 16, 16), 16, 16)):F2} off");
        var opaque = Decode(Bc7.Encode(ramp, 32, 32), 32, 32);
        Check.That(opaque.Where((_, i) => i % 4 == 3).All(a => a >= 254), "opaque stays opaque");
        Check.That(Bc7.Encode(Pixels(1, 1, (_, _) => (9, 9, 9, 255)), 1, 1).Length == 16 && Bc7.Encode(Pixels(5, 8, (_, _) => default), 5, 8).Length == 64, "whole blocks");
        var one = Decode(Bc7.Encode(Pixels(2, 1, (x, _) => (x * 255, 0, 0, 255)), 2, 1), 2, 1);
        Check.That(one[0] < 4 && one[4] > 251, "less than a block");
    }

    [Test]
    public static void LevelsAverageWhatTheImageHolds()
    {
        byte[] Checks() => Pixels(6, 2, (x, y) => (x + y) % 2 == 0 ? (255, 255, 255, 255) : (0, 0, 0, 255));
        // (no power of two: not compressed, so the texels are there to look at)
        var colour = TexturePreparation.Build(Checks(), 6, 2, TextureUse.Colour);
        Check.That(colour.Format == SurfaceFormat.Color && colour.Levels.Length == 3 && colour.Levels[1].Length == 3 * 4 && colour.Levels[2].Length == 4, "3 x 1, then 1 x 1");
        Check.That(Math.Abs(colour.Levels[1][0] - 188) <= 1, $"half the light is display {colour.Levels[1][0]}");
        var data = TexturePreparation.Build(Checks(), 6, 2, TextureUse.Data);
        Check.That(Math.Abs(data.Levels[1][0] - 128) <= 1, $"half the number is {data.Levels[1][0]}");
        // Two leaning opposite ways: up, and as long as ever.
        var normals = TexturePreparation.Build(Pixels(2, 2, (x, _) => (x == 0 ? 218 : 37, 128, 218, 255)), 2, 2, TextureUse.Normal);
        Check.That(Math.Abs(normals.Levels[1][0] - 128) <= 1 && normals.Levels[1][2] >= 254, $"a normal of length one: {normals.Levels[1][0]} {normals.Levels[1][2]}");
        // RGBM: 255 at alpha 1/8 and black average to half of that light, however it is written.
        var radiance = TexturePreparation.Build(Pixels(2, 2, (x, _) => x == 0 ? (255, 255, 255, 32) : (0, 0, 0, 255)), 2, 2, TextureUse.Radiance);
        var level = radiance.Levels[1];
        Check.Near(32 / 255f * 8 / 2, level[0] / 255f * (level[3] / 255f) * 8, .03f, "half the light");
        Check.That(TexturePreparation.Build(Checks()[..16], 2, 2, TextureUse.Colour).Format == SurfaceFormat.Color && TexturePreparation.Build(new byte[256], 8, 8, TextureUse.Colour).Format == SurfaceFormat.Bc7EXT, "compressed from 4 x 4 on");
    }

    [Test]
    public static void OptionsResizeAndKeepCoverage()
    {
        var sized = TexturePreparation.Build(Pixels(12, 20, (_, _) => (100, 100, 100, 255)), 12, 20, new TextureOptions(TextureUse.Colour));
        Check.That(sized.Format == SurfaceFormat.Bc7EXT && sized.Width is 8 or 16 && sized.Height == 16, $"to the nearest powers of two: {sized.Width} x {sized.Height}");
        var middle = Decode(sized.Levels[0], sized.Width, sized.Height);
        Check.That(Error(middle, Pixels(sized.Width, sized.Height, (_, _) => (100, 100, 100, 255))) <= 1.01, "one colour stays that at another size");
        var grown = TexturePreparation.Build(Pixels(3, 3, (x, _) => (x * 100, 0, 0, 255)), 3, 3, new TextureOptions(TextureUse.Data) { Mips = false });
        var row = Decode(grown.Levels[0], 4, 4);
        Check.That(grown.Width == 4 && row[0] < 30 && row[4] > row[0] && row[8] > row[4] && row[12] > 170, "a ramp stays one as it grows");

        // Thin leaves: a quarter of the texels. Averaged they would fall under the cutoff and vanish.
        byte[] Leaves() => Pixels(64, 64, (x, y) => (40, 120, 40, x % 4 == 0 ? 255 : 0));
        float Covered(byte[] level) => level.Where((_, i) => i % 4 == 3).Count(a => a >= 127.5f) / (level.Length / 4f);
        var thin = TexturePreparation.Build(Leaves(), 64, 64, new TextureOptions(TextureUse.Colour) { Compress = false });
        var kept = TexturePreparation.Build(Leaves(), 64, 64, new TextureOptions(TextureUse.Colour) { Compress = false, KeepCoverage = .5f });
        Check.That(Covered(thin.Levels[2]) == 0 && Covered(kept.Levels[2]) >= .25f, $"at a quarter of the size {Covered(thin.Levels[2])}, kept {Covered(kept.Levels[2])}");
        Check.That(kept.Levels[0].SequenceEqual(Leaves()), "the finest as it is");
        var small = TexturePreparation.Build(Pixels(64, 16, (_, _) => (5, 5, 5, 255)), 64, 16, new TextureOptions(TextureUse.Data) { MaxSize = 8 });
        Check.That(small.Width == 16 && small.Height == 4, $"no side under a block: {small.Width} x {small.Height}");
    }

    [Test]
    public static void CompressTakesOnlyWhatItCan()
    {
        var plain = TexturePreparation.Build(Pixels(8, 8, (x, _) => (x * 30, 0, 0, 255)), 8, 8, TextureUse.Data);
        var packed = TexturePreparation.Compress(plain);
        Check.That(plain.Format == SurfaceFormat.Color && packed.Format == SurfaceFormat.Bc7EXT && packed.Levels.Length == 4, "a map of numbers");
        Check.That(Error(plain.Levels[1], Decode(packed.Levels[1], 4, 4)) < 3, "each level");
        Check.That(ReferenceEquals(TexturePreparation.Compress(packed), packed), "packed already");
        var odd = TexturePreparation.Build(new byte[6 * 8 * 4], 6, 8, TextureUse.Data);
        Check.That(ReferenceEquals(TexturePreparation.Compress(odd), odd), "no power of two");
    }

    [Test]
    public static void ABtexComesBackAndABrokenOneIsRefused() => InFolder(folder =>
    {
        string path = Path.Combine(folder, "a.btex");
        var made = TexturePreparation.Build(Pixels(16, 8, (x, y) => (x * 16, y * 32, 0, 255)), 16, 8, TextureUse.Colour);
        using (var file = File.Create(path)) made.Write(file);
        var back = PreparedTexture.Read(path);
        Check.That(back.Width == 16 && back.Height == 8 && back.Format == SurfaceFormat.Bc7EXT && back.Levels.Length == 5 && back.Levels.Zip(made.Levels).All(p => p.First.SequenceEqual(p.Second)), "the same");
        var smaller = PreparedTexture.Read(path, 4);
        Check.That(smaller.Width == 4 && smaller.Height == 2 && smaller.Levels.Length == 3 && smaller.Levels[0].SequenceEqual(made.Levels[2]), "without the larger levels");
        Check.That(PreparedTexture.Read(path, 0).Levels.Length == 1, "the last is always kept");
        var bytes = File.ReadAllBytes(path);
        foreach (int length in new[] { 0, 7, 16, 40, bytes.Length - 1 })
        {
            File.WriteAllBytes(path, bytes[..length]);
            Refused(() => PreparedTexture.Read(path), $"cut to {length} bytes");
        }
        bytes[8] = 2;
        File.WriteAllBytes(path, bytes);
        Refused(() => PreparedTexture.Read(path), "of a format there is none of");
        using var none = new MemoryStream();
        GpuDeviceTests.Throws<InvalidOperationException>(() => new PreparedTexture { Width = 1, Height = 1, Format = SurfaceFormat.HalfVector4, Levels = [new byte[8]] }.Write(none), "a format a .btex has no number for");
    });

    static void Refused(Action act, string what)
    {
        try { act(); } catch (InvalidDataException) { return; }
        Check.That(false, $"{what}: refused");
    }

    [Test]
    public static void ThePreparedImageIsCachedUntilItsSourceChanges() => InFolder(folder =>
    {
        string source = Path.Combine(folder, "wall.png"), cache = Path.Combine(folder, "cache");
        File.WriteAllBytes(source, FrameRecorder.EncodePng(Pixels(16, 16, (_, _) => (200, 10, 10, 255)), 16, 16));
        File.SetLastWriteTimeUtc(source, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var first = TexturePreparation.Prepare(source, TextureUse.Colour, cache);
        string cached = Directory.GetFiles(cache).Single();
        Check.That(first.Format == SurfaceFormat.Bc7EXT && Decode(first.Levels[0], 16, 16)[0] is >= 198 and <= 202, "prepared");
        // The cached one is what is read: marked, it shows.
        var marked = File.ReadAllBytes(cached); marked[^1] ^= 1; File.WriteAllBytes(cached, marked);
        Check.That(!TexturePreparation.Prepare(source, TextureUse.Colour, cache).Levels[^1].SequenceEqual(first.Levels[^1]), "from the cache");
        File.WriteAllBytes(cached, marked[..50]);
        Check.That(TexturePreparation.Prepare(source, TextureUse.Colour, cache).Levels[^1].SequenceEqual(first.Levels[^1]), "a broken one is made again");
        File.SetLastWriteTimeUtc(source, new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        TexturePreparation.Prepare(source, TextureUse.Colour, cache);
        Check.That(Directory.GetFiles(cache).Length == 2, "a changed source is another");
        TexturePreparation.Prepare(source, TextureUse.Data, cache);
        Check.That(Directory.GetFiles(cache).Length == 2, "numbers are not cached");
    });

    [Test]
    public static void ARecordedFrameIsAPng()
    {
        var picture = Pixels(7, 5, (x, y) => (x * 36, y * 60, (x * y) % 256, x * 20));
        InFolder(folder =>
        {
            string path = Path.Combine(folder, "a.png");
            File.WriteAllBytes(path, FrameRecorder.EncodePng(picture, 7, 5));
            var read = TexturePreparation.Prepare(path, TextureUse.Data);
            Check.That(read.Width == 7 && read.Height == 5, "its size");
            for (int i = 0; i < picture.Length; i++) Check.That(read.Levels[0][i] == (i % 4 == 3 ? 255 : picture[i]), $"byte {i}: opaque, else the same");
        });
    }

    [Test]
    public static void ABumpySurfaceFromAfarIsARoughOne()
    {
        // (r: normal along v, g: roughness, b: occlusion, a: normal along u)
        byte[] Relief(bool bumpy) => Pixels(16, 16, (x, y) => (128, 77, 200, bumpy ? x % 2 == 0 ? 220 : 36 : 128));
        var flat = Decode(MaterialMaps.PrepareRelief(Relief(false), 16, 16).Levels[2], 4, 4);
        var bumpy = Decode(MaterialMaps.PrepareRelief(Relief(true), 16, 16).Levels[2], 4, 4);
        Check.That(Math.Abs(flat[1] - 77) <= 3 && Math.Abs(flat[2] - 200) <= 3 && Math.Abs(flat[3] - 128) <= 3, $"a flat one stays: {flat[1]} {flat[2]} {flat[3]}");
        Check.That(bumpy[1] > 150 && Math.Abs(bumpy[3] - 128) <= 3, $"roughness {bumpy[1]}, leaning {bumpy[3]}");
    }

    [Test]
    public static void MaterialMapsPackIntoTwoWords()
    {
        var maps = new MaterialMaps { Metalness = 1, Depth = .05f, Strength = 1 };
        var (places, numbers) = maps.Pack(6, -1);
        Check.That(places == 7 && (numbers & 255) == 255 && (numbers >> 8 & 255) == 128 && (numbers >> 16 & 255) == 128 && numbers >> 24 == 0, $"{places:x} {numbers:x}");
        (places, _) = maps.Pack(0, 65533);
        Check.That(places == (65534u << 16 | 1), "a place each");
        var bits = MaterialMaps.Bits(0x80000001, 0x7fc00001);
        Check.That(BitConverter.SingleToUInt32Bits(bits.X) == 0x80000001 && BitConverter.SingleToUInt32Bits(bits.Y) == 0x7fc00001, "bit for bit, a NaN's too");
    }

    [Test]
    public static void AFramesUploadsHaveALimit()
    {
        var budget = new UploadBudget { FrameBytes = 100, FrameMilliseconds = 1e6 };
        budget.BeginFrame();
        Check.That(!budget.Spent, "fresh");
        budget.Take(60); Check.That(!budget.Spent, "60 of 100");
        budget.Take(60); Check.That(budget.Spent, "120 of 100");
        budget.BeginFrame(); Check.That(!budget.Spent, "the next frame");
        budget.Lift(); budget.Take(1 << 30); Check.That(!budget.Spent, "lifted");
        budget.FrameMilliseconds = 0;
        budget.BeginFrame(); Check.That(budget.Spent, "no time at all");
    }
}
