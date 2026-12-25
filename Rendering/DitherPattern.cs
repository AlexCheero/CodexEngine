using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering;

/// <summary>Moves the pattern of DitheredFade.inc.slang, so that smoothing over time makes a smooth fade of its dots.</summary>
public static class DitherPattern
{
    // The places of the 4x4 pattern in the order that keeps the smoothed value of a faded pixel steadiest. A plain walk shows a half faded pixel
    // for four frames and hides it for four, which swings it by 40 % at a weight of .1; this one by 16 % at most.
    static ReadOnlySpan<byte> Order => [7, 0, 4, 5, 1, 6, 13, 2, 3, 14, 10, 11, 15, 8, 9, 12];

    /// <summary>What a frame gives the shader's <c>DitherShift</c>: all 16 places in 16 frames.</summary>
    /// <param name="frame">Counts up by one each frame.</param>
    public static Vector2 Shift(int frame) { int place = Order[frame & 15]; return new(place & 3, place >> 2); }
}
