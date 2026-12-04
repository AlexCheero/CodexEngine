using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#if NET7_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
#endif

namespace CodexECS
{
    /// <summary>
    /// Kernels over a chunk's page (FilterChunks.cs): 64 components in, 64 bits out. The answers are the same bits as the
    /// scalar code written beside each (element-wise IEEE operations in the same order, no fused multiply-add, no
    /// approximations), so a system may use them in the simulation; the vector path runs where AVX2 is, the scalar one
    /// elsewhere. The integer kernels (ChunkMath.Int.cs) are exact 64-bit range and disc tests for lockstep simulations
    /// whose positions are integers.
    /// </summary>
    public static partial class ChunkMath
    {
        /// <summary>
        /// Bit i set where points[i] lies within <paramref name="radius"/> of <paramref name="center"/>, exactly as
        /// <c>!(Vector3.Distance(points[i], center) &gt; radius)</c> (a NaN distance counts as within). At most 64 points.
        /// </summary>
        public static ulong Within(ReadOnlySpan<Vector3> points, Vector3 center, float radius)
        {
            if (points.Length > 64)
                throw new ArgumentOutOfRangeException(nameof(points));
            int i = 0;
            ulong within = 0;
#if NET7_0_OR_GREATER
            if (Avx2.IsSupported && !ForceScalar)
            {
                // Eight points are 24 floats: three vectors, deinterleaved by blends and one permute per axis.
                ref float f = ref Unsafe.As<Vector3, float>(ref MemoryMarshal.GetReference(points));
                var cx = Vector256.Create(center.X);
                var cy = Vector256.Create(center.Y);
                var cz = Vector256.Create(center.Z);
                var r = Vector256.Create(radius);
                for (; i + 8 <= points.Length; i += 8)
                {
                    nuint at = (nuint)(i * 3);
                    var a = Vector256.LoadUnsafe(ref f, at);
                    var b = Vector256.LoadUnsafe(ref f, at + 8);
                    var c = Vector256.LoadUnsafe(ref f, at + 16);
                    var x = Avx2.PermuteVar8x32(Avx.Blend(Avx.Blend(a, b, 0b1001_0010), c, 0b0010_0100), XOrder);
                    var y = Avx2.PermuteVar8x32(Avx.Blend(Avx.Blend(a, b, 0b0010_0100), c, 0b0100_1001), YOrder);
                    var z = Avx2.PermuteVar8x32(Avx.Blend(Avx.Blend(a, b, 0b0100_1001), c, 0b1001_0010), ZOrder);
                    var dx = x - cx;
                    var dy = y - cy;
                    var dz = z - cz;
                    var d = Vector256.Sqrt(dx * dx + dy * dy + dz * dz);
                    uint far = Vector256.GreaterThan(d, r).ExtractMostSignificantBits();
                    within |= (ulong)(~far & 0xFF) << i;
                }
            }
#endif
            for (; i < points.Length; i++)
                if (!(Vector3.Distance(points[i], center) > radius))
                    within |= 1UL << i;
            return within;
        }

#if NET7_0_OR_GREATER
        // After the blends lane k holds: x  x0 x3 x6 x1 x4 x7 x2 x5, y  y5 y0 y3 y6 y1 y4 y7 y2, z  z2 z5 z0 z3 z6 z1 z4 z7.
        private static readonly Vector256<int> XOrder = Vector256.Create(0, 3, 6, 1, 4, 7, 2, 5);
        private static readonly Vector256<int> YOrder = Vector256.Create(1, 4, 7, 2, 5, 0, 3, 6);
        private static readonly Vector256<int> ZOrder = Vector256.Create(2, 5, 0, 3, 6, 1, 4, 7);
#endif
    }
}
