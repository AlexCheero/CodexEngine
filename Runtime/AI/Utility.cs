using System;
using System.Runtime.CompilerServices;

namespace CodexEngine.AI;

/// <summary>The shape of a <see cref="ResponseCurve"/>.</summary>
public enum CurveKind : byte
{
    /// <summary>y = M·(x − C) + B.</summary>
    Linear,
    /// <summary>y = M·(x − C)^K + B.</summary>
    Polynomial,
    /// <summary>An S rising from B to B + K, steepness M (10·M per unit), its middle at x = 0.5 + C.</summary>
    Logistic,
    /// <summary>The logistic's inverse: steep at both ends, flat in the middle; M scales it, B shifts it.</summary>
    Logit,
    /// <summary>B below C, M from C on.</summary>
    Step,
    /// <summary>B everywhere.</summary>
    Constant,
}

/// <summary>
/// A response curve of a utility AI: maps a consideration's input, normalized to 0..1 (<see cref="Utility.Normalize"/>),
/// to a score in 0..1. Unmanaged, so a curve can sit in a component or a table; allocation-free.
/// </summary>
public readonly struct ResponseCurve
{
    public readonly CurveKind Kind;
    public readonly float M, K, B, C;

    public ResponseCurve(CurveKind kind, float m = 1, float k = 1, float b = 0, float c = 0) { Kind = kind; M = m; K = k; B = b; C = c; }

    /// <summary>0 at 0, 1 at 1.</summary>
    public static ResponseCurve Rising => new(CurveKind.Linear, 1, 1, 0, 0);
    /// <summary>1 at 0, 0 at 1.</summary>
    public static ResponseCurve Falling => new(CurveKind.Linear, -1, 1, 1, 0);
    /// <summary>Slow at first, then fast (x^k).</summary>
    public static ResponseCurve Accelerating(float k = 2) => new(CurveKind.Polynomial, 1, k, 0, 0);
    /// <summary>Fast at first, then slow (1 − (1 − x)^k).</summary>
    public static ResponseCurve Saturating(float k = 2) => new(CurveKind.Polynomial, k % 2 == 0 ? -1 : 1, k, 1, 1);
    /// <summary>Near 0 below <paramref name="middle"/>, near 1 above it; <paramref name="steepness"/> 1 is a soft S.</summary>
    public static ResponseCurve Above(float middle, float steepness = 1) => new(CurveKind.Logistic, steepness, 1, 0, middle - .5f);
    /// <summary>Near 1 below <paramref name="middle"/>, near 0 above it.</summary>
    public static ResponseCurve Below(float middle, float steepness = 1) => new(CurveKind.Logistic, -steepness, 1, 0, middle - .5f);
    /// <summary>A floor: <paramref name="floor"/> at 0 rising to 1 at 1 (a consideration that tempers rather than vetoes).</summary>
    public static ResponseCurve Floor(float floor) => new(CurveKind.Linear, 1 - floor, 1, floor, 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Evaluate(float x)
    {
        x = Utility.Clamp01(x);
        float y;
        switch (Kind)
        {
            case CurveKind.Linear: y = M * (x - C) + B; break;
            case CurveKind.Polynomial: { float d = x - C; y = M * (d < 0 && K != MathF.Floor(K) ? -MathF.Pow(-d, K) : MathF.Pow(d, K)) + B; break; }
            case CurveKind.Logistic: y = K / (1 + MathF.Exp(-10 * M * (x - .5f - C))) + B; break;
            case CurveKind.Logit:
            {
                float d = Math.Clamp(x - C, 1e-4f, 1 - 1e-4f);
                y = M * MathF.Log(d / (1 - d)) / 5 + .5f + B;
                break;
            }
            case CurveKind.Step: y = x >= C ? M : B; break;
            default: y = B; break;
        }
        return float.IsNaN(y) ? 0 : Utility.Clamp01(y);
    }
}

/// <summary>Helpers shared by the utility AI's pieces.</summary>
public static class Utility
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Clamp01(float x) => x < 0 ? 0 : x > 1 ? 1 : x;

    /// <summary>A raw input mapped to 0..1 between <paramref name="min"/> and <paramref name="max"/> (either order).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Normalize(float value, float min, float max) => max == min ? (value >= max ? 1 : 0) : Clamp01((value - min) / (max - min));

    /// <summary>
    /// The make-up for multiplying several considerations (Dave Mark's compensation): a product of n scores each below 1
    /// falls the more there are, so an option judged on many things would lose to one judged on few. Each consideration's
    /// shortfall is given back in part: product + (1 − product)·(1 − 1/n)·product.
    /// </summary>
    public static float Compensate(float product, int considerations)
    {
        if (considerations <= 1 || product <= 0) return product;
        float makeUp = (1 - product) * (1 - 1f / considerations);
        return Clamp01(product + makeUp * product);
    }

    /// <summary>A deterministic number in [−1, 1) from a seed and a counter (an agent's id and its decision number): the
    /// "noise" that keeps agents of one kind from moving in step, the same on every machine and thread.</summary>
    public static float Noise(uint seed, uint counter)
    {
        uint h = seed * 0x9E3779B1u ^ counter * 0x85EBCA77u;
        h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
        return (h >> 8) / 8388608f - 1;
    }
}

/// <summary>
/// One option's score, built from its considerations: each <see cref="Add(float)"/> multiplies in a 0..1 score (a 0 vetoes
/// the option), <see cref="Value"/> is the compensated product times the option's weight. A struct on the stack:
/// <c>var s = new UtilityScore(.8f); s.Add(curve, input); s.Add(other); return s.Value;</c>
/// </summary>
public struct UtilityScore
{
    float product;
    int count;
    public readonly float Weight;

    public UtilityScore(float weight) { Weight = weight; product = 1; count = 0; }

    /// <summary>A consideration's score (clamped to 0..1).</summary>
    public void Add(float score) { product *= Utility.Clamp01(score); count++; }
    /// <summary>A consideration: an input (0..1) through a curve.</summary>
    public void Add(in ResponseCurve curve, float input) => Add(curve.Evaluate(input));
    /// <summary>A yes-or-no consideration: false vetoes the option.</summary>
    public void Require(bool condition) { if (!condition) product = 0; }

    public readonly bool Vetoed => product <= 0;
    public readonly float Value => Weight * Utility.Compensate(product, count);
}

/// <summary>
/// Chooses among scored options (an agent's tactics): the highest score wins; the option already under way is raised by
/// an <c>inertia</c> share so near-ties do not flip every decision. Options may name <c>needs</c> (facts, as bits, that
/// must hold for them to work) and <c>gives</c> (facts they bring about). When the winner's needs are not met, the
/// highest-scoring option that gives a missing fact is taken instead, at <c>enablerShare</c> of the winner's score when
/// that is more than its own: one level, a table, no search (reload to shoot, take cover to reload, advance to see).
/// Among enablers taken at the same share the one that scores higher itself is chosen; ties go to the lower index. Allocation-free.
/// </summary>
public static class UtilitySelector
{
    /// <param name="scores">Each option's score (0 or less: not possible).</param>
    /// <param name="needs">Each option's needed facts (may be empty: none).</param>
    /// <param name="gives">Each option's given facts (may be empty: none).</param>
    /// <param name="facts">The facts that hold now.</param>
    /// <param name="current">The option under way (-1: none).</param>
    /// <param name="inertia">The current option's raise (.1: 10%).</param>
    /// <param name="enablerShare">The winner's share an enabler is taken at (.9).</param>
    /// <param name="wanted">The option that scored highest, before its needs were looked at.</param>
    /// <returns>The option to carry out, -1 when none is possible.</returns>
    public static int Choose(ReadOnlySpan<float> scores, ReadOnlySpan<ulong> needs, ReadOnlySpan<ulong> gives, ulong facts, int current,
        float inertia, float enablerShare, out int wanted)
    {
        wanted = -1;
        float best = 0;
        for (int i = 0; i < scores.Length; i++)
        {
            float s = scores[i];
            if (s <= 0) continue;
            if (i == current) s *= 1 + inertia;
            if (s > best) { best = s; wanted = i; }
        }
        if (wanted < 0) return -1;
        ulong missing = needs.IsEmpty ? 0 : needs[wanted] & ~facts;
        if (missing == 0 || gives.IsEmpty) return wanted;
        // The wanted option cannot work yet: the best option that brings about something it lacks (and needs nothing missing itself).
        int enabler = -1; float enablerScore = 0, enablerOwn = 0;
        for (int i = 0; i < scores.Length; i++)
        {
            if (i == wanted || (gives[i] & missing) == 0) continue;
            if (!needs.IsEmpty && (needs[i] & ~facts) != 0) continue;
            float s = scores[i];
            if (s <= 0) continue;
            if (i == current) s *= 1 + inertia;
            float lifted = Math.Max(s, best * enablerShare);
            // (those lifted to the same score stand in the order of their own)
            if (enabler < 0 || lifted > enablerScore || lifted == enablerScore && s > enablerOwn) { enabler = i; enablerScore = lifted; enablerOwn = s; }
        }
        if (enabler >= 0) return enabler;
        // Nothing can bring it about: the best option whose needs are met.
        int fallback = -1; float fallbackScore = 0;
        for (int i = 0; i < scores.Length; i++)
        {
            float s = scores[i];
            if (s <= 0 || !needs.IsEmpty && (needs[i] & ~facts) != 0) continue;
            if (i == current) s *= 1 + inertia;
            if (s > fallbackScore) { fallbackScore = s; fallback = i; }
        }
        return fallback;
    }
}
