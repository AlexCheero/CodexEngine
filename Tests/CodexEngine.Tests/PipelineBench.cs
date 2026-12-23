using System.Diagnostics;
using CodexECS;
using CodexEngine.Runtime;

namespace CodexEngine.Tests;

struct BenchValue : IComponent { public long Value; }
struct BenchOther : IComponent { public long Value; }

/// <summary>Does nothing; a closed type for each pair fills a long pipeline.</summary>
sealed class BenchIdle<A, B> : EcsSystem { }

abstract class BenchBatch(EcsWorld world) : EcsBatchSystem
{
    protected readonly ComponentsPool<BenchValue> Values = world.GetComponentsPool<BenchValue>();
    public override EcsFilter Entities { get; } = world.Filter().With<BenchValue>().Build();
}
sealed class BenchBatchA(EcsWorld w) : BenchBatch(w) { public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands) { foreach (int id in batch) Values[id].Value += id; } }
sealed class BenchBatchB(EcsWorld w) : BenchBatch(w) { public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands) { foreach (int id in batch) Values[id].Value *= 31; } }
sealed class BenchBatchC(EcsWorld w) : BenchBatch(w) { public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands) { foreach (int id in batch) Values[id].Value ^= id; } }
sealed class BenchBatchD(EcsWorld w) : BenchBatch(w) { public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands) { foreach (int id in batch) Values[id].Value -= 7; } }

/// <summary>
/// The numbers a change to CodexECS is held to (Docs/Handoff-2-parallel-systems.md, P0): what a game that uses none of the
/// parallel features pays. Each line is the median of 9 runs. Not part of a whole run: name "Bench" as the filter, in Release.
/// </summary>
static class PipelineBench
{
    const ESystemCategory Cat = ESystemCategory.FixedUpdate;
    const int Runs = 9;

    /// <summary>The median time of the runs, after one that is not counted, over how many things a run did.</summary>
    public static double Median(Action run, double things, double perSecond)
    {
        run();
        var took = new double[Runs];
        for (int i = 0; i < Runs; i++)
        {
            long from = Stopwatch.GetTimestamp();
            run();
            took[i] = Stopwatch.GetElapsedTime(from).TotalSeconds * perSecond / things;
        }
        Array.Sort(took);
        return took[Runs / 2];
    }

    public static void Print(string what, double value, string unit) => Console.WriteLine($"  {what,-62} {value,10:0.000} {unit}");

    static EcsWorld WorldOf(int entities)
    {
        var world = new EcsWorld();
        for (int i = 0; i < entities; i++) world.Add(world.Create(), new BenchValue { Value = i });
        return world;
    }

    /// <summary>`count` closed types of an open system of two type arguments.</summary>
    public static IEnumerable<Type> Closed(Type open, int count)
    {
        Type[] marks = [typeof(T00), typeof(T01), typeof(T02), typeof(T03), typeof(T04), typeof(T05), typeof(T06), typeof(T07), typeof(T08), typeof(T09), typeof(T10), typeof(T11), typeof(T12), typeof(T13), typeof(T14)];
        for (int i = 0; i < count; i++) yield return open.MakeGenericType(marks[i / marks.Length], marks[i % marks.Length]);
    }

    [Test]
    public static void BenchIdlePipeline()
    {
        const int systems = 200, ticks = 20_000;
        var pipeline = new EcsPipeline<ESystemCategory>(new EcsWorld(), Cat);
        foreach (var type in Closed(typeof(BenchIdle<,>), systems)) pipeline.Register(Cat, _ => (EcsSystem)Activator.CreateInstance(type));
        Print($"{systems} exclusive systems that do nothing", Median(() => { for (int i = 0; i < ticks; i++) pipeline.Tick(Cat); }, ticks, 1e9), "ns a tick");
        pipeline.Dispose();
    }

    [Test]
    public static void BenchAccess()
    {
        const int entities = 1_000_000;
        var world = WorldOf(entities);
        var pool = world.GetComponentsPool<BenchValue>();
        var filter = world.Filter().With<BenchValue>().Build();
        Print("pool[id].Value++ through a cached pool", Median(() => { for (int id = 1; id <= entities; id++) if (pool.Has(id)) pool[id].Value++; }, entities, 1e9), "ns an access");
        long sum = 0;
        Print("foreach (int id in filter)", Median(() => { foreach (int id in filter) sum += id; }, entities, 1e9), "ns an entity");
        Check.That(sum != 0, "the loop ran");
    }

    [Test]
    public static void BenchBatchGroup()
    {
        const int entities = 200_000, ticks = 20;
        foreach (int threads in new[] { 0, 4 })
        {
            var world = WorldOf(entities);
            using var workers = threads > 0 ? new JobScheduler(threads) : null;
            world.Jobs = workers;
            var pipeline = new EcsPipeline<ESystemCategory>(world, Cat);
            pipeline.Register(Cat, w => new BenchBatchA(w));
            pipeline.Register(Cat, w => new BenchBatchB(w));
            pipeline.Register(Cat, w => new BenchBatchC(w));
            pipeline.Register(Cat, w => new BenchBatchD(w));
            Print($"a batch group of 4 over {entities:N0} entities, {threads} threads", Median(() => { for (int i = 0; i < ticks; i++) pipeline.Tick(Cat); }, ticks, 1e6), "us a tick");
            pipeline.Dispose();
        }
    }

    [Test]
    public static void BenchService()
    {
        const int calls = 10_000_000;
        var world = new EcsWorld();
        world.SetService("a service");
        long sum = 0;
        Print("world.Service<T>()", Median(() => { for (int i = 0; i < calls; i++) sum += world.Service<string>().Length; }, calls, 1e9), "ns a call");
        Check.That(sum != 0, "the loop ran");
    }
}
