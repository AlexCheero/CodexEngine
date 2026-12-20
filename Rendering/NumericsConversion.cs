using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Rendering;

/// <summary>The runtime's numbers (<see cref="System.Numerics"/>) as the framework's and back. Both lay matrices out alike.</summary>
public static class NumericsConversion
{
    public static Vector3 ToFramework(this in N.Vector3 v) => new(v.X, v.Y, v.Z);
    public static Quaternion ToFramework(this in N.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
    public static Matrix ToFramework(this in N.Matrix4x4 m) => new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);

    public static N.Vector3 ToNumerics(this in Vector3 v) => new(v.X, v.Y, v.Z);
    public static N.Quaternion ToNumerics(this in Quaternion q) => new(q.X, q.Y, q.Z, q.W);
    public static N.Matrix4x4 ToNumerics(this in Matrix m) => new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
}
