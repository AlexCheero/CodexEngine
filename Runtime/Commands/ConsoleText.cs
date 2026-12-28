namespace CodexEngine.Commands;

/// <summary>Lays a console's lines out in rows of a width.</summary>
public static class ConsoleText
{
    /// <summary>Adds the rows of a line: broken between words (inside one only when it is wider than a row), and going on under the line's
    /// second column when it has one (text, two or more spaces, text), else under its beginning. A line's own breaks are kept.</summary>
    public static void Wrap(string line, int width, List<string> rows)
    {
        width = Math.Max(1, width);
        if (line.Length <= width && line.IndexOf('\n') < 0) { rows.Add(line); return; }
        foreach (string part in line.Split('\n'))
        {
            string text = part.TrimEnd();
            int indent = Column(text);
            if (indent > width / 2) indent = Lead(text);
            if (indent > width / 2) { text = text.TrimStart(); indent = 0; }
            string margin = new(' ', indent);
            int from = 0, room = width;
            while (text.Length - from > room)
            {
                // The last space that leaves something on the row (the margin of the first one is no place to break).
                int least = from == 0 ? indent : from;
                int cut = text.LastIndexOf(' ', from + room, from + room - least);
                bool between = cut > least;
                if (!between) cut = from + room;
                rows.Add((from == 0 ? "" : margin) + text[from..cut].TrimEnd());
                from = cut;
                while (from < text.Length && text[from] == ' ') from++;
                room = width - indent;
            }
            if (from < text.Length || from == 0) rows.Add((from == 0 ? "" : margin) + text[from..]);
        }
    }

    static int Lead(string text) { int i = 0; while (i < text.Length && text[i] == ' ') i++; return i; }

    static int Column(string text)
    {
        int lead = Lead(text), gap = text.IndexOf("  ", lead, StringComparison.Ordinal);
        if (gap < 0) return lead;
        while (gap < text.Length && text[gap] == ' ') gap++;
        return gap;
    }
}
