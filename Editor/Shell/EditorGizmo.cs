using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Editor;

public enum GizmoMode { Move, Turn, Size }

/// <summary>What a frame did to the gizmo: its drag began, or took what it holds further.</summary>
public enum GizmoStep { None, Grabbed, Dragged }

/// <summary>
/// The handles on the selected place. Moving: an arrow along its axis, a square between two arrows in their plane. Turning: a
/// ring about each axis. Size: one handle, the transform has one scale. A drag is told from where it began
/// (<see cref="Pivot"/> to <see cref="Place"/>, <see cref="Turn"/>, <see cref="Size"/>), so it can be laid over what was grabbed with no error adding up.
/// </summary>
public sealed class EditorGizmo
{
    /// <summary>The handles' directions: the prefab's axes or the entity's own. A drag keeps those it began with.</summary>
    readonly N.Vector3[] axes = [N.Vector3.UnitX, N.Vector3.UnitY, N.Vector3.UnitZ];
    static readonly Color[] Colors = [new(232, 84, 76), new(112, 206, 92), new(88, 148, 246)];
    /// <summary>Pixels: an arrow's length and a ring's radius, how near the mouse takes one, a square's size.</summary>
    const float Length = 90, Reach = 9, Square = 20;
    const int RingSteps = 48;
    /// <summary>What a turn snaps to (radians).</summary>
    const float TurnStep = 5 * MathF.PI / 180;
    /// <summary>A ring seen flatter than this is dragged along itself on the screen, not round its centre.</summary>
    const float Flat = .3f;

    int over = -1, grip = -1;   // moving: 0..2 an axis, 3..5 the plane across axis n-3; turning: the ring's axis; size: 0
    N.Vector3 offset;
    Vector2 from;
    /// <summary>The ring's point under the mouse (from its centre, length 1), which way a flat ring is dragged, and the angles: so far, under the mouse last, applied.</summary>
    N.Vector3 handle;
    Vector2? slide;
    float turned, lastAngle, applied;

    public GizmoMode Mode { get; private set; }
    /// <summary>The arrows and rings follow the selected entity's own axes.</summary>
    public bool Own { get; private set; }
    public bool Dragging => grip >= 0;
    public bool Over => over >= 0;

    /// <summary>Where the drag began and where that is now.</summary>
    public N.Vector3 Pivot { get; private set; }
    public N.Vector3 Place { get; private set; }
    /// <summary>The turn about the pivot and the size, both since the drag began.</summary>
    public N.Quaternion Turn { get; private set; } = N.Quaternion.Identity;
    public float Size { get; private set; } = 1;

    public void Use(GizmoMode mode) { Cancel(); Mode = mode; }
    public void UseOwn(bool own) { Cancel(); Own = own; }
    public void Cancel() { grip = -1; over = -1; }

    /// <summary>Lays the axes for an entity turned so; not while they are dragged.</summary>
    void Aim(N.Quaternion turn)
    {
        if (grip >= 0) return;
        turn = Own && turn.LengthSquared() > 1e-6f ? N.Quaternion.Normalize(turn) : N.Quaternion.Identity;
        axes[0] = N.Vector3.Transform(N.Vector3.UnitX, turn);
        axes[1] = N.Vector3.Transform(N.Vector3.UnitY, turn);
        axes[2] = N.Vector3.Transform(N.Vector3.UnitZ, turn);
    }

    /// <summary>One frame at the selected place, the entity turned by <paramref name="turn"/>. <paramref name="snap"/>: to whole centimetres (along its own axes: of the way moved), 5 degrees, tenths of the size.</summary>
    public GizmoStep Update(EditorView view, N.Vector3 place, N.Quaternion turn, float mx, float my, bool pressed, bool down, bool snap)
    {
        Aim(turn);
        if (grip < 0)
        {
            over = Mode switch { GizmoMode.Move => HitArrows(view, place, mx, my), GizmoMode.Turn => HitRings(view, place, mx, my), _ => HitSize(view, place, mx, my) };
            return pressed && over >= 0 && Grab(view, place, mx, my) ? GizmoStep.Grabbed : GizmoStep.None;
        }
        if (!down) { grip = -1; return GizmoStep.None; }
        over = grip;
        return (Mode switch { GizmoMode.Move => DragMove(view, mx, my, snap), GizmoMode.Turn => DragTurn(view, mx, my, snap), _ => DragSize(mx, my, snap) })
            ? GizmoStep.Dragged : GizmoStep.None;
    }

    bool Grab(EditorView view, N.Vector3 place, float mx, float my)
    {
        if (Mode == GizmoMode.Move)
        {
            if (Along(view, over, place, mx, my) is not { } at) return false;
            offset = at - place;
        }
        else if (Mode == GizmoMode.Turn)
        {
            var axis = axes[over];
            slide = null;
            if (MathF.Abs(N.Vector3.Dot(axis, view.Ray(mx, my).Direction)) < Flat || AngleUnder(view, over, place, mx, my) is not { } angle)
            {
                float radius = Length * view.PixelAt(place);
                var point = place + handle * radius;
                if (!view.Project(point, out var a) || !view.Project(point + N.Vector3.Cross(axis, handle) * (radius * .1f), out var b) || a == b) return false;
                slide = Vector2.Normalize(b - a);
            }
            else lastAngle = angle;
        }
        grip = over;
        Pivot = Place = place; Turn = N.Quaternion.Identity; Size = 1;
        from = new Vector2(mx, my);
        turned = applied = 0;
        return true;
    }

    // ---------------------------------------------------------------- moving
    bool DragMove(EditorView view, float mx, float my, bool snap)
    {
        if (Along(view, grip, Pivot, mx, my) is not { } now) return false;
        var to = now - offset;
        if (snap && Own)
        {
            var way = to - Pivot;
            to = Pivot;
            for (int a = 0; a < 3; a++)
                if (grip < 3 ? a == grip : a != grip - 3) to += axes[a] * (MathF.Round(N.Vector3.Dot(way, axes[a]) * 100) / 100);
        }
        else if (snap)
            for (int a = 0; a < 3; a++)
                if (grip < 3 ? a == grip : a != grip - 3) to[a] = MathF.Round(to[a] * 100) / 100;
        if (to == Place) return false;
        Place = to;
        return true;
    }

    /// <summary>Where the mouse's ray meets the axis' line or the plane through <paramref name="origin"/>; null when it looks along it.</summary>
    N.Vector3? Along(EditorView view, int part, N.Vector3 origin, float mx, float my)
    {
        var (from, dir) = view.Ray(mx, my);
        if (part >= 3)
        {
            var normal = axes[part - 3];
            float facing = N.Vector3.Dot(dir, normal);
            if (MathF.Abs(facing) < .02f) return null;
            float t = N.Vector3.Dot(origin - from, normal) / facing;
            return t > 0 ? from + dir * t : null;
        }
        // The point of the axis nearest the ray.
        var axis = axes[part];
        float b = N.Vector3.Dot(axis, dir), across = 1 - b * b;
        if (across < 1e-3f) return null;
        var w = origin - from;
        return origin + axis * ((b * N.Vector3.Dot(dir, w) - N.Vector3.Dot(axis, w)) / across);
    }

    (N.Vector3 U, N.Vector3 V) Plane(int across) => (axes[(across + 1) % 3], axes[(across + 2) % 3]);

    int HitArrows(EditorView view, N.Vector3 place, float mx, float my)
    {
        if (!view.Project(place, out _)) return -1;
        float unit = view.PixelAt(place);
        var mouse = new Vector2(mx, my);
        for (int p = 0; p < 3; p++)
        {
            var (u, v) = Plane(p);
            if (MathF.Abs(N.Vector3.Dot(axes[p], view.Forward)) < .15f) continue;
            if (view.Project(place + (u + v) * (Square * 1.5f * unit), out var middle) && Vector2.Distance(middle, mouse) < Square * .6f) return 3 + p;
        }
        int best = -1; float nearest = Reach;
        for (int a = 0; a < 3; a++)
        {
            if (!view.Project(place + axes[a] * (12 * unit), out var from) || !view.Project(place + axes[a] * ((Length + 14) * unit), out var to)) continue;
            if (Vector2.DistanceSquared(from, to) < 100) continue;   // (seen end on)
            float d = Distance(mouse, from, to, out _);
            if (d < nearest) { nearest = d; best = a; }
        }
        return best;
    }

    static float Distance(Vector2 mouse, Vector2 from, Vector2 to, out float t)
    {
        var line = to - from;
        t = Math.Clamp(Vector2.Dot(mouse - from, line) / line.LengthSquared(), 0, 1);
        return Vector2.Distance(mouse, from + line * t);
    }

    // ---------------------------------------------------------------- turning
    bool DragTurn(EditorView view, float mx, float my, bool snap)
    {
        if (slide is { } way) turned = Vector2.Dot(new Vector2(mx, my) - from, way) / Length;
        else
        {
            if (AngleUnder(view, grip, Pivot, mx, my) is not { } now) return false;
            // (step by step, so it goes on past half a turn)
            turned += MathF.IEEERemainder(now - lastAngle, MathF.Tau);
            lastAngle = now;
        }
        float angle = snap ? MathF.Round(turned / TurnStep) * TurnStep : turned;
        if (angle == applied) return false;
        applied = angle;
        Turn = N.Quaternion.CreateFromAxisAngle(axes[grip], angle);
        return true;
    }

    /// <summary>The angle of the mouse round an axis through a place.</summary>
    float? AngleUnder(EditorView view, int axis, N.Vector3 place, float mx, float my)
    {
        if (Along(view, 3 + axis, place, mx, my) is not { } at) return null;
        var (u, v) = Plane(axis);
        at -= place;
        return MathF.Atan2(N.Vector3.Dot(at, v), N.Vector3.Dot(at, u));
    }

    N.Vector3 OnRing(int axis, int step)
    {
        var (u, v) = Plane(axis);
        float t = MathF.Tau * step / RingSteps;
        return u * MathF.Cos(t) + v * MathF.Sin(t);
    }

    /// <summary>The far half of a ring is neither drawn nor taken.</summary>
    static bool Behind(EditorView view, N.Vector3 direction) => N.Vector3.Dot(direction, view.Forward) > .1f;

    int HitRings(EditorView view, N.Vector3 place, float mx, float my)
    {
        if (!view.Project(place, out _)) return -1;
        float radius = Length * view.PixelAt(place);
        var mouse = new Vector2(mx, my);
        int best = -1; float nearest = Reach;
        for (int a = 0; a < 3; a++)
            for (int i = 0; i < RingSteps; i++)
            {
                N.Vector3 one = OnRing(a, i), two = OnRing(a, i + 1);
                if (Behind(view, one) || Behind(view, two) || !view.Project(place + one * radius, out var from) || !view.Project(place + two * radius, out var to)) continue;
                if (Vector2.DistanceSquared(from, to) < 4) continue;   // (seen end on: it could not be dragged)
                float d = Distance(mouse, from, to, out float t);
                if (d < nearest) { nearest = d; best = a; handle = N.Vector3.Normalize(N.Vector3.Lerp(one, two, t)); }
            }
        return best;
    }

    // ---------------------------------------------------------------- size
    static N.Vector3 SizeWay(EditorView view) => (view.Right + view.Up) * .70710678f;

    static int HitSize(EditorView view, N.Vector3 place, float mx, float my)
    {
        float unit = view.PixelAt(place);
        var way = SizeWay(view);
        return view.Project(place + way * (12 * unit), out var from) && view.Project(place + way * ((Length + 6) * unit), out var to)
            && Distance(new Vector2(mx, my), from, to, out _) < Reach ? 0 : -1;
    }

    bool DragSize(float mx, float my, bool snap)
    {
        float size = MathF.Exp((mx - from.X - (my - from.Y)) * .70710678f / Length);
        if (snap) size = Math.Max(.1f, MathF.Round(size * 10) / 10);
        if (size == Size) return false;
        Size = size;
        return true;
    }

    // ---------------------------------------------------------------- drawing
    public void Draw(EditorView view, N.Vector3 place, N.Quaternion turn)
    {
        Aim(turn);
        if (Mode == GizmoMode.Move) DrawArrows(view, place);
        else if (Mode == GizmoMode.Turn) DrawRings(view, place);
        else
        {
            float unit = view.PixelAt(place);
            var color = over == 0 ? Color.Yellow : new Color(214, 214, 214);
            var way = SizeWay(view);
            var tip = place + way * (Length * unit);
            Thick(view, place, tip, N.Vector3.Cross(way, view.Forward), unit, color);
            view.Dot(tip, 13, color);
            if (Dragging) view.Word(tip, FormattableString.Invariant($"x{Size:0.00}"), Color.Yellow);
        }
    }

    void DrawRings(EditorView view, N.Vector3 place)
    {
        float unit = view.PixelAt(place), radius = Length * unit;
        for (int a = 0; a < 3; a++)
        {
            if (Dragging && a != grip) continue;
            var color = over == a ? Color.Yellow : Colors[a];
            for (int i = 0; i < RingSteps; i++)
            {
                N.Vector3 one = OnRing(a, i), two = OnRing(a, i + 1);
                if (!Dragging && (Behind(view, one) || Behind(view, two))) continue;
                for (int k = -1; k <= 1; k++) view.Line(place + one * (radius + k * unit), place + two * (radius + k * unit), color, onTop: true);
            }
        }
        if (!Dragging) return;
        // From where it was taken to where that is now.
        var to = place + N.Vector3.Transform(handle, Turn) * radius;
        view.Line(place, place + handle * radius, Colors[grip], onTop: true);
        view.Line(place, to, Color.Yellow, onTop: true);
        view.Word(to, FormattableString.Invariant($"{applied * 180 / MathF.PI:0.0} deg"), Color.Yellow);
    }

    /// <summary>A line three pixels wide (a line is one).</summary>
    static void Thick(EditorView view, N.Vector3 a, N.Vector3 b, N.Vector3 side, float unit, Color color)
    {
        for (int k = -1; k <= 1; k++) view.Line(a + side * (k * unit), b + side * (k * unit), color, onTop: true);
    }

    void DrawArrows(EditorView view, N.Vector3 place)
    {
        float unit = view.PixelAt(place);
        for (int p = 0; p < 3; p++)
        {
            var (u, v) = Plane(p);
            if (MathF.Abs(N.Vector3.Dot(axes[p], view.Forward)) < .15f) continue;
            var color = over == 3 + p ? Color.Yellow : Colors[p] * .7f;
            float side = Square * unit;
            var a = place + (u + v) * side; var b = a + u * side; var c = b + v * side; var d = a + v * side;
            view.Triangle(a, b, c, color); view.Triangle(a, c, d, color);
        }
        for (int a = 0; a < 3; a++)
        {
            var axis = axes[a];
            var color = over == a ? Color.Yellow : Colors[a];
            var tip = place + axis * (Length * unit);
            var side = N.Vector3.Cross(axis, view.Forward);
            if (side.LengthSquared() < 1e-3f) continue;
            side = N.Vector3.Normalize(side);
            Thick(view, place, tip, side, unit, color);
            view.Triangle(tip + axis * (14 * unit), tip + side * (6 * unit), tip - side * (6 * unit), color);
        }
    }
}
