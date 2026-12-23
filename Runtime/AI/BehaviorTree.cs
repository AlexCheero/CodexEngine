using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using CodexECS;
using CodexEngine.Runtime.Entities;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

namespace CodexEngine.AI;

/// <summary>What a tree remembers between ticks: a number a node uses, the running ones' first, the lasting ones' (cooldowns, holds) from the end.</summary>
[InlineArray(BtTree.MostSlots)]
public struct BtSlots { uint first; }

/// <summary>
/// An entity's behaviour tree and where it is in it: all there is to it, unmanaged, so a snapshot or a rollback takes it along.
/// Ticked by <see cref="BehaviorTreeSystem"/>.
/// </summary>
[NotAuthored]
public struct BehaviorTree : IComponent
{
    /// <summary>The tree's number in the <see cref="BtLibrary"/>. After writing another call <see cref="Restart"/>.</summary>
    public int Tree;
    /// <summary>Its chances and drawn times come from this and <see cref="Draws"/>: give entities different ones. 0: the entity's id.</summary>
    public uint Seed;
    public uint Draws;
    /// <summary>Time since it began, in 1/65536 s. Differences count, so that it wraps does not matter; a cooldown or hold may be up to nine hours.</summary>
    public uint Clock;
    /// <summary>Seconds between two ticks of the tree (0: each tick of the system), and those passed since the last.</summary>
    public float Interval, Since;
    public BtSlots Slots;
    /// <summary>What the last tick came to. Running: the next one goes on; else it begins at the root.</summary>
    public BtStatus Status;
    public byte Pad0, Pad1, Pad2;

    /// <summary>Begins at the root at the next tick, with nothing remembered. What runs is not told: <see cref="BtLibrary.Stop"/> does that.</summary>
    public static void Restart(ref BehaviorTree tree) { tree.Status = BtStatus.Failure; tree.Slots = default; tree.Since = float.MaxValue; }
}

/// <summary>In a prefab or a scene: the entity gets this tree when <see cref="BehaviorTreeSystem"/> first sees it.</summary>
public struct BehaviorTreeRef : IComponent
{
    [Tooltip("The tree's name: its file under the trees' folder, without .tree.json")] public Symbol Tree;
    [Tooltip("Seconds between two decisions; 0: every tick")] public float Interval;
}

[InlineArray(BtBoard.Size)]
public struct BtValues { Vector4 first; }

/// <summary>
/// A small blackboard: 16 values by the keys of the <see cref="BtLibrary"/>, for what a tree's nodes tell each other. What
/// other systems need too belongs in components of the game's own, which conditions and actions read as well.
/// </summary>
[NotAuthored]
public struct BtBoard : IComponent
{
    public const int Size = 16;
    public BtValues Values;
    /// <summary>A bit for each value that is set.</summary>
    public uint Set;
    public uint Pad0, Pad1, Pad2;

    public static bool Has(in BtBoard board, int key) => (board.Set & 1u << key) != 0;
    public static void Clear(ref BtBoard board, int key) { board.Set &= ~(1u << key); board.Values[key] = default; }
    public static void Put(ref BtBoard board, int key, float value) { board.Values[key] = new(value, 0, 0, 0); board.Set |= 1u << key; }
    public static void Put(ref BtBoard board, int key, Vector3 value) { board.Values[key] = new(value, 0); board.Set |= 1u << key; }
    public static void Put(ref BtBoard board, int key, Entity value) { board.Values[key] = default; Unsafe.As<Vector4, Entity>(ref board.Values[key]) = value; board.Set |= 1u << key; }
    public static float Number(in BtBoard board, int key) => board.Values[key].X;
    public static Vector3 Vector(in BtBoard board, int key) { var v = board.Values[key]; return new(v.X, v.Y, v.Z); }
    /// <summary>The entity put there; it may be dead.</summary>
    public static Entity EntityAt(in BtBoard board, int key) { var v = board.Values[key]; return Unsafe.As<Vector4, Entity>(ref v); }
}

/// <summary>What an action keeps while it runs: clear when it begins, gone when it ends.</summary>
public struct BtMemory { public int Whole; public float Number; }

/// <summary>What a condition or an action is told besides the world and its entity.</summary>
public ref struct BtLeaf
{
    /// <summary>What the tree gives it.</summary>
    public ref readonly BtArgs Args;
    /// <summary>An action's own, kept while it runs. A condition has nothing to keep.</summary>
    public ref BtMemory Memory;
    /// <summary>The action begins with this tick.</summary>
    public bool First;
    /// <summary>Seconds since the tree was last ticked.</summary>
    public float Step;
    /// <summary>For changes to the world: under a batch system nothing may be made, deleted, added or removed directly.</summary>
    public EntityCommandBuffer Commands;
    internal ref BehaviorTree Tree;

    /// <summary>A number drawn between two, the same on every machine that ticks the same tree.</summary>
    public float Random(float least, float most) => BtTree.Draw(ref Tree, least, most);
}

/// <summary>Whether something holds for an entity now. It reads only: it may be asked more than once a tick, also for branches not taken.</summary>
public delegate bool BtCondition(EcsWorld world, int entity, ref BtLeaf leaf);
/// <summary>Does something: called each tick while it says Running.</summary>
public delegate BtStatus BtAction(EcsWorld world, int entity, ref BtLeaf leaf);
/// <summary>A running action is given up.</summary>
public delegate void BtGiveUp(EcsWorld world, int entity, ref BtLeaf leaf);

/// <summary>
/// A behaviour tree as it runs: the nodes in one array, each before its children. It holds no entity's state; one serves any
/// number of entities, on any threads. Made by a <see cref="BtLibrary"/>.
/// </summary>
public sealed class BtTree
{
    public const int MostSlots = 40;

    struct Node
    {
        public BtArgs Args;
        public float A, B, Hold;
        /// <summary>Its number + 1 and past the last node below it: its first child, and its next sibling.</summary>
        public int End;
        public int Count, Function;
        /// <summary>Its slot while it runs, and the one it keeps.</summary>
        public byte Slot, Kept;
        public BtKind Kind;
        public BtAbort Abort;
        public BtUntil Until;
        public bool Not;
        public readonly bool Leaf(int number) => End == number + 1;
    }

    readonly BtLibrary library;
    readonly string[] names;
    readonly Node[] nodes;
    public string Name { get; }
    /// <summary>How many of the <see cref="MostSlots"/> it uses.</summary>
    public int Slots { get; }

    internal BtTree(BtLibrary library, string name, BtSpec root)
    {
        this.library = library;
        Name = name;
        var made = new List<Node>(); var called = new List<string>();
        int kept = 0;
        int running = Add(root, 0, []);
        nodes = made.ToArray(); names = called.ToArray();
        Slots = running + kept;
        if (Slots > MostSlots) throw new InvalidDataException($"tree {name} remembers {Slots} numbers, {MostSlots} at most: hang parts that are not needed together under one selector, or make it two trees");

        // Children that never run together share slots. Returns the first slot free after the node and all below it.
        int Add(BtSpec spec, int slot, List<string> inside)
        {
            if (spec.Kind == BtKind.Tree)
            {
                if (inside.Contains(spec.Name)) throw new InvalidDataException($"tree {spec.Name} is inside itself");
                return Add(library.SpecOf(spec.Name) ?? throw new InvalidDataException($"tree {name}: no tree {spec.Name}"), slot, [.. inside, spec.Name]);
            }
            int children = spec.Children.Count;
            var (least, most) = spec.Kind switch
            {
                BtKind.Sequence or BtKind.Selector => (1, int.MaxValue), BtKind.Parallel => (1, 16),
                BtKind.Condition or BtKind.Chance => (0, 1), BtKind.Action or BtKind.Wait => (0, 0), _ => (1, 1),
            };
            if (children < least || children > most) throw new InvalidDataException($"tree {name}: a {spec.Kind} has {children} children");
            var node = new Node
            {
                Kind = spec.Kind, A = spec.A, B = spec.B, Hold = spec.Hold, Count = spec.Count, Abort = spec.Abort, Until = spec.Until, Not = spec.Not, Slot = (byte)Math.Min(slot, MostSlots),
                Args = new BtArgs { Key = spec.Key.Length > 0 ? library.Key(spec.Key) : -1, A = spec.A, B = spec.B, Text = spec.Text },
            };
            if (spec.Kind == BtKind.Condition) node.Function = library.ConditionNumber(spec.Name);
            if (spec.Kind == BtKind.Action) node.Function = library.ActionNumber(spec.Name);
            if (spec.Kind == BtKind.Condition && spec.Hold > 0 || spec.Kind == BtKind.Cooldown) node.Kept = (byte)Math.Max(0, MostSlots - ++kept);
            int own = slot + spec.Kind switch
            {
                BtKind.Sequence or BtKind.Selector or BtKind.Parallel or BtKind.Repeat or BtKind.Timeout or BtKind.Wait => 1, BtKind.Action => 2, _ => 0,
            };
            int number = made.Count, used = own;
            made.Add(node); called.Add(spec.Name);
            foreach (var child in spec.Children)
            {
                int end = Add(child, spec.Kind == BtKind.Parallel ? used : own, inside);
                used = Math.Max(used, end);
            }
            node.End = made.Count;
            made[number] = node;
            return used;
        }
    }

    // ---------------------------------------------------------------- time and chance
    static uint Units(float seconds) => (uint)(int)MathF.Round(Math.Clamp(seconds, 0, 32000) * 65536);
    static bool Reached(uint clock, uint at) => (int)(clock - at) >= 0;

    internal static float Draw(ref BehaviorTree tree, float least, float most) =>
        least + (most - least) * (Utility.Noise(tree.Seed, tree.Draws++) * .5f + .5f);

    static float Seconds(in Node node, ref BehaviorTree tree) => node.B > node.A ? Draw(ref tree, node.A, node.B) : node.A;

    // ---------------------------------------------------------------- a tick
    /// <summary>What does not change while one entity's tree is ticked.</summary>
    ref struct Turn
    {
        public EcsWorld World;
        public EntityCommandBuffer Commands;
        public ref BehaviorTree Tree;
        public int Entity;
        public float Step;
    }

    /// <summary>Goes on where the entity's tree was, or begins at its root.</summary>
    internal BtStatus Tick(EcsWorld world, int entity, ref BehaviorTree tree, float step, EntityCommandBuffer commands)
    {
        if (tree.Seed == 0) tree.Seed = (uint)entity;
        tree.Clock += Units(step);
        var turn = new Turn { World = world, Commands = commands, Tree = ref tree, Entity = entity, Step = step };
        return tree.Status = Tick(ref turn, 0, tree.Status != BtStatus.Running);
    }

    internal void Stop(EcsWorld world, int entity, ref BehaviorTree tree, EntityCommandBuffer commands)
    {
        if (tree.Status != BtStatus.Running) return;
        var turn = new Turn { World = world, Commands = commands, Tree = ref tree, Entity = entity };
        GiveUp(ref turn, 0);
        tree.Status = BtStatus.Failure;
    }

    /// <param name="fresh">It is entered now; else it was running at the last tick.</param>
    BtStatus Tick(ref Turn turn, int number, bool fresh)
    {
        ref readonly var node = ref nodes[number];
        ref uint slot = ref turn.Tree.Slots[Math.Min((int)node.Slot, MostSlots - 1)];
        int child = number + 1;
        switch (node.Kind)
        {
            case BtKind.Sequence: return Sequence(ref turn, number, ref slot, fresh);
            case BtKind.Selector: return Selector(ref turn, number, ref slot, fresh);
            case BtKind.Parallel: return Parallel(ref turn, number, ref slot, fresh);
            case BtKind.Condition:
                if (node.Leaf(number)) return Holds(ref turn, in node) ? BtStatus.Success : BtStatus.Failure;
                if (!fresh && (node.Abort & BtAbort.Self) == 0) return Tick(ref turn, child, false);
                if (Holds(ref turn, in node)) return Tick(ref turn, child, fresh);
                if (!fresh) GiveUp(ref turn, child);
                return BtStatus.Failure;
            case BtKind.Chance:
                if (fresh && Draw(ref turn.Tree, 0, 1) >= node.A) return BtStatus.Failure;
                return node.Leaf(number) ? BtStatus.Success : Tick(ref turn, child, fresh);
            case BtKind.Action:
            {
                ref var memory = ref Unsafe.As<uint, BtMemory>(ref slot);
                if (fresh) memory = default;
                var leaf = LeafOf(ref turn, in node, ref memory, fresh);
                return library.Actions[node.Function].Run(turn.World, turn.Entity, ref leaf);
            }
            case BtKind.Wait:
                if (fresh) slot = turn.Tree.Clock + Units(Seconds(in node, ref turn.Tree));
                return Reached(turn.Tree.Clock, slot) ? BtStatus.Success : BtStatus.Running;
            case BtKind.Invert:
            {
                var status = Tick(ref turn, child, fresh);
                return status == BtStatus.Running ? status : status == BtStatus.Success ? BtStatus.Failure : BtStatus.Success;
            }
            case BtKind.Succeed: return Tick(ref turn, child, fresh) == BtStatus.Running ? BtStatus.Running : BtStatus.Success;
            case BtKind.Fail: return Tick(ref turn, child, fresh) == BtStatus.Running ? BtStatus.Running : BtStatus.Failure;
            case BtKind.Repeat:
            {
                // (the top bit: the child ended at the last tick and begins again)
                const uint Again = 1u << 31;
                bool again = !fresh && (slot & Again) != 0;
                if (fresh) slot = 0; else slot &= ~Again;
                var status = Tick(ref turn, child, fresh || again);
                if (status == BtStatus.Running) return status;
                slot++;
                if (node.Until == BtUntil.Success && status == BtStatus.Success || node.Until == BtUntil.Failure && status == BtStatus.Failure) return BtStatus.Success;
                // (its rounds are up without what it waited for)
                if (node.Count > 0 && slot >= node.Count) return node.Until == BtUntil.Never ? BtStatus.Success : BtStatus.Failure;
                slot |= Again;
                return BtStatus.Running;
            }
            case BtKind.Cooldown:
            {
                if (fresh && !Reached(turn.Tree.Clock, turn.Tree.Slots[node.Kept])) return BtStatus.Failure;
                var status = Tick(ref turn, child, fresh);
                if (status != BtStatus.Running) turn.Tree.Slots[node.Kept] = turn.Tree.Clock + Units(Seconds(in node, ref turn.Tree));
                return status;
            }
            case BtKind.Timeout:
                if (fresh) slot = turn.Tree.Clock + Units(node.A);
                else if (Reached(turn.Tree.Clock, slot)) { GiveUp(ref turn, child); return BtStatus.Failure; }
                return Tick(ref turn, child, fresh);
            default: throw new InvalidOperationException(node.Kind.ToString());
        }
    }

    BtStatus Sequence(ref Turn turn, int number, ref uint slot, bool fresh)
    {
        int end = nodes[number].End, at = fresh ? number + 1 : (int)slot;
        if (!fresh)
            // What it came past to get here has to hold still, where it says so.
            for (int c = number + 1; c < at; c = nodes[c].End)
            {
                ref readonly var before = ref nodes[c];
                if (before.Kind != BtKind.Condition || (before.Abort & BtAbort.Self) == 0 || !before.Leaf(c) || Holds(ref turn, in before)) continue;
                GiveUp(ref turn, at);
                return BtStatus.Failure;
            }
        for (; at < end; at = nodes[at].End, fresh = true)
        {
            slot = (uint)at;
            var status = Tick(ref turn, at, fresh);
            if (status != BtStatus.Success) return status;
        }
        return BtStatus.Success;
    }

    BtStatus Selector(ref Turn turn, int number, ref uint slot, bool fresh)
    {
        int end = nodes[number].End, at = fresh ? number + 1 : (int)slot;
        if (!fresh)
            for (int c = number + 1; c < at; c = nodes[c].End)
                if (Wants(ref turn, c))
                {
                    GiveUp(ref turn, at);
                    at = c;
                    fresh = true;
                }
        for (; at < end; at = nodes[at].End, fresh = true)
        {
            slot = (uint)at;
            var status = Tick(ref turn, at, fresh);
            if (status != BtStatus.Failure) return status;
        }
        return BtStatus.Failure;
    }

    /// <summary>A branch not running is guarded by conditions that take over from lower ones, and they hold.</summary>
    bool Wants(ref Turn turn, int number)
    {
        ref readonly var node = ref nodes[number];
        switch (node.Kind)
        {
            case BtKind.Condition: return (node.Abort & BtAbort.Lower) != 0 && Holds(ref turn, in node);
            case BtKind.Sequence:
            {
                bool takes = false;
                for (int c = number + 1; c < node.End; c = nodes[c].End)
                {
                    ref readonly var guard = ref nodes[c];
                    if (guard.Kind != BtKind.Condition) break;
                    takes |= (guard.Abort & BtAbort.Lower) != 0;
                    if (!Holds(ref turn, in guard)) return false;
                    if (!guard.Leaf(c)) break;
                }
                return takes;
            }
            case BtKind.Cooldown: return Reached(turn.Tree.Clock, turn.Tree.Slots[node.Kept]) && Wants(ref turn, number + 1);
            case BtKind.Timeout: case BtKind.Repeat: case BtKind.Succeed: case BtKind.Fail: return Wants(ref turn, number + 1);
            default: return false;
        }
    }

    BtStatus Parallel(ref Turn turn, int number, ref uint slot, bool fresh)
    {
        // (a bit for each child that is done, and above them one for each that succeeded)
        if (fresh) slot = 0;
        ref readonly var node = ref nodes[number];
        uint state = slot;
        int count = 0, bit = 0;
        for (int c = number + 1; c < node.End; c = nodes[c].End, bit++)
        {
            count++;
            if ((state & 1u << bit) != 0) continue;
            var status = Tick(ref turn, c, fresh);
            if (status == BtStatus.Running) continue;
            state |= 1u << bit;
            if (status == BtStatus.Success) state |= 1u << bit + 16;
        }
        slot = state;
        int done = System.Numerics.BitOperations.PopCount(state & 0xFFFF), good = System.Numerics.BitOperations.PopCount(state >> 16), needed = node.Count > 0 ? Math.Min(node.Count, count) : count;
        if (good < needed && good + count - done >= needed) return BtStatus.Running;
        GiveUp(ref turn, number);
        return good >= needed ? BtStatus.Success : BtStatus.Failure;
    }

    bool Holds(ref Turn turn, in Node node)
    {
        BtMemory none = default;
        var leaf = LeafOf(ref turn, in node, ref none, true);
        bool holds = library.Conditions[node.Function](turn.World, turn.Entity, ref leaf) != node.Not;
        if (node.Hold <= 0) return holds;
        ref uint until = ref turn.Tree.Slots[node.Kept];
        if (holds) until = turn.Tree.Clock + Units(node.Hold);
        return holds || !Reached(turn.Tree.Clock, until);
    }

    static BtLeaf LeafOf(ref Turn turn, in Node node, ref BtMemory memory, bool first) => new()
    {
        Args = ref node.Args, Memory = ref memory, First = first, Step = turn.Step, Commands = turn.Commands, Tree = ref turn.Tree,
    };

    /// <summary>Tells what runs in a running branch that it is given up.</summary>
    void GiveUp(ref Turn turn, int number)
    {
        ref readonly var node = ref nodes[number];
        ref uint slot = ref turn.Tree.Slots[Math.Min((int)node.Slot, MostSlots - 1)];
        switch (node.Kind)
        {
            case BtKind.Sequence: case BtKind.Selector: GiveUp(ref turn, (int)slot); break;
            case BtKind.Parallel:
                int bit = 0;
                for (int c = number + 1; c < node.End; c = nodes[c].End, bit++) if ((slot & 1u << bit) == 0) GiveUp(ref turn, c);
                break;
            case BtKind.Action:
                if (library.Actions[node.Function].GiveUp is not { } told) break;
                var leaf = LeafOf(ref turn, in node, ref Unsafe.As<uint, BtMemory>(ref slot), false);
                told(turn.World, turn.Entity, ref leaf);
                break;
            case BtKind.Repeat: if ((slot & 1u << 31) == 0) GiveUp(ref turn, number + 1); break;
            case BtKind.Cooldown:
                turn.Tree.Slots[node.Kept] = turn.Tree.Clock + Units(Seconds(in node, ref turn.Tree));
                GiveUp(ref turn, number + 1);
                break;
            case BtKind.Wait: break;
            default: if (!node.Leaf(number)) GiveUp(ref turn, number + 1); break;
        }
    }

    /// <summary>What runs, from the root down, for a log or a debug line (it makes a text each time).</summary>
    public string Running(in BehaviorTree tree)
    {
        if (tree.Status != BtStatus.Running) return Name + ": " + tree.Status;
        var line = new System.Text.StringBuilder(Name);
        Say(0, in tree, line);
        return line.ToString();
    }

    void Say(int number, in BehaviorTree tree, System.Text.StringBuilder line)
    {
        ref readonly var node = ref nodes[number];
        uint slot = tree.Slots[Math.Min((int)node.Slot, MostSlots - 1)];
        line.Append(" > ").Append(node.Kind);
        if (names[number].Length > 0) line.Append(' ').Append(names[number]);
        if (node.Kind is BtKind.Sequence or BtKind.Selector) Say((int)slot, in tree, line);
        else if (node.Kind == BtKind.Parallel)
        {
            int bit = 0;
            line.Append(" (");
            for (int c = number + 1; c < node.End; c = nodes[c].End, bit++) if ((slot & 1u << bit) == 0) Say(c, in tree, line);
            line.Append(" )");
        }
        else if (!node.Leaf(number)) Say(number + 1, in tree, line);
    }
}

/// <summary>
/// The game's conditions and actions by name, its trees and the keys of the blackboard. A service of the world, filled at
/// setup: conditions and actions first (static functions; one that captures works but is not safe on several threads), then
/// the trees. Keys and trees are numbered as they come, so every machine that shares state has to add the same in the same order.
/// </summary>
public sealed class BtLibrary
{
    public const string Extension = ".tree.json";
    readonly Dictionary<string, int> conditionNumbers = new(StringComparer.Ordinal), actionNumbers = new(StringComparer.Ordinal), treeNumbers = new(StringComparer.Ordinal), keys = new(StringComparer.Ordinal);
    readonly Dictionary<string, BtSpec> specs = new(StringComparer.Ordinal);
    readonly List<BtTree> trees = [];
    internal BtCondition[] Conditions = [];
    internal (BtAction Run, BtGiveUp GiveUp)[] Actions = [];

    /// <summary>Seconds since the last tick: whoever owns the world sets it before it ticks.</summary>
    public float Step;

    /// <summary>With the ones every game needs: Has, IsAbove and IsBelow (a key, and A) as conditions; Forget and Put (a key, and A) as actions.</summary>
    public BtLibrary()
    {
        Condition("Has", static (EcsWorld world, int entity, ref BtLeaf leaf) => world.Have<BtBoard>(entity) && BtBoard.Has(in world.Get<BtBoard>(entity), leaf.Args.Key));
        Condition("IsAbove", static (EcsWorld world, int entity, ref BtLeaf leaf) => Read(world, entity, leaf.Args.Key, out float value) && value > leaf.Args.A);
        Condition("IsBelow", static (EcsWorld world, int entity, ref BtLeaf leaf) => Read(world, entity, leaf.Args.Key, out float value) && value < leaf.Args.A);
        Action("Forget", static (EcsWorld world, int entity, ref BtLeaf leaf) => { if (world.Have<BtBoard>(entity)) BtBoard.Clear(ref world.Get<BtBoard>(entity), leaf.Args.Key); return BtStatus.Success; });
        Action("Put", static (EcsWorld world, int entity, ref BtLeaf leaf) =>
        {
            if (!world.Have<BtBoard>(entity)) return BtStatus.Failure;
            BtBoard.Put(ref world.Get<BtBoard>(entity), leaf.Args.Key, leaf.Args.A);
            return BtStatus.Success;
        });

        static bool Read(EcsWorld world, int entity, int key, out float value)
        {
            value = 0;
            if (!world.Have<BtBoard>(entity)) return false;
            ref readonly var board = ref world.Get<BtBoard>(entity);
            if (!BtBoard.Has(in board, key)) return false;
            value = BtBoard.Number(in board, key);
            return true;
        }
    }

    public BtLibrary Condition(string name, BtCondition condition) { conditionNumbers[name] = Conditions.Length; Conditions = [.. Conditions, condition]; return this; }
    /// <param name="giveUp">Called when it is given up while it runs; not when it ends by itself.</param>
    public BtLibrary Action(string name, BtAction action, BtGiveUp giveUp = null) { actionNumbers[name] = Actions.Length; Actions = [.. Actions, (action, giveUp)]; return this; }

    internal int ConditionNumber(string name) => conditionNumbers.TryGetValue(name, out int n) ? n : throw new InvalidDataException($"no condition {name} is registered");
    internal int ActionNumber(string name) => actionNumbers.TryGetValue(name, out int n) ? n : throw new InvalidDataException($"no action {name} is registered");
    internal BtSpec SpecOf(string name) => specs.GetValueOrDefault(name);

    /// <summary>A key's place on the blackboard; a new one gets the next.</summary>
    public int Key(string name)
    {
        if (keys.TryGetValue(name, out int key)) return key;
        if (keys.Count == BtBoard.Size) throw new InvalidDataException($"the blackboard holds {BtBoard.Size} keys: there is no place for {name}");
        return keys[name] = keys.Count;
    }

    /// <summary>Adds a tree and returns its number; one of that name is replaced and keeps its number (entities in it have to be restarted). Trees it names have to be there.</summary>
    public int Add(string name, BtSpec root)
    {
        var before = SpecOf(name);
        specs[name] = root;
        BtTree tree;
        try { tree = new BtTree(this, name, root); }
        catch (InvalidDataException) { if (before != null) specs[name] = before; else specs.Remove(name); throw; }
        if (treeNumbers.TryGetValue(name, out int number)) { trees[number] = tree; return number; }
        treeNumbers[name] = number = trees.Count;
        trees.Add(tree);
        return number;
    }

    /// <summary>Adds every <c>*.tree.json</c> of a folder and those in it: <c>Guards/patrol.tree.json</c> is <c>Guards/patrol</c>.</summary>
    public BtLibrary Load(string folder)
    {
        var names = Directory.GetFiles(folder, "*" + Extension, SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')[..^Extension.Length]).ToArray();
        Array.Sort(names, StringComparer.Ordinal);
        // (all are known before the first is made: one may name another that comes after it)
        foreach (var name in names) specs[name] = BtSpec.Parse(File.ReadAllText(Path.Combine(folder, name + Extension)), name);
        foreach (var name in names) Add(name, specs[name]);
        return this;
    }

    public int Find(string name) => treeNumbers.TryGetValue(name, out int n) ? n : throw new KeyNotFoundException($"no behaviour tree {name}");
    public BtTree this[int tree] => trees[tree];
    public int Count => trees.Count;

    /// <summary>Gives an entity a tree, in place of the one it has (what runs in that is given up).</summary>
    public void Start(EcsWorld world, int entity, string tree, float interval = 0, uint seed = 0)
    {
        int number = Find(tree);
        if (world.Have<BehaviorTree>(entity)) Stop(world, entity);
        // (with an interval they begin spread over it, not all in one tick)
        world.GetOrAddComponent<BehaviorTree>(entity) = new BehaviorTree { Tree = number, Interval = interval, Seed = seed, Since = interval * (Utility.Noise((uint)entity, 0) * .5f + .5f) };
    }

    /// <summary>Gives up what runs in an entity's tree; at its next tick it begins at the root.</summary>
    public void Stop(EcsWorld world, int entity, EntityCommandBuffer commands = null)
    {
        ref var tree = ref world.Get<BehaviorTree>(entity);
        trees[tree.Tree].Stop(world, entity, ref tree, commands);
    }

    /// <summary>One tick of an entity's tree, for a game that ticks them itself.</summary>
    public BtStatus Tick(EcsWorld world, int entity, float step, EntityCommandBuffer commands = null)
    {
        ref var tree = ref world.Get<BehaviorTree>(entity);
        return trees[tree.Tree].Tick(world, entity, ref tree, step, commands);
    }
}

/// <summary>
/// Ticks every <see cref="BehaviorTree"/>, a batch at a time, and gives entities with a <see cref="BehaviorTreeRef"/> theirs.
/// Needs the world's <see cref="BtLibrary"/>. The rules of batch systems hold for the conditions and actions: they write
/// components of their own entity, read what no batch writes, and leave everything else to <see cref="BtLeaf.Commands"/>.
/// </summary>
[System(ESystemCategory.FixedUpdate | ESystemCategory.Update)]
public sealed class BehaviorTreeSystem : EcsBatchSystem
{
    readonly BtLibrary library;
    readonly EcsFilter trees, waiting;
    readonly ComponentsPool<BehaviorTree> pool;
    readonly List<int> fresh = [];
    readonly EcsWorld world;

    public BehaviorTreeSystem(EcsWorld world)
    {
        this.world = world;
        library = world.Service<BtLibrary>();
        trees = world.Filter().With<BehaviorTree>().Build();
        waiting = world.Filter().With<BehaviorTreeRef>().Without<BehaviorTree>().Build();
        pool = world.GetComponentsPool<BehaviorTree>();
    }

    public override EcsFilter Entities => trees;
    /// <summary>It adds components before its batches.</summary>
    public override bool JoinsGroup => false;

    public override bool Begin(EcsWorld world)
    {
        fresh.Clear();
        foreach (int id in waiting) fresh.Add(id);
        foreach (int id in fresh)
        {
            var asked = world.Get<BehaviorTreeRef>(id);
            library.Start(world, id, asked.Tree.ToString(), asked.Interval);
        }
        return true;
    }

    public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands)
    {
        foreach (int id in batch)
        {
            ref var tree = ref pool[id];
            float step = library.Step;
            if (tree.Interval > 0)
            {
                // (Since is the most a float holds after Restart: then it is ticked at once, as for one interval)
                float since = tree.Since + step;
                if (since < tree.Interval) { tree.Since = since; continue; }
                step = Math.Min(since, tree.Interval + library.Step);
                tree.Since = 0;
            }
            library[tree.Tree].Tick(world, id, ref tree, step, commands);
        }
    }
}
