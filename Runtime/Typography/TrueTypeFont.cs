using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace CodexEngine.Typography;

/// <summary>
/// A TrueType font file (.ttf, .ttc): which glyph a character has, its widths, and its outline drawn as coverage. Outlines of
/// the OpenType kind (.otf with a CFF table) are not read: convert such a font to TrueType. Its hinting programs, and its tables of
/// joined letters and placed marks (GSUB, GPOS), are left aside. Read only once made, so threads may share it.
/// </summary>
public sealed class TrueTypeFont
{
    readonly byte[] data;
    readonly int glyf, loca, hmtx, cmap, cmapFormat, kern, kernPairs, wideMetrics;
    readonly bool longLoca;
    public int GlyphCount { get; }
    /// <summary>The font's own units in an em, and its line's height above and below the baseline and its extra gap, in them.</summary>
    public int UnitsPerEm { get; }
    public int Ascent { get; }
    public int Descent { get; }
    public int LineGap { get; }

    public static TrueTypeFont Load(string path, int face = 0) => new(File.ReadAllBytes(path), face, Path.GetFileName(path));

    public TrueTypeFont(byte[] data, int face = 0, string name = "font")
    {
        this.data = data;
        try
        {
            int start = 0;
            if (U32(0) == 0x74746366) { if ((uint)face >= U32(8)) throw new InvalidDataException($"{name} has no face {face}"); start = (int)U32(12 + face * 4); }
            int count = U16(start + 4), head = 0, hhea = 0, maxp = 0, map = 0, kerning = 0;
            for (int i = 0; i < count; i++)
            {
                int record = start + 12 + i * 16, at = (int)U32(record + 8);
                switch (U32(record))
                {
                    case 0x68656164: head = at; break;
                    case 0x68686561: hhea = at; break;
                    case 0x6D617870: maxp = at; break;
                    case 0x636D6170: map = at; break;
                    case 0x676C7966: glyf = at; break;
                    case 0x6C6F6361: loca = at; break;
                    case 0x686D7478: hmtx = at; break;
                    case 0x6B65726E: kerning = at; break;
                }
            }
            if (glyf == 0 || loca == 0) throw new InvalidDataException($"{name} has no TrueType outlines (an .otf with CFF ones has to be converted)");
            if (head == 0 || hhea == 0 || maxp == 0 || map == 0 || hmtx == 0) throw new InvalidDataException($"{name} is no complete font");
            UnitsPerEm = U16(head + 18); longLoca = U16(head + 50) != 0;
            Ascent = S16(hhea + 4); Descent = -S16(hhea + 6); LineGap = S16(hhea + 8); wideMetrics = U16(hhea + 34);
            GlyphCount = U16(maxp + 4);
            if (UnitsPerEm == 0 || wideMetrics == 0) throw new InvalidDataException($"{name} is no complete font");
            // The table of all of Unicode where there is one, else that of its first 65536 characters.
            int best = 0;
            for (int i = 0; i < U16(map + 2); i++)
            {
                int record = map + 4 + i * 8, platform = U16(record), at = map + (int)U32(record + 4), format = U16(at);
                if (platform is not (0 or 3) || platform == 3 && U16(record + 2) is not (0 or 1 or 10) || format is not (4 or 12)) continue;
                int worth = format == 12 ? 3 : platform == 3 && U16(record + 2) == 0 ? 1 : 2;
                if (worth <= best) continue;
                best = worth; cmap = at; cmapFormat = format;
            }
            if (best == 0) throw new InvalidDataException($"{name} has no Unicode character map");
            if (kerning != 0 && U16(kerning) == 0 && U16(kerning + 2) > 0 && U16(kerning + 8) >> 8 == 0) { kern = kerning + 18; kernPairs = U16(kerning + 10); }
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException) { throw new InvalidDataException($"{name} is cut off or no font", e); }
    }

    ushort U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
    short S16(int at) => BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(at));
    uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));

    /// <summary>The glyph of a character; 0: the font has none.</summary>
    public int Glyph(int codepoint)
    {
        if (cmapFormat == 12)
        {
            int low = 0, high = (int)U32(cmap + 12) - 1;
            while (low <= high)
            {
                int mid = (low + high) >> 1, at = cmap + 16 + mid * 12;
                if (codepoint < U32(at)) high = mid - 1;
                else if (codepoint > U32(at + 4)) low = mid + 1;
                else return Valid((int)U32(at + 8) + codepoint - (int)U32(at));
            }
            return 0;
        }
        if (codepoint > 0xFFFF) return 0;
        int segments = U16(cmap + 6) >> 1, ends = cmap + 14, starts = ends + segments * 2 + 2, deltas = starts + segments * 2, offsets = deltas + segments * 2;
        int from = 0, to = segments - 1;
        while (from < to) { int mid = (from + to) >> 1; if (U16(ends + mid * 2) < codepoint) from = mid + 1; else to = mid; }
        if (from >= segments || U16(starts + from * 2) > codepoint || U16(ends + from * 2) < codepoint) return 0;
        int offset = U16(offsets + from * 2), delta = U16(deltas + from * 2);
        if (offset == 0) return Valid(codepoint + delta & 0xFFFF);
        int glyph = U16(offsets + from * 2 + offset + (codepoint - U16(starts + from * 2)) * 2);
        return glyph == 0 ? 0 : Valid(glyph + delta & 0xFFFF);
    }

    int Valid(int glyph) => (uint)glyph < (uint)GlyphCount ? glyph : 0;

    /// <summary>How far the pen goes on, in the font's units.</summary>
    public int Advance(int glyph) => U16(hmtx + Math.Min(glyph, wideMetrics - 1) * 4);

    /// <summary>What to add between two glyphs, in the font's units (its older kern table only).</summary>
    public int Kerning(int left, int right)
    {
        uint pair = (uint)(left << 16 | right);
        int low = 0, high = kernPairs - 1;
        while (low <= high)
        {
            int mid = (low + high) >> 1; uint at = U32(kern + mid * 6);
            if (at == pair) return S16(kern + mid * 6 + 4);
            if (at < pair) low = mid + 1; else high = mid - 1;
        }
        return 0;
    }

    int Outline(int glyph)
    {
        long at = longLoca ? U32(loca + glyph * 4) : U16(loca + glyph * 2) * 2, end = longLoca ? U32(loca + glyph * 4 + 4) : U16(loca + glyph * 2 + 2) * 2;
        return end > at && glyf + end <= data.Length ? glyf + (int)at : -1;
    }

    /// <summary>The box a glyph fills, in the font's units, up being positive; false: it is empty (a space).</summary>
    public bool Bounds(int glyph, out int left, out int bottom, out int right, out int top)
    {
        left = bottom = right = top = 0;
        int at = Outline(glyph);
        if (at < 0) return false;
        (left, bottom, right, top) = (S16(at + 2), S16(at + 4), S16(at + 6), S16(at + 8));
        return right > left && top > bottom;
    }

    /// <summary>Draws outlines as how much of each pixel they cover. Its buffers are kept; one serves one thread.</summary>
    public sealed class Painter
    {
        float[] cover = [];
        int width, height, stride;
        Vector2[] points = new Vector2[256];
        bool[] on = new bool[256];

        /// <summary>
        /// Draws a glyph into <paramref name="pixels"/> (a byte each, <paramref name="width"/> a row). The font's point (0, 0) falls on
        /// <paramref name="origin"/>, y down; <paramref name="scale"/> is pixels to a unit of the font.
        /// </summary>
        public void Paint(TrueTypeFont font, int glyph, float scale, Vector2 origin, int width, int height, Span<byte> pixels)
        {
            (this.width, this.height, stride) = (width, height, width + 2);
            if (cover.Length < stride * height) cover = new float[stride * height * 2];
            Array.Clear(cover, 0, stride * height);
            Add(font, glyph, new Matrix3x2(scale, 0, 0, -scale, origin.X, origin.Y), 0);
            for (int y = 0; y < height; y++)
            {
                float sum = 0;
                for (int x = 0; x < width; x++) { sum += cover[y * stride + x]; pixels[y * width + x] = (byte)(MathF.Min(MathF.Abs(sum), 1) * 255 + .5f); }
            }
        }

        void Add(TrueTypeFont font, int glyph, Matrix3x2 place, int depth)
        {
            int at = font.Outline(glyph);
            if (at < 0 || depth > 6) return;
            int contours = font.S16(at);
            at += 10;
            if (contours < 0) { Composite(font, at, place, depth); return; }
            if (contours == 0) return;
            int ends = at, count = font.U16(at + contours * 2 - 2) + 1;
            at += contours * 2;
            at += 2 + font.U16(at);
            if (points.Length < count) { points = new Vector2[count * 2]; on = new bool[count * 2]; }
            // The flags run-length packed, then all x, then all y, each a step from the last.
            int flags = at, wide = 0;
            for (int i = 0; i < count;)
            {
                byte flag = font.data[at++];
                int times = (flag & 8) != 0 ? font.data[at++] + 1 : 1;
                for (; times > 0 && i < count; times--, i++) wide += (flag & 2) != 0 ? 1 : (flag & 16) != 0 ? 0 : 2;
            }
            int xs = at, ys = at + wide, x = 0, y = 0;
            at = flags;
            for (int i = 0; i < count;)
            {
                byte flag = font.data[at++];
                int times = (flag & 8) != 0 ? font.data[at++] + 1 : 1;
                for (; times > 0 && i < count; times--, i++)
                {
                    if ((flag & 2) != 0) x += (flag & 16) != 0 ? font.data[xs++] : -font.data[xs++];
                    else if ((flag & 16) == 0) { x += font.S16(xs); xs += 2; }
                    if ((flag & 4) != 0) y += (flag & 32) != 0 ? font.data[ys++] : -font.data[ys++];
                    else if ((flag & 32) == 0) { y += font.S16(ys); ys += 2; }
                    points[i] = Vector2.Transform(new Vector2(x, y), place);
                    on[i] = (flag & 1) != 0;
                }
            }
            for (int c = 0, first = 0; c < contours; c++)
            {
                int last = font.U16(ends + c * 2);
                if (last < first || last >= count) return;
                Contour(first, last);
                first = last + 1;
            }
        }

        /// <summary>A glyph made of others, each moved and scaled.</summary>
        void Composite(TrueTypeFont font, int at, Matrix3x2 place, int depth)
        {
            int flags;
            do
            {
                flags = font.U16(at);
                int part = font.U16(at + 2);
                at += 4;
                float dx, dy;
                if ((flags & 1) != 0) { dx = font.S16(at); dy = font.S16(at + 2); at += 4; } else { dx = (sbyte)font.data[at]; dy = (sbyte)font.data[at + 1]; at += 2; }
                // (placed by matching two points instead of by an offset: hardly any font does it, and it stays where it is)
                if ((flags & 2) == 0) dx = dy = 0;
                float a = 1, b = 0, c = 0, d = 1;
                if ((flags & 8) != 0) { a = d = font.S16(at) / 16384f; at += 2; }
                else if ((flags & 0x40) != 0) { a = font.S16(at) / 16384f; d = font.S16(at + 2) / 16384f; at += 4; }
                else if ((flags & 0x80) != 0) { a = font.S16(at) / 16384f; b = font.S16(at + 2) / 16384f; c = font.S16(at + 4) / 16384f; d = font.S16(at + 6) / 16384f; at += 8; }
                if (part < font.GlyphCount) Add(font, part, new Matrix3x2(a, b, c, d, dx, dy) * place, depth + 1);
            }
            while ((flags & 0x20) != 0);
        }

        /// <summary>A closed run of points: lines between those on the outline, curves about those off it, with a point on it halfway between two off it.</summary>
        void Contour(int first, int last)
        {
            if (last - first < 1) return;
            var start = on[first] ? points[first] : on[last] ? points[last] : (points[first] + points[last]) / 2;
            var from = start; var about = Vector2.Zero; bool bent = false;
            for (int i = first; i <= last; i++)
            {
                var point = points[i];
                if (on[i])
                {
                    if (bent) Curve(from, about, point); else Line(from, point);
                    from = point; bent = false;
                }
                else
                {
                    if (bent) { var middle = (about + point) / 2; Curve(from, about, middle); from = middle; }
                    about = point; bent = true;
                }
            }
            if (bent) Curve(from, about, start); else Line(from, start);
        }

        void Curve(Vector2 a, Vector2 b, Vector2 c)
        {
            // (as many lines as keep within a tenth of a pixel of it)
            int parts = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt((a - 2 * b + c).Length() * 2.5f)), 1, 32);
            var from = a;
            for (int i = 1; i <= parts; i++)
            {
                float t = i / (float)parts;
                var to = Vector2.Lerp(Vector2.Lerp(a, b, t), Vector2.Lerp(b, c, t), t);
                Line(from, to);
                from = to;
            }
        }

        /// <summary>
        /// Adds a line's part of the coverage: in each row it crosses, what the pixels from it to the right gain or lose; summed along
        /// the row afterwards that is the signed area inside.
        /// </summary>
        void Line(Vector2 a, Vector2 b)
        {
            if (a.Y == b.Y) return;
            float way = 1;
            if (a.Y > b.Y) { (a, b) = (b, a); way = -1; }
            float slope = (b.X - a.X) / (b.Y - a.Y), x = a.X;
            if (a.Y < 0) x -= a.Y * slope;
            int bottom = Math.Min(height, (int)MathF.Ceiling(b.Y));
            for (int y = Math.Max(0, (int)a.Y); y < bottom; y++)
            {
                float part = MathF.Min(y + 1, b.Y) - MathF.Max(y, a.Y), next = x + slope * part, d = part * way;
                float left = Math.Clamp(MathF.Min(x, next), 0, width), right = Math.Clamp(MathF.Max(x, next), 0, width);
                int row = y * stride, first = (int)left, end = (int)MathF.Ceiling(right);
                if (end <= first + 1)
                {
                    float middle = (left + right) / 2 - first;
                    cover[row + first] += d - d * middle;
                    cover[row + first + 1] += d * middle;
                }
                else
                {
                    float s = 1 / (right - left), inLeft = left - first, a0 = .5f * s * (1 - inLeft) * (1 - inLeft), inRight = right - end + 1, am = .5f * s * inRight * inRight;
                    cover[row + first] += d * a0;
                    if (end == first + 2) cover[row + first + 1] += d * (1 - a0 - am);
                    else
                    {
                        float a1 = s * (1.5f - inLeft);
                        cover[row + first + 1] += d * (a1 - a0);
                        for (int i = first + 2; i < end - 1; i++) cover[row + i] += d * s;
                        float a2 = a1 + (end - first - 3) * s;
                        cover[row + end - 1] += d * (1 - a2 - am);
                    }
                    cover[row + end] += d * am;
                }
                x = next;
            }
        }
    }
}
