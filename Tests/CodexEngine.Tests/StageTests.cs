using System.Diagnostics;
using CodexECS;

namespace CodexEngine.Tests;

interface IStageValue : IComponent { int Value { get; set; } }
struct Stage0 : IStageValue { public int Value { get; set; } }
struct Stage1 : IStageValue { public int Value { get; set; } }
struct Stage2 : IStageValue { public int Value { get; set; } }
struct Stage3 : IStageValue { public int Value { get; set; } }
struct Stage4 : IStageValue { public int Value { get; set; } }
struct Stage5 : IStageValue { public int Value { get; set; } }
class StageShared { public int Value; }
sealed class StageSharedA : StageShared { }
sealed class StageSharedB : StageShared { }

enum StageCommand { None, Add, Remove, Create, Delete }

/// <summary>What one system of a made-up pipeline is and does.</summary>
sealed record StageSpec(Type Type, SystemKind Kind, int Index, int[] Reads, int[] Writes, int ReadsService, int WritesService, StageCommand Command, bool Joins, bool Skips, bool LeavesJobs);

/// <summary>How a system gets its data: what declares goes through the helpers, what does not through the world.</summary>
interface IStageSystem
{
    ComponentsReader<T> Reader<T>();
    ComponentsPool<T> Pool<T>();
    T Taken<T>(bool write) where T : class;
}

abstract class StageColumn
{
    public const int Count = 6;
    public abstract bool Has(int id);
    public abstract int Read(int id);
    public abstract void Mix(int id, int with);
    public abstract EcsFilter FilterOf(EcsWorld world);
    public abstract void Add(EntityCommandBuffer commands, int id, int value);
    public abstract void Remove(EntityCommandBuffer commands, int id);
    public abstract void Create(EntityCommandBuffer commands, int key, int value);

    public static StageColumn Of(int column, IStageSystem of, bool write) => column switch
    {
        0 => new StageColumn<Stage0>(of, write), 1 => new StageColumn<Stage1>(of, write), 2 => new StageColumn<Stage2>(of, write),
        3 => new StageColumn<Stage3>(of, write), 4 => new StageColumn<Stage4>(of, write), _ => new StageColumn<Stage5>(of, write)
    };
}

sealed class StageColumn<T> : StageColumn where T : struct, IStageValue
{
    readonly ComponentsReader<T> reader;
    readonly ComponentsPool<T> pool;
    public StageColumn(IStageSystem of, bool write) { if (write) pool = of.Pool<T>(); else reader = of.Reader<T>(); }
    public override bool Has(int id) => pool != null ? pool.Has(id) : reader.Has(id);
    public override int Read(int id) => pool != null ? pool[id].Value : reader[id].Value;
    public override void Mix(int id, int with) { ref var at = ref pool[id]; at.Value = at.Value * 31 + with; }
    public override EcsFilter FilterOf(EcsWorld world) => world.Filter().With<T>().Build();
    public override void Add(EntityCommandBuffer commands, int id, int value) => commands.Set(id, new T { Value = value }, id);
    public override void Remove(EntityCommandBuffer commands, int id) => commands.Remove<T>(id, id);
    public override void Create(EntityCommandBuffer commands, int key, int value) => commands.Add(commands.Create(key), new T { Value = value }, key);
}

/// <summary>The work of such a system, the same whatever kind it is: arithmetic in which every change of order shows.</summary>
sealed class StageWork
{
    readonly StageSpec spec;
    readonly StageColumn[] reads, writes;
    readonly StageShared read, written;
    public readonly EcsFilter Filter;
    int sum, turns;

    public StageWork(EcsWorld world, StageSpec spec, IStageSystem of)
    {
        this.spec = spec;
        writes = [.. spec.Writes.Select(c => StageColumn.Of(c, of, true))];
        reads = [.. spec.Reads.Select(c => StageColumn.Of(c, of, false))];
        read = Service(spec.ReadsService, false, of);
        written = Service(spec.WritesService, true, of);
        Filter = writes[0].FilterOf(world);
    }

    static StageShared Service(int which, bool write, IStageSystem of) => which switch { 0 => of.Taken<StageSharedA>(write), 1 => of.Taken<StageSharedB>(write), _ => null };

    /// <summary>False when it sits this tick out.</summary>
    public bool Begin() { sum = 0; return !spec.Skips || ++turns % 3 != 0; }

    public int One(int id, EntityCommandBuffer commands)
    {
        int with = spec.Index + (read?.Value ?? 0);
        foreach (var column in reads) if (column.Has(id)) with += column.Read(id);
        foreach (var column in writes) if (column.Has(id)) { column.Mix(id, with); with ^= column.Read(id); }
        // (a rare entity, another in every tick)
        if (((with ^ id * 7919) & 0x3FF) == spec.Index)
            switch (spec.Command)
            {
                case StageCommand.Add: writes[^1].Add(commands, id, with); break;
                case StageCommand.Remove: writes[^1].Remove(commands, id); break;
                case StageCommand.Create: writes[^1].Create(commands, id, with); break;
                case StageCommand.Delete: commands.Delete(id, id); break;
            }
        return with;
    }

    // (added, not mixed: batches come in any order)
    public void Count(int part) => Interlocked.Add(ref sum, part);
    public void End() { if (written != null) written.Value = written.Value * 31 + sum + spec.Index; }
}

sealed class StagePlain<A, B> : EcsSystem, IStageSystem
{
    readonly EcsWorld world;
    readonly StageSpec spec;
    readonly StageWork work;
    readonly Action<EcsFilter.Batch> batch;
    EntityCommandBuffer commands;

    public StagePlain(EcsWorld world, StageSpec spec)
    {
        (this.world, this.spec) = (world, spec);
        work = new(world, spec, this);
        batch = b => { int sum = 0; foreach (int id in b) sum += work.One(id, commands); work.Count(sum); };
    }
    bool Declares => spec.Kind == SystemKind.InTurn;
    public ComponentsReader<T> Reader<T>() => Declares ? Read<T>(world) : world.GetComponentsReader<T>();
    public ComponentsPool<T> Pool<T>() => Declares ? Write<T>(world) : world.GetComponentsPool<T>();
    public T Taken<T>(bool write) where T : class => !Declares ? world.Service<T>() : write ? WriteService<T>(world) : ReadService<T>(world);

    public override void Tick(EcsWorld world)
    {
        commands = world.CreateCommandBuffer();
        if (spec.LeavesJobs && world.Jobs != null)
        {
            work.Begin();
            Dependency = work.Filter.ScheduleParallel(batch, 1, Dependency);
            return;
        }
        CompleteDependency();
        if (!work.Begin() && !spec.LeavesJobs) return;
        int sum = 0;
        foreach (int id in work.Filter) sum += work.One(id, commands);
        work.Count(sum);
        if (!spec.LeavesJobs) work.End();
    }
}

sealed class StageBatch<A, B> : EcsBatchSystem, IStageSystem
{
    readonly EcsWorld world;
    readonly StageSpec spec;
    readonly StageWork work;
    public override EcsFilter Entities => work.Filter;
    public override int PagesPerBatch => 4;
    public override bool JoinsGroup => spec.Joins;

    public StageBatch(EcsWorld world, StageSpec spec)
    {
        (this.world, this.spec) = (world, spec);
        work = new(world, spec, this);
        if (spec.Kind == SystemKind.DetachedBatch) Declare().Detached();
    }
    bool Declares => spec.Kind == SystemKind.DetachedBatch;
    public ComponentsReader<T> Reader<T>() => Declares ? Read<T>(world) : world.GetComponentsReader<T>();
    public ComponentsPool<T> Pool<T>() => Declares ? Write<T>(world) : world.GetComponentsPool<T>();
    public T Taken<T>(bool write) where T : class => !Declares ? world.Service<T>() : write ? WriteService<T>(world) : ReadService<T>(world);

    public override bool Begin(EcsWorld world) => work.Begin();
    public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands)
    {
        int sum = 0;
        foreach (int id in batch) sum += work.One(id, commands);
        work.Count(sum);
    }
    public override void End(EcsWorld world) => work.End();
}

sealed class StageJob<A, B> : EcsJobSystem, IStageSystem
{
    readonly EcsWorld world;
    readonly StageWork work;
    public StageJob(EcsWorld world, StageSpec spec) { this.world = world; work = new(world, spec, this); }
    public ComponentsReader<T> Reader<T>() => Read<T>(world);
    public ComponentsPool<T> Pool<T>() => Write<T>(world);
    public T Taken<T>(bool write) where T : class => write ? WriteService<T>(world) : ReadService<T>(world);

    protected override void Run(EntityCommandBuffer commands)
    {
        if (!work.Begin()) return;
        int sum = 0;
        foreach (int id in work.Filter.All) sum += work.One(id, commands);
        work.Count(sum);
        work.End();
    }
}

/// <summary>How a list is run: with which threads, and whether it stands in groups.</summary>
readonly record struct StageRun(int Threads, bool Sequential = false, long InlineBelow = 0, uint Seed = 0, StageShape Shape = StageShape.Flat, uint Fuzz = 0);
enum StageShape
{
    Flat,
    /// <summary>In random groups, ticked as a whole.</summary>
    Grouped,
    /// <summary>In random groups, ticked group by group.</summary>
    ByNode,
    /// <summary>With a sync point where ByNode has the end of a group.</summary>
    Synced
}

/// <summary>A job system, a detached batch system and a batch system whose run is given.</summary>
class ProbeJob : EcsJobSystem
{
    readonly Action<EntityCommandBuffer> run;
    public ProbeJob(Action<ProbeJob> declare, Action<EntityCommandBuffer> run) { this.run = run; declare?.Invoke(this); }
    public ComponentAccess Say() => Declare();
    public ComponentsReader<T> Reads<T>(EcsWorld world) => Read<T>(world);
    public ComponentsPool<T> Writes<T>(EcsWorld world) => Write<T>(world);
    public T ReadsService<T>(EcsWorld world) where T : class => ReadService<T>(world);
    protected override void Run(EntityCommandBuffer commands) => run(commands);
}
sealed class ProbeJobB(Action<ProbeJob> declare, Action<EntityCommandBuffer> run) : ProbeJob(declare, run);

class ProbeBatch : EcsBatchSystem
{
    public Func<bool> Begins = () => true;
    public Action Ends = () => { };
    public Action<EcsFilter.Batch, EntityCommandBuffer> Runs = (_, _) => { };
    public override EcsFilter Entities { get; }
    public override int PagesPerBatch => 1;
    public ProbeBatch(EcsFilter filter, Action<ProbeBatch> declare) { Entities = filter; declare?.Invoke(this); }
    public ComponentAccess Say() => Declare();
    public override bool Begin(EcsWorld world) => Begins();
    public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands) => Runs(batch, commands);
    public override void End(EcsWorld world) => Ends();
}

/// <summary>
/// Detached batch systems and job systems: with one list and one set of declarations the world after every tick is the
/// same with no thread, one or eight, however it is placed, shuffled or grouped.
/// </summary>
static class StageTests
{
    const ESystemCategory Cat = ESystemCategory.FixedUpdate;
    const int Entities = 20_000, Ticks = 50, Pipelines = 30;

    static List<StageSpec> Random(int seed)
    {
        var random = new Random(seed);
        int count = random.Next(5, 15);
        Type[] Of(Type open) => [.. PipelineBench.Closed(open, count)];
        Type[] plain = Of(typeof(StagePlain<,>)), batch = Of(typeof(StageBatch<,>)), job = Of(typeof(StageJob<,>));
        var list = new List<StageSpec>();
        for (int i = 0; i < count; i++)
        {
            int draw = random.Next(10);
            var kind = (SystemKind)Array.FindIndex([1, 3, 4, 7, 10], below => below > draw);
            int[] columns = [.. Enumerable.Range(0, StageColumn.Count).OrderBy(_ => random.Next())];
            int writes = random.Next(1, 3), reads = random.Next(0, 3);
            int service = random.Next(2);
            bool leaves = kind == SystemKind.InTurn && random.Next(3) == 0;
            list.Add(new(kind switch { SystemKind.Exclusive or SystemKind.InTurn => plain[i], SystemKind.Job => job[i], _ => batch[i] }, kind, i,
                columns[writes..(writes + reads)], columns[..writes],
                random.Next(4) == 0 ? service : -1, !leaves && random.Next(4) == 0 ? 1 - service : -1,
                random.Next(2) == 0 ? (StageCommand)random.Next(1, 5) : StageCommand.None, random.Next(4) != 0, !leaves && random.Next(4) == 0, leaves));
        }
        return list;
    }

    static EcsWorld WorldOf(int entities, JobScheduler jobs)
    {
        var world = new EcsWorld { Jobs = jobs };
        world.SetService(new StageSharedA());
        world.SetService(new StageSharedB());
        for (int i = 0; i < entities; i++)
        {
            int id = world.Create();
            world.Add(id, new Stage0 { Value = i });
            world.Add(id, new Stage1 { Value = i * 3 });
            world.Add(id, new Stage2 { Value = i * 5 });
            if (i % 2 == 0) world.Add(id, new Stage3 { Value = i * 7 });
            if (i % 3 == 0) world.Add(id, new Stage4 { Value = i * 11 });
            if (i % 5 == 0) world.Add(id, new Stage5 { Value = i * 13 });
        }
        return world;
    }

    static ulong Hash(EcsWorld world)
    {
        ulong hash = 14695981039346656037;
        void Take(int value) => hash = (hash ^ (uint)value) * 1099511628211;
        void Column<T>() where T : struct, IStageValue
        {
            var pool = world.GetComponentsPool<T>();
            for (int id = 1; id < world.PageCount * 64; id++) if (pool.Has(id)) { Take(id); Take(pool[id].Value); }
        }
        Column<Stage0>(); Column<Stage1>(); Column<Stage2>(); Column<Stage3>(); Column<Stage4>(); Column<Stage5>();
        Take(world.Service<StageSharedA>().Value);
        Take(world.Service<StageSharedB>().Value);
        return hash;
    }

    static ulong[] Hashes(List<StageSpec> list, StageRun run, int ticks = Ticks, int entities = Entities)
    {
        using var jobs = run.Threads > 0 ? new JobScheduler(run.Threads) : null;
#if CODEX_ACCESS_CHECKS
        if (jobs != null) jobs.FuzzSeed = run.Fuzz;
#endif
        var world = WorldOf(entities, jobs);
        var pipeline = new EcsPipeline<ESystemCategory>(world, Cat) { Sequential = run.Sequential, InlineBelow = run.InlineBelow, ShuffleSeed = run.Seed };
        var nodes = new List<EcsPipeline<ESystemCategory>.Node>();
        // (where the groups begin does not depend on how the list is run)
        var random = new Random(list.Count);
        int left = 0;
        foreach (var spec in list)
        {
            if (run.Shape != StageShape.Flat && left == 0)
            {
                if (nodes.Count > 0 && run.Shape == StageShape.Synced) pipeline.Register(Cat, w => new SyncPointSystem(w));
                left = random.Next(1, 5);
                nodes.Add(run.Shape == StageShape.Synced ? null : pipeline.BeginGroup(Cat, "Group" + nodes.Count));
                if (left > 2 && run.Shape != StageShape.Synced) { pipeline.BeginGroup(Cat, "Inner"); }
            }
            pipeline.Register(Cat, w => (EcsSystem)Activator.CreateInstance(spec.Type, w, spec));
            if (run.Shape is not (StageShape.Flat or StageShape.Synced) && (--left == 0 || spec == list[^1]))
            {
                left = 0;
                if (pipeline.Find(Cat, $"Group{nodes.Count - 1}/Inner") != null) pipeline.EndGroup(Cat);
                pipeline.EndGroup(Cat);
            }
            else if (run.Shape == StageShape.Synced) left--;
        }
        var hashes = new ulong[ticks];
        for (int i = 0; i < ticks; i++)
        {
            if (run.Shape == StageShape.ByNode) foreach (var node in nodes) pipeline.Tick(Cat, node);
            else pipeline.Tick(Cat);
            hashes[i] = Hash(world);
        }
        pipeline.Dispose();
        return hashes;
    }

    [Test]
    public static void ShuffledWithinTheDeclarationsGivesOneWorld()
    {
        for (int seed = 1; seed <= Pipelines; seed++)
        {
            var list = Random(seed);
            var expected = Hashes(list, new(0), 10, 2000);
            for (uint shuffle = 1; shuffle <= 50; shuffle++) Same(expected, Hashes(list, new(0, Seed: shuffle), 10, 2000), $"pipeline {seed}, shuffled with {shuffle}");
            Same(expected, Hashes(list, new(2, Sequential: true, Seed: 1), 10, 2000), $"pipeline {seed}, sequential and shuffled");
        }
    }

    sealed class SharedCounter { public int Value; }

    [Test]
    public static void ShufflingShowsWhatTheTrapCannotSee()
    {
        static int After(uint seed)
        {
            int value = 0;
            With(0, (world, pipeline) =>
            {
                world.SetService(new SharedCounter { Value = 1 });
                pipeline.ShuffleSeed = seed;
                // (both write what they said they read)
                pipeline.Register(Cat, w => { SharedCounter shared = null; return new ProbeJob(s => shared = s.ReadsService<SharedCounter>(w), _ => shared.Value = shared.Value * 31 + 1); });
                pipeline.Register(Cat, w => { SharedCounter shared = null; return new ProbeJobB(s => shared = s.ReadsService<SharedCounter>(w), _ => shared.Value = shared.Value * 31 + 2); });
                for (int i = 0; i < 5; i++) pipeline.Tick(Cat);
                value = world.Service<SharedCounter>().Value;
            }, 10);
            return value;
        }
        var worlds = new HashSet<int>();
        for (uint seed = 1; seed <= 20; seed++)
        {
            int value = After(seed);
            Check.That(value == After(seed), $"seed {seed} repeats");
            worlds.Add(value);
        }
        Check.That(worlds.Count >= 2, "a missing declaration gives another world for some seed");
    }

#if CODEX_ACCESS_CHECKS
    [Test]
    public static void ThreadsThatTakeAnyJobGiveOneWorld()
    {
        for (int seed = 1; seed <= Pipelines; seed++)
        {
            var list = Random(seed);
            Same(Hashes(list, new(0), 10, 2000), Hashes(list, new(4, Fuzz: (uint)seed), 10, 2000), $"pipeline {seed}, fuzzed");
        }
    }
#endif

    [Test]
    public static void APipelineSaysWhatItDoes() => With(0, (world, pipeline) =>
    {
        world.SetService(new SharedCounter());
        var filter = world.Filter().With<Stage0>().Build(false);
        pipeline.Register(Cat, w => new ProbeJob(s => s.Writes<Stage1>(w), _ => { }));
        pipeline.BeginGroup(Cat, "Move");
        pipeline.Register(Cat, _ => new ProbeBatch(filter, s => s.Say().Write<Stage0>().Read<Stage1>().Detached()));
        pipeline.EndGroup(Cat);
        pipeline.Register(Cat, w => new ProbeJobB(s => { s.Reads<Stage0>(w); s.ReadsService<SharedCounter>(w); }, _ => { }));
        pipeline.Register(Cat, w => new AccessProbeB(w, s => s.Writes<Stage2>(w))).Active = false;
        pipeline.Register(Cat, w => new BenchBatchA(w));
        pipeline.Register(Cat, w => new BenchBatchB(w));
        pipeline.Register(Cat, w => new AccessProbe(w, _ => { }));
        var text = new StringWriter { NewLine = "\n" };
        pipeline.Describe(text);
        const string expected =
            "FixedUpdate: 7 systems in 3 stages\n" +
            "  [0] ProbeJob: job, stage 1\n" +
            "  [1] Move/ProbeBatch: detached batch, stage 1, waits for [0] (Stage1)\n" +
            "  [2] ProbeJobB: job, stage 1, waits for [1] (Stage0)\n" +
            "  [3] AccessProbeB: in turn, stage 1, off\n" +
            "  -- sync point, batch group not detached: BenchBatchA, BenchBatchB\n" +
            "  [4] BenchBatchA: batch, stage 2, with [4] to [5]\n" +
            "  [5] BenchBatchB: batch, stage 2, with [4] to [5]\n" +
            "  -- sync point, exclusive: AccessProbe declares nothing\n" +
            "  [6] AccessProbe: exclusive, stage 3\n";
        Check.That(text.ToString() == expected, $"it says:\n{text}");
        pipeline.Profile = true;
        for (int i = 0; i < 3; i++) pipeline.Tick(Cat);
        text = new StringWriter();
        pipeline.Describe(text);
        Check.That(text.ToString().Contains("with unlimited threads this cannot run faster than"), $"with times it says more:\n{text}");
        string file = Path.GetTempFileName();
        pipeline.ExportProfile(file);
        Check.That(File.ReadAllText(file).Contains("CodexEngine.Tests.ProbeJobB"), "the profile names the systems");
        File.Delete(file);
    });

    [Test]
    public static void TheCriticalPathIsTheLongestChain()
    {
        static StageFacts Job(string name, ComponentAccess access) => new() { Name = name, Kind = SystemKind.Job, Access = access };
        static ComponentAccess New() => new();
        var stages = new PipelineStages(
        [
            Job("a", New().Write<Stage0>()), Job("b", New().Write<Stage1>()), Job("c", New().Read<Stage0>().Write<Stage2>()),
            new() { Name = "d", Kind = SystemKind.InTurn, Access = New().Read<Stage1>() },
            new() { Name = "e", Kind = SystemKind.Exclusive },
        ]);
        var path = new List<int>();
        var each = new List<double>();
        double all = stages.CriticalPath([5, 2, 4, 1, 3], path, each);
        Check.That(all == 12 && path.SequenceEqual([0, 2, 4]) && each.SequenceEqual([9.0, 3.0]), $"{all}: {string.Join(' ', path)}; {string.Join(' ', each)}");
    }

    static void Same(ulong[] expected, ulong[] got, string what)
    {
        for (int i = 0; i < expected.Length; i++) Check.That(expected[i] == got[i], $"{what}: tick {i} gives another world");
    }

    [Test]
    public static void EveryWayToRunAListGivesOneWorld()
    {
        long byDefault = new EcsPipeline<ESystemCategory>(new EcsWorld(), Cat).InlineBelow;
        for (int seed = 1; seed <= Pipelines; seed++)
        {
            var list = Random(seed);
            var expected = Hashes(list, new(0));
            Same(expected, Hashes(list, new(4, Sequential: true)), $"pipeline {seed}, sequential");
            foreach (int threads in new[] { 1, 2, 4, 8 }) Same(expected, Hashes(list, new(threads)), $"pipeline {seed}, {threads} threads");
            Same(expected, Hashes(list, new(4, InlineBelow: byDefault)), $"pipeline {seed}, 4 threads and small ones inline");
        }
    }

    [Test]
    public static void GroupsChangeNothingButWhereATickOfOneEnds()
    {
        for (int seed = 1; seed <= Pipelines; seed++)
        {
            var list = Random(seed);
            var expected = Hashes(list, new(0));
            Same(expected, Hashes(list, new(0, Shape: StageShape.Grouped)), $"pipeline {seed} in groups");
            Same(expected, Hashes(list, new(4, Shape: StageShape.Grouped)), $"pipeline {seed} in groups, 4 threads");
            // (each tick of a group ends with a sync point, which the flat list has to have as well)
            expected = Hashes(list, new(0, Shape: StageShape.Synced));
            Same(expected, Hashes(list, new(0, Shape: StageShape.ByNode)), $"pipeline {seed} group by group");
            Same(expected, Hashes(list, new(4, Shape: StageShape.ByNode)), $"pipeline {seed} group by group, 4 threads");
        }
    }

    static void With(int threads, Action<EcsWorld, EcsPipeline<ESystemCategory>> test, int entities = 1000)
    {
        using var jobs = threads > 0 ? new JobScheduler(threads) : null;
        var world = WorldOf(entities, jobs);
        var pipeline = new EcsPipeline<ESystemCategory>(world, Cat) { InlineBelow = 0 };
        test(world, pipeline);
        pipeline.Dispose();
    }

    static void Refused(Func<EcsWorld, EcsSystem> system, string says) => With(0, (_, pipeline) =>
    {
        try { pipeline.Register(Cat, system); }
        catch (InvalidOperationException e)
        {
            Check.That(e.Message.Contains(says), $"it says {says}: {e.Message}");
            Check.That(pipeline.Registrations.Count == 0, "and it is not in the list");
            return;
        }
        throw new TestFailure($"must be refused: {says}");
    });

    [Test]
    public static void KindsFollowFromTheClassAndTheDeclaration() => With(0, (world, pipeline) =>
    {
        var filter = world.Filter().With<Stage0>().Build();
        SystemKind Kind(Func<EcsWorld, EcsSystem> system) => pipeline.Register(Cat, system).Kind;
        Check.That(Kind(w => new BenchBatchA(w)) == SystemKind.Batch, "a batch system");
        Check.That(Kind(w => new AccessProbe(w, _ => { })) == SystemKind.Exclusive, "a plain system");
        Check.That(Kind(w => new AccessProbeB(w, s => s.Say())) == SystemKind.InTurn, "a plain system that declares");
        Check.That(!pipeline.RunsStages(Cat), "none of these runs beside others: the plain loop ticks the group");
        Check.That(Kind(_ => new ProbeBatch(filter, s => s.Say().Write<Stage0>().Detached())) == SystemKind.DetachedBatch, "a detached batch system");
        Check.That(pipeline.RunsStages(Cat), "with it the group ticks in stages");
        Check.That(Kind(_ => new ProbeJob(s => s.Say(), _ => { })) == SystemKind.Job, "a job system");
        Refused(_ => new ProbeBatch(filter, s => s.Say().Detached()), "Nothing");
        Refused(_ => new ProbeJob(null, _ => { }), nameof(ProbeJob));
        Refused(w => new AccessProbe(w, s => s.Say().Detached()), nameof(AccessProbe));
        With(0, (_, other) => other.Register(Cat, _ => new ProbeBatch(filter, s => s.Say().Detached().Nothing())));
    });

    [Test]
    public static void WhatHasNothingToDoIsNotRun()
    {
        foreach (int threads in new[] { 0, 4 })
            With(threads, (world, pipeline) =>
            {
                var none = world.Filter().With<TrapNone>().Build(false);
                var some = world.Filter().With<Stage0>().Build(false);
                int empty = 0, begun = 0, batches = 0, ended = 0;
                pipeline.Register(Cat, w => new ProbeJob(s => { s.Say(); w.Filter().With<TrapNone>().Build(); }, _ => empty++));
                pipeline.Register(Cat, _ => new ProbeBatch(some, s => s.Say().Write<Stage0>().Detached())
                {
                    Begins = () => { begun++; return false; }, Runs = (_, _) => Interlocked.Increment(ref batches), Ends = () => ended++
                });
                pipeline.Tick(Cat);
                Check.That(empty == 0, "a job system whose filter matches nothing");
                Check.That(begun == 1 && batches == 0 && ended == 0, "a batch system whose Begin says no");
            });
    }

    struct TrapNone : IComponent { public int Value; }

    [Test]
    public static void CommandsAreSeenAfterTheNextSyncPoint()
    {
        foreach (int threads in new[] { 0, 1, 4 })
            foreach (bool synced in new[] { false, true })
                With(threads, (world, pipeline) =>
                {
                    int id = world.Create(), seen = -1;
                    pipeline.Register(Cat, _ => new ProbeJob(s => s.Say(), commands => commands.Set(id, new TrapNone { Value = 7 }, id)));
                    if (synced)
                    {
                        pipeline.Register(Cat, w => new SyncPointSystem(w));
                        pipeline.Register(Cat, w => new SyncPointSystem(w));
                    }
                    pipeline.Register(Cat, w => new ProbeJobB(s => s.Reads<TrapNone>(w), _ => seen = world.Have<TrapNone>(id) ? 1 : 0));
                    pipeline.Tick(Cat);
                    Check.That(seen == (synced ? 1 : 0), $"{threads} threads, {(synced ? "with" : "without")} a sync point between");
                    Check.That(world.Get<TrapNone>(id).Value == 7, "and at the end it is there");
                });
    }

    [Test]
    public static void AFailureReachesTheTick()
    {
        foreach (int threads in new[] { 0, 1, 4 })
            With(threads, (world, pipeline) =>
            {
                var filter = world.Filter().With<Stage0>().Build(false);
                bool fails = true;
                int ended = 0, after = 0;
                pipeline.Register(Cat, _ => new ProbeBatch(filter, s => s.Say().Write<Stage0>().Detached())
                {
                    Runs = (batch, _) => { if (fails && batch.Index == 3) throw new ApplicationException("batch 3"); }, Ends = () => ended++
                });
                pipeline.Register(Cat, _ => new ProbeJob(s => s.Say(), _ => { after++; if (fails) throw new ApplicationException("the job after it"); }));
                try { pipeline.Tick(Cat); throw new TestFailure("the tick must throw"); }
                catch (ApplicationException e) { Check.That(e.Message == "batch 3", $"the first in list order: {e.Message}"); }
                Check.That(ended == 0 && after == 1 && !world.NeedsSync && !world.IsLocked, "nothing is left over");
                fails = false;
                pipeline.Tick(Cat);
                Check.That(ended == 1 && after == 2, "and the next tick runs as ever");
            });
    }

    [Test]
    public static void TwoThatDoNotConflictOverlapAndTwoThatDoDoNot()
    {
        if (Environment.ProcessorCount < 2) return;
        With(4, (world, pipeline) =>
        {
            using var other = new ManualResetEventSlim();
            bool met = false;
            int running = 0, most = 0;
            pipeline.Register(Cat, w => new ProbeJob(s => s.Writes<Stage0>(w), _ => met = other.Wait(10_000)));
            pipeline.Register(Cat, w => new ProbeJobB(s => s.Writes<Stage1>(w), _ => other.Set()));
            void Alone() { most = Math.Max(most, Interlocked.Increment(ref running)); Thread.Sleep(5); Interlocked.Decrement(ref running); }
            pipeline.Register(Cat, w => new AccessProbe(w, s => s.Writes<Stage2>(w), (s, _) => { s.Finish(); Alone(); }));
            pipeline.Tick(Cat);
            Check.That(met, "the second ran while the first waited for it");
            Check.That(most == 1, "the plain system ran once");
        });
    }

    [Test]
    public static void NothingDetachedOrJobInDraw()
    {
        var asset = new PipelineAsset();
        asset.Add<DrawnJob>(ESystemCategory.Draw);
        foreach (bool checks in new[] { true, false })
        {
            asset.CheckOrder = checks;
            try { asset.Build(new EcsWorld()); throw new TestFailure("Draw takes no job system"); }
            catch (InvalidOperationException e) { Check.That(e.Message.Contains(nameof(DrawnJob)), e.Message); }
        }
        var problems = new List<OrderProblem>();
        PipelineOrder.Check([new OrderFacts { System = typeof(DrawnJob), Category = ESystemCategory.Draw, Active = true, OffThread = true }], problems);
        Check.That(problems.Exists(p => p.Error && p.System == typeof(DrawnJob)), "and the check for editors says so");
    }

    [System(ESystemCategory.Draw)]
    public sealed class DrawnJob : EcsJobSystem
    {
        public DrawnJob(EcsWorld world) => Declare();
        protected override void Run(EntityCommandBuffer commands) { }
    }

    [Test]
    public static void ASequentialGroupIsWrittenAndRead()
    {
        var asset = new PipelineAsset();
        asset.Group(Cat, "Alone").Entry.Sequential = true;
        asset.Group(Cat, "Free");
        string text = asset.ToJson();
        Check.That(text.Split("Sequential").Length == 2, "written only where it is true");
        var pipeline = PipelineAsset.Parse(text).Build(new EcsWorld());
        Check.That(pipeline.Find(Cat, "Alone").Sequential && !pipeline.Find(Cat, "Free").Sequential, "and the nodes have it");
        pipeline.Dispose();
    }

    [Test]
    public static void StagesAllocateNothingOnceWarm()
    {
        foreach (long inlineBelow in new[] { 0L, long.MaxValue })
            With(4, (world, pipeline) =>
            {
                pipeline.InlineBelow = inlineBelow;
                foreach (var type in PipelineBench.Closed(typeof(StageBatch<,>), 3)) Add(type, SystemKind.DetachedBatch);
                foreach (var type in PipelineBench.Closed(typeof(StageJob<,>), 4)) Add(type, SystemKind.Job);
                foreach (var type in PipelineBench.Closed(typeof(StagePlain<,>), 1)) Add(type, SystemKind.InTurn);
                void Add(Type type, SystemKind kind)
                {
                    int i = pipeline.Registrations.Count;
                    var spec = new StageSpec(type, kind, i, [(i + 1) % 6], [i % 6], -1, i % 2, StageCommand.None, i != 1, false, false);
                    pipeline.Register(Cat, w => (EcsSystem)Activator.CreateInstance(type, w, spec));
                }
                for (int i = 0; i < 500; i++) pipeline.Tick(Cat);
                long before = GC.GetTotalAllocatedBytes(true);
                for (int i = 0; i < 2000; i++) pipeline.Tick(Cat);
                long spent = GC.GetTotalAllocatedBytes(true) - before;
                Check.That(spent < 1024, $"2,000 ticks allocated {spent} bytes");
            }, 5000);
    }

    [Test]
    public static void BenchStages()
    {
        const int ticks = 200, entities = 50_000;
        foreach (int threads in new[] { 0, 4 })
        {
            using var jobs = threads > 0 ? new JobScheduler(threads) : null;
            var world = new EcsWorld { Jobs = jobs };
            var pipeline = new EcsPipeline<ESystemCategory>(world, Cat);
            foreach (var type in PipelineBench.Closed(typeof(BenchJob<,>), 40)) pipeline.Register(Cat, _ => (EcsSystem)Activator.CreateInstance(type));
            PipelineBench.Print($"40 small job systems that do not conflict, {threads} threads", PipelineBench.Median(() => { for (int i = 0; i < ticks; i++) pipeline.Tick(Cat); }, ticks, 1e6), "us a tick");
            pipeline.Dispose();
            foreach (bool detached in new[] { false, true })
            {
                var types = PipelineBench.Closed(typeof(BenchColumn<,>), 8).ToArray();
                pipeline = new EcsPipeline<ESystemCategory>(world, Cat);
                foreach (var type in types) pipeline.Register(Cat, w => (EcsSystem)Activator.CreateInstance(type, w, entities, detached));
                PipelineBench.Print($"8 groups of {entities:N0} entities on their own components, {(detached ? "detached" : "in turn")}, {threads} threads",
                    PipelineBench.Median(() => { for (int i = 0; i < ticks; i++) pipeline.Tick(Cat); }, ticks, 1e6), "us a tick");
                pipeline.Dispose();
            }
        }
    }
}

/// <summary>A small job of about a microsecond on nothing that another touches.</summary>
sealed class BenchJob<A, B> : EcsJobSystem
{
    int value;
    public BenchJob() => Declare();
    protected override void Run(EntityCommandBuffer commands) { for (int i = 0; i < 1000; i++) value = value * 31 + i; }
}

struct BenchColumnValue<A, B> : IComponent { public int Value; }

/// <summary>A group of its own over entities of its own.</summary>
sealed class BenchColumn<A, B> : EcsBatchSystem
{
    readonly ComponentsPool<BenchColumnValue<A, B>> values;
    public override EcsFilter Entities { get; }
    public override bool JoinsGroup => false;
    public BenchColumn(EcsWorld world, int entities, bool detached)
    {
        values = Write<BenchColumnValue<A, B>>(world);
        if (detached) Declare().Detached();
        Entities = world.Filter().With<BenchColumnValue<A, B>>().Build();
        for (int i = Entities.EntitiesCount; i < entities; i++) world.Add(world.Create(), new BenchColumnValue<A, B> { Value = i });
    }
    public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands) { foreach (int id in batch) { ref var at = ref values[id]; at.Value = at.Value * 31 + id; } }
}
