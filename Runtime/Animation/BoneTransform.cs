using System.Runtime.InteropServices;

namespace CodexEngine.Runtime.Animation;

// (the engine has its own by these names)
using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// A bone's place in its parent's space: scaled, then turned, then moved. Matrices made from it are row vectors
/// (<c>model = local * parentModel</c>), the framework's and System.Numerics' own way.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct BoneTransform
{
    public Quaternion Rotation;
    public Vector3 Position, Scale;

    public BoneTransform(Quaternion rotation, Vector3 position, Vector3 scale) { Rotation = rotation; Position = position; Scale = scale; }
    public BoneTransform(Quaternion rotation, Vector3 position) : this(rotation, position, Vector3.One) { }

    public static readonly BoneTransform Identity = new(Quaternion.Identity, Vector3.Zero, Vector3.One);

    public readonly void Deconstruct(out Quaternion rotation, out Vector3 position, out Vector3 scale) { rotation = Rotation; position = Position; scale = Scale; }

    public readonly Matrix4x4 ToMatrix()
    {
        var m = Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation);
        m.Translation = Position;
        return m;
    }

    /// <summary>A matrix taken apart. One that cannot be (sheared, or squeezed flat) keeps its place, with no turn and no size.</summary>
    public static BoneTransform FromMatrix(in Matrix4x4 m) =>
        Matrix4x4.Decompose(m, out var scale, out var rotation, out var position) ? new(Quaternion.Normalize(rotation), position, scale)
            : new(Quaternion.Identity, m.Translation, Vector3.Zero);

    /// <summary>Between two samples of one track: the turn along the arc, the rest straight.</summary>
    public static BoneTransform Slerp(in BoneTransform a, in BoneTransform b, float t) =>
        new(Quaternion.Slerp(a.Rotation, b.Rotation, t), Vector3.Lerp(a.Position, b.Position, t), Vector3.Lerp(a.Scale, b.Scale, t));

    /// <summary>
    /// Moves this one toward another: the turn straight (the short way round) and made whole again, which costs a third of
    /// <see cref="Slerp"/> and differs from it by under a degree between poses less than a quarter turn apart.
    /// </summary>
    public void Blend(in BoneTransform to, float t)
    {
        Rotation = Nlerp(Rotation, to.Rotation, t);
        Position = Vector3.Lerp(Position, to.Position, t);
        Scale = Vector3.Lerp(Scale, to.Scale, t);
    }

    public static Quaternion Nlerp(Quaternion a, Quaternion b, float t)
    {
        float bias = Quaternion.Dot(a, b) >= 0 ? 1f : -1f;
        return Quaternion.Normalize(a * (1f - t) + b * (t * bias));
    }

    /// <summary>What turns <paramref name="from"/> into <paramref name="to"/>, in the bone's own space: <see cref="Add"/> puts it back.</summary>
    public static BoneTransform Difference(in BoneTransform from, in BoneTransform to) =>
        new(Quaternion.Normalize(Quaternion.Conjugate(from.Rotation) * to.Rotation), to.Position - from.Position, Divide(to.Scale, from.Scale));

    /// <summary>Adds a <see cref="Difference"/>, <paramref name="weight"/> of it.</summary>
    public void Add(in BoneTransform difference, float weight)
    {
        Rotation = Quaternion.Normalize(Rotation * Nlerp(Quaternion.Identity, difference.Rotation, weight));
        Position += difference.Position * weight;
        Scale *= Vector3.Lerp(Vector3.One, difference.Scale, weight);
    }

    static Vector3 Divide(Vector3 a, Vector3 b) => new(b.X != 0 ? a.X / b.X : 1, b.Y != 0 ? a.Y / b.Y : 1, b.Z != 0 ? a.Z / b.Z : 1);
}

/// <summary>How a whole body moved: a turn about the vertical (or any turn) and a step, both in the frame it started from.</summary>
public struct RigidMotion
{
    public Quaternion Turn;
    public Vector3 Move;

    public RigidMotion(Quaternion turn, Vector3 move) { Turn = turn; Move = move; }
    public static readonly RigidMotion None = new(Quaternion.Identity, Vector3.Zero);

    /// <summary>This motion, then another in the frame this one ends in.</summary>
    public readonly RigidMotion Then(in RigidMotion next) => new(Quaternion.Normalize(Turn * next.Turn), Move + Vector3.Transform(next.Move, Turn));

    /// <summary>From one placement to another, in the first one's frame.</summary>
    public static RigidMotion Between(in RigidMotion from, in RigidMotion to)
    {
        var back = Quaternion.Conjugate(from.Turn);
        return new(Quaternion.Normalize(back * to.Turn), Vector3.Transform(to.Move - from.Move, back));
    }

    /// <summary>A part of the way from standing still.</summary>
    public readonly RigidMotion Scaled(float weight) => new(BoneTransform.Nlerp(Quaternion.Identity, Turn, weight), Move * weight);
}
