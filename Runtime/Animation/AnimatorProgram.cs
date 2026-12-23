using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// An <see cref="AnimatorFile"/> made ready to run over its clips: names turned into numbers, checked. Read only, shared by
/// every body that plays it, on any thread. What it cannot run (an unknown clip, a transition to nowhere) is an error here
/// and never later.
/// </summary>
public sealed class AnimatorProgram
{
    public const int MaxParameters = 32, MaxLayers = 4, MaxLimbs = 4, MaxLeaves = 32;
    internal const int Any = -1;

    internal struct Node { public MotionKind Kind; public int Clip, First, Count, X, Y; }
    internal struct Child { public Vector2 At; public float Speed; public int Parameter, Node; }
    internal struct State { public int Node, First, Count, SpeedParameter; public float Speed; public bool Loops; }
    internal struct Transition { public int To, FirstTest, Tests; public float Duration, ExitTime, Offset; public Interruption Interrupt; }
    internal struct Test { public int Parameter; public TestKind Is; public float Value; }
    internal sealed class Layer
    {
        public BoneMask Mask;
        public LayerBlend Blend;
        public float Weight;
        public int WeightParameter, Default;
        public State[] States;
        public string[] StateNames;
        /// <summary>Each state's own after another's, then those from any state.</summary>
        public Transition[] Transitions;
        public int FirstAny;
        public bool Interrupts;
    }
    internal struct Limb { public int Upper, Lower, End; public Vector3 Pole; }
    internal struct Fires { public float Time, Value; public Symbol Name, Text; }

    public readonly string Name;
    public readonly AnimationSet Set;
    public readonly AnimatorFile File;
    internal readonly Node[] Nodes;
    internal readonly Child[] Children;
    internal readonly Test[] Tests;
    internal readonly Layer[] Layers;
    internal readonly Limb[] Limbs;
    internal readonly Fires[][] Events;
    internal readonly AimBone[] Look;
    internal readonly Vector3 LookForward;
    internal readonly float LookLimit;
    readonly string[] parameters;
    internal readonly ParameterKind[] Kinds;
    internal readonly float[] Defaults;

    public Skeleton Skeleton => Set.Skeleton;
    public int LayerCount => Layers.Length;
    public ReadOnlySpan<string> Parameters => parameters;

    public AnimatorProgram(string name, AnimatorFile file, AnimationSet set)
    {
        Name = name; File = file; Set = set;
        try
        {
            if (file.Parameters.Count > MaxParameters) throw new InvalidDataException($"{file.Parameters.Count} parameters; at most {MaxParameters}");
            if (file.Layers.Count is 0 or > MaxLayers) throw new InvalidDataException($"{file.Layers.Count} layers; 1 to {MaxLayers}");
            if (file.Limbs.Count > MaxLimbs) throw new InvalidDataException($"{file.Limbs.Count} limbs; at most {MaxLimbs}");
            parameters = file.Parameters.Select(p => p.Name).ToArray();
            for (int i = 0; i < parameters.Length; i++)
                if (parameters[i].Length == 0 || Array.IndexOf(parameters, parameters[i]) != i) throw new InvalidDataException($"parameter {i} has no name of its own ({parameters[i]})");
            Kinds = file.Parameters.Select(p => p.Kind).ToArray();
            Defaults = file.Parameters.Select(p => p.Value).ToArray();

            var nodes = new List<Node>(); var children = new List<Child>(); var tests = new List<Test>();
            Layers = file.Layers.Select((l, i) => Compile(l, i, nodes, children, tests)).ToArray();
            Nodes = nodes.ToArray(); Children = children.ToArray(); Tests = tests.ToArray();
            foreach (var layer in Layers)
                foreach (ref var s in layer.States.AsSpan())
                {
                    int leaves = 0; bool loops = true;
                    Leaves(s.Node, ref leaves, ref loops);
                    if (leaves > MaxLeaves) throw new InvalidDataException($"a state plays {leaves} clips; at most {MaxLeaves}");
                    s.Loops = loops;
                }
            Limbs = file.Limbs.Select(l => new Limb { Upper = Skeleton.Find(l.Upper), Lower = Skeleton.Find(l.Lower), End = Skeleton.Find(l.End), Pole = l.Pole }).ToArray();
            foreach (var l in Limbs)
                if (!Skeleton.IsUnder(l.Lower, l.Upper) || l.Lower == l.Upper || !Skeleton.IsUnder(l.End, l.Lower) || l.End == l.Lower) throw new InvalidDataException("a limb's bones do not hang under one another");
            Look = file.Look == null ? [] : file.Look.Bones.Select(b => new AimBone { Bone = Skeleton.Find(b.Bone), Share = b.Share }).ToArray();
            LookForward = file.Look?.Forward ?? default; LookLimit = (file.Look?.Limit ?? 0) * (MathF.PI / 180);
            Events = set.Clips.Select(c => c.Events.ToArray().Select(e => new Fires { Time = e.Time, Value = e.Value, Name = e.Name, Text = e.Text }).ToArray()).ToArray();
        }
        catch (InvalidDataException e) { throw new InvalidDataException($"{name}: {e.Message}", e); }
    }

    /// <summary>A parameter's number; -1: there is none of that name.</summary>
    public int Parameter(string name) => Array.IndexOf(parameters, name);
    /// <summary>A parameter's number, which must be there.</summary>
    public int FindParameter(string name) => Parameter(name) is >= 0 and var i ? i : throw new InvalidDataException($"{Name} has no parameter {name}");
    /// <summary>A state's number in its layer; -1: there is none of that name.</summary>
    public int StateOf(int layer, string name) => Array.IndexOf(Layers[layer].StateNames, name);
    public string StateName(int layer, int state) => state >= 0 && state < Layers[layer].StateNames.Length ? Layers[layer].StateNames[state] : "";

    int Optional(string parameter) => string.IsNullOrEmpty(parameter) ? -1 : FindParameter(parameter);

    Layer Compile(AnimatorLayer from, int number, List<Node> nodes, List<Child> children, List<Test> tests)
    {
        if (from.States.Count == 0) throw new InvalidDataException($"layer {from.Name} has no states");
        var names = from.States.Select(s => s.Name).ToArray();
        for (int i = 0; i < names.Length; i++) if (names[i].Length == 0 || Array.IndexOf(names, names[i]) != i) throw new InvalidDataException($"layer {from.Name}: state {i} has no name of its own ({names[i]})");
        int StateAt(string name) => Array.IndexOf(names, name) is >= 0 and var i ? i : throw new InvalidDataException($"layer {from.Name} has no state {name}");
        var layer = new Layer
        {
            Blend = from.Blend, Weight = from.Weight, WeightParameter = Optional(from.WeightParameter), StateNames = names,
            Default = string.IsNullOrEmpty(from.Default) ? 0 : StateAt(from.Default), States = new State[names.Length],
        };
        if (!string.IsNullOrEmpty(from.Mask))
        {
            var mask = File.Masks.Find(m => m.Name == from.Mask) ?? throw new InvalidDataException($"layer {from.Name}: no mask {from.Mask}");
            layer.Mask = new BoneMask(Skeleton.Count);
            foreach (var b in mask.Branches) layer.Mask.Branch(Skeleton, b.Bone, b.Weight);
        }
        if (number == 0 && from.Blend == LayerBlend.Additive) throw new InvalidDataException("the first layer cannot be additive: there is nothing under it");
        var transitions = new List<Transition>();
        for (int i = 0; i < names.Length; i++)
        {
            var s = from.States[i];
            layer.States[i] = new() { Node = Compile(s.Motion, from, s.Name, nodes, children), Speed = s.Speed, SpeedParameter = Optional(s.SpeedParameter), First = transitions.Count };
            foreach (var t in from.Transitions) if (t.From == s.Name) transitions.Add(Compile(t, StateAt(t.To), tests));
            layer.States[i].Count = transitions.Count - layer.States[i].First;
        }
        layer.FirstAny = transitions.Count;
        foreach (var t in from.Transitions)
        {
            if (t.From == "*") transitions.Add(Compile(t, StateAt(t.To), tests)); else StateAt(t.From);
            layer.Interrupts |= t.Interrupt != Interruption.None;
        }
        layer.Transitions = transitions.ToArray();
        return layer;
    }

    Transition Compile(AnimatorTransition t, int to, List<Test> tests)
    {
        if (t.When.Count == 0 && t.ExitTime < 0) throw new InvalidDataException($"the transition {t.From} to {t.To} needs a condition or an exit time");
        int first = tests.Count;
        foreach (var w in t.When) tests.Add(new() { Parameter = FindParameter(w.Parameter), Is = w.Is, Value = w.Value });
        return new() { To = to, FirstTest = first, Tests = t.When.Count, Duration = Math.Max(0, t.Duration), ExitTime = t.ExitTime, Offset = t.Offset, Interrupt = t.Interrupt };
    }

    int Compile(AnimatorMotion m, AnimatorLayer layer, string state, List<Node> nodes, List<Child> children)
    {
        int at = nodes.Count;
        nodes.Add(default);
        var node = new Node { Kind = m.Kind, Clip = -1, X = -1, Y = -1 };
        if (m.Kind == MotionKind.Clip)
        {
            if (!string.IsNullOrEmpty(m.Clip))
            {
                node.Clip = Set.IndexOf(m.Clip);
                if (node.Clip < 0) throw new InvalidDataException($"{layer.Name}/{state}: no clip {m.Clip}");
                if (Set.Clips[node.Clip].Additive != (layer.Blend == LayerBlend.Additive))
                    throw new InvalidDataException($"{layer.Name}/{state}: {m.Clip} is {(layer.Blend == LayerBlend.Additive ? "not " : "")}additive and the layer is{(layer.Blend == LayerBlend.Additive ? "" : " not")}");
            }
            nodes[at] = node;
            return at;
        }
        if (m.Children.Count == 0) throw new InvalidDataException($"{layer.Name}/{state}: a blend of nothing");
        if (m.Kind != MotionKind.Direct) node.X = FindParameter(m.X);
        if (m.Kind is MotionKind.Blend2D or MotionKind.Directional2D) node.Y = FindParameter(m.Y);
        var order = m.Kind == MotionKind.Blend1D ? m.Children.OrderBy(c => c.At.X).ToList() : m.Children;
        var made = order.Select(c => new Child { At = c.At, Speed = c.Speed, Parameter = m.Kind == MotionKind.Direct ? FindParameter(c.Parameter) : -1, Node = Compile(c.Motion, layer, state, nodes, children) }).ToArray();
        node.First = children.Count; node.Count = made.Length;
        children.AddRange(made);
        nodes[at] = node;
        return at;
    }

    void Leaves(int node, ref int count, ref bool loops)
    {
        ref readonly var n = ref Nodes[node];
        if (n.Kind == MotionKind.Clip) { if (n.Clip >= 0) { count++; loops &= Set.Clips[n.Clip].Loop; } return; }
        for (int i = 0; i < n.Count; i++) Leaves(Children[n.First + i].Node, ref count, ref loops);
    }
}
