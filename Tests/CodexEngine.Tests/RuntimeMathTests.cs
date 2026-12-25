using System.Numerics;
using CodexEngine.Navigation;
using CodexEngine.Numbers;
using CodexEngine.Runtime;
using Q = CodexEngine.Runtime.Quaternion;
using V = CodexEngine.Runtime.Vector3;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>The engine's numbers: scalars, vectors, random draws, exact roots, spheres by the block, capsules swept past capsules.</summary>
static class RuntimeMathTests
{
    [Test]
    public static void AnglesTakeTheShortWay()
    {
        var random = new Random(1);
        for (int i = 0; i < 2000; i++)
        {
            float a = random.NextSingle() * 2000 - 1000, b = random.NextSingle() * 2000 - 1000, d = Mathf.DeltaAngle(a, b);
            Check.That(d is >= -180 and <= 180, "a difference is at most half a turn");
            Check.Near(MathF.Cos((a + d) * Mathf.Deg2Rad), MathF.Cos(b * Mathf.Deg2Rad), 2e-3f, "and leads to the other");
            Check.Near(MathF.Sin(Mathf.LerpAngle(a, b, 1) * Mathf.Deg2Rad), MathF.Sin(b * Mathf.Deg2Rad), 2e-3f, "all of the way");
            float r = Mathf.Repeat(a, 7);
            Check.That(r is >= 0 and <= 7, "a repeated number is in its range");
            float s = Mathf.MoveTowardsAngle(a, b, 10);
            Check.That(Math.Abs(s - a) <= 10.001f && Math.Abs(Mathf.DeltaAngle(s, b)) <= Math.Max(0, Math.Abs(d) - 10) + 2e-3f, "a step toward an angle is one");
        }
        Check.That(Mathf.MoveTowards(1, 5, 2) == 3 && Mathf.MoveTowards(1, -5, 2) == -1 && Mathf.MoveTowards(1, 2, 5) == 2, "steps do not go past");
        Check.That(Mathf.InverseLerp(2, 6, 3) == .25f && Mathf.InverseLerp(6, 2, 3) == .75f && Mathf.InverseLerp(2, 2, 3) == 0 && Mathf.InverseLerp(2, 6, 9) == 1, "shares of a range");
        Check.That(Mathf.SmoothStep(2, 4, .5f) == 3 && Mathf.SmoothStep(2, 4, -1) == 2 && Mathf.SmoothStep(2, 4, 7) == 4 && Mathf.Lerp(2, 4, 3) == 4 && Mathf.LerpUnclamped(2, 4, 3) == 8, "between two numbers");
        Check.That(Mathf.RoundToInt(2.6f) == 3 && Mathf.CeilToInt(-1.5f) == -1 && Mathf.FloorToInt(-1.5f) == -2 && Mathf.Sign(-3) == -1 && Mathf.Max(1, 5, 3) == 5 && Mathf.Min(4f, 2, 3) == 2 && Mathf.Clamp(9, 1, 4) == 4 && Mathf.Clamp(-9f, 1, 4) == 1, "whole numbers and bounds");
        Check.That(Mathf.Abs(-2) == 2 && Mathf.Abs(-2.5f) == 2.5f && Mathf.Sqrt(9) == 3 && Mathf.Exp(0) == 1 && Mathf.Log(1) == 0 && Mathf.Tan(0) == 0 && Mathf.Round(2.4f) == 2 && Mathf.Cos(0) == 1 && Mathf.Sin(0) == 0, "functions");
        Check.Near(Mathf.Atan2(1, 1) + Mathf.Asin(1), Mathf.PI * .75f, 1e-6f, "angles");
    }

    [Test]
    public static void DampingSettlesWithoutPassing()
    {
        foreach (float dt in new[] { 1 / 240f, 1 / 30f, .4f })
        {
            float at = 0, speed = 0, last = 0;
            for (float t = 0; t < 3; t += dt) { at = Mathf.SmoothDamp(at, 10, ref speed, .3f, 1000, dt); Check.That(at >= last - 1e-4f && at <= 10, $"it goes to its target and not past ({at})"); last = at; }
            Check.Near(at, 10, .02f, "it arrives");
            V p = default, v = default;
            var to = new V(3, -4, 5);
            for (float t = 0; t < 3; t += dt) { p = V.SmoothDamp(p, to, ref v, .3f, 1000, dt); Check.That(V.Dot(to - p, to) >= -1e-3f, "nor does a point"); }
            Check.That((p - to).magnitude < .02f, "it arrives too");
        }
        // The most speed holds.
        float x = 0, w = 0;
        for (int i = 0; i < 60; i++) { float was = x; x = Mathf.SmoothDamp(x, 1000, ref w, .5f, 20, 1 / 60f); Check.That((x - was) * 60 <= 21, "not faster than told"); }
        float turn = 170, spin = 0;
        for (int i = 0; i < 300; i++) turn = Mathf.SmoothDampAngle(turn, -170, ref spin, .2f, 1000, 1 / 60f);
        Check.Near(turn, 190, .1f, "an angle takes the short way round");
    }

    [Test]
    public static void VectorsAgreeWithTheLibrary()
    {
        var random = new Random(2);
        float R() => random.NextSingle() * 8 - 4;
        void Same(V a, N.Vector3 b, string what, float within = 1e-4f) => Check.That((a.ToNumerics() - b).Length() < within, $"{what}: {a} and {b}");
        for (int i = 0; i < 500; i++)
        {
            V a = new(R(), R(), R()), b = new(R(), R(), R());
            N.Vector3 c = a.ToNumerics(), d = b.ToNumerics();
            float t = random.NextSingle();
            Same(V.Cross(a, b), N.Vector3.Cross(c, d), "cross"); Same(a.normalized, N.Vector3.Normalize(c), "unit"); Same(V.Lerp(a, b, t), N.Vector3.Lerp(c, d, t), "between");
            Same(a * 2 - b / 2 + -a, c - d / 2, "sums"); Same(2 * a, c * 2, "times");
            Check.Near(V.Dot(a, b), N.Vector3.Dot(c, d), 1e-4f, "dot"); Check.Near(V.Distance(a, b), N.Vector3.Distance(c, d), 1e-4f, "distance");
            Check.Near(V.Dot(a - V.Project(a, b), b), 0, 1e-3f, "what a projection leaves is square to it");
            Q p = Q.Euler(R() * 40, R() * 40, R() * 40), q = Q.AngleAxis(R() * 40, b);
            Same(p * q * a, N.Vector3.Transform(N.Vector3.Transform(c, q.ToNumerics()), p.ToNumerics()), "turns", 1e-3f);
            Check.That(Q.Inverse(p) * p == Q.identity, "a turn undone");
            // Turning toward: by the angle allowed at most, and the length moves toward the other's.
            float most = random.NextSingle() * 2, grow = random.NextSingle();
            var r = V.RotateTowards(a, b, most, grow);
            float angle = V.Angle(a, b) * Mathf.Deg2Rad, turned = V.Angle(a, r) * Mathf.Deg2Rad;
            Check.Near(turned, Math.Min(angle, most), 3e-3f, "turned as far as allowed");
            Check.Near(V.Angle(r, b) * Mathf.Deg2Rad, Math.Max(0, angle - most), 3e-3f, "toward the other");
            Check.Near(r.magnitude, Mathf.MoveTowards(a.magnitude, b.magnitude, grow), 1e-3f, "and its length");
        }
        var back = V.RotateTowards(V.up, V.down, 1, 0);
        Check.Near(V.Angle(V.up, back), Mathf.Rad2Deg, .1f, "straight back it turns some way");
        Check.That(V.RotateTowards(default, new V(2, 0, 0), 1, .5f) == new V(.5f, 0, 0), "from nothing it grows");
        Check.That(V.MoveTowards(default, new V(0, 3, 4), 1) == new V(0, .6f, .8f) && V.MoveTowards(default, V.one, 9) == V.one && V.ClampMagnitude(new V(0, 6, 8), 5) == new V(0, 3, 4), "steps and lengths");
        Check.That(V.Project(V.one, default) == V.zero && default(V).normalized == V.zero && V.Angle(V.one, default) == 0, "nothing stays nothing");
        Check.That(V.one.Equals((object)V.one) && !V.one.Equals("x") && V.one.GetHashCode() == new V(1, 1, 1).GetHashCode() && V.left + V.right + V.forward + V.back == V.zero, "sameness");
        var flat = new CodexEngine.Runtime.Vector2(3, 4);
        Check.That(flat.magnitude == 5 && CodexEngine.Runtime.Vector2.ClampMagnitude(flat, 1).magnitude is > .999f and < 1.001f && (flat - flat).normalized.x == 0 && (flat + flat * 2 - flat / 1).x == 6, "in the plane");
    }

    [Test]
    public static void SeededDrawsAreTheLibrarys()
    {
        var ours = new SeedRandom();
        foreach (int seed in new[] { 0, 1, -1, 12345, int.MaxValue, int.MinValue, -77777 })
        {
            ours.Reset(seed);
            var theirs = new Random(seed);
            for (int i = 0; i < 5000; i++)
                if (i % 3 == 0) Check.That(ours.Next(i + 1) == theirs.Next(i + 1), $"seed {seed}: draw {i}");
                else Check.That(ours.NextSingle() == theirs.NextSingle(), $"seed {seed}: draw {i}");
        }
    }

    /// <summary>A draw next to 1 rounds up to it as a float; the library draws again then, since 1 itself is not in the range.</summary>
    [Test]
    public static void ADrawIsNeverOne()
    {
        // (found by looking: this seed's draw of this number is so near 1)
        var (seed, draws) = NearOne();
        var ours = new SeedRandom(seed); var theirs = new Random(seed);
        for (int i = 0; i < draws + 4; i++)
        {
            float a = ours.NextSingle(), b = theirs.NextSingle();
            Check.That(a < 1 && a == b, $"seed {seed}, draw {i}: {a}, the library's {b}");
        }
    }

    // A seed and how many draws lead to one of 1 - 1e-8 or nearer, whatever the generator.
    static (int, int) NearOne()
    {
        for (int seed = 1; seed < 40; seed++)
        {
            var random = new Random(seed);
            for (int i = 0; i < 2_000_000; i++) if ((float)random.NextDouble() == 1f) return (seed, i);
        }
        throw new TestFailure("no draw is near enough to 1");
    }

    enum Purpose : byte { A = 1, B = 2 }
    enum Wide { A = 1, B = 2 }
    enum Long : ulong { A = 1, B = 2 }
    enum Short : ushort { A = 1 }

    [Test]
    public static void HashesAreStable()
    {
        Check.That(Hashing.Bytes([]) == 0xCBF29CE484222325UL && Hashing.Bytes("a"u8) == 0xAF63DC4C8601EC8CUL && Hashing.Bytes("foobar"u8) == 0x85944171F73967E8UL, "FNV-1a as published");
        Check.That(Hashing.Text("ab") == Hashing.Bytes([(byte)'a', 0, (byte)'b', 0]), "a text is its bytes, low first");
        Check.That(Hashing.Roll(7, 8, 9, Purpose.B) == Hashing.Roll(7, 8, 9, Wide.B) && Hashing.Roll(7, 8, 9, Long.B) == Hashing.Roll(7, 8, 9, Wide.B) && Hashing.Roll(7, 8, 9, Short.A) == Hashing.Roll(7, 8, 9, Wide.A), "the enum's size does not matter");
        double sum = 0; var seen = new int[10]; var ids = new HashSet<uint>();
        for (uint i = 0; i < 20000; i++)
        {
            float u = Hashing.Unit(3, i, 5, Wide.A); int k = Hashing.Range(3, i, 5, Wide.B, -3, 7);
            Check.That(u is >= 0 and < 1 && k is >= -3 and < 7, "in range");
            sum += u; seen[k + 3]++; ids.Add(Hashing.ChildId(77, Wide.A, i)); ids.Add(Hashing.CellId((int)i, -4, Wide.A, 1));
        }
        Check.Near((float)(sum / 20000), .5f, .01f, "even");
        Check.That(seen.All(n => n is > 1800 and < 2200) && ids.Count > 39990, "each outcome as often, ids apart");
    }

    // ---------------------------------------------------------------- exact numbers of the navigation
    [Test]
    public static void RootsAreExact()
    {
        void Try(UInt128 v)
        {
            BigInteger r = NavMath.Isqrt(v), b = v;
            Check.That(r * r <= b && (r + 1) * (r + 1) > b, $"the root of {v} is not {r}");
            if (v <= ulong.MaxValue) Check.That(NavMath.Isqrt((ulong)v) == (ulong)r, "in either size");
        }
        for (ulong i = 0; i < 2000; i++) Try(i);
        var random = new Random(3);
        for (int bits = 1; bits <= 64; bits++)
            for (int k = 0; k < 20; k++)
            {
                ulong r = (ulong)random.NextInt64() * 2 + 1 >> 64 - bits;
                var square = (UInt128)r * r;
                Try(square); Try(square + 1); if (square > 0) Try(square - 1);
            }
        Try(ulong.MaxValue); Try(UInt128.MaxValue); Try(UInt128.MaxValue - 1);
        for (int i = 0; i < 2000; i++)
        {
            long a = random.NextInt64(-1000, 1000), b = random.NextInt64(1, 60);
            Check.That(NavMath.FloorDiv(a, b) == (long)Math.Floor((double)a / b), $"{a} / {b} rounded down");
            Check.That(NavMath.RoundHalfEven(Math.Abs(a), b) == (long)Math.Round((decimal)Math.Abs(a) / b, MidpointRounding.ToEven), $"{Math.Abs(a)} / {b} rounded");
        }
    }

    [Test]
    public static void RadiiFallIntoClasses()
    {
        foreach (int cell in new[] { 1, 7, 30, 64, 101 })
        {
            // The clearances a centre can have: half the diagonal of odd steps.
            var can = new SortedSet<int>();
            for (long u = 0; u < 60; u = u == 0 ? 1 : u + 2) for (long v = 0; v < 60; v = v == 0 ? 1 : v + 2) if (u + v > 0) can.Add((int)Math.Floor(Math.Sqrt((double)(u * u + v * v) * cell * cell)) / 2);
            for (int radius = 0; radius < cell * 12; radius++)
                Check.That(ClearanceClasses.Admit(cell, radius) == can.First(c => c >= radius), $"cell {cell}, radius {radius}: {ClearanceClasses.Admit(cell, radius)}, not {can.First(c => c >= radius)}");
        }
        int[] radii = [200, 0, 14, 35, 15, 200, 36], of = new int[7], at = new int[7];
        int n = ClearanceClasses.Collapse(30, radii, of, at);
        for (int i = 0; i < radii.Length; i++) Check.That(at[of[i]] == ClearanceClasses.Admit(30, radii[i]), "each radius is in its class");
        Check.That(at[..n].SequenceEqual(at[..n].Distinct().Order()) && of[0] == of[5] && of[1] == of[2] && of[1] == of[4], "classes ascend, and equal ones are one");
        foreach (var wrong in new Action[] { () => ClearanceClasses.Collapse(0, radii, of, at), () => ClearanceClasses.Collapse(30, radii, new int[2], at), () => ClearanceClasses.Collapse(30, radii, of, new int[1]) })
        {
            bool refused = false;
            try { wrong(); } catch (ArgumentException) { refused = true; }
            Check.That(refused, "too little room is refused");
        }
    }

    // ---------------------------------------------------------------- spheres
    [Test]
    public static void SpheresAreCulledAsOneByOne()
    {
        var random = new Random(4);
        float R(float s) => (random.NextSingle() * 2 - 1) * s;
        bool was = SphereTests.ForceScalar;
        try
        {
            foreach (int count in new[] { 0, 1, 15, 16, 17, 100 })
            {
                var set = new SphereSet(count);
                Check.That(set.Padded % SphereSet.Block == 0 && set.Padded >= count && set.Padded < count + SphereSet.Block, "whole blocks");
                for (int i = 0; i < count; i++) set.Set(i, R(20), R(20), R(20), random.NextSingle() * 4);
                var planes = Enumerable.Range(0, 6).Select(_ => new N.Vector4(N.Vector3.Normalize(new(R(1), R(1), R(1))), R(10) - 8)).ToArray();
                N.Vector3 centre = new(R(10), R(10), R(10)); float radius = 9;
                var limits = Enumerable.Range(0, set.Padded).Select(i => i % 3 == 0 ? 0 : random.NextSingle() * 30).ToArray();
                (int[], int[], float[], int[]) All()
                {
                    int[] a = new int[set.Padded], b = new int[set.Padded], c = new int[set.Padded]; var d = new float[set.Padded];
                    SphereTests.CullByPlanes(set, planes, a); SphereTests.CullBySphere(set, centre, radius, b); SphereTests.Distances(set, centre, d); SphereTests.CullByLimit(d, limits, c);
                    return (a[..count], b[..count], d[..count], c[..count]);
                }
                SphereTests.ForceScalar = false; var wide = All();
                SphereTests.ForceScalar = true; var plain = All();
                Check.That(wide.Item1.SequenceEqual(plain.Item1) && wide.Item2.SequenceEqual(plain.Item2) && wide.Item3.SequenceEqual(plain.Item3) && wide.Item4.SequenceEqual(plain.Item4), "both ways say the same to the bit");
                for (int i = 0; i < count; i++)
                {
                    var p = new N.Vector3(set.X[i], set.Y[i], set.Z[i]);
                    Check.That(plain.Item1[i] == (planes.Any(q => N.Vector3.Dot(p, new(q.X, q.Y, q.Z)) + q.W > set.Radius[i]) ? -1 : 0), "outside of a plane");
                    Check.That(Math.Abs(N.Vector3.Distance(p, centre) - radius - set.Radius[i]) < 1e-3f || plain.Item2[i] == (N.Vector3.Distance(p, centre) > radius + set.Radius[i] ? -1 : 0), "off the sphere");
                    Check.That(plain.Item4[i] == (limits[i] > 0 && plain.Item3[i] > limits[i] ? -1 : 0), "past its limit");
                }
            }
            // A test adds to what others found.
            var one = new SphereSet(1); one.Set(0, 0, 0, 0, 1);
            var found = new int[16]; found[0] = -1;
            SphereTests.ForceScalar = false;
            SphereTests.CullBySphere(one, default, 1, found);
            Check.That(found[0] == -1, "what is culled stays so");
            var scratch = SphereTests.Scratch.For(100);
            Check.That(scratch.Culled.Length >= 100 && scratch.Other.Length >= 100 && scratch.Distance.Length >= 100 && SphereTests.Scratch.For(50) == scratch, "a thread keeps its room");
            foreach (var wrong in new Action[] { () => one.Set(1, 0, 0, 0, 0), () => new SphereSet(-1), () => SphereTests.CullBySphere(one, default, 1, new int[3]), () => SphereTests.CullByPlanes(one, new N.Vector4[9], new int[16]) })
            {
                bool refused = false;
                try { wrong(); } catch (ArgumentOutOfRangeException) { refused = true; }
                Check.That(refused, "out of range is refused");
            }
        }
        finally { SphereTests.ForceScalar = was; }
    }

    // ---------------------------------------------------------------- capsules
    /// <summary>How near two segments come, by trying points of both and then finer about the best.</summary>
    static float Apart(in SweptCapsule a, in SweptCapsule b)
    {
        float lowS = 0, highS = 1, best = float.PositiveInfinity;
        for (int round = 0; round < 4; round++)
        {
            float at = 0;
            for (int i = 0; i <= 40; i++)
            {
                float s = lowS + (highS - lowS) * i / 40;
                var p = N.Vector3.Lerp(a.P0, a.P1, s);
                var d = b.P1 - b.P0;
                float t = d.LengthSquared() > 0 ? Math.Clamp(N.Vector3.Dot(p - b.P0, d) / d.LengthSquared(), 0, 1) : 0, l = N.Vector3.Distance(p, b.P0 + d * t);
                if (l < best) { best = l; at = s; }
            }
            float w = (highS - lowS) / 20;
            (lowS, highS) = (Math.Max(0, at - w), Math.Min(1, at + w));
        }
        return best;
    }

    static SweptCapsule Moved(in SweptCapsule c, N.Vector3 by) => new(c.P0 + by, c.P1 + by, c.Radius);

    [Test]
    public static void OverlappingCapsulesArePushedApart()
    {
        var random = new Random(6);
        float R(float s) => (random.NextSingle() * 2 - 1) * s;
        int touching = 0, apart = 0;
        for (int i = 0; i < 3000; i++)
        {
            // Upright ones at different heights (a crowd on a slope), leaning ones, and balls.
            var a = i % 3 == 0 ? new SweptCapsule(new(R(1), R(1), R(1)), new(R(1), R(1), R(1)), .3f) : SweptCapsule.Upright(new(R(.8f), R(1.5f), R(.8f)), i % 7 == 0 ? .8f : 1.8f, .4f);
            var b = i % 3 == 0 ? new SweptCapsule(new(R(1), R(1), R(1)), new(R(1), R(1), R(1)), .3f) : SweptCapsule.Upright(default, i % 5 == 0 ? .8f : 1.4f, .4f);
            float reach = a.Radius + b.Radius, was = Apart(a, b);
            var push = CapsuleSweep.Depenetrate(a, [b], 1);
            Check.That(float.IsFinite(push.Length()), $"{i}: the push is {push}");
            if (was > reach + 1e-3f) { Check.That(push == default, $"{i}: {was - reach} apart, yet pushed by {push}"); apart++; continue; }
            if (was < reach - 2e-3f)
            {
                touching++;
                Check.Near(push.Length(), reach - was, 3e-3f, $"{i}: pushed by the overlap");
                // (parallel ones, and any crossing at a point inside both, have more than one nearest point; the push then may leave some)
                if (was > .05f) Check.That(Apart(Moved(a, push), b) > was + (reach - was) * .5f, $"{i}: the push does not part them");
            }
        }
        Check.That(touching > 500 && apart > 300, $"both are met ({touching}, {apart})");
        // The same place: up.
        var same = SweptCapsule.Upright(default, 1.8f, .4f);
        Check.That(CapsuleSweep.Depenetrate(same, [same], 1).Y > .7f, "from the same place it goes up");
    }

    [Test]
    public static void ASweptCapsuleStopsAtWhatItMeets()
    {
        var random = new Random(7);
        int hits = 0;
        for (int i = 0; i < 1500; i++)
        {
            var other = SweptCapsule.Upright(new(0, random.NextSingle() - .5f, 0), 1.8f, .4f);
            float angle = random.NextSingle() * MathF.Tau;
            var mover = SweptCapsule.Upright(new N.Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * (.9f + random.NextSingle()), 1.8f, .4f);
            float to = angle + MathF.PI + (random.NextSingle() - .5f) * 2;
            var velocity = new N.Vector3(MathF.Cos(to), 0, MathF.Sin(to)) * random.NextSingle();
            var moved = CapsuleSweep.Move(mover, velocity, [other]);
            Check.That(moved.Length() <= velocity.Length() + 2e-3f, "it goes no further than asked");
            float free = 1;
            for (int s = 1; s <= 200; s++) if (Apart(Moved(mover, velocity * (s / 200f)), other) < .8f - 1e-3f) { free = (s - 1) / 200f; break; }
            if (free == 1) { if (Apart(Moved(mover, velocity), other) > .81f) Check.That((moved - velocity).Length() < 3e-3f, $"{i}: nothing is in the way, yet {velocity} becomes {moved}"); continue; }
            hits++;
            Check.That(Apart(Moved(mover, moved), other) > .8f - 2e-3f, $"{i}: it ends {Apart(Moved(mover, moved), other)} from the other's line");
        }
        Check.That(hits > 200, $"{hits} meet");
        Check.That(CapsuleSweep.Move(SweptCapsule.Upright(default, 1.8f, .4f), new(1, 0, 2), []) == new N.Vector3(1, 0, 2), "with nothing about it moves as asked");
    }
}
