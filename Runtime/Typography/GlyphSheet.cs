using System;
using System.Collections.Generic;
using System.Numerics;

namespace CodexEngine.Typography;

/// <summary>Where a glyph is on its <see cref="GlyphSheet"/>, and how to draw it from the pen's place at the top of the line, in pixels.</summary>
public struct SheetGlyph
{
    public short Page, X, Y, Width, Height, OffsetX, OffsetY;
    /// <summary>A mark: it stands on the letter before it and has no width of its own.</summary>
    public bool IsMark;
    public float Advance;
}

/// <summary>How the glyphs of a <see cref="GlyphSheet"/> are painted.</summary>
public record struct GlyphStyle(float Size, int Outline = 0, bool Bold = false, bool Premultiplied = true);

/// <summary>
/// Glyphs painted as they are first asked for, on pages of pixels a renderer copies to its textures. A character is looked for
/// in each font of the list in turn, so a Latin face can be followed by an Arabic and a Chinese one; one that none has shows
/// as '?'. Painting allocates only when a page or the table of glyphs grows.
/// </summary>
public sealed class GlyphSheet
{
    /// <summary>A page's pixels (red in the lowest byte), and the rows changed since they were last taken.</summary>
    public sealed class Page
    {
        public readonly uint[] Pixels;
        public int ChangedFrom, ChangedTo;
        internal int Row, X, Tallest;
        internal Page(int size) => Pixels = new uint[size * size];
    }

    readonly IReadOnlyList<TrueTypeFont> fonts;
    readonly Dictionary<int, SheetGlyph> glyphs = [];
    readonly List<Page> pages = [];
    readonly TrueTypeFont.Painter painter = new();
    byte[] coverage = [], widened = [];
    public GlyphStyle Style { get; }
    public int PageSize { get; }
    /// <summary>From the top of a line to its baseline, and to the next line, in pixels: of the first font.</summary>
    public int Baseline { get; }
    public int LineHeight { get; }
    public IReadOnlyList<Page> Pages => pages;

    /// <param name="pageSize">A page's width and height in pixels.</param>
    public GlyphSheet(IReadOnlyList<TrueTypeFont> fonts, GlyphStyle style, int pageSize = 512)
    {
        if (fonts.Count == 0) throw new ArgumentException("a glyph sheet needs a font");
        this.fonts = fonts; Style = style; PageSize = pageSize;
        float scale = Scale(fonts[0]);
        Baseline = (int)MathF.Ceiling(fonts[0].Ascent * scale) + style.Outline;
        LineHeight = Baseline + (int)MathF.Ceiling((fonts[0].Descent + fonts[0].LineGap) * scale) + style.Outline;
    }

    float Scale(TrueTypeFont font) => Style.Size / font.UnitsPerEm;

    /// <summary>Whether one of the fonts has the character, or a letter that may stand for it.</summary>
    public bool Has(int codepoint) => Find(codepoint, out _, out _);

    bool Find(int codepoint, out TrueTypeFont font, out int glyph)
    {
        for (int i = 0; i < fonts.Count; i++)
            if ((glyph = (font = fonts[i]).Glyph(codepoint)) != 0) return true;
        // (an Arabic font may have its letters without the forms Unicode keeps for old programs: the plain letter is better than none)
        if (codepoint is >= 0xFB50 and <= 0xFFFF && TextFlow.Plain((char)codepoint) is var letter and not '\0') return Find(letter, out font, out glyph);
        font = null; glyph = 0;
        return false;
    }

    /// <summary>Room between two characters beyond their widths, in pixels.</summary>
    public float Kerning(int left, int right)
    {
        for (int i = 0; i < fonts.Count; i++)
        {
            int a = fonts[i].Glyph(left);
            if (a == 0) continue;
            int b = fonts[i].Glyph(right);
            return b == 0 ? 0 : fonts[i].Kerning(a, b) * Scale(fonts[i]);
        }
        return 0;
    }

    /// <summary>A character's glyph, painted now if this is the first time.</summary>
    public SheetGlyph Glyph(int codepoint)
    {
        if (glyphs.TryGetValue(codepoint, out var known)) return known;
        var made = default(SheetGlyph);
        if (Find(codepoint, out var font, out int glyph)) made = Paint(font, glyph, codepoint <= 0xFFFF && TextFlow.IsMark((char)codepoint));
        else if (codepoint != '?' && codepoint > ' ') made = Glyph('?');
        glyphs[codepoint] = made;
        return made;
    }

    SheetGlyph Paint(TrueTypeFont font, int glyph, bool mark)
    {
        float scale = Scale(font);
        var made = new SheetGlyph { Advance = mark ? 0 : font.Advance(glyph) * scale + (Style.Bold ? 1 : 0), IsMark = mark };
        if (!font.Bounds(glyph, out int l, out int b, out int r, out int t)) return made;
        int border = Style.Outline, left = (int)MathF.Floor(l * scale) - border, top = (int)MathF.Floor(-t * scale) - border;
        int width = (int)MathF.Ceiling(r * scale) + border + (Style.Bold ? 1 : 0) - left, height = (int)MathF.Ceiling(-b * scale) + border - top;
        // (one larger than a page is cut)
        width = Math.Min(width, PageSize - 2); height = Math.Min(height, PageSize - 2);
        if (coverage.Length < width * height) { coverage = new byte[width * height * 2]; widened = new byte[width * height * 2]; }
        painter.Paint(font, glyph, scale, new Vector2(-left, -top), width, height, coverage);
        if (Style.Bold)
            for (int y = 0; y < height; y++) for (int x = width - 1; x > 0; x--) { ref byte p = ref coverage[y * width + x]; p = (byte)Math.Min(255, p + coverage[y * width + x - 1]); }
        var outer = coverage;
        if (border > 0) { Widen(width, height, border); outer = widened; }

        var page = Place(width, height, out int number, out int px, out int py);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                // White letters on a black border: tinted, the border stays black.
                uint inner = coverage[y * width + x], alpha = outer[y * width + x], light = Style.Premultiplied ? inner : alpha == 0 ? 255 : Math.Min(255, inner * 255 / alpha);
                page.Pixels[(py + y) * PageSize + px + x] = light | light << 8 | light << 16 | alpha << 24;
            }
        page.ChangedFrom = page.ChangedTo == 0 ? py : Math.Min(page.ChangedFrom, py);
        page.ChangedTo = Math.Max(page.ChangedTo, py + height);
        made.Page = (short)number; made.X = (short)px; made.Y = (short)py; made.Width = (short)width; made.Height = (short)height;
        made.OffsetX = (short)left; made.OffsetY = (short)(Baseline + top);
        return made;
    }

    /// <summary>The most covered pixel within a round of the radius.</summary>
    void Widen(int width, int height, int radius)
    {
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                byte most = 0;
                for (int dy = -radius; dy <= radius; dy++)
                    for (int dx = -radius; dx <= radius; dx++)
                        if (dx * dx + dy * dy <= radius * radius + 1 && (uint)(x + dx) < (uint)width && (uint)(y + dy) < (uint)height) most = Math.Max(most, coverage[(y + dy) * width + x + dx]);
                widened[y * width + x] = most;
            }
    }

    /// <summary>The next free place, in rows as tall as their tallest glyph, a clear pixel between them.</summary>
    Page Place(int width, int height, out int number, out int x, out int y)
    {
        var page = pages.Count > 0 ? pages[^1] : null;
        if (page != null && page.X + width + 1 > PageSize) { page.Row += page.Tallest + 1; page.X = 1; page.Tallest = 0; }
        if (page == null || page.Row + height + 1 > PageSize) pages.Add(page = new Page(PageSize) { X = 1, Row = 1 });
        number = pages.Count - 1; x = page.X; y = page.Row;
        page.X += width + 1; page.Tallest = Math.Max(page.Tallest, height);
        return page;
    }
}
