namespace CodexEngine.Runtime.Animation;

using System.Numerics;

/// <summary>How much of each of some samples makes up a point between them. The weights add up to 1.</summary>
public static class BlendWeights
{
    /// <summary>On a line, <paramref name="at"/> in rising order: the two neighbours of <paramref name="x"/>, or the end past them.</summary>
    public static void Line(ReadOnlySpan<float> at, float x, Span<float> weights)
    {
        weights.Clear();
        int i = 0;
        while (i < at.Length && at[i] <= x) i++;
        if (i == 0) { weights[0] = 1; return; }
        if (i == at.Length) { weights[^1] = 1; return; }
        float span = at[i] - at[i - 1], t = span > 0 ? (x - at[i - 1]) / span : 1;
        weights[i - 1] = 1 - t; weights[i] = t;
    }

    /// <summary>
    /// Anywhere on a plane (gradient bands, after Johansen): a sample's weight falls from 1 at itself to 0 at each of the
    /// others along the line to it. Smooth, needs no triangles, and holds at the edge outside.
    /// </summary>
    /// <param name="directional">Measured by angle and length about the origin and not by place.</param>
    public static void Plane(ReadOnlySpan<Vector2> at, Vector2 point, bool directional, Span<float> weights)
    {
        float sum = 0;
        for (int i = 0; i < at.Length; i++)
        {
            float least = 1;
            for (int j = 0; j < at.Length && least > 0; j++)
            {
                if (j == i) continue;
                Vector2 toPoint, toOther;
                if (!directional) { toPoint = point - at[i]; toOther = at[j] - at[i]; }
                else
                {
                    float a = at[i].Length(), b = at[j].Length(), p = point.Length(), mean = (a + b) * .5f;
                    if (mean < 1e-6f) continue;
                    // (standing still has no direction: from or to the middle only the length counts)
                    bool still = a < 1e-5f || b < 1e-5f;
                    toPoint = new((p - a) / mean, still || p < 1e-5f ? 0 : Angle(at[i], point) * AngleShare);
                    toOther = new((b - a) / mean, still ? 0 : Angle(at[i], at[j]) * AngleShare);
                }
                float length = toOther.LengthSquared();
                if (length < 1e-10f) continue;
                least = Math.Min(least, Math.Clamp(1 - Vector2.Dot(toPoint, toOther) / length, 0, 1));
            }
            weights[i] = least; sum += least;
        }
        if (sum <= 1e-6f) { Nearest(at, point, weights); return; }
        for (int i = 0; i < at.Length; i++) weights[i] /= sum;
    }
    /// <summary>A turn counts this much against a change of speed.</summary>
    const float AngleShare = 2;

    static float Angle(Vector2 a, Vector2 b) => MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b));

    static void Nearest(ReadOnlySpan<Vector2> at, Vector2 point, Span<float> weights)
    {
        int best = 0;
        for (int i = 1; i < at.Length; i++) if (Vector2.DistanceSquared(at[i], point) < Vector2.DistanceSquared(at[best], point)) best = i;
        weights.Clear(); weights[best] = 1;
    }
}
