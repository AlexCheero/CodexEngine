using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#if NET7_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
#endif

[assembly: InternalsVisibleTo("CodexEngine.Tests")]

namespace CodexECS
{
    // Integer range kernels for deterministic (lockstep) simulations whose positions are integers (centimetres, cells).
    //
    // Exact math: dx = x - cx in int (32-bit, wrapping), squares and sums in 64 bits, compared with a long. With every
    // coordinate (the items' and the centre's) and every radius inside (-2^30, 2^30) nothing overflows: |dx| < 2^31,
    // dx^2 < 2^62, a 2D sum < 2^63 (signed), a 3D sum < 3 * 2^62 (compared unsigned). Outside that range the vector
    // and scalar paths still give the same bits (both wrap the same way), but the answer is meaningless.
    //
    // The SoA vector path takes eight items at a time: dx, dy (dz) in Vector256<int>, the even lanes squared by vpmuldq
    // (signed 32 x 32 -> 64), the odd lanes shifted down and squared the same way, compared with the range in 64-bit
    // lanes, and the two halves blended back into item order for one movemask.
    public static partial class ChunkMath
    {
        /// <summary>
        /// Bound of the integer kernels: every value given to them (item and centre coordinates,
        /// radii) must lie strictly between <c>-CoordinateLimit</c> and <c>CoordinateLimit</c> (2^30; ±10 737 km in
        /// centimetres). Inside it the squared distances are exact.
        /// </summary>
        public const int CoordinateLimit = 1 << 30;

        /// <summary>Tests only: run the scalar code even where AVX2 is, to compare the two paths.</summary>
        internal static bool ForceScalar;

        /// <summary>
        /// Bit i set where (xs[i], ys[i]) lies within range of (<paramref name="cx"/>, <paramref name="cy"/>):
        /// <c>dx*dx + dy*dy &lt;= rangeSquared</c>, exact in 64 bits (see <see cref="CoordinateLimit"/>). Counts
        /// <c>xs.Length</c> items, at most 64; <paramref name="ys"/> is at least as long. A negative
        /// <paramref name="rangeSquared"/> selects nothing.
        /// </summary>
        public static ulong Within(ReadOnlySpan<int> xs, ReadOnlySpan<int> ys, int cx, int cy, long rangeSquared)
        {
            int n = xs.Length;
            if (n > 64 || ys.Length < n)
                throw new ArgumentOutOfRangeException(nameof(xs));
            int i = 0;
            ulong within = 0;
#if NET7_0_OR_GREATER
            if (Avx2.IsSupported && !ForceScalar && n >= 8)
            {
                ref int x0 = ref MemoryMarshal.GetReference(xs);
                ref int y0 = ref MemoryMarshal.GetReference(ys);
                var vcx = Vector256.Create(cx);
                var vcy = Vector256.Create(cy);
                var r = Vector256.Create(rangeSquared);
                for (; i + 8 <= n; i += 8)
                {
                    var dx = Avx2.Subtract(Vector256.LoadUnsafe(ref x0, (nuint)i), vcx);
                    var dy = Avx2.Subtract(Vector256.LoadUnsafe(ref y0, (nuint)i), vcy);
                    within |= (ulong)(~Far2(dx, dy, r, r) & 0xFF) << i;
                }
            }
#endif
            for (; i < n; i++)
                if (Distance2(xs[i] - cx, ys[i] - cy) <= rangeSquared)
                    within |= 1UL << i;
            return within;
        }

        /// <summary>
        /// Bit i set where (xs[i], ys[i], zs[i]) lies within range of (<paramref name="cx"/>, <paramref name="cy"/>,
        /// <paramref name="cz"/>): <c>dx*dx + dy*dy + dz*dz &lt;= rangeSquared</c>, exact in 64 bits (see
        /// <see cref="CoordinateLimit"/>). Counts <c>xs.Length</c> items, at most 64; <paramref name="ys"/> and
        /// <paramref name="zs"/> are at least as long. A negative <paramref name="rangeSquared"/> selects nothing.
        /// </summary>
        public static ulong Within(ReadOnlySpan<int> xs, ReadOnlySpan<int> ys, ReadOnlySpan<int> zs, int cx, int cy, int cz, long rangeSquared)
        {
            int n = xs.Length;
            if (n > 64 || ys.Length < n || zs.Length < n)
                throw new ArgumentOutOfRangeException(nameof(xs));
            if (rangeSquared < 0)
                return 0;
            int i = 0;
            ulong within = 0;
#if NET7_0_OR_GREATER
            if (Avx2.IsSupported && !ForceScalar && n >= 8)
            {
                ref int x0 = ref MemoryMarshal.GetReference(xs);
                ref int y0 = ref MemoryMarshal.GetReference(ys);
                ref int z0 = ref MemoryMarshal.GetReference(zs);
                var vcx = Vector256.Create(cx);
                var vcy = Vector256.Create(cy);
                var vcz = Vector256.Create(cz);
                var r = Vector256.Create(rangeSquared ^ long.MinValue);
                for (; i + 8 <= n; i += 8)
                {
                    var dx = Avx2.Subtract(Vector256.LoadUnsafe(ref x0, (nuint)i), vcx);
                    var dy = Avx2.Subtract(Vector256.LoadUnsafe(ref y0, (nuint)i), vcy);
                    var dz = Avx2.Subtract(Vector256.LoadUnsafe(ref z0, (nuint)i), vcz);
                    within |= (ulong)(~Far3(dx, dy, dz, r) & 0xFF) << i;
                }
            }
#endif
            for (; i < n; i++)
                if (Distance3(xs[i] - cx, ys[i] - cy, zs[i] - cz) <= (ulong)rangeSquared)
                    within |= 1UL << i;
            return within;
        }

        /// <summary>
        /// <see cref="Within(ReadOnlySpan{int}, ReadOnlySpan{int}, int, int, long)"/> over a span of structs (a page
        /// from <c>pool.Page(chunk)</c>, read in place): X and Y are two consecutive <c>int</c> fields, X at
        /// <paramref name="byteOffsetOfX"/> bytes into <typeparamref name="T"/> (<c>Marshal.OffsetOf</c> or a known
        /// sequential layout). Same bits as the SoA form.
        /// </summary>
        public static ulong WithinXY<T>(ReadOnlySpan<T> items, int byteOffsetOfX, int cx, int cy, long rangeSquared) where T : unmanaged
        {
            int n = items.Length;
            int stride = Unsafe.SizeOf<T>();
            CheckLayout(n, byteOffsetOfX, 8, stride);
            ref byte b = ref Unsafe.Add(ref Unsafe.As<T, byte>(ref MemoryMarshal.GetReference(items)), byteOffsetOfX);
            int i = 0;
            ulong within = 0;
#if NET7_0_OR_GREATER
            if (Avx2.IsSupported && !ForceScalar)
            {
                var cxy = PairOf(cx, cy);
                var r = Vector256.Create(rangeSquared);
                for (; i + 4 <= n; i += 4)
                {
                    var dxy = Avx2.Subtract(Pairs(ref b, i, stride), cxy);
                    within |= (ulong)(~Far4(dxy, r) & 0xF) << i;
                }
            }
#endif
            for (; i < n; i++)
            {
                ref byte f = ref Unsafe.Add(ref b, (nint)i * stride);
                if (Distance2(Unsafe.ReadUnaligned<int>(ref f) - cx, Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref f, 4)) - cy) <= rangeSquared)
                    within |= 1UL << i;
            }
            return within;
        }

        /// <summary>
        /// <see cref="Within(ReadOnlySpan{int}, ReadOnlySpan{int}, ReadOnlySpan{int}, int, int, int, long)"/> over a
        /// span of structs: X, Y and Z are three consecutive <c>int</c> fields, X at <paramref name="byteOffsetOfX"/>
        /// bytes into <typeparamref name="T"/>. Same bits as the SoA form.
        /// </summary>
        public static ulong WithinXYZ<T>(ReadOnlySpan<T> items, int byteOffsetOfX, int cx, int cy, int cz, long rangeSquared) where T : unmanaged
        {
            int n = items.Length;
            int stride = Unsafe.SizeOf<T>();
            CheckLayout(n, byteOffsetOfX, 12, stride);
            if (rangeSquared < 0)
                return 0;
            ref byte b = ref Unsafe.Add(ref Unsafe.As<T, byte>(ref MemoryMarshal.GetReference(items)), byteOffsetOfX);
            int i = 0;
            ulong within = 0;
#if NET7_0_OR_GREATER
            if (Avx2.IsSupported && !ForceScalar)
            {
                var cxy = PairOf(cx, cy);
                var vcz = Vector128.Create(cz);
                var r = Vector256.Create(rangeSquared ^ long.MinValue);
                var sign = Vector256.Create(long.MinValue);
                ref byte z0 = ref Unsafe.Add(ref b, 8);
                for (; i + 4 <= n; i += 4)
                {
                    var dxy = Avx2.Subtract(Pairs(ref b, i, stride), cxy);
                    var dz = Avx2.ConvertToVector256Int64(Sse2.Subtract(Ints(ref z0, i, stride), vcz)).AsInt32();
                    var sum = Avx2.Add(Avx2.Add(Avx2.Multiply(dxy, dxy), Avx2.Multiply(Odd(dxy), Odd(dxy))), Avx2.Multiply(dz, dz));
                    uint far = Avx2.CompareGreaterThan(Avx2.Xor(sum, sign), r).ExtractMostSignificantBits();
                    within |= (ulong)(~far & 0xF) << i;
                }
            }
#endif
            for (; i < n; i++)
            {
                ref byte f = ref Unsafe.Add(ref b, (nint)i * stride);
                ulong d = Distance3(Unsafe.ReadUnaligned<int>(ref f) - cx, Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref f, 4)) - cy,
                    Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref f, 8)) - cz);
                if (d <= (ulong)rangeSquared)
                    within |= 1UL << i;
            }
            return within;
        }

        /// <summary>
        /// Disc overlap for crowd candidate tests: bit i set where the disc at (xs[i], ys[i]) with radius radii[i]
        /// touches or overlaps the disc at (<paramref name="cx"/>, <paramref name="cy"/>) with
        /// <paramref name="radius"/>: <c>dx*dx + dy*dy &lt;= (radii[i] + radius)^2</c>, exact in 64 bits. Radii are
        /// non-negative and below <see cref="CoordinateLimit"/>. Counts <c>xs.Length</c> items, at most 64. With one
        /// radius for every item use <see cref="Within(ReadOnlySpan{int}, ReadOnlySpan{int}, int, int, long)"/> with
        /// <c>rangeSquared = (long)(r + radius) * (r + radius)</c>.
        /// </summary>
        public static ulong Overlapping(ReadOnlySpan<int> xs, ReadOnlySpan<int> ys, ReadOnlySpan<int> radii, int cx, int cy, int radius)
        {
            int n = xs.Length;
            if (n > 64 || ys.Length < n || radii.Length < n)
                throw new ArgumentOutOfRangeException(nameof(xs));
            int i = 0;
            ulong within = 0;
#if NET7_0_OR_GREATER
            if (Avx2.IsSupported && !ForceScalar && n >= 8)
            {
                ref int x0 = ref MemoryMarshal.GetReference(xs);
                ref int y0 = ref MemoryMarshal.GetReference(ys);
                ref int r0 = ref MemoryMarshal.GetReference(radii);
                var vcx = Vector256.Create(cx);
                var vcy = Vector256.Create(cy);
                var vr = Vector256.Create(radius);
                for (; i + 8 <= n; i += 8)
                {
                    var dx = Avx2.Subtract(Vector256.LoadUnsafe(ref x0, (nuint)i), vcx);
                    var dy = Avx2.Subtract(Vector256.LoadUnsafe(ref y0, (nuint)i), vcy);
                    var s = Avx2.Add(Vector256.LoadUnsafe(ref r0, (nuint)i), vr);
                    var so = Avx2.ShiftRightLogical(s.AsInt64(), 32).AsInt32();
                    within |= (ulong)(~Far2(dx, dy, Avx2.Multiply(s, s), Avx2.Multiply(so, so)) & 0xFF) << i;
                }
            }
#endif
            for (; i < n; i++)
            {
                long s = radii[i] + radius;
                if (Distance2(xs[i] - cx, ys[i] - cy) <= s * s)
                    within |= 1UL << i;
            }
            return within;
        }

        /// <summary>
        /// <see cref="Overlapping(ReadOnlySpan{int}, ReadOnlySpan{int}, ReadOnlySpan{int}, int, int, int)"/> over a
        /// span of structs: X and Y are two consecutive <c>int</c> fields at <paramref name="byteOffsetOfX"/>, the
        /// item's radius an <c>int</c> field at <paramref name="byteOffsetOfRadius"/>. Same bits as the SoA form.
        /// </summary>
        public static ulong OverlappingXY<T>(ReadOnlySpan<T> items, int byteOffsetOfX, int byteOffsetOfRadius, int cx, int cy, int radius) where T : unmanaged
        {
            int n = items.Length;
            int stride = Unsafe.SizeOf<T>();
            CheckLayout(n, byteOffsetOfX, 8, stride);
            CheckLayout(n, byteOffsetOfRadius, 4, stride);
            ref byte start = ref Unsafe.As<T, byte>(ref MemoryMarshal.GetReference(items));
            ref byte b = ref Unsafe.Add(ref start, byteOffsetOfX);
            ref byte rb = ref Unsafe.Add(ref start, byteOffsetOfRadius);
            int i = 0;
            ulong within = 0;
#if NET7_0_OR_GREATER
            if (Avx2.IsSupported && !ForceScalar)
            {
                var cxy = PairOf(cx, cy);
                var vr = Vector128.Create(radius);
                for (; i + 4 <= n; i += 4)
                {
                    var dxy = Avx2.Subtract(Pairs(ref b, i, stride), cxy);
                    var s = Avx2.ConvertToVector256Int64(Sse2.Add(Ints(ref rb, i, stride), vr)).AsInt32();
                    within |= (ulong)(~Far4(dxy, Avx2.Multiply(s, s)) & 0xF) << i;
                }
            }
#endif
            for (; i < n; i++)
            {
                nint row = (nint)i * stride;
                ref byte f = ref Unsafe.Add(ref b, row);
                long s = Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref rb, row)) + radius;
                if (Distance2(Unsafe.ReadUnaligned<int>(ref f) - cx, Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref f, 4)) - cy) <= s * s)
                    within |= 1UL << i;
            }
            return within;
        }

        // The scalar definitions: dx, dy, dz are the int differences (wrapping like the vector lanes), squared in 64 bits.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static long Distance2(long dx, long dy) => dx * dx + dy * dy;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong Distance3(long dx, long dy, long dz) => (ulong)(dx * dx) + (ulong)(dy * dy) + (ulong)(dz * dz);

        private static void CheckLayout(int count, int byteOffset, int fieldBytes, int size)
        {
            if (count > 64)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (byteOffset < 0 || byteOffset > size - fieldBytes)
                throw new ArgumentOutOfRangeException(nameof(byteOffset));
        }

#if NET7_0_OR_GREATER
        // Struct forms: four items a step, each item's X and Y read as one 64-bit pair (X in the low half), so a lane of
        // the Vector256<long> is one item and four bits come out in item order.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<int> PairOf(int x, int y) => Vector256.Create(x, y, x, y, x, y, x, y);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<int> Pairs(ref byte b, int i, int stride)
        {
            ref byte f = ref Unsafe.Add(ref b, (nint)i * stride);
            return Vector256.Create(Unsafe.ReadUnaligned<long>(ref f), Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref f, stride)),
                Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref f, 2 * (nint)stride)), Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref f, 3 * (nint)stride))).AsInt32();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<int> Ints(ref byte b, int i, int stride)
        {
            ref byte f = ref Unsafe.Add(ref b, (nint)i * stride);
            return Vector128.Create(Unsafe.ReadUnaligned<int>(ref f), Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref f, stride)),
                Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref f, 2 * (nint)stride)), Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref f, 3 * (nint)stride)));
        }

        /// <summary>The high int of each 64-bit lane moved to the low one (where vpmuldq reads).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<int> Odd(Vector256<int> v) => Avx2.ShiftRightLogical(v.AsInt64(), 32).AsInt32();

        /// <summary>Four items as (dx, dy) pairs: one bit per item where dx^2 + dy^2 &gt; the range (signed 64-bit).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Far4(Vector256<int> dxy, Vector256<long> range)
        {
            var sum = Avx2.Add(Avx2.Multiply(dxy, dxy), Avx2.Multiply(Odd(dxy), Odd(dxy)));
            return Avx2.CompareGreaterThan(sum, range).ExtractMostSignificantBits();
        }


        /// <summary>Per item (eight lanes, in order) one bit set where dx^2 + dy^2 &gt; the range: signed 64-bit sums.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Far2(Vector256<int> dx, Vector256<int> dy, Vector256<long> rangeEven, Vector256<long> rangeOdd)
        {
            var dxo = Avx2.ShiftRightLogical(dx.AsInt64(), 32).AsInt32();
            var dyo = Avx2.ShiftRightLogical(dy.AsInt64(), 32).AsInt32();
            var even = Avx2.CompareGreaterThan(Avx2.Add(Avx2.Multiply(dx, dx), Avx2.Multiply(dy, dy)), rangeEven);
            var odd = Avx2.CompareGreaterThan(Avx2.Add(Avx2.Multiply(dxo, dxo), Avx2.Multiply(dyo, dyo)), rangeOdd);
            return Avx2.Blend(even.AsInt32(), odd.AsInt32(), 0b1010_1010).ExtractMostSignificantBits();
        }

        /// <summary>As <see cref="Far2"/> for three axes, compared unsigned (the sum may pass 2^63): both sides have the
        /// sign bit flipped, <paramref name="rangeFlipped"/> already.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Far3(Vector256<int> dx, Vector256<int> dy, Vector256<int> dz, Vector256<long> rangeFlipped)
        {
            var sign = Vector256.Create(long.MinValue);
            var dxo = Avx2.ShiftRightLogical(dx.AsInt64(), 32).AsInt32();
            var dyo = Avx2.ShiftRightLogical(dy.AsInt64(), 32).AsInt32();
            var dzo = Avx2.ShiftRightLogical(dz.AsInt64(), 32).AsInt32();
            var e = Avx2.Add(Avx2.Add(Avx2.Multiply(dx, dx), Avx2.Multiply(dy, dy)), Avx2.Multiply(dz, dz));
            var o = Avx2.Add(Avx2.Add(Avx2.Multiply(dxo, dxo), Avx2.Multiply(dyo, dyo)), Avx2.Multiply(dzo, dzo));
            var even = Avx2.CompareGreaterThan(Avx2.Xor(e, sign), rangeFlipped);
            var odd = Avx2.CompareGreaterThan(Avx2.Xor(o, sign), rangeFlipped);
            return Avx2.Blend(even.AsInt32(), odd.AsInt32(), 0b1010_1010).ExtractMostSignificantBits();
        }
#endif
    }
}
