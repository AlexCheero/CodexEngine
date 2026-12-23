using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Timelines;

/// <summary>Order mark: every camera a timeline is seen by stands where this frame's shot puts it.</summary>
public struct TimelineCamerasPlaced { }

/// <summary>
/// Moves every <see cref="TimelinePlayer"/> on by <see cref="TimelineClock.Step"/> and makes the world what its timeline
/// says. List it before <see cref="TransformSystem"/>, in Update for a cutscene or in FixedUpdate for what the simulation
/// stands on. Needs the services <see cref="TimelineLibrary"/> and <see cref="TimelineClock"/>. What targets held before a
/// playing is kept here, not in the world: after a rollback to the middle of a playing that had already ended, the values
/// of that middle are what is put back.
/// </summary>
[System(ESystemCategory.Update | ESystemCategory.FixedUpdate)]
public sealed class TimelineSystem : EcsSystem
{
    readonly TimelineLibrary library;
    readonly TimelineClock clock;
    readonly EcsFilter players, signals;
    readonly List<TimelineRun> runs = [];
    readonly Stack<TimelineRun> free = new();
    readonly List<int> now = [];

    public TimelineSystem(EcsWorld world)
    {
        library = world.Service<TimelineLibrary>();
        clock = world.Service<TimelineClock>();
        // (not gated: with the last player gone there is still something to put back)
        players = world.Filter().With<TimelinePlayer>().Build(gateSystem: false);
        signals = world.Filter().With<TimelineSignal>().Build(gateSystem: false);
        Order().Before<TransformSystem>();
    }

    public override void Tick(EcsWorld world)
    {
        foreach (int id in signals) world.Delete(id);
        world.RemoveAll<TimelineEnded>();
        for (int i = runs.Count - 1; i >= 0; i--)
        {
            var run = runs[i];
            int id = run.Player.GetId();
            bool there = world.IsEntityValid(run.Player) && world.Have<TimelinePlayer>(id), keep = false;
            if (there)
            {
                ref readonly var player = ref world.Get<TimelinePlayer>(id);
                if (player.State != TimelineState.Stopped && library.Get(player.Timeline) == run.Asset) continue;
                keep = player.KeepValues;
            }
            run.End(restore: !keep);
            runs.RemoveAt(i);
            free.Push(run);
        }
        // (playing adds and removes components: not inside the filter's loop)
        now.Clear();
        foreach (int id in players) now.Add(id);
        foreach (int id in now) Play(world, id);
    }

    TimelineRun RunOf(EcsWorld world, int id, TimelineAsset asset)
    {
        foreach (var known in runs) if (known.Player.GetId() == id) return known;
        if (!free.TryPop(out var run)) run = new TimelineRun();
        run.Begin(world, id, asset, library);
        runs.Add(run);
        return run;
    }

    void Play(EcsWorld world, int id)
    {
        // (an Active track of the player before may have taken this one away)
        if (!world.IsIdValid(id) || !world.Have<TimelinePlayer>(id)) return;
        ref var player = ref world.Get<TimelinePlayer>(id);
        if (player.State == TimelineState.Stopped || library.Get(player.Timeline) is not { } asset) return;
        var run = RunOf(world, id, asset);
        bool playing = player.State == TimelineState.Playing, ended = false;
        float speed = player.Speed;
        double length = asset.Duration, from = Math.Clamp(player.Time, 0, length), step = playing ? clock.Step * (double)speed : 0, to = from + step;
        if (step > 0 && to < length) run.Signal(from, to);
        else if (step > 0 && player.AtEnd == TimelineEnd.Loop && length > 0)
        {
            ended = true;
            run.Signal(from, length, withEnd: true);
            // (a step longer than the timeline goes round no more than once)
            to = (to - length) % length;
            run.Signal(0, to);
        }
        else if (step > 0)
        {
            // (one held at its end gets here each tick, and has signalled already)
            ended = from < length || length == 0;
            if (ended) run.Signal(from, length, withEnd: true);
            to = length;
        }
        else if (step < 0 && to <= 0)
        {
            ended = from > 0;
            to = player.AtEnd == TimelineEnd.Loop && length > 0 ? length + to % length : 0;
        }
        player.Time = to;
        // The last moment is seen for this tick: the values go back at the next, when the player is found stopped.
        if (ended && player.AtEnd == TimelineEnd.Stop) { player.State = TimelineState.Stopped; playing = false; }
        run.Evaluate(to, playing, speed);
        if (ended) world.TryAdd<TimelineEnded>(id);
    }
}

/// <summary>
/// Places the cameras timelines are seen by: at the shot's camera, or on the way there from the one before. List it after
/// <see cref="TransformSystem"/> and before <see cref="CameraSystem"/>, in LateUpdate, also when <see cref="TimelineSystem"/>
/// ticks with the simulation. A shot without a camera is seen by the one the game would draw by itself.
/// </summary>
[System(ESystemCategory.LateUpdate)]
public sealed class TimelineCameraSystem : EcsSystem
{
    readonly EcsFilter rigs, others;

    public TimelineCameraSystem(EcsWorld world)
    {
        rigs = world.Filter().With<TimelineCamera>().With<Camera>().With<WorldTransform>().Build();
        others = world.Filter().With<ActiveCamera>().With<Camera>().With<WorldTransform>().Without<TimelineCamera>().Build(gateSystem: false);
        Order().Needs<TransformsCurrent>(optional: true).Makes<TimelineCamerasPlaced>().Before<CameraSystem>();
    }

    public override void Tick(EcsWorld world)
    {
        // (the rule of CameraSystem: the highest priority, the lowest id among equals)
        int game = 0;
        foreach (int id in others)
            if (game == 0 || world.Get<Camera>(id).Priority > world.Get<Camera>(game).Priority) game = id;
        foreach (int id in rigs)
        {
            ref readonly var shot = ref world.Get<TimelineCamera>(id);
            int to = CameraOf(world, shot.To, game), from = shot.Blend < 1 ? CameraOf(world, shot.From, game) : to;
            // (no camera to stand in for one that is gone: it stays where it was)
            if (to == 0 || from == 0) continue;
            Timeline.Blend(in world.Get<Camera>(from), in world.Get<WorldTransform>(from), in world.Get<Camera>(to), in world.Get<WorldTransform>(to), shot.Blend, out var camera, out var at);
            camera.Priority = shot.Priority;
            world.Get<Camera>(id) = camera;
            world.Get<WorldTransform>(id) = at;
        }
    }

    static int CameraOf(EcsWorld world, Entity camera, int game)
    {
        int id = camera.GetId();
        return world.IsEntityValid(camera) && world.Have<Camera>(id) && world.Have<WorldTransform>(id) ? id : game;
    }
}
