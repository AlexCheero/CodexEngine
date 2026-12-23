using System.Runtime.CompilerServices;
using CodexECS;

namespace CodexEngine.Tests;

struct AccessValue : IComponent { public int Value; }
struct AccessOther : IComponent { public int Value; }
struct AccessTag : IComponent { }
struct AccessMark { }
sealed class AccessShared { public int Value; }

/// <summary>A system whose declaration and tick are given: the constructor hands itself over, the tick is a delegate.</summary>
class AccessProbe : EcsSystem
{
    readonly Action<AccessProbe, EcsWorld> tick;
    public AccessProbe(EcsWorld world, Action<AccessProbe> declare, Action<AccessProbe, EcsWorld> tick = null) { this.tick = tick; declare(this); }
    public ComponentAccess Say() => Declare();
    public SystemOrder State() => Order();
    public ComponentsReader<T> Reads<T>(EcsWorld world) => Read<T>(world);
    public ComponentsPool<T> Writes<T>(EcsWorld world) => Write<T>(world);
    public T ReadsService<T>(EcsWorld world) where T : class => ReadService<T>(world);
    public T WritesService<T>(EcsWorld world) where T : class => WriteService<T>(world);
    public JobHandle Left { get => Dependency; set => Dependency = value; }
    public void Finish() => CompleteDependency();
    public override void Tick(EcsWorld world) => tick?.Invoke(this, world);
}
/// <summary>A second type, as a type stands once in a group.</summary>
sealed class AccessProbeB(EcsWorld world, Action<AccessProbe> declare, Action<AccessProbe, EcsWorld> tick = null) : AccessProbe(world, declare, tick);
sealed class AccessProbeC(EcsWorld world, Action<AccessProbe> declare, Action<AccessProbe, EcsWorld> tick = null) : AccessProbe(world, declare, tick);

/// <summary>What systems declare: the helpers that declare and give at once, conflicts, and what the pipeline makes of it.</summary>
static class AccessTests
{
    const ESystemCategory Cat = ESystemCategory.FixedUpdate;

    static bool Conflict(ComponentAccess a, ComponentAccess b)
    {
        bool found = a.ConflictsWith(b);
        Check.That(found == b.ConflictsWith(a), "a conflict goes both ways");
        return found;
    }

    [Test]
    public static void AReaderGivesThePoolsElements()
    {
        var world = new EcsWorld();
        int id = world.Create();
        world.Add(id, new AccessValue { Value = 5 });
        var pool = world.GetComponentsPool<AccessValue>();
        var reader = world.GetComponentsReader<AccessValue>();
        Check.That(Unsafe.AreSame(ref pool[id], ref Unsafe.AsRef(in reader[id])), "the reader's element is the pool's");
        Check.That(reader.Has(id) && !reader.Has(id + 1) && reader.Length == 1, "and so are its members");
        var filter = world.Filter().With<AccessValue>().Build();
        foreach (var chunk in filter.Chunks())
            Check.That(Unsafe.AreSame(ref pool.Page(chunk)[0], ref Unsafe.AsRef(in reader.Page(chunk)[0])), "and its pages");
    }

    [Test]
    public static void ConflictsAreFoundByComponentAndResource()
    {
        static ComponentAccess New() => new();
        Check.That(!Conflict(New().Read<AccessValue>(), New().Read<AccessValue>()), "two readers of a component");
        Check.That(Conflict(New().Read<AccessValue>(), New().Write<AccessValue>()), "a reader and a writer");
        Check.That(Conflict(New().Write<AccessValue>(), New().Write<AccessValue>()), "two writers");
        Check.That(!Conflict(New().Write<AccessValue>(), New().Write<AccessOther>()), "writers of different components");
        Check.That(!Conflict(New().ReadResource<AccessShared>(), New().ReadResource<AccessShared>()), "two readers of a resource");
        Check.That(Conflict(New().ReadResource<AccessShared>(), New().WriteResource<AccessShared>()), "a reader and a writer of a resource");
        Check.That(Conflict(New().WriteResource<AccessShared>(), New().WriteResource<AccessShared>()), "two writers of a resource");
        Check.That(!Conflict(New().Write<AccessValue>(), New().WriteResource<AccessValue>()), "a component and a resource of one name are two things");
        var both = New().Write<AccessValue>().Read<AccessValue>();
        Check.That(both.MayWrite<AccessValue>() && both.Touches<AccessValue>(), "a write stays one when the read is declared after it");
    }

    [Test]
    public static void TheHelpersDeclareWhatTheyGive()
    {
        var world = new EcsWorld();
        var shared = new AccessShared();
        world.SetService(shared);
        world.SetService("text");
        var probe = new AccessProbe(world, s =>
        {
            s.Reads<AccessValue>(world);
            s.Writes<AccessOther>(world);
            Check.That(s.ReadsService<string>(world) == "text" && s.WritesService<AccessShared>(world) == shared, "the services themselves");
        });
        var access = probe.Say();
        Check.That(access.Touches<AccessValue>() && !access.MayWrite<AccessValue>() && access.MayWrite<AccessOther>(), "components");
        Check.That(access.TouchesResource<string>() && !access.MayWriteResource<string>() && access.MayWriteResource<AccessShared>(), "services");
        foreach (var tag in new Action[] { () => probe.Reads<AccessTag>(world), () => probe.Writes<AccessTag>(world) })
        {
            string said = null;
            try { tag(); }
            catch (EcsException e) { said = e.Message; }
            Check.That(said != null && said.Contains(nameof(AccessTag)) && said.Contains(nameof(AccessProbe)), $"a tag has no components to give: {said}");
        }
        // (a component type nobody owns still stands for a shared thing)
        Check.That(new ComponentAccess().Write<AccessTag>().MayWrite<AccessTag>(), "a declaration on a tag type itself stays allowed");
    }

    [Test]
    public static void TheEffectiveAccessHasTheOrder()
    {
        var pipeline = new EcsPipeline<ESystemCategory>(new EcsWorld(), Cat);
        var silent = pipeline.Register(Cat, w => new T00(w));
        Check.That(silent.Effective == null, "a system that declares nothing has none");
        var access = pipeline.Register(Cat, w => new AccessProbe(w, s =>
        {
            s.Say().Read<AccessValue>();
            s.State().Needs<AccessMark>().Makes<AccessTag>().Ends<AccessOther>().After<T00>().Before<T01>();
        })).Effective;
        Check.That(access.Touches<AccessValue>(), "what it declared");
        Check.That(access.TouchesResource<AccessMark>() && !access.MayWriteResource<AccessMark>(), "a mark it needs is read");
        Check.That(access.MayWriteResource<AccessTag>() && access.MayWriteResource<AccessOther>(), "one it makes or ends is written");
        Check.That(access.MayWriteResource<AccessProbe>(), "itself");
        Check.That(access.MayWriteResource<T00>() && access.MayWriteResource<T01>(), "and those it stands after or before");
        pipeline.Dispose();
    }

    [Test]
    public static void SystemsRelatedByAMarkWaitForEachOther()
    {
        using var jobs = new JobScheduler(2);
        var world = new EcsWorld { Jobs = jobs };
        using var gate = new ManualResetEventSlim();
        JobHandle first = default;
        bool waits = false, apart = false;
        var pipeline = new EcsPipeline<ESystemCategory>(world, Cat);
        pipeline.Register(Cat, w => new AccessProbe(w, s => { s.Say(); s.State().Makes<AccessMark>(); }, (s, _) => first = s.Left = jobs.Schedule(gate.Wait, s.Left)));
        pipeline.Register(Cat, w => new AccessProbeB(w, s => s.Say(), (s, _) => apart = s.Left.IsCompleted));
        pipeline.Register(Cat, w => new AccessProbeC(w, s => { s.Say(); s.State().Needs<AccessMark>(); }, (s, _) =>
        {
            waits = s.Left.Equals(first) && !first.IsCompleted;
            gate.Set();
            s.Finish();
        }));
        pipeline.Tick(Cat);
        Check.That(waits, "the one that needs the mark is given the maker's job to wait for");
        Check.That(apart, "one with no part in it is not");
        pipeline.Dispose();
    }

    [Test]
    public static void AFailedJobReachesTheSyncPoint()
    {
        // (two jobs on one component, so the second takes the place of the first in the records)
        using var jobs = new JobScheduler(2);
        var world = new EcsWorld { Jobs = jobs };
        int ran = 0;
        var write = new ComponentAccess().Write<AccessValue>();
        for (int round = 0; round < 50; round++)
        {
            world.Dependencies.Add(write, jobs.Schedule(() => throw new InvalidOperationException("planted"), world.Dependencies.Get(write)));
            if (round % 2 == 0) Thread.Yield();
            world.Dependencies.Add(write, jobs.Schedule(() => Interlocked.Increment(ref ran), world.Dependencies.Get(write)));
            string said = null;
            try { world.Sync(); }
            catch (InvalidOperationException e) { said = e.Message; }
            Check.That(said == "planted", "the failure of a job that is finished and replaced is not lost");
            Check.That(ran == round + 1, "and the sync point still finished the other");
            world.Sync();
        }
    }
}
