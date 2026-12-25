using System.Reflection;
using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>The framework's vectors and MathHelper: one description of each operation, by component, checked on all three.</summary>
static class FrameworkVectorTests
{
    const int Rounds = 100;
    static readonly Type[] types = [typeof(Vector2), typeof(Vector3), typeof(Vector4)];

    static float[] Parts(object v) => [.. v.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => (float)f.GetValue(v))];
    static object Call(Type t, string name, params object[] args) => t.GetMethod(name, [.. args.Select(a => a.GetType())]).Invoke(null, args);

    static void Same(object got, IEnumerable<float> expected, string what, float tolerance = 1e-3f)
    {
        float[] a = Parts(got), b = [.. expected];
        Check.That(a.Length == b.Length, $"{what}: {a.Length} components");
        for (int i = 0; i < a.Length; i++) Check.Near(a[i], b[i], tolerance * MathF.Max(1, MathF.Abs(b[i])), $"{got.GetType().Name} {what} [{i}]");
    }

    static float Clamp01(float t) => Math.Clamp(t, 0, 1);
    static float Smooth(float a, float b, float t) { t = Clamp01(t); return a + (b - a) * t * t * (3 - 2 * t); }
    static float Hermite(float a, float u, float b, float v, float t) =>
        (2 * t * t * t - 3 * t * t + 1) * a + (t * t * t - 2 * t * t + t) * u + (-2 * t * t * t + 3 * t * t) * b + (t * t * t - t * t) * v;
    static float Catmull(float a, float b, float c, float d, float t) =>
        .5f * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t * t * t);

    [Test]
    public static void OperationsGoComponentByComponent()
    {
        var s = new MathSamples(41);
        foreach (var t in types)
            for (int i = 0; i < Rounds; i++)
            {
                object a = s.Of(t), b = s.Of(t), c = s.Of(t), d = s.Of(t);
                float[] x = Parts(a), y = Parts(b), z = Parts(c), w = Parts(d);
                float f = s.Number(2);
                if (MathF.Abs(f) < .01f) f = 1;
                IEnumerable<float> Each(Func<int, float> part) => Enumerable.Range(0, x.Length).Select(part);
                foreach (var (method, op, expected) in new (string, string, IEnumerable<float>)[]
                {
                    ("Add", "op_Addition", Each(k => x[k] + y[k])), ("Subtract", "op_Subtraction", Each(k => x[k] - y[k])),
                    ("Multiply", "op_Multiply", Each(k => x[k] * y[k])), ("Divide", "op_Division", Each(k => x[k] / y[k])),
                })
                {
                    Same(Call(t, method, a, b), expected, method);
                    Same(Call(t, op, a, b), expected, op);
                }
                Same(Call(t, "Multiply", a, f), Each(k => x[k] * f), "scaled");
                Same(Call(t, "op_Multiply", a, f), Each(k => x[k] * f), "* f");
                Same(Call(t, "op_Multiply", f, a), Each(k => x[k] * f), "f *");
                Same(Call(t, "Divide", a, f), Each(k => x[k] / f), "divided");
                Same(Call(t, "op_Division", a, f), Each(k => x[k] / f), "/ f");
                Same(Call(t, "Negate", a), Each(k => -x[k]), "negated");
                Same(Call(t, "op_UnaryNegation", a), Each(k => -x[k]), "-");
                Same(Call(t, "Min", a, b), Each(k => MathF.Min(x[k], y[k])), "min");
                Same(Call(t, "Max", a, b), Each(k => MathF.Max(x[k], y[k])), "max");
                object low = Call(t, "Min", b, c), high = Call(t, "Max", b, c);
                Same(Call(t, "Clamp", a, low, high), Each(k => Math.Clamp(x[k], MathF.Min(y[k], z[k]), MathF.Max(y[k], z[k]))), "clamp");
                Same(Call(t, "Lerp", a, b, f), Each(k => x[k] + (y[k] - x[k]) * f), "lerp");
                Same(Call(t, "SmoothStep", a, b, f), Each(k => Smooth(x[k], y[k], f)), "smooth step");
                Same(Call(t, "Barycentric", a, b, c, .2f, f), Each(k => x[k] + .2f * (y[k] - x[k]) + f * (z[k] - x[k])), "barycentric");
                Same(Call(t, "Hermite", a, b, c, d, f), Each(k => Hermite(x[k], y[k], z[k], w[k], f)), "hermite", 5e-3f);
                Same(Call(t, "CatmullRom", a, b, c, d, f), Each(k => Catmull(x[k], y[k], z[k], w[k], f)), "catmull-rom", 5e-3f);

                float dot = Each(k => x[k] * y[k]).Sum(), length = MathF.Sqrt(Each(k => x[k] * x[k]).Sum()), apart = MathF.Sqrt(Each(k => (x[k] - y[k]) * (x[k] - y[k])).Sum());
                Check.Near((float)Call(t, "Dot", a, b), dot, 1e-3f * MathF.Max(1, MathF.Abs(dot)), "dot");
                Check.Near((float)t.GetMethod("Length").Invoke(a, null), length, 1e-3f, "length");
                Check.Near((float)t.GetMethod("LengthSquared").Invoke(a, null), length * length, 1e-1f, "squared length");
                Check.Near((float)Call(t, "Distance", a, b), apart, 1e-3f, "distance");
                Check.Near((float)Call(t, "DistanceSquared", a, b), apart * apart, 1e-1f, "squared distance");
                Same(Call(t, "Normalize", a), Each(k => x[k] / length), "normalized");
                t.GetMethod("Normalize", Type.EmptyTypes).Invoke(a, null);
                Same(a, Each(k => x[k] / length), "normalized in place");
            }
    }

    [Test]
    public static void CrossAndReflection()
    {
        var s = new MathSamples(42);
        for (int i = 0; i < Rounds; i++)
        {
            Vector3 a = s.V3(), b = s.V3(), n = s.Unit();
            var cross = N.Vector3.Cross(new(a.X, a.Y, a.Z), new(b.X, b.Y, b.Z));
            Same(Vector3.Cross(a, b), [cross.X, cross.Y, cross.Z], "cross");
            var r = Vector3.Reflect(a, n);
            Check.Near(Vector3.Dot(r, n), -Vector3.Dot(a, n), 1e-3f, "what went into the plane comes out");
            Check.Near(r.Length(), a.Length(), 1e-3f, "as fast");
            var flat = N.Vector2.Normalize(new(n.X, n.Y));
            var back = N.Vector2.Reflect(new(a.X, a.Y), flat);
            Same(Vector2.Reflect(new Vector2(a.X, a.Y), new Vector2(flat.X, flat.Y)), [back.X, back.Y], "reflection in 2D");
        }
    }

    [Test]
    public static void ConstantsAndConstructors()
    {
        Check.That(Vector2.Zero == new Vector2(0) && Vector2.One == new Vector2(1) && Vector2.UnitX == new Vector2(1, 0) && Vector2.UnitY == new Vector2(0, 1), "Vector2");
        Check.That(Vector3.Zero == new Vector3(0) && Vector3.One == new Vector3(1) && Vector3.UnitX == new Vector3(1, 0, 0) && Vector3.UnitY == new Vector3(0, 1, 0) && Vector3.UnitZ == new Vector3(0, 0, 1), "Vector3");
        Check.That(Vector3.Up == Vector3.UnitY && Vector3.Down == -Vector3.Up && Vector3.Right == Vector3.UnitX && Vector3.Left == -Vector3.Right && Vector3.Backward == Vector3.UnitZ && Vector3.Forward == -Vector3.Backward, "directions");
        Check.That(Vector4.Zero == new Vector4(0) && Vector4.One == new Vector4(1) && Vector4.UnitX + Vector4.UnitY + Vector4.UnitZ + Vector4.UnitW == Vector4.One, "Vector4");
        Check.That(new Vector3(new Vector2(1, 2), 3) == new Vector3(1, 2, 3) && new Vector4(new Vector2(1, 2), 3, 4) == new Vector4(1, 2, 3, 4) && new Vector4(new Vector3(1, 2, 3), 4) == new Vector4(1, 2, 3, 4), "from shorter ones");
    }

    static N.Matrix4x4 Net(Matrix m) => System.Runtime.CompilerServices.Unsafe.BitCast<Matrix, N.Matrix4x4>(m);

    [Test]
    public static void TransformsAreThoseOfSystemNumerics()
    {
        var s = new MathSamples(43);
        for (int i = 0; i < 300; i++)
        {
            var m = s.Any(2);
            var q = s.Turn();
            N.Quaternion nq = new(q.X, q.Y, q.Z, q.W);
            Vector2 a = s.V2(); Vector3 b = s.V3(); Vector4 c = s.V4();
            N.Vector2 na = new(a.X, a.Y); N.Vector3 nb = new(b.X, b.Y, b.Z); N.Vector4 nc = new(c.X, c.Y, c.Z, c.W);
            float[] Flat2(N.Vector2 v) => [v.X, v.Y];
            float[] Flat3(N.Vector3 v) => [v.X, v.Y, v.Z];
            float[] Flat4(N.Vector4 v) => [v.X, v.Y, v.Z, v.W];
            Same(Vector2.Transform(a, m), Flat2(N.Vector2.Transform(na, Net(m))), "by a matrix");
            Same(Vector2.TransformNormal(a, m), Flat2(N.Vector2.TransformNormal(na, Net(m))), "normal by a matrix");
            Same(Vector2.Transform(a, q), Flat2(N.Vector2.Transform(na, nq)), "by a turn");
            Same(Vector3.Transform(b, m), Flat3(N.Vector3.Transform(nb, Net(m))), "by a matrix");
            Same(Vector3.TransformNormal(b, m), Flat3(N.Vector3.TransformNormal(nb, Net(m))), "normal by a matrix");
            Same(Vector3.Transform(b, q), Flat3(N.Vector3.Transform(nb, nq)), "by a turn");
            Same(Vector4.Transform(a, m), Flat4(N.Vector4.Transform(na, Net(m))), "a Vector2 by a matrix");
            Same(Vector4.Transform(b, m), Flat4(N.Vector4.Transform(nb, Net(m))), "a Vector3 by a matrix");
            Same(Vector4.Transform(c, m), Flat4(N.Vector4.Transform(nc, Net(m))), "by a matrix");
            Same(Vector4.Transform(a, q), Flat4(N.Vector4.Transform(na, nq)), "a Vector2 by a turn");
            Same(Vector4.Transform(b, q), Flat4(N.Vector4.Transform(nb, nq)), "a Vector3 by a turn");
            Same(Vector4.Transform(c, q), Flat4(N.Vector4.Transform(nc, nq)), "by a turn");
        }
    }

    delegate void Whole<T, U>(T[] from, ref U by, T[] to);
    delegate void Part<T, U>(T[] from, int at, ref U by, T[] to, int start, int count);

    static void Arrays<T, U>(string name, Func<T, U, T> one) where T : struct
    {
        var s = new MathSamples(44);
        var whole = typeof(T).GetMethod(name, [typeof(T[]), typeof(U).MakeByRefType(), typeof(T[])]).CreateDelegate<Whole<T, U>>();
        var part = typeof(T).GetMethod(name, [typeof(T[]), typeof(int), typeof(U).MakeByRefType(), typeof(T[]), typeof(int), typeof(int)]).CreateDelegate<Part<T, U>>();
        var from = Enumerable.Range(0, 13).Select(_ => (T)s.Of(typeof(T))).ToArray();
        U by = (U)s.Of(typeof(U));
        var expected = from.Select(v => one(v, by)).ToArray();
        string what = $"{typeof(T).Name}[] {name} by {typeof(U).Name}";

        var to = new T[15];
        whole(from, ref by, to);
        for (int i = 0; i < 15; i++) Check.That(MathSamples.Same(to[i], i < 13 ? expected[i] : default(T)), $"{what}, entry {i}");
        to = new T[15];
        part(from, 3, ref by, to, 5, 6);
        for (int i = 0; i < 15; i++) Check.That(MathSamples.Same(to[i], i is >= 5 and < 11 ? expected[i - 2] : default(T)), $"{what}, part, entry {i}");
        var same = (T[])from.Clone();
        whole(same, ref by, same);
        for (int i = 0; i < 13; i++) Check.That(MathSamples.Same(same[i], expected[i]), $"{what} in place, entry {i}");
        same = (T[])from.Clone();
        part(same, 2, ref by, same, 2, 9);
        for (int i = 0; i < 13; i++) Check.That(MathSamples.Same(same[i], i is >= 2 and < 11 ? expected[i] : from[i]), $"{what} part in place, entry {i}");
    }

    [Test]
    public static void WholeArraysTransformAsTheirEntriesDo()
    {
        Arrays<Vector2, Matrix>("Transform", Vector2.Transform);
        Arrays<Vector2, Quaternion>("Transform", Vector2.Transform);
        Arrays<Vector2, Matrix>("TransformNormal", Vector2.TransformNormal);
        Arrays<Vector3, Matrix>("Transform", Vector3.Transform);
        Arrays<Vector3, Quaternion>("Transform", Vector3.Transform);
        Arrays<Vector3, Matrix>("TransformNormal", Vector3.TransformNormal);
        Arrays<Vector4, Matrix>("Transform", Vector4.Transform);
        Arrays<Vector4, Quaternion>("Transform", Vector4.Transform);
    }

    [Test]
    public static void ScalarHelpers()
    {
        var s = new MathSamples(45);
        for (int i = 0; i < 500; i++)
        {
            float a = s.Number(), b = s.Number(), c = s.Number(), d = s.Number(), t = s.Number(2);
            Check.Near(MathHelper.Barycentric(a, b, c, .3f, t), a + (b - a) * .3f + (c - a) * t, 1e-3f, "barycentric");
            Check.Near(MathHelper.CatmullRom(a, b, c, d, t), Catmull(a, b, c, d, t), 2e-2f, "catmull-rom");
            Check.Near(MathHelper.Hermite(a, b, c, d, t), Hermite(a, b, c, d, t), 2e-2f, "hermite");
            Check.Near(MathHelper.SmoothStep(a, b, t), Smooth(a, b, t), 1e-3f, "smooth step");
            Check.Near(MathHelper.Lerp(a, b, t), a + (b - a) * t, 1e-3f, "lerp");
            Check.Near(MathHelper.Distance(a, b), MathF.Abs(a - b), 0, "distance");
            Check.That(MathHelper.Min(a, b) == MathF.Min(a, b) && MathHelper.Max(a, b) == MathF.Max(a, b), "least and most");
            Check.That(MathHelper.Clamp(c, MathF.Min(a, b), MathF.Max(a, b)) == Math.Clamp(c, MathF.Min(a, b), MathF.Max(a, b)), "clamp");
            Check.Near(MathHelper.ToDegrees(a), a * 180 / MathF.PI, 1e-2f, "degrees");
            Check.Near(MathHelper.ToRadians(a), a * MathF.PI / 180, 1e-5f, "radians");
            float angle = a * 10, wrapped = MathHelper.WrapAngle(angle);
            Check.That(wrapped > -MathHelper.Pi - 1e-6f && wrapped <= MathHelper.Pi, $"{angle} wraps to {wrapped}");
            Check.Near(MathF.Sin(wrapped), MathF.Sin(angle), 1e-3f, "the wrapped angle is the same angle");
            Check.Near(MathF.Cos(wrapped), MathF.Cos(angle), 1e-3f, "in its cosine too");
        }
        Check.Near(MathHelper.Hermite(3, 1, 7, 1, 0), 3, 0, "hermite starts at its first value");
        Check.Near(MathHelper.Hermite(3, 1, 7, 1, 1), 7, 0, "and ends at its second");
        Check.Near(MathHelper.Pi, MathF.PI, 0, "pi"); Check.Near(MathHelper.TwoPi, MathF.Tau, 0, "a whole turn");
        Check.Near(MathHelper.Log2E, MathF.Log2(MathF.E), 1e-6f, "log2 e"); Check.Near(MathHelper.Log10E, MathF.Log10(MathF.E), 1e-6f, "log10 e");
    }
}
