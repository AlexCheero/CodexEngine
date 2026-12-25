using System.Buffers.Binary;
using System.Numerics;
using CodexEngine.Typography;
using CodexEngine.Video;

namespace CodexEngine.Tests;

/// <summary>Decoders against plain mathematics: films with random waves and motion, and outlines against points inside them.</summary>
static class RuntimeVideoTests
{
    const int Side = 32;

    sealed class Bits
    {
        readonly List<byte> bytes = [];
        int free;
        public void Put(int value, int count) { for (int i = count - 1; i >= 0; i--) { if (free == 0) { bytes.Add(0); free = 8; } free--; bytes[^1] |= (byte)((value >> i & 1) << free); } }
        public void Put(string bits) { foreach (char c in bits) if (c != ' ') Put(c - '0', 1); }
        public void Start(int code) { free = 0; bytes.AddRange([0, 0, 1, (byte)code]); }
        public byte[] Done() => bytes.ToArray();
    }

    // ---------------------------------------------------------------- the plain way to do it
    /// <summary>A picture's three planes.</summary>
    sealed class Planes { public readonly byte[][] Of = [new byte[Side * Side], new byte[Side * Side / 4], new byte[Side * Side / 4]]; }

    static readonly int[] Zigzag = Enumerable.Range(0, 64).OrderBy(i => i / 8 + i % 8).ThenBy(i => (i / 8 + i % 8) % 2 == 0 ? i % 8 : i / 8).ToArray();

    static double[] Waves(int[] f)
    {
        var to = new double[64];
        for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
            for (int v = 0; v < 8; v++) for (int u = 0; u < 8; u++)
                if (f[v * 8 + u] != 0) to[y * 8 + x] += f[v * 8 + u] * (u == 0 ? Math.Sqrt(.125) : .5) * (v == 0 ? Math.Sqrt(.125) : .5) * Math.Cos((2 * x + 1) * u * Math.PI / 16) * Math.Cos((2 * y + 1) * v * Math.PI / 16);
        return to;
    }

    static int Odd(int v) => v != 0 && (v & 1) == 0 ? v - Math.Sign(v) : v;

    /// <summary>Random levels at a few places, written; and what they stand for.</summary>
    static void Levels(Bits b, Random random, int scale, bool intra, int[] into)
    {
        int at = intra ? 1 : 0;
        for (int k = 0, n = 1 + random.Next(5); k < n; k++)
        {
            int run = random.Next(0, 9), level = random.Next(1, k == 0 && random.Next(4) == 0 ? 200 : 12) * (random.Next(2) == 0 ? 1 : -1);
            if (at + run > 63) break;
            at += run;
            b.Put("000001"); b.Put(run, 6);
            if (Math.Abs(level) < 128) b.Put(level & 255, 8); else if (level > 0) { b.Put(0, 8); b.Put(level, 8); } else { b.Put(128, 8); b.Put(level + 256, 8); }
            int place = Zigzag[at++], quant = intra ? MpegIntra[place] : 16;
            into[place] = Math.Clamp(Odd((intra ? 2 * level : 2 * level + Math.Sign(level)) * scale * quant / 16), -2048, 2047);
        }
        b.Put("10");
    }

    // (the standard's own table, by rows)
    static readonly int[] MpegIntra = [8, 16, 19, 22, 26, 27, 29, 34, 16, 16, 22, 24, 27, 29, 34, 37, 19, 22, 26, 27, 29, 34, 34, 38, 22, 22, 26, 27, 29, 34, 37, 40, 22, 26, 27, 29, 32, 35, 40, 48, 26, 27, 29, 32, 35, 40, 48, 58, 26, 27, 29, 34, 38, 46, 56, 69, 27, 29, 35, 38, 46, 56, 69, 83];

    static (byte[] Plane, int X, int Y, int Width) Block(Planes p, int mx, int my, int block) => block < 4 ? (p.Of[0], mx * 16 + (block & 1) * 8, my * 16 + (block >> 1) * 8, Side) : (p.Of[block - 3], mx * 8, my * 8, Side / 2);

    static void Lay(Planes p, int mx, int my, int block, int[] f, bool add)
    {
        var (plane, x0, y0, width) = Block(p, mx, my, block); var waves = Waves(f);
        for (int i = 0; i < 64; i++) { ref byte to = ref plane[(y0 + i / 8) * width + x0 + i % 8]; to = (byte)Math.Clamp((int)Math.Round(waves[i]) + (add ? to : 0), 0, 255); }
    }

    static int Moved(byte[] from, int width, int x2, int y2)
    {
        int x = x2 >> 1, y = y2 >> 1, dx = x2 & 1, dy = y2 & 1; int At(int a, int b) => from[b * width + a];
        return (dx, dy) switch { (0, 0) => At(x, y), (1, 0) => At(x, y) + At(x + 1, y) + 1 >> 1, (0, 1) => At(x, y) + At(x, y + 1) + 1 >> 1, _ => At(x, y) + At(x + 1, y) + At(x, y + 1) + At(x + 1, y + 1) + 2 >> 2 };
    }

    static void Predict(Planes to, int mx, int my, Planes ahead, (int H, int V) a, Planes behind, (int H, int V) b)
    {
        for (int plane = 0; plane < 3; plane++)
        {
            int size = plane == 0 ? 16 : 8, width = plane == 0 ? Side : Side / 2;
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                int One(Planes from, (int H, int V) by) => Moved(from.Of[plane], width, (mx * size + x) * 2 + (plane == 0 ? by.H : by.H / 2), (my * size + y) * 2 + (plane == 0 ? by.V : by.V / 2));
                int v = ahead != null && behind != null ? One(ahead, a) + One(behind, b) + 1 >> 1 : ahead != null ? One(ahead, a) : One(behind, b);
                to.Of[plane][(my * size + y) * width + mx * size + x] = (byte)v;
            }
        }
    }

    // ---------------------------------------------------------------- the film
    static void Head(Bits b, int number, int kind, int code)
    {
        b.Start(0); b.Put(number, 10); b.Put(kind, 3); b.Put(0xffff, 16);
        if (kind > 1) { b.Put(0, 1); b.Put(code, 3); }
        if (kind > 2) { b.Put(0, 1); b.Put(code, 3); }
        b.Put(0, 1);
    }

    static readonly string[] Codes = ["1", "01", "001", "0001", "000011", "0000101", "0000100", "0000011"];
    /// <summary>A step of a motion vector; with code 2 its last bit follows.</summary>
    static void Step(Bits b, int by, int code)
    {
        if (by == 0) { b.Put("1"); return; }
        int far = Math.Abs(by) - 1, size = code - 1;
        b.Put(Codes[(far >> size) + 1]); b.Put(by < 0 ? 1 : 0, 1); if (size > 0) b.Put(far & 1, 1);
    }

    static Planes Whole(Bits b, Random random, int number)
    {
        var made = new Planes(); Head(b, number, 1, 0);
        for (int my = 0; my < 2; my++)
        {
            int scale = random.Next(1, 12); b.Start(my + 1); b.Put(scale, 5); b.Put(0, 1);
            var dc = new[] { 128, 128, 128 };
            for (int mx = 0; mx < 2; mx++)
            {
                b.Put("1 1");
                for (int block = 0; block < 6; block++)
                {
                    int plane = Math.Max(0, block - 3), by = random.Next(-15, 16);
                    if (dc[plane] + by is < 70 or > 190) by = -by;
                    int size = 0; while (Math.Abs(by) >> size != 0) size++;
                    b.Put(plane == 0 ? new[] { "100", "00", "01", "101", "110" }[size] : new[] { "00", "01", "10", "110", "1110" }[size]); if (size > 0) b.Put(by > 0 ? by : by + (1 << size) - 1, size);
                    dc[plane] += by;
                    var f = new int[64]; f[0] = dc[plane] * 8;
                    if (random.Next(4) == 0) b.Put("10"); else Levels(b, random, scale, true, f);
                    Lay(made, mx, my, block, f, false);
                }
            }
        }
        return made;
    }

    static Planes Leaning(Bits b, Random random, int number, Planes ahead, Planes behind)
    {
        bool both = behind != null; int code = random.Next(1, 3), reach = code == 1 ? 7 : 14;
        var made = new Planes(); Head(b, number, both ? 3 : 2, code);
        for (int my = 0; my < 2; my++)
        {
            int scale = random.Next(1, 12); b.Start(my + 1); b.Put(scale, 5); b.Put(0, 1);
            (int H, int V) a = default, c = default;
            for (int mx = 0; mx < 2; mx++)
            {
                (int, int) Go((int H, int V) from)
                {
                    // (within the picture, a half further too)
                    int H() { while (true) { int h = from.H + random.Next(-reach, reach + 1); if (mx * 32 + h is >= 0 and <= 32) return h; if (from.H == 0 || random.Next(50) == 0 && mx * 32 + from.H is >= 0 and <= 32) return from.H; } }
                    int V() { while (true) { int v = from.V + random.Next(-reach, reach + 1); if (my * 32 + v is >= 0 and <= 32) return v; if (random.Next(50) == 0) return from.V; } }
                    var to = (H(), V()); Step(b, to.Item1 - from.H, code); Step(b, to.Item2 - from.V, code); return to;
                }
                b.Put("1");
                bool coded = random.Next(2) == 0; int way = both ? random.Next(3) : 0;
                b.Put(!both ? coded ? "1" : "001" : way == 0 ? coded ? "0011" : "0010" : way == 1 ? coded ? "011" : "010" : coded ? "11" : "10");
                if (way != 1) a = Go(a); if (way != 0) c = Go(c);
                Predict(made, mx, my, way != 1 ? ahead : null, a, way != 0 ? behind : null, c);
                if (!coded) continue;
                b.Put("111");
                for (int block = 0; block < 4; block++) { var f = new int[64]; Levels(b, random, scale, false, f); Lay(made, mx, my, block, f, true); }
            }
        }
        return made;
    }

    static byte[] Packet(double time, byte[] data)
    {
        var b = new Bits(); b.Start(0xE0); b.Put(data.Length + 5, 16); long clock = (long)Math.Round(time * 90000);
        b.Put(2, 4); b.Put((int)(clock >> 30) & 7, 3); b.Put(1, 1); b.Put((int)(clock >> 15) & 0x7fff, 15); b.Put(1, 1); b.Put((int)clock & 0x7fff, 15); b.Put(1, 1);
        return [.. b.Done(), .. data];
    }

    [Test]
    public static void PicturesAreWhatTheStandardMakesOfThem()
    {
        for (int seed = 0; seed < 25; seed++)
        {
            var random = new Random(seed); var film = new List<byte>(); var pack = new Bits();
            pack.Start(0xBA); pack.Put(2, 4); pack.Put(0, 3); pack.Put(1, 1); pack.Put(0, 15); pack.Put(1, 1); pack.Put(0, 15); pack.Put(1, 1); pack.Put(1, 1); pack.Put(1000, 22); pack.Put(1, 1); film.AddRange(pack.Done());
            var b = new Bits(); b.Start(0xB3); b.Put(Side, 12); b.Put(Side, 12); b.Put(1, 4); b.Put(3, 4); b.Put(0x3ffff, 18); b.Put(1, 1); b.Put(20, 10); b.Put(0, 3);
            // Read in the order I P B B, seen as I B B P: one leaning on both sides comes after them.
            var i = Whole(b, random, 0); film.AddRange(Packet(0, b.Done()));
            b = new(); var p = Leaning(b, random, 3, i, null); film.AddRange(Packet(.04, b.Done()));
            b = new(); var b1 = Leaning(b, random, 1, i, p); film.AddRange(Packet(.08, b.Done())); b = new(); var b2 = Leaning(b, random, 2, i, p); film.AddRange(Packet(.12, b.Done()));
            film.AddRange(new byte[] { 0, 0, 1, 0xB9 }); film.AddRange(new byte[32]);
            using var read = new MpegFile(new MemoryStream(film.ToArray()));
            int number = 0;
            foreach (var (what, wanted) in new[] { ("whole", i), ("between", b1), ("between, the second", b2), ("leaning on it", p) })
            {
                Check.That(read.ReadPicture(), $"{seed}: picture {number} is there"); number++;
                read.Picture(out var y, out var cb, out var cr);
                // (its transform is of whole numbers: a step or two off, and what leans on it is off by as much more)
                int most = what == "whole" ? 2 : 5; double sum = 0;
                for (int plane = 0; plane < 3; plane++)
                {
                    var came = plane == 0 ? y : plane == 1 ? cb : cr;
                    for (int at = 0; at < came.Length; at++) { int off = Math.Abs(came[at] - wanted.Of[plane][at]); sum += off; Check.That(off <= most, $"{seed}: the {what} picture, plane {plane} at {at % (plane == 0 ? 32 : 16)}, {at / (plane == 0 ? 32 : 16)}: {came[at]}, not {wanted.Of[plane][at]}"); }
                }
                Check.That(sum / (Side * Side * 1.5) < .8, $"{seed}: the {what} picture is off by {sum / (Side * Side * 1.5):F2} on the whole");
            }
            Check.That(!read.ReadPicture(), "and no more");
        }
    }

    // ---------------------------------------------------------------- fonts
    static byte[] Words(params int[] words) { var to = new byte[words.Length * 2]; for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteInt16BigEndian(to.AsSpan(i * 2), (short)words[i]); return to; }

    /// <summary>One contour with every point in full words.</summary>
    static byte[] Outline(params (int X, int Y, bool On)[][] contours)
    {
        var all = contours.SelectMany(c => c).ToArray(); var bytes = new List<byte>(Words(contours.Length, all.Min(p => p.X), all.Min(p => p.Y), all.Max(p => p.X), all.Max(p => p.Y)));
        int end = -1; foreach (var c in contours) bytes.AddRange(Words(end += c.Length));
        bytes.AddRange(Words(0)); foreach (var p in all) bytes.Add((byte)(p.On ? 1 : 0));
        int was = 0; foreach (var p in all) { bytes.AddRange(Words(p.X - was)); was = p.X; }
        was = 0; foreach (var p in all) { bytes.AddRange(Words(p.Y - was)); was = p.Y; }
        while (bytes.Count % 4 != 0) bytes.Add(0);
        return bytes.ToArray();
    }

    static byte[] Font(byte[][] glyphs, byte[] map, byte[] kern = null, bool longPlaces = true)
    {
        var glyf = glyphs.SelectMany(g => g).ToArray(); var places = new List<byte>(); int at = 0;
        foreach (var g in glyphs.Append([])) { if (longPlaces) { var w = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(w, at); places.AddRange(w); } else places.AddRange(Words(at / 2)); at += g.Length; }
        var head = new byte[54]; Words(1000).CopyTo(head, 18); Words(longPlaces ? 1 : 0).CopyTo(head, 50);
        var hhea = new byte[36]; Words(800, -200, 50).CopyTo(hhea, 4); Words(2).CopyTo(hhea, 34); var maxp = new byte[6]; Words(glyphs.Length).CopyTo(maxp, 4);
        var tables = new List<(string Name, byte[] Data)> { ("cmap", map), ("glyf", glyf), ("head", head), ("hhea", hhea), ("hmtx", Words(500, 0, 700, 0)), ("loca", places.ToArray()), ("maxp", maxp) };
        if (kern != null) tables.Add(("kern", kern));
        var file = new List<byte> { 0, 1, 0, 0 }; file.AddRange(Words(tables.Count, 0, 0, 0)); int place = 12 + tables.Count * 16;
        foreach (var (name, data) in tables) { file.AddRange(name.Select(c => (byte)c)); var w = new byte[12]; BinaryPrimitives.WriteInt32BigEndian(w.AsSpan(4), place); BinaryPrimitives.WriteInt32BigEndian(w.AsSpan(8), data.Length); file.AddRange(w); place += data.Length; }
        foreach (var (_, data) in tables) file.AddRange(data);
        return file.ToArray();
    }

    /// <summary>All of Unicode in groups: first character, last, first glyph.</summary>
    static byte[] Groups(params (int First, int Last, int Glyph)[] groups)
    {
        var bytes = new List<byte>(Words(0, 1, 3, 10, 0, 12, 12, 0)); void Long(int v) { var w = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(w, v); bytes.AddRange(w); }
        Long(16 + groups.Length * 12); Long(0); Long(groups.Length); foreach (var g in groups) { Long(g.First); Long(g.Last); Long(g.Glyph); }
        return bytes.ToArray();
    }

    /// <summary>Segments of the first 65536 characters, one of them by a list of glyphs.</summary>
    static byte[] Segments() => [.. Words(0, 1, 3, 1, 0, 12), .. Words(4, 0, 0, 6, 0, 0, 0), .. Words(0x43, 0x52, -1), .. Words(0), .. Words(0x41, 0x50, -1), .. Words(1 - 0x41, 0, 1), .. Words(0, 4, 0), .. Words(3, 0, 1)];

    [Test]
    public static void CharactersHaveTheirGlyphs()
    {
        byte[][] glyphs = [[], Outline([(0, 0, true), (100, 0, true), (100, 100, true)]), Outline([(0, 0, true), (300, 0, true), (0, 200, true)]), Outline([(0, 0, true), (9, 0, true), (0, 9, true)])];
        var font = new TrueTypeFont(Font(glyphs, Groups((0x41, 0x42, 1), (0x100, 0x100, 3), (0x1F600, 0x1F6FF, 2)), [.. Words(0, 1, 0, 14 + 12, 1, 2, 0, 0, 0), .. Words(1, 1, -40), .. Words(1, 2, 25)]));
        Check.That(font.GlyphCount == 4 && font.UnitsPerEm == 1000 && font.LineGap == 50, "its head");
        foreach (var (c, g) in new[] { (0x40, 0), (0x41, 1), (0x42, 2), (0x43, 0), (0x100, 3), (0xffff, 0), (0x1F600, 2), (0x1F601, 3), (0x1F602, 0), (0x10ffff, 0) }) Check.That(font.Glyph(c) == g, $"U+{c:X} is glyph {font.Glyph(c)}, not {g}");
        Check.That(font.Kerning(1, 1) == -40 && font.Kerning(1, 2) == 25 && font.Kerning(2, 1) == 0 && font.Advance(0) == 500 && font.Advance(3) == 700, "between two, and after the last width the last");
        Check.That(font.Bounds(2, out int l, out int b, out int r, out int t) && (l, b, r, t) == (0, 0, 300, 200) && !font.Bounds(0, out _, out _, out _, out _), "their boxes");
        font = new TrueTypeFont(Font(glyphs, Segments(), longPlaces: false));
        foreach (var (c, g) in new[] { (0x40, 0), (0x41, 1), (0x43, 3), (0x44, 0), (0x50, 3), (0x51, 0), (0x52, 1), (0x53, 0), (0xffff, 0), (0x1F600, 0) }) Check.That(font.Glyph(c) == g, $"by segments U+{c:X} is glyph {font.Glyph(c)}, not {g}");
        Check.That(font.Bounds(2, out _, out _, out r, out _) && r == 300 && font.Kerning(1, 1) == 0, "short places");
        var whole = Font(glyphs, Segments());
        for (int cut = 0; cut < 200; cut += 7) { bool refused = false; try { _ = new TrueTypeFont(whole[..cut]); } catch (InvalidDataException) { refused = true; } Check.That(refused, $"cut at {cut}"); }
    }

    /// <summary>What a pixel is covered by is the share of points in it that lie inside the outline.</summary>
    [Test]
    public static void OutlinesCoverWhatIsInsideThem()
    {
        var random = new Random(8);
        const int Pixels = 24, Fine = 16;
        for (int round = 0; round < 40; round++)
        {
            // (curves are drawn as lines within a tenth of a pixel of them; the points tell a share to about a fortieth)
            bool straight = round % 4 < 2; float most = straight ? .03f : .12f;
            // A star about the middle, some of its points off the line: never crossing itself (enough points that no side comes near the hole).
            (int, int, bool)[] Star(float size, bool back)
            {
                int n = random.Next(7, 13); var list = Enumerable.Range(0, n).Select(i => { float turn = (i + random.NextSingle() * .5f) * MathF.Tau / n, far = size * (.7f + random.NextSingle() * .3f); return ((int)(500 + far * MathF.Cos(turn)), (int)(500 + far * MathF.Sin(turn)), straight || random.Next(3) > 0); }).ToArray();
                if (back) Array.Reverse(list); return list;
            }
            var outline = new[] { Star(450, false), Star(120, true) };
            // Drawn alone, or as a part made half as large and moved.
            bool part = round % 2 == 1;
            byte[] composite = [.. Words(-1, 0, 0, 1000, 1000), .. Words(1 | 2 | 8, 1, 250, 100, 8192), 0, 0];
            var font = new TrueTypeFont(Font([[], Outline(outline), composite], Groups((65, 66, 1))));
            var pixels = new byte[Pixels * Pixels]; float scale = Pixels / 1000f;
            new TrueTypeFont.Painter().Paint(font, part ? 2 : 1, scale, new Vector2(0, Pixels), Pixels, Pixels, pixels);
            var lines = outline.SelectMany(Lines).Select(s => part ? (s.A * .5f + new Vector2(250, 100), s.B * .5f + new Vector2(250, 100)) : s).ToArray();
            double sum = 0;
            for (int y = 0; y < Pixels; y++) for (int x = 0; x < Pixels; x++)
            {
                int inside = 0;
                for (int k = 0; k < Fine * Fine; k++)
                {
                    var at = new Vector2(x + (k % Fine + .5f) / Fine, Pixels - y - (k / Fine + .5f) / Fine) / scale; int winding = 0;
                    foreach (var (a, b) in lines) if (a.Y <= at.Y != b.Y <= at.Y && a.X + (at.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X) > at.X) winding += a.Y < b.Y ? 1 : -1;
                    if (winding != 0) inside++;
                }
                float off = MathF.Abs(pixels[y * Pixels + x] / 255f - inside / (float)(Fine * Fine)); sum += off;
                Check.That(off < most, $"outline {round}, pixel {x}, {y}: {pixels[y * Pixels + x] / 255f}, not {inside / (float)(Fine * Fine)}");
            }
            Check.That(sum / Pixels / Pixels < .01, "and hardly off on the whole");
        }

        static IEnumerable<(Vector2 A, Vector2 B)> Lines((int X, int Y, bool On)[] contour)
        {
            // The points on the line between two off it put in, begun at one that is on it.
            var full = new List<(Vector2 P, bool On)>();
            for (int i = 0; i < contour.Length; i++)
            {
                var (x, y, on) = contour[i]; var (nx, ny, nextOn) = contour[(i + 1) % contour.Length];
                full.Add((new(x, y), on)); if (!on && !nextOn) full.Add((new Vector2(x + nx, y + ny) / 2, true));
            }
            int first = full.FindIndex(p => p.On); full = [.. full[first..], .. full[..first]]; full.Add(full[0]);
            for (int i = 0; i + 1 < full.Count;)
            {
                if (full[i + 1].On) { yield return (full[i].P, full[i + 1].P); i++; continue; }
                var (a, b, c) = (full[i].P, full[i + 1].P, full[i + 2].P); var from = a;
                for (int k = 1; k <= 24; k++) { float t = k / 24f; var to = a * (1 - t) * (1 - t) + b * 2 * t * (1 - t) + c * t * t; yield return (from, to); from = to; }
                i += 2;
            }
        }
    }
}
