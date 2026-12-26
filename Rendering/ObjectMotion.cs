using System;
using System.Numerics;
using Microsoft.Xna.Framework.Graphics;
using Matrix = Microsoft.Xna.Framework.Matrix;

namespace CodexEngine.Rendering;

/// <summary>Where one object was drawn last. The object's owner keeps it, a new one for every object.</summary>
public struct Mover
{
    internal Matrix4x4 Last;
    internal int Frame, Number;
}

/// <summary>
/// Where the pieces of one object were drawn last: a skeleton's bones, a car's wheels and doors. The object's owner keeps it, a new
/// one for every object. The matrices may be bones or finished skinning matrices: the bind pose falls out of the difference between
/// two frames, so long as both frames gave the same kind.
/// </summary>
public sealed class PieceMovers
{
    internal Matrix4x4[] Last = [];
    internal float[] Given = [];
    internal Matrix4x4 LastWorld;
    internal int Frame, Count, First;

    /// <summary>The number of each piece this frame, 0 for one that stands still: what <c>BoneNumbers</c> of Shaders/SkinnedMotion.inc.slang takes.</summary>
    public ReadOnlySpan<float> Numbers => Given.AsSpan(0, Count);

    internal void Take(int count)
    {
        if (Last.Length < count) { Array.Resize(ref Last, count); Array.Resize(ref Given, count); }
        if (Count != count) Frame = 0;
        Count = count;
    }
}

/// <summary>
/// Follows objects that move on their own, so that <see cref="TemporalAntialiasing"/> and the motion blur of
/// <see cref="PostProcessing"/> find where their surfaces were a frame ago. An object that moved gets a small number
/// for the frame; its draws write that number to the target <see cref="ScreenSpaceAmbientOcclusion.ObjectIds"/> asks
/// for, and the two passes look up how the object moved in a table (Shaders/ObjectMotion.inc.slang). Drawing costs one
/// 16-bit channel and no second vertex position. An object followed with <see cref="Track(ref Mover, in Matrix4x4)"/> moves as
/// one rigid piece; one with limbs or wheels is followed piece by piece (<see cref="PieceMovers"/>), each piece that moved on its
/// own taking a number of its own.
/// Each frame: <see cref="Begin"/>, <see cref="Track(ref Mover, in Matrix4x4)"/> for each object drawn, <see cref="Finish"/>. Main thread only.
/// </summary>
public sealed class ObjectMotion : IDisposable
{
    /// <summary>The most objects followed in a frame (a 16-bit float holds every whole number up to here); the rest count as still.</summary>
    public const int Capacity = 2047;
    /// <summary>The shader's storage binding.</summary>
    public const int TableBinding = 14;

    struct Loose { public int Kind; public bool Taken; public Matrix4x4 World; }

    readonly GraphicsDevice gpu;
    /// <summary>Null in tests, which have no device.</summary>
    readonly StorageBuffer table;
    Matrix4x4[] now = new Matrix4x4[128], before = new Matrix4x4[128];
    Vector4[] rows = new Vector4[128 * 3];
    Loose[] loose = new Loose[32], looseBefore = new Loose[32];
    int frame = 1, used, looseCount, looseBeforeCount;
    Matrix lastViewProjection;
    bool on, hasLast, ready;

    /// <summary>An object that went farther than this in one frame was put there, and is taken as new (world units).</summary>
    public float Leap { get; set; } = 20;
    /// <summary>
    /// Where the zero of the views given to <see cref="Finish"/> lies in the world (<c>RenderOrigin</c> of SurfaceInterface.inc.slang; zero: at
    /// the world's own). Objects are followed in the world. Set between frames, it takes the last frame's view along.
    /// </summary>
    public Microsoft.Xna.Framework.Vector3 RenderOrigin
    {
        get => origin;
        set
        {
            if (value == origin) return;
            lastViewProjection = Matrix.CreateTranslation(value - origin) * lastViewProjection;
            origin = value;
        }
    }
    Microsoft.Xna.Framework.Vector3 origin;
    /// <summary>The objects that moved this frame.</summary>
    public int Count => used;

    public ObjectMotion(GraphicsDevice gpu)
    {
        this.gpu = gpu;
        table = new StorageBuffer(gpu, (Capacity + 1) * 3 * 16, dynamic: true);
    }

    /// <summary>For tests without a device: numbers and no table.</summary>
    internal ObjectMotion() { }

    /// <summary>Starts a frame. Off, every object counts as still.</summary>
    public void Begin(bool enabled = true)
    {
        frame++;
        used = 0;
        ready = false;
        (loose, looseBefore) = (looseBefore, loose);
        looseBeforeCount = enabled && on ? looseCount : 0;
        looseCount = 0;
        if (!enabled) hasLast = false;
        on = enabled;
    }

    /// <summary>
    /// The number to draw an object with this frame, for its place in the world: 0 when it stands still, was not drawn
    /// the frame before, or leapt. Asked again in the same frame, it gives the same number.
    /// </summary>
    public int Track(ref Mover mover, in Matrix4x4 world)
    {
        if (!on) return 0;
        if (mover.Frame == frame) return mover.Number;
        mover.Number = mover.Frame == frame - 1 ? Number(mover.Last, world) : 0;
        mover.Last = world;
        mover.Frame = frame;
        return mover.Number;
    }

    /// <summary>
    /// As <see cref="Track(ref Mover, in Matrix4x4)"/> for things nobody keeps a <see cref="Mover"/> for (what hands hold, listed anew every
    /// frame): the one of the same <paramref name="kind"/> nearest last frame, within <paramref name="reach"/>, is
    /// taken to be this one. For tens of things, not thousands.
    /// </summary>
    public int TrackNearest(int kind, in Matrix4x4 world, float reach)
    {
        if (!on) return 0;
        int best = -1;
        float nearest = reach * reach;
        for (int i = 0; i < looseBeforeCount; i++)
        {
            ref readonly var l = ref looseBefore[i];
            if (l.Kind != kind || l.Taken) continue;
            float d = Vector3.DistanceSquared(l.World.Translation, world.Translation);
            if (d < nearest) { nearest = d; best = i; }
        }
        if (looseCount == loose.Length) Array.Resize(ref loose, loose.Length * 2);
        loose[looseCount++] = new Loose { Kind = kind, World = world };
        if (best < 0) return 0;
        looseBefore[best].Taken = true;
        return Number(looseBefore[best].World, world);
    }

    /// <summary>
    /// Follows an object of several pieces, placed by <paramref name="pieces"/> in its own space and by <paramref name="world"/>.
    /// A piece that keeps its place in the object shares the object's one number and one that moves in it takes its own, so a
    /// statue costs nothing and a walker about as many numbers as bones that swing. When the table is full the rest go with the
    /// object as a whole: follow the nearest first. The numbers are in <see cref="PieceMovers.Numbers"/>.
    /// </summary>
    public void Track(PieceMovers movers, ReadOnlySpan<Matrix> pieces, in Matrix world)
    {
        if (movers.Frame == frame && movers.Count == pieces.Length && on) return;
        movers.Take(pieces.Length);
        var to = world.ToNumerics();
        bool known = Known(movers, to);
        movers.First = 0;
        int whole = known ? Number(movers.LastWorld, to) : 0;
        for (int i = 0; i < pieces.Length; i++)
        {
            var piece = pieces[i].ToNumerics();
            int number = whole;
            if (known && !Rests(movers.Last[i], piece))
            {
                int own = Number(movers.Last[i] * movers.LastWorld, piece * to);
                if (own != 0) number = own;
            }
            movers.Given[i] = number;
            movers.Last[i] = piece;
        }
        movers.LastWorld = to;
        movers.Frame = frame;
    }

    /// <summary>
    /// The same with numbers in a row, one for every piece: returns the first, and piece i has that plus i. For crowds drawn in
    /// one call, where an instance has room for one number and its vertices know their bone. 0 when the object stands still, is
    /// new, or the table has no room for all of it: follow it as a whole then.
    /// </summary>
    public int TrackRow(PieceMovers movers, ReadOnlySpan<Matrix> pieces, in Matrix world)
    {
        if (movers.Frame == frame && movers.Count == pieces.Length && on) return movers.First;
        movers.Take(pieces.Length);
        var to = world.ToNumerics();
        bool known = Known(movers, to), moved = known && movers.LastWorld != to;
        for (int i = 0; known && !moved && i < pieces.Length; i++) moved = !Rests(movers.Last[i], pieces[i].ToNumerics());
        int first = moved && used + pieces.Length <= Capacity ? used + 1 : 0;
        for (int i = 0; i < pieces.Length; i++)
        {
            var piece = pieces[i].ToNumerics();
            if (first != 0) Add(movers.Last[i] * movers.LastWorld, piece * to);
            movers.Given[i] = first == 0 ? 0 : first + i;
            movers.Last[i] = piece;
        }
        movers.LastWorld = to;
        movers.Frame = frame;
        return movers.First = first;
    }

    /// <summary>Whether last frame's pieces are this object's a frame ago: not when it is new or was put elsewhere.</summary>
    bool Known(PieceMovers movers, in Matrix4x4 to) =>
        on && movers.Frame == frame - 1 && Vector3.DistanceSquared(movers.LastWorld.Translation, to.Translation) <= Leap * Leap;

    /// <summary>A piece whose place in the object differs by no more than the noise of a blended pose (a tenth of a millimetre at a metre).</summary>
    static bool Rests(in Matrix4x4 a, in Matrix4x4 b)
    {
        const float Least = 1e-4f;
        return MathF.Abs(a.M11 - b.M11) < Least && MathF.Abs(a.M12 - b.M12) < Least && MathF.Abs(a.M13 - b.M13) < Least
            && MathF.Abs(a.M21 - b.M21) < Least && MathF.Abs(a.M22 - b.M22) < Least && MathF.Abs(a.M23 - b.M23) < Least
            && MathF.Abs(a.M31 - b.M31) < Least && MathF.Abs(a.M32 - b.M32) < Least && MathF.Abs(a.M33 - b.M33) < Least
            && MathF.Abs(a.M41 - b.M41) < Least && MathF.Abs(a.M42 - b.M42) < Least && MathF.Abs(a.M43 - b.M43) < Least;
    }

    int Number(in Matrix4x4 from, in Matrix4x4 to)
    {
        if (used == Capacity || from == to || Vector3.DistanceSquared(from.Translation, to.Translation) > Leap * Leap) return 0;
        return Add(from, to);
    }

    int Add(in Matrix4x4 from, in Matrix4x4 to)
    {
        int number = ++used;
        if (number >= now.Length)
        {
            int size = Math.Min(now.Length * 2, Capacity + 1);
            Array.Resize(ref now, size); Array.Resize(ref before, size); Array.Resize(ref rows, size * 3);
        }
        now[number] = to; before[number] = from;
        return number;
    }

    /// <summary>
    /// After the last <see cref="Track(ref Mover, in Matrix4x4)"/> and before the passes that read the table. <paramref name="view"/> and
    /// <paramref name="projection"/> are the frame's own, without any jitter.
    /// </summary>
    public void Finish(Matrix view, Matrix projection)
    {
        if (!on) return;
        var viewProjection = view * projection;
        ready = hasLast && used > 0;
        if (ready)
        {
            // (ndc·w, w, 1) to the last frame's clip space as TemporalAntialiasing has it, with the object's own way back
            // in between. Reckoned from the eye: far from the world's origin the places would otherwise lose the digits
            // a slow object moves by.
            float a = projection.M33 / projection.M34, b = projection.M43 - projection.M44 * a;
            var eye = Matrix.Invert(view).Translation.ToNumerics();
            var fromEye = Matrix4x4.CreateTranslation(eye);
            var zero = origin.ToNumerics();
            var fromDepth = new Matrix4x4(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, a, 1, 0, 0, b, 0);
            Matrix4x4.Invert(fromEye * viewProjection.ToNumerics(), out var unproject);
            var head = fromDepth * unproject;
            var tail = fromEye * lastViewProjection.ToNumerics();
            for (int i = 1; i <= used; i++)
            {
                var to = now[i]; var from = before[i];
                to.Translation = to.Translation - zero - eye; from.Translation = from.Translation - zero - eye;
                // (a thing squeezed flat has no way back: taken as still)
                var m = Matrix4x4.Invert(to, out var back) ? head * (back * from) * tail : head * tail;
                rows[i * 3] = new(m.M11, m.M21, m.M31, m.M41);
                rows[i * 3 + 1] = new(m.M12, m.M22, m.M32, m.M42);
                rows[i * 3 + 2] = new(m.M14, m.M24, m.M34, m.M44);
            }
            table.SetData<Vector4>(rows.AsSpan(0, (used + 1) * 3));
        }
        lastViewProjection = viewProjection;
        hasLast = true;
    }

    /// <summary>Gives an effect that includes Shaders/ObjectMotion.inc.slang the table; without one (<paramref name="motion"/> null) it follows the camera alone.</summary>
    internal static void Bind(ObjectMotion motion, Effect effect, bool numbers)
    {
        bool follow = motion != null && motion.ready && numbers;
        effect.Parameters["ObjectMotionCount"].SetValue(follow ? (float)motion.used : 0);
        if (follow) motion.gpu.SetStorageBuffer(TableBinding, motion.table);
    }

    public void Dispose() => table?.Dispose();
}
