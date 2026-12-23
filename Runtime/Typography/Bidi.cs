using System;
using System.Collections.Generic;

namespace CodexEngine.Typography;

/// <summary>Which way a paragraph runs: as its first letter with a direction says, or as told.</summary>
public enum TextDirection : byte { Auto, LeftToRight, RightToLeft }

/// <summary>
/// The Unicode bidirectional algorithm (UAX #9), all of it: embeddings, overrides, isolates, brackets. Give it a paragraph with
/// <see cref="Resolve"/>, then each of its lines to <see cref="Visual"/>. Its buffers grow to the longest text and are kept;
/// one serves one thread.
/// </summary>
public sealed class Bidi
{
    const int Deepest = 125;
    char[] text = [];
    BidiClass[] classes = [], types = [];
    byte[] levels = [], raised = [];
    int[] match = [], sequence = [];
    int length;
    readonly (byte Level, BidiClass Override, bool Isolate)[] stack = new (byte, BidiClass, bool)[Deepest + 2];
    readonly (char Close, int At)[] brackets = new (char, int)[63];
    readonly List<(int Open, int Close)> pairs = [];
    readonly List<int> isolates = [];

    /// <summary>The paragraph's own level: 0 left to right, 1 right to left.</summary>
    public int Base { get; private set; }
    /// <summary>The level of each character of the paragraph; odd ones run right to left.</summary>
    public ReadOnlySpan<byte> Levels => levels.AsSpan(0, length);

    static bool IsInitiator(BidiClass c) => c is BidiClass.LRI or BidiClass.RLI or BidiClass.FSI;
    static bool IsRemoved(BidiClass c) => c is BidiClass.LRE or BidiClass.RLE or BidiClass.LRO or BidiClass.RLO or BidiClass.PDF or BidiClass.BN;
    static bool IsNeutral(BidiClass c) => c is BidiClass.B or BidiClass.S or BidiClass.WS or BidiClass.ON or BidiClass.PDI || IsInitiator(c);

    /// <param name="paragraph">One paragraph; a line break in it would have to be its last character.</param>
    public void Resolve(ReadOnlySpan<char> paragraph, TextDirection direction = TextDirection.Auto)
    {
        length = paragraph.Length;
        if (text.Length < length)
        {
            int size = Math.Max(64, length * 2);
            text = new char[size]; classes = new BidiClass[size]; types = new BidiClass[size]; levels = new byte[size]; raised = new byte[size]; match = new int[size]; sequence = new int[size];
        }
        paragraph.CopyTo(text);
        for (int i = 0; i < length; i++)
        {
            int code = text[i];
            // (both halves of a pair have the class of what they stand for)
            if (char.IsHighSurrogate(text[i]) && i + 1 < length && char.IsLowSurrogate(text[i + 1])) code = char.ConvertToUtf32(text[i], text[i + 1]);
            classes[i] = types[i] = UnicodeData.Bidi(code);
            if (code > 0xFFFF) { classes[i + 1] = types[i + 1] = classes[i]; i++; }
        }
        Match();
        Base = direction switch { TextDirection.LeftToRight => 0, TextDirection.RightToLeft => 1, _ => FirstStrong(0, length) == 1 ? 1 : 0 };
        Explicit();
        Sequences();
        // What the algorithm leaves out goes with the character before it.
        for (int i = 0; i < length; i++) if (IsRemoved(classes[i])) levels[i] = i > 0 ? levels[i - 1] : (byte)Base;
    }

    /// <summary>BD9: each isolate initiator's own end (the length: it has none), and each end's initiator (-1: none).</summary>
    void Match()
    {
        isolates.Clear();
        for (int i = 0; i < length; i++)
        {
            match[i] = -1;
            if (IsInitiator(classes[i])) { match[i] = length; isolates.Add(i); }
            else if (classes[i] == BidiClass.PDI && isolates.Count > 0)
            {
                int from = isolates[^1];
                isolates.RemoveAt(isolates.Count - 1);
                match[from] = i; match[i] = from;
            }
        }
    }

    /// <summary>P2, P3: the level the first strong character asks for, what is isolated left out; -1: there is none.</summary>
    int FirstStrong(int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            if (classes[i] == BidiClass.L) return 0;
            if (classes[i] is BidiClass.R or BidiClass.AL) return 1;
            if (IsInitiator(classes[i])) i = match[i];
        }
        return -1;
    }

    /// <summary>X1 to X8: levels from the embeddings, overrides and isolates.</summary>
    void Explicit()
    {
        int depth = 0, overIsolates = 0, overEmbeddings = 0, validIsolates = 0;
        stack[0] = ((byte)Base, BidiClass.ON, false);
        for (int i = 0; i < length; i++)
        {
            var c = classes[i];
            ref readonly var top = ref stack[depth];
            switch (c)
            {
                case BidiClass.RLE: case BidiClass.LRE: case BidiClass.RLO: case BidiClass.LRO:
                {
                    levels[i] = top.Level;
                    bool right = c is BidiClass.RLE or BidiClass.RLO;
                    int next = right ? (top.Level + 1) | 1 : (top.Level + 2) & ~1;
                    if (next <= Deepest && overIsolates == 0 && overEmbeddings == 0)
                        stack[++depth] = ((byte)next, c == BidiClass.RLO ? BidiClass.R : c == BidiClass.LRO ? BidiClass.L : BidiClass.ON, false);
                    else if (overIsolates == 0) overEmbeddings++;
                    break;
                }
                case BidiClass.RLI: case BidiClass.LRI: case BidiClass.FSI:
                {
                    levels[i] = top.Level;
                    if (top.Override != BidiClass.ON) types[i] = top.Override;
                    bool right = c == BidiClass.RLI || c == BidiClass.FSI && FirstStrong(i + 1, match[i]) == 1;
                    int next = right ? (top.Level + 1) | 1 : (top.Level + 2) & ~1;
                    if (next <= Deepest && overIsolates == 0 && overEmbeddings == 0) { validIsolates++; stack[++depth] = ((byte)next, BidiClass.ON, true); }
                    else overIsolates++;
                    break;
                }
                case BidiClass.PDI:
                    if (overIsolates > 0) overIsolates--;
                    else if (validIsolates > 0)
                    {
                        overEmbeddings = 0;
                        while (!stack[depth].Isolate) depth--;
                        depth--; validIsolates--;
                    }
                    levels[i] = stack[depth].Level;
                    if (stack[depth].Override != BidiClass.ON) types[i] = stack[depth].Override;
                    break;
                case BidiClass.PDF:
                    levels[i] = top.Level;
                    if (overIsolates > 0) break;
                    if (overEmbeddings > 0) overEmbeddings--;
                    else if (!top.Isolate && depth > 0) depth--;
                    break;
                case BidiClass.B: levels[i] = (byte)Base; break;
                case BidiClass.BN: levels[i] = top.Level; break;
                default:
                    levels[i] = top.Level;
                    if (top.Override != BidiClass.ON) types[i] = top.Override;
                    break;
            }
        }
    }

    /// <summary>X10: each isolating run sequence on its own: the runs of one level that follow each other but for what is isolated between them.</summary>
    void Sequences()
    {
        // (the levels are told apart as the explicit ones: what the types add waits to the end)
        Array.Clear(raised, 0, length);
        int before = -1;
        for (int i = 0; i < length; i++)
        {
            if (IsRemoved(classes[i])) continue;
            bool starts = before < 0 || levels[before] != levels[i];
            int previous = before;
            before = i;
            // (one that begins with the end of an isolate goes on from its initiator)
            if (!starts || classes[i] == BidiClass.PDI && match[i] >= 0) continue;
            int count = 0, last, at = i;
            byte level = levels[i];
            while (true)
            {
                last = at;
                for (; at < length; at++)
                {
                    if (IsRemoved(classes[at])) continue;
                    if (levels[at] != level) break;
                    sequence[count++] = last = at;
                }
                if (!IsInitiator(classes[last]) || match[last] == length) break;
                at = match[last];
            }
            int after = last + 1;
            while (after < length && IsRemoved(classes[after])) after++;
            int following = after == length || IsInitiator(classes[last]) ? Base : levels[after];
            Weak(count, Direction(Math.Max(level, previous < 0 ? Base : levels[previous])));
            Neutral(count, level, Direction(Math.Max(level, previous < 0 ? Base : levels[previous])), Direction(Math.Max(level, following)));
            for (int k = 0; k < count; k++)
            {
                // I1, I2
                var type = types[sequence[k]];
                raised[sequence[k]] = (level & 1) == 0 ? type == BidiClass.R ? (byte)1 : type is BidiClass.AN or BidiClass.EN ? (byte)2 : (byte)0 : type != BidiClass.R ? (byte)1 : (byte)0;
            }
        }
        for (int i = 0; i < length; i++) levels[i] += raised[i];
    }

    static BidiClass Direction(int level) => (level & 1) == 0 ? BidiClass.L : BidiClass.R;
    ref BidiClass Type(int k) => ref types[sequence[k]];

    /// <summary>W1 to W7: marks and numbers.</summary>
    void Weak(int count, BidiClass start)
    {
        var last = start;
        for (int k = 0; k < count; k++)
        {
            ref var type = ref Type(k);
            if (type == BidiClass.NSM) type = last == BidiClass.PDI || IsInitiator(last) ? BidiClass.ON : last;
            last = type;
        }
        var strong = start;
        for (int k = 0; k < count; k++)
        {
            ref var type = ref Type(k);
            if (type is BidiClass.L or BidiClass.R or BidiClass.AL) strong = type;
            else if (type == BidiClass.EN && strong == BidiClass.AL) type = BidiClass.AN;
        }
        for (int k = 0; k < count; k++) if (Type(k) == BidiClass.AL) Type(k) = BidiClass.R;
        for (int k = 1; k < count - 1; k++)
        {
            ref var type = ref Type(k);
            var (a, b) = (Type(k - 1), Type(k + 1));
            if (type == BidiClass.ES && a == BidiClass.EN && b == BidiClass.EN) type = BidiClass.EN;
            else if (type == BidiClass.CS && a == b && (a is BidiClass.EN or BidiClass.AN)) type = a;
        }
        for (int k = 0; k < count; k++)
        {
            if (Type(k) != BidiClass.ET) continue;
            int end = k;
            while (end < count && Type(end) == BidiClass.ET) end++;
            var to = k > 0 && Type(k - 1) == BidiClass.EN || end < count && Type(end) == BidiClass.EN ? BidiClass.EN : BidiClass.ON;
            for (; k < end; k++) Type(k) = to;
            k--;
        }
        strong = start;
        for (int k = 0; k < count; k++)
        {
            ref var type = ref Type(k);
            if (type is BidiClass.ES or BidiClass.CS) type = BidiClass.ON;
            else if (type is BidiClass.L or BidiClass.R) strong = type;
            else if (type == BidiClass.EN && strong == BidiClass.L) type = BidiClass.L;
        }
    }

    /// <summary>The direction a type counts as beside neutrals: a number runs as right to left; ON: none.</summary>
    static BidiClass Side(BidiClass type) => type switch { BidiClass.L => BidiClass.L, BidiClass.R or BidiClass.EN or BidiClass.AN => BidiClass.R, _ => BidiClass.ON };

    /// <summary>N0 to N2: brackets, then what has no direction of its own.</summary>
    void Neutral(int count, int level, BidiClass start, BidiClass end)
    {
        var own = Direction(level);
        FindBrackets(count);
        foreach (var (open, close) in pairs)
        {
            bool inside = false, other = false;
            for (int k = open + 1; k < close; k++)
            {
                var side = Side(Type(k));
                if (side == own) { inside = true; break; }
                other |= side != BidiClass.ON;
            }
            if (!inside && !other) continue;
            var to = own;
            if (!inside)
            {
                var context = start;
                for (int k = open - 1; k >= 0; k--) if (Side(Type(k)) is var side && side != BidiClass.ON) { context = side; break; }
                // (the other direction inside, and before it too: the brackets belong to that)
                if (context != own) to = context;
            }
            Set(open, to); Set(close, to);
        }
        for (int k = 0; k < count; k++)
        {
            if (!IsNeutral(Type(k))) continue;
            int last = k;
            while (last < count && IsNeutral(Type(last))) last++;
            var before = k > 0 ? Side(Type(k - 1)) : start;
            var after = last < count ? Side(Type(last)) : end;
            var to = before == after ? before : own;
            for (; k < last; k++) Type(k) = to;
            k--;
        }

        void Set(int k, BidiClass to)
        {
            Type(k) = to;
            // (marks on a bracket go with it)
            for (int m = k + 1; m < count && classes[sequence[m]] == BidiClass.NSM; m++) Type(m) = to;
        }
    }

    /// <summary>BD16: the pairs of brackets of the sequence, in the order of the opening ones.</summary>
    void FindBrackets(int count)
    {
        pairs.Clear();
        int open = 0;
        for (int k = 0; k < count; k++)
        {
            if (Type(k) != BidiClass.ON) continue;
            char c = Canonical(text[sequence[k]]);
            if (UnicodeData.Closing(c, out char close))
            {
                if (open == brackets.Length) { pairs.Clear(); return; }
                brackets[open++] = (Canonical(close), k);
            }
            else if (UnicodeData.Opening(c, out _))
                for (int s = open - 1; s >= 0; s--)
                {
                    if (brackets[s].Close != c) continue;
                    // (in order as they come: nested ones close first)
                    int at = pairs.Count;
                    while (at > 0 && pairs[at - 1].Open > brackets[s].At) at--;
                    pairs.Insert(at, (brackets[s].At, k));
                    open = s;
                    break;
                }
        }
        static char Canonical(char c) => c switch { '\u2329' => '\u3008', '\u232A' => '\u3009', _ => c };
    }

    /// <summary>
    /// A line of the paragraph as it is drawn from left to right (L1 to L4): runs turned round, mirrored characters mirrored,
    /// marks after what they stand on, and characters that only steer the layout left out. Returns how many were written.
    /// </summary>
    public int Visual(int from, int to, Span<char> into)
    {
        // Spaces at the end, and before a tab, stand with the paragraph.
        bool trailing = true;
        int highest = 0, lowestOdd = int.MaxValue;
        for (int i = to - 1; i >= from; i--)
        {
            var c = classes[i];
            if (c is BidiClass.S or BidiClass.B) trailing = true;
            else if (!(c == BidiClass.WS || IsInitiator(c) || c == BidiClass.PDI || IsRemoved(c))) trailing = false;
            int level = trailing ? Base : levels[i];
            types[i] = (BidiClass)level;                    // (the types are done with: the line's levels take their place)
            highest = Math.Max(highest, level);
            if ((level & 1) != 0) lowestOdd = Math.Min(lowestOdd, level);
        }
        for (int i = from; i < to; i++) sequence[i - from] = i;
        var order = sequence.AsSpan(0, to - from);
        for (int level = highest; level >= lowestOdd; level--)
            for (int i = 0; i < order.Length; i++)
            {
                if ((int)types[order[i]] < level) continue;
                int end = i;
                while (end < order.Length && (int)types[order[end]] >= level) end++;
                order[i..end].Reverse();
                i = end;
            }
        int count = 0;
        for (int i = 0; i < order.Length; i++)
        {
            int at = order[i];
            if (((int)types[at] & 1) == 0) { Write(at, false, into, ref count); continue; }
            // A run from right to left has its marks, and the second half of a pair, before what they belong to.
            int end = i;
            while (end + 1 < order.Length && order[end + 1] == order[end] - 1 && (classes[order[end]] == BidiClass.NSM || char.IsLowSurrogate(text[order[end]]))) end++;
            for (int k = end; k >= i; k--) Write(order[k], true, into, ref count);
            i = end;
        }
        return count;
    }

    void Write(int at, bool right, Span<char> into, ref int count)
    {
        char c = text[at];
        if (IsRemoved(classes[at]) || IsInitiator(classes[at]) || classes[at] is BidiClass.PDI or BidiClass.B || c is '\u200E' or '\u200F' or '\u061C') return;
        into[count++] = right ? UnicodeData.Mirror(c) : c;
    }
}
