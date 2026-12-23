using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Editor;

/// <summary>Drawing and dragging anywhere within a panel, for what is no list of rows: timelines, nodes and the lines between them.</summary>
public sealed partial class EditorUi
{
    public Point Pointer => new(mouse.X, mouse.Y);
    /// <summary>How far the mouse went since the last frame.</summary>
    public Point PointerMoved => new(mouse.X - lastMouse.X, mouse.Y - lastMouse.Y);
    /// <summary>The right button went down on this frame, and nothing is being dragged.</summary>
    public bool RightPress => RightClicked && held == null;

    /// <summary>A place <paramref name="high"/> pixels high among the panel's rows, as wide as they are, to draw in.</summary>
    public Rectangle Field(int high)
    {
        rowCells = 0;
        var at = new Rectangle(x, y, panel.Width - Pad * 2 - 4, high);
        y += high + 4;
        if (Visible(at)) Fill(at, Well);
        return at;
    }

    /// <summary>What is left of the panel below the rows laid out, for one that does not scroll.</summary>
    public Rectangle Rest() => new(panel.X, y, panel.Width, Math.Max(0, panel.Bottom - y));

    public void Box(Rectangle at, Color color) { if (Visible(at)) Fill(at, color); }
    public void Frame(Rectangle at, Color color, int width = 1)
    {
        Box(new(at.X, at.Y, at.Width, width), color); Box(new(at.X, at.Bottom - width, at.Width, width), color);
        Box(new(at.X, at.Y, width, at.Height), color); Box(new(at.Right - width, at.Y, width, at.Height), color);
    }

    public void Stroke(Vector2 a, Vector2 b, Color color, float width = 2)
    {
        var along = b - a;
        float length = along.Length();
        if (length < .5f) return;
        batch.Draw(pixel, a, null, color, MathF.Atan2(along.Y, along.X), new Vector2(0, .5f), new Vector2(length, width), SpriteEffects.None, 0);
    }

    /// <summary>A line with a head at its middle, for which way it goes.</summary>
    public void Arrow(Vector2 a, Vector2 b, Color color, float width = 2)
    {
        Stroke(a, b, color, width);
        var along = b - a;
        if (along.LengthSquared() < 1) return;
        along.Normalize();
        Vector2 tip = (a + b) / 2 + along * 6, across = new(-along.Y, along.X);
        Stroke(tip, tip - along * 11 + across * 6, color, width + 1);
        Stroke(tip, tip - along * 11 - across * 6, color, width + 1);
    }

    public void Words(string text, int atX, int atY, Color color, int width) { if (width > 0) Write(text, atX, atY, color, width); }

    /// <summary>The mouse is there, within the panel, and drags nothing. <paramref name="help"/>: the line it then shows.</summary>
    public bool Hovers(Rectangle at, string help = null)
    {
        if (!IsOver(at)) return false;
        if (help != null) tip = help;
        return true;
    }

    /// <summary>
    /// Something that can be taken by the mouse. Pressed: the button went down on it this frame; held: it has the mouse, until the
    /// button is let go (<see cref="Holding"/> meanwhile). Of things that lie over each other the first asked is taken.
    /// </summary>
    public (bool Pressed, bool Held) Drag(string id, bool over)
    {
        if (held == null && over && Clicked && panel.Contains(mouse.X, mouse.Y)) { held = id; heldSeen = true; heldMoved = false; heldX = mouse.X; return (true, true); }
        if (held != id) return default;
        heldSeen = true;
        if (mouse.LeftButton != ButtonState.Pressed) { held = null; return default; }
        return (false, true);
    }

    /// <summary>What the mouse has goes by another name from now on (a thing in a list that changed places).</summary>
    public void Hand(string from, string to) { if (held == from) held = to; }

    /// <summary>A line that leaves to the right and arrives from the left, whichever way it goes.</summary>
    public void Wire(Vector2 a, Vector2 b, Color color, float width = 2)
    {
        float lean = Math.Clamp(Math.Abs(b.X - a.X) * .5f + Math.Abs(b.Y - a.Y) * .1f, 12, 160);
        Vector2 c = a + new Vector2(lean, 0), d = b - new Vector2(lean, 0), last = a;
        const int pieces = 20;
        for (int i = 1; i <= pieces; i++)
        {
            float t = (float)i / pieces, u = 1 - t;
            var next = a * (u * u * u) + c * (3 * u * u * t) + d * (3 * u * t * t) + b * (t * t * t);
            Stroke(last, next, color, width);
            last = next;
        }
    }

    /// <summary>Typing goes to a text box that is shown from now on.</summary>
    public void TypeInto(string id) { focus = id; focusSeen = true; }
}
