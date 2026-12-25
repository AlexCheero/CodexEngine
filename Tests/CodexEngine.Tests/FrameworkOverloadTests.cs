using System.Reflection;
using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

/// <summary>Seeded values of the framework's mathematical types, and a comparison of any two of them.</summary>
sealed class MathSamples(int seed)
{
    readonly Random random = new(seed);

    public float Number(float most = 10) => (random.NextSingle() * 2 - 1) * most;
    public int Whole(int from, int to) => random.Next(from, to);
    public Vector2 V2(float most = 10) => new(Number(most), Number(most));
    public Vector3 V3(float most = 10) => new(Number(most), Number(most), Number(most));
    public Vector4 V4(float most = 10) => new(Number(most), Number(most), Number(most), Number(most));

    public Vector3 Unit()
    {
        while (true)
        {
            var v = V3(1);
            float length = MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            if (length > .1f) return new Vector3(v.X / length, v.Y / length, v.Z / length);
        }
    }

    public Quaternion Turn()
    {
        var axis = Unit();
        float half = Number(3.1f) / 2, sin = MathF.Sin(half);
        return new Quaternion(axis.X * sin, axis.Y * sin, axis.Z * sin, MathF.Cos(half));
    }

    /// <summary>Sixteen unrelated numbers.</summary>
    public Matrix Any(float most = 10)
    {
        Matrix m = default;
        foreach (ref float f in System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix, float>(new Span<Matrix>(ref m))) f = Number(most);
        return m;
    }

    /// <summary>A turn, a scale and a move, by System.Numerics.</summary>
    public Matrix Placement()
    {
        var q = System.Runtime.CompilerServices.Unsafe.BitCast<Quaternion, System.Numerics.Quaternion>(Turn());
        var m = System.Numerics.Matrix4x4.CreateScale(1 + Number(.8f), 1 + Number(.8f), 1 + Number(.8f)) * System.Numerics.Matrix4x4.CreateFromQuaternion(q);
        m.Translation = new(Number(), Number(), Number());
        return System.Runtime.CompilerServices.Unsafe.BitCast<System.Numerics.Matrix4x4, Matrix>(m);
    }

    public BoundingBox Box(float most = 10)
    {
        Vector3 at = V3(most), half = V3(most / 3);
        half = new Vector3(MathF.Abs(half.X) + .1f, MathF.Abs(half.Y) + .1f, MathF.Abs(half.Z) + .1f);
        return new BoundingBox(new Vector3(at.X - half.X, at.Y - half.Y, at.Z - half.Z), new Vector3(at.X + half.X, at.Y + half.Y, at.Z + half.Z));
    }

    public BoundingSphere Sphere(float most = 10) => new(V3(most), MathF.Abs(Number(most / 2)) + .1f);
    public Ray Ray() => new(V3(), Unit());
    public Plane Plane() => new(Unit(), Number(5));

    public object Of(Type type) =>
        type == typeof(float) ? random.NextSingle()
        : type == typeof(int) ? Whole(1, 50)
        : type == typeof(Vector2) ? V2()
        : type == typeof(Vector3) ? V3()
        : type == typeof(Vector4) ? V4()
        : type == typeof(Quaternion) ? Turn()
        : type == typeof(Matrix) ? Placement()
        : type == typeof(Plane) ? Plane()
        : type == typeof(Ray) ? Ray()
        : type == typeof(BoundingBox) ? Box()
        : type == typeof(BoundingSphere) ? Sphere()
        : type == typeof(BoundingFrustum) ? new BoundingFrustum(Matrix.CreateLookAt(V3(), V3(), Vector3.Up) * Matrix.CreatePerspectiveFieldOfView(1f, 1.3f, .5f, 20f))
        : type == typeof(Point) ? new Point(Whole(-20, 20), Whole(-20, 20))
        : type == typeof(Rectangle) ? new Rectangle(Whole(-20, 20), Whole(-20, 20), Whole(1, 20), Whole(1, 20))
        : type == typeof(Vector3?) ? (Vector3?)V3()
        : null;

    /// <summary>Equal, or two structs of floats no further apart than rounding.</summary>
    public static bool Same(object a, object b, float tolerance = 1e-4f)
    {
        if (a == null || b == null) return a == b;
        if (a is float x && b is float y) return x.Equals(y) || MathF.Abs(x - y) <= tolerance * MathF.Max(1, MathF.Max(MathF.Abs(x), MathF.Abs(y)));
        if (a.GetType() != b.GetType()) return false;
        if (a.GetType().IsPrimitive || a.GetType().IsEnum || !a.GetType().IsValueType) return a.Equals(b);
        foreach (var field in a.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            if (!Same(field.GetValue(a), field.GetValue(b), tolerance)) return false;
        return true;
    }
}

/// <summary>Every "ref ... out result" overload of the framework's mathematics gives what the one by value gives.</summary>
static class FrameworkOverloadTests
{
    static readonly Type[] types =
    [
        typeof(Vector2), typeof(Vector3), typeof(Vector4), typeof(Quaternion), typeof(Matrix), typeof(Plane), typeof(Ray),
        typeof(BoundingBox), typeof(BoundingSphere), typeof(BoundingFrustum), typeof(Rectangle),
    ];

    static Type Plain(Type t) => t.IsByRef ? t.GetElementType() : t;

    static IEnumerable<(Type Type, MethodInfo ByRef)> WithOut()
    {
        foreach (var type in types)
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                if (method.ReturnType == typeof(void) && method.GetParameters() is { Length: > 0 } p && p[^1].IsOut) yield return (type, method);
    }

    [Test]
    public static void RefOverloadsGiveWhatTheOnesByValueGive()
    {
        var samples = new MathSamples(11);
        int compared = 0;
        foreach (var (type, byRef) in WithOut())
        {
            var parameters = byRef.GetParameters();
            var inputs = parameters[..^1].Select(p => Plain(p.ParameterType)).ToArray();
            var byValue = type.GetMethod(byRef.Name, inputs);
            if (byValue == null) continue;
            Check.That(byValue.ReturnType == Plain(parameters[^1].ParameterType), $"{type.Name}.{byRef.Name}: both overloads give the same type");
            compared++;
            for (int round = 0; round < 40; round++)
            {
                object self = byRef.IsStatic ? null : samples.Of(type);
                var given = inputs.Select(samples.Of).ToArray();
                object[] args = [.. given, null];
                object expected;
                try { expected = byValue.Invoke(self, (object[])given.Clone()); }
                catch (TargetInvocationException e) when (e.InnerException is ArgumentException)
                {
                    bool too = false;
                    try { byRef.Invoke(self, args); } catch (TargetInvocationException) { too = true; }
                    Check.That(too, $"{type.Name}.{byRef.Name}: both overloads refuse {string.Join(", ", given)}");
                    continue;
                }
                byRef.Invoke(self, args);
                Check.That(MathSamples.Same(args[^1], expected), $"{type.Name}.{byRef.Name}({string.Join(", ", given)}) by ref gave {args[^1]}, by value {expected}");
                for (int i = 0; i < given.Length; i++) Check.That(Equals(args[i], given[i]), $"{type.Name}.{byRef.Name} left its input {i} alone");
            }
        }
        Check.That(compared > 120, $"{compared} pairs of overloads were compared");
    }

    delegate void One<T>(ref T a, out T r);
    delegate void Two<T>(ref T a, ref T b, out T r);
    delegate void OneScaled<T>(ref T a, float s, out T r);
    delegate void TwoScaled<T>(ref T a, ref T b, float s, out T r);
    delegate void Three<T>(ref T a, ref T b, ref T c, out T r);
    delegate void By<T, U>(ref T a, ref U b, out T r);

    static bool Fits(MethodInfo method, params Type[] inputs) =>
        method.GetParameters() is { } p && p.Length == inputs.Length + 1 && p.Take(inputs.Length).Select(x => x.ParameterType).SequenceEqual(inputs);

    static int Aliased<T>() where T : struct
    {
        var samples = new MathSamples(12);
        int found = 0;
        Type t = typeof(T).MakeByRefType(), number = typeof(float);
        foreach (var (type, method) in WithOut())
        {
            if (!method.IsStatic || type != typeof(T) || method.GetParameters()[^1].ParameterType != t) continue;
            string name = $"{type.Name}.{method.Name}({string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))})";
            void Compare(T got, T expected, string which) => Check.That(MathSamples.Same(got, expected), $"{name} with its {which} input as its result gave {got}, not {expected}");
            for (int round = 0; round < 20; round++)
            {
                T a = (T)samples.Of(typeof(T)), b = (T)samples.Of(typeof(T)), c = (T)samples.Of(typeof(T)), r, x;
                float s = (float)samples.Of(number);
                if (Fits(method, t))
                {
                    var call = method.CreateDelegate<One<T>>();
                    call(ref a, out r); x = a; call(ref x, out x); Compare(x, r, "only");
                }
                else if (Fits(method, t, t))
                {
                    var call = method.CreateDelegate<Two<T>>();
                    call(ref a, ref b, out r);
                    x = a; call(ref x, ref b, out x); Compare(x, r, "first");
                    x = b; call(ref a, ref x, out x); Compare(x, r, "second");
                    call(ref a, ref a, out r); x = a; call(ref x, ref x, out x); Compare(x, r, "both");
                }
                else if (Fits(method, t, number))
                {
                    var call = method.CreateDelegate<OneScaled<T>>();
                    call(ref a, s, out r); x = a; call(ref x, s, out x); Compare(x, r, "only");
                }
                else if (Fits(method, t, t, number))
                {
                    var call = method.CreateDelegate<TwoScaled<T>>();
                    call(ref a, ref b, s, out r);
                    x = a; call(ref x, ref b, s, out x); Compare(x, r, "first");
                    x = b; call(ref a, ref x, s, out x); Compare(x, r, "second");
                }
                else if (Fits(method, t, t, t))
                {
                    var call = method.CreateDelegate<Three<T>>();
                    call(ref a, ref b, ref c, out r);
                    x = a; call(ref x, ref b, ref c, out x); Compare(x, r, "first");
                    x = b; call(ref a, ref x, ref c, out x); Compare(x, r, "second");
                    x = c; call(ref a, ref b, ref x, out x); Compare(x, r, "third");
                }
                else if (Fits(method, t, typeof(Matrix).MakeByRefType())) By<Matrix>();
                else if (Fits(method, t, typeof(Quaternion).MakeByRefType())) By<Quaternion>();
                else break;
                if (round == 0) found++;

                void By<U>()
                {
                    var call = method.CreateDelegate<By<T, U>>();
                    U u = (U)samples.Of(typeof(U));
                    T o, y = a;
                    call(ref a, ref u, out o); call(ref y, ref u, out y); Compare(y, o, "first");
                }
            }
        }
        return found;
    }

    [Test]
    public static void AResultMayBeWrittenOverAnInput()
    {
        Check.That(Aliased<Vector2>() is var inVector2 && inVector2 >= 17, $"{inVector2} overloads of Vector2 were tried");
        Check.That(Aliased<Vector3>() is var inVector3 && inVector3 >= 18, $"{inVector3} overloads of Vector3 were tried");
        Check.That(Aliased<Vector4>() is var inVector4 && inVector4 >= 15, $"{inVector4} overloads of Vector4 were tried");
        Check.That(Aliased<Quaternion>() is var inQuaternion && inQuaternion >= 10, $"{inQuaternion} overloads of Quaternion were tried");
        Check.That(Aliased<Matrix>() is var inMatrix && inMatrix >= 9, $"{inMatrix} overloads of Matrix were tried");
        Check.That(Aliased<Plane>() is var inPlane && inPlane >= 3, $"{inPlane} overloads of Plane were tried");
    }

    [Test]
    public static void EqualityHashAndTextOfEveryMathType()
    {
        var samples = new MathSamples(13);
        foreach (var type in types.Append(typeof(Point)))
            for (int round = 0; round < 20; round++)
            {
                object a = samples.Of(type), b = samples.Of(type);
                object again = type == typeof(BoundingFrustum) ? new BoundingFrustum(((BoundingFrustum)a).Matrix) : a;
                var equal = type.GetMethod("op_Equality", [type, type]);
                var unequal = type.GetMethod("op_Inequality", [type, type]);
                var typed = type.GetMethod("Equals", [type]);
                Check.That(a.Equals(again) && (bool)typed.Invoke(a, [again]) && (bool)equal.Invoke(null, [a, again]) && !(bool)unequal.Invoke(null, [a, again]), $"{type.Name} equals its copy");
                Check.That(!a.Equals(b) && !(bool)typed.Invoke(a, [b]) && !(bool)equal.Invoke(null, [a, b]) && (bool)unequal.Invoke(null, [a, b]), $"{a} is not {b}");
                Check.That(!a.Equals("another thing") && !a.Equals(null), $"{type.Name} is no string and not null");
                Check.That(a.GetHashCode() == again.GetHashCode(), $"{type.Name}: equal values hash alike");
                Check.That(a.ToString() == again.ToString() && a.ToString().StartsWith('{') && a.ToString().EndsWith('}'), $"{type.Name} writes itself as {a}");
            }
    }

    [Test]
    public static void OneFieldThatDiffersMakesTwoValuesUnequal()
    {
        var samples = new MathSamples(14);
        foreach (var type in types.Append(typeof(Point)).Where(t => t.IsValueType))
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                object a = samples.Of(type), b = System.Runtime.CompilerServices.RuntimeHelpers.GetObjectValue(a);
                object other;
                do other = samples.Of(field.FieldType); while (other.Equals(field.GetValue(a)));
                field.SetValue(b, other);
                Check.That(!a.Equals(b) && !b.Equals(a), $"{type.Name}.{field.Name} counts");
                Check.That((bool)type.GetMethod("op_Inequality").Invoke(null, [a, b]), $"{type.Name}.{field.Name} counts for !=");
            }
    }
}
