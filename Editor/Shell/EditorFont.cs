using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Editor;

/// <summary>A baked bitmap font (a BMFont text .fnt and its pages: Editor/Fonts). One advance for every letter (DejaVu Sans Mono).</summary>
public sealed class EditorFont : IDisposable
{
    readonly record struct Glyph(Rectangle Source, int X, int Y, int Page);
    readonly Dictionary<char, Glyph> glyphs = new();
    readonly List<Texture2D> pages = new();
    public readonly int Advance = 10, Height = 19;

    public EditorFont(GraphicsDevice gpu, string folder, int size)
    {
        var file = Directory.GetFiles(folder, $"Font{size}DejaVu_Sans_Mono*_o1.fnt").FirstOrDefault() ?? throw new FileNotFoundException($"No baked font of size {size} in {folder}");
        foreach (var line in File.ReadLines(file))
        {
            int Value(string name)
            {
                int at = line.IndexOf(" " + name + "=", StringComparison.Ordinal);
                if (at < 0) return 0;
                at += name.Length + 2;
                int end = at;
                while (end < line.Length && (char.IsDigit(line[end]) || line[end] == '-')) end++;
                return int.Parse(line.AsSpan(at, end - at));
            }
            if (line.StartsWith("common ")) Height = Value("lineHeight");
            else if (line.StartsWith("page "))
            {
                int from = line.IndexOf("file=\"", StringComparison.Ordinal) + 6;
                using var png = File.OpenRead(Path.Combine(folder, line[from..line.IndexOf('"', from)]));
                pages.Add(Texture2D.FromStream(gpu, png));
            }
            else if (line.StartsWith("char "))
            {
                char c = (char)Value("id");
                glyphs[c] = new Glyph(new Rectangle(Value("x"), Value("y"), Value("width"), Value("height")), Value("xoffset"), Value("yoffset"), Value("page"));
                if (c == 'x') Advance = Value("xadvance");
            }
        }
    }

    public void Draw(SpriteBatch batch, ReadOnlySpan<char> text, int x, int y, Color color)
    {
        foreach (char c in text)
        {
            if (c != ' ' && (glyphs.TryGetValue(c, out var g) || glyphs.TryGetValue('?', out g)))
                batch.Draw(pages[g.Page], new Vector2(x + g.X, y + g.Y), g.Source, color);
            x += Advance;
        }
    }

    public void Dispose() { foreach (var p in pages) p.Dispose(); }
}
