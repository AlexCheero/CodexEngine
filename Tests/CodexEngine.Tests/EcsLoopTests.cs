using System.Numerics;
using CodexECS;
using CodexEngine.Tools;

namespace CodexEngine.Tests;

struct Loop1 : IComponent { public long V; } struct Loop2 : IComponent { public int V; } struct Loop3 : IComponent { public Vector3 V; }
struct Loop4 : IComponent { public short V; } struct Loop5 : IComponent { public double V; } struct Loop6 : IComponent { public byte V; } struct LoopNot : IComponent { }

/// <summary>Every way to walk a filter sees the same entities and the same components: the typed loops that Tools/EcsCodeGen writes.</summary>
static class EcsLoopTests
{
    struct Sum1 : IForEach<Loop1> { public long Sum; public int Seen, Last; public void Run(int id, ref Loop1 a) { Check.That(id > Last, "in order"); Last = id; Seen++; Sum += a.V; a.V += 1; } }
    struct Read1 : IForEachRead1<Loop1> { public long Sum; public void Run(int id, in Loop1 a) => Sum += a.V * id; }
    struct Two : IForEach<Loop1, Loop2> { public int Add; public void Run(int id, ref Loop1 a, ref Loop2 b) { a.V += b.V * Add; b.V++; } }
    struct TwoRead1 : IForEachRead1<Loop1, Loop2> { public int Times; public void Run(int id, ref Loop1 a, in Loop2 b) => a.V += b.V * Times + id; }
    struct TwoRead2 : IForEachRead2<Loop1, Loop2> { public long Sum; public void Run(int id, in Loop1 a, in Loop2 b) => Sum += a.V ^ b.V; }
    struct Three : IForEachRead2<Loop1, Loop2, Loop3> { public void Run(int id, ref Loop1 a, in Loop2 b, in Loop3 c) => a.V = b.V + (long)c.V.X; }
    struct Four : IForEachRead1<Loop1, Loop2, Loop3, Loop4> { public void Run(int id, ref Loop1 a, ref Loop2 b, ref Loop3 c, in Loop4 d) { a.V = d.V; b.V = -d.V; c.V.Y = d.V; } }
    struct FourAll : IForEach<Loop1, Loop2, Loop3, Loop4> { public void Run(int id, ref Loop1 a, ref Loop2 b, ref Loop3 c, ref Loop4 d) { d.V = (short)(a.V + b.V + c.V.Z); } }
    struct Fails : IForEach<Loop1> { public int Left; public void Run(int id, ref Loop1 a) { if (--Left == 0) throw new InvalidOperationException("stop"); } }

    // Full pages, pages with holes and pages without a match.
    static (EcsWorld World, EcsFilter Filter, List<int> Ids) Mixed(bool holes = true)
    {
        var world = new EcsWorld(); var ids = new List<int>(); var random = new Random(8);
        for (int i = 0; i < 1500; i++)
        {
            int id = world.Create(); bool full = i < 300 || i >= 900 || !holes;
            world.Add(id, new Loop1 { V = id }); world.Add(id, new Loop2 { V = id * 3 }); world.Add(id, new Loop3 { V = new(id, 1, 2) }); world.Add(id, new Loop4 { V = (short)id }); world.Add(id, new Loop5 { V = id / 2.0 });
            if (full || i >= 600 && random.Next(3) == 0) { world.Add(id, new Loop6 { V = (byte)id }); if (holes && i % 97 == 0) world.Add<LoopNot>(id); else ids.Add(id); }
        }
        return (world, world.Filter().With<Loop1>().With<Loop2>().With<Loop3>().With<Loop4>().With<Loop5>().With<Loop6>().Without<LoopNot>().Build(), ids);
    }

    [Test]
    public static void StructJobsSeeWhatALoopSees()
    {
        foreach (bool holes in new[] { true, false })
        {
            var (world, filter, ids) = Mixed(holes); var one = world.GetComponentsPool<Loop1>(); var two = world.GetComponentsPool<Loop2>(); var three = world.GetComponentsPool<Loop3>(); var four = world.GetComponentsPool<Loop4>();
            var sum = new Sum1 { Sum = 5 }; filter.ForEach(one, ref sum);
            Check.That(sum.Sum == 5 + ids.Sum(i => (long)i) && sum.Seen == ids.Count && sum.Last == ids[^1], "a job keeps what it adds up");
            Check.That(Enumerable.Range(1, 1500).All(id => one[id].V == (ids.Contains(id) ? id + 1 : id)), "only the filter's entities are written");
            var read = new Read1(); filter.ForEach(one.AsReader(), ref read); Check.That(read.Sum == ids.Sum(i => (i + 1L) * i), "reading");
            var both = new Two { Add = 2 }; filter.ForEach(one, two, ref both); Check.That(ids.All(i => one[i].V == i + 1 + i * 6 && two[i].V == i * 3 + 1), "two");
            var by = new TwoRead1 { Times = 1 }; foreach (int i in ids) one[i].V = 0; filter.ForEach(one, two.AsReader(), ref by); Check.That(ids.All(i => one[i].V == i * 3 + 1 + i), "one from the other");
            var xor = new TwoRead2(); filter.ForEach(one.AsReader(), two.AsReader(), ref xor); Check.That(xor.Sum == ids.Sum(i => one[i].V ^ two[i].V), "both read");
            var threeOf = new Three(); filter.ForEach(one, two.AsReader(), three.AsReader(), ref threeOf); Check.That(ids.All(i => one[i].V == two[i].V + i), "three");
            var fourOf = new Four(); filter.ForEach(one, two, three, four.AsReader(), ref fourOf); Check.That(ids.All(i => one[i].V == i && two[i].V == -i && three[i].V == new Vector3(i, i, 2)), "four");
            var all = new FourAll(); filter.ForEach(one, two, three, four, ref all); Check.That(ids.All(i => four[i].V == 2), "four written");
        }
    }

    [Test]
    public static void AStructJobByBatchesIsTheWholeLoop()
    {
        var (world, filter, ids) = Mixed(); var one = world.GetComponentsPool<Loop1>(); long sum = 0; int seen = 0;
        for (int b = 0; b < filter.BatchCount(2); b++) { var part = new Sum1(); filter.BatchAt(b, 2).ForEach(one, ref part); sum += part.Sum; seen += part.Seen; Check.That(!world.IsLocked, "a batch takes no lock"); }
        Check.That(sum == ids.Sum(i => (long)i) && seen == ids.Count, "in parts");
        using var jobs = new JobScheduler(3); world.Jobs = jobs; long total = 0;
        filter.ScheduleParallel(batch => { var part = new Sum1(); batch.ForEach(one, ref part); Interlocked.Add(ref total, part.Sum); }, 1).Complete();
        Check.That(total == ids.Sum(i => i + 1L), "on several threads");
    }

    [Test]
    public static void AStructJobThatThrowsLeavesTheWorldOpen()
    {
        var (world, filter, _) = Mixed(); var fails = new Fails { Left = 70 }; bool thrown = false;
        try { filter.ForEach(world.GetComponentsPool<Loop1>(), ref fails); } catch (InvalidOperationException) { thrown = true; }
        Check.That(thrown && !world.IsLocked && fails.Left == 70, "unlocked, and the caller's job as it was");
    }

    [Test]
    public static void StructJobsAllocateNothing()
    {
        var (world, filter, _) = Mixed(); var one = world.GetComponentsPool<Loop1>(); var two = world.GetComponentsReader<Loop2>(); var job = new TwoRead1 { Times = 1 };
        for (int i = 0; i < 3; i++) filter.ForEach(one, two, ref job);
        long before = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 100; i++) filter.ForEach(one, two, ref job);
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "no box, no closure");
    }

    [Test]
    public static void RowsOfEveryWidthSeeTheSame()
    {
        var (world, filter, ids) = Mixed(); var seen = new List<int>();
        void Whole(string what) { Check.That(seen.SequenceEqual(ids), what); seen.Clear(); }
        foreach (var r in filter.Rows<Loop1>()) { seen.Add(r.Id); Check.That(r.Item1.V == r.Id && r.Entity.Equals(world.GetById(r.Id)), "1"); } Whole("one");
        foreach (var r in filter.Rows<Loop1, Loop2>()) { seen.Add(r.Id); Check.That(r.Item2.V == r.Id * 3 && r.Entity.GetId() == r.Id, "2"); } Whole("two");
        foreach (var r in filter.Rows<Loop1, Loop2, Loop3>()) { seen.Add(r.Id); Check.That(r.Item1.V == r.Id && r.Item3.V.X == r.Id && r.Entity.GetId() == r.Id, "3"); } Whole("three");
        foreach (var r in filter.Rows<Loop1, Loop2, Loop3, Loop4>()) { seen.Add(r.Id); Check.That(r.Item4.V == r.Id && r.Entity.GetId() == r.Id, "4"); } Whole("four");
        foreach (var r in filter.Rows<Loop1, Loop2, Loop3, Loop4, Loop5>()) { seen.Add(r.Id); Check.That(r.Item5.V == r.Id / 2.0 && r.Entity.GetId() == r.Id, "5"); } Whole("five");
        foreach (var r in filter.Rows<Loop1, Loop2, Loop3, Loop4, Loop5, Loop6>()) { seen.Add(r.Id); r.Item6.V++; Check.That(r.Item6.V == (byte)(r.Id + 1) && r.Item1.V == r.Id && r.Entity.GetId() == r.Id, "6"); } Whole("six");
        int pairs = 0; var rows = filter.Rows<Loop1>(); foreach (var a in rows) { if (a.Id > 3) break; foreach (var b in rows) pairs++; }
        Check.That(pairs == ids.Count(i => i <= 3) * ids.Count && !world.IsLocked && rows.Filter == filter && filter.Rows<Loop1>() == rows, "one loop in another, and out of it early");
    }

    [Test]
    public static void ADistributedViewComesRound()
    {
        var (world, filter, ids) = Mixed(); var view = filter.GetDistributedView(100); var seen = new List<int>();
        for (int turn = 0; turn < ids.Count / 100 + 1; turn++) { int n = 0; foreach (int id in view) { seen.Add(id); n++; } Check.That(n == 100 && !world.IsLocked, "a turn's worth"); }
        Check.That(seen.Take(ids.Count).SequenceEqual(ids) && seen[ids.Count] == ids[0], "each once, then again from the first");
    }

    [Test]
    public static void TheGeneratedFilesAreWhatTheTemplatesGive()
    {
        string root = AppContext.BaseDirectory; while (root != null && !File.Exists(Path.Combine(root, "CodexECS", "CodexECS.csproj"))) root = Path.GetDirectoryName(root);
        Check.That(root != null, "the tests run inside the repository");
        foreach (var (file, text) in EcsTemplates.All()) Check.That(File.ReadAllText(Path.Combine(root, "CodexECS", file)).ReplaceLineEndings("\n") == text, $"{file}: run Tools/EcsCodeGen");
        Check.That(EcsTemplates.Expand("*a#;\nf<{T#}>({x# = #;| })", 3) == "a1;\na2;\na3;\nf<T1, T2, T3>(x1 = 1; x2 = 2; x3 = 3;)\n", "a template");
    }

    [Test]
    public static void BenchLoops()
    {
        const int entities = 60_000; const float dt = 0.016f; var world = new EcsWorld();
        for (int i = 0; i < entities; i++) { int id = world.Create(); world.Add<Loop3>(id); world.Add(id, new LoopSpeed { V = new(1, 2, 3) }); }
        var filter = world.Filter().With<Loop3>().With<LoopSpeed>().Build(); var at = world.GetComponentsPool<Loop3>(); var speed = world.GetComponentsReader<LoopSpeed>();
        void Time(string what, Action run) { for (int i = 0; i < 4; i++) { for (int k = 0; k < 35; k++) run(); Thread.Sleep(150); } PipelineBench.Print(what, PipelineBench.Median(() => { for (int i = 0; i < 20; i++) run(); }, entities * 20, 1e9), "ns an entity"); }
        Time("foreach id, world.Get", () => { foreach (int id in filter) world.Get<Loop3>(id).V += world.Get<LoopSpeed>(id).V * dt; });
        Time("foreach id, cached pools", () => { foreach (int id in filter) at[id].V += speed[id].V * dt; });
        Time("Rows<A, B>", () => { foreach (var row in filter.Rows<Loop3, LoopSpeed>()) row.Item1.V += row.Item2.V * dt; });
        Time("filter.ForEach(struct job)", () => { var move = new LoopMove { Dt = dt }; filter.ForEach(at, speed, ref move); });
        Time("Add + Remove", () => { for (int id = 1; id <= entities; id++) world.Add(id, new Loop1 { V = id }); for (int id = 1; id <= entities; id++) world.Remove<Loop1>(id); });
    }
    struct LoopSpeed : IComponent { public Vector3 V; }
    struct LoopMove : IForEachRead1<Loop3, LoopSpeed> { public float Dt; public void Run(int id, ref Loop3 at, in LoopSpeed speed) => at.V += speed.V * Dt; }
}
