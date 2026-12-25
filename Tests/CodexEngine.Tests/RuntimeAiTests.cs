using CodexEngine.AI;

namespace CodexEngine.Tests;

/// <summary>The planner against a search that tries everything, the curves against their formulas, the choice of an option.</summary>
static class RuntimeAiTests
{
    /// <summary>The cheapest way from one set of facts to a goal among all of them (few facts), or infinity.</summary>
    static float Cheapest(GoapAction[] actions, ulong from, ulong want, ulong unwanted)
    {
        var known = new Dictionary<ulong, float> { [from] = 0 };
        for (bool more = true; more;)
        {
            more = false;
            foreach (var (state, cost) in known.ToArray())
                foreach (var a in actions)
                {
                    if ((state & a.Requires) != a.Requires || (state & a.Forbids) != 0) continue;
                    ulong next = (state | a.Adds) & ~a.Removes;
                    float total = cost + Math.Max(1, a.Cost);
                    if (known.TryGetValue(next, out float was) && was <= total) continue;
                    known[next] = total; more = true;
                }
        }
        return known.Where(k => (k.Key & want) == want && (k.Key & unwanted) == 0).Select(k => k.Value).DefaultIfEmpty(float.PositiveInfinity).Min();
    }

    [Test]
    public static void APlanIsTheCheapest()
    {
        var random = new Random(11);
        var planner = new GoapPlanner(256);
        var steps = new int[32];
        int met = 0, none = 0;
        for (int i = 0; i < 400; i++)
        {
            ulong Bit(double chance) => random.NextDouble() < chance ? 1ul << random.Next(6) : 0;
            // (up to four facts an action: one may put right several statements of the goal at once)
            var actions = Enumerable.Range(0, 9).Select(_ => new GoapAction(Bit(.7) | Bit(.2), Bit(.2), Bit(.9) | Bit(.4) | Bit(.3), Bit(.25) | Bit(.1), 1 + random.Next(5) * .5f)).ToArray();
            ulong from = (ulong)random.Next(64), want = Bit(1) | Bit(.7) | Bit(.6) | Bit(.5), unwanted = Bit(.3) & ~want;
            float best = Cheapest(actions, from, want, unwanted);
            bool found = planner.Plan(actions, from, want, unwanted, steps, out int length, out float cost);
            Check.That(found == float.IsFinite(best), $"{i}: found {found}, the cheapest costs {best}");
            if (!found) { none++; continue; }
            met++;
            Check.Near(cost, best, 1e-4f, $"{i}: the plan's cost");
            ulong state = from; float sum = 0;
            for (int k = 0; k < length; k++) { ref var a = ref actions[steps[k]]; Check.That(a.Possible(state), "each step can be taken"); state = a.Apply(state); sum += a.Cost; }
            Check.That((state & want) == want && (state & unwanted) == 0, "it ends at the goal");
            Check.Near(sum, cost, 1e-4f, "it costs what it says");
            Check.That(planner.LastNodes is > 0 and <= 64 && planner.LastExpanded <= planner.LastNodes * 3, "each set of facts is one node");
        }
        Check.That(met > 100 && none > 50, $"both are met ({met}, {none})");
    }

    [Test]
    public static void APlanLongerThanItsRoomGivesItsFirstSteps()
    {
        var chain = Enumerable.Range(0, 10).Select(i => new GoapAction(i == 0 ? 0 : 1ul << i - 1, 0, 1ul << i)).ToArray();
        var planner = new GoapPlanner();
        var some = new int[3];
        Check.That(planner.Plan(chain, 0, 1ul << 9, 0, some, out int length, out float cost) && length == 10 && cost == 10 && some.SequenceEqual([0, 1, 2]), "the first steps");
        Check.That(planner.Plan(chain, 1ul << 9, 1ul << 9, 0, some, out length, out cost) && length == 0 && cost == 0, "a goal met needs none");
        Check.That(!new GoapPlanner(8).Plan(chain, 0, 1ul << 9, 0, some, out length, out _) && length == 0, "a planner with too few nodes gives up");
        Check.That(!planner.Plan([], 0, 1, 0, some, out _, out _), "with nothing to do nothing is reached");
    }

    [Test]
    public static void CurvesAreWhatTheySay()
    {
        for (int i = 0; i <= 100; i++)
        {
            float x = i / 100f;
            Check.Near(ResponseCurve.Rising.Evaluate(x), x, 1e-6f, "rising");
            Check.Near(ResponseCurve.Falling.Evaluate(x), 1 - x, 1e-6f, "falling");
            foreach (float k in new[] { 1, 1.5f, 2, 3, 4, .5f })
            {
                Check.Near(ResponseCurve.Accelerating(k).Evaluate(x), MathF.Pow(x, k), 1e-5f, $"x^{k} at {x}");
                Check.Near(ResponseCurve.Saturating(k).Evaluate(x), 1 - MathF.Pow(1 - x, k), 1e-5f, $"1 - (1 - x)^{k} at {x}");
            }
            Check.Near(ResponseCurve.Floor(.3f).Evaluate(x), .3f + .7f * x, 1e-6f, "a floor");
            Check.Near(ResponseCurve.Above(.4f).Evaluate(x) + ResponseCurve.Below(.4f).Evaluate(x), 1, 1e-5f, "above and below are one another's rest");
        }
        Check.That(ResponseCurve.Above(.3f, 3).Evaluate(.3f) is > .49f and < .51f && ResponseCurve.Above(.3f, 3).Evaluate(1) > .99f, "an S about its middle");
        var step = new ResponseCurve(CurveKind.Step, .8f, 1, .1f, .5f);
        Check.That(step.Evaluate(.49f) == .1f && step.Evaluate(.5f) == .8f && new ResponseCurve(CurveKind.Constant, b: .4f).Evaluate(.9f) == .4f, "a step and a constant");
        var logit = new ResponseCurve(CurveKind.Logit);
        Check.That(logit.Evaluate(0) == 0 && logit.Evaluate(1) == 1 && Math.Abs(logit.Evaluate(.5f) - .5f) < 1e-5f && logit.Evaluate(.6f) > logit.Evaluate(.5f), "a logit");
        Check.That(ResponseCurve.Rising.Evaluate(-3) == 0 && ResponseCurve.Rising.Evaluate(9) == 1 && ResponseCurve.Rising.Evaluate(float.NaN) == 0, "whatever goes in, 0 to 1 comes out");
        Check.That(Utility.Normalize(5, 0, 10) == .5f && Utility.Normalize(2, 10, 0) == .8f && Utility.Normalize(3, 3, 3) == 1 && Utility.Normalize(2, 3, 3) == 0, "a range either way round");
    }

    [Test]
    public static void ScoresMakeUpForTheirNumber()
    {
        var few = new UtilityScore(1); few.Add(.8f);
        var many = new UtilityScore(1); for (int i = 0; i < 5; i++) many.Add(.8f);
        Check.Near(few.Value, .8f, 1e-6f, "one consideration as it is");
        Check.That(many.Value > MathF.Pow(.8f, 5) && many.Value < .8f, "many get part of it back");
        var none = new UtilityScore(2); none.Add(1); none.Require(true); none.Add(ResponseCurve.Rising, 1);
        Check.That(none.Value == 2 && !none.Vetoed, "the weight");
        none.Require(false);
        Check.That(none.Vetoed && none.Value == 0, "a veto");
        double sum = 0;
        for (uint i = 0; i < 4000; i++) { float n = Utility.Noise(5, i); Check.That(n is >= -1 and < 1 && n == Utility.Noise(5, i), "noise"); sum += n; }
        Check.Near((float)sum / 4000, 0, .04f, "even noise");
    }

    [Test]
    public static void AnOptionIsChosen()
    {
        int Of(float[] scores, ulong[] needs, ulong[] gives, ulong facts, int current, out int wanted) => UtilitySelector.Choose(scores, needs, gives, facts, current, .1f, .9f, out wanted);
        Check.That(Of([.2f, .7f, .7f], [], [], 0, -1, out int w) == 1 && w == 1, "the highest, the first of equals");
        Check.That(Of([.2f, .7f, .68f], [], [], 0, 2, out _) == 2 && Of([.2f, .7f, .6f], [], [], 0, 2, out _) == 1, "the one under way holds against a near one");
        Check.That(Of([0, -1], [], [], 0, 0, out w) == -1 && w == -1, "none that can be");
        // To shoot (0) one must have loaded (fact 1), which reloading (1) gives; waiting (2) needs nothing.
        Check.That(Of([.9f, .1f, .5f], [1, 0, 0], [0, 1, 0], 0, -1, out w) == 1 && w == 0, "what makes the wanted one possible");
        Check.That(Of([.9f, .1f, .5f], [1, 0, 0], [0, 1, 0], 1, -1, out _) == 0, "once it is possible, itself");
        Check.That(Of([.9f, 0, .5f], [1, 0, 0], [0, 1, 0], 0, -1, out w) == 2 && w == 0, "if nothing can help, the best that is possible");
        Check.That(Of([.9f, .3f], [1, 2], [0, 1], 0, -1, out _) == -1, "or none");
    }

    /// <summary>One cheap action does all of it once another has opened the way: the estimate must not hide it behind a dear one that needs none.</summary>
    [Test]
    public static void OneActionForWholeGoalIsSeen()
    {
        GoapAction[] actions = [new(0, 0, 255, cost: 3), new(0, 0, 256, cost: 1), new(256, 0, 255, cost: 1)];
        var steps = new int[4];
        Check.That(new GoapPlanner().Plan(actions, 0, 255, 0, steps, out int length, out float cost) && length == 2 && cost == 2 && steps[0] == 1 && steps[1] == 2, $"{length} steps for {cost}");
    }

    [Test]
    public static void TheBetterOfTwoEnablersIsTaken()
    {
        ulong[] needs = [1, 0, 0], gives = [0, 1, 1];
        Check.That(UtilitySelector.Choose([.9f, .2f, .5f], needs, gives, 0, -1, .1f, .9f, out int wanted) == 2 && wanted == 0, "both stand at the winner's share: the one that scores more");
        Check.That(UtilitySelector.Choose([.9f, .5f, .5f], needs, gives, 0, -1, .1f, .9f, out _) == 1, "alike, the first");
    }
}
