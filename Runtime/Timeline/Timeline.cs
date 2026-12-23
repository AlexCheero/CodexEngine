using System.Runtime.CompilerServices;
using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Runtime.Entities;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

namespace CodexEngine.Timelines;

public enum TimelineState : byte { Stopped, Playing, Paused }

/// <summary>What happens when the end is reached.</summary>
public enum TimelineEnd : byte
{
    /// <summary>It stops, and what it drove goes back to what it was (unless <see cref="TimelinePlayer.KeepValues"/>).</summary>
    Stop,
    /// <summary>The last moment stays until it is stopped.</summary>
    Hold,
    Loop,
}

/// <summary>
/// Plays a timeline on the entity: paths in the timeline begin there. <see cref="Time"/>, <see cref="Speed"/> and
/// <see cref="State"/> may be written at any moment; <see cref="CodexEngine.Timelines.Timeline"/> has the usual ways to.
/// </summary>
public struct TimelinePlayer : IComponent
{
    [Tooltip("Seconds into it; written by hand it jumps there")] public double Time;
    [AssetPath(TimelineJson.Extension)] public Symbol Timeline;
    [Tooltip("1: at its own pace; below 0: backwards, without signals")] public float Speed;
    public TimelineState State;
    public TimelineEnd AtEnd;
    [Tooltip("Stopped, it leaves what it drove as it is then")] public bool KeepValues;
    public byte Pad0;
    public int Pad1;
    static TimelinePlayer Default => new() { Speed = 1, State = TimelineState.Playing };
}

/// <summary>One name a timeline uses and the entity it means.</summary>
public struct TimelineBinding { public Entity Entity; public Symbol Name; public int Pad0; }

[InlineArray(Timeline.MostBindings)]
public struct TimelineBindingList { TimelineBinding first; }

/// <summary>Beside a <see cref="TimelinePlayer"/>: entities the game gives by name (the hero, the car they came in), looked at before the tree.</summary>
[NotAuthored]
public struct TimelineBindings : IComponent
{
    public TimelineBindingList List;
    public int Count, Pad0;
}

/// <summary>On a player for one tick: its timeline reached its end (each time round with Loop).</summary>
[NotAuthored]
public struct TimelineEnded : IComponent { }

/// <summary>An entity for one tick of <see cref="TimelineSystem"/>: a moment of a Signal track was passed.</summary>
[NotAuthored]
public struct TimelineSignal : IComponent
{
    public Entity Player, Target;
    public Symbol Name;
    public float Value;
}

/// <summary>
/// An entity for as long as a clip of a Sound track is on: the game's audio plays what is there and stops what is gone. It
/// sounds from <see cref="Target"/> when that has a place in the world. After a jump <see cref="Time"/> says where to go on.
/// </summary>
[NotAuthored]
public struct TimelineSound : IComponent
{
    public Entity Player, Target;
    public Symbol Cue;
    /// <summary>Seconds into the sound.</summary>
    public float Time;
    public float Volume, Speed;
    public bool Playing, Loop;
}

/// <summary>
/// On the target of an Animation track while a clip is on: what the animation runtime should pose it by. The two clips are
/// mixed by <see cref="Blend"/> (0: <see cref="From"/>, 1: <see cref="Clip"/>), and that over the entity's own animation by
/// <see cref="Weight"/>.
/// </summary>
[NotAuthored]
public struct TimelineAnimation : IComponent
{
    public Symbol Clip, From;
    /// <summary>Seconds into each; past its end one that loops goes round.</summary>
    public float Time, FromTime;
    public float Blend, Weight;
    public bool Loop, FromLoop;
}

/// <summary>On the camera a timeline's shots are seen by, which <see cref="TimelineCameraSystem"/> places. A null end is the game's own camera.</summary>
[NotAuthored]
public struct TimelineCamera : IComponent
{
    public Entity From, To;
    public float Blend;
    public int Priority;
}

/// <summary>How long a tick is for timelines. A service: whoever owns the world sets <see cref="Step"/> (seconds) before it ticks; 0 while the game is paused.</summary>
public sealed class TimelineClock { public float Step; }

/// <summary>A number of an entity's animator, by name.</summary>
public delegate void TimelineParameter(EcsWorld world, int target, Symbol name, float value);

/// <summary>
/// The timelines by the name of their file under the content folder, read when first asked for. A service of the world. Files
/// read again (<see cref="Reload"/>) are taken up by players at their next tick.
/// </summary>
public sealed class TimelineLibrary(string content, ComponentCatalog components)
{
    readonly Dictionary<Symbol, TimelineAsset> assets = [];

    /// <summary>Sets a number of a target's animator; null: Parameter tracks do nothing. The animation runtime or the game gives it.</summary>
    public TimelineParameter Parameter;
    /// <summary>Told of files, targets and fields that are not there.</summary>
    public Action<string> Say;

    /// <summary>The timeline, or null when it cannot be read (said once).</summary>
    public TimelineAsset Get(Symbol name)
    {
        if (assets.TryGetValue(name, out var known)) return known;
        if (name.IsEmpty) return null;
        try { return Put(name, TimelineJson.Parse(File.ReadAllText(Path.Combine(content ?? "", name.ToString())), name.ToString())); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Say?.Invoke("timeline: " + e.Message); }
        return assets[name] = null;
    }

    /// <summary>Adds one made in code, or puts another in place of the one of that name.</summary>
    public TimelineAsset Put(Symbol name, TimelineAsset asset)
    {
        asset.Bind(components);
        foreach (var problem in asset.Problems) Say?.Invoke($"{name}: {problem}");
        return assets[name] = asset;
    }

    /// <summary>Forgets what was read: each is read again when next needed.</summary>
    public void Reload() => assets.Clear();
}

/// <summary>What a game does with timelines.</summary>
public static class Timeline
{
    internal const int MostBindings = 16;

    /// <summary>Plays from the start (or a time) whatever the entity's player was doing.</summary>
    public static void Play(EcsWorld world, int player, Symbol timeline, TimelineEnd atEnd = TimelineEnd.Stop, double from = 0)
    {
        ref var it = ref world.GetOrAddComponent<TimelinePlayer>(player);
        it.Timeline = timeline; it.AtEnd = atEnd; it.Time = from;
        it.State = TimelineState.Playing;
    }

    /// <summary>Goes on after a pause; a stopped one starts again.</summary>
    public static void Resume(EcsWorld world, int player)
    {
        ref var it = ref world.Get<TimelinePlayer>(player);
        if (it.State == TimelineState.Stopped) it.Time = 0;
        it.State = TimelineState.Playing;
    }

    public static void Pause(EcsWorld world, int player) => world.Get<TimelinePlayer>(player).State = TimelineState.Paused;
    /// <summary>At its next tick the player lets go of what it drives.</summary>
    public static void Stop(EcsWorld world, int player) => world.Get<TimelinePlayer>(player).State = TimelineState.Stopped;
    /// <summary>Jumps to a time. What lies between is not signalled.</summary>
    public static void Seek(EcsWorld world, int player, double time) => world.Get<TimelinePlayer>(player).Time = time;

    /// <summary>Says which entity a timeline means by a name. Before it is played: the names are looked up when it starts.</summary>
    public static void Bind(EcsWorld world, int player, Symbol name, Entity entity)
    {
        ref var given = ref world.GetOrAddComponent<TimelineBindings>(player);
        int at = 0;
        while (at < given.Count && given.List[at].Name != name) at++;
        if (at == MostBindings) throw new InvalidOperationException($"a timeline player holds {MostBindings} bindings");
        given.List[at] = new TimelineBinding { Entity = entity, Name = name };
        given.Count = Math.Max(given.Count, at + 1);
    }

    /// <summary>
    /// The entity a timeline means by a name, or 0: one the game bound; empty, the player's own; a path of names down from the
    /// player (<c>Door/Hinge</c>); else the first entity of the world with that name, and the path down from it.
    /// </summary>
    public static int Find(EcsWorld world, int player, string name)
    {
        if (string.IsNullOrEmpty(name)) return player;
        if (world.Have<TimelineBindings>(player))
        {
            Symbol given = name;
            ref readonly var bound = ref world.Get<TimelineBindings>(player);
            for (int i = 0; i < bound.Count; i++)
                if (bound.List[i].Name == given) return world.IsEntityValid(bound.List[i].Entity) ? bound.List[i].Entity.GetId() : 0;
        }
        if (Down(world, player, name) is not 0 and var below) return below;
        int cut = name.IndexOf('/');
        Symbol first = cut < 0 ? name : name[..cut];
        foreach (int id in Named(world))
        {
            if (world.Get<Name>(id).Value != first) continue;
            int there = cut < 0 ? id : Down(world, id, name[(cut + 1)..]);
            if (there != 0) return there;
        }
        return 0;
    }

    static int Down(EcsWorld world, int from, string path)
    {
        foreach (var part in path.Split('/'))
        {
            Symbol name = part;
            int next = 0;
            foreach (int child in world.ChildrenOf(from))
                if (world.Have<Name>(child) && world.Get<Name>(child).Value == name) { next = child; break; }
            if (next == 0) return 0;
            from = next;
        }
        return from;
    }

    static readonly ConditionalWeakTable<EcsWorld, EcsFilter> named = [];
    static EcsFilter Named(EcsWorld world)
    {
        if (!named.TryGetValue(world, out var filter)) named.Add(world, filter = world.Filter().With<Name>().Build(gateSystem: false));
        return filter;
    }

    /// <summary>A camera part of the way between two.</summary>
    public static void Blend(in Camera a, in WorldTransform atA, in Camera b, in WorldTransform atB, float share, out Camera camera, out WorldTransform at)
    {
        camera = b;
        at = atB;
        if (share >= 1) return;
        at.Position = Vector3.Lerp(atA.Position, atB.Position, share);
        at.Rotation = Quaternion.Slerp(atA.Rotation, atB.Rotation, share);
        camera.FieldOfView = a.FieldOfView + (b.FieldOfView - a.FieldOfView) * share;
        camera.Near = a.Near + (b.Near - a.Near) * share;
        camera.Far = a.Far + (b.Far - a.Far) * share;
        // (one with perspective and one without have nothing between them)
        if (a.OrthographicHeight > 0 && b.OrthographicHeight > 0) camera.OrthographicHeight = a.OrthographicHeight + (b.OrthographicHeight - a.OrthographicHeight) * share;
    }
}
