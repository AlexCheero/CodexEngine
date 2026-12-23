using System.Runtime.InteropServices;
using CodexEngine.Cameras;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// The 3D view: a camera that turns round a point (with perspective or without), and lines, either in the scene or over
/// everything. Asset space is the world.
/// </summary>
public sealed class EditorView : IDisposable
{
    readonly GraphicsDevice gpu;
    public GraphicsDevice Gpu => gpu;
    /// <summary>The colour behind the scene.</summary>
    public static readonly Color Ground = new(48, 51, 58);
    readonly BasicEffect flat;
    readonly List<VertexPositionColor> inside = new(), over = new(), solid = new();
    readonly List<(string Text, int X, int Y, Color Color)> words = new();
    VertexPositionColor[] upload = new VertexPositionColor[4096];

    public Rectangle Area;
    public N.Vector3 Target;
    /// <summary>Where the eye stands round the target (radians): yaw 0 behind the asset, looking toward -Z.</summary>
    public float Yaw = MathF.PI * .8f, Pitch = .3f, Distance = 6;
    public bool Orthographic;
    /// <summary>What a picture shows of the meshes' light and surfaces: the local lights, the material files.</summary>
    public bool LocalLights = true, Materials = true;
    const float Field = 40 * MathF.PI / 180;
    /// <summary>A scene is shown, not one asset: it is seen from close by to kilometres away, whatever <see cref="Distance"/> is.</summary>
    public bool Wide;
    /// <summary>How far a wide view sees, in metres.</summary>
    public float Far = 4000;
    /// <summary>The camera of the document that is looked through in place of the view's own.</summary>
    public (Camera Camera, WorldTransform At)? Through;
    /// <summary>How far shadows have to reach to cover what is looked at.</summary>
    public float ShadowReach => Through != null ? 150 : Wide ? Math.Max(150, Distance * 3) : Distance * 3;
    /// <summary>Half the picture's height: of one a metre away, and without perspective of all (as last begun).</summary>
    float tangent, half;
    bool flatNow;
    N.Vector3 from;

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
        flat = new BasicEffect(gpu) { VertexColorEnabled = true };
    }

    /// <summary>The camera's matrices for this frame, and the lists emptied.</summary>
    public void Begin(Rectangle area)
    {
        Area = new Rectangle(area.X, area.Y, Math.Max(16, area.Width), Math.Max(16, area.Height));
        inside.Clear(); over.Clear(); solid.Clear(); words.Clear(); corners = 0;
        float aspect = (float)Area.Width / Area.Height;
        if (Through is var (camera, place))
        {
            Cameras.Cameras.Compose(in camera, in place, aspect, out var seen);
            (Eye, Forward, Up, Right) = (seen.Position, seen.Forward, seen.Up, N.Vector3.Cross(seen.Forward, seen.Up));
            (ViewMatrix, Projection) = (seen.View.ToFramework(), seen.Projection.ToFramework());
            flatNow = camera.OrthographicHeight > 0;
            tangent = MathF.Tan(camera.FieldOfView / 2); half = camera.OrthographicHeight / 2;
            from = Eye;
            flat.View = ViewMatrix; flat.Projection = Projection;
            return;
        }
        var back = Back;
        Forward = -back;
        Right = new N.Vector3(MathF.Cos(Yaw), 0, -MathF.Sin(Yaw));
        Up = N.Vector3.Cross(Right, Forward);
        Eye = Target + back * Distance;
        // (without perspective the eye stands well back, so nothing is cut off in front of it)
        float far = Wide ? Far : 300;
        from = Orthographic ? Target + back * (Wide ? 2000 : 100) : Eye;
        flatNow = Orthographic;
        tangent = MathF.Tan(Field / 2); half = Distance * tangent;
        ViewMatrix = Matrix.CreateLookAt(V(from), V(Target), V(Up));
        Projection = Orthographic ? Matrix.CreateOrthographic(2 * half * aspect, 2 * half, .1f, far)
            : Matrix.CreatePerspectiveFieldOfView(Field, aspect, Wide ? .1f : Math.Max(.01f, Distance * .02f), far);
        flat.View = ViewMatrix;
        flat.Projection = Projection;
    }

    N.Vector3 Back => new(MathF.Sin(Yaw) * MathF.Cos(Pitch), MathF.Sin(Pitch), MathF.Cos(Yaw) * MathF.Cos(Pitch));

    /// <summary>Where the view's own eye stands by its target, turn and distance.</summary>
    public N.Vector3 Standing => Target + Back * Distance;
    /// <summary>Puts the eye somewhere, with its turn and distance as they are: the target goes along.</summary>
    public void StandAt(N.Vector3 eye) => Target = eye - Back * Distance;

    static Vector3 V(N.Vector3 v) => new(v.X, v.Y, v.Z);

    public void Frame((N.Vector3 Center, float Radius) bounds)
    {
        Target = bounds.Center;
        Distance = Math.Max(.3f, bounds.Radius / MathF.Sin(Field / 2) * .95f);
    }

    /// <summary>How much of a metre one pixel covers at a place.</summary>
    public float PixelAt(N.Vector3 at)
    {
        if (Area.Height == 0) return .01f;
        return 2 * (flatNow ? half : Math.Max(.01f, N.Vector3.Dot(at - Eye, Forward)) * tangent) / Area.Height;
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
        if (flatNow) return (from + (Right * sx + Up * sy) * half, Forward);
        return (Eye, N.Vector3.Normalize(Forward + (Right * sx + Up * sy) * tangent));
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

    /// <summary>A line of words in the view's upper left corner.</summary>
    public void Corner(string text) => words.Add((text, Area.X + 10, Area.Y + 8 + corners++ * 22, Color.White));
    int corners;

    /// <summary>The ground of a scene: a line each metre, each ten and each hundred, those of each fading out with the distance and the height.</summary>
    public void SceneGrid()
    {
        var at = flatNow ? Target : Eye;
        float high = flatNow ? 2 * half : MathF.Abs(Eye.Y);
        const int Lines = 40, Pieces = 10;
        for (int step = 1; step <= 100; step *= 10)
        {
            // (in a plan one picture's height, else the eye's)
            float seen = 1 - high / (step * (flatNow ? 120 : 30)), reach = step * Lines;
            if (seen <= 0) continue;
            int x0 = (int)MathF.Round(at.X / step), z0 = (int)MathF.Round(at.Z / step);
            for (int k = -Lines; k <= Lines; k++)
            {
                // (every tenth is the next one's, where there is a next)
                if (step == 100 || (x0 + k) % 10 != 0) Faded(new((x0 + k) * step, 0, z0 * step), N.Vector3.UnitZ);
                if (step == 100 || (z0 + k) % 10 != 0) Faded(new(x0 * step, 0, (z0 + k) * step), N.Vector3.UnitX);
            }

            void Faded(N.Vector3 middle, N.Vector3 along)
            {
                for (int i = 0; i < Pieces; i++)
                {
                    N.Vector3 a = middle + along * (reach * (2f * i / Pieces - 1)), b = middle + along * (reach * (2f * (i + 1) / Pieces - 1));
                    Color one = At(a), two = At(b);
                    if (one.A == 0 && two.A == 0) continue;
                    inside.Add(new VertexPositionColor(V(a), one)); inside.Add(new VertexPositionColor(V(b), two));
                }
            }
            Color At(N.Vector3 p)
            {
                float far = MathF.Sqrt((p.X - at.X) * (p.X - at.X) + (p.Z - at.Z) * (p.Z - at.Z)) / reach;
                return far >= 1 ? default : new Color(110, 116, 128) * (seen * (1 - far) * .7f);
            }
        }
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
        DrawInside(linear: false);
        DrawOver();
    }

    /// <summary>The lines in the scene. <paramref name="linear"/>: into a target that holds linear light.</summary>
    public void DrawInside(bool linear)
    {
        if (linear) foreach (ref var corner in CollectionsMarshal.AsSpan(inside)) corner.Color = Linear(corner.Color);
        gpu.BlendState = BlendState.AlphaBlend; gpu.RasterizerState = RasterizerState.CullNone;
        gpu.DepthStencilState = DepthStencilState.DepthRead;
        Send(inside, PrimitiveType.LineList, 2);
        gpu.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>A colour as shown, in linear light. Its alpha stays, with the colour premultiplied by it.</summary>
    public static Color Linear(Color c)
    {
        if (c.A == 0) return c;
        float a = c.A / 255f;
        return new Color(Linear(c.R / 255f / a) * a, Linear(c.G / 255f / a) * a, Linear(c.B / 255f / a) * a, a);
    }

    /// <summary>The same for an opaque colour, not rounded to a byte, which dark ones show.</summary>
    public static Vector3 LinearOf(Color c) => new(Linear(c.R / 255f), Linear(c.G / 255f), Linear(c.B / 255f));

    static float Linear(float c) => c <= .04045f ? c / 12.92f : MathF.Pow((Math.Min(1, c) + .055f) / 1.055f, 2.4f);

    /// <summary>The lines and figures over everything.</summary>
    public void DrawOver()
    {
        gpu.BlendState = BlendState.AlphaBlend; gpu.RasterizerState = RasterizerState.CullNone;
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

    public void Dispose() { flat.Dispose(); }
}
