using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CodexECS
{
    /// <summary>
    /// Range tests over one page of a component pool (<c>pool.Page(chunk)</c>, 64 slots) with the engine's integer kernels
    /// (<see cref="ChunkMath"/>): bit i set where slot <c>chunk.Base + i</c> is within range, already ANDed with the chunk's
    /// mask, so only slots the filter matches answer. Positions are whole numbers (a lockstep simulation's), exact in 64 bits for coordinates and
    /// radii inside ±<see cref="ChunkMath.CoordinateLimit"/>; vector and scalar paths give the same bits.
    /// </summary>
    public static class PageMath
    {
        /// <summary>Slots whose X, Y (two consecutive <c>int</c> fields, X at <paramref name="offsetOfX"/>) lie within <paramref name="range"/> of (cx, cy).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong WithinXY<T>(ReadOnlySpan<T> page, in FilterChunk chunk, int offsetOfX, int cx, int cy, int range) where T : unmanaged =>
            ChunkMath.WithinXY(page, offsetOfX, cx, cy, (long)range * range) & chunk.Mask;

        /// <summary>Slots whose disc (X, Y at <paramref name="offsetOfX"/>, radius at <paramref name="offsetOfRadius"/>) touches the disc at (cx, cy).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong OverlappingXY<T>(ReadOnlySpan<T> page, in FilterChunk chunk, int offsetOfX, int offsetOfRadius, int cx, int cy, int radius) where T : unmanaged =>
            ChunkMath.OverlappingXY(page, offsetOfX, offsetOfRadius, cx, cy, radius) & chunk.Mask;

        /// <summary>The byte offset of a field of a sequential struct (load time: keep it in a static readonly field).</summary>
        public static int OffsetOf<T>(string field) where T : unmanaged => (int)Marshal.OffsetOf<T>(field);
    }
}
