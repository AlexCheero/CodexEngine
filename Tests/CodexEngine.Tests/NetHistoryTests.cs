using CodexECS;
using CodexNetworking.FixedPoint;
using CodexNetworking.History;

namespace CodexEngine.Tests;

/// <summary>Snapshots, rollback and replay, hashes, the tick clock and the input buffer.</summary>
static class NetHistoryTests
{
    [SimulationState] public struct Body : IComponent { public Fix64 X, Y, Dx, Dy; }
    [SimulationState] public struct Life : IComponent { public int Left; }
    [SimulationState] public struct Slow : IComponent { }
    [SimulationState] public struct Dice : IComponent { public FixRandom Random; }
    /// <summary>Not simulation state: a rollback leaves it alone.</summary>
    public struct Look : IComponent { public int Color; }

    static SimulationRegistry Registry()
    {
        var registry = new SimulationRegistry();
        registry.Register<Slow>();
        registry.Register<Life>();
        registry.Register<Body>();
        registry.Register<Dice>();
        registry.Register<Body>(); // (twice is once)
        registry.Seal();
        registry.Seal();
        return registry;
    }

    /// <summary>A small deterministic game: bodies move, age, get and lose a tag, die and are born, all by a random stream kept in the world.
    /// It stays within one page of 64 slots: EcsWorld.RestoreState keeps the versions of pages first used after the capture, so a replay
    /// that makes and deletes entities there does not end with the versions (and so the hash) of the straight run.</summary>
    sealed class Game : ISimulationStep
    {
        public readonly EcsWorld World = new();
        public readonly int Master;
        readonly EcsFilter _bodies;
        public List<(int Tick, bool Again)> Steps = [];

        public Game(ulong seed)
        {
            _bodies = World.Filter().With<Body>().With<Life>().Build(gateSystem: false);
            Master = World.Create();
            World.Add(Master, new Dice { Random = new FixRandom(seed) });
            for (int i = 0; i < 40; i++) Spawn(ref World.Get<Dice>(Master).Random);
        }

        void Spawn(ref FixRandom random)
        {
            FixVector2 way = random.NextDirection2();
            int life = random.NextInt(5, 60);
            Fix64 x = random.Range(-10, 10);
            int id = World.Create();
            World.Add(id, new Body { X = x, Dx = way.X, Dy = way.Y });
            World.Add(id, new Life { Left = life });
        }

        public void Step(EcsWorld world, int tick, bool resimulating)
        {
            Steps.Add((tick, resimulating));
            FixRandom random = world.Get<Dice>(Master).Random;
            var dead = new List<int>();
            foreach (int id in _bodies)
            {
                ref var body = ref world.Get<Body>(id);
                Fix64 pace = world.Have<Slow>(id) ? Fix64.Half : Fix64.One;
                body.X += body.Dx * pace;
                body.Y += body.Dy * pace;
                if (--world.Get<Life>(id).Left <= 0) dead.Add(id);
            }
            dead.Sort();
            foreach (int id in dead)
            {
                world.Delete(id);
                Spawn(ref random);
                if (random.NextInt(3) == 0 && world.EntitiesCount < 60) Spawn(ref random);
            }
            var living = new List<int>();
            foreach (int id in _bodies) living.Add(id);
            living.Sort();
            foreach (int id in living)
            {
                if (random.NextInt(8) != 0) continue;
                if (world.Have<Slow>(id)) world.Remove<Slow>(id);
                else world.Add(id, new Slow());
            }
            world.Get<Dice>(Master).Random = random;
        }
    }

    [Test]
    public static void AReplayedPastEndsInTheSameState()
    {
        SimulationRegistry registry = Registry();
        Game straight = new(3), rolled = new(3);
        SimulationLoop a = new(straight.World, straight, registry, 32), b = new(rolled.World, rolled, registry, 32);
        a.Start();
        b.Start();
        var hashes = new Dictionary<int, ulong> { [0] = a.HashCurrent() };
        var random = new Random(5);
        int rollbacks = 0;
        long replayed = 0;
        for (int i = 0; i < 400; i++)
        {
            a.Advance();
            hashes[a.Tick] = a.HashCurrent();
            b.Advance();
            if (random.Next(3) == 0)
            {
                int back = random.Next(0, Math.Min(b.Tick, 31) + 1);
                rolled.Steps.Clear();
                Check.That(b.Rollback(b.Tick - back), "a tick in the history");
                Check.That(rolled.Steps.SequenceEqual(Enumerable.Range(b.Tick - back, back).Select(t => (t, true))), "each tick after it is stepped again, marked as such");
                rollbacks++;
                replayed += back;
            }
            Check.That(b.Tick == a.Tick && b.HashCurrent() == hashes[b.Tick], $"tick {a.Tick}: the same state");
            Check.That(WorldHash.Compute(b.World, registry) == hashes[b.Tick], "the live world hashes as its snapshot");
            for (int t = Math.Max(0, b.Tick - 31); t <= b.Tick; t++) Check.That(b.TryHash(t, out ulong hash) && hash == hashes[t], $"snapshot {t}");
        }
        Check.That(b.RollbackCount == rollbacks && b.ResimulatedTicks == replayed && !b.IsResimulating, "counted");
        Check.That(!b.TryHash(b.Tick - 32, out _) && !b.Rollback(b.Tick - 32) && !b.Rollback(b.Tick + 1), "older than the history, and the future");
        Check.That(hashes.Values.Distinct().Count() == hashes.Count, "every tick differs from every other");
    }

    /// <summary>Changing the past gives the present the change would have led to.</summary>
    [Test]
    public static void ACorrectedPastLeadsToTheCorrectedPresent()
    {
        SimulationRegistry registry = Registry();
        Game truth = new(8), guess = new(8);
        SimulationLoop a = new(truth.World, truth, registry, 16), b = new(guess.World, guess, registry, 16);
        a.Start(100);
        b.Start(100);
        a.Advance(5);
        b.Advance(12);
        static void Change(Game game) => game.World.Get<Dice>(game.Master).Random = new FixRandom(999);
        Change(truth);
        a.Advance(7);
        Check.That(a.HashCurrent() != b.HashCurrent(), "different so far");
        Check.That(b.Rollback(105, () => Change(guess)), "back to tick 105");
        Check.That(b.Tick == 112 && a.HashCurrent() == b.HashCurrent(), "the same present");
        Check.That(b.Rollback(105) && a.HashCurrent() == b.HashCurrent(), "the corrected snapshot replaced the old one");
        bool threw = false;
        var failing = new SimulationLoop(guess.World, new Thrower(), registry, 4);
        failing.Start();
        failing.History.Save(guess.World, 0);
        try { failing.Advance(); } catch (InvalidOperationException) { threw = true; }
        Check.That(threw && failing.Tick == 0 && !failing.IsResimulating, "a step that throws does not advance the tick");
    }

    sealed class Thrower : ISimulationStep { public void Step(EcsWorld world, int tick, bool resimulating) => throw new InvalidOperationException(); }

    [Test]
    public static void HashesSeeEveryPartOfTheState()
    {
        SimulationRegistry registry = Registry();
        var world = new EcsWorld();
        var ids = new List<int>();
        for (int i = 0; i < 150; i++)
        {
            int id = world.Create();
            ids.Add(id);
            world.Add(id, new Body { X = i });
            if (i % 2 == 0) world.Add(id, new Life { Left = i });
        }
        ulong Live()
        {
            ulong live = WorldHash.Compute(world, registry);
            var state = new WorldState(new WorldStatePool());
            world.CaptureState(state, registry.ComponentIds);
            Check.That(WorldHash.Compute(state, registry) == live, "a capture hashes as the world");
            return live;
        }
        ulong start = Live();
        world.Add(ids[3], new Look { Color = 4 });
        Check.That(Live() == start, "a component outside the registry does not count");
        ref var body = ref world.Get<Body>(ids[149]);
        body.Dy = Fix64.Epsilon;
        Check.That(Live() != start, "one raw step in the last entity");
        world.Get<Body>(ids[149]).Dy = 0;
        Check.That(Live() == start, "and back");
        world.Add(ids[7], new Slow());
        ulong tagged = Live();
        Check.That(tagged != start, "a tag");
        world.Remove<Slow>(ids[7]);
        world.Add(ids[8], new Slow());
        Check.That(Live() != tagged && Live() != start, "on another entity");
        world.Remove<Slow>(ids[8]);
        (world.Get<Body>(ids[0]).X, world.Get<Body>(ids[1]).X) = (world.Get<Body>(ids[1]).X, world.Get<Body>(ids[0]).X);
        Check.That(Live() != start, "two values swapped");
        (world.Get<Body>(ids[0]).X, world.Get<Body>(ids[1]).X) = (world.Get<Body>(ids[1]).X, world.Get<Body>(ids[0]).X);
        world.Remove<Life>(ids[10]);
        Check.That(Live() != start, "a component gone");
        world.Add(ids[10], new Life { Left = 10 });
        Check.That(Live() == start, "back again: where a value was before does not matter");
        int extra = world.Create();
        world.Delete(extra);
        Check.That(Live() != start, "a used slot differs from a fresh one, as the next entity made there will");

        bool threw = false;
        try { WorldHash.Compute(new WorldState(new WorldStatePool()), registry); } catch (InvalidOperationException) { threw = true; }
        Check.That(threw, "a state never captured has no hash");
        threw = false;
        try { WorldHash.Compute(world, new SimulationRegistry()); } catch (InvalidOperationException) { threw = true; }
        Check.That(threw, "nor has a registry that is not sealed");
    }

    /// <summary>Hashes are compared between machines and versions of a session, so the function itself must not change.</summary>
    [Test]
    public static void TheHasherIsStableAndCountsLength()
    {
        ulong Of(params byte[] bytes) { var h = StateHasher.Create(); h.Add(bytes); return h.Hash; }
        var seen = new HashSet<ulong>();
        for (int length = 0; length < 40; length++) Check.That(seen.Add(Of(new byte[length])), $"{length} zeros");
        var random = new Random(1);
        var data = new byte[37];
        random.NextBytes(data);
        ulong hash = Of(data);
        for (int bit = 0; bit < data.Length * 8; bit++)
        {
            data[bit / 8] ^= (byte)(1 << bit % 8);
            Check.That(Of(data) != hash, "any bit changes it");
            data[bit / 8] ^= (byte)(1 << bit % 8);
        }
        StateHasher a = StateHasher.Create(), b = StateHasher.Create();
        a.Add(-5); a.Add(7L);
        b.Add(0xFFFFFFFBUL); b.Add(7UL);
        Check.That(a.Hash == b.Hash && a.Hash == Golden, $"golden {a.Hash}");
    }

    const ulong Golden = 15877319940996753155;

    [Test]
    public static void TheRegistryOrdersByNameNotByRegistration()
    {
        SimulationRegistry one = Registry(), two = new();
        two.RegisterFromAttributes(typeof(NetHistoryTests).Assembly);
        two.Seal();
        Check.That(one.Count == 4 && one.IsSealed && Enumerable.Range(0, 4).Select(one.NameAt).SequenceEqual(Enumerable.Range(0, 4).Select(one.NameAt).Order(StringComparer.Ordinal)), "by name");
        foreach (int id in new[] { ComponentMeta<Body>.Id, ComponentMeta<Life>.Id, ComponentMeta<Slow>.Id, ComponentMeta<Dice>.Id })
        {
            Check.That(one.Contains(id) && two.Contains(id) && one.ComponentIdAt(one.IndexOf(id)) == id && one.ComponentIds[one.IndexOf(id)] == id, "every marked component is found");
            Check.That(one.IsTag(one.IndexOf(id)) == (id == ComponentMeta<Slow>.Id) && one.HasherAt(one.IndexOf(id)) == null == (id == ComponentMeta<Slow>.Id), "a tag has no payload");
        }
        Check.That(!two.Contains(ComponentMeta<Look>.Id) && one.IndexOf(ComponentMeta<Look>.Id) == -1, "an unmarked one is not");
        static bool Throws(Action a) { try { a(); return false; } catch (InvalidOperationException) { return true; } }
        Check.That(Throws(() => one.Register<Look>()) && Throws(() => _ = new SimulationRegistry().ComponentIds.Length), "sealed is final; unsealed is unusable");
    }

    [Test]
    public static void TheHistoryIsARingOfTicks()
    {
        SimulationRegistry registry = Registry();
        var world = new EcsWorld();
        int id = world.Create();
        world.Add(id, new Life());
        var history = new StateHistory(8, registry);
        Check.That(history.IsEmpty && history.IsEnabled && history.Capacity == 8 && !history.Contains(0) && !history.TryRestore(world, 0) && history.Registry == registry, "empty");
        for (int t = 5; t < 30; t++)
        {
            world.Get<Life>(id).Left = t * 10;
            history.Save(world, t);
            Check.That(history.NewestTick == t && history.OldestTick == Math.Max(5, t - 7), $"holds {history.OldestTick} to {t}");
        }
        for (int t = 0; t < 40; t++) Check.That(history.Contains(t) == t is >= 22 and < 30 && history.TryGet(t, out var state) == history.Contains(t) && (state != null) == history.Contains(t), $"tick {t}");
        Check.That(history.PayloadBytes > 0, "the size of what it holds");
        Check.That(history.TryRestore(world, 25) && world.Get<Life>(id).Left == 250 && history.NewestTick == 25 && !history.Contains(26) && history.Contains(24), "restoring forgets what came after");
        history.Clear();
        Check.That(history.IsEmpty && !history.Contains(25), "cleared");
        history.Save(world, 3);
        history.Release();
        Check.That(!history.Contains(3) && history.PayloadBytes == 0 && history.Pool.FreePages > 0, "released into the pool");

        var none = new StateHistory(0, registry);
        none.Save(world, 1);
        Check.That(!none.IsEnabled && !none.Contains(1) && !none.TryGet(1, out _) && !none.TryRestore(world, 1), "capacity 0 keeps nothing");
        static bool Throws(Action a) { try { a(); return false; } catch (ArgumentException) { return true; } }
        Check.That(Throws(() => new StateHistory(3, registry)) && Throws(() => new StateHistory(-8, registry)) && Throws(() => new StateHistory(4, null)) && Throws(() => new StateHistory(4, new SimulationRegistry())) && Throws(() => new StateHistory(4, registry, null)), "bad arguments");
    }

    [Test]
    public static void AFullRestoreBringsEntitiesBackAValueRestoreDoesNot()
    {
        SimulationRegistry registry = Registry();
        (EcsWorld World, int A, int B) Make()
        {
            var world = new EcsWorld();
            int a = world.Create(), b = world.Create();
            world.Add(a, new Life { Left = 1 });
            world.Add(b, new Life { Left = 2 });
            world.Add(a, new Look { Color = 3 });
            return (world, a, b);
        }
        var (full, x, y) = Make();
        var history = new StateHistory(4, registry);
        history.Save(full, 0);
        full.Get<Life>(x).Left = 9;
        full.Get<Look>(x).Color = 8;
        full.Delete(y);
        int late = full.Create();
        full.Add(late, new Life { Left = 7 });
        history.TryRestore(full, 0);
        Check.That(full.Get<Life>(x).Left == 1 && full.Get<Life>(y).Left == 2 && full.Get<Look>(x).Color == 8 && full.EntitiesCount == 2, "the entities of then, their state of then; what is not simulation stays");

        var (values, p, q) = Make();
        history = new StateHistory(4, registry) { ValuesOnly = true };
        history.Save(values, 0);
        values.Get<Life>(p).Left = 9;
        values.Add(p, new Slow());
        values.Delete(q);
        late = values.Create();
        values.Add(late, new Body { X = 7 });
        history.TryRestore(values, 0);
        Check.That(values.Get<Life>(p).Left == 1 && !values.Have<Slow>(p) && values.Get<Body>(late).X == 7 && values.EntitiesCount == 2, "values only: entities stay as they are now");

        var (scoped, s, t) = Make();
        history = new StateHistory(4, registry) { ValuesOnly = true, Scope = ComponentMeta<Look>.Id };
        history.Save(scoped, 0);
        scoped.Get<Life>(s).Left = 9;
        scoped.Get<Life>(t).Left = 9;
        history.TryRestore(scoped, 0);
        Check.That(scoped.Get<Life>(s).Left == 1 && scoped.Get<Life>(t).Left == 9, "scoped: only entities with the scope's component go back");
    }

    enum Phase { Sim }

    sealed class Ager(EcsWorld world) : EcsSystem
    {
        readonly EcsFilter _all = world.Filter().With<Life>().Build();
        public override void Tick(EcsWorld world) { foreach (int id in _all) world.Get<Life>(id).Left++; }
    }

    [Test]
    public static void APipelineGroupCanBeTheStep()
    {
        var world = new EcsWorld();
        int id = world.Create();
        world.Add(id, new Life());
        var pipeline = new EcsPipeline<Phase>(world, Phase.Sim);
        pipeline.Register(Phase.Sim, w => new Ager(w));
        var loop = new SimulationLoop(world, new PipelineStep<Phase>(pipeline, Phase.Sim), Registry(), 8);
        loop.Start();
        loop.Advance(6);
        Check.That(world.Get<Life>(id).Left == 6 && loop.Rollback(2) && world.Get<Life>(id).Left == 6 && loop.World == world, "advanced and replayed by the pipeline");
        Check.That(loop.Rollback(2, () => world.Get<Life>(id).Left = 100) && world.Get<Life>(id).Left == 104, "from a corrected tick");
    }

    [Test]
    public static void TheClockTurnsTimeIntoWholeTicks()
    {
        var clock = new TickClock(0.25, 4);
        Check.That(clock.TickDuration == 0.25 && clock.Advance(0.2) == 0 && clock.Alpha == 0.8 && clock.Advance(0.05) == 1 && clock.Alpha < 1e-9, "the rest carries over");
        Check.That(clock.Advance(0.875) == 3 && clock.Alpha == 0.5 && clock.Advance(-5) == 0 && clock.Alpha == 0.5, "time does not run back");
        Check.That(clock.Advance(2.5) == 4 && clock.DroppedTicks == 6 && clock.Alpha is >= 0 and < 1, $"a long stall is cut: {clock.DroppedTicks} dropped");
        clock.RateScale = 9;
        Check.That(clock.RateScale == 2, "the rate is bounded above");
        clock.Reset();
        clock.RateScale = 0;
        Check.That(clock.RateScale == 0.5 && clock.Advance(1) == 2 && clock.DroppedTicks == 0, "and below: half speed");
        clock.Reset();
        Check.That(clock.RateScale == 1 && clock.Alpha == 0, "reset");
        var steady = new TickClock(1 / 60.0);
        int ticks = 0;
        for (int i = 0; i < 144 * 100; i++) ticks += steady.Advance(1 / 144.0);
        Check.That(ticks is >= 5999 and <= 6000 && steady.DroppedTicks == 0, $"100 seconds at 144 frames a second: {ticks} ticks");
        static bool Throws(Action a) { try { a(); return false; } catch (ArgumentException) { return true; } }
        Check.That(Throws(() => new TickClock(0)) && Throws(() => new TickClock(1, 0)), "bad arguments");
    }

    /// <summary>Random sets against a plain dictionary, and prediction repeats the last confirmed input before the tick.</summary>
    [Test]
    public static void TheInputBufferRemembersAndPredicts()
    {
        var random = new Random(6);
        var buffer = new InputBuffer<int>(32);
        Check.That(!buffer.HasConfirmed && !buffer.Resolve(5, out int none) && none == 0, "empty");
        var model = new Dictionary<int, (int Input, bool Confirmed)>();
        int latest = int.MinValue;
        int now = 0;
        for (int i = 0; i < 20000; i++)
        {
            if (random.Next(3) == 0) now++;
            int tick = Math.Max(0, now - random.Next(0, 40));
            bool confirmed = random.Next(2) == 0;
            bool expected = !(latest != int.MinValue && tick <= latest - 32) && !(model.TryGetValue(tick, out var old) && old.Confirmed && !confirmed);
            // (an older tick may not take the slot of a newer one that is still in use: the test keeps inside the ring)
            if (model.Keys.Any(t => t != tick && (t & 31) == (tick & 31) && t > tick)) continue;
            Check.That(buffer.Set(tick, i, confirmed) == expected, $"set {tick}, latest {latest}");
            if (expected)
            {
                foreach (int same in model.Keys.Where(t => (t & 31) == (tick & 31) && t != tick).ToArray()) model.Remove(same);
                model[tick] = (i, confirmed);
                if (confirmed) latest = Math.Max(latest, tick);
            }
            Check.That(buffer.HasConfirmed == (latest != int.MinValue) && (latest == int.MinValue || buffer.LatestConfirmedTick == latest), "latest confirmed");
            for (int t = Math.Max(0, now - 45); t < now + 5; t++)
            {
                bool there = model.TryGetValue(t, out var entry);
                Check.That(buffer.TryGet(t, out int input, out bool sure) == there && input == entry.Input && sure == entry.Confirmed && buffer.IsConfirmed(t) == entry.Confirmed, $"tick {t}");
                bool exact = buffer.Resolve(t, out int resolved);
                int back = t;
                while (back > t - 32 && !(model.TryGetValue(back, out entry) && entry.Confirmed)) back--;
                Check.That(exact == (back == t) && resolved == (back > t - 32 ? entry.Input : 0), $"resolve {t}");
            }
        }
        buffer.Clear();
        Check.That(!buffer.HasConfirmed && !buffer.TryGet(now, out _, out _) && buffer.Capacity == 32, "cleared");
        bool threw = false;
        try { _ = new InputBuffer<int>(12); } catch (ArgumentException) { threw = true; }
        Check.That(threw, "capacity is a power of two");
    }
}
