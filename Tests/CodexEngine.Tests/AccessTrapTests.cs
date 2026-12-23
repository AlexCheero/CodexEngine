#if CODEX_ACCESS_CHECKS
using System.Text.RegularExpressions;
using CodexECS;

namespace CodexEngine.Tests;

struct TrapValue : IComponent { public int Value; }
struct TrapOther : IComponent { public int Value; }
struct TrapTag : IComponent { }
sealed class TrapService { public int Value; }

/// <summary>A batch system whose declaration and calls are given.</summary>
class TrapBatch : EcsBatchSystem
{
    public ComponentsPool<TrapValue> Values;
    public ComponentsReader<TrapValue> ReadValues;
    public ComponentsReader<TrapOther> ReadOthers;
    readonly Action<TrapBatch, EcsFilter.Batch, EntityCommandBuffer> run;
    readonly Action<TrapBatch, EcsWorld> end;
    public override EcsFilter Entities { get; }
    public override int PagesPerBatch => 1;

    public TrapBatch(EcsWorld world, Action<TrapBatch, EcsWorld> declare, Action<TrapBatch, EcsFilter.Batch, EntityCommandBuffer> run, Action<TrapBatch, EcsWorld> end = null)
    {
        (this.run, this.end) = (run, end);
        Entities = world.Filter().With<TrapValue>().Build();
        declare(this, world);
    }

    public ComponentAccess Say() => Declare();
    public void WriteValues(EcsWorld world) => Values = Write<TrapValue>(world);
    public void ReadsValues(EcsWorld world) => ReadValues = Read<TrapValue>(world);
    public void ReadsOthers(EcsWorld world) => ReadOthers = Read<TrapOther>(world);
    public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands) => run(this, batch, commands);
    public override void End(EcsWorld world) => end?.Invoke(this, world);
}

/// <summary>Takes a service without saying so; the pipeline makes it.</summary>
sealed class TrapTaker : EcsSystem { public TrapTaker(EcsWorld world) { world.Service<TrapService>(); Declare(); } }

/// <summary>
/// The checked build's trap: each thing a declaring system may not do throws at once, with no scheduler and with four
/// threads, and what it may do does not. `dotnet run -c Checked -- AccessTrap`.
/// </summary>
static class AccessTrapTests
{
    const ESystemCategory Cat = ESystemCategory.FixedUpdate;
    const int Entities = 1000;

    static void Ticked(Action<EcsPipeline<ESystemCategory>> fill, Action<EcsWorld, Action> with)
    {
        foreach (int threads in new[] { 0, 4 })
        {
            using var jobs = threads > 0 ? new JobScheduler(threads) : null;
            var world = new EcsWorld { Jobs = jobs };
            world.SetService(new TrapService());
            for (int i = 0; i < Entities; i++)
            {
                int id = world.Create();
                world.Add(id, new TrapValue { Value = i });
                world.Add(id, new TrapOther { Value = i });
                if (i % 2 == 0) world.Add<TrapTag>(id);
            }
            var pipeline = new EcsPipeline<ESystemCategory>(world, Cat);
            fill(pipeline);
            with(world, () => pipeline.Tick(Cat));
            pipeline.Dispose();
        }
    }

    static void Traps(string what, Action<EcsPipeline<ESystemCategory>> fill, Type system, Type subject, AccessProblem problem) => Ticked(fill, (world, tick) =>
    {
        EcsAccessException caught = null;
        try { tick(); }
        catch (EcsAccessException e) { caught = e; }
        string where = world.Jobs == null ? "no threads" : "four threads";
        Check.That(caught != null, $"{what}, {where}: must throw");
        Check.That(caught.System == system && caught.Subject == subject && caught.Problem == problem, $"{what}, {where}: {caught.System?.Name}, {caught.Subject?.Name}, {caught.Problem}: {caught.Message}");
        Check.That(caught.Message.Contains(system.Name) && (subject == null || caught.Message.Contains(subject.Name)), $"{what}: the message names both: {caught.Message}");
    });

    static void Passes(string what, Action<EcsPipeline<ESystemCategory>> fill) => Ticked(fill, (world, tick) =>
    {
        try { for (int i = 0; i < 3; i++) tick(); }
        catch (EcsAccessException e) { throw new TestFailure($"{what}, {(world.Jobs == null ? "no" : "four")} threads: {e.Message}"); }
    });

    static Action<EcsPipeline<ESystemCategory>> InTurn(Action<AccessProbe, EcsWorld> declare, Action<AccessProbe, EcsWorld> tick) =>
        p => p.Register(Cat, w => new AccessProbe(w, s => declare(s, w), tick));

    static Action<EcsPipeline<ESystemCategory>> Batch(Action<TrapBatch, EcsWorld> declare, Action<TrapBatch, EcsFilter.Batch, EntityCommandBuffer> run, Action<TrapBatch, EcsWorld> end = null) =>
        p => p.Register(Cat, w => new TrapBatch(w, declare, run, end));

    static readonly Type Plain = typeof(AccessProbe), Batched = typeof(TrapBatch);
    static int First(EcsWorld world) { for (int id = 1; ; id++) if (world.Have<TrapValue>(id)) return id; }

    [Test]
    public static void AWriteNotDeclared()
    {
        Traps("world.Get", InTurn((s, w) => s.Reads<TrapValue>(w), (s, w) => w.Get<TrapValue>(First(w)).Value++), Plain, typeof(TrapValue), AccessProblem.UndeclaredWrite);
        ComponentsPool<TrapValue> pool = null;
        Traps("pool[id]", InTurn((s, w) => { pool = w.GetComponentsPool<TrapValue>(); s.Say(); }, (s, w) => pool[First(w)].Value++), Plain, typeof(TrapValue), AccessProblem.UndeclaredWrite);
        Traps("pool.Get", InTurn((s, w) => { pool = w.GetComponentsPool<TrapValue>(); s.Say(); }, (s, w) => pool.Get(First(w)).Value++), Plain, typeof(TrapValue), AccessProblem.UndeclaredWrite);
        Traps("a page", InTurn((s, w) => { pool = w.GetComponentsPool<TrapValue>(); s.Say(); },
            (s, w) => { foreach (var chunk in w.Filter().With<TrapValue>().Build(false).Chunks()) pool.Page(chunk); }), Plain, typeof(TrapValue), AccessProblem.UndeclaredWrite);
        Traps("in a batch", Batch((s, w) => { s.Values = w.GetComponentsPool<TrapValue>(); s.Say(); }, (s, b, c) => { foreach (int id in b) s.Values[id].Value++; }), Batched, typeof(TrapValue), AccessProblem.UndeclaredWrite);
    }

    [Test]
    public static void AReadNotDeclared()
    {
        ComponentsReader<TrapValue> reader = default;
        Traps("reader[id]", InTurn((s, w) => { reader = w.GetComponentsReader<TrapValue>(); s.Say(); }, (s, w) => _ = reader[First(w)].Value), Plain, typeof(TrapValue), AccessProblem.UndeclaredRead);
        Traps("in a batch", Batch((s, w) => { s.ReadOthers = w.GetComponentsReader<TrapOther>(); s.WriteValues(w); }, (s, b, c) => { foreach (int id in b) _ = s.ReadOthers[id].Value; }), Batched, typeof(TrapOther), AccessProblem.UndeclaredRead);
    }

    [Test]
    public static void RowsNotDeclaredToBeWritten() => Traps("rows", InTurn((s, w) => { s.Writes<TrapValue>(w); s.Reads<TrapOther>(w); },
        (s, w) => { foreach (var row in w.Filter().With<TrapValue>().With<TrapOther>().Build(false).Rows<TrapValue, TrapOther>()) _ = row.Id; }), Plain, typeof(TrapOther), AccessProblem.UndeclaredWrite);

    [Test]
    public static void AnotherEntityWrittenFromABatch() => Traps("the entity after the batch", Batch((s, w) => s.WriteValues(w), (s, b, c) =>
    {
        int other = b.EndPage * 64;
        if (s.Values.Has(other)) s.Values[other].Value++;
    }), Batched, typeof(TrapValue), AccessProblem.OtherEntityWrite);

    [Test]
    public static void AnotherEntityReadThatTheGroupWrites() => Traps("the group's other member writes it", p =>
    {
        p.Register(Cat, w => new TrapBatchB(w));
        p.Register(Cat, w => new TrapBatch(w, (s, world) => s.ReadsValues(world), (s, b, c) => { int other = b.EndPage * 64; if (s.ReadValues.Has(other)) _ = s.ReadValues[other].Value; }));
    }, Batched, typeof(TrapValue), AccessProblem.OtherEntityRead);

    [Test]
    public static void StructuralChanges()
    {
        void Each(string what, Type subject, Action<EcsWorld, int> change)
        {
            Traps(what, InTurn((s, w) => s.Writes<TrapValue>(w), (s, w) => change(w, First(w))), Plain, subject, AccessProblem.StructuralChange);
            Traps(what + " in End", Batch((s, w) => s.WriteValues(w), (_, _, _) => { }, (s, w) => change(w, First(w))), Batched, subject, AccessProblem.StructuralChange);
        }
        Each("Add", typeof(TransformMark), (w, id) => w.Add(id, new TransformMark()));
        Each("TryAdd", typeof(TrapValue), (w, id) => w.TryAdd<TrapValue>(id));
        Each("GetOrAddComponent", typeof(TrapValue), (w, id) => w.GetOrAddComponent<TrapValue>(id));
        Each("Remove", typeof(TrapValue), (w, id) => w.Remove<TrapValue>(id));
        Each("TryRemove", typeof(TransformMark), (w, id) => w.TryRemove<TransformMark>(id));
        Each("RemoveAll", typeof(TrapValue), (w, id) => w.RemoveAll<TrapValue>());
        Each("AddMultiple", typeof(TrapValue), (w, id) => w.AddMultiple(id, new TrapValue()));
        Each("RemoveMultiple", typeof(TrapValue), (w, id) => w.RemoveMultiple<TrapValue>(id));
        Each("RemoveAllMultiple", typeof(TrapValue), (w, id) => w.RemoveAllMultiple<TrapValue>(id));
        Each("Delete", null, (w, id) => w.Delete(id));
        Each("Create", null, (w, _) => w.Create());
        Each("SetParent", typeof(Hierarchy), (w, id) => w.SetParent(id, 0));
        Each("Detach", typeof(Hierarchy), (w, id) => w.Detach(id));
        Each("Sync", null, (w, _) => w.Sync());
    }

    [Test]
    public static void WhatOnlyTheOwningThreadMayDo()
    {
        EcsFilter filter = null;
        Traps("a filter's foreach", Batch((s, w) => { filter = w.Filter().With<TrapOther>().Build(false); s.WriteValues(w); }, (_, _, _) => { foreach (int _ in filter) break; }), Batched, null, AccessProblem.OwningThreadOnly);
        Traps("a filter's first", Batch((s, w) => { filter = w.Filter().With<TrapOther>().Build(false); s.WriteValues(w); }, (_, _, _) => { }, (_, _) => filter.First()), Batched, null, AccessProblem.OwningThreadOnly);
        Traps("rows", Batch((s, w) => { filter = w.Filter().With<TrapValue>().Build(false); s.WriteValues(w); }, (_, _, _) => { foreach (var _ in filter.Rows<TrapValue>()) break; }), Batched, null, AccessProblem.OwningThreadOnly);
        Traps("the lock", Batch((s, w) => s.WriteValues(w), (_, b, _) => b.World.Lock()), Batched, null, AccessProblem.OwningThreadOnly);
    }

    [Test]
    public static void ACommandBufferOfItsOwn() => Traps("CreateCommandBuffer", Batch((s, w) => s.WriteValues(w), (_, b, _) => b.World.CreateCommandBuffer()), Batched, typeof(EntityCommandBuffer), AccessProblem.CommandBuffer);

    [Test]
    public static void AServiceNotDeclared()
    {
        Traps("in turn", InTurn((s, _) => s.Say(), (_, w) => w.Service<TrapService>()), Plain, typeof(TrapService), AccessProblem.UndeclaredService);
        Traps("in a batch", Batch((s, w) => s.WriteValues(w), (_, b, _) => b.World.TryService<TrapService>(out _)), Batched, typeof(TrapService), AccessProblem.UndeclaredService);
    }

    [Test]
    public static void ADependencyNotFinished()
    {
        using var jobs = new JobScheduler(2);
        var world = new EcsWorld { Jobs = jobs };
        int id = world.Create();
        world.Add(id, new TrapValue());
        using var gate = new ManualResetEventSlim();
        AccessProblem? found = null;
        var pipeline = new EcsPipeline<ESystemCategory>(world, Cat);
        pipeline.Register(Cat, w => new AccessProbe(w, s => s.Writes<TrapValue>(w), (s, _) => s.Left = jobs.Schedule(gate.Wait, s.Left)));
        pipeline.Register(Cat, w => new AccessProbeB(w, s => s.Writes<TrapValue>(w), (s, _) =>
        {
            try { world.Get<TrapValue>(id).Value++; }
            catch (EcsAccessException e) { found = e.Problem; }
            gate.Set();
            s.Finish();
            world.Get<TrapValue>(id).Value++;
        }));
        pipeline.Tick(Cat);
        Check.That(found == AccessProblem.UnfinishedDependency, "a declared component is out of reach until CompleteDependency");
        Check.That(world.Get<TrapValue>(id).Value == 1, "and within it after");
        pipeline.Dispose();
    }

    [Test]
    public static void ANestedJobIsHeldToTheSystemsDeclaration()
    {
        static void Nested(EcsWorld world, Action<int, int> body)
        {
            if (world.Jobs == null) body(0, 1);
            else world.Jobs.ScheduleRange(8, 1, body, default, 8).Complete();
        }
        Traps("a job that leaves the declaration", InTurn((s, w) => s.Reads<TrapOther>(w), (_, w) => { int id = First(w); Nested(w, (_, _) => w.Get<TrapValue>(id)); }), Plain, typeof(TrapValue), AccessProblem.UndeclaredWrite);
        Passes("a job that stays inside it", InTurn((s, w) => s.Writes<TrapValue>(w), (_, w) => { int first = First(w); Nested(w, (from, _) => w.Get<TrapValue>(first + from).Value++); }));
    }

    [Test]
    public static void ServicesTakenInTheConstructor()
    {
        var world = new EcsWorld();
        world.SetService(new TrapService());
        var pipeline = new EcsPipeline<ESystemCategory>(world, Cat);
        pipeline.Register(Cat, w => new TrapTaker(w));
        Check.That(pipeline.AccessWarnings.Count == 1 && pipeline.AccessWarnings[0].Contains(nameof(TrapTaker)) && pipeline.AccessWarnings[0].Contains(nameof(TrapService)), "in turn it is a warning");
        pipeline.Register(Cat, w => new AccessProbe(w, s => s.ReadsService<TrapService>(w)));
        pipeline.Register(Cat, w => new AccessProbeB(w, _ => w.Service<TrapService>()));
        Check.That(pipeline.AccessWarnings.Count == 1, "one that declares it, and one that declares nothing at all, are fine");
        EcsAccessException caught = null;
        try { pipeline.Register(Cat, w => new TrapBatch(w, (s, _) => { w.Service<TrapService>(); s.WriteValues(w); s.Say().Detached(); }, (_, _, _) => { })); }
        catch (EcsAccessException e) { caught = e; }
        Check.That(caught?.Problem == AccessProblem.UndeclaredService && caught.Subject == typeof(TrapService) && Regex.IsMatch(caught.Message, "ReadService"), "a detached system is refused");
        pipeline.Dispose();
    }

    [Test]
    public static void WhatIsAllowed()
    {
        Passes("own entities in a batch", Batch((s, w) => s.WriteValues(w), (s, b, c) => { foreach (int id in b) s.Values[id].Value++; }));
        Passes("other entities' components that no member writes", Batch((s, w) => { s.WriteValues(w); s.ReadsOthers(w); }, (s, b, c) => { int other = b.EndPage * 64; if (s.ReadOthers.Has(other)) _ = s.ReadOthers[other].Value; }));
        Passes("membership", Batch((s, w) => s.WriteValues(w), (_, b, _) => { for (int id = 1; id < 100; id++) if (b.World.Have<TrapTag>(id) && b.World.Have<TrapOther>(id)) return; }));
        Passes("commands in the buffer given", Batch((s, w) => s.WriteValues(w), (_, b, commands) => { foreach (int id in b) { commands.Set(id, new TrapOther { Value = 1 }, id); break; } }));
        Passes("End writes any entity", Batch((s, w) => s.WriteValues(w), (_, _, _) => { }, (s, w) => s.Values[First(w)].Value++));
        Passes("a system that declares nothing", p => p.Register(Cat, w => new AccessProbe(w, _ => { }, (_, world) => { int id = First(world); world.Get<TrapValue>(id).Value++; world.TryAdd<TransformMark>(id); world.Service<TrapService>(); })));
        Passes("a group with a member that declares nothing", p =>
        {
            p.Register(Cat, w => new TrapBatchB(w));
            p.Register(Cat, w => new TrapBatch(w, (s, world) => s.Values = world.GetComponentsPool<TrapValue>(), (s, b, c) => { foreach (int id in b) s.Values[id].Value++; }, (_, world) => world.Delete(world.Create())));
        });
        Passes("another world's components", InTurn((s, _) => s.Say(), (_, _) => { var other = new EcsWorld(); other.Add(other.Create(), new TrapValue()); }));
        Passes("code after the pipeline", InTurn((s, _) => s.Say(), (_, _) => { }));
        var free = new EcsWorld();
        free.Add(free.Create(), new TrapValue());
        foreach (int id in free.Filter().With<TrapValue>().Build()) free.Get<TrapValue>(id).Value++;
    }
}

struct TransformMark : IComponent { public int Value; }

/// <summary>Writes TrapValue of its own entities.</summary>
sealed class TrapBatchB(EcsWorld world) : TrapBatch(world, (s, w) => s.WriteValues(w), (s, b, c) => { foreach (int id in b) s.Values[id].Value++; });
#endif
