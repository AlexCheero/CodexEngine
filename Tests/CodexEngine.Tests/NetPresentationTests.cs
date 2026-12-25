using CodexECS;
using CodexNetworking.History;
using CodexNetworking.Sync.StateSync;

namespace CodexEngine.Tests;

/// <summary>What a shooter saw and what a player sees: lag compensation and the smoothing of corrections.</summary>
static class NetPresentationTests
{
    public struct Place : IComponent { public float X; }
    public struct Stance : IComponent { public int Crouch; }
    public struct Marked : IComponent { }
    public struct Target : IComponent { public int Team; }
    public struct Boss : IComponent { public int Rank; }
    public struct Elsewhere : IComponent { public int V; }

    sealed class PlaceMath : IInterpolator<Place>, IOffsetMath<Place>
    {
        public Place Interpolate(in Place from, in Place to, float alpha) => new() { X = from.X + (to.X - from.X) * alpha };
        public Place Difference(in Place before, in Place after) => new() { X = before.X - after.X };
        public Place Add(in Place value, in Place offset) => new() { X = value.X + offset.X };
        public Place Scale(in Place offset, float factor) => new() { X = offset.X * factor };
        public float Magnitude(in Place offset) => Math.Abs(offset.X);
    }

    static bool Throws<E>(Action action) where E : Exception { try { action(); return false; } catch (E) { return true; } }

    static SimulationRegistry Registry()
    {
        var registry = new SimulationRegistry();
        registry.Register<Place>(); registry.Register<Stance>(); registry.Register<Marked>(); registry.Register<Target>(); registry.Register<Boss>();
        registry.Seal();
        return registry;
    }

    /// <summary>Seventy entities (more than a page); at tick t entity i stands at 1000 i + 10 t and crouches t ticks deep. Ticks 0 to 20 are in the history.</summary>
    static (EcsWorld World, StateHistory History, int[] Ids) Field()
    {
        var world = new EcsWorld();
        var history = new StateHistory(32, Registry());
        var ids = new int[70];
        for (int i = 0; i < ids.Length; i++)
        {
            ids[i] = world.Create();
            world.Add(ids[i], new Place()); world.Add(ids[i], new Stance());
            if (i % 2 == 0) world.Add(ids[i], new Target());
            if (i == 1) world.Add(ids[i], new Boss());
        }
        for (int tick = 0; tick <= 20; tick++) { Move(world, ids, tick); history.Save(world, tick); }
        return (world, history, ids);
    }

    static void Move(EcsWorld world, int[] ids, int tick)
    {
        for (int i = 0; i < ids.Length; i++) { world.Get<Place>(ids[i]).X = At(i, tick); world.Get<Stance>(ids[i]).Crouch = tick; }
    }

    static float At(int i, double tick) => (float)(1000 * i + 10 * tick);

    static void WithInterpolator(Action body)
    {
        var saved = NetInterpolator<Place>.Instance;
        NetInterpolator<Place>.Instance = new PlaceMath();
        try { body(); } finally { NetInterpolator<Place>.Instance = saved; }
    }

    [Test]
    public static void AViewLagSurvivesTheWire()
    {
        for (int i = 0; i < 2000; i++)
        {
            double view = 100000 - i * 0.1273;
            Check.That(Math.Abs(ViewLag.Decode(100000, ViewLag.Encode(100000, view)) - view) <= 0.5 / ViewLag.SubTicks + 1e-9, $"a view at {view}");
        }
        Check.That(ViewLag.Encode(10, 11) == 0 && ViewLag.Encode(10, 10) == 0 && ViewLag.Encode(10, double.NaN) == 0 && ViewLag.Encode(5000, 1) == ushort.MaxValue && ViewLag.Encode(1, double.NegativeInfinity) == ushort.MaxValue, "the ends are clamped");
    }

    [Test]
    public static void ARewindShowsThePastAndRestoresThePresent() => WithInterpolator(() =>
    {
        var (world, history, ids) = Field();
        var lag = new LagCompensator(12).Track<Place>().Track<Stance>().Track<Place>();
        foreach (var (view, crouch) in new[] { (15.0, 15), (14.25, 14), (14.75, 15), (20.0, 20), (19.5, 20) })
        {
            Check.That(lag.Rewind(world, history, view, ids[3]) && lag.IsRewound && lag.RewoundTick == view && lag.RewoundValues == 2 * 69, $"to {view}: {lag.RewoundValues} values");
            for (int i = 0; i < ids.Length; i++)
            {
                double tick = i == 3 ? 20 : view;
                Check.Near(world.Get<Place>(ids[i]).X, At(i, tick), 0.01f, $"entity {i} at {view}");
                Check.That(world.Get<Stance>(ids[i]).Crouch == (i == 3 ? 20 : crouch), $"without an interpolator the nearer tick: {world.Get<Stance>(ids[i]).Crouch} at {view}");
            }
            lag.Restore(world);
            for (int i = 0; i < ids.Length; i++) Check.That(world.Get<Place>(ids[i]).X == At(i, 20) && world.Get<Stance>(ids[i]).Crouch == 20, "the present is back");
            Check.That(!lag.IsRewound, "restored");
            lag.Restore(world);
        }
        Check.That(lag.ClampedRewinds == 0, "nothing was clamped");
        // Beyond the limits: the newest, the allowed oldest, and what the history holds.
        foreach (var (view, used) in new[] { (25.0, 20.0), (double.NaN, 20.0), (2.0, 8.0), (-100.0, 8.0) })
        {
            lag.Rewind(world, history, view);
            Check.That(lag.RewoundTick == used && world.Get<Place>(ids[5]).X == At(5, used), $"{view} becomes {used}, not {lag.RewoundTick}");
            lag.Restore(world);
        }
        Check.That(lag.ClampedRewinds == 4, "each was counted");
        lag.MaxRewindTicks = 1000;
        for (int tick = 21; tick < 60; tick++) { Move(world, ids, tick); history.Save(world, tick); }
        lag.Rewind(world, history, 0);
        Check.That(lag.RewoundTick == history.OldestTick && history.OldestTick > 20, "as far as the history goes");
        lag.Restore(world);
    });

    [Test]
    public static void OnlyTheSameEntityIsRewound()
    {
        var (world, history, ids) = Field();
        // 10 dies and its slot is taken by another; 11 loses the component; 12 gets it only later; 13 dies.
        int late = world.Create();
        world.Delete(ids[10]);
        int heir = world.Create();
        Check.That(heir == ids[10], "the slot is reused");
        world.Add(heir, new Place { X = -1 }); world.Add(heir, new Stance());
        world.Remove<Place>(ids[11]);
        world.Add(late, new Place { X = -2 });
        world.Delete(ids[13]);
        history.Save(world, 21);
        var lag = new LagCompensator(20).Track<Place>();
        Check.That(lag.Rewind(world, history, 10) && lag.RewoundValues == 67, $"{lag.RewoundValues} values");
        Check.That(world.Get<Place>(heir).X == -1 && world.Get<Place>(late).X == -2 && !world.Have<Place>(ids[11]) && world.Get<Place>(ids[12]).X == At(12, 10), "newcomers stay where they are");
        Check.That(!lag.TrySample<Place>(world, history, 10, heir, out _) && !lag.TrySample<Place>(world, history, 10, late, out _) && !lag.TrySample<Place>(world, history, 10, ids[13], out _) && !lag.TrySample<Place>(world, history, 10, 0, out _), "and have no past to sample");
        lag.Restore(world);
        // Between a tick where it had the component and one where it has not: the one that has it.
        Check.That(lag.TrySample<Place>(world, history, 20.75, ids[11], out var gone) && gone.X == At(11, 20), "nothing to blend with");
        Check.That(!lag.TrySample<Stance>(world, history, 10, ids[1], out _) && !lag.TrySample<Place>(null, history, 10, ids[1], out _) && !lag.TrySample<Place>(world, null, 10, ids[1], out _), "untracked, or nowhere");
    }

    [Test]
    public static void AScopeLimitsWhoMoves() => WithInterpolator(() =>
    {
        var (world, history, ids) = Field();
        var lag = new LagCompensator(20).Track<Place>().Scope<Target>().Scope<Target>().Scope<Boss>();
        Check.That(lag.Rewind(world, history, 5.5) && lag.RewoundValues == 36, $"{lag.RewoundValues} moved");
        for (int i = 0; i < ids.Length; i++) Check.Near(world.Get<Place>(ids[i]).X, At(i, i % 2 == 0 || i == 1 ? 5.5 : 20), 0.01f, $"entity {i}");
        lag.Restore(world);
        for (int i = 0; i < ids.Length; i++)
            Check.That(lag.TrySample<Place>(world, history, 7.5, ids[i], out var then) && Math.Abs(then.X - At(i, 7.5)) < 0.01f && world.Get<Place>(ids[i]).X == At(i, 20), "sampled without touching the world");
        // (the scope is taken anew each time)
        world.Remove<Boss>(ids[1]);
        lag.Rewind(world, history, 5.5);
        Check.That(lag.RewoundValues == 35 && world.Get<Place>(ids[1]).X == At(1, 20), "who leaves the scope stays");
        lag.Restore(world);
    });

    [Test]
    public static void MisuseOfTheCompensatorIsCaught()
    {
        var (world, history, _) = Field();
        var lag = new LagCompensator(5).Track<Place>();
        Check.That(Throws<ArgumentOutOfRangeException>(() => new LagCompensator(-1)) && Throws<ArgumentOutOfRangeException>(() => lag.MaxRewindTicks = -1) && lag.MaxRewindTicks == 5, "a negative limit");
        Check.That(Throws<ArgumentException>(() => lag.Track<Marked>()) && Throws<ArgumentNullException>(() => lag.Rewind(null, history, 1)) && Throws<ArgumentNullException>(() => lag.Rewind(world, null, 1)), "a tag, nothing");
        Check.That(!lag.Rewind(world, new StateHistory(8, Registry()), 1) && !lag.IsRewound, "an empty history");
        lag.Rewind(world, history, 18);
        Check.That(Throws<InvalidOperationException>(() => lag.Rewind(world, history, 18)) && Throws<InvalidOperationException>(() => lag.Track<Stance>()) && Throws<InvalidOperationException>(() => lag.Scope<Target>()), "changes while rewound");
        lag.Restore(world);
        Check.That(!new LagCompensator(5).Track<Place>().Track<Elsewhere>().Rewind(world, history, 18) && !lag.IsRewound, "a component that is no simulation state");
    }

    [Test]
    public static void CorrectionsEaseOutOfSight()
    {
        var world = new EcsWorld();
        int a = world.Create(), b = world.Create(), bare = world.Create();
        foreach (int id in new[] { a, b }) { world.Add(id, new Place { X = 10 }); world.Add(id, new CorrectionOffset<Place>()); }
        world.Add(bare, new Place { X = 7 });
        var smoother = new CorrectionSmoother<Place>(world, new PlaceMath()) { HalfLife = 0.1, SnapMagnitude = 5, RestMagnitude = 0.01f };
        smoother.Capture();
        world.Get<Place>(a).X = 14;
        world.Get<Place>(bare).X = 8;
        smoother.Measure();
        Check.That(smoother.Smoothed(a).X == 10 && smoother.Smoothed(b).X == 10 && smoother.Smoothed(bare).X == 8 && smoother.Corrections == 1 && smoother.LargestError == 4, "the view does not jump");
        smoother.Decay(0.1);
        Check.Near(smoother.Smoothed(a).X, 12, 1e-4f, "half after the half-life");
        smoother.Decay(0.05); smoother.Decay(0.05);
        Check.Near(smoother.Smoothed(a).X, 13, 1e-4f, "however the frames fall");
        smoother.Decay(0); smoother.Decay(-1); smoother.Decay(double.NaN);
        Check.Near(smoother.Smoothed(a).X, 13, 1e-4f, "no time, no change");
        // A second correction adds to what is left; a measure without a capture does nothing.
        smoother.Measure();
        smoother.Capture();
        world.Get<Place>(a).X = 11;
        smoother.Measure();
        Check.That(Math.Abs(smoother.Smoothed(a).X - 13) < 1e-4f && smoother.Corrections == 2, "still where it was");
        smoother.Decay(1);
        Check.That(smoother.Smoothed(a).X == 11 && world.Get<CorrectionOffset<Place>>(a).Offset.X == 0, "small rests become nothing");
        smoother.Capture();
        world.Get<Place>(a).X = 100;
        smoother.Measure();
        Check.That(smoother.Smoothed(a).X == 100 && smoother.Snaps == 1 && smoother.LargestError == 89, "a teleport is shown at once");
        smoother.Capture();
        world.Get<Place>(b).X = 12;
        smoother.Measure();
        smoother.Reset(b); smoother.Reset(bare); smoother.Reset(9999);
        Check.That(smoother.Smoothed(b).X == 12, "reset");
        Check.That(Throws<ArgumentOutOfRangeException>(() => smoother.HalfLife = 0) && Throws<ArgumentNullException>(() => new CorrectionSmoother<Place>(null, new PlaceMath())) && Throws<ArgumentNullException>(() => new CorrectionSmoother<Place>(world, null)), "bad arguments");
    }
}
