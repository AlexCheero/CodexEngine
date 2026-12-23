using System;
using System.Runtime.InteropServices;
using CodexEngine.Runtime.Animation;
using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Rendering;

/// <summary>
/// Poses as the renderer takes them: the runtime's model-space bones as the framework's matrices, and the skinning palette, three
/// matrix rows a joint, that the character shaders, animation atlases and storage buffers read.
/// </summary>
public static class SkinnedPose
{
    /// <summary>The runtime's bones as the framework's without a copy: both are sixteen floats, row by row.</summary>
    public static ReadOnlySpan<Matrix> ToFramework(ReadOnlySpan<N.Matrix4x4> bones) => MemoryMarshal.Cast<N.Matrix4x4, Matrix>(bones);
    public static Span<Matrix> ToFramework(Span<N.Matrix4x4> bones) => MemoryMarshal.Cast<N.Matrix4x4, Matrix>(bones);
    public static ReadOnlySpan<N.Matrix4x4> ToNumerics(ReadOnlySpan<Matrix> bones) => MemoryMarshal.Cast<Matrix, N.Matrix4x4>(bones);
    public static Span<N.Matrix4x4> ToNumerics(Span<Matrix> bones) => MemoryMarshal.Cast<Matrix, N.Matrix4x4>(bones);

    /// <summary>A joint's three rows of a palette.</summary>
    public static void Pack(in Matrix m, Span<Vector4> rows, int joint)
    {
        int i = joint * 3;
        rows[i] = new(m.M11, m.M21, m.M31, m.M41);
        rows[i + 1] = new(m.M12, m.M22, m.M32, m.M42);
        rows[i + 2] = new(m.M13, m.M23, m.M33, m.M43);
    }
    public static void Pack(in N.Matrix4x4 m, Span<Vector4> rows, int joint)
    {
        int i = joint * 3;
        rows[i] = new(m.M11, m.M21, m.M31, m.M41);
        rows[i + 1] = new(m.M12, m.M22, m.M32, m.M42);
        rows[i + 2] = new(m.M13, m.M23, m.M33, m.M43);
    }
    public static N.Matrix4x4 Unpack(ReadOnlySpan<Vector4> rows, int joint)
    {
        int i = joint * 3;
        var a = rows[i]; var b = rows[i + 1]; var c = rows[i + 2];
        return new(a.X, b.X, c.X, 0, a.Y, b.Y, c.Y, 0, a.Z, b.Z, c.Z, 0, a.W, b.W, c.W, 1);
    }

    /// <summary>The palette of a mesh part: its joints' bind matrices times the bones they stand for.</summary>
    public static void Palette(ReadOnlySpan<int> joints, ReadOnlySpan<Matrix> binds, ReadOnlySpan<Matrix> bones, Span<Vector4> rows)
    {
        for (int k = 0; k < joints.Length; k++) Pack(binds[k] * bones[joints[k]], rows, k);
    }

    /// <summary>
    /// The palette rows of an animation atlas for one frame of a clip (<see cref="KeyedPoses.Model"/>); as many joints as
    /// <paramref name="rows"/> holds. Allocates nothing once warm, any thread.
    /// </summary>
    public static void AtlasFrame(KeyedPoses clip, int frame, ReadOnlySpan<int> joints, ReadOnlySpan<N.Matrix4x4> binds, Span<Vector4> rows)
    {
        var model = System.Buffers.ArrayPool<N.Matrix4x4>.Shared.Rent(clip.Bones);
        clip.Model(frame, model);
        int count = Math.Min(joints.Length, rows.Length / 3);
        for (int j = 0; j < count; j++) Pack(binds[j] * model[joints[j]], rows, j);
        System.Buffers.ArrayPool<N.Matrix4x4>.Shared.Return(model);
    }

    /// <summary>Between two placements: the turn along the arc, the place and the size straight.</summary>
    public static Matrix Blend(Matrix a, Matrix b, float t)
    {
        if (t <= 0) return a;
        if (t >= 1) return b;
        a.Decompose(out var sa, out var ra, out var pa);
        b.Decompose(out var sb, out var rb, out var pb);
        var result = Matrix.CreateScale(Vector3.Lerp(sa, sb, t)) * Matrix.CreateFromQuaternion(Quaternion.Slerp(ra, rb, t));
        result.Translation = Vector3.Lerp(pa, pb, t);
        return result;
    }

    /// <summary>The same with the first one's size kept (a hand's bones between two grips).</summary>
    public static Matrix BlendPlace(Matrix a, Matrix b, float t)
    {
        a.Decompose(out var scale, out var ra, out var pa);
        b.Decompose(out _, out var rb, out var pb);
        var result = Matrix.CreateScale(scale) * Matrix.CreateFromQuaternion(Quaternion.Slerp(ra, rb, t));
        result.Translation = Vector3.Lerp(pa, pb, t);
        return result;
    }
}

/// <summary>
/// A drawn body's bones for this frame and the one before, with where it stood then: what <see cref="SkinnedMeshRenderer"/> draws and
/// what motion vectors of its limbs need. One a body, kept between frames; allocates only when its bone count changes.
/// </summary>
public sealed class SkinnedBody
{
    Matrix[] bones = [], previous = [];
    bool shown;

    public ReadOnlySpan<Matrix> Bones => bones;
    public ReadOnlySpan<Matrix> PreviousBones => previous;
    public Matrix World { get; private set; } = Matrix.Identity;
    public Matrix PreviousWorld { get; private set; } = Matrix.Identity;

    /// <summary>
    /// The pose to draw in this frame. <paramref name="part"/>: how far the frame is from the last tick's pose to this one's
    /// (1: at it), for a simulation slower than the picture.
    /// </summary>
    public void Take(AnimatedPose pose, in Matrix world, float part = 1)
    {
        Next(pose.Model.Length, world);
        var now = SkinnedPose.ToFramework((ReadOnlySpan<N.Matrix4x4>)pose.Model);
        if (part >= 1) now.CopyTo(bones);
        else
        {
            // (a tick apart the turns are small: straight between the matrices is near enough and a tenth of the work)
            var before = SkinnedPose.ToFramework((ReadOnlySpan<N.Matrix4x4>)pose.Previous);
            for (int i = 0; i < bones.Length; i++) bones[i] = Matrix.Lerp(before[i], now[i], part);
        }
        Done();
    }

    public void Take(ReadOnlySpan<Matrix> pose, in Matrix world)
    {
        Next(pose.Length, world);
        pose.CopyTo(bones);
        Done();
    }

    /// <summary>The next pose is a first one: the body was not seen, or was put elsewhere, and has no motion.</summary>
    public void Reset() => shown = false;

    void Next(int count, in Matrix world)
    {
        if (bones.Length != count) { bones = new Matrix[count]; previous = new Matrix[count]; shown = false; }
        (bones, previous) = (previous, bones);
        PreviousWorld = shown ? World : world;
        World = world;
    }

    void Done()
    {
        if (!shown) bones.CopyTo(previous, 0);
        shown = true;
    }
}
