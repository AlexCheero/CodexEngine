using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// A plain face for a tool's text, drawn over <see cref="SpriteBatch"/> (non-premultiplied blending): printable ASCII in a picture of
/// 16 x 6 cells, one width for all. The built-in one (DejaVu Sans Mono, Fonts/DejaVu-LICENSE.txt) needs no file of the game's.
/// Not a user interface's text (that is the Ui project's); for a console, a readout, a label in the world.
/// </summary>
public sealed class GridFont : IDisposable
{
    readonly Texture2D texture;
    readonly int cellWidth, cellHeight;
    readonly float advance, authored;

    /// <summary>The built-in face.</summary>
    public GridFont(GraphicsDevice gpu)
    {
        using var stream = typeof(GridFont).Assembly.GetManifestResourceStream("CodexEngine.Rendering.GridFont.png");
        texture = Texture2D.FromStream(gpu, stream);
        (cellWidth, cellHeight, advance, authored) = (22, 40, 18, 38);
    }

    /// <summary>A face of the game's: 16 cells a row from the space on, the pen's step and the height it was drawn at, all in the picture's pixels.</summary>
    public GridFont(GraphicsDevice gpu, Stream picture, int cellWidth, int cellHeight, float advance, float authored)
    {
        texture = Texture2D.FromStream(gpu, picture);
        (this.cellWidth, this.cellHeight, this.advance, this.authored) = (cellWidth, cellHeight, advance, authored);
    }

    public float Width(int characters, float height) => characters * advance * height / authored;
    public float Width(string s, float height) => Width(s.Length, height);

    /// <summary>Draws the text from its top left corner, with a drop shadow unless told not to; where the next character would go.
    /// Characters the face lacks leave their place empty. Allocates nothing.</summary>
    public float Draw(SpriteBatch batch, ReadOnlySpan<char> s, float x, float y, float height, Color color, bool shadow = true)
    {
        float step = advance * height / authored;
        foreach (char c in s) { Draw(batch, c, x, y, height, color, shadow); x += step; }
        return x;
    }

    public void Draw(SpriteBatch batch, char c, float x, float y, float height, Color color, bool shadow = true)
    {
        int glyph = c - 32;
        if (glyph <= 0 || glyph >= 95) return;
        float scale = height / authored;
        var source = new Rectangle(glyph % 16 * cellWidth, glyph / 16 * cellHeight, cellWidth, cellHeight);
        if (shadow)
        {
            float off = Math.Max(1, height / 14);
            batch.Draw(texture, new Vector2(x + off, y + off), source, new Color(0, 0, 0, (int)(color.A * .8f)), 0, Vector2.Zero, scale, SpriteEffects.None, 0);
        }
        batch.Draw(texture, new Vector2(x, y), source, color, 0, Vector2.Zero, scale, SpriteEffects.None, 0);
    }

    public void Dispose() => texture.Dispose();
}
