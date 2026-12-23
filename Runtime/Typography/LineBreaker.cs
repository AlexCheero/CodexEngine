using System;

namespace CodexEngine.Typography;

/// <summary>What may happen before a character.</summary>
public enum LineBreak : byte { No, May, Must }

/// <summary>
/// Where a text may be broken into lines (UAX #14, its default rules): at spaces, after hyphens, between ideographs but not
/// before their closing punctuation, never inside a number with its signs. Scripts that need a dictionary (Thai, Lao, Khmer,
/// Burmese) are broken at spaces and zero width spaces only.
/// </summary>
public static class LineBreaker
{
    /// <summary>For each character whether a line may begin with it. The first is No.</summary>
    public static void Find(ReadOnlySpan<char> text, Span<LineBreak> before)
    {
        if (text.Length == 0) return;
        BreakClass last = Class(text, 0, out int width), beforeLast = BreakClass.BK;
        int lastAt = 0, regions = last == BreakClass.RI ? 1 : 0;
        // (joined: the character before is a zero width joiner; spaced: spaces follow the last class)
        bool joined = last == BreakClass.ZWJ, spaced = last == BreakClass.SP;
        before[..width].Fill(LineBreak.No);
        if (last is BreakClass.CM or BreakClass.ZWJ) last = BreakClass.AL;
        for (int i = width; i < text.Length; i += width)
        {
            var c = Class(text, i, out width);
            if (width == 2) before[i + 1] = LineBreak.No;
            bool wasJoined = joined;
            joined = c == BreakClass.ZWJ;
            if (IsHard(last) && !(last == BreakClass.CR && c == BreakClass.LF)) { before[i] = LineBreak.Must; Start(c, i); continue; }
            if (IsHard(c)) { before[i] = LineBreak.No; Start(c, i); continue; }
            if (c == BreakClass.SP) { before[i] = LineBreak.No; spaced = true; if (last == BreakClass.SP) lastAt = i; continue; }
            if (c == BreakClass.ZW) { before[i] = LineBreak.No; Start(c, i); continue; }
            if (c is BreakClass.CM or BreakClass.ZWJ)
            {
                // A mark belongs to what it stands on, and has the class of that; alone it is a letter.
                if (!spaced && last != BreakClass.ZW) { before[i] = LineBreak.No; continue; }
                c = BreakClass.AL;
            }
            before[i] = last == BreakClass.ZW ? LineBreak.May : wasJoined ? LineBreak.No : Between(last, c, beforeLast, spaced, IsWide(text[lastAt]), IsWide(text[i]), regions) ? LineBreak.May : LineBreak.No;
            beforeLast = spaced ? BreakClass.SP : last;
            regions = c == BreakClass.RI ? regions + 1 : 0;
            last = c; lastAt = i; spaced = false;
        }

        void Start(BreakClass c, int at) { beforeLast = BreakClass.BK; last = c is BreakClass.CM or BreakClass.ZWJ ? BreakClass.AL : c; lastAt = at; spaced = c == BreakClass.SP; regions = c == BreakClass.RI ? 1 : 0; }
    }

    static bool IsHard(BreakClass c) => c is BreakClass.BK or BreakClass.CR or BreakClass.LF or BreakClass.NL;
    static bool IsLetter(BreakClass c) => c is BreakClass.AL or BreakClass.HL;
    static bool IsIdeograph(BreakClass c) => c is BreakClass.ID or BreakClass.EB or BreakClass.EM;
    static bool IsHangul(BreakClass c) => c is BreakClass.JL or BreakClass.JV or BreakClass.JT or BreakClass.H2 or BreakClass.H3;
    /// <summary>A bracket of East Asian width, which letters do not hold on to.</summary>
    static bool IsWide(char c) => c >= '\u2E80' && c is < '\uFF5F' or > '\uFF62';

    static BreakClass Class(ReadOnlySpan<char> text, int at, out int width)
    {
        width = char.IsHighSurrogate(text[at]) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]) ? 2 : 1;
        return UnicodeData.Break(width == 2 ? char.ConvertToUtf32(text[at], text[at + 1]) : text[at]);
    }

    /// <summary>LB11 to LB31: a break between two characters, with or without spaces between them.</summary>
    static bool Between(BreakClass a, BreakClass b, BreakClass beforeA, bool spaced, bool wideA, bool wideB, int regions)
    {
        if (b == BreakClass.WJ || !spaced && (a == BreakClass.WJ || a == BreakClass.GL)) return false;
        if (b == BreakClass.GL && !spaced && a is not (BreakClass.SP or BreakClass.BA or BreakClass.HY)) return false;
        if (b is BreakClass.CL or BreakClass.CP or BreakClass.EX or BreakClass.IS or BreakClass.SY) return false;
        if (a == BreakClass.OP || a == BreakClass.QU && b == BreakClass.OP || a is BreakClass.CL or BreakClass.CP && b == BreakClass.NS || a == BreakClass.B2 && b == BreakClass.B2) return false;
        if (spaced) return true;
        if (a == BreakClass.QU || b == BreakClass.QU) return false;
        if (a == BreakClass.CB || b == BreakClass.CB) return true;
        if (b is BreakClass.BA or BreakClass.HY or BreakClass.NS || a == BreakClass.BB) return false;
        if (beforeA == BreakClass.HL && a is BreakClass.HY or BreakClass.BA) return false;
        if (a == BreakClass.SY && b == BreakClass.HL || b == BreakClass.IN) return false;
        if (IsLetter(a) && b == BreakClass.NU || a == BreakClass.NU && IsLetter(b)) return false;
        if (a == BreakClass.PR && IsIdeograph(b) || IsIdeograph(a) && b == BreakClass.PO) return false;
        if (a is BreakClass.PR or BreakClass.PO && IsLetter(b) || IsLetter(a) && b is BreakClass.PR or BreakClass.PO) return false;
        if (a is BreakClass.CL or BreakClass.CP or BreakClass.NU && b is BreakClass.PO or BreakClass.PR) return false;
        if (a is BreakClass.PO or BreakClass.PR && b is BreakClass.OP or BreakClass.NU) return false;
        if (b == BreakClass.NU && a is BreakClass.HY or BreakClass.IS or BreakClass.NU or BreakClass.SY) return false;
        if (a == BreakClass.JL && b is BreakClass.JL or BreakClass.JV or BreakClass.H2 or BreakClass.H3 || a is BreakClass.JV or BreakClass.H2 && b is BreakClass.JV or BreakClass.JT || a is BreakClass.JT or BreakClass.H3 && b == BreakClass.JT) return false;
        if (IsHangul(a) && b == BreakClass.PO || a == BreakClass.PR && IsHangul(b)) return false;
        if (IsLetter(a) && IsLetter(b) || a == BreakClass.IS && IsLetter(b)) return false;
        if (b == BreakClass.OP && !wideB && (IsLetter(a) || a == BreakClass.NU) || a == BreakClass.CP && !wideA && (IsLetter(b) || b == BreakClass.NU)) return false;
        if (a == BreakClass.RI && b == BreakClass.RI) return (regions & 1) == 0;
        return !(a == BreakClass.EB && b == BreakClass.EM);
    }
}
