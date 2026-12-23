using System.Runtime.CompilerServices;
using CodexEngine.Runtime.Entities;
using CodexEngine.Timelines;

namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

[InlineArray(AnimatorProgram.MaxParameters)] public struct ParameterValues { float first; }
[InlineArray(AnimatorProgram.MaxLayers)] public struct LayerStates { LayerState first; }

/// <summary>Where one layer of a state machine is.</summary>
public struct LayerState
{
    /// <summary>The state played, or the one a change goes to, and while it changes the one it comes from (else -1; -2: a pose kept from a change cut short).</summary>
    public short State, From;
    /// <summary>How far each is in: 1 is once through, and a looping state counts on.</summary>
    public float Phase, FromPhase;
    /// <summary>Seconds into the change, and how long it takes.</summary>
    public float Changed, ChangeTime;
    /// <summary>What may cut the change short.</summary>
    public Interruption Interrupt;
    /// <summary>The state has only been entered: what happens at its very start is still to come.</summary>
    internal bool Fresh, FromFresh;

    public const short None = -1, Kept = -2;
    public readonly bool Changing => From != None;
    /// <summary>How much of <see cref="State"/> shows against the one it comes from.</summary>
    public readonly float Share => From == None || ChangeTime <= 0 ? 1 : Math.Clamp(Changed / ChangeTime, 0, 1);
}

/// <summary>A clip's event that has just been passed.</summary>
public struct FiredEvent
{
    public Symbol Name, Text;
    public float Value;
    /// <summary>How much of the clip shows: a game may leave out the faint ones.</summary>
    public float Weight;
    public int Layer;
}
[InlineArray(8)] public struct FiredEvents { FiredEvent first; }

/// <summary>
/// Runs an <see cref="AnimatorProgram"/>: <see cref="Advance"/> moves its states on by a time step, <see cref="Evaluate"/> makes the
/// pose they stand for. The state is the caller's (a component's), the program shared, and the poses between are this
/// object's: one a thread. Allocates nothing once warm.
/// </summary>
public sealed class AnimatorRun
{
    struct Leaf { public int Clip; public float Weight, Seconds; }

    readonly PosePool pool = new();

    // ---------------------------------------------------------------- moving on
    public static void Start(AnimatorProgram program, ref ParameterValues parameters, ref LayerStates layers)
    {
        for (int i = 0; i < program.Defaults.Length; i++) parameters[i] = program.Defaults[i];
        for (int l = 0; l < AnimatorProgram.MaxLayers; l++)
            layers[l] = new() { State = (short)(l < program.Layers.Length ? program.Layers[l].Default : 0), From = LayerState.None, Fresh = true };
    }

    /// <summary>Puts a layer into a state at once, whatever the machine says; with <paramref name="blend"/> seconds between.</summary>
    public static void Play(ref LayerState layer, int state, float blend = 0, float offset = 0)
    {
        layer = new() { State = (short)state, Phase = offset, Fresh = true, From = blend > 0 ? layer.State : LayerState.None, FromPhase = layer.Phase, FromFresh = layer.Fresh, ChangeTime = blend };
    }

    /// <summary>
    /// A step of <paramref name="delta"/> seconds: takes at most one transition a layer, counts the states on, and gives the
    /// events passed and how far the first layer's clips carried the body.
    /// </summary>
    /// <param name="kept">A pose a layer, for what is shown when a change is cut short; null: the change then starts from the state it was going to.</param>
    /// <returns>How many events were passed: past the room for them in <paramref name="events"/> they are only counted.</returns>
    public int Advance(AnimatorProgram program, ref ParameterValues parameters, ref LayerStates layers, float delta, Pose[] kept, ref FiredEvents events, out RigidMotion root)
    {
        root = RigidMotion.None;
        int fired = 0;
        Span<Leaf> leaves = stackalloc Leaf[AnimatorProgram.MaxLeaves];
        uint used = 0;
        for (int l = 0; l < program.Layers.Length; l++)
        {
            var layer = program.Layers[l];
            ref var at = ref layers[l];
            if ((uint)at.State >= (uint)layer.States.Length) at = new() { State = (short)layer.Default, From = LayerState.None, Fresh = true };
            float weight = LayerWeight(layer, ref parameters);

            // The state shown before the step, for the exit times passed in it.
            float before = at.Phase, fromBefore = at.FromPhase, share = at.Share;
            float length = Gather(program, layer.States[at.State].Node, ref parameters, leaves, out int count);
            float speed = Speed(layer.States[at.State], ref parameters);
            float next = length > 0 ? before + delta * speed / length : before;
            var motion = Pass(program, leaves[..count], at.Fresh ? before - 1e-6f : before, next, l, weight * share, ref events, ref fired);
            at.Phase = next; at.Fresh = false;
            if (at.From >= 0)
            {
                float fromLength = Gather(program, layer.States[at.From].Node, ref parameters, leaves, out count);
                float fromNext = fromLength > 0 ? fromBefore + delta * Speed(layer.States[at.From], ref parameters) / fromLength : fromBefore;
                var left = Pass(program, leaves[..count], at.FromFresh ? fromBefore - 1e-6f : fromBefore, fromNext, l, weight * (1 - share), ref events, ref fired);
                at.FromPhase = fromNext; at.FromFresh = false;
                motion = Mix(left, motion, share);
            }
            if (l == 0) root = motion;
            if (at.From != LayerState.None)
            {
                at.Changed += delta;
                if (at.Changed >= at.ChangeTime) { at.From = LayerState.None; at.Interrupt = default; at.Changed = at.ChangeTime = 0; }
            }
            Take(program, layer, ref at, ref parameters, before, fromBefore, kept?[l], ref used);
            Wrap(layer, ref at);
        }
        // A trigger is used up by the transitions it let through, once every layer has seen it.
        for (int i = 0; used != 0; i++, used >>= 1) if ((used & 1) != 0) parameters[i] = 0;
        return fired;
    }

    void Take(AnimatorProgram program, AnimatorProgram.Layer layer, ref LayerState at, ref ParameterValues parameters, float before, float fromBefore, Pose kept, ref uint used)
    {
        bool changing = at.Changing;
        if (!changing || at.Interrupt != Interruption.None)
            for (int i = layer.FirstAny; i < layer.Transitions.Length; i++)
                if (layer.Transitions[i].To != at.State && Holds(program, layer, layer.Transitions[i], at.State, before, at.Phase, ref parameters, ref used)) { Go(program, layer, ref at, ref parameters, layer.Transitions[i], kept); return; }
        if (!changing || at.Interrupt is Interruption.Destination or Interruption.Either)
            if (From(at.State, before, at.Phase, ref at, ref parameters, ref used)) return;
        if (changing && at.From >= 0 && at.Interrupt is Interruption.Source or Interruption.Either && at.From >= 0) From(at.From, fromBefore, at.FromPhase, ref at, ref parameters, ref used);

        bool From(int state, float then, float now, ref LayerState at, ref ParameterValues parameters, ref uint used)
        {
            ref readonly var s = ref layer.States[state];
            for (int i = s.First; i < s.First + s.Count; i++)
            {
                ref readonly var t = ref layer.Transitions[i];
                // (one already on its way there is not begun again)
                if (at.Changing && t.To == at.State) continue;
                if (!Holds(program, layer, t, state, then, now, ref parameters, ref used)) continue;
                Go(program, layer, ref at, ref parameters, t, kept);
                return true;
            }
            return false;
        }
    }

    static bool Holds(AnimatorProgram program, AnimatorProgram.Layer layer, in AnimatorProgram.Transition t, int state, float before, float now, ref ParameterValues parameters, ref uint used)
    {
        if (t.ExitTime >= 0)
        {
            // Within a loop: passed on any round; past the first round, or in a state that ends: reached.
            bool passed = layer.States[state].Loops && t.ExitTime <= 1 ? MathF.Floor(now - t.ExitTime) > MathF.Floor(before - t.ExitTime) : now >= t.ExitTime;
            if (!passed) return false;
        }
        uint triggers = 0;
        for (int i = t.FirstTest; i < t.FirstTest + t.Tests; i++)
        {
            ref readonly var test = ref program.Tests[i];
            float v = parameters[test.Parameter];
            bool holds = test.Is switch
            {
                TestKind.True => v != 0, TestKind.False => v == 0, TestKind.Greater => v > test.Value, TestKind.Less => v < test.Value,
                TestKind.Equal => v == test.Value, _ => v != test.Value,
            };
            if (!holds) return false;
            if (program.Kinds[test.Parameter] == ParameterKind.Trigger) triggers |= 1u << test.Parameter;
        }
        used |= triggers;
        return true;
    }

    void Go(AnimatorProgram program, AnimatorProgram.Layer layer, ref LayerState at, ref ParameterValues parameters, in AnimatorProgram.Transition t, Pose kept)
    {
        var next = new LayerState { State = (short)t.To, Phase = t.Offset, Fresh = true, From = LayerState.None };
        if (t.Duration > 0)
        {
            next.ChangeTime = t.Duration; next.Interrupt = t.Interrupt;
            if (at.Changing && kept != null)
            {
                // Cut short: what shows now is kept as it stands and blended from.
                var mix = pool.Take(kept.Count);
                Shown(program, layer, ref at, ref parameters, mix, kept);
                kept.CopyFrom(mix);
                pool.Give(mix);
                next.From = LayerState.Kept;
            }
            else { next.From = at.State; next.FromPhase = at.Phase; next.FromFresh = at.Fresh; }
        }
        at = next;
    }

    /// <summary>Keeps a clock that runs on for hours exact: whole rounds taken off, or an ended state held.</summary>
    static void Wrap(AnimatorProgram.Layer layer, ref LayerState at)
    {
        at.Phase = Wrapped(at.Phase, layer.States[at.State].Loops);
        if (at.From >= 0) at.FromPhase = Wrapped(at.FromPhase, layer.States[at.From].Loops);
    }
    const float Rounds = 64;
    static float Wrapped(float phase, bool loops) =>
        loops ? phase >= Rounds || phase < 0 ? phase - MathF.Floor(phase / Rounds) * Rounds : phase : Math.Clamp(phase, -1, Rounds);

    static float Speed(in AnimatorProgram.State s, ref ParameterValues parameters) => s.SpeedParameter < 0 ? s.Speed : s.Speed * parameters[s.SpeedParameter];
    static float LayerWeight(AnimatorProgram.Layer layer, ref ParameterValues parameters) =>
        Math.Clamp(layer.WeightParameter < 0 ? layer.Weight : layer.Weight * parameters[layer.WeightParameter], 0, 1);

    /// <summary>Events and root motion of a state's clips over a step of its phase.</summary>
    static RigidMotion Pass(AnimatorProgram program, ReadOnlySpan<Leaf> leaves, float from, float to, int layer, float weight, ref FiredEvents events, ref int fired)
    {
        var motion = RigidMotion.None;
        float sum = 0; int heaviest = -1;
        for (int i = 0; i < leaves.Length; i++)
        {
            var clip = program.Set.Clips[leaves[i].Clip];
            if (heaviest < 0 || leaves[i].Weight > leaves[heaviest].Weight) heaviest = i;
            if (layer != 0) continue;
            sum += leaves[i].Weight;
            var one = clip.HasRootMotion ? clip.RootBetween(from * clip.Duration, to * clip.Duration) : RigidMotion.None;
            motion = Mix(motion, one, leaves[i].Weight / sum);
        }
        // Only the clip that shows most speaks: a walk and a run blended put one foot down, not two.
        if (heaviest < 0 || weight <= 0 || to <= from) return motion;
        int number = leaves[heaviest].Clip;
        var marks = program.Events[number];
        if (marks.Length == 0) return motion;
        var played = program.Set.Clips[number];
        float duration = played.Duration, a = from * duration, b = to * duration;
        foreach (ref readonly var e in marks.AsSpan())
        {
            bool passed = played.Loop && duration > 0 ? MathF.Floor((b - e.Time) / duration) > MathF.Floor((a - e.Time) / duration) : e.Time > a && e.Time <= b || duration <= 0 && from < 0;
            if (!passed) continue;
            if (fired < 8) events[fired] = new() { Name = e.Name, Text = e.Text, Value = e.Value, Weight = weight * leaves[heaviest].Weight, Layer = layer };
            fired++;
        }
        return motion;
    }

    static RigidMotion Mix(in RigidMotion a, in RigidMotion b, float t) => t <= 0 ? a : t >= 1 ? b : new(BoneTransform.Nlerp(a.Turn, b.Turn, t), Vector3.Lerp(a.Move, b.Move, t));

    // ---------------------------------------------------------------- what a state is made of
    /// <summary>The clips a motion plays and how much of each; returns its length in seconds (they are played in step, each stretched to it).</summary>
    static float Gather(AnimatorProgram program, int node, ref ParameterValues parameters, Span<Leaf> leaves, out int count)
    {
        count = 0;
        Gather(program, node, 1, 1, ref parameters, leaves, ref count);
        float length = 0;
        for (int i = 0; i < count; i++) length += leaves[i].Weight * leaves[i].Seconds;
        return length;
    }

    static void Gather(AnimatorProgram program, int node, float weight, float speed, ref ParameterValues parameters, Span<Leaf> leaves, ref int count)
    {
        ref readonly var n = ref program.Nodes[node];
        if (n.Kind == MotionKind.Clip)
        {
            if (n.Clip >= 0) leaves[count++] = new() { Clip = n.Clip, Weight = weight, Seconds = program.Set.Clips[n.Clip].Duration / Math.Max(1e-3f, speed) };
            return;
        }
        var children = program.Children.AsSpan(n.First, n.Count);
        Span<float> weights = stackalloc float[n.Count];
        switch (n.Kind)
        {
            case MotionKind.Blend1D:
                Span<float> line = stackalloc float[n.Count];
                for (int i = 0; i < line.Length; i++) line[i] = children[i].At.X;
                BlendWeights.Line(line, parameters[n.X], weights);
                break;
            case MotionKind.Direct:
                float sum = 0;
                for (int i = 0; i < weights.Length; i++) sum += weights[i] = Math.Max(0, parameters[children[i].Parameter]);
                if (sum <= 1e-6f) weights[0] = 1; else for (int i = 0; i < weights.Length; i++) weights[i] /= sum;
                break;
            default:
                Span<Vector2> places = stackalloc Vector2[n.Count];
                for (int i = 0; i < places.Length; i++) places[i] = children[i].At;
                BlendWeights.Plane(places, new(parameters[n.X], parameters[n.Y]), n.Kind == MotionKind.Directional2D, weights);
                break;
        }
        for (int i = 0; i < weights.Length; i++)
            if (weights[i] > 1e-4f) Gather(program, children[i].Node, weight * weights[i], speed * children[i].Speed, ref parameters, leaves, ref count);
    }

    // ---------------------------------------------------------------- the pose
    /// <summary>The pose the states stand for, each bone in its parent's space, without IK.</summary>
    public void Evaluate(AnimatorProgram program, ref ParameterValues parameters, ref LayerStates layers, Pose[] kept, Pose into)
    {
        for (int l = 0; l < program.Layers.Length; l++)
        {
            var layer = program.Layers[l];
            ref var at = ref layers[l];
            if ((uint)at.State >= (uint)layer.States.Length) continue;
            if (l == 0) { if (Shown(program, layer, ref at, ref parameters, into, kept?[0]) <= 0) into.Set(program.Skeleton.Rest); continue; }
            float weight = LayerWeight(layer, ref parameters);
            if (weight <= 0) continue;
            var pose = pool.Take(into.Count);
            weight *= Shown(program, layer, ref at, ref parameters, pose, kept?[l]);
            if (weight > 0) { if (layer.Blend == LayerBlend.Additive) into.Add(pose, weight, layer.Mask); else into.Blend(pose, weight, layer.Mask); }
            pool.Give(pose);
        }
    }

    /// <summary>Lays what a timeline's track says over a pose. A clip the set does not have is left out.</summary>
    public void Overlay(AnimationSet set, in TimelineAnimation track, Pose into)
    {
        var clip = track.Weight > 0 ? set.Find(track.Clip.ToString()) : null;
        if (clip == null) return;
        var pose = pool.Take(into.Count);
        clip.Sample(Within(clip, track.Time, track.Loop), pose, set.Skeleton.Rest);
        if (track.Blend < 1 && set.Find(track.From.ToString()) is { } from)
        {
            var before = pool.Take(into.Count);
            from.Sample(Within(from, track.FromTime, track.FromLoop), before, set.Skeleton.Rest);
            pose.Blend(before, 1 - track.Blend);
            pool.Give(before);
        }
        into.Blend(pose, track.Weight);
        pool.Give(pose);
    }

    static float Within(AnimationClip clip, float time, bool loop)
    {
        float length = clip.Duration;
        if (length <= 0) return 0;
        if (!loop) return Math.Clamp(time, 0, length);
        time %= length;
        return time < 0 ? time + length : time;
    }

    /// <summary>What a layer shows; returns how much of it there is (a state without a clip lets through what is under).</summary>
    float Shown(AnimatorProgram program, AnimatorProgram.Layer layer, ref LayerState at, ref ParameterValues parameters, Pose into, Pose kept)
    {
        float share = at.Share;
        bool some = Sample(program, layer.States[at.State].Node, at.Phase, ref parameters, into);
        if (share >= 1) return some ? 1 : 0;
        if (at.From == LayerState.Kept)
        {
            if (kept == null) return some ? 1 : 0;
            if (!some) { into.CopyFrom(kept); return 1 - share; }
            into.Blend(kept, 1 - share);
            return 1;
        }
        var from = pool.Take(into.Count);
        bool before = Sample(program, layer.States[at.From].Node, at.FromPhase, ref parameters, from);
        float weight = some && before ? 1 : some ? share : before ? 1 - share : 0;
        if (before) { if (some) into.Blend(from, 1 - share); else into.CopyFrom(from); }
        pool.Give(from);
        return weight;
    }

    bool Sample(AnimatorProgram program, int node, float phase, ref ParameterValues parameters, Pose into)
    {
        Span<Leaf> leaves = stackalloc Leaf[AnimatorProgram.MaxLeaves];
        Gather(program, node, ref parameters, leaves, out int count);
        if (count == 0) return false;
        Pose other = null;
        float sum = 0;
        for (int i = 0; i < count; i++)
        {
            var clip = program.Set.Clips[leaves[i].Clip];
            sum += leaves[i].Weight;
            if (i == 0) { clip.Sample(phase * clip.Duration, into, program.Skeleton.Rest); continue; }
            other ??= pool.Take(into.Count);
            clip.Sample(phase * clip.Duration, other, program.Skeleton.Rest);
            into.Blend(other, leaves[i].Weight / sum);
        }
        pool.Give(other);
        return true;
    }

    /// <summary>The names of the clips now playing and how much of each: for a tool, it allocates.</summary>
    public static List<(string Clip, float Weight)> Playing(AnimatorProgram program, ref ParameterValues parameters, in LayerState at, int layer)
    {
        var list = new List<(string, float)>();
        Span<Leaf> leaves = stackalloc Leaf[AnimatorProgram.MaxLeaves];
        var states = program.Layers[layer].States;
        if ((uint)at.State >= (uint)states.Length) return list;
        Gather(program, states[at.State].Node, ref parameters, leaves, out int count);
        for (int i = 0; i < count; i++) list.Add((program.Set.Clips[leaves[i].Clip].Name, leaves[i].Weight * at.Share));
        if (at.From < 0) return list;
        Gather(program, states[at.From].Node, ref parameters, leaves, out count);
        for (int i = 0; i < count; i++) list.Add((program.Set.Clips[leaves[i].Clip].Name, leaves[i].Weight * (1 - at.Share)));
        return list;
    }
}
