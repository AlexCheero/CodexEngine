using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

/// <summary>Curves: between their keys, past their ends, and the order of the keys.</summary>
static class FrameworkCurveTests
{
    static Curve Of(params (float At, float Value)[] keys)
    {
        var curve = new Curve();
        foreach (var (at, value) in keys) curve.Keys.Add(new CurveKey(at, value));
        return curve;
    }

    [Test]
    public static void BetweenKeysItIsAHermiteSpline()
    {
        var s = new MathSamples(81);
        for (int i = 0; i < 60; i++)
        {
            var curve = new Curve();
            float at = s.Number();
            var keys = new List<CurveKey>();
            for (int k = 0; k < 5; k++)
            {
                keys.Add(new CurveKey(at, s.Number(), s.Number(), s.Number()));
                curve.Keys.Add(keys[^1]);
                at += .2f + (s.Number(1) + 1);
            }
            foreach (var key in keys) Check.Near(curve.Evaluate(key.Position), key.Value, 1e-4f, "on a key it is the key's value");
            for (int k = 0; k < 4; k++)
                for (float t = .1f; t < 1; t += .2f)
                    Check.Near(curve.Evaluate(keys[k].Position + (keys[k + 1].Position - keys[k].Position) * t),
                        MathHelper.Hermite(keys[k].Value, keys[k].TangentOut, keys[k + 1].Value, keys[k + 1].TangentIn, t), 2e-3f, "between two");
        }
    }

    [Test]
    public static void NoKeyOneKeyAndIsConstant()
    {
        var curve = new Curve();
        Check.That(curve.Evaluate(3) == 0 && curve.IsConstant, "no key: 0");
        curve.Keys.Add(new CurveKey(1, 7));
        Check.That(curve.Evaluate(-5) == 7 && curve.Evaluate(9) == 7 && curve.IsConstant, "one key: its value");
        curve.Keys.Add(new CurveKey(2, 7));
        Check.That(!curve.IsConstant, "two keys");
    }

    [Test]
    public static void ConstantAndLinearEnds()
    {
        var curve = new Curve();
        curve.Keys.Add(new CurveKey(1, 10, 2, 3));
        curve.Keys.Add(new CurveKey(3, 20, 4, 5));
        Check.That(curve.PreLoop == CurveLoopType.Constant && curve.PostLoop == CurveLoopType.Constant, "constant unless told");
        Check.That(curve.Evaluate(-4) == 10 && curve.Evaluate(8) == 20, "constant");
        curve.PreLoop = curve.PostLoop = CurveLoopType.Linear;
        Check.Near(curve.Evaluate(-1), 10 - 2 * 2, 1e-4f, "before the first key, along the tangent into it");
        Check.Near(curve.Evaluate(5), 20 + 5 * 2, 1e-4f, "after the last key, along the tangent out of it");
    }

    [Test]
    public static void RepeatingEnds()
    {
        var curve = Of((1, 0), (2, 5), (4, 9));
        curve.ComputeTangents(CurveTangent.Smooth);
        foreach (int cycle in new[] { -3, -2, -1, 1, 2, 3 })
            for (float t = .25f; t < 3; t += .5f)
            {
                float at = 1 + t + cycle * 3, plain = curve.Evaluate(1 + t);
                curve.PreLoop = curve.PostLoop = CurveLoopType.Cycle;
                Check.Near(curve.Evaluate(at), plain, 1e-3f, $"cycle {cycle}");
                curve.PreLoop = curve.PostLoop = CurveLoopType.CycleOffset;
                Check.Near(curve.Evaluate(at), plain + cycle * 9, 1e-3f, $"cycle {cycle} raised by what it gains");
                curve.PreLoop = curve.PostLoop = CurveLoopType.Oscillate;
                Check.Near(curve.Evaluate(at), cycle % 2 == 0 ? plain : curve.Evaluate(1 + 3 - t), 1e-3f, $"cycle {cycle} there and back");
            }
    }

    [Test]
    public static void ARepeatedCurveHasNoHoles()
    {
        // The values are all near 100: wherever a position lands within the cycle, 0 is never one of them.
        foreach (var (from, to) in new[] { (.1f, .7f), (0f, .3f), (-1.3f, 2.9f), (.2f, 1.1f) })
        {
            var curve = Of((from, 100), ((from + to) / 2, 101), (to, 102));
            foreach (var loop in new[] { CurveLoopType.Cycle, CurveLoopType.Oscillate })
            {
                curve.PreLoop = curve.PostLoop = loop;
                for (int i = -20000; i < 20000; i++)
                {
                    float at = i * .0137f, got = curve.Evaluate(at);
                    Check.That(got is > 99 and < 103, $"{loop} of {from}..{to} at {at:R}: {got}");
                }
                for (int cycle = -400; cycle < 400; cycle++)
                {
                    float at = from + cycle * (to - from);
                    foreach (float near in new[] { MathF.BitDecrement(at), at, MathF.BitIncrement(at) })
                        Check.That(curve.Evaluate(near) is > 99 and < 103, $"{loop} of {from}..{to} at {near:R}: {curve.Evaluate(near)}");
                }
            }
        }
    }

    [Test]
    public static void AStepHoldsUntilTheNextKey()
    {
        var curve = new Curve();
        curve.Keys.Add(new CurveKey(0, 1, 0, 0, CurveContinuity.Step));
        curve.Keys.Add(new CurveKey(5, 2, 0, 0, CurveContinuity.Step));
        curve.Keys.Add(new CurveKey(9, 3));
        Check.That(curve.Evaluate(.5f) == 1 && curve.Evaluate(3) == 1 && curve.Evaluate(4.9f) == 1, "the first value holds up to the second key, however long that is");
        Check.That(curve.Evaluate(5) == 2 && curve.Evaluate(8) == 2 && curve.Evaluate(9) == 3, "and changes on the key");
    }

    [Test]
    public static void TangentsFromTheKeysAround()
    {
        var curve = Of((0, 1), (1, 3), (4, 9));
        curve.ComputeTangents(CurveTangent.Linear);
        Check.That(curve.Keys[1].TangentIn == 2 && curve.Keys[1].TangentOut == 6, "linear");
        Check.Near(curve.Evaluate(2.5f), 6, 1e-4f, "a linear stretch is straight");
        curve.ComputeTangents(CurveTangent.Smooth);
        Check.Near(curve.Keys[1].TangentIn, 8 * .25f, 1e-5f, "smooth in: the whole slope by this stretch's share");
        Check.Near(curve.Keys[1].TangentOut, 8 * .75f, 1e-5f, "smooth out");
        curve.ComputeTangents(CurveTangent.Flat, CurveTangent.Linear);
        Check.That(curve.Keys[1].TangentIn == 0 && curve.Keys[1].TangentOut == 6, "each side its own");
        curve.ComputeTangent(1, CurveTangent.Flat);
        Check.That(curve.Keys[1].TangentOut == 0 && curve.Keys[0].TangentOut == 2, "one key alone");
        var alone = Of((1, 1));
        alone.ComputeTangents(CurveTangent.Smooth);
        Check.That(alone.Keys[0].TangentIn == 0 && alone.Keys[0].TangentOut == 0, "a lone key is flat");
        foreach (int bad in new[] { -1, 3 })
        {
            bool refused = false;
            try { curve.ComputeTangent(bad, CurveTangent.Flat); } catch (ArgumentOutOfRangeException) { refused = true; }
            Check.That(refused, $"there is no key {bad}");
        }
    }

    [Test]
    public static void KeysStayInOrder()
    {
        var s = new MathSamples(82);
        var keys = new CurveKeyCollection();
        for (int i = 0; i < 100; i++) keys.Add(new CurveKey(s.Number(), i));
        for (int i = 1; i < 100; i++) Check.That(keys[i - 1].Position <= keys[i].Position, "sorted");
        var key = keys[10];
        Check.That(keys.Contains(key) && keys.IndexOf(key) == 10 && keys.Count == 100 && !keys.IsReadOnly, "found");
        Check.That(keys.Remove(key) && !keys.Contains(key) && !keys.Remove(key) && keys.Count == 99, "removed");
        keys.RemoveAt(0);
        var copy = new CurveKey[100];
        keys.CopyTo(copy, 2);
        Check.That(copy[0] is null && copy[2] == keys[0] && copy[99] == keys[97] && keys.SequenceEqual(copy.Skip(2)), "copied and listed");
        keys[3] = new CurveKey(keys[3].Position, 777);
        Check.That(keys[3].Value == 777 && keys.Count == 98, "one replaced where it stands");
        keys[3] = new CurveKey(1000, 778);
        Check.That(keys[97].Value == 778 && keys.Count == 98, "one replaced by a later one goes to its place");
        var clone = keys.Clone();
        clone.Clear();
        Check.That(clone.Count == 0 && keys.Count == 98, "a clone is its own list");
        foreach (var call in new Action[] { () => keys.Add(null), () => keys[0] = null })
        {
            bool refused = false;
            try { call(); } catch (ArgumentNullException) { refused = true; }
            Check.That(refused, "null is no key");
        }
    }

    [Test]
    public static void KeysAtOnePositionKeepTheOrderTheyWereAddedIn()
    {
        // Two keys at one place are a jump: up to the first one's value, on from the second's.
        var curve = Of((0, 0), (1, 10), (1, 50), (2, 60));
        Check.That(curve.Keys[1].Value == 10 && curve.Keys[2].Value == 50, "as they were added");
        Check.That(curve.Evaluate(.999f) is > 9 and < 11, $"before the jump {curve.Evaluate(.999f)}");
        Check.That(curve.Evaluate(1.001f) is > 49 and < 51, $"after the jump {curve.Evaluate(1.001f)}");
        var many = new CurveKeyCollection();
        for (int i = 0; i < 9; i++) many.Add(new CurveKey(1, i));
        Check.That(many.Select(k => k.Value).SequenceEqual(Enumerable.Range(0, 9).Select(i => (float)i)), "nine at one place too");
    }

    [Test]
    public static void KeysAndCurvesCopyAndCompare()
    {
        var key = new CurveKey(1, 2, 3, 4, CurveContinuity.Step);
        var same = key.Clone();
        Check.That(!ReferenceEquals(key, same) && key == same && !(key != same) && key.Equals((object)same) && key.GetHashCode() == same.GetHashCode(), "a clone equals its key");
        Check.That(key != new CurveKey(1, 2, 3, 4) && key != new CurveKey(1, 2, 3, 5, CurveContinuity.Step) && key != new CurveKey(1, 2, 0, 4, CurveContinuity.Step) && key != new CurveKey(1, 0, 3, 4, CurveContinuity.Step) && key != new CurveKey(0, 2, 3, 4, CurveContinuity.Step), "every part counts");
        Check.That(key != null && !(key == null) && (CurveKey)null == null && !key.Equals("key"), "null is none");
        Check.That(key.CompareTo(new CurveKey(2, 0)) < 0 && key.CompareTo(new CurveKey(0, 0)) > 0 && key.CompareTo(new CurveKey(1, 9)) == 0, "keys compare by position");
        var curve = Of((0, 1), (1, 2));
        curve.PostLoop = CurveLoopType.Oscillate;
        var other = curve.Clone();
        other.Keys.Add(new CurveKey(5, 5));
        Check.That(curve.Keys.Count == 2 && other.PostLoop == CurveLoopType.Oscillate && other.Evaluate(1) == 2, "a curve's clone is its own");
    }
}
