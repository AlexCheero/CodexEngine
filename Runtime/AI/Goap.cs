using System;
using System.Numerics;

namespace CodexEngine.AI;

/// <summary>
/// One action of a GOAP planner (<see cref="GoapPlanner"/>): the facts (bits of a <c>ulong</c>) that must hold before it
/// (<see cref="Requires"/>) and must not (<see cref="Forbids"/>), what it brings about (<see cref="Adds"/>) and ends
/// (<see cref="Removes"/>), and its cost (at least 1; filled in by the caller each plan from the moment). Unmanaged, so a
/// table of them can sit in a span or an array reused every plan.
/// </summary>
public struct GoapAction
{
    public ulong Requires, Forbids, Adds, Removes;
    public float Cost;

    public GoapAction(ulong requires, ulong forbids, ulong adds, ulong removes = 0, float cost = 1)
    { Requires = requires; Forbids = forbids; Adds = adds; Removes = removes; Cost = cost; }

    public readonly bool Possible(ulong state) => (state & Requires) == Requires && (state & Forbids) == 0;
    public readonly ulong Apply(ulong state) => (state | Adds) & ~Removes;
}

/// <summary>
/// Goal-oriented action planning: the cheapest sequence of actions that turns the facts now into ones that satisfy a goal
/// (every bit of <c>want</c> set, none of <c>unwanted</c>). A* over the fact sets, forwards from the present; the estimate is the
/// fewest actions that could put right the statements still unsatisfied, each at the cheapest action's cost, so it is never too high. Ported from FpsDeathmatch's
/// bot planner (Brains/GoapBrain.cs), made allocation-free: the nodes live in an array made once, the open set is a scan
/// (plans here are a few steps over a few dozen nodes), ties go to the node made first, so a plan is the same on every
/// machine. One planner per thread.
/// </summary>
public sealed class GoapPlanner
{
    struct Node
    {
        public ulong State;
        public float Cost, Estimate;
        public int Parent, Action;
        public bool Closed;
    }

    readonly Node[] nodes;
    int count;

    /// <summary>Nodes the last plan made (at most the planner's capacity) and expanded.</summary>
    public int LastNodes { get; private set; }
    public int LastExpanded { get; private set; }

    public GoapPlanner(int maxNodes = 128) => nodes = new Node[Math.Max(8, maxNodes)];

    /// <summary>
    /// Fills <paramref name="plan"/> with the indices of the actions to take, first to last (as many as fit; the first steps
    /// are what matter), <paramref name="length"/> with the plan's whole length. False when the goal cannot be reached
    /// within the planner's nodes. A goal already met is a plan of length 0 (true).
    /// </summary>
    public bool Plan(ReadOnlySpan<GoapAction> actions, ulong state, ulong want, ulong unwanted, Span<int> plan, out int length, out float cost)
    {
        length = 0; cost = 0;
        count = 0; LastExpanded = 0;
        int most = 1; float least = float.MaxValue;
        foreach (ref readonly var action in actions)
        {
            most = Math.Max(most, BitOperations.PopCount(action.Adds & ~action.Removes & want | action.Removes & unwanted));
            least = Math.Min(least, Math.Max(1f, action.Cost));
        }
        nodes[count++] = new Node { State = state, Estimate = Remaining(state, want, unwanted, most, least), Parent = -1, Action = -1 };
        while (true)
        {
            int current = -1;
            float lowest = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                ref readonly var node = ref nodes[i];
                if (!node.Closed && node.Cost + node.Estimate < lowest) { lowest = node.Cost + node.Estimate; current = i; }
            }
            if (current < 0) { LastNodes = count; return false; }
            ref var open = ref nodes[current];
            if ((open.State & want) == want && (open.State & unwanted) == 0)
            {
                cost = open.Cost;
                for (int i = current; nodes[i].Parent >= 0; i = nodes[i].Parent) length++;
                int k = length;
                for (int i = current; nodes[i].Parent >= 0; i = nodes[i].Parent)
                    if (--k < plan.Length) plan[k] = nodes[i].Action;
                LastNodes = count;
                return true;
            }
            open.Closed = true;
            LastExpanded++;
            ulong from = open.State;
            float fromCost = open.Cost;
            for (int a = 0; a < actions.Length; a++)
            {
                ref readonly var action = ref actions[a];
                if (!action.Possible(from)) continue;
                ulong next = action.Apply(from);
                if (next == from) continue;
                float total = fromCost + Math.Max(1f, action.Cost);
                int known = -1;
                for (int i = 0; i < count; i++) if (nodes[i].State == next) { known = i; break; }
                if (known >= 0)
                {
                    ref var better = ref nodes[known];
                    if (better.Cost <= total) continue;
                    better.Cost = total; better.Parent = current; better.Action = a; better.Closed = false;
                }
                else if (count < nodes.Length)
                    nodes[count++] = new Node { State = next, Cost = total, Estimate = Remaining(next, want, unwanted, most, least), Parent = current, Action = a };
            }
        }
    }

    // most: the statements of the goal one action can put right; least: what the cheapest costs.
    static float Remaining(ulong state, ulong want, ulong unwanted, int most, float least)
    {
        int open = BitOperations.PopCount((want & ~state) | (unwanted & state));
        return open == 0 ? 0 : (open + most - 1) / most * least;
    }
}
