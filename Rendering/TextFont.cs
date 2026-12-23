using CodexEngine.Typography;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

public enum TextAlign : byte { Start, Center, End }

/// <summary>
/// Draws text with a sprite batch from TrueType files: glyphs are painted when first used, a character the first font lacks
/// comes from the next, and right-to-left, joined and East Asian text is laid out as it is written
/// (<see cref="TextFlow"/>). Once its characters have been seen it allocates nothing. For the batch's premultiplied
/// <see cref="BlendState.AlphaBlend"/>. One serves one thread.
/// </summary>
public sealed class TextFont : IDisposable
{
    readonly GraphicsDevice gpu;
    readonly GlyphSheet sheet;
    readonly TextFlow flow = new();
    Texture2D[] textures = [];

    /// <param name="size">The em's height in pixels: about that from an accent's top to the foot of a g.</param>
    /// <param name="outline">Width of a black border, in pixels.</param>
    public TextFont(GraphicsDevice gpu, IReadOnlyList<TrueTypeFont> fonts, float size, int outline = 0, bool bold = false)
    {
        this.gpu = gpu;
        sheet = new GlyphSheet(fonts, new GlyphStyle(size, outline, bold));
    }

    public int LineHeight => sheet.LineHeight;
    public TextDirection Direction { get; set; }

    static bool Pair(ReadOnlySpan<char> text, int at) => char.IsHighSurrogate(text[at]) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]);

    void Load(ReadOnlySpan<char> text)
    {
        flow.Load(text, Direction);
        var shaped = flow.Text;
        var widths = flow.Advances;
        for (int i = 0; i < shaped.Length; i++)
        {
            bool pair = Pair(shaped, i);
            widths[i] = shaped[i] is '\n' or '\r' ? 0 : sheet.Glyph(pair ? char.ConvertToUtf32(shaped[i], shaped[i + 1]) : shaped[i]).Advance;
            if (pair) widths[++i] = 0;
        }
    }

    /// <summary>The width of the widest line and the height of all, wrapped at <paramref name="width"/>.</summary>
    public Vector2 Measure(ReadOnlySpan<char> text, float width = float.PositiveInfinity) => Lay(null, text, default, default, width, 1, TextAlign.Start);

    /// <summary>
    /// Draws a text from its top left corner, wrapped at a width and aligned in it: Start is the left, or the right for a paragraph
    /// that runs from right to left. Returns the size it took.
    /// </summary>
    public Vector2 Draw(SpriteBatch batch, ReadOnlySpan<char> text, Vector2 at, Color color, float width = float.PositiveInfinity, TextAlign align = TextAlign.Start, float scale = 1) =>
        Lay(batch, text, at, color, width, scale, align);

    Vector2 Lay(SpriteBatch batch, ReadOnlySpan<char> text, Vector2 at, Color color, float width, float scale, TextAlign align)
    {
        if (text.Length == 0) return Vector2.Zero;
        Load(text);
        if (batch != null) Upload();
        float room = width / scale, widest = 0;
        int lines = 0, length = flow.Text.Length;
        for (int start = 0; start < length;)
        {
            int next = flow.NextLine(start, room, out int end);
            var line = flow.Visual(start, end);
            float wide = Width(line);
            widest = MathF.Max(widest, wide);
            if (batch != null)
            {
                float x = 0;
                if (float.IsFinite(room)) x = align switch { TextAlign.Center => (room - wide) / 2, _ => (align == TextAlign.End) != flow.RightToLeft(start) ? room - wide : 0 };
                Line(batch, line, at + new Vector2(MathF.Round(x * scale), lines * sheet.LineHeight * scale), color, scale);
            }
            lines++;
            start = next;
        }
        if (flow.EndsWithBreak) lines++;
        return new Vector2(widest, lines * sheet.LineHeight) * scale;
    }

    float Width(ReadOnlySpan<char> line)
    {
        float width = 0; int last = 0;
        for (int i = 0; i < line.Length; i++)
        {
            int c = line[i];
            if (Pair(line, i)) c = char.ConvertToUtf32(line[i], line[++i]);
            var glyph = sheet.Glyph(c);
            if (glyph.IsMark) continue;
            if (last != 0) width += sheet.Kerning(last, c);
            width += glyph.Advance; last = c;
        }
        return width;
    }

    void Line(SpriteBatch batch, ReadOnlySpan<char> line, Vector2 at, Color color, float scale)
    {
        float pen = 0, from = 0; int last = 0;
        SheetGlyph under = default;
        for (int i = 0; i < line.Length; i++)
        {
            int c = line[i];
            if (Pair(line, i)) c = char.ConvertToUtf32(line[i], line[++i]);
            var glyph = sheet.Glyph(c);
            float x;
            if (glyph.IsMark)
            {
                // Over the middle of its letter; where the font has it already back over the letter it stays.
                x = glyph.OffsetX + glyph.Width / 2f < 0 ? pen + glyph.OffsetX : from + under.OffsetX + (under.Width - glyph.Width) / 2f;
            }
            else
            {
                if (last != 0) pen += sheet.Kerning(last, c);
                from = pen; under = glyph; last = c;
                x = pen + glyph.OffsetX;
                pen += glyph.Advance;
            }
            if (glyph.Width == 0) continue;
            batch.Draw(textures[glyph.Page], at + new Vector2(scale == 1 ? MathF.Round(x) : x * scale, glyph.OffsetY * scale), new Rectangle(glyph.X, glyph.Y, glyph.Width, glyph.Height),
                color, 0, Vector2.Zero, scale, SpriteEffects.None, 0);
        }
    }

    void Upload()
    {
        // (a bracket turned round is painted here, before it is drawn)
        int length = flow.Text.Length;
        for (int i = 0; i < length; i++) if (flow.Text[i] is '(' or ')' or '[' or ']' or '{' or '}' or '<' or '>' or '«' or '»') { foreach (char c in "()[]{}<>«»") sheet.Glyph(c); break; }
        if (textures.Length < sheet.Pages.Count) Array.Resize(ref textures, sheet.Pages.Count);
        for (int i = 0; i < textures.Length; i++)
        {
            var page = sheet.Pages[i];
            textures[i] ??= new Texture2D(gpu, sheet.PageSize, sheet.PageSize);
            if (page.ChangedTo <= page.ChangedFrom) continue;
            textures[i].SetData(0, new Rectangle(0, page.ChangedFrom, sheet.PageSize, page.ChangedTo - page.ChangedFrom), page.Pixels, page.ChangedFrom * sheet.PageSize, (page.ChangedTo - page.ChangedFrom) * sheet.PageSize);
            page.ChangedFrom = page.ChangedTo = 0;
        }
    }

    public void Dispose() { foreach (var texture in textures) texture.Dispose(); textures = []; }
}
