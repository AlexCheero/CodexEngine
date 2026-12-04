using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CodexECS;

namespace CodexEngine.Tests;

/// <summary>
/// The integer kernels of <see cref="ChunkMath"/>: the vector path gives the scalar path's bits, both give the exact
/// answer (worked out in 128 bits) inside <see cref="ChunkMath.CoordinateLimit"/>, and the struct (AoS) forms give the
/// SoA forms' bits.
/// </summary>
static class ChunkMathTests
{
    const int Seeds = 3000;
    const int Limit = ChunkMath.CoordinateLimit - 1;

    struct Body
    {
        public int Facing;
        public int X, Y, Z;
        public short Kind;
        public int Radius;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Packed
    {
        public byte Tag;
        public int X, Y, Z;
        public byte Flags;
        public int Radius;
        public byte Tail;
    }

    sealed class Case
    {
        public readonly int[] Xs = new int[64], Ys = new int[64], Zs = new int[64], Rs = new int[64];
        public readonly Body[] Bodies = new Body[64];
        public readonly Packed[] Packs = new Packed[64];
        public int N, Cx, Cy, Cz, Radius;
        public long R2;
    }

    /// <summary>A random page: 1..64 items, coordinates from small to the documented limits, the range sometimes exactly
    /// one item's squared distance (the inclusive edge).</summary>
    static void Fill(Case c, Random rng, bool fullRange)
    {
        c.N = rng.Next(1, 65);
        int mode = rng.Next(4);
        int Coord()
        {
            if (fullRange) return rng.Next(int.MinValue, int.MaxValue);
            return mode switch
            {
                0 => rng.Next(-1000, 1001),
                1 => rng.Next(-Limit, Limit + 1),
                2 => rng.Next(2) == 0 ? Limit - rng.Next(4) : -Limit + rng.Next(4),
                _ => rng.Next(-100_000, 100_001),
            };
        }
        c.Cx = Coord(); c.Cy = Coord(); c.Cz = Coord();
        c.Radius = fullRange ? rng.Next(int.MinValue, int.MaxValue) : (mode == 2 ? Limit - rng.Next(4) : rng.Next(0, mode == 0 ? 500 : Limit + 1));
        for (int i = 0; i < 64; i++)
        {
            bool near = rng.Next(3) == 0 && !fullRange;
            c.Xs[i] = near ? Clamp((long)c.Cx + rng.Next(-300, 301)) : Coord();
            c.Ys[i] = near ? Clamp((long)c.Cy + rng.Next(-300, 301)) : Coord();
            c.Zs[i] = near ? Clamp((long)c.Cz + rng.Next(-300, 301)) : Coord();
            c.Rs[i] = fullRange ? rng.Next(int.MinValue, int.MaxValue) : (mode == 2 ? Limit - rng.Next(4) : rng.Next(0, mode == 0 ? 500 : Limit + 1));
            c.Bodies[i] = new Body { Facing = rng.Next(), X = c.Xs[i], Y = c.Ys[i], Z = c.Zs[i], Kind = (short)rng.Next(), Radius = c.Rs[i] };
            c.Packs[i] = new Packed { Tag = (byte)rng.Next(), X = c.Xs[i], Y = c.Ys[i], Z = c.Zs[i], Flags = (byte)rng.Next(), Radius = c.Rs[i], Tail = 7 };
        }
        int pick = rng.Next(c.N);
        long dx = (long)c.Xs[pick] - c.Cx, dy = (long)c.Ys[pick] - c.Cy;
        c.R2 = rng.Next(6) switch
        {
            0 => fullRange ? (long)rng.NextInt64() : dx * dx + dy * dy,
            1 => fullRange ? (long)rng.NextInt64() : dx * dx + dy * dy - 1,
            2 => -rng.NextInt64(1, long.MaxValue),
            3 => 0,
            4 => rng.NextInt64(0, 1_000_000),
            _ => rng.NextInt64(0, long.MaxValue),
        };
    }

    static int Clamp(long v) => (int)Math.Clamp(v, -Limit, Limit);

    static ulong Exact2(Case c)
    {
        ulong bits = 0;
        for (int i = 0; i < c.N; i++)
        {
            Int128 dx = (Int128)c.Xs[i] - c.Cx, dy = (Int128)c.Ys[i] - c.Cy;
            if (dx * dx + dy * dy <= c.R2) bits |= 1UL << i;
        }
        return bits;
    }

    static ulong Exact3(Case c)
    {
        ulong bits = 0;
        for (int i = 0; i < c.N; i++)
        {
            Int128 dx = (Int128)c.Xs[i] - c.Cx, dy = (Int128)c.Ys[i] - c.Cy, dz = (Int128)c.Zs[i] - c.Cz;
            if (dx * dx + dy * dy + dz * dz <= c.R2) bits |= 1UL << i;
        }
        return bits;
    }

    static ulong ExactOverlap(Case c)
    {
        ulong bits = 0;
        for (int i = 0; i < c.N; i++)
        {
            Int128 dx = (Int128)c.Xs[i] - c.Cx, dy = (Int128)c.Ys[i] - c.Cy, s = (Int128)c.Rs[i] + c.Radius;
            if (dx * dx + dy * dy <= s * s) bits |= 1UL << i;
        }
        return bits;
    }

    /// <summary>All six kernels on one page, with the vector path (where AVX2 is) or the scalar one.</summary>
    static void Run(Case c, bool scalar, Span<ulong> o)
    {
        ChunkMath.ForceScalar = scalar;
        try
        {
            int n = c.N;
            o[0] = ChunkMath.Within(c.Xs.AsSpan(0, n), c.Ys, c.Cx, c.Cy, c.R2);
            o[1] = ChunkMath.Within(c.Xs.AsSpan(0, n), c.Ys, c.Zs, c.Cx, c.Cy, c.Cz, c.R2);
            o[2] = ChunkMath.Overlapping(c.Xs.AsSpan(0, n), c.Ys, c.Rs, c.Cx, c.Cy, c.Radius);
            var bodies = new ReadOnlySpan<Body>(c.Bodies, 0, n);
            int bx = (int)Marshal.OffsetOf<Body>(nameof(Body.X)), br = (int)Marshal.OffsetOf<Body>(nameof(Body.Radius));
            o[3] = ChunkMath.WithinXY(bodies, bx, c.Cx, c.Cy, c.R2);
            o[4] = ChunkMath.WithinXYZ(bodies, bx, c.Cx, c.Cy, c.Cz, c.R2);
            o[5] = ChunkMath.OverlappingXY(bodies, bx, br, c.Cx, c.Cy, c.Radius);
            var packs = new ReadOnlySpan<Packed>(c.Packs, 0, n);
            o[6] = ChunkMath.WithinXY(packs, 1, c.Cx, c.Cy, c.R2);
            o[7] = ChunkMath.WithinXYZ(packs, 1, c.Cx, c.Cy, c.Cz, c.R2);
            o[8] = ChunkMath.OverlappingXY(packs, 1, 14, c.Cx, c.Cy, c.Radius);
        }
        finally
        {
            ChunkMath.ForceScalar = false;
        }
    }

    static void Compare(bool fullRange)
    {
        var c = new Case();
        Span<ulong> simd = stackalloc ulong[9], scalar = stackalloc ulong[9];
        for (int seed = 0; seed < Seeds; seed++)
        {
            Fill(c, new Random(seed * 7919 + (fullRange ? 1 : 0)), fullRange);
            Run(c, false, simd);
            Run(c, true, scalar);
            for (int k = 0; k < 9; k++)
                Check.That(simd[k] == scalar[k], $"seed {seed} kernel {k}: vector {simd[k]:X16} scalar {scalar[k]:X16}");
            // The struct forms read the same numbers as the SoA forms.
            Check.That(simd[3] == simd[0] && simd[6] == simd[0], $"seed {seed}: 2D AoS differs from SoA");
            Check.That(simd[4] == simd[1] && simd[7] == simd[1], $"seed {seed}: 3D AoS differs from SoA");
            Check.That(simd[5] == simd[2] && simd[8] == simd[2], $"seed {seed}: overlap AoS differs from SoA");
            if (fullRange) continue;
            Check.That(simd[0] == Exact2(c), $"seed {seed}: 2D not exact");
            Check.That(simd[1] == Exact3(c), $"seed {seed}: 3D not exact");
            Check.That(simd[2] == ExactOverlap(c), $"seed {seed}: overlap not exact");
        }
    }

    [Test]
    public static void IntegerKernelsVectorEqualsScalarAndExact() => Compare(false);

    /// <summary>Outside the documented range the answer is meaningless, but both paths still wrap the same way.</summary>
    [Test]
    public static void IntegerKernelsVectorEqualsScalarOnAnyInt() => Compare(true);

    [Test]
    public static void IntegerKernelsAtTheLimits()
    {
        Span<int> xs = stackalloc int[64], ys = stackalloc int[64], zs = stackalloc int[64], rs = stackalloc int[64];
        for (int pass = 0; pass < 2; pass++)
        {
            ChunkMath.ForceScalar = pass == 1;
            try
            {
                // Opposite corners: the largest distances the range allows, 2D sum just under 2^63, 3D past it.
                xs.Fill(Limit); ys.Fill(Limit); zs.Fill(Limit); rs.Fill(Limit);
                long d = 2L * Limit;
                long d2 = d * d * 2;
                ulong all = ulong.MaxValue;
                Check.That(ChunkMath.Within(xs, ys, -Limit, -Limit, d2) == all, "2D corner at r2 = d2");
                Check.That(ChunkMath.Within(xs, ys, -Limit, -Limit, d2 - 1) == 0, "2D corner at r2 = d2 - 1");
                Check.That(ChunkMath.Within(xs, ys, zs, -Limit, -Limit, -Limit, long.MaxValue) == 0, "3D corner beyond long.MaxValue");
                Check.That(ChunkMath.Within(xs, ys, zs, -Limit, -Limit, Limit, d2) == all, "3D two axes at r2 = d2");
                Check.That(ChunkMath.Within(xs, ys, zs, -Limit, -Limit, Limit, d2 - 1) == 0, "3D two axes at r2 = d2 - 1");
                // Two discs of the largest radius: the sum of radii is 2^31 - 2, still an int.
                long s = 2L * Limit;
                xs.Fill(0); ys.Fill(0);
                Check.That(ChunkMath.Overlapping(xs, ys, rs, Clamp(s / 2), 0, Limit) == all, "overlap well inside");
                xs[5] = Limit; ys[5] = Limit;
                Check.That(ChunkMath.Overlapping(xs, ys, rs, -Limit, -Limit, Limit) == (1UL << 5 ^ all), "overlap at the corner");
                Check.That(ChunkMath.Within(xs.Slice(0, 0), ys, 0, 0, 0) == 0, "empty");
                Check.That(ChunkMath.Within(xs, ys, 0, 0, -1) == 0, "negative range");
            }
            finally
            {
                ChunkMath.ForceScalar = false;
            }
        }
    }

    [Test]
    public static void IntegerKernelsAllocateNothing()
    {
        var c = new Case();
        Fill(c, new Random(5), false);
        c.N = 64;
        Span<ulong> o = stackalloc ulong[9];
        Run(c, false, o);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < 1000; k++)
            Run(c, (k & 1) == 0, o);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(allocated == 0, $"{allocated} bytes allocated");
    }

    [Test]
    public static void IntegerKernelsRejectBadArguments()
    {
        var big = new int[65];
        var bodies = new Body[4];
        Check.That(Throws(() => ChunkMath.Within(big, big, 0, 0, 1)), "65 items");
        Check.That(Throws(() => ChunkMath.Within(new int[8], new int[7], 0, 0, 1)), "short ys");
        Check.That(Throws(() => ChunkMath.WithinXY<Body>(bodies, Unsafe.SizeOf<Body>() - 4, 0, 0, 1)), "X and Y past the struct");
        Check.That(Throws(() => ChunkMath.WithinXYZ<Body>(bodies, -1, 0, 0, 0, 1)), "negative offset");
        Check.That(Throws(() => ChunkMath.OverlappingXY<Body>(bodies, 4, Unsafe.SizeOf<Body>(), 0, 0, 1)), "radius past the struct");
    }

    static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (ArgumentOutOfRangeException) { return true; }
    }
}
