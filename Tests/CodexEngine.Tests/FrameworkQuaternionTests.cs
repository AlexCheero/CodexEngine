using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>The framework's Quaternion and Plane against System.Numerics.</summary>
static class FrameworkQuaternionTests
{
    const int Rounds = 300;
    static N.Quaternion Net(Quaternion q) => new(q.X, q.Y, q.Z, q.W);

    static void Same(Quaternion got, N.Quaternion expected, string what, float tolerance = 1e-4f) =>
        Check.That(MathSamples.Same(got, new Quaternion(expected.X, expected.Y, expected.Z, expected.W), tolerance), $"{what}: {got}, not {expected}");

    /// <summary>The same turn: q and -q are one.</summary>
    static void SameTurn(Quaternion got, N.Quaternion expected, string what) =>
        Check.Near(MathF.Abs(N.Quaternion.Dot(Net(got), expected)), 1, 1e-3f, what);

    [Test]
    public static void ArithmeticIsThatOfSystemNumerics()
    {
        var s = new MathSamples(31);
        for (int i = 0; i < Rounds; i++)
        {
            Quaternion a = new(s.V3(), s.Number()), b = new(s.V3(), s.Number());
            Same(a + b, Net(a) + Net(b), "a + b");
            Same(a - b, Net(a) - Net(b), "a - b");
            Same(a * b, Net(a) * Net(b), "a * b");
            Same(a * 3, Net(a) * 3, "a * 3");
            Same(a / b, Net(a) / Net(b), "a / b", 1e-3f);
            Same(-a, -Net(a), "-a");
            Same(Quaternion.Concatenate(a, b), N.Quaternion.Concatenate(Net(a), Net(b)), "concatenate");
            Same(Quaternion.Conjugate(a), N.Quaternion.Conjugate(Net(a)), "conjugate");
            Same(Quaternion.Inverse(a), N.Quaternion.Inverse(Net(a)), "inverse");
            Same(Quaternion.Normalize(a), N.Quaternion.Normalize(Net(a)), "normalize");
            Check.Near(Quaternion.Dot(a, b), N.Quaternion.Dot(Net(a), Net(b)), 1e-2f, "dot");
            Check.Near(a.Length(), Net(a).Length(), 1e-4f, "length");
            Check.Near(a.LengthSquared(), Net(a).LengthSquared(), 1e-2f, "squared length");
            var c = a; c.Conjugate(); Check.That(c == Quaternion.Conjugate(a), "conjugated in place");
            c = a; c.Normalize(); Check.That(c == Quaternion.Normalize(a), "normalized in place");
        }
        Check.That(Quaternion.Identity == new Quaternion(0, 0, 0, 1), "identity");
    }

    [Test]
    public static void MadeFromAxesAnglesAndMatrices()
    {
        var s = new MathSamples(32);
        for (int i = 0; i < Rounds; i++)
        {
            var axis = s.Unit();
            float angle = s.Number(7), yaw = s.Number(3), pitch = s.Number(3), roll = s.Number(3);
            Same(Quaternion.CreateFromAxisAngle(axis, angle), N.Quaternion.CreateFromAxisAngle(new(axis.X, axis.Y, axis.Z), angle), "axis and angle");
            Same(Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll), N.Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll), "yaw, pitch, roll");
            var q = s.Turn();
            SameTurn(Quaternion.CreateFromRotationMatrix(Matrix.CreateFromQuaternion(q)), Net(q), "through a matrix and back");
        }
        // Half turns: the trace is -1, and each of the other three branches has its turn.
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            SameTurn(Quaternion.CreateFromRotationMatrix(Matrix.CreateFromAxisAngle(axis, MathHelper.Pi)), new N.Quaternion(axis.X, axis.Y, axis.Z, 0), $"half a turn about {axis}");
    }

    [Test]
    public static void BlendsBetweenTurns()
    {
        var s = new MathSamples(33);
        for (int i = 0; i < Rounds; i++)
        {
            Quaternion a = s.Turn(), b = s.Turn();
            float t = (i % 11) / 10f;
            Same(Quaternion.Lerp(a, b, t), N.Quaternion.Lerp(Net(a), Net(b), t), "lerp", 1e-3f);
            Same(Quaternion.Slerp(a, b, t), N.Quaternion.Slerp(Net(a), Net(b), t), "slerp", 1e-3f);
        }
        var q = s.Turn();
        SameTurn(Quaternion.Slerp(q, q, .5f), Net(q), "between a turn and itself");
        SameTurn(Quaternion.Slerp(q, -q, .5f), Net(q), "between a turn and its negative");
    }

    [Test]
    public static void PlanesTurnAndMeasure()
    {
        var s = new MathSamples(34);
        for (int i = 0; i < Rounds; i++)
        {
            Vector3 a = s.V3(), b = s.V3(), c = s.V3();
            var plane = new Plane(a, b, c);
            Check.Near(plane.Normal.Length(), 1, 1e-4f, "a plane of three points has a unit normal");
            foreach (var p in new[] { a, b, c }) Check.Near(plane.DotCoordinate(p), 0, 1e-3f, "and goes through them");
            var net = N.Plane.CreateFromVertices(new(a.X, a.Y, a.Z), new(b.X, b.Y, b.Z), new(c.X, c.Y, c.Z));
            Check.That(Vector3.Dot(plane.Normal, new Vector3(net.Normal.X, net.Normal.Y, net.Normal.Z)) > .999f, "facing as System.Numerics has it");

            var v = s.V4();
            Check.Near(plane.Dot(v), plane.Normal.X * v.X + plane.Normal.Y * v.Y + plane.Normal.Z * v.Z + plane.D * v.W, 1e-3f, "dot");
            Check.Near(plane.DotNormal(a), Vector3.Dot(plane.Normal, a), 1e-4f, "dot with the normal");
            plane.Dot(ref v, out float dot); plane.DotNormal(ref a, out float along); plane.DotCoordinate(ref a, out float off);
            Check.That(dot == plane.Dot(v) && along == plane.DotNormal(a) && off == plane.DotCoordinate(a), "by ref too");

            var m = s.Placement();
            var moved = Plane.Transform(plane, m);
            foreach (var p in new[] { a, b, c }) Check.Near(moved.DotCoordinate(Vector3.Transform(p, m)), 0, 1e-2f * MathF.Max(1, moved.Normal.Length()), "its points stay on it");
            var turn = s.Turn();
            var turned = Plane.Transform(plane, turn);
            Check.That((turned.Normal - Vector3.Transform(plane.Normal, turn)).Length() < 1e-4f && turned.D == plane.D, "turned");

            var loose = new Plane(s.V4());
            var unit = Plane.Normalize(loose);
            Check.Near(unit.Normal.Length(), 1, 1e-4f, "normalized");
            Check.Near(unit.D * loose.Normal.Length(), loose.D, 1e-3f, "with its distance");
            loose.Normalize();
            Check.That(MathSamples.Same(loose, unit), "in place too");
        }
        Check.That(new Plane(1, 2, 3, 4) == new Plane(new Vector4(1, 2, 3, 4)) && new Plane(1, 2, 3, 4) == new Plane(new Vector3(1, 2, 3), 4), "its constructors agree");
    }
}
