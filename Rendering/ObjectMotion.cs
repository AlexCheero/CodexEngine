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
/// Follows objects that move on their own, so that <see cref="TemporalAntialiasing"/> and the motion blur of
/// <see cref="PostProcessing"/> find where their surfaces were a frame ago. An object that moved gets a small number
/// for the frame; its draws write that number to the target <see cref="ScreenSpaceAmbientOcclusion.ObjectIds"/> asks
/// for, and the two passes look up how the object moved in a table (Shaders/ObjectMotion.inc.slang). Drawing costs one
/// 16-bit channel and no second vertex position. An object moves as one rigid piece: a wheel's spin or a walker's
/// swinging arm is not followed, only the car or the body.
/// Each frame: <see cref="Begin"/>, <see cref="Track"/> for each object drawn, <see cref="Finish"/>. Main thread only.
/// </summary>
public sealed class ObjectMotion : IDisposable
{
    /// <summary>The most objects followed in a frame (a 16-bit float holds every whole number up to here); the rest count as still.</summary>
    public const int Capacity = 2047;
    /// <summary>The shader's storage binding.</summary>
    public const int TableBinding = 14;

    struct Loose { public int Kind; public bool Taken; public Matrix4x4 World; }

    readonly GraphicsDevice gpu;
    readonly StorageBuffer table;
    Matrix4x4[] now = new Matrix4x4[128], before = new Matrix4x4[128];
    Vector4[] rows = new Vector4[128 * 3];
    Loose[] loose = new Loose[32], looseBefore = new Loose[32];
    int frame = 1, used, looseCount, looseBeforeCount;
    Matrix lastViewProjection;
    bool on, hasLast, ready;

    /// <summary>An object that went farther than this in one frame was put there, and is taken as new (world units).</summary>
    public float Leap { get; set; } = 20;
    /// <summary>The objects that moved this frame.</summary>
    public int Count => used;

    public ObjectMotion(GraphicsDevice gpu)
    {
        this.gpu = gpu;
        table = new StorageBuffer(gpu, (Capacity + 1) * 3 * 16, dynamic: true);
    }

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
    /// As <see cref="Track"/> for things nobody keeps a <see cref="Mover"/> for (what hands hold, listed anew every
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

    int Number(in Matrix4x4 from, in Matrix4x4 to)
    {
        if (used == Capacity || from == to || Vector3.DistanceSquared(from.Translation, to.Translation) > Leap * Leap) return 0;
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
    /// After the last <see cref="Track"/> and before the passes that read the table. <paramref name="view"/> and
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
            var fromDepth = new Matrix4x4(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, a, 1, 0, 0, b, 0);
            Matrix4x4.Invert(fromEye * viewProjection.ToNumerics(), out var unproject);
            var head = fromDepth * unproject;
            var tail = fromEye * lastViewProjection.ToNumerics();
            for (int i = 1; i <= used; i++)
            {
                var to = now[i]; var from = before[i];
                to.Translation -= eye; from.Translation -= eye;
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

    public void Dispose() => table.Dispose();
}
