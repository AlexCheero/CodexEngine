using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>The arrows on the selected place: an arrow moves it along its axis, a square between two arrows in their plane.</summary>
public sealed class EditorGizmo
{
    static readonly N.Vector3[] Axes = [N.Vector3.UnitX, N.Vector3.UnitY, N.Vector3.UnitZ];
    static readonly Color[] Colors = [new(232, 84, 76), new(112, 206, 92), new(88, 148, 246)];
    /// <summary>Pixels: an arrow's length, how near the mouse takes one, a square's size.</summary>
    const float Length = 90, Reach = 9, Square = 20;

    int over = -1, grip = -1;   // 0..2 an axis, 3..5 the plane across axis n-3
    N.Vector3 start, offset;

    public bool Dragging => grip >= 0;
    public bool Over => over >= 0;

    /// <summary>One frame: what the mouse is over, and the place moved by a drag (true: it moved). <paramref name="snap"/>: to whole centimetres.</summary>
    public bool Update(EditorView view, ref N.Vector3 place, float mx, float my, bool pressed, bool down, bool snap)
    {
        if (grip < 0)
        {
            over = Hit(view, place, mx, my);
            if (pressed && over >= 0 && Along(view, over, place, mx, my) is { } at) { grip = over; start = place; offset = at - place; }
            return false;
        }
        if (!down) { grip = -1; return false; }
        over = grip;
        if (Along(view, grip, start, mx, my) is not { } now) return false;
        var to = now - offset;
        if (snap)
            for (int a = 0; a < 3; a++)
                if (grip < 3 ? a == grip : a != grip - 3) to[a] = MathF.Round(to[a] * 100) / 100;
        if (to == place) return false;
        place = to;
        return true;
    }

    public void Cancel() { grip = -1; over = -1; }

    /// <summary>Where the mouse's ray meets the axis' line or the plane through <paramref name="origin"/>; null when it looks along it.</summary>
    static N.Vector3? Along(EditorView view, int part, N.Vector3 origin, float mx, float my)
    {
        var (from, dir) = view.Ray(mx, my);
        if (part >= 3)
        {
            var normal = Axes[part - 3];
            float facing = N.Vector3.Dot(dir, normal);
            if (MathF.Abs(facing) < .02f) return null;
            float t = N.Vector3.Dot(origin - from, normal) / facing;
            return t > 0 ? from + dir * t : null;
        }
        // The point of the axis nearest the ray.
        var axis = Axes[part];
        float b = N.Vector3.Dot(axis, dir), across = 1 - b * b;
        if (across < 1e-3f) return null;
        var w = origin - from;
        return origin + axis * ((b * N.Vector3.Dot(dir, w) - N.Vector3.Dot(axis, w)) / across);
    }

    static (N.Vector3 U, N.Vector3 V) Plane(int across) => (Axes[(across + 1) % 3], Axes[(across + 2) % 3]);

    static int Hit(EditorView view, N.Vector3 place, float mx, float my)
    {
        if (!view.Project(place, out _)) return -1;
        float unit = view.PixelAt(place);
        var mouse = new Vector2(mx, my);
        for (int p = 0; p < 3; p++)
        {
            var (u, v) = Plane(p);
            if (MathF.Abs(N.Vector3.Dot(Axes[p], view.Forward)) < .15f) continue;
            if (view.Project(place + (u + v) * (Square * 1.5f * unit), out var middle) && Vector2.Distance(middle, mouse) < Square * .6f) return 3 + p;
        }
        int best = -1; float nearest = Reach;
        for (int a = 0; a < 3; a++)
        {
            if (!view.Project(place + Axes[a] * (12 * unit), out var from) || !view.Project(place + Axes[a] * ((Length + 14) * unit), out var to)) continue;
            var line = to - from;
            float length = line.LengthSquared();
            if (length < 100) continue;   // (seen end on)
            float t = Math.Clamp(Vector2.Dot(mouse - from, line) / length, 0, 1);
            float d = Vector2.Distance(mouse, from + line * t);
            if (d < nearest) { nearest = d; best = a; }
        }
        return best;
    }

    public void Draw(EditorView view, N.Vector3 place)
    {
        float unit = view.PixelAt(place);
        for (int p = 0; p < 3; p++)
        {
            var (u, v) = Plane(p);
            if (MathF.Abs(N.Vector3.Dot(Axes[p], view.Forward)) < .15f) continue;
            var color = over == 3 + p ? Color.Yellow : Colors[p] * .7f;
            float side = Square * unit;
            var a = place + (u + v) * side; var b = a + u * side; var c = b + v * side; var d = a + v * side;
            view.Triangle(a, b, c, color); view.Triangle(a, c, d, color);
        }
        for (int a = 0; a < 3; a++)
        {
            var axis = Axes[a];
            var color = over == a ? Color.Yellow : Colors[a];
            var tip = place + axis * (Length * unit);
            var side = N.Vector3.Cross(axis, view.Forward);
            if (side.LengthSquared() < 1e-3f) continue;
            side = N.Vector3.Normalize(side);
            // (the shaft three lines wide: a line is one pixel)
            for (int k = -1; k <= 1; k++) view.Line(place + side * (k * unit), tip + side * (k * unit), color, onTop: true);
            view.Triangle(tip + axis * (14 * unit), tip + side * (6 * unit), tip - side * (6 * unit), color);
        }
    }
}
