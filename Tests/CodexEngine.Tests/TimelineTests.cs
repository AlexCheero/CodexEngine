using CodexECS;
using CodexEngine.Accessibility;
using CodexEngine.Cameras;
using CodexEngine.Runtime.Entities;
using CodexEngine.Timelines;

namespace CodexEngine.Tests;

using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>A component of every kind of field a timeline can drive.</summary>
public struct TimelineProbe : IComponent
{
    public enum Mood { Calm, Angry = 700 }
    public struct Part { public byte Low; public float Weight; }
    public bool On;
    public Vector3 Way;
    public Mood Now;
    public Part Inner;
    public double Far;
    public short Few;
    public Symbol Word;
}

/// <summary>Timelines: the values at a time, what is made and deleted, and that everything is put back.</summary>
static class TimelineTests
{
    static readonly ComponentCatalog Components = new(typeof(TimelineTests).Assembly);

    sealed class Stage
    {
        public readonly EcsWorld World = new();
        public readonly TimelineClock Clock = new() { Step = .5f };
        public readonly TimelineLibrary Library = new(null, Components);
        public readonly List<string> Said = [];
        public readonly TimelineSystem System;
        public readonly int Player;

        public Stage(TimelineAsset asset, TimelineEnd end = TimelineEnd.Stop)
        {
            Library.Say = Said.Add;
            World.SetService(Clock); World.SetService(Library);
            System = new TimelineSystem(World);
            Library.Put("test", asset);
            Player = Named("Player");
            Timeline.Play(World, Player, "test", end);
        }

        public int Named(string name, int parent = 0)
        {
            int id = World.Create();
            World.Add(id, new Name { Value = name });
            World.Add(id, new LocalTransform { Position = new(7, 8, 9), Rotation = Quaternion.Identity, Scale = 1 });
            if (parent != 0) World.SetParent(id, parent);
            return id;
        }

        public void Tick(int times = 1) { while (times-- > 0) System.Tick(World); }

        public int Count<T>() where T : struct, IComponent
        {
            int n = 0;
            foreach (int _ in World.Filter().With<T>().Build(gateSystem: false)) n++;
            return n;
        }
    }

    static TimelineAsset Of(params TimelineTrack[] tracks) => new() { Tracks = [.. tracks] };

    [Test]
    public static void EasingsBeginAndEnd()
    {
        foreach (var easing in Enum.GetValues<Easing>())
        {
            System.Numerics.Vector4 curve = new(.42f, 0, .58f, 1);
            Check.Near(Easings.Apply(easing, 0, in curve), 0, 1e-5f, $"{easing} at 0");
            Check.Near(Easings.Apply(easing, 1, in curve), 1, 1e-5f, $"{easing} at 1");
        }
        Check.Near(Easings.Apply(Easing.Curve, .5f, new(.42f, 0, .58f, 1)), .5f, 1e-4f, "a curve the same both ways is half way at half the time");
        Check.Near(Easings.Apply(Easing.Curve, .3f, new(1 / 3f, 1 / 3f, 2 / 3f, 2 / 3f)), .3f, 1e-4f, "handles on the diagonal make a line");
        Check.Near(Easings.Apply(Easing.In, .5f), .125f, 1e-6f, "in");
    }

    [Test]
    public static void KeysByHand()
    {
        List<TimelineKey> keys = [TimelineKey.Of(1, 10), TimelineKey.Of(3, 20, Easing.Step), TimelineKey.Of(4, 50)];
        foreach (var (at, expected) in new[] { (0f, 10f), (1, 10), (2, 15), (3, 20), (3.9f, 20), (4, 50), (9, 50) })
            Check.Near(TimelineCurves.Sample(keys, at).X, expected, 1e-5f, $"at {at}");
        // Keys on a line stay on it, evenly spaced or not, but for the ends, where a spline starts from rest.
        List<TimelineKey> line = [TimelineKey.Of(0, 0, Easing.Spline), TimelineKey.Of(1, 1, Easing.Spline), TimelineKey.Of(3, 3, Easing.Spline), TimelineKey.Of(4, 4, Easing.Spline)];
        Check.Near(TimelineCurves.Sample(line, 2).X, 2, 1e-5f, "a spline over a line");
        List<TimelineKey> turns = [TimelineKey.Of(0, Quaternion.Identity), TimelineKey.Of(1, -Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1))];
        Check.Near(MathF.Abs(Quaternion.Dot(TimelineCurves.SampleRotation(turns, .5), Quaternion.CreateFromAxisAngle(Vector3.UnitY, .5f))), 1, 1e-5f, "the short way round");
    }

    [Test]
    public static void FieldsOfEveryKind()
    {
        var world = new EcsWorld();
        int id = world.Create();
        var before = new TimelineProbe { Way = new(1, 2, 3), Far = 4, Few = -5, Word = "was", Inner = { Low = 9, Weight = 6 } };
        world.Add(id, before);
        ComponentField Field(string path) => ComponentField.Find(Components, "TimelineProbe." + path, out var problem) ?? throw new TestFailure(problem);
        void Write(string path, FieldValue value) => Field(path).Write(world, id, in value);
        Write("On", new() { Whole = 1 }); Write("Way", new() { Vector = new(7, 8, 9, 0) }); Write("Inner.Weight", new() { Vector = new(.5f, 0, 0, 0) });
        Write("Far", new() { Vector = new(2.5f, 0, 0, 0) }); Write("Few", new() { Whole = -300 }); Write("Word", new() { Whole = Symbol.Of("now").Id });
        Check.That(Field("Now").TryWhole("Angry", out long angry) && angry == 700, "an enum's name");
        Write("Now", new() { Whole = angry });
        ref readonly var now = ref world.Get<TimelineProbe>(id);
        Check.That(now.On && now.Way == new Vector3(7, 8, 9) && now.Inner.Weight == .5f && now.Inner.Low == 9 && now.Far == 2.5 && now.Few == -300 && now.Word == "now" && now.Now == TimelineProbe.Mood.Angry,
            "each field written, and no other");
        Field("Few").Read(world, id, out var few);
        Write("Few", few);
        Check.That(world.Get<TimelineProbe>(id).Few == -300, "read and written back");
        Check.That(ComponentField.Find(Components, "TimelineProbe.Nothing", out var why) == null && why != null, "one that is not there");
    }

    [Test]
    public static void PlaysAndPutsBack()
    {
        var stage = new Stage(Of(
            new() { Kind = TimelineTrackKind.Transform, Target = "Door/Hinge", Position = [TimelineKey.Of(0, Vector3.Zero), TimelineKey.Of(2, new Vector3(4, 0, 0))] },
            new() { Kind = TimelineTrackKind.Field, Target = "Lamp", Field = "TimelineProbe.Now", Keys = [TimelineKey.Of(0, "Calm"), TimelineKey.Of(1, "Angry")] },
            new() { Kind = TimelineTrackKind.Active, Target = "Lamp", Field = "PrefabOnly", Clips = [new() { At = 1, Length = .5f }] }));
        int hinge = stage.Named("Hinge", stage.Named("Door", stage.Player)), lamp = stage.Named("Lamp");
        stage.World.Add(lamp, new TimelineProbe { Few = 3 });
        stage.Tick();
        Check.Near(stage.World.Get<LocalTransform>(hinge).Position.X, 1, 1e-5f, "a quarter of the way");
        Check.That(stage.World.Have<TransformMoved>(hinge), "what moved is told to the transforms");
        stage.Tick();
        Check.That(stage.World.Get<TimelineProbe>(lamp).Now == TimelineProbe.Mood.Angry && stage.World.Have<PrefabOnly>(lamp), "at 1 s");
        stage.Tick();
        Check.That(!stage.World.Have<PrefabOnly>(lamp), "the clip is over");
        stage.Tick();
        Check.Near(stage.World.Get<LocalTransform>(hinge).Position.X, 4, 1e-5f, "the last moment is seen");
        Check.That(stage.World.Have<TimelineEnded>(stage.Player), "and told");
        stage.Tick();
        Check.That(stage.World.Get<LocalTransform>(hinge).Position == new Vector3(7, 8, 9), "the place is back");
        Check.That(stage.World.Get<TimelineProbe>(lamp).Now == TimelineProbe.Mood.Calm && stage.World.Get<TimelineProbe>(lamp).Few == 3, "the field is back");
        Check.That(!stage.World.Have<TimelineEnded>(stage.Player) && stage.Said.Count == 0, "told once, and nothing to complain of");
    }

    [Test]
    public static void SeekingIsThePlayedValue()
    {
        TimelineAsset Path() => Of(new TimelineTrack { Kind = TimelineTrackKind.Transform, Position = [TimelineKey.Of(0, Vector3.Zero, Easing.Smooth), TimelineKey.Of(3, Vector3.One, Easing.Spline), TimelineKey.Of(5, Vector3.Zero)] });
        Stage played = new(Path(), TimelineEnd.Hold), jumped = new(Path(), TimelineEnd.Hold);
        played.Tick(7);
        Timeline.Seek(jumped.World, jumped.Player, 3);
        jumped.Tick();
        Check.That(played.World.Get<LocalTransform>(played.Player).Position == jumped.World.Get<LocalTransform>(jumped.Player).Position, "the same bits, however the time was reached");
    }

    [Test]
    public static void SignalsOnce()
    {
        var stage = new Stage(Of(new TimelineTrack { Kind = TimelineTrackKind.Signal, Clips = [new() { Name = "first" }, new() { At = .5f, Name = "half" }, new() { At = 1, Name = "last" }] }), TimelineEnd.Loop);
        stage.Tick();
        Check.That(stage.Count<TimelineSignal>() == 1, "the one at 0 in the first tick, not yet the one at .5");
        stage.Tick();
        Check.That(stage.Count<TimelineSignal>() == 2, "half, and the one at the very end");
        stage.Tick();
        Check.That(stage.Count<TimelineSignal>() == 1, "round again");
        Timeline.Pause(stage.World, stage.Player);
        stage.Tick();
        Check.That(stage.Count<TimelineSignal>() == 0, "none while paused");
    }

    [Test]
    public static void WhatLastsIsMadeAndDeleted()
    {
        var stage = new Stage(Of(
            new() { Kind = TimelineTrackKind.Sound, Clips = [new() { At = .5f, Length = 1, Name = "bang", BlendOut = 1, Easing = Easing.Linear }] },
            new() { Kind = TimelineTrackKind.Subtitle, Clips = [new() { At = 1, Length = 2, Name = "line", Speaker = "anna" }] },
            new() { Kind = TimelineTrackKind.Animation, Clips = [new() { Length = 2, Name = "walk" }, new() { At = 1, Length = 2, Name = "run", Easing = Easing.Linear }] }));
        stage.Tick();
        Check.That(stage.Count<TimelineSound>() == 1 && stage.Count<Subtitle>() == 0, "the sound began");
        stage.Tick();
        ref readonly var sound = ref stage.World.GetFirst<TimelineSound>();
        Check.That(sound.Cue == "bang" && sound.Time == .5f && sound.Playing, "half a second into it");
        Check.Near(sound.Volume, .5f, 1e-5f, "fading out");
        stage.Tick();
        Check.That(stage.Count<TimelineSound>() == 0 && stage.World.GetFirst<Subtitle>().Speaker == "anna", "it ended, and the line goes on");
        ref readonly var pose = ref stage.World.Get<TimelineAnimation>(stage.Player);
        Check.That(pose.Clip == "run" && pose.From == "walk" && pose.FromTime == 1.5f, "two clips at once");
        Check.Near(pose.Blend, .5f, 1e-5f, "half way over what they share");
        Timeline.Stop(stage.World, stage.Player);
        stage.Tick();
        Check.That(stage.Count<Subtitle>() == 0 && !stage.World.Have<TimelineAnimation>(stage.Player), "stopped, nothing is left");
    }

    [Test]
    public static void ShotsBlendAndGiveBack()
    {
        var stage = new Stage(Of(new TimelineTrack { Kind = TimelineTrackKind.Shots, Clips = [new() { At = .5f, Name = "A" }, new() { At = 1, Name = "B", BlendIn = 1, Easing = Easing.Linear }, new() { At = 3 }] }), TimelineEnd.Hold);
        var world = stage.World;
        int Camera(string name, float x, int priority)
        {
            int id = stage.Named(name);
            world.Add<Camera>(id); world.Get<Camera>(id).Priority = priority;
            world.Add(id, new WorldTransform { Position = new(x, 0, 0), Rotation = Quaternion.Identity, Scale = 1 });
            return id;
        }
        world.Add<ActiveCamera>(Camera("game", 100, 5));
        Camera("A", 0, 0); Camera("B", 10, 0);
        world.SetService(new CameraTarget { Width = 16, Height = 9 });
        var cameras = new CameraSystem(world);
        var shots = new TimelineCameraSystem(world);
        float Seen() { stage.Tick(); shots.Tick(world); cameras.Tick(world); return world.Get<CameraView>(world.Filter().With<MainCamera>().Build(gateSystem: false).First()).Position.X; }
        Check.Near(Seen(), 0, 1e-5f, "A at .5");
        Check.Near(Seen(), 0, 1e-5f, "the blend begins at A");
        Check.Near(Seen(), 5, 1e-5f, "half way");
        Check.Near(Seen(), 10, 1e-5f, "at B");
        Seen();
        Check.Near(Seen(), 100, 1e-5f, "an empty shot gives the game its camera back");
        Check.That(stage.Count<TimelineCamera>() == 0, "and nothing is left of it");
    }

    [Test]
    public static void BoundByTheGame()
    {
        var stage = new Stage(Of(new TimelineTrack { Kind = TimelineTrackKind.Transform, Target = "hero", Position = [TimelineKey.Of(0, Vector3.Zero)] }));
        int hero = stage.Named("somebody");
        stage.Named("hero");
        Timeline.Bind(stage.World, stage.Player, "hero", stage.World.GetById(hero));
        stage.Tick();
        Check.That(stage.World.Get<LocalTransform>(hero).Position == Vector3.Zero, "the one bound, not the one called so");
    }

    [Test]
    public static void WrittenAsRead()
    {
        const string text = """
            { "Note": "n", "Length": 9, "Tracks": [
              { "Kind": "Transform", "Target": "Cam", "Position": [[0, [1, 2, 3], "Spline"], [2, [4, 5, 6], [0.1, 0, 0.9, 1]]], "FieldOfView": [[0, 1]] },
              { "Kind": "Field", "Field": "TimelineProbe.On", "Keys": [[0, true], [1.5, false]] },
              { "Kind": "Field", "Field": "TimelineProbe.Now", "Keys": [[0, "Angry"]] },
              { "Kind": "Subtitle", "Muted": true, "Clips": [{ "At": 1, "Length": 2, "Name": "k", "Speaker": "s" }] } ] }
            """;
        var asset = TimelineJson.Parse(text);
        string once = TimelineJson.Write(asset), twice = TimelineJson.Write(TimelineJson.Parse(once));
        Check.That(once == twice, "the same text again");
        Check.That(asset.Tracks[0].Position[1].Easing == Easing.Curve && asset.Tracks[1].Keys[0].Value.X == 1 && asset.Tracks[2].Keys[0].Text == "Angry" && asset.Tracks[3].Clips[0].Speaker == "s", "what was read");
        Check.That(asset.Bind(Components).Problems.Count == 0 && asset.Duration == 9, "bound");
        bool refused = false;
        try { TimelineJson.Parse("""{ "Tracks": [{ "Kind": "Transform", "Wrong": 1 }] }"""); } catch (InvalidDataException) { refused = true; }
        Check.That(refused, "an unknown name is an error");
    }

    [Test]
    public static void PlayingAllocatesNothing()
    {
        var stage = new Stage(Of(
            new() { Kind = TimelineTrackKind.Transform, Position = [TimelineKey.Of(0, Vector3.Zero), TimelineKey.Of(1, Vector3.One)] },
            new() { Kind = TimelineTrackKind.Sound, Clips = [new() { At = .2f, Length = .5f, Name = "s" }] },
            new() { Kind = TimelineTrackKind.Signal, Clips = [new() { At = .4f, Name = "x" }] }), TimelineEnd.Loop);
        stage.Clock.Step = .1f;
        stage.Tick(200);
        long before = GC.GetAllocatedBytesForCurrentThread();
        stage.Tick(200);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(bytes == 0, $"{bytes} bytes in 200 ticks");
    }
}
