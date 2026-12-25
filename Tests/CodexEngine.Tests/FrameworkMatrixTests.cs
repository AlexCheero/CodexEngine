using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>The framework's Matrix against System.Numerics, which has the same layout and conventions.</summary>
static class FrameworkMatrixTests
{
    const int Rounds = 200;

    static N.Matrix4x4 Net(Matrix m) => Unsafe.BitCast<Matrix, N.Matrix4x4>(m);
    static Matrix Xna(N.Matrix4x4 m) => Unsafe.BitCast<N.Matrix4x4, Matrix>(m);
    static N.Vector3 Net(Vector3 v) => new(v.X, v.Y, v.Z);
    static N.Quaternion Net(Quaternion q) => new(q.X, q.Y, q.Z, q.W);
    static N.Plane Net(Plane p) => new(Net(p.Normal), p.D);

    static void Same(Matrix got, N.Matrix4x4 expected, string what, float tolerance = 1e-4f) =>
        Check.That(MathSamples.Same(got, Xna(expected), tolerance), $"{what}: {got}, not {Xna(expected)}");

    [Test]
    public static void ArithmeticIsThatOfSystemNumerics()
    {
        var s = new MathSamples(1);
        for (int i = 0; i < Rounds; i++)
        {
            Matrix a = s.Any(), b = s.Any();
            float f = s.Number() + 11;
            Same(a * b, Net(a) * Net(b), "a * b");
            Same(a + b, Net(a) + Net(b), "a + b");
            Same(a - b, Net(a) - Net(b), "a - b");
            Same(-a, -Net(a), "-a");
            Same(a * f, Net(a) * f, "a * f");
            Same(a / f, Net(a) * (1 / f), "a / f");
            Same(Matrix.Transpose(a), N.Matrix4x4.Transpose(Net(a)), "transpose");
            Same(Matrix.Lerp(a, b, .3f), N.Matrix4x4.Lerp(Net(a), Net(b), .3f), "lerp");
            Same(Matrix.Transform(a, s.Turn() is var q ? q : q), N.Matrix4x4.Transform(Net(a), Net(q)), "transform by a turn", 1e-3f);
            // (each entry divided by the other's, as XNA has it: not a product with the inverse)
            Matrix d = a / b;
            Check.Near(d.M23, a.M23 / b.M23, MathF.Abs(d.M23) * 1e-4f + 1e-5f, "a / b entry by entry");
            Check.Near(d.M44, a.M44 / b.M44, MathF.Abs(d.M44) * 1e-4f + 1e-5f, "a / b entry by entry");
        }
    }

    [Test]
    public static void DeterminantAndInverse()
    {
        var s = new MathSamples(2);
        for (int i = 0; i < Rounds; i++)
        {
            var m = s.Placement();
            float expected = Net(m).GetDeterminant();
            Check.Near(m.Determinant(), expected, MathF.Abs(expected) * 1e-3f + 1e-3f, "determinant");
            var back = Matrix.Invert(m);
            Check.That(MathSamples.Same(m * back, Matrix.Identity, 1e-3f), $"m * its inverse is {m * back}");
            N.Matrix4x4.Invert(Net(m), out var other);
            Same(back, other, "inverse", 1e-2f);
        }
        var flat = Matrix.Invert(Matrix.CreateScale(1, 0, 1));
        Check.That(float.IsNaN(flat.M11) || float.IsInfinity(flat.M22) || float.IsNaN(flat.M22), "a flat matrix has no inverse, and no exception says so");
    }

    [Test]
    public static void IdentityChangesNothing()
    {
        var m = new MathSamples(3).Any();
        Check.That(m * Matrix.Identity == m && Matrix.Identity * m == m, "identity");
        Check.Near(Matrix.Identity.Determinant(), 1, 0, "its determinant");
    }

    [Test]
    public static void DirectionsAndTranslationReadAndWriteTheRows()
    {
        var m = new MathSamples(4).Any();
        Check.That(m.Right == new Vector3(m.M11, m.M12, m.M13) && m.Left == -m.Right, "right and left");
        Check.That(m.Up == new Vector3(m.M21, m.M22, m.M23) && m.Down == -m.Up, "up and down");
        Check.That(m.Backward == new Vector3(m.M31, m.M32, m.M33) && m.Forward == -m.Backward, "backward and forward");
        Check.That(m.Translation == new Vector3(m.M41, m.M42, m.M43), "translation");
        var v = new Vector3(1, 2, 3);
        Matrix a = default;
        a.Right = v; Check.That(a.Right == v, "right set"); a.Left = v; Check.That(a.Right == -v, "left set");
        a.Up = v; Check.That(a.Up == v, "up set"); a.Down = v; Check.That(a.Up == -v, "down set");
        a.Backward = v; Check.That(a.Backward == v, "backward set"); a.Forward = v; Check.That(a.Forward == v && a.Backward == -v, "forward set");
        a.Translation = v; Check.That(a.Translation == v, "translation set");
        Check.That(a.M14 == 0 && a.M24 == 0 && a.M34 == 0 && a.M44 == 0, "the fourth column is not touched");
    }

    [Test]
    public static void RotationsScalesAndMoves()
    {
        var s = new MathSamples(5);
        for (int i = 0; i < Rounds; i++)
        {
            float angle = s.Number(7), yaw = s.Number(3), pitch = s.Number(3), roll = s.Number(3);
            Vector3 axis = s.Unit(), v = s.V3();
            var q = s.Turn();
            Same(Matrix.CreateRotationX(angle), N.Matrix4x4.CreateRotationX(angle), "x");
            Same(Matrix.CreateRotationY(angle), N.Matrix4x4.CreateRotationY(angle), "y");
            Same(Matrix.CreateRotationZ(angle), N.Matrix4x4.CreateRotationZ(angle), "z");
            Same(Matrix.CreateFromAxisAngle(axis, angle), N.Matrix4x4.CreateFromAxisAngle(Net(axis), angle), "axis and angle");
            Same(Matrix.CreateFromQuaternion(q), N.Matrix4x4.CreateFromQuaternion(Net(q)), "quaternion");
            Same(Matrix.CreateFromYawPitchRoll(yaw, pitch, roll), N.Matrix4x4.CreateFromYawPitchRoll(yaw, pitch, roll), "yaw, pitch, roll");
            Same(Matrix.CreateScale(v), N.Matrix4x4.CreateScale(Net(v)), "scale");
            Same(Matrix.CreateScale(v.X, v.Y, v.Z), N.Matrix4x4.CreateScale(Net(v)), "scale by three");
            Same(Matrix.CreateScale(v.X), N.Matrix4x4.CreateScale(v.X), "scale by one");
            Same(Matrix.CreateTranslation(v), N.Matrix4x4.CreateTranslation(Net(v)), "translation");
            Same(Matrix.CreateTranslation(v.X, v.Y, v.Z), N.Matrix4x4.CreateTranslation(Net(v)), "translation by three");
        }
    }

    [Test]
    public static void ViewsAndWorlds()
    {
        var s = new MathSamples(6);
        for (int i = 0; i < Rounds; i++)
        {
            Vector3 at = s.V3(), to = s.V3(), forward = s.Unit(), up = MathF.Abs(forward.Y) > .9f ? Vector3.UnitX : Vector3.UnitY;
            Same(Matrix.CreateLookAt(at, to, Vector3.Up), N.Matrix4x4.CreateLookAt(Net(at), Net(to), N.Vector3.UnitY), "look at", 1e-3f);
            Same(Matrix.CreateWorld(at, forward, up), N.Matrix4x4.CreateWorld(Net(at), Net(forward), Net(up)), "world", 1e-3f);
            var world = Matrix.CreateWorld(at, forward, up);
            Check.That((world.Forward - forward).Length() < 1e-4f && world.Translation == at, "a world looks where it was told");
        }
    }

    [Test]
    public static void Projections()
    {
        var s = new MathSamples(7);
        for (int i = 0; i < Rounds; i++)
        {
            float w = MathF.Abs(s.Number()) + 1, h = MathF.Abs(s.Number()) + 1, near = MathF.Abs(s.Number(1)) + .1f, far = near + 10, l = s.Number(), b = s.Number();
            Same(Matrix.CreateOrthographic(w, h, near, far), N.Matrix4x4.CreateOrthographic(w, h, near, far), "orthographic");
            Same(Matrix.CreateOrthographicOffCenter(l, l + w, b, b + h, near, far), N.Matrix4x4.CreateOrthographicOffCenter(l, l + w, b, b + h, near, far), "orthographic off centre", 1e-3f);
            Same(Matrix.CreatePerspective(w, h, near, far), N.Matrix4x4.CreatePerspective(w, h, near, far), "perspective");
            Same(Matrix.CreatePerspectiveOffCenter(l, l + w, b, b + h, near, far), N.Matrix4x4.CreatePerspectiveOffCenter(l, l + w, b, b + h, near, far), "perspective off centre", 1e-3f);
            Same(Matrix.CreatePerspectiveFieldOfView(.1f + w / 5, w / h, near, far), N.Matrix4x4.CreatePerspectiveFieldOfView(.1f + w / 5, w / h, near, far), "field of view");
        }
    }

    static bool Refuses(Action call)
    {
        try { call(); return false; }
        catch (ArgumentException) { return true; }
    }

    [Test]
    public static void ProjectionsRefuseWhatCannotBeSeen()
    {
        Check.That(Refuses(() => Matrix.CreatePerspective(1, 1, 0, 10)), "a near plane at the eye");
        Check.That(Refuses(() => Matrix.CreatePerspective(1, 1, 1, 0)), "a far plane at the eye");
        Check.That(Refuses(() => Matrix.CreatePerspective(1, 1, 5, 4)), "the far plane before the near one");
        Check.That(Refuses(() => Matrix.CreatePerspectiveFieldOfView(0, 1, 1, 2)), "no angle");
        Check.That(Refuses(() => Matrix.CreatePerspectiveFieldOfView(3.2f, 1, 1, 2)), "more than half a turn");
        Check.That(Refuses(() => Matrix.CreatePerspectiveFieldOfView(1, 1, 0, 2)), "a near plane at the eye, by angle");
        Check.That(Refuses(() => Matrix.CreatePerspectiveFieldOfView(1, 1, 1, 0)), "a far plane at the eye, by angle");
        Check.That(Refuses(() => Matrix.CreatePerspectiveFieldOfView(1, 1, 2, 1)), "the far plane before the near one, by angle");
        Check.That(Refuses(() => Matrix.CreatePerspectiveOffCenter(0, 1, 0, 1, 0, 1)), "a near plane at the eye, off centre");
        Check.That(Refuses(() => Matrix.CreatePerspectiveOffCenter(0, 1, 0, 1, 1, 0)), "a far plane at the eye, off centre");
        Check.That(Refuses(() => Matrix.CreatePerspectiveOffCenter(0, 1, 0, 1, 2, 1)), "the far plane before the near one, off centre");
    }

    [Test]
    public static void ShadowsAndReflections()
    {
        var s = new MathSamples(8);
        for (int i = 0; i < Rounds; i++)
        {
            var plane = s.Plane();
            var light = s.Unit();
            Same(Matrix.CreateReflection(plane), N.Matrix4x4.CreateReflection(Net(plane)), "reflection");
            if (MathF.Abs(Vector3.Dot(light, plane.Normal)) < .1f) continue;
            // (a homogeneous matrix: where a point's shadow falls is what counts)
            var shadow = Matrix.CreateShadow(light, plane);
            var p = s.V3();
            var h = Vector4.Transform(p, shadow);
            var fallen = new Vector3(h.X / h.W, h.Y / h.W, h.Z / h.W);
            Check.Near(plane.DotCoordinate(fallen), 0, 2e-2f, "a shadow lies on its plane");
            Check.That(Vector3.Cross(fallen - p, light).Length() < 2e-2f * MathF.Max(1, (fallen - p).Length()), "and in the light's direction from what throws it");
        }
    }

    [Test]
    public static void BillboardsFaceTheCamera()
    {
        var s = new MathSamples(9);
        for (int i = 0; i < Rounds; i++)
        {
            Vector3 at = s.V3(), camera = s.V3(), look = s.Unit();
            Same(Matrix.CreateBillboard(at, camera, Vector3.Up, look), N.Matrix4x4.CreateBillboard(Net(at), Net(camera), N.Vector3.UnitY, Net(look)), "billboard", 1e-3f);
            Same(Matrix.CreateConstrainedBillboard(at, camera, Vector3.Up, look, null), N.Matrix4x4.CreateConstrainedBillboard(Net(at), Net(camera), N.Vector3.UnitY, Net(look), new N.Vector3(0, 0, -1)), "about an axis", 1e-3f);
        }
        // On top of the camera, the direction it looks in is used, or straight ahead without one.
        var one = Vector3.One;
        Check.That((Matrix.CreateBillboard(one, one, Vector3.Up, Vector3.UnitX).Backward + Vector3.UnitX).Length() < 1e-5f, "it faces against the camera's look");
        Check.That((Matrix.CreateBillboard(one, one, Vector3.Up, null).Backward - Vector3.Forward).Length() < 1e-5f, "with no look it takes the forward direction, as XNA does");
        var on = Matrix.CreateConstrainedBillboard(one, one, Vector3.Up, null, null);
        Check.That((on.Up - Vector3.Up).Length() < 1e-5f && on.Translation == one, "the axis stays up");
        // Seen along its axis: the object's own forward decides, or another axis when that will not do either.
        foreach (var forward in new Vector3?[] { null, Vector3.Forward, Vector3.Up })
        foreach (var axis in new[] { Vector3.Up, Vector3.Forward })
        {
            var m = Matrix.CreateConstrainedBillboard(one, one + axis * 5, axis, null, forward);
            Check.Near(m.Right.Length(), 1, 1e-4f, "right is a direction");
            Check.Near(Vector3.Dot(m.Right, axis), 0, 1e-4f, "across the axis");
            Check.That((m.Up - axis).Length() < 1e-5f, "the axis is kept");
        }
    }

    static Matrix Compose(Vector3 scale, Quaternion turn, Vector3 move) =>
        Matrix.CreateScale(scale) * Matrix.CreateFromQuaternion(turn) * Matrix.CreateTranslation(move);

    [Test]
    public static void DecomposedPartsMakeTheMatrixAgain()
    {
        var s = new MathSamples(10);
        for (int i = 0; i < Rounds; i++)
        {
            var scale = new Vector3(1.2f + s.Number(1), 1.2f + s.Number(1), 1.2f + s.Number(1));
            var turn = s.Turn();
            var move = s.V3();
            var m = Compose(scale, turn, move);
            Check.That(m.Decompose(out var gotScale, out var gotTurn, out var gotMove), "it comes apart");
            Check.That((gotScale - scale).Length() < 1e-3f, $"scale {gotScale}, not {scale}");
            Check.Near(MathF.Abs(Quaternion.Dot(gotTurn, turn)), 1, 1e-3f, "turn");
            Check.That(gotMove == move, "move");
        }
        Check.That(!Matrix.CreateScale(1, 0, 1).Decompose(out var flat, out var none, out _) && flat == new Vector3(1, 0, 1) && none == Quaternion.Identity, "a flat matrix has no turn");
    }

    [Test]
    public static void AMirroredMatrixDecomposesToo()
    {
        var s = new MathSamples(20);
        for (int i = 0; i < Rounds; i++)
        {
            var scale = new Vector3(1.2f + s.Number(1), 1.2f + s.Number(1), 1.2f + s.Number(1));
            if (i % 4 == 0) scale.X = -scale.X; else if (i % 4 == 1) scale.Y = -scale.Y; else if (i % 4 == 2) scale.Z = -scale.Z; else scale = -scale;
            var m = Compose(scale, s.Turn(), s.V3());
            Check.That(m.Decompose(out var gotScale, out var gotTurn, out var gotMove), "it comes apart");
            Check.Near(gotTurn.Length(), 1, 1e-3f, "its turn is a turn");
            Check.That(MathSamples.Same(Compose(gotScale, gotTurn, gotMove), m, 1e-3f), $"the parts of {m} make {Compose(gotScale, gotTurn, gotMove)}");
        }
    }
}
