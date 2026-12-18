using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// The 3D view: a camera that turns round a point (with perspective or without), the lit effect meshes are drawn
/// with, and lines, either in the scene or over everything. Asset space is the world.
/// </summary>
public sealed class EditorView : IDisposable
{
    readonly GraphicsDevice gpu;
    public GraphicsDevice Gpu => gpu;
    /// <summary>Lights and draws the meshes (texture, vertex colours).</summary>
    public readonly BasicEffect Surface;
    readonly BasicEffect flat;
    readonly List<VertexPositionColor> inside = new(), over = new(), solid = new();
    readonly List<(string Text, int X, int Y, Color Color)> words = new();
    VertexPositionColor[] upload = new VertexPositionColor[4096];

    public Rectangle Area;
    public N.Vector3 Target;
    /// <summary>Where the eye stands round the target (radians): yaw 0 behind the asset, looking toward -Z.</summary>
    public float Yaw = MathF.PI * .8f, Pitch = .3f, Distance = 6;
    public bool Orthographic;
    const float Field = 40 * MathF.PI / 180;

    public Matrix ViewMatrix { get; private set; }
    public Matrix Projection { get; private set; }
    public N.Vector3 Eye { get; private set; }
    public N.Vector3 Forward { get; private set; }
    public N.Vector3 Right { get; private set; }
    public N.Vector3 Up { get; private set; }
    public IReadOnlyList<(string Text, int X, int Y, Color Color)> Labels => words;

    public EditorView(GraphicsDevice gpu)
    {
        this.gpu = gpu;
        Surface = new BasicEffect(gpu) { VertexColorEnabled = true, TextureEnabled = true, PreferPerPixelLighting = true };
        Surface.EnableDefaultLighting();
        Surface.AmbientLightColor = new Vector3(.42f, .43f, .46f);
        Surface.SpecularColor = new Vector3(.12f);
        flat = new BasicEffect(gpu) { VertexColorEnabled = true };
    }

    /// <summary>The camera's matrices for this frame, and the lists emptied.</summary>
    public void Begin(Rectangle area)
    {
        Area = new Rectangle(area.X, area.Y, Math.Max(16, area.Width), Math.Max(16, area.Height));
        inside.Clear(); over.Clear(); solid.Clear(); words.Clear();
        var back = new N.Vector3(MathF.Sin(Yaw) * MathF.Cos(Pitch), MathF.Sin(Pitch), MathF.Cos(Yaw) * MathF.Cos(Pitch));
        Forward = -back;
        Right = new N.Vector3(MathF.Cos(Yaw), 0, -MathF.Sin(Yaw));
        Up = N.Vector3.Cross(Right, Forward);
        Eye = Target + back * Distance;
        float aspect = (float)Area.Width / Area.Height;
        // (without perspective the eye stands well back, so nothing is cut off in front of it)
        var from = Orthographic ? Target + back * 100 : Eye;
        ViewMatrix = Matrix.CreateLookAt(V(from), V(Target), V(Up));
        float high = 2 * Distance * MathF.Tan(Field / 2);
        Projection = Orthographic ? Matrix.CreateOrthographic(high * aspect, high, .1f, 300)
            : Matrix.CreatePerspectiveFieldOfView(Field, aspect, Math.Max(.01f, Distance * .02f), 300);
        Surface.View = flat.View = ViewMatrix;
        Surface.Projection = flat.Projection = Projection;
    }

    static Vector3 V(N.Vector3 v) => new(v.X, v.Y, v.Z);

    public void Frame((N.Vector3 Center, float Radius) bounds)
    {
        Target = bounds.Center;
        Distance = Math.Max(.3f, bounds.Radius / MathF.Sin(Field / 2) * .95f);
    }

    /// <summary>How much of a metre one pixel covers at a place.</summary>
    public float PixelAt(N.Vector3 at)
    {
        float depth = Orthographic ? Distance : Math.Max(.01f, N.Vector3.Dot(at - Eye, Forward));
        return 2 * depth * MathF.Tan(Field / 2) / Area.Height;
    }

    /// <summary>Where a place shows (window pixels); false behind the eye.</summary>
    public bool Project(N.Vector3 at, out Vector2 pixel)
    {
        var clip = Vector4.Transform(new Vector4(at.X, at.Y, at.Z, 1), ViewMatrix * Projection);
        pixel = default;
        if (clip.W <= 1e-4f) return false;
        pixel = new Vector2(Area.X + (clip.X / clip.W + 1) * .5f * Area.Width, Area.Y + (1 - clip.Y / clip.W) * .5f * Area.Height);
        return true;
    }

    /// <summary>The ray under a window pixel.</summary>
    public (N.Vector3 From, N.Vector3 Direction) Ray(float px, float py)
    {
        float sx = ((px - Area.X) / Area.Width * 2 - 1) * Area.Width / Area.Height, sy = 1 - (py - Area.Y) / Area.Height * 2;
        float tan = MathF.Tan(Field / 2);
        if (Orthographic) return (Target - Forward * 100 + (Right * sx + Up * sy) * (tan * Distance), Forward);
        return (Eye, N.Vector3.Normalize(Forward + (Right * sx + Up * sy) * tan));
    }

    // ---------------------------------------------------------------- lines
    public void Line(N.Vector3 a, N.Vector3 b, Color color, bool onTop = false)
    {
        var list = onTop ? over : inside;
        list.Add(new VertexPositionColor(V(a), color)); list.Add(new VertexPositionColor(V(b), color));
    }

    /// <summary>A filled triangle over everything (the gizmo's heads).</summary>
    public void Triangle(N.Vector3 a, N.Vector3 b, N.Vector3 c, Color color)
    {
        solid.Add(new VertexPositionColor(V(a), color)); solid.Add(new VertexPositionColor(V(b), color)); solid.Add(new VertexPositionColor(V(c), color));
    }

    public void Circle(N.Vector3 centre, N.Vector3 u, N.Vector3 v, float radius, Color color, bool onTop = false)
    {
        const int Steps = 24;
        var last = centre + u * radius;
        for (int i = 1; i <= Steps; i++)
        {
            float t = MathF.Tau * i / Steps;
            var next = centre + (u * MathF.Cos(t) + v * MathF.Sin(t)) * radius;
            Line(last, next, color, onTop);
            last = next;
        }
    }

    public void Ball(N.Vector3 centre, float radius, Color color, bool onTop = false)
    {
        Circle(centre, N.Vector3.UnitX, N.Vector3.UnitY, radius, color, onTop);
        Circle(centre, N.Vector3.UnitY, N.Vector3.UnitZ, radius, color, onTop);
        Circle(centre, N.Vector3.UnitZ, N.Vector3.UnitX, radius, color, onTop);
    }

    /// <summary>A filled square facing the eye, <paramref name="pixels"/> wide, over everything.</summary>
    public void Dot(N.Vector3 at, float pixels, Color color)
    {
        float half = PixelAt(at) * pixels * .5f;
        var a = at + (-Right - Up) * half; var b = at + (Right - Up) * half; var c = at + (Right + Up) * half; var d = at + (-Right + Up) * half;
        Triangle(a, b, c, color); Triangle(a, c, d, color);
    }

    public void Word(N.Vector3 at, string text, Color color)
    {
        if (Project(at, out var p)) words.Add((text, (int)p.X + 10, (int)p.Y - 10, color));
    }

    /// <summary>The ground's grid: a line each metre; the asset's front is toward -Z (the blue line).</summary>
    public void Grid(float reach)
    {
        int n = Math.Clamp((int)MathF.Ceiling(reach), 3, 30);
        Color dim = new(70, 74, 82), middle = new(110, 116, 128);
        for (int i = -n; i <= n; i++)
        {
            Line(new(i, 0, -n), new(i, 0, n), i == 0 ? middle : dim);
            Line(new(-n, 0, i), new(n, 0, i), i == 0 ? middle : dim);
        }
        Line(new(0, .002f, 0), new(0, .002f, -n), new Color(90, 150, 240));
        Word(new(0, 0, -n), "FRONT", new Color(120, 170, 250));
    }

    /// <summary>Draws the lines gathered since the last time: those in the scene against its depth, the others over it.</summary>
    public void DrawLines()
    {
        gpu.BlendState = BlendState.AlphaBlend; gpu.RasterizerState = RasterizerState.CullNone;
        gpu.DepthStencilState = DepthStencilState.DepthRead;
        Send(inside, PrimitiveType.LineList, 2);
        gpu.DepthStencilState = DepthStencilState.None;
        Send(over, PrimitiveType.LineList, 2);
        Send(solid, PrimitiveType.TriangleList, 3);
        gpu.DepthStencilState = DepthStencilState.Default;
    }

    void Send(List<VertexPositionColor> list, PrimitiveType type, int corners)
    {
        if (list.Count == 0) return;
        if (upload.Length < list.Count) upload = new VertexPositionColor[Math.Max(list.Count, upload.Length * 2)];
        list.CopyTo(upload);
        flat.World = Matrix.Identity;
        flat.CurrentTechnique.Passes[0].Apply();
        const int Most = 60000;   // (a multiple of 2 and of 3)
        for (int at = 0; at < list.Count; at += Most)
            gpu.DrawUserPrimitives(type, upload, at, Math.Min(Most, list.Count - at) / corners);
        list.Clear();
    }

    public void Dispose() { Surface.Dispose(); flat.Dispose(); }
}
