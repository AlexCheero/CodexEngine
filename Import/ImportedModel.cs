using System.Numerics;
using CodexEngine.Runtime.Content;

namespace CodexEngine.Import;

/// <summary>
/// A model as a file has it, whatever kind of file: right-handed, y up, uv from the picture's upper left corner, triangles
/// counter-clockwise from their front, matrices for row vectors. The readers make it, <see cref="ModelBuilder"/> makes content of it.
/// </summary>
public sealed class ImportedModel
{
    public readonly List<ImportedNode> Nodes = new();
    public readonly List<ImportedMesh> Meshes = new();
    public readonly List<ImportedMaterial> Materials = new();
    public readonly List<ImportedImage> Images = new();
    public readonly List<ImportedSkin> Skins = new();
    public readonly List<ImportedAnimation> Animations = new();
    /// <summary>What of the file was left out or guessed.</summary>
    public readonly List<string> Warnings = new();
    public void Warn(string line) { if (!Warnings.Contains(line)) Warnings.Add(line); }
}

public sealed class ImportedNode
{
    public string Name;
    /// <summary>-1: at the top. A parent may come after its children.</summary>
    public int Parent = -1;
    public Vector3 Position;
    public Quaternion Rotation = Quaternion.Identity;
    public Vector3 Scale = Vector3.One;
    public int Mesh = -1, Skin = -1;
    public Matrix4x4 Local => Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Position);
}

public sealed class ImportedMesh
{
    public string Name;
    public readonly List<ImportedPrimitive> Primitives = new();
}

/// <summary>Triangles of one material. What a file does not have is null, and is made or left plain.</summary>
public sealed class ImportedPrimitive
{
    /// <summary>-1: none.</summary>
    public int Material = -1;
    public Vector3[] Positions, Normals;
    /// <summary>w: 1 or -1, the side of cross(normal, tangent) the picture's up lies on.</summary>
    public Vector4[] Tangents;
    public Vector2[][] Uvs = [];
    /// <summary>Linear.</summary>
    public Vector4[] Colors;
    /// <summary>Four for each vertex: places in the skin's list of joints, and their shares, which add up to 1.</summary>
    public int[] Joints;
    public Vector4[] Weights;
    public int[] Indices;
}

public sealed class ImportedImage
{
    public string Name;
    /// <summary>The file, or null for one inside the model's.</summary>
    public string Path;
    public byte[] Data;
}

/// <summary>A material's use of an image.</summary>
public sealed class ImportedMap
{
    public int Image, UvSet;
    public Vector2 Scale = Vector2.One, Offset;
    public float Rotation;
}

public sealed class ImportedMaterial
{
    /// <summary>The factors; its maps are filled in once the images have names.</summary>
    public MaterialFile File = new();
    /// <summary>Roughness in green, metalness in blue; occlusion in red; a normal map's green up the picture.</summary>
    public ImportedMap BaseColor, MetallicRoughness, Normal, Occlusion, Emissive;
}

public sealed class ImportedSkin
{
    public int[] Joints;
    /// <summary>From the mesh to the joint, for each.</summary>
    public Matrix4x4[] InverseBind;
}

public enum ImportedCurve { Step, Linear, Cubic }
public enum ImportedTarget { Position, Rotation, Scale }

public sealed class ImportedTrack
{
    public int Node;
    public ImportedTarget Target;
    public ImportedCurve Curve;
    public float[] Times;
    /// <summary>One for each time; for a cubic curve three: the tangent in, the value, the tangent out.</summary>
    public Vector4[] Values;

    /// <summary>The value at a time, held before the first and after the last. Rotations come out normalized.</summary>
    public Vector4 At(float time)
    {
        int last = Times.Length - 1, i = Array.BinarySearch(Times, time);
        if (i < 0) i = ~i - 1;
        if (i < 0) return Finish(Key(0));
        if (i >= last) return Finish(Key(last));
        float span = Times[i + 1] - Times[i], t = span > 0 ? (time - Times[i]) / span : 0;
        if (t <= 0 || Curve == ImportedCurve.Step) return Finish(Key(i));
        if (Curve == ImportedCurve.Cubic)
        {
            float t2 = t * t, t3 = t2 * t;
            return Finish((2 * t3 - 3 * t2 + 1) * Key(i) + (t3 - 2 * t2 + t) * span * Values[i * 3 + 2] + (3 * t2 - 2 * t3) * Key(i + 1) + (t3 - t2) * span * Values[(i + 1) * 3]);
        }
        if (Target != ImportedTarget.Rotation) return Vector4.Lerp(Key(i), Key(i + 1), t);
        var turned = Quaternion.Slerp(Quat(Key(i)), Quat(Key(i + 1)), t);
        return new(turned.X, turned.Y, turned.Z, turned.W);
    }

    Vector4 Key(int i) => Curve == ImportedCurve.Cubic ? Values[i * 3 + 1] : Values[i];
    Vector4 Finish(Vector4 v) => Target != ImportedTarget.Rotation ? v : v.LengthSquared() > 1e-12f ? Vector4.Normalize(v) : Vector4.UnitW;
    static Quaternion Quat(Vector4 v) => Quaternion.Normalize(new Quaternion(v.X, v.Y, v.Z, v.W));
}

public sealed class ImportedAnimation
{
    public string Name;
    public readonly List<ImportedTrack> Tracks = new();
    /// <summary>The time of its last key (s). It begins at 0.</summary>
    public float Duration;
}
