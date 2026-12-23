using CodexECS;
using CodexEngine.Decals;
using CodexEngine.Rendering.Frame;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Entities;
using CodexEngine.Sound;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

namespace PondSample.Client;

/// <summary>How far the picture is between the last two ticks (0 to 1). The window sets it before each frame.</summary>
sealed class PondView
{
    public float Alpha;
}

/// <summary>On the camera that is the walker's eyes.</summary>
public struct PondEyes : IComponent { }

/// <summary>Puts the camera at the walker's eyes, between the feet of the last two ticks so that walking is smooth at any frame rate.</summary>
[System(ESystemCategory.LateUpdate)]
public sealed class PondViewSystem : EcsSystem
{
    readonly PondView view;
    readonly EcsFilter walkers, eyes;

    public PondViewSystem(EcsWorld world)
    {
        view = world.Service<PondView>();
        walkers = world.Filter().With<Walker>().With<WalkerBody>().With<LocalTransform>().Build();
        eyes = world.Filter().With<PondEyes>().Build();
        Order().Before<TransformSystem>();
    }

    public override void Tick(EcsWorld world)
    {
        foreach (int walker in walkers)
        {
            ref readonly var who = ref world.Get<Walker>(walker);
            var feet = Vector3.Lerp(world.Get<WalkerBody>(walker).Was, world.Get<LocalTransform>(walker).Position, view.Alpha);
            foreach (int id in eyes)
            {
                ref var place = ref world.Get<LocalTransform>(id);
                place.Position = feet + new Vector3(0, who.EyeHeight, 0);
                place.Rotation = who.Facing;
                Transforms.Touch(world, id);
            }
            break;
        }
    }
}

/// <summary>Shows and plays what the simulation's <see cref="Cue"/>s tell of, and takes them away: particles, marks, sounds.</summary>
[System(ESystemCategory.Update)]
public sealed class CueSystem : EcsSystem
{
    static readonly Symbol Mark = "Mark", Effects = "Effects", SplashClip = "splash.wav", KnockClip = "knock.wav", DoorClip = "door.wav", ThrowClip = "throw.wav";
    readonly FrameContext frame;
    readonly DecalPool marks;
    readonly EcsFilter cues;
    readonly int splash, dust;
    readonly bool heard;
    readonly List<int> ids = new();
    float spin;

    public CueSystem(EcsWorld world)
    {
        frame = world.Service<FrameContext>();
        marks = world.Service<DecalPool>();
        cues = world.Filter().With<Cue>().Build(gateSystem: false);
        splash = frame.Particles.Library.Find("splash");
        dust = frame.Particles.Library.Find("dust");
        heard = world.TryService<CodexEngine.Devices.SoundLibrary>(out _);
    }

    public override void Tick(EcsWorld world)
    {
        ids.Clear();
        foreach (int id in cues) ids.Add(id);
        foreach (int id in ids)
        {
            var cue = world.Get<Cue>(id);
            world.Delete(id);
            // Loud things are thrown wide, and never quite the same.
            spin += 2.4f;
            var at = ParticleSpawn.At(new(cue.Point.X, cue.Point.Y, cue.Point.Z));
            at.Direction = new(cue.Normal.X, cue.Normal.Y, cue.Normal.Z);
            switch (cue.Kind)
            {
                case CueKind.Splash:
                    at.Count = .4f + cue.Strength; at.Speed = .6f + .8f * cue.Strength;
                    frame.Particles.Play(splash, at);
                    Sound(world, SplashClip, cue, .3f + .7f * cue.Strength, 1.25f - .4f * cue.Strength);
                    break;
                case CueKind.Knock:
                    at.Count = .3f + cue.Strength;
                    frame.Particles.Play(dust, at);
                    var mark = DecalMark.At(Mark, cue.Point, cue.Normal, .14f + .1f * cue.Strength, spin, frame.Seconds);
                    mark.Duration = 90; mark.Fade = 10;
                    marks.Add(mark);
                    Sound(world, KnockClip, cue, .2f + .8f * cue.Strength, .9f + .2f * (spin % 1));
                    break;
                case CueKind.Door: Sound(world, DoorClip, cue, cue.Strength, 1); break;
                case CueKind.Throw: Sound(world, ThrowClip, cue, cue.Strength, 1); break;
            }
        }
        marks.Sweep(frame.Seconds, world);
    }

    void Sound(EcsWorld world, Symbol clip, in Cue cue, float volume, float pitch)
    {
        // (SoundSystem takes these entities away: without a sound device nothing would)
        if (heard) world.Add(world.Create(), new SoundOnce { Clip = clip, Bus = Effects, Position = cue.Point, Volume = Math.Min(1, volume), Pitch = pitch, Near = 2, Far = 35, Priority = 100 });
    }
}
