using System.Globalization;
using CodexEngine.Typography;
using Gum.GueDeriving;
using Gum.Wireframe;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using RenderingLibrary.Graphics;
using RenderingLibrary.Graphics.Fonts;

namespace CodexEngine.Ui;

/// <summary>
/// Fonts for Gum's texts made from TrueType files while the game runs, and the layout of right-to-left and East Asian text.
/// Opt in: make one after the <see cref="UiHost"/>, name the fonts, call <see cref="Install"/>. Then
/// <list type="bullet">
/// <item>a text whose Font is a family added here is painted from its file, at any size, glyph by glyph as they are needed;</item>
/// <item>a character any font lacks, one baked by the Gum tool too, comes from the <see cref="Fallback"/> fonts;</item>
/// <item>texts in Arabic, Hebrew, Persian, Chinese, Japanese or Korean are joined, ordered and broken as those are written.</item>
/// </list>
/// Not laid out that way: a text with markup in it (its runs are counted in the text as written) and what is typed in a text
/// box. Characters beyond the first 65536 (emoji) are not drawn: Gum's fonts have none.
/// </summary>
public sealed class UiFonts : IInMemoryFontCreator, IGrowableFontCreator, IPremultipliableFontCreator, IDisposable
{
    /// <summary>What was painted for one of Gum's fonts, and where its pages come in that font's own.</summary>
    sealed class Painted
    {
        public GlyphSheet Sheet;
        public Texture2D[] Textures = [];
        public int FirstPage, Down;
    }

    const int PageSize = 512;
    readonly GraphicsDevice gpu;
    readonly Dictionary<(string Name, bool Bold), TrueTypeFont> families = new();
    readonly Dictionary<string, TrueTypeFont> files = new(StringComparer.OrdinalIgnoreCase);
    readonly List<TrueTypeFont> fallback = new();
    readonly Dictionary<BitmapFont, Painted> painted = new();
    readonly Dictionary<string, string> shown = new(StringComparer.Ordinal);
    readonly TextFlow flow = new();
    char[] joined = new char[256];

    public UiFonts(GraphicsDevice gpu) => this.gpu = gpu;

    /// <summary>Which way paragraphs run; Auto goes by each one's first letter with a direction.</summary>
    public TextDirection Direction { get; set; }
    /// <summary>Set by Gum to what its renderer blends with.</summary>
    public bool PremultiplyAlpha { get; set; }

    /// <summary>A family texts name in Font. Without a bold file bold is painted a pixel wider; italic is drawn upright.</summary>
    public UiFonts Add(string family, string file, string boldFile = null)
    {
        families[(family, false)] = File(file);
        if (boldFile != null) families[(family, true)] = File(boldFile);
        return this;
    }

    /// <summary>Fonts asked in turn for the characters a text's own font lacks.</summary>
    public UiFonts Fallback(params string[] files) { foreach (var file in files) fallback.Add(File(file)); return this; }

    TrueTypeFont File(string path) => files.TryGetValue(path, out var font) ? font : files[path] = TrueTypeFont.Load(path);

    /// <summary>Makes Gum use it from here on: before the screens are shown, for those to have it.</summary>
    public UiFonts Install()
    {
        CustomSetPropertyOnRenderable.InMemoryFontCreator = this;
        TextRuntime.UseAutomaticFontGrowth = true;
        IWrappedTextExtensions.ComplexLayout = Lay;
        IWrappedTextExtensions.CharactersShown = Shown;
        return this;
    }

    // ---------------------------------------------------------------- fonts
    public BitmapFont TryCreateFont(BmfcSave asked)
    {
        TrueTypeFont font = null;
        bool bold = asked.IsBold;
        if (asked.FontFile != null) font = File(asked.FontFile);
        else if (families.TryGetValue((asked.FontName, bold), out font)) bold = false;
        else if (!families.TryGetValue((asked.FontName, false), out font)) return null;

        var sheet = new GlyphSheet([font, .. fallback], Style(asked, font, bold), PageSize);
        var made = new Painted { Sheet = sheet };
        var space = sheet.Glyph(' ');
        // (the page is there from the start: a font without a texture is not drawn at all)
        sheet.Glyph('?');
        Upload(made);
        var text = string.Create(CultureInfo.InvariantCulture, $"""
            info face="{asked.FontName}" size={(int)asked.FontSize} bold=0 italic=0 charset="" unicode=1 stretchH=100 smooth=1 aa=1 padding=0,0,0,0 spacing=1,1 outline={asked.OutlineThickness}
            common lineHeight={sheet.LineHeight} base={sheet.Baseline} scaleW={PageSize} scaleH={PageSize} pages=1 packed=0
            page id=0 file="{asked.FontName}"
            chars count=1
            char id=32 x=0 y=0 width=0 height=0 xoffset=0 yoffset=0 xadvance={(int)MathF.Round(space.Advance)} page=0 chnl=15

            """);
        var bitmap = new BitmapFont((Texture2D[])made.Textures.Clone(), text.Replace("\r", ""));
        painted[bitmap] = made;
        foreach (int c in BmfcSave.ParseCharRanges(asked.Ranges)) if (c > ' ' && c <= 0xFFFF && sheet.Has(c)) Put(bitmap, made, (char)c);
        Upload(made, bitmap);
        return bitmap;
    }

    /// <summary>Gum's font sizes are heights of a line, as BMFont takes them, not of an em.</summary>
    GlyphStyle Style(BmfcSave asked, TrueTypeFont font, bool bold) =>
        new(asked.FontSize * font.UnitsPerEm / Math.Max(1, font.Ascent + font.Descent), asked.OutlineThickness, bold, PremultiplyAlpha);

    public IReadOnlyList<char> TryAddGlyphs(BitmapFont font, BmfcSave asked, string characters)
    {
        if (!painted.TryGetValue(font, out var own))
        {
            // One baked beforehand: the fallback fonts' glyphs go on pages after its own, on its baseline.
            if (fallback.Count == 0) return null;
            var sheet = new GlyphSheet(fallback, Style(asked, fallback[0], asked.IsBold), PageSize);
            painted[font] = own = new Painted { Sheet = sheet, FirstPage = font.Textures.Length, Down = font.BaselineY - sheet.Baseline };
        }
        List<char> none = null;
        foreach (char c in characters)
        {
            if (char.IsControl(c) || char.IsSurrogate(c) || !own.Sheet.Has(c)) (none ??= []).Add(c);
            else Put(font, own, c);
        }
        Upload(own, font);
        return none ?? (IReadOnlyList<char>)Array.Empty<char>();
    }

    static void Put(BitmapFont font, Painted own, char c)
    {
        var glyph = own.Sheet.Glyph(c);
        int left = glyph.OffsetX;
        // Gum places a character by itself: a mark drawn right of the pen goes back over a letter of common width.
        if (glyph.IsMark && glyph.OffsetX + glyph.Width / 2 >= 0) left = -(int)(own.Sheet.Style.Size * .25f) - glyph.Width / 2;
        font.AddOrUpdateCharacter(new FontFileCharLine
        {
            Id = c, X = glyph.X, Y = glyph.Y, Width = glyph.Width, Height = glyph.Height, XOffset = left, YOffset = glyph.OffsetY + own.Down,
            XAdvance = (int)MathF.Round(glyph.Advance), Page = glyph.Width > 0 ? glyph.Page + own.FirstPage : 0,
        }, PageSize, PageSize);
    }

    /// <summary>Copies what was painted since to the textures; new pages are given to the font.</summary>
    void Upload(Painted own, BitmapFont font = null)
    {
        int before = own.Textures.Length, count = own.Sheet.Pages.Count;
        if (count > before) Array.Resize(ref own.Textures, count);
        for (int i = 0; i < count; i++)
        {
            var page = own.Sheet.Pages[i];
            own.Textures[i] ??= new Texture2D(gpu, PageSize, PageSize);
            if (page.ChangedTo <= page.ChangedFrom) continue;
            own.Textures[i].SetData(0, new Rectangle(0, page.ChangedFrom, PageSize, page.ChangedTo - page.ChangedFrom), page.Pixels, page.ChangedFrom * PageSize, (page.ChangedTo - page.ChangedFrom) * PageSize);
            page.ChangedFrom = page.ChangedTo = 0;
        }
        if (font != null && count > before) font.ReplaceTexturePages([.. font.Textures.AsSpan(0, own.FirstPage), .. own.Textures]);
    }

    // ---------------------------------------------------------------- layout
    /// <summary>The characters a text's lines will hold; each text is worked out once.</summary>
    string Shown(string text)
    {
        if (!TextFlow.Needs(text)) return text;
        if (shown.TryGetValue(text, out var known)) return known;
        if (shown.Count >= 512) shown.Clear();
        flow.Load(text, Direction);
        // (a bracket turned round is another character)
        var seen = new System.Text.StringBuilder(flow.Text.Length * 2).Append(flow.Text);
        foreach (char c in "()[]{}<>«»") if (text.Contains(c)) seen.Append("()[]{}<>«»");
        return shown[text] = seen.ToString();
    }

    bool Lay(IWrappedText text, string raw, int width, int? most, List<string> lines, List<string> before)
    {
        if (!TextFlow.Needs(raw) || text is Text { IsEdited: true } || text.MeasureStringFullAdvance(" ") < 0) return false;
        flow.Load(raw, Direction);
        var shaped = flow.Text;
        for (int i = 0; i < shaped.Length; i++) flow.Advances[i] = shaped[i] is '\n' or '\r' ? 0 : text.MeasureStringFullAdvance(shaped.Slice(i, 1));
        const string Dots = "...";
        float dots = text.IsTruncatingWithEllipsisOnLastLine && most != null ? text.MeasureStringFullAdvance(Dots) : 0;
        float room = width == int.MaxValue ? float.PositiveInfinity : width;
        for (int start = 0; start < shaped.Length || start == 0;)
        {
            int next = flow.NextLine(start, room, out int end);
            if (dots > 0 && lines.Count + 1 == most && next < shaped.Length)
            {
                // The last line there is room for, and more text: cut for the dots, which stand where the reading goes on.
                float reach = dots;
                int cut = start;
                while (cut < end && reach + flow.Advances[cut] <= room) reach += flow.Advances[cut++];
                bool left = flow.RightToLeft(start);
                Line(flow.Visual(start, cut), left ? Dots : "", left ? "" : Dots, lines, before);
                return true;
            }
            Line(flow.Visual(start, end), "", "", lines, before);
            if (next <= start || lines.Count == most) return true;
            start = next;
        }
        if (flow.EndsWithBreak && lines.Count != most) lines.Add("");
        return true;
    }

    /// <summary>Adds a line; the string of the last layout where it is the same.</summary>
    void Line(ReadOnlySpan<char> line, string first, string last, List<string> lines, List<string> before)
    {
        int length = first.Length + line.Length + last.Length;
        if (joined.Length < length) joined = new char[length * 2];
        first.CopyTo(joined); line.CopyTo(joined.AsSpan(first.Length)); last.CopyTo(joined.AsSpan(first.Length + line.Length));
        var whole = joined.AsSpan(0, length);
        lines.Add(before != null && lines.Count < before.Count && whole.SequenceEqual(before[lines.Count]) ? before[lines.Count] : whole.ToString());
    }

    public void Dispose()
    {
        if (CustomSetPropertyOnRenderable.InMemoryFontCreator == this)
        {
            CustomSetPropertyOnRenderable.InMemoryFontCreator = null;
            TextRuntime.UseAutomaticFontGrowth = false;
            IWrappedTextExtensions.ComplexLayout = null;
            IWrappedTextExtensions.CharactersShown = null;
        }
        foreach (var own in painted.Values) foreach (var texture in own.Textures) if (!texture.IsDisposed) texture.Dispose();
        painted.Clear();
    }
}
