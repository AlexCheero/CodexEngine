using System.Numerics;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Editor;

public enum SymmetryKind { Off, MirrorX, MirrorZ, Both, Turns }

/// <summary>
/// What is done at one place is done at its images too: mirrored in x, in z, in both, or turned about the origin a number of times.
/// Places are (x, z). Mirrors and quarter turns are exact: images differ in signs and order alone.
/// </summary>
public readonly record struct Symmetry(SymmetryKind Kind, int Turns = 2)
{
    /// <summary>How many places one stands for, itself among them.</summary>
    public int Count => Kind switch { SymmetryKind.Off => 1, SymmetryKind.Both => 4, SymmetryKind.Turns => Math.Max(1, Turns), _ => 2 };

    /// <summary>The image of a place: number 0 is the place itself.</summary>
    public Vector2 Image(int image, Vector2 at) => Kind == SymmetryKind.Turns ? Turned(at, image) : Mirrored(image, at);

    /// <summary>The place an image is of.</summary>
    public Vector2 Back(int image, Vector2 at) => Kind == SymmetryKind.Turns ? Turned(at, Count - image) : Mirrored(image, at);

    /// <summary>The image of something that stands somewhere: its front looks the mirrored way, and it is not itself mirrored.</summary>
    public WorldTransform Image(int image, in WorldTransform at)
    {
        var to = Image(image, new Vector2(at.Position.X, at.Position.Z));
        return at with { Position = new(to.X, at.Position.Y, to.Y), Rotation = Turned(image, at.Rotation) };
    }

    /// <summary>The transform an image is of.</summary>
    public WorldTransform Back(int image, in WorldTransform at) => Kind == SymmetryKind.Turns ? Image((Count - image) % Count, in at) : Image(image, in at);

    Quaternion Turned(int image, Quaternion q)
    {
        if (image == 0 || Kind == SymmetryKind.Off) return q;
        if (Kind == SymmetryKind.Turns) return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.Tau * image / Count) * q);
        bool x = Kind == SymmetryKind.MirrorX || Kind == SymmetryKind.Both && (image & 1) != 0, z = Kind == SymmetryKind.MirrorZ || Kind == SymmetryKind.Both && (image & 2) != 0;
        // Mirrored in x and its own x turned over, which leaves it unmirrored; mirrored in z that is the same and half a turn.
        // (half a turn about y: (0, 1, 0, 0) times q)
        static Quaternion InX(Quaternion q) => new(q.X, -q.Y, -q.Z, q.W);
        static Quaternion Half(Quaternion q) => new(q.Z, q.W, -q.X, -q.Y);
        return x && z ? Half(q) : x ? InX(q) : Half(InX(q));
    }

    Vector2 Mirrored(int image, Vector2 at) => Kind switch
    {
        SymmetryKind.MirrorX when image == 1 => new(-at.X, at.Y),
        SymmetryKind.MirrorZ when image == 1 => new(at.X, -at.Y),
        SymmetryKind.Both => new((image & 1) != 0 ? -at.X : at.X, (image & 2) != 0 ? -at.Y : at.Y),
        _ => at,
    };

    Vector2 Turned(Vector2 at, int by)
    {
        by %= Count;
        if (by * 4 % Count == 0)
            return (by * 4 / Count) switch { 0 => at, 1 => new(-at.Y, at.X), 2 => -at, _ => new(at.Y, -at.X) };
        var (sin, cos) = MathF.SinCos(MathF.Tau * by / Count);
        return new(at.X * cos - at.Y * sin, at.X * sin + at.Y * cos);
    }

    public override string ToString() => Kind switch { SymmetryKind.Off => "OFF", SymmetryKind.MirrorX => "MIRROR X", SymmetryKind.MirrorZ => "MIRROR Z", SymmetryKind.Both => "BOTH", _ => $"{Turns} TURNS" };
}
