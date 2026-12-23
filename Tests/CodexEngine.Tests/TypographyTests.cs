using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using CodexEngine.Typography;

namespace CodexEngine.Tests;

/// <summary>Bidirectional order, Arabic joining, line breaks and the font reader, against cases worked out by hand from the Unicode reports.</summary>
static class TypographyTests
{
    /// <summary>A text with capitals standing for Hebrew letters and digits as they are, as the examples of UAX #9 are written.</summary>
    static string Hebrew(string text) => string.Concat(text.Select(c => c is >= 'A' and <= 'Z' ? (char)('\u05D0' + c - 'A') : c));
    static string Capitals(string text) => string.Concat(text.Select(c => c is >= '\u05D0' and <= '\u05E9' ? (char)('A' + c - '\u05D0') : c));

    static string Visual(string text, TextDirection direction = TextDirection.Auto)
    {
        var bidi = new Bidi();
        bidi.Resolve(text, direction);
        var into = new char[text.Length];
        return new string(into, 0, bidi.Visual(0, text.Length, into));
    }

    static void Order(string logical, string visual, TextDirection direction = TextDirection.Auto)
    {
        var came = Capitals(Visual(Hebrew(logical), direction));
        Check.That(came == visual, $"\"{logical}\" is seen as \"{came}\", not \"{visual}\"");
    }

    [Test]
    public static void BidiOrdersRuns()
    {
        Order("plain text", "plain text");
        Order("car means CAR.", "car means RAC.");
        Order("CAR MEANS car.", ".car SNAEM RAC");
        Order("car means CAR.", ".RAC car means", TextDirection.RightToLeft);
        Order("ABC 123 DEF", "FED 123 CBA");
        Order("ABC 12.5% DEF", "FED 12.5% CBA");
        Order("abc (DEF) ghi", "abc (FED) ghi");
        Order("ABC (def) GHI", "IHG (def) CBA");
        // N0: the brackets go with what is in them and before them.
        Order("AB (CD) ef", "ef (DC) BA", TextDirection.RightToLeft);
        Order("smith (fabrikam ARABIC) HEBREW", "WERBEH (CIBARA fabrikam) smith", TextDirection.RightToLeft);
        Order("ab CD   ", "ab DC   ");
        Order("AB  ", "  BA");
        Order("", "");
    }

    [Test]
    public static void BidiEmbedsAndIsolates()
    {
        const string RLE = "\u202B", PDF = "\u202C", LRO = "\u202D", RLO = "\u202E", RLI = "\u2067", LRI = "\u2066", FSI = "\u2068", PDI = "\u2069";
        Order("he said " + RLE + "CAR means CAR" + PDF + ".", "he said RAC means RAC.");
        Order(RLO + "abc" + PDF + "d", "cbad");
        Order(LRO + "ABC" + PDF, "ABC");
        // What an isolate holds does not touch what is around it.
        Order("a " + RLI + "BC 1" + PDI + " 2", "a 1 CB 2");
        Order("A " + LRI + "bc" + PDI + " D", "D bc A");
        Order("x " + FSI + "AB c" + PDI + " y", "x c BA y");
        var bidi = new Bidi();
        bidi.Resolve(string.Concat(Enumerable.Repeat(RLE, 200)) + "a" + string.Concat(Enumerable.Repeat(LRI, 200)));
        Check.That(bidi.Levels.ToArray().All(l => l <= 126), "no deeper than levels go");
    }

    [Test]
    public static void BidiKeepsMarksAndPairs()
    {
        // Bet with a point, then alef: the point is drawn after its letter.
        Check.That(Visual("\u05D1\u05BC\u05D0") == "\u05D0\u05D1\u05BC", "a mark after its letter");
        // Two Adlam letters, each a surrogate pair.
        Check.That(Visual("\U0001E900\U0001E901") == "\U0001E901\U0001E900", "pairs stay whole");
    }

    [Test]
    public static void ArabicJoins()
    {
        var flow = new TextFlow();
        string Shaped(string text) { flow.Load(text); return flow.Text.ToString(); }
        void Is(string text, string expected, string what)
        {
            var came = Shaped(text);
            Check.That(came == expected, $"{what}: {string.Join(' ', came.Select(c => ((int)c).ToString("X4")))}");
        }
        Is("\u0628", "\uFE8F", "beh alone");
        Is("\u0628\u0628\u0628", "\uFE91\uFE92\uFE90", "first, middle, last");
        Is("\u0633\u0644\u0627\u0645", "\uFEB3\uFEFC\uFEE1", "salam: lam and alef as one, meem alone after it");
        Is("\u0644\u0627", "\uFEFB", "lam and alef alone");
        Is("\u062F\u0628", "\uFEA9\uFE8F", "dal does not reach out");
        Is("\u0628\u064E\u0628", "\uFE91\u064E\uFE90", "over a vowel mark");
        Is("\u0628\u200C\u0628", "\uFE8F\u200C\uFE8F", "a zero width non-joiner parts them");
        Is("\u0627\u0653", "\uFE81", "alef with a madda is one character");
        Is("\u067E\u06CC", "\uFB58\uFBFD", "Persian letters");
        Check.That(TextFlow.Plain('\uFE91') == '\u0628' && TextFlow.Plain('a') == '\0', "back to the letter");
        Check.That(!TextFlow.Needs("Größe, Привет, 12 €…") && TextFlow.Needs("אב") && TextFlow.Needs("你好") && TextFlow.Needs("e\u0301"), "what needs any of this");
    }

    static string Breaks(string text)
    {
        var before = new LineBreak[text.Length];
        LineBreaker.Find(text, before);
        var line = new StringBuilder();
        for (int i = 0; i < text.Length; i++) line.Append(before[i] == LineBreak.May ? "|" : before[i] == LineBreak.Must ? "!" : "").Append(text[i]);
        return line.ToString();
    }

    [Test]
    public static void LinesBreak()
    {
        void Is(string expected) { var text = expected.Replace("|", "").Replace("!", ""); Check.That(Breaks(text) == expected, $"{Breaks(text)}, not {expected}"); }
        Is("the |quick  |brown |(fox) |can't |jump");
        Is("well-|known, |-5.2 |or |3,000 |(12%)");
        Is("$12.50 |50% |a/|b");
        Is("one\n!two\r\n!\n!three");
        Is("no\u00A0break |here\u2060there");
        Is("你|好,|世|界。|「引|用」");
        Is("한|국 |어");
        Is("a\u200B|b");
        Is("e\u0301a |b");
        Is("\U0001F1E9\U0001F1EA|\U0001F1EB\U0001F1F7");
    }

    [Test]
    public static void FlowWrapsAndTurnsLines()
    {
        var flow = new TextFlow();
        List<string> Lines(string text, float width)
        {
            var lines = new List<string>();
            flow.Load(Hebrew(text));
            flow.Advances.Fill(1);
            for (int start = 0; start < flow.Text.Length;) { int next = flow.NextLine(start, width, out int end); lines.Add(Capitals(flow.Visual(start, end).ToString())); start = next; }
            return lines;
        }
        Check.That(Lines("one two three", 7).SequenceEqual(["one two", "three"]), "at spaces, which take no room at the end");
        Check.That(Lines("ABC DEF ghi JKL", 7).SequenceEqual(["FED CBA", "LKJ ghi"]), "each line turned by itself, in its paragraph's direction");
        Check.That(Lines("abcdefgh", 3).SequenceEqual(["abc", "def", "gh"]), "a word too long");
        Check.That(Lines("a\n\nB c", 9).SequenceEqual(["a", "", "c B"]), "paragraphs each have their own");
        flow.Load(Hebrew("ABC def 123"));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++) { flow.Load("\u0633\u0644\u0627\u0645 abc"); flow.Advances.Fill(1); flow.NextLine(0, 5, out int end); flow.Visual(0, end); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(bytes == 0, $"{bytes} bytes for 50 layouts");
    }

    /// <summary>A font of one glyph for 'A': a square of 500 units with a square hole of 250, at 1000 units to an em.</summary>
    static byte[] SquareFont()
    {
        byte[] Words(params int[] words) { var b = new byte[words.Length * 2]; for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteInt16BigEndian(b.AsSpan(i * 2), unchecked((short)words[i])); return b; }
        var glyph = new List<byte>(Words(2, 0, 0, 500, 500, 3, 7, 0));
        glyph.AddRange(new byte[] { 1, 1, 1, 1, 1, 1, 1, 1 });
        glyph.AddRange(Words(0, 0, 500, 0, -375, 250, 0, -250));   // x: up, right, down; then the hole the other way
        glyph.AddRange(Words(0, 500, 0, -500, 125, 0, 250, 0));
        var tables = new (string Tag, byte[] Data)[]
        {
            ("cmap", [.. Words(0, 1, 3, 1, 0, 12), .. Words(4, 32, 0, 4, 0, 0, 0, 65, -1, 0, 65, -1, 1 - 65, 1, 0, 0)]),
            ("glyf", glyph.ToArray()),
            ("head", [.. new byte[18], .. Words(1000), .. new byte[30], .. Words(0, 0)]),
            ("hhea", [.. Words(1, 0, 800, -200, 0), .. new byte[24], .. Words(1)]),
            ("hmtx", Words(600, 0, 0)),
            ("loca", Words(0, 0, glyph.Count / 2)),
            ("maxp", Words(1, 0, 2)),
        };
        var file = new List<byte>(Words(1, 0, tables.Length, 0, 0, 0));
        int at = 12 + tables.Length * 16;
        foreach (var (tag, data) in tables)
        {
            file.AddRange(Encoding.ASCII.GetBytes(tag)); file.AddRange(new byte[4]);
            var place = new byte[8]; BinaryPrimitives.WriteInt32BigEndian(place, at); BinaryPrimitives.WriteInt32BigEndian(place.AsSpan(4), data.Length);
            file.AddRange(place); at += data.Length;
        }
        foreach (var (_, data) in tables) file.AddRange(data);
        return file.ToArray();
    }

    [Test]
    public static void FontIsReadAndPainted()
    {
        var font = new TrueTypeFont(SquareFont());
        int glyph = font.Glyph('A');
        Check.That(glyph == 1 && font.Glyph('B') == 0 && font.Advance(1) == 600 && font.Ascent == 800 && font.Descent == 200, $"glyph {glyph}, {font.Advance(1)}");
        var pixels = new byte[64];
        new TrueTypeFont.Painter().Paint(font, glyph, 8 / 500f, new Vector2(0, 8), 8, 8, pixels);
        Check.That(pixels[0] == 255 && pixels[63] == 255 && pixels[3 * 8 + 3] == 0 && pixels[2 * 8 + 2] == 0 && pixels[1 * 8 + 1] == 255, "a square with a hole in it");
        var sheet = new GlyphSheet([font], new GlyphStyle(16), 64);
        var drawn = sheet.Glyph('A');
        Check.That(drawn.Width == 8 && drawn.Height == 8 && sheet.Baseline == 13 && drawn.OffsetY == 5, $"{drawn.Width} by {drawn.Height}, {drawn.OffsetY} down");
        Check.That(sheet.Pages.Count == 1 && sheet.Pages[0].ChangedTo - sheet.Pages[0].ChangedFrom == 8, "eight rows to copy");
        try { new TrueTypeFont(new byte[40]); Check.That(false, "nothing is no font"); } catch (InvalidDataException) { }
    }
}
