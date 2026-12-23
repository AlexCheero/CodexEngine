using CodexECS;
using CodexEngine.AI;
using CodexEngine.Runtime.Entities;
using static CodexEngine.AI.BtSpec;

namespace CodexEngine.Tests;

/// <summary>What the trees under test read and write.</summary>
public struct BtProbe : IComponent
{
    public bool A, B;
    /// <summary>What was done, a digit each: the newest last.</summary>
    public long Log;
    public int GivenUp;
}

/// <summary>Behaviour trees: what each node comes to, who takes over from whom, and that the state is all in the component.</summary>
static class BehaviorTreeTests
{
    /// <summary>One entity with a tree; the action "Log" writes the digit A and is busy for B ticks, then succeeds or (Text "fail") fails.</summary>
    sealed class Bench
    {
        public readonly EcsWorld World = new();
        public readonly BtLibrary Library = new();
        public readonly int Id;

        public Bench(BtSpec root)
        {
            Library.Condition("A", static (EcsWorld world, int id, ref BtLeaf _) => world.Get<BtProbe>(id).A);
            Library.Condition("B", static (EcsWorld world, int id, ref BtLeaf _) => world.Get<BtProbe>(id).B);
            Library.Action("Log", static (EcsWorld world, int id, ref BtLeaf leaf) =>
            {
                if (leaf.First) { ref long log = ref world.Get<BtProbe>(id).Log; log = log * 10 + (long)leaf.Args.A; }
                if (leaf.Memory.Whole++ < leaf.Args.B) return BtStatus.Running;
                return leaf.Args.Text == "fail" ? BtStatus.Failure : BtStatus.Success;
            }, static (EcsWorld world, int id, ref BtLeaf leaf) => world.Get<BtProbe>(id).GivenUp += (int)leaf.Args.A);
            Library.Add("test", root);
            Id = World.Create();
            World.Add(Id, new BtProbe());
            Library.Start(World, Id, "test", seed: 7);
        }

        public ref BtProbe Probe => ref World.Get<BtProbe>(Id);
        public BtStatus Tick(float step = .5f) => Library.Tick(World, Id, step);
        public void Expect(BtStatus status, long log, string what, float step = .5f)
        {
            var came = Tick(step);
            Check.That(came == status && Probe.Log == log, $"{what}: {came}, {Probe.Log} (expected {status}, {log})");
        }
    }

    const BtStatus Failure = BtStatus.Failure, Success = BtStatus.Success, Running = BtStatus.Running;
    static BtSpec Log(int digit, int ticks = 0, bool fails = false) => Do("Log", a: digit, b: ticks, text: fails ? "fail" : "");

    [Test]
    public static void SequenceGoesOnWhereItWas()
    {
        var bench = new Bench(Sequence(Log(1), Log(2, 1), Log(3)));
        bench.Expect(Running, 12, "waits for the second");
        bench.Expect(Success, 123, "and does not do the first again");
        bench.Expect(Running, 12312, "then from the start");
        bench = new Bench(Sequence(Log(1), Log(2, 0, true), Log(3)));
        bench.Expect(Failure, 12, "stops at the first that fails");
    }

    [Test]
    public static void SelectorTakesTheFirstThatDoes()
    {
        var bench = new Bench(Selector(Log(1, 0, true), Log(2), Log(3)));
        bench.Expect(Success, 12, "the second");
        bench = new Bench(Selector(Log(1, 0, true), Log(2, 0, true)));
        bench.Expect(Failure, 12, "none does");
    }

    [Test]
    public static void HigherBranchTakesOver()
    {
        foreach (var guarded in new[] { If("A", Log(1, 9), BtAbort.Lower), Sequence(If("A", abort: BtAbort.Lower), Log(1, 9)) })
        {
            var bench = new Bench(Selector(guarded, Log(2, 9)));
            bench.Expect(Running, 2, "the lower one, A does not hold");
            bench.Probe.A = true;
            bench.Expect(Running, 21, "A holds: the higher one");
            Check.That(bench.Probe.GivenUp == 2, "the lower one was told");
            bench.Probe.A = false;
            bench.Expect(Running, 21, "it says nothing of giving itself up");
        }
        var without = new Bench(Selector(If("A", Log(1, 9)), Log(2, 9)));
        without.Tick();
        without.Probe.A = true;
        without.Expect(Running, 2, "without Abort nothing is interrupted");
    }

    [Test]
    public static void GuardGivesUpItself()
    {
        foreach (var guarded in new[] { If("A", Log(1, 9), BtAbort.Self), Sequence(If("A", abort: BtAbort.Self), Log(1, 9)) })
        {
            var bench = new Bench(Selector(guarded, Log(2, 9)));
            bench.Probe.A = true;
            bench.Expect(Running, 1, "A holds");
            bench.Probe.A = false;
            bench.Expect(Running, 12, "no more");
            Check.That(bench.Probe.GivenUp == 1, "told");
        }
    }

    [Test]
    public static void HoldOutlastsItsCondition()
    {
        var bench = new Bench(If("A", hold: 1));
        bench.Expect(Failure, 0, "never held");
        bench.Probe.A = true;
        bench.Expect(Success, 0, "holds");
        bench.Probe.A = false;
        bench.Expect(Success, 0, "half a second on");
        bench.Expect(Failure, 0, "a second on");
    }

    [Test]
    public static void Decorators()
    {
        Check.That(new Bench(Invert(Log(1))).Tick() == Failure && new Bench(Succeed(Log(1, 0, true))).Tick() == Success && new Bench(Fail(Log(1))).Tick() == Failure, "turned round");
        var bench = new Bench(Repeat(Log(1), 3));
        bench.Expect(Running, 1, "one"); bench.Expect(Running, 11, "two"); bench.Expect(Success, 111, "three times");
        bench = new Bench(Repeat(Log(1, 0, true), 0, BtUntil.Failure));
        bench.Expect(Success, 1, "until it fails");
        bench = new Bench(Selector(Cooldown(Log(1), 1), Log(2)));
        bench.Expect(Success, 1, "at first"); bench.Expect(Success, 12, "cools down"); bench.Expect(Success, 121, "a second later");
        bench = new Bench(Selector(Timeout(Log(1, 9), 1), Log(2)));
        bench.Expect(Running, 1, "in time"); bench.Expect(Running, 1, "in time still"); bench.Expect(Success, 12, "too long");
        Check.That(bench.Probe.GivenUp == 1, "told");
        bench = new Bench(Sequence(Wait(1), Log(1)));
        bench.Expect(Running, 0, "waits"); bench.Expect(Running, 0, "waits still"); bench.Expect(Success, 1, "waited");
    }

    [Test]
    public static void ParallelCounts()
    {
        var bench = new Bench(Parallel(0, Log(1, 1), Log(2)));
        bench.Expect(Running, 12, "one of two"); bench.Expect(Success, 12, "both, and neither twice");
        bench = new Bench(Parallel(1, Log(1, 9), Log(2, 1)));
        bench.Tick();
        bench.Expect(Success, 12, "one is enough");
        Check.That(bench.Probe.GivenUp == 1, "the other is given up");
        bench = new Bench(Parallel(0, Log(1, 9), Log(2, 0, true)));
        bench.Expect(Failure, 12, "all cannot any more");
        Check.That(bench.Probe.GivenUp == 1, "nor need the other go on");
    }

    [Test]
    public static void SnapshotGoesOnTheSame()
    {
        var bench = new Bench(Repeat(Selector(Chance(.4f, Log(1, 2)), Sequence(Wait(.1f, 2), Log(2)), Log(3))));
        for (int i = 0; i < 5; i++) bench.Tick(.1f);
        var tree = bench.World.Get<BehaviorTree>(bench.Id); var probe = bench.Probe;
        for (int i = 0; i < 40; i++) bench.Tick(.1f);
        long log = bench.Probe.Log;
        bench.World.Get<BehaviorTree>(bench.Id) = tree; bench.Probe = probe;
        for (int i = 0; i < 40; i++) bench.Tick(.1f);
        Check.That(bench.Probe.Log == log, "from the component alone, the same again");
    }

    [Test]
    public static void FilesSubtreesAndProblems()
    {
        var spec = Parse("""{ "Kind": "Selector", "Children": [ { "Kind": "Condition", "Name": "A", "Abort": "Both", "Hold": 0.5, "Child": { "Kind": "Tree", "Name": "part" } }, { "Kind": "Wait", "A": 1, "B": 2 } ] }""");
        Check.That(Parse(spec.Write()).Write() == spec.Write(), "written as read");
        var bench = new Bench(Log(1));
        bench.Library.Add("part", Log(5));
        bench.Library.Add("test", spec);
        bench.Probe.A = true;
        bench.Expect(Success, 5, "the tree inside");
        string Wrong(Action what) { try { what(); return null; } catch (InvalidDataException e) { return e.Message; } }
        Check.That(Wrong(() => bench.Library.Add("x", Do("Nothing")))?.Contains("Nothing") == true, "an action nobody registered");
        Check.That(Wrong(() => bench.Library.Add("part", Tree("part"))) != null, "a tree inside itself");
        Check.That(Wrong(() => bench.Library.Add("x", Parallel(0, Enumerable.Range(0, 16).Select(_ => Sequence(Log(1))).ToArray()))) != null, "more than an entity remembers");
        Check.That(Wrong(() => Parse("""{ "Kind": "Wait", "Seconds": 1 }""")) != null, "a field that is not there");
    }

    [Test]
    public static void BoardAndSystem()
    {
        var bench = new Bench(Selector(If("Has", Do("Forget", "target"), key: "target"), Log(1)));
        bench.World.Add(bench.Id, new BtBoard());
        int key = bench.Library.Key("target");
        BtBoard.Put(ref bench.World.Get<BtBoard>(bench.Id), key, bench.World.GetById(bench.Id));
        Check.That(BtBoard.EntityAt(in bench.World.Get<BtBoard>(bench.Id), key).Equals(bench.World.GetById(bench.Id)), "an entity put there");
        bench.World.SetService(bench.Library);
        int other = bench.World.Create();
        bench.World.Add(other, new BehaviorTreeRef { Tree = "test", Interval = 1 });
        bench.World.Add(other, new BtProbe());
        var system = new BehaviorTreeSystem(bench.World);
        bench.Library.Step = .25f;
        system.Tick(bench.World);
        Check.That(!BtBoard.Has(in bench.World.Get<BtBoard>(bench.Id), key) && bench.Probe.Log == 0, "forgotten");
        for (int i = 0; i < 7; i++) system.Tick(bench.World);
        Check.That(bench.Probe.Log == 1111111, "every tick");
        Check.That(bench.World.Get<BtProbe>(other).Log == 11, "twice in two seconds");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) system.Tick(bench.World);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(bytes == 0, $"{bytes} bytes in 100 ticks");
    }
}
