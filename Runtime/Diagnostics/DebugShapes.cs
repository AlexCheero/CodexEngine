using System.Numerics;

namespace CodexEngine.Diagnostics;

/// <summary>A debug shape's colour, 8 bits a channel, straight alpha.</summary>
public readonly record struct DebugColor(byte R, byte G, byte B, byte A = 255)
{
    public static readonly DebugColor White = new(255, 255, 255), Red = new(235, 70, 60), Green = new(90, 210, 90), Blue = new(80, 140, 255),
        Yellow = new(250, 215, 80), Cyan = new(90, 220, 230), Magenta = new(230, 100, 220), Orange = new(250, 150, 50), Grey = new(150, 150, 150);
}

/// <summary>
/// Lines, shapes and words in the world that code asks for to see what it does. A service (<c>world.SetService(new DebugShapes())</c>):
/// any system adds to it, from any thread, and knows no graphics; a view (<c>CodexEngine.Rendering.DebugDraw</c>) draws them, and on a
/// server with none they go nowhere. A shape stays for its seconds, or for one drawn frame when given none (a system of a fixed
/// tick gives the tick's length, or the shape is missing in the frames between ticks). Presentation, never read by a simulation.
/// Off (<see cref="On"/>), a call costs a test. Its arrays double to the most ever held; nothing else is allocated, as long as the words
/// given are strings that exist.
/// </summary>
public sealed class DebugShapes
{
    /// <summary>A line between two points.</summary>
    public struct Line
    {
        public Vector3 A, B;
        public DebugColor Color;
        /// <summary>Seconds left; 0 or less: gone after the next frame.</summary>
        public float Left;
        /// <summary>Drawn over what stands before it.</summary>
        public bool OnTop;
    }

    /// <summary>Words centred over a point (always on top).</summary>
    public struct Label
    {
        public Vector3 At;
        public string Text;
        public DebugColor Color;
        public float Left;
    }

    /// <summary>The most lines and the most words held at once: what goes over is counted in <see cref="Dropped"/>.</summary>
    public const int MostLines = 1 << 17, MostLabels = 4096;
    const int Segments = 24;
    static readonly Vector2[] round = Round();

    readonly Lock gate = new();
    Line[] lines = new Line[256];
    Label[] labels = new Label[32];
    int lineCount, labelCount;

    /// <summary>Whether shapes are taken. Turning it off leaves those held to run out.</summary>
    public volatile bool On = true;
    public int Dropped { get; private set; }
    /// <summary>What is held now: for the view, between the systems' work.</summary>
    public ReadOnlySpan<Line> Lines => lines.AsSpan(0, lineCount);
    public ReadOnlySpan<Label> Labels => labels.AsSpan(0, labelCount);

    static Vector2[] Round()
    {
        var points = new Vector2[Segments + 1];
        for (int i = 0; i <= Segments; i++) (points[i].Y, points[i].X) = MathF.SinCos(MathF.Tau * (i % Segments) / Segments);
        return points;
    }

    void Put(in Vector3 a, in Vector3 b, DebugColor color, float seconds, bool onTop)
    {
        if (lineCount == lines.Length)
        {
            if (lineCount >= MostLines) { Dropped++; return; }
            Array.Resize(ref lines, lineCount * 2);
        }
        lines[lineCount++] = new Line { A = a, B = b, Color = color, Left = seconds, OnTop = onTop };
    }

    public void AddLine(in Vector3 a, in Vector3 b, DebugColor color, float seconds = 0, bool onTop = false)
    {
        if (!On) return;
        lock (gate) Put(a, b, color, seconds, onTop);
    }

    /// <summary>A line with a head at its end, a fifth of its length and at most half a metre.</summary>
    public void AddArrow(in Vector3 from, in Vector3 to, DebugColor color, float seconds = 0, bool onTop = false)
    {
        if (!On) return;
        var way = to - from;
        float length = way.Length();
        if (length < 1e-6f) return;
        way /= length;
        Across(way, out var side, out var up);
        float head = MathF.Min(length * .2f, .5f);
        var neck = to - way * head;
        lock (gate)
        {
            Put(from, to, color, seconds, onTop);
            Put(to, neck + side * (head * .5f), color, seconds, onTop); Put(to, neck - side * (head * .5f), color, seconds, onTop);
            Put(to, neck + up * (head * .5f), color, seconds, onTop); Put(to, neck - up * (head * .5f), color, seconds, onTop);
        }
    }

    /// <summary>Three short lines crossed at a point.</summary>
    public void AddCross(in Vector3 at, float size, DebugColor color, float seconds = 0, bool onTop = false)
    {
        if (!On) return;
        float half = size * .5f;
        lock (gate)
        {
            Put(at - Vector3.UnitX * half, at + Vector3.UnitX * half, color, seconds, onTop);
            Put(at - Vector3.UnitY * half, at + Vector3.UnitY * half, color, seconds, onTop);
            Put(at - Vector3.UnitZ * half, at + Vector3.UnitZ * half, color, seconds, onTop);
        }
    }

    /// <summary>A transform's axes: X red, Y green, Z blue.</summary>
    public void AddAxes(in Vector3 at, in Quaternion turn, float size, float seconds = 0, bool onTop = false)
    {
        if (!On) return;
        lock (gate)
        {
            Put(at, at + Vector3.Transform(Vector3.UnitX, turn) * size, DebugColor.Red, seconds, onTop);
            Put(at, at + Vector3.Transform(Vector3.UnitY, turn) * size, DebugColor.Green, seconds, onTop);
            Put(at, at + Vector3.Transform(Vector3.UnitZ, turn) * size, DebugColor.Blue, seconds, onTop);
        }
    }

    /// <summary>An upright box between two corners.</summary>
    public void AddBox(in Vector3 min, in Vector3 max, DebugColor color, float seconds = 0, bool onTop = false) =>
        AddBox((min + max) * .5f, (max - min) * .5f, Quaternion.Identity, color, seconds, onTop);

    public void AddBox(in Vector3 centre, in Vector3 half, in Quaternion turn, DebugColor color, float seconds = 0, bool onTop = false)
    {
        if (!On) return;
        var x = Vector3.Transform(Vector3.UnitX, turn) * half.X;
        var y = Vector3.Transform(Vector3.UnitY, turn) * half.Y;
        var z = Vector3.Transform(Vector3.UnitZ, turn) * half.Z;
        lock (gate)
            for (int i = 0; i < 4; i++)
            {
                float a = (i & 1) == 0 ? -1 : 1, b = (i & 2) == 0 ? -1 : 1;
                Put(centre - x + y * a + z * b, centre + x + y * a + z * b, color, seconds, onTop);
                Put(centre - y + x * a + z * b, centre + y + x * a + z * b, color, seconds, onTop);
                Put(centre - z + x * a + y * b, centre + z + x * a + y * b, color, seconds, onTop);
            }
    }

    /// <summary>A circle round an axis (which need not be a unit long).</summary>
    public void AddCircle(in Vector3 centre, in Vector3 axis, float radius, DebugColor color, float seconds = 0, bool onTop = false)
    {
        if (!On || axis.LengthSquared() < 1e-12f) return;
        Across(Vector3.Normalize(axis), out var side, out var up);
        lock (gate) Arc(centre, side * radius, up * radius, Segments, color, seconds, onTop);
    }

    /// <summary>A sphere as three circles.</summary>
    public void AddSphere(in Vector3 centre, float radius, DebugColor color, float seconds = 0, bool onTop = false)
    {
        if (!On) return;
        Vector3 x = Vector3.UnitX * radius, y = Vector3.UnitY * radius, z = Vector3.UnitZ * radius;
        lock (gate)
        {
            Arc(centre, x, y, Segments, color, seconds, onTop);
            Arc(centre, y, z, Segments, color, seconds, onTop);
            Arc(centre, z, x, Segments, color, seconds, onTop);
        }
    }

    /// <summary>A capsule between the centres of its two ends.</summary>
    public void AddCapsule(in Vector3 a, in Vector3 b, float radius, DebugColor color, float seconds = 0, bool onTop = false)
    {
        if (!On) return;
        var way = b - a;
        float length = way.Length();
        if (length < 1e-6f) { AddSphere(a, radius, color, seconds, onTop); return; }
        way *= radius / length;
        Across(Vector3.Normalize(way), out var side, out var up);
        side *= radius; up *= radius;
        lock (gate)
        {
            Arc(a, side, up, Segments, color, seconds, onTop); Arc(b, side, up, Segments, color, seconds, onTop);
            Arc(a, side, -way, Segments / 2, color, seconds, onTop); Arc(a, up, -way, Segments / 2, color, seconds, onTop);
            Arc(b, side, way, Segments / 2, color, seconds, onTop); Arc(b, up, way, Segments / 2, color, seconds, onTop);
            Put(a + side, b + side, color, seconds, onTop); Put(a - side, b - side, color, seconds, onTop);
            Put(a + up, b + up, color, seconds, onTop); Put(a - up, b - up, color, seconds, onTop);
        }
    }

    /// <summary>Words over a point: a string that exists already (one built every frame is garbage every frame).</summary>
    public void AddText(in Vector3 at, string text, DebugColor color, float seconds = 0)
    {
        if (!On || string.IsNullOrEmpty(text)) return;
        lock (gate)
        {
            if (labelCount == labels.Length)
            {
                if (labelCount >= MostLabels) { Dropped++; return; }
                Array.Resize(ref labels, labelCount * 2);
            }
            labels[labelCount++] = new Label { At = at, Text = text, Color = color, Left = seconds };
        }
    }

    // Part of a circle: from side toward up, this many of its segments.
    void Arc(in Vector3 centre, in Vector3 side, in Vector3 up, int segments, DebugColor color, float seconds, bool onTop)
    {
        var last = centre + side;
        for (int i = 1; i <= segments; i++)
        {
            var next = centre + side * round[i].X + up * round[i].Y;
            Put(last, next, color, seconds, onTop);
            last = next;
        }
    }

    static void Across(in Vector3 way, out Vector3 side, out Vector3 up)
    {
        side = Vector3.Normalize(Vector3.Cross(way, MathF.Abs(way.Y) < .99f ? Vector3.UnitY : Vector3.UnitX));
        up = Vector3.Cross(side, way);
    }

    /// <summary>Once after each drawn frame, by the view: the frame's seconds pass, and what has run out goes. The order of the rest stays.</summary>
    public void Drawn(float seconds)
    {
        lock (gate)
        {
            int kept = 0;
            for (int i = 0; i < lineCount; i++) { lines[i].Left -= seconds; if (lines[i].Left > 0) lines[kept++] = lines[i]; }
            lineCount = kept;
            kept = 0;
            for (int i = 0; i < labelCount; i++) { labels[i].Left -= seconds; if (labels[i].Left > 0) labels[kept++] = labels[i]; }
            // (the words are let go with their places)
            Array.Clear(labels, kept, labelCount - kept);
            labelCount = kept;
        }
    }

    public void Clear() { lock (gate) { lineCount = 0; Array.Clear(labels, 0, labelCount); labelCount = 0; } }
}
