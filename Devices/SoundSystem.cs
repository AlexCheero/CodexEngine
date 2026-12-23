using CodexECS;
using CodexEngine.Audio;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using CodexEngine.Sound;
using Vector3 = System.Numerics.Vector3;

namespace CodexEngine.Devices;

/// <summary>What a <see cref="SoundSource"/> plays on. Taken off, or its entity gone, the sound ends with a short fade.</summary>
public struct SoundPlay : IComponent
{
    internal LoopEmitter Loop;
    internal int Shot;
    internal Symbol Clip;
    internal Vector3 Was, Velocity;
    internal bool Moved;
    internal SoundLibrary Library;
    static void Cleanup(ref SoundPlay p) { p.End(); p = default; }
    internal void End()
    {
        if (Library == null) return;
        if (Loop.IsValid) Library.Loops.Release(Loop);
        if (Shot != 0) Library.Budget.Stop(Shot);
        Loop = default; Shot = 0;
    }
}

/// <summary>
/// Plays every <see cref="SoundSource"/> and <see cref="SoundOnce"/> of a world as the <see cref="SoundListener"/> hears them, in
/// the <see cref="ReverbZone"/>s it is in, and updates the <see cref="SoundLibrary"/>'s mixer and budgets. A system of the
/// frame, not of the simulation, in the pipeline that runs after the transforms. Without a listener only flat sounds are heard.
/// </summary>
[System(ESystemCategory.Update)]
public sealed class SoundSystem : EcsSystem
{
    readonly SoundLibrary library;
    readonly EcsFilter fresh, live, once, listeners, zones;
    readonly ComponentsPool<SoundSource> sources;
    readonly ComponentsPool<SoundPlay> plays;
    readonly List<int> ids = new();
    readonly List<(int Priority, int Id)> rooms = new();
    WorldTransform ears;
    Vector3 earsVelocity, earsWere;
    float hearing;
    bool listening;
    long last;

    /// <summary>The seconds since the last tick; below 0 it takes them from the clock. A capture or a replay sets it.</summary>
    public float FrameTime { get; set; } = -1;

    public SoundSystem(EcsWorld world)
    {
        library = world.Service<SoundLibrary>();
        fresh = world.Filter().With<SoundSource>().Without<SoundPlay>().Build(gateSystem: false);
        live = world.Filter().With<SoundPlay>().Build(gateSystem: false);
        once = world.Filter().With<SoundOnce>().Build(gateSystem: false);
        listeners = world.Filter().With<SoundListener>().With<WorldTransform>().Build(gateSystem: false);
        zones = world.Filter().With<ReverbZone>().With<WorldTransform>().Build(gateSystem: false);
        sources = world.GetComponentsPool<SoundSource>();
        plays = world.GetComponentsPool<SoundPlay>();
    }

    public override void Tick(EcsWorld world)
    {
        long clock = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = FrameTime >= 0 ? FrameTime : last == 0 ? 0 : Math.Min(.25f, (float)System.Diagnostics.Stopwatch.GetElapsedTime(last, clock).TotalSeconds);
        last = clock;
        library.Mixer.Update(dt);
        Listen(world, dt);

        ids.Clear();
        foreach (int id in live) if (!sources.Has(id)) ids.Add(id);
        foreach (int id in ids) world.Remove<SoundPlay>(id);
        ids.Clear();
        foreach (int id in fresh) ids.Add(id);
        foreach (int id in ids) world.Add(id, new SoundPlay { Library = library });
        foreach (int id in live) Play(world, id, dt);

        ids.Clear();
        foreach (int id in once) ids.Add(id);
        foreach (int id in ids) { Once(in world.Get<SoundOnce>(id)); world.Delete(id); }

        library.Budget.Listener = ears.Position;
        library.Budget.Tick(dt);
        library.Loops.Tick(dt);
    }

    void Listen(EcsWorld world, float dt)
    {
        bool found = false;
        foreach (int id in listeners)
        {
            ears = world.Get<WorldTransform>(id);
            hearing = world.Get<SoundListener>(id).Volume;
            found = true;
            break;
        }
        // (a jump of the camera is no speed)
        var way = ears.Position - earsWere;
        earsVelocity = found && listening && dt > 0 && way.Length() < Hearing.SpeedOfSound * dt ? way / dt : default;
        earsWere = ears.Position;
        listening = found;
        var room = default(ReverbSettings);
        if (found && library.Reverb.Works)
        {
            rooms.Clear();
            foreach (int id in zones)
            {
                int at = rooms.Count, priority = world.Get<ReverbZone>(id).Priority;
                while (at > 0 && rooms[at - 1].Priority > priority) at--;
                rooms.Insert(at, (priority, id));
            }
            foreach (var (_, id) in rooms)
            {
                ref readonly var zone = ref world.Get<ReverbZone>(id);
                float weight = zone.Weight(in world.Get<WorldTransform>(id), ears.Position);
                if (weight <= 0) continue;
                var here = SoundLibrary.SettingsOf(zone.Preset);
                here.Wet *= zone.Wet;
                room = ReverbSettings.Lerp(in room, in here, weight);
            }
        }
        library.Reverb.Set(in room);
    }

    void Play(EcsWorld world, int id, float dt)
    {
        ref var source = ref sources[id];
        ref var play = ref plays[id];
        // Another clip, or the other kind of play, begins anew.
        if (play.Clip != source.Clip || play.Loop.IsValid != source.Loop && (play.Loop.IsValid || play.Shot != 0)) { play.End(); play.Clip = source.Clip; }
        if (!source.Playing || source.Clip.IsEmpty) { play.End(); play.Moved = false; return; }

        var category = library.CategoryOf(source.Bus);
        float volume = source.Volume, pan = 0, pitch = source.Pitch;
        Vector3 at = ears.Position;
        if (!source.Flat)
        {
            at = world.Have<WorldTransform>(id) ? world.Get<WorldTransform>(id).Position : ears.Position;
            if (dt > 0)
            {
                var way = at - play.Was;
                play.Velocity = play.Moved && way.Length() < Hearing.SpeedOfSound * dt ? way / dt : default;
                play.Was = at; play.Moved = true;
            }
            volume *= listening ? hearing * Hearing.Gain(source.Falloff, Vector3.Distance(at, ears.Position), source.Near, source.Far) : 0;
            pan = Hearing.Pan(in ears, at, source.Near);
            if (source.Doppler > 0) pitch *= Hearing.Doppler(at, play.Velocity, ears.Position, earsVelocity, source.Doppler);
        }
        if (source.Loop)
        {
            if (!play.Loop.IsValid)
            {
                int clip = library.LoopOf(source.Clip);
                if (clip < 0) { source.Playing = false; return; }
                play.Loop = library.Loops.Create(clip, source.Priority);
            }
            var bus = category.Bus;
            library.Loops.Pause(play.Loop, bus.IsPaused);
            library.Loops.Shape(play.Loop, bus.Cutoff, bus.HasReverb);
            library.Loops.Set(play.Loop, volume * bus.Gain, pitch, pan, source.Priority);
            if (!bus.IsPaused) bus.Sounding(volume);
            return;
        }
        if (play.Shot == 0)
        {
            string clip = library.ShotOf(source.Clip);
            play.Shot = clip == null || category.Bus.IsPaused ? 0 : library.Budget.Start(library.Shots, clip, category, volume, pitch, pan, at, 0, source.Priority);
            // (held by its bus it waits; too far off or out of voices, it was not heard and is over)
            if (play.Shot == 0 && !(clip != null && category.Bus.IsPaused)) source.Playing = false;
        }
        else if (!library.Budget.Move(play.Shot, volume, pitch, pan, at)) { play.Shot = 0; source.Playing = false; }
    }

    void Once(in SoundOnce sound)
    {
        if (library.ShotOf(sound.Clip) is not { } clip) return;
        float Or(float v, float otherwise) => v > 0 ? v : otherwise;
        float volume = Or(sound.Volume, 1), pan = 0, near = Or(sound.Near, 2);
        if (!sound.Flat)
        {
            volume *= listening ? hearing * Hearing.Gain(SoundFalloff.Natural, Vector3.Distance(sound.Position, ears.Position), near, Or(sound.Far, 40)) : 0;
            pan = Hearing.Pan(in ears, sound.Position, near);
        }
        library.Budget.Play(library.Shots, clip, library.CategoryOf(sound.Bus), volume, Or(sound.Pitch, 1), pan, sound.Flat ? null : sound.Position, 0,
            sound.Priority > 0 ? sound.Priority : -1);
    }
}
