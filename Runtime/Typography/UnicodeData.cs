using System;
using System.Collections.Generic;

namespace CodexEngine.Typography;

/// <summary>The character properties bidirectional text, Arabic letters and line breaks need, from the generated tables. Made when first asked for: text in Western letters never does.</summary>
static partial class UnicodeData
{
    /// <summary>A byte for each code point: pages of 128, equal ones kept once.</summary>
    sealed class Property
    {
        readonly ushort[] pages = new ushort[0x110000 >> 7];
        readonly byte[] values;

        public Property(string ranges)
        {
            var bytes = Convert.FromBase64String(ranges);
            var kept = new List<byte>(); var known = new Dictionary<string, ushort>(StringComparer.Ordinal);
            var page = new byte[128]; var key = new char[128];
            int at = 0, code = 0;
            int Number() { int n = 0; for (int shift = 0; ; shift += 7) { int b = bytes[at++]; n |= (b & 127) << shift; if (b < 128) return n; } }
            while (at < bytes.Length)
            {
                int length = Number(); byte value = (byte)Number();
                for (; length > 0; length--)
                {
                    page[code & 127] = value;
                    if ((++code & 127) != 0) continue;
                    for (int i = 0; i < 128; i++) key[i] = (char)page[i];
                    var name = new string(key);
                    if (!known.TryGetValue(name, out ushort number)) { known[name] = number = (ushort)(kept.Count >> 7); kept.AddRange(page); }
                    pages[(code >> 7) - 1] = number;
                }
            }
            values = kept.ToArray();
        }

        public byte this[int code] => values[pages[code >> 7] << 7 | code & 127];
    }

    static readonly Property bidi = new(BidiRanges), joining = new(JoiningRanges), breaks = new(BreakRanges);
    static readonly Dictionary<char, char> mirrors = Pairs(Mirrors), closing = Pairs(Brackets), lamAlefs = Pairs(LamAlefs), opening = Turned(closing);
    static readonly Dictionary<char, int> arabic = Forms();

    static Dictionary<char, char> Pairs(string text) { var pairs = new Dictionary<char, char>(); for (int i = 0; i < text.Length; i += 2) pairs[text[i]] = text[i + 1]; return pairs; }
    static Dictionary<char, char> Turned(Dictionary<char, char> pairs) { var turned = new Dictionary<char, char>(); foreach (var (a, b) in pairs) turned[b] = a; return turned; }
    static Dictionary<char, int> Forms() { var forms = new Dictionary<char, int>(); for (int i = 0; i < ArabicForms.Length; i += 5) forms[ArabicForms[i]] = i + 1; return forms; }

    public static BidiClass Bidi(int code) => (BidiClass)bidi[code];
    public static JoiningType Joining(int code) => (JoiningType)joining[code];
    public static BreakClass Break(int code) => (BreakClass)breaks[code];
    public static char Mirror(char c) => mirrors.TryGetValue(c, out char m) ? m : c;
    public static bool Closing(char open, out char close) => closing.TryGetValue(open, out close);
    public static bool Opening(char close, out char open) => opening.TryGetValue(close, out open);
    /// <summary>Lam and this as one letter, isolated; its final form is the next character.</summary>
    public static bool LamAlef(char alef, out char ligature) => lamAlefs.TryGetValue(alef, out ligature);

    /// <summary>The presentation form of a letter (0 isolated, 1 final, 2 initial, 3 medial), the nearest there is, or the letter.</summary>
    public static char Form(char letter, int form)
    {
        if (!arabic.TryGetValue(letter, out int at)) return letter;
        char c = ArabicForms[at + form];
        if (c == 0) c = ArabicForms[at + (form == 3 ? 1 : 0)];
        return c != 0 ? c : letter;
    }

    static Dictionary<char, char> letters;
    /// <summary>The letter a presentation form is one of, for a font that has only the letters; 0: it is none.</summary>
    public static char LetterOf(char form)
    {
        if (letters == null)
        {
            var made = new Dictionary<char, char>();
            for (int i = 0; i < ArabicForms.Length; i += 5) for (int f = 1; f < 5; f++) if (ArabicForms[i + f] != 0) made.TryAdd(ArabicForms[i + f], ArabicForms[i]);
            letters = made;
        }
        return letters.GetValueOrDefault(form);
    }
}
