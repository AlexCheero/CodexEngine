using System;
using System.Text;

namespace CodexEngine.Typography;

/// <summary>
/// Makes a text ready to be drawn letter by letter from left to right: Arabic letters in the forms their neighbours give them,
/// marks joined with their letters where there is a character for both, lines broken where the language allows, and each line
/// in the order it is seen in. <see cref="Load"/> a text, write each character's width into <see cref="Advances"/>, then take
/// line after line with <see cref="NextLine"/> and <see cref="Visual"/>.
/// <para>It works on characters and what Unicode knows of them, not on a font's own tables: Latin, Cyrillic, Greek, Hebrew,
/// Arabic, Persian and Urdu (in its plain, not its slanting style), Chinese, Japanese and Korean come out right. Indic scripts
/// and others that need the font's rules for joined letters do not.</para>
/// Its buffers are kept, so that it allocates nothing once it has seen the longest text. One serves one thread.
/// </summary>
public sealed class TextFlow
{
    readonly Bidi bidi = new();
    char[] text = [], spare = [], line = [];
    JoiningType[] joins = [];
    LineBreak[] breaks = [];
    float[] advances = [];
    int length, paragraph = -1, paragraphEnd;
    TextDirection direction;

    /// <summary>Whether a text has anything for this class to do. If not (Western text without separate marks) it is drawn as it stands, broken at its spaces.</summary>
    public static bool Needs(ReadOnlySpan<char> text)
    {
        foreach (char c in text) if (c >= '\u0300' && Special(c)) return true;
        return false;

        static bool Special(char c) => c switch
        {
            < '\u0370' => true, < '\u0483' => false, < '\u048A' => true, < '\u0590' => false,
            < '\u1E00' => true, < '\u200B' => false,
            <= '\u200F' or '\u2028' or '\u2029' or >= '\u202A' and <= '\u202E' or >= '\u2060' and <= '\u206F' or >= '\u20D0' and <= '\u20FF' => true,
            < '\u2E80' => false, _ => c != '\uFFFD',
        };
    }

    /// <summary>The text as shaped, in the order it is read. What the other members count are its characters.</summary>
    public ReadOnlySpan<char> Text => text.AsSpan(0, length);
    /// <summary>The width of each character of <see cref="Text"/>, for whoever knows the font to fill in.</summary>
    public Span<float> Advances => advances.AsSpan(0, length);

    public void Load(ReadOnlySpan<char> source, TextDirection direction = TextDirection.Auto)
    {
        this.direction = direction;
        paragraph = -1;
        Room(source.Length + 8);
        bool marks = false, arabic = false;
        length = source.Length;
        for (int i = 0; i < length; i++)
        {
            char c = source[i];
            // (half a pair has no meaning, and the calls below refuse it)
            if (char.IsHighSurrogate(c) && !(i + 1 < length && char.IsLowSurrogate(source[i + 1])) || char.IsLowSurrogate(c) && !(i > 0 && char.IsHighSurrogate(source[i - 1]))) c = '\uFFFD';
            text[i] = c;
            marks |= c >= '\u0300' && UnicodeData.Bidi(c) == BidiClass.NSM;
            arabic |= c is >= '\u0600' and < '\u0780';
        }
        if (marks && !Text.IsNormalized(NormalizationForm.FormC))
        {
            int count;
            while (!Text.TryNormalize(spare, out count, NormalizationForm.FormC)) Array.Resize(ref spare, spare.Length * 2);
            Room(count);
            (text, spare) = (spare, text);
            length = count;
            Room(count);
        }
        if (arabic) Join();
        LineBreaker.Find(Text, breaks);
    }

    void Room(int size)
    {
        if (text.Length < size) Array.Resize(ref text, size * 2);
        if (spare.Length < size) Array.Resize(ref spare, size * 2);
        if (advances.Length >= size) return;
        advances = new float[size * 2]; breaks = new LineBreak[size * 2]; joins = new JoiningType[size * 2]; line = new char[size * 2];
    }

    /// <summary>Each Arabic letter in the form that joins it to its neighbours, lam and alef as one.</summary>
    void Join()
    {
        for (int i = 0; i < length; i++)
        {
            int code = char.IsHighSurrogate(text[i]) ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            joins[i] = UnicodeData.Joining(code);
            if (code > 0xFFFF) { joins[i + 1] = joins[i]; i++; }
        }
        int count = 0;
        // (the last letter that is not a mark reaches out to the next)
        bool reached = false;
        for (int i = 0; i < length; i++)
        {
            char c = text[i];
            var type = joins[i];
            if (type == JoiningType.T || c == 0) { if (c != 0) spare[count++] = c; continue; }
            bool before = reached && type is JoiningType.D or JoiningType.R or JoiningType.C;
            int next = i + 1;
            while (next < length && joins[next] == JoiningType.T) next++;
            bool after = type is JoiningType.D or JoiningType.L or JoiningType.C && next < length && joins[next] is JoiningType.D or JoiningType.R or JoiningType.C;
            if (c == '\u0644' && next < length && UnicodeData.LamAlef(text[next], out char both))
            {
                spare[count++] = before ? (char)(both + 1) : both;
                // (its marks stay, the alef is gone)
                text[next] = '\0'; joins[next] = JoiningType.T;
                reached = false;
                continue;
            }
            spare[count++] = UnicodeData.Form(c, after ? before ? 3 : 2 : before ? 1 : 0);
            reached = type is JoiningType.D or JoiningType.L or JoiningType.C;
        }
        (text, spare) = (spare, text);
        length = count;
    }

    /// <summary>
    /// The line that begins at <paramref name="start"/>: as much as fits the width, to the last place where it may be broken, at
    /// least a letter. Returns where the next one begins (the length: there is none). <paramref name="end"/> is the line's end
    /// without the spaces and the line break it stops at.
    /// </summary>
    public int NextLine(int start, float width, out int end)
    {
        float reach = 0;
        int may = -1, at = start;
        for (; at < length; at++)
        {
            if (at > start && breaks[at] == LineBreak.Must) { may = at; break; }
            if (at > start && breaks[at] == LineBreak.May) may = at;
            char c = text[at];
            if (c is ' ' or '\n' or '\r' or '\u2028' or '\u2029') { reach += c == ' ' ? advances[at] : 0; continue; }
            reach += advances[at];
            if (reach <= width || at == start) continue;
            if (may < 0)
            {
                // A word wider than the line: cut, but not off its marks or inside a pair.
                may = at;
                while (may > start + 1 && (char.IsLowSurrogate(text[may]) || UnicodeData.Bidi(text[may]) == BidiClass.NSM)) may--;
            }
            break;
        }
        int next = at == length ? length : may;
        end = next;
        while (end > start && text[end - 1] is ' ' or '\n' or '\r' or '\u2028' or '\u2029') end--;
        return next;
    }

    /// <summary>Whether the text ends with a line break: a last, empty line follows it.</summary>
    public bool EndsWithBreak => length > 0 && text[length - 1] is '\n' or '\r' or '\u2028' or '\u2029';

    /// <summary>Whether the paragraph a character is in runs from right to left.</summary>
    public bool RightToLeft(int at) { Paragraph(at); return bidi.Base == 1; }

    /// <summary>A line's characters from left to right as they are drawn; good until the next call.</summary>
    public ReadOnlySpan<char> Visual(int start, int end)
    {
        if (end <= start) return default;
        Paragraph(start);
        return line.AsSpan(0, bidi.Visual(start - paragraph, end - paragraph, line));
    }

    void Paragraph(int at)
    {
        if (paragraph >= 0 && at >= paragraph && (at < paragraphEnd || at == length && paragraphEnd == length)) return;
        paragraph = Math.Min(at, length);
        while (paragraph > 0 && !IsEnd(text[paragraph - 1])) paragraph--;
        paragraphEnd = Math.Min(at, length);
        while (paragraphEnd < length && !IsEnd(text[paragraphEnd])) paragraphEnd++;
        if (paragraphEnd < length) paragraphEnd++;
        bidi.Resolve(text.AsSpan(paragraph, paragraphEnd - paragraph), direction);
        static bool IsEnd(char c) => c is '\n' or '\r' or '\u2029';
    }

    /// <summary>The letter a font without <paramref name="form"/> may show instead of it; 0: none.</summary>
    public static char Plain(char form) => form >= '\uFB50' ? UnicodeData.LetterOf(form) : '\0';
    /// <summary>A mark: drawn onto the character before it, and takes no room.</summary>
    public static bool IsMark(char c) => c >= '\u0300' && UnicodeData.Bidi(c) == BidiClass.NSM;
}
