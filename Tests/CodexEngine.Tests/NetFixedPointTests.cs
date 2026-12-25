using System.Numerics;
using CodexNetworking.FixedPoint;

namespace CodexEngine.Tests;

/// <summary>Fix64, its vectors and FixRandom against exact references (Int128, BigInteger) and double.</summary>
static class NetFixedPointTests
{
    const double Step = 1.0 / 65536;

    /// <summary>A raw value whose magnitude is spread evenly over the bit lengths up to <paramref name="bits"/>.</summary>
    static long Raw(Random random, int bits)
    {
        long value = random.NextInt64() >> (63 - random.Next(1, bits + 1));
        return random.Next(2) == 0 ? value : -value;
    }

    static Fix64 F(double value) => Fix64.FromDouble(value);

    static void Near(double actual, double expected, double tolerance, string what) =>
        Check.That(Math.Abs(actual - expected) <= tolerance, $"{what}: {actual} (expected {expected} ± {tolerance})");

    [Test]
    public static void ConversionsRoundAsTheySay()
    {
        var random = new Random(1);
        for (int i = 0; i < 20000; i++)
        {
            long raw = Raw(random, 52);
            var value = Fix64.FromRaw(raw);
            Check.That(Fix64.FromDouble(value.ToDouble()) == value, "a double holds it exactly");
            Check.That(value.ToLong() == (long)Math.Floor(raw / 65536.0) && (long)value == value.ToLong(), "the integer part rounds down");
            double real = (random.NextDouble() - 0.5) * 1e6;
            Near(F(real).ToDouble(), real, Step / 2, "FromDouble rounds to nearest");
            int whole = random.Next(int.MinValue, int.MaxValue);
            Fix64 converted = whole;
            Check.That(converted.ToInt() == whole && (int)converted == whole && Fix64.FromLong(whole) == converted && Fix64.FromInt(whole).Raw == (long)whole << 16, "integers are exact");
        }
        Check.That(F(-1.5).ToInt() == -2 && F(1.5).ToInt() == 1, "toward negative infinity");
        Check.That((float)F(0.25) == 0.25f && (double)F(0.25) == 0.25 && F(-0.5).ToFloat() == -0.5f && Fix64.FromFloat(0.75f) == F(0.75), "float conversions");
        Check.That(F(1.5).ToString() == "1.5" && F(-0.25).ToString() == "-0.25", "text");
        Check.That(Fix64.Zero.Raw == 0 && Fix64.One.Raw == 65536 && Fix64.MinusOne.Raw == -65536 && Fix64.Half.Raw == 32768 && Fix64.Two.Raw == 131072 && Fix64.Epsilon.Raw == 1, "constants");
        foreach (var (constant, exact) in new[] { (Fix64.Pi, Math.PI), (Fix64.TwoPi, 2 * Math.PI), (Fix64.PiOver2, Math.PI / 2), (Fix64.PiOver4, Math.PI / 4), (Fix64.Deg2Rad, Math.PI / 180), (Fix64.Rad2Deg, 180 / Math.PI) })
            Near(constant.ToDouble(), exact, Step / 2, "a constant is the nearest value");
    }

    [Test]
    public static void ArithmeticMatchesWideIntegers()
    {
        var random = new Random(2);
        for (int i = 0; i < 100000; i++)
        {
            Fix64 a = Fix64.FromRaw(Raw(random, 40)), b = Fix64.FromRaw(Raw(random, 40));
            Check.That((a + b).Raw == a.Raw + b.Raw && (a - b).Raw == a.Raw - b.Raw && (-a).Raw == -a.Raw, "sums");
            Int128 product = (Int128)a.Raw * b.Raw;
            if (Int128.Abs(product) < (Int128)long.MaxValue) Check.That((a * b).Raw == (long)(product >> 16), $"{a} * {b} is floored");
            int k = random.Next(-1000, 1000);
            Check.That((a * k).Raw == a.Raw * k && k * a == a * k, "times an int");
            if (k != 0) Check.That((a / k).Raw == a.Raw / k, "over an int");
            if (b.Raw == 0) continue;
            Check.That((a / b).Raw == (long)(((Int128)a.Raw << 16) / b.Raw), $"{a} / {b} truncates");
            Check.That((a % b).Raw == a.Raw % b.Raw, "remainder");
            int shift = random.Next(0, 10);
            Check.That((a << shift).Raw == a.Raw << shift && (a >> shift).Raw == a.Raw >> shift, "shifts");
        }
        bool threw = false;
        try { _ = Fix64.One / Fix64.Zero; } catch (DivideByZeroException) { threw = true; }
        Check.That(threw, "division by zero throws");
    }

    /// <summary>Numerators too large to shift take a split path: exact while the divisor is below 2^47, close to it above.</summary>
    [Test]
    public static void DivisionOfHugeValuesStaysExact()
    {
        var random = new Random(3);
        for (int i = 0; i < 100000; i++)
        {
            long a = Raw(random, 62), b = Raw(random, 62);
            if (b == 0) continue;
            Int128 exact = ((Int128)a << 16) / b;
            if (Int128.Abs(exact) > long.MaxValue) continue;
            long got = (Fix64.FromRaw(a) / Fix64.FromRaw(b)).Raw;
            if (Math.Abs(b) < 1L << 47) Check.That(got == (long)exact, $"{a} / {b}: {got}, not {exact}");
            else Check.That(Int128.Abs(got - exact) <= 2, $"{a} / {b}: {got} is close to {exact}");
        }
        Check.That(Fix64.FromFraction(1, 3).Raw == 21845 && Fix64.FromFraction(-3, 2).Raw == -98304 && Fix64.FromFraction(7, 7) == Fix64.One, "fractions");
    }

    [Test]
    public static void RoundingAndComparison()
    {
        var random = new Random(4);
        for (int i = 0; i < 30000; i++)
        {
            Fix64 v = Fix64.FromRaw(Raw(random, 45)), w = random.Next(4) == 0 ? v : Fix64.FromRaw(Raw(random, 45));
            double d = v.ToDouble(), e = w.ToDouble();
            Check.That(Fix64.Floor(v).ToDouble() == Math.Floor(d) && Fix64.Ceiling(v).ToDouble() == Math.Ceiling(d) && Fix64.Round(v).ToDouble() == Math.Floor(d + 0.5), $"rounding {v}");
            Check.That(Fix64.Abs(v).ToDouble() == Math.Abs(d) && Fix64.Sign(v) == Math.Sign(d), "magnitude and sign");
            Check.That(v < w == d < e && v > w == d > e && v <= w == d <= e && v >= w == d >= e && v == w == (d == e) && v != w == (d != e), "operators");
            Check.That(Math.Sign(v.CompareTo(w)) == Math.Sign(d.CompareTo(e)) && v.Equals(w) == (d == e) && v.Equals((object)w) == (d == e) && !v.Equals("x"), "CompareTo and Equals");
            Check.That(v != w || v.GetHashCode() == w.GetHashCode(), "equal values hash equal");
            Check.That(Fix64.Min(v, w).ToDouble() == Math.Min(d, e) && Fix64.Max(v, w).ToDouble() == Math.Max(d, e), "min and max");
            Check.That(Fix64.Clamp(v, -Fix64.One, Fix64.Two).ToDouble() == Math.Clamp(d, -1, 2) && Fix64.Clamp01(v).ToDouble() == Math.Clamp(d, 0, 1), "clamps");
        }
        Check.That(Fix64.Lerp(2, 4, Fix64.Half) == 3 && Fix64.Lerp(2, 4, 2) == 6 && Fix64.Lerp(5, 5, Fix64.Half) == 5, "lerp, unclamped");
    }

    [Test]
    public static void SquareRootsAreFloored()
    {
        var random = new Random(5);
        for (int i = 0; i < 40000; i++)
        {
            ulong n = (ulong)random.NextInt64() << 1 >> random.Next(0, 64);
            ulong root = Fix64.IntegerSqrt(n);
            Check.That((UInt128)root * root <= n && (UInt128)(root + 1) * (root + 1) > n, $"root of {n}");
            long raw = Math.Abs(Raw(random, 46));
            BigInteger r = Fix64.Sqrt(Fix64.FromRaw(raw)).Raw, wide = (BigInteger)raw << 16;
            Check.That(r * r <= wide && (r + 1) * (r + 1) > wide, $"root of raw {raw}");
            long huge = random.NextInt64(1L << 47, long.MaxValue);
            Near(Fix64.Sqrt(Fix64.FromRaw(huge)).ToDouble(), Math.Sqrt(huge / 65536.0), 1.0 / 256, "root of a huge value");
        }
        Check.That(Fix64.IntegerSqrt(ulong.MaxValue) == uint.MaxValue && Fix64.IntegerSqrt(0) == 0 && Fix64.Sqrt(Fix64.Zero) == Fix64.Zero && Fix64.Sqrt(9) == 3, "the ends");
        bool threw = false;
        try { Fix64.Sqrt(-1); } catch (ArgumentOutOfRangeException) { threw = true; }
        Check.That(threw, "a negative value has no root");
    }

    [Test]
    public static void TrigonometryIsWithinItsStatedError()
    {
        var random = new Random(6);
        for (int i = 0; i < 40000; i++)
        {
            double angle = i < 2000 ? (i - 1000) * Math.PI / 4 / 100 : (random.NextDouble() - 0.5) * 60;
            Fix64 fixedAngle = F(angle);
            angle = fixedAngle.ToDouble();
            Fix64.SinCos(fixedAngle, out Fix64 sin, out Fix64 cos);
            double tolerance = 5e-5 + Math.Abs(angle) / (2 * Math.PI) * 1.2e-6;
            Near(sin.ToDouble(), Math.Sin(angle), tolerance, $"sin {angle}");
            Near(cos.ToDouble(), Math.Cos(angle), tolerance, $"cos {angle}");
            Check.That(Fix64.Sin(fixedAngle) == sin && Fix64.Cos(fixedAngle) == cos, "the single forms agree");
            if (Math.Abs(Math.Cos(angle)) > 0.1) Near(Fix64.Tan(fixedAngle).ToDouble(), Math.Tan(angle), 2e-2, $"tan {angle}");

            Fix64 x = Fix64.FromRaw(Raw(random, 60)), y = Fix64.FromRaw(Raw(random, 60));
            if (random.Next(20) == 0) x = Fix64.Zero;
            if (random.Next(20) == 0) y = Fix64.Zero;
            double expected = Math.Atan2(y.ToDouble(), x.ToDouble());
            if (x != Fix64.Zero || y != Fix64.Zero) Near(Fix64.Atan2(y, x).ToDouble(), expected, 5e-5, $"atan2({y}, {x})");
        }
        Check.That(Fix64.Atan2(0, 0) == 0 && Fix64.Atan2(0, -1) == Fix64.Pi && Fix64.Atan2(1, 0) == Fix64.PiOver2 && Fix64.Atan2(-1, 0) == -Fix64.PiOver2, "the axes");
        for (double v = -1; v <= 1; v += 1.0 / 512)
        {
            // (near ±1 the angle moves by the root of a raw step)
            double tolerance = 5e-5 + Step / Math.Sqrt(Math.Max(Step, 1 - v * v));
            Near(Fix64.Asin(F(v)).ToDouble(), Math.Asin(v), tolerance, $"asin {v}");
            Near(Fix64.Acos(F(v)).ToDouble(), Math.Acos(v), tolerance, $"acos {v}");
            Near(Fix64.Atan(F(v * 5)).ToDouble(), Math.Atan(v * 5), 5e-5, $"atan {v * 5}");
        }
        Check.That(Fix64.Asin(3) == Fix64.PiOver2 && Fix64.Acos(-3) == Fix64.Pi && Fix64.Acos(5) == 0, "outside [-1, 1] clamps");
    }

    /// <summary>The results are part of the lockstep protocol: these must never change, on any machine.</summary>
    [Test]
    public static void ResultsAreTheSameOnEveryMachine()
    {
        long hash = 17;
        void Mix(Fix64 v) => hash = hash * 1000003 ^ v.Raw;
        var random = new FixRandom(99);
        for (int i = 0; i < 5000; i++)
        {
            Fix64 a = random.Range(-100, 100), b = random.Range(1, 50);
            Fix64.SinCos(a, out Fix64 s, out Fix64 c);
            Mix(s); Mix(c); Mix(Fix64.Atan2(a, b)); Mix(Fix64.Sqrt(b)); Mix(a / b); Mix(a * b);
            var v = new FixVector3(a, b, s).Normalized;
            Mix(v.X); Mix(v.Y); Mix(v.Z);
        }
        Check.That(hash == GoldenArithmetic, $"arithmetic: {hash}");
        var r = new FixRandom(1);
        Check.That(r.NextUInt64() == 5180492295206395165UL && r.NextUInt64() == 12380297144915551517UL, "xorshift64* from seed 1");
    }

    const long GoldenArithmetic = -368727812448479829;

    [Test]
    public static void RandomIsRepeatableAndUniform()
    {
        var a = new FixRandom(42);
        var b = new FixRandom(42);
        for (int i = 0; i < 1000; i++) Check.That(a.NextUInt64() == b.NextUInt64(), "the same seed gives the same sequence");
        var saved = a;
        uint next = a.NextUInt32();
        Check.That(saved.NextUInt32() == next, "a copy of the state continues the sequence, as a rollback needs");
        Check.That(new FixRandom(0).State != 0, "seed 0 does not stick at zero");

        var counts = new int[10];
        int heads = 0;
        double sum = 0;
        FixVector2 mean = FixVector2.Zero;
        const int n = 50000;
        for (int i = 0; i < n; i++)
        {
            int value = a.NextInt(10);
            Check.That(value is >= 0 and < 10, "below the bound");
            counts[value]++;
            Check.That(a.NextInt(-5, 7) is >= -5 and < 7, "in the range");
            if (a.NextBool()) heads++;
            Fix64 unit = a.NextFix();
            Check.That(unit >= 0 && unit < 1, "in [0, 1)");
            sum += unit.ToDouble();
            Fix64 ranged = a.Range(-3, F(4.5));
            Check.That(ranged >= -3 && ranged < F(4.5), "in the fixed range");
            FixVector2 direction = a.NextDirection2();
            Near(direction.Magnitude.ToDouble(), 1, 2e-4, "a unit direction");
            mean += direction;
        }
        Check.That(counts.All(c => Math.Abs(c - n / 10) < 400) && Math.Abs(heads - n / 2) < 700, "evenly spread");
        Near(sum / n, 0.5, 0.01, "mean");
        Near(mean.Magnitude.ToDouble() / n, 0, 0.02, "directions all around");
        Check.That(a.NextInt(1) == 0 && a.NextInt(3, 4) == 3, "a single choice");
    }

    [Test]
    public static void VectorsMatchDoubles()
    {
        var random = new FixRandom(7);
        for (int i = 0; i < 10000; i++)
        {
            FixVector3 a = new(random.Range(-90, 90), random.Range(-90, 90), random.Range(-90, 90)), b = new(random.Range(-90, 90), random.Range(-90, 90), random.Range(-90, 90));
            Vector3D x = new(a), y = new(b);
            Fix64 t = random.Range(-2, 2);
            Same(a + b, x.X + y.X, x.Y + y.Y, x.Z + y.Z, 0);
            Same(a - b, x.X - y.X, x.Y - y.Y, x.Z - y.Z, 0);
            Same(-a, -x.X, -x.Y, -x.Z, 0);
            Same(a * t, x.X * t.ToDouble(), x.Y * t.ToDouble(), x.Z * t.ToDouble(), Step);
            Check.That(a * t == t * a, "scale from either side");
            Same(a / 4, x.X / 4, x.Y / 4, x.Z / 4, Step);
            Near(FixVector3.Dot(a, b).ToDouble(), x.X * y.X + x.Y * y.Y + x.Z * y.Z, 3 * Step, "dot");
            Same(FixVector3.Cross(a, b), x.Y * y.Z - x.Z * y.Y, x.Z * y.X - x.X * y.Z, x.X * y.Y - x.Y * y.X, 2 * Step);
            double length = Math.Sqrt(x.X * x.X + x.Y * x.Y + x.Z * x.Z);
            Near(a.Magnitude.ToDouble(), length, 1e-3, "length");
            if (length > 1) Near(a.Normalized.Magnitude.ToDouble(), 1, 2e-3, "normalized");
            Near(FixVector3.Distance(a, b).ToDouble(), Math.Sqrt(Math.Pow(x.X - y.X, 2) + Math.Pow(x.Y - y.Y, 2) + Math.Pow(x.Z - y.Z, 2)), 1e-2, "distance");
            Check.That(FixVector3.SqrDistance(a, b) == (a - b).SqrMagnitude && a.XZ == new FixVector2(a.X, a.Z), "squared distance, ground plane");
            Check.That(FixVector3.Min(a, b) == new FixVector3(Fix64.Min(a.X, b.X), Fix64.Min(a.Y, b.Y), Fix64.Min(a.Z, b.Z)) && FixVector3.Max(a, b) + FixVector3.Min(a, b) == a + b, "component min and max");
            Check.That(FixVector3.Lerp(a, b, 0) == a && FixVector3.Lerp(a, b, 1) == b, "lerp ends");
            if (b.SqrMagnitude > 100)
            {
                FixVector3 along = FixVector3.Project(a, b);
                Near(FixVector3.Dot(a - along, b).ToDouble(), 0, 0.6, "what a projection leaves is at a right angle");
            }

            FixVector2 p = a.XZ, q = b.XZ;
            Near(FixVector2.Dot(p, q).ToDouble(), x.X * y.X + x.Z * y.Z, 2 * Step, "2D dot");
            Near(FixVector2.Cross(p, q).ToDouble(), x.X * y.Z - x.Z * y.X, 2 * Step, "2D cross");
            Check.That((p + q) - q == p && -(-p) == p && p * 2 == p + p && 2 * p == p * 2 && (p * 2) / 2 == p, "2D arithmetic");
            Check.That(p.Perpendicular == new FixVector2(-p.Y, p.X) && FixVector2.SqrDistance(p, q) == (p - q).SqrMagnitude, "2D perpendicular");
            Near(FixVector2.Distance(p, q).ToDouble(), Math.Sqrt(Math.Pow(x.X - y.X, 2) + Math.Pow(x.Z - y.Z, 2)), 1e-2, "2D distance");
            FixVector2 turned = p.Rotate(t);
            double cos = Math.Cos(t.ToDouble()), sin = Math.Sin(t.ToDouble());
            Near(turned.X.ToDouble(), x.X * cos - x.Z * sin, 1e-2, "rotated x");
            Near(turned.Y.ToDouble(), x.X * sin + x.Z * cos, 1e-2, "rotated y");
            Near(FixVector2.FromAngle(t).Angle.ToDouble(), t.ToDouble(), 2e-4, "the angle of a direction");
            if (p.Magnitude > 1) Near(p.Normalized.Magnitude.ToDouble(), 1, 2e-3, "2D normalized");
            Check.That(FixVector2.Min(p, q) + FixVector2.Max(p, q) == p + q && FixVector2.Lerp(p, q, 1) == q, "2D min, max, lerp");
        }
        Check.That(FixVector3.Zero.Normalized == FixVector3.Zero && FixVector2.Zero.Normalized == FixVector2.Zero && FixVector3.Project(FixVector3.One, FixVector3.Zero) == FixVector3.Zero, "zero vectors stay zero");
        Check.That(FixVector3.Cross(FixVector3.UnitX, FixVector3.UnitY) == FixVector3.UnitZ && FixVector2.Cross(FixVector2.UnitX, FixVector2.UnitY) == 1, "handedness");
        Check.That(FixVector3.One.Equals((object)FixVector3.One) && !FixVector3.One.Equals(null) && FixVector3.One != FixVector3.Zero && FixVector3.One.GetHashCode() == new FixVector3(1, 1, 1).GetHashCode() && FixVector3.UnitX.ToString() == "(1, 0, 0)", "3D equality and text");
        Check.That(FixVector2.One.Equals((object)FixVector2.One) && !FixVector2.One.Equals(1) && FixVector2.One != FixVector2.Zero && FixVector2.One.GetHashCode() == new FixVector2(1, 1).GetHashCode() && FixVector2.UnitY.ToString() == "(0, 1)", "2D equality and text");
    }

    readonly record struct Vector3D(double X, double Y, double Z)
    {
        public Vector3D(FixVector3 v) : this(v.X.ToDouble(), v.Y.ToDouble(), v.Z.ToDouble()) { }
    }

    static void Same(FixVector3 actual, double x, double y, double z, double tolerance)
    {
        Near(actual.X.ToDouble(), x, tolerance, "x");
        Near(actual.Y.ToDouble(), y, tolerance, "y");
        Near(actual.Z.ToDouble(), z, tolerance, "z");
    }

    [Test]
    public static void ARandomRangeMayBeWiderThanAnInt()
    {
        FixRandom wide = new(3), same = new(3), plain = new(3);
        int low = 0, high = 0;
        for (int i = 0; i < 1000; i++) { int v = wide.NextInt(-2_000_000_000, 2_000_000_000); Check.That(v is >= -2_000_000_000 and < 2_000_000_000, $"{v}"); if (v < -1_000_000_000) low++; if (v > 1_000_000_000) high++; }
        Check.That(low is > 200 and < 300 && high is > 200 and < 300, $"spread evenly: {low}, {high}");
        for (int i = 0; i < 1000; i++) Check.That(same.NextInt(-7, 50) == -7 + plain.NextInt(57), "a usual range gives what it always gave");
    }
}
