using CodexECS;
using CodexEngine.Audio;
using CodexEngine.Devices;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using CodexEngine.Sound;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

namespace CodexEngine.Tests;

/// <summary>The entities' sounds, on an output nobody hears.</summary>
static class DevicesSoundTests
{
    [Test]
    public static void EveryRoomIsARoom()
    {
        var seen = new HashSet<ReverbSettings>();
        foreach (var preset in Enum.GetValues<ReverbPreset>())
        {
            var s = SoundLibrary.SettingsOf(preset);
            Check.That(seen.Add(s), $"{preset} is like no other");
            // OpenAL's own bounds: what is past them would be cut off unseen.
            Check.That(s.Wet is > 0 and <= 1 && s.Decay is >= .1f and <= 20 && s.DecayHighs is >= .1f and <= 2 && s.Highs is >= 0 and <= 1 && s.Diffusion is >= 0 and <= 1 && s.Density is >= 0 and <= 1, $"{preset}: its tail");
            Check.That(s.EarlyGain is >= 0 and <= 3.16f && s.EarlyDelay is >= 0 and <= .3f && s.LateGain is >= 0 and <= 10 && s.LateDelay is >= 0 and <= .1f, $"{preset}: its echoes");
        }
    }

    sealed class Stage : IDisposable
    {
        public readonly Quiet.Folder Folder = new();
        public readonly EcsWorld World = new();
        public readonly AudioMixer Mixer = new();
        public readonly AudioBus Effects;
        public readonly SoundLibrary Library;
        public readonly SoundSystem System;
        public readonly int Ears;

        public Stage(int voices = 24)
        {
            Effects = Mixer.Add("Effects");
            World.SetService(Library = new SoundLibrary(Folder.Path, Mixer, voices));
            System = new SoundSystem(World) { FrameTime = .1f };
            Ears = World.Create();
            World.Add(Ears, new SoundListener { Volume = 1 });
            World.Add(Ears, At(0, 0, 0));
        }

        public static WorldTransform At(float x, float y, float z) => new() { Position = new(x, y, z), Rotation = Quaternion.Identity, Scale = 1 };
        public static SoundSource Of(string clip, bool loop = false) => new() { Clip = clip, Bus = "Effects", Playing = true, Loop = loop, Priority = 128, Volume = 1, Pitch = 1, Near = 2, Far = 40 };
        public int Add(SoundSource source, float x = 1) { int id = World.Create(); World.Add(id, source); World.Add(id, At(x, 0, 0)); return id; }
        public void Tick(int times = 1) { while (times-- > 0) System.Tick(World); }
        public void Dispose() { Library.Dispose(); Folder.Dispose(); }
    }

    [Test]
    public static void ASourceSoundsWhileItPlays()
    {
        if (!Quiet.Ready()) return;
        using var stage = new Stage();
        int id = stage.Add(Stage.Of("long.wav"));
        stage.Tick(2);
        Check.That(stage.Library.Budget.Active == 1 && stage.World.Get<SoundSource>(id).Playing && stage.Effects.Level > .9f, $"it is heard: {stage.Library.Budget.Active}, {stage.Effects.Level}");
        stage.World.Get<SoundSource>(id).Playing = false; stage.Tick(2);
        Check.That(stage.Library.Budget.Active == 0, "until it is told to stop");
        stage.World.Get<SoundSource>(id).Playing = true; stage.Tick(2);
        Check.That(stage.Library.Budget.Active == 1, "and again");
        stage.World.Delete(id); stage.Tick(2);
        Check.That(stage.Library.Budget.Active == 0, "its sound goes with it");
        int two = stage.Add(Stage.Of("other.wav")); stage.Tick(2);
        stage.World.Remove<SoundSource>(two); stage.Tick(2);
        Check.That(stage.Library.Budget.Active == 0 && !stage.World.Have<SoundPlay>(two), "or with its component");
        int brief = stage.Add(Stage.Of("short.wav"));
        Check.That(Quiet.Until(() => { stage.Tick(); return !stage.World.Get<SoundSource>(brief).Playing; }), "one that ends says so");
        int none = stage.Add(Stage.Of("broken.wav")), loop = stage.Add(Stage.Of("nothing.wav", true));
        stage.Tick();
        Check.That(!stage.World.Get<SoundSource>(none).Playing && !stage.World.Get<SoundSource>(loop).Playing, "as does one that cannot be read");
        Check.That(stage.Library.Preload("long.wav", false) && stage.Library.Preload("long.wav", true) && !stage.Library.Preload("broken.wav", false) && !stage.Library.Preload("broken.wav", true), "known beforehand");
        Check.That(stage.Library.CategoryOf("Effects").Bus == stage.Effects && stage.Library.CategoryOf("Nowhere").Bus == stage.Mixer.Master && stage.Library.CategoryOf(default).Bus == stage.Mixer.Master, "its bus, or the master");
    }

    [Test]
    public static void LoopsFollowTheirEntity()
    {
        if (!Quiet.Ready()) return;
        using var stage = new Stage();
        int id = stage.Add(Stage.Of("long.wav", true) with { Falloff = SoundFalloff.Linear, Near = 0 }, 10);
        stage.Tick(3);
        Check.That(stage.Library.Loops.Real == 1, "it sounds");
        Check.Near(stage.Effects.Level, .75f, 1e-3f, "a quarter of the way off");
        stage.World.Get<WorldTransform>(id).Position = new(50, 0, 0); stage.Tick(3);
        Check.That(stage.Library.Loops.Real == 0 && stage.Library.Loops.Live == 1 && stage.World.Get<SoundSource>(id).Playing, "far off it is only kept");
        stage.World.Get<SoundSource>(id).Flat = true; stage.Tick(3);
        Check.That(stage.Library.Loops.Real == 1 && stage.Effects.Level == 1, "flat it is in the ears");
        stage.Effects.Paused = true; stage.Tick(3);
        Check.That(stage.Library.Loops.Real == 0 && stage.Library.Loops.Live == 1, "paused with its bus");
        stage.Effects.Paused = false; stage.World.Get<SoundSource>(id).Clip = "stereo.wav"; stage.Tick(3);
        Check.That(stage.Library.Loops.Real == 1 && stage.Library.Loops.Live == 1, "another clip in its place");
        stage.World.Get<SoundSource>(id).Loop = false; stage.Tick(3);
        Check.That(stage.Library.Loops.Live == 0 && stage.Library.Budget.Active == 1, "and once instead of on and on");
        stage.World.Get<SoundSource>(id).Flat = false; stage.World.Remove<SoundListener>(stage.Ears);
        int late = stage.Add(Stage.Of("long.wav", true)); stage.Tick(3);
        Check.That(stage.Library.Loops.Real == 0 && stage.Library.Loops.Live == 1 && stage.World.Get<SoundSource>(late).Playing, "with no ears nothing in the world is heard");
    }

    [Test]
    public static void OneSoundOnceTakesItsEntityAway()
    {
        if (!Quiet.Ready()) return;
        using var stage = new Stage();
        void Once(SoundOnce sound) => stage.World.Add(stage.World.Create(), sound);
        Once(new() { Clip = "long.wav", Bus = "Effects", Position = new(1, 0, 0) }); Once(new() { Clip = "other.wav", Flat = true, Volume = .5f, Pitch = 2, Priority = 3 });
        Once(new() { Clip = "long.wav", Position = new(41, 0, 0) }); Once(new() { Clip = "broken.wav" });
        stage.Tick();
        Check.That(stage.Library.Budget.Active == 2, $"the two that are heard: {stage.Library.Budget.Active}");
        Check.That(stage.World.Filter().With<SoundOnce>().Build(gateSystem: false).EntitiesCount == 0, "none is left");
        stage.Tick();
        Check.That(stage.Library.Budget.Active == 2, "and none comes twice");
    }

    [Test]
    public static void WhatMattersIsHeardFirst()
    {
        if (!Quiet.Ready()) return;
        using var stage = new Stage(2);
        int[] ids = [.. Enumerable.Range(0, 3).Select(_ => stage.Add(Stage.Of("long.wav")))];
        stage.Tick();
        Check.That(ids.Count(id => stage.World.Get<SoundSource>(id).Playing) == 2, "two voices, two sounds");
        int dear = stage.Add(Stage.Of("other.wav") with { Priority = 1 }); stage.Tick(2);
        Check.That(stage.World.Get<SoundSource>(dear).Playing && ids.Count(id => stage.World.Get<SoundSource>(id).Playing) == 1, "the important one takes a voice");
    }

    [Test]
    public static void ARoomAndSpeedAreHeard()
    {
        if (!Quiet.Ready()) return;
        using var stage = new Stage();
        foreach (var (preset, priority) in new[] { (ReverbPreset.Cave, 2), (ReverbPreset.Hall, 1), (ReverbPreset.Forest, 1) })
        {
            int zone = stage.World.Create();
            stage.World.Add(zone, new ReverbZone { Preset = preset, Priority = (byte)priority, HalfExtents = new(5, 5, 5), Blend = 2, Wet = 1 });
            stage.World.Add(zone, Stage.At(priority == 2 ? 6 : 0, 0, 0));
        }
        int id = stage.Add(Stage.Of("long.wav", true) with { Doppler = 1 }, -20);
        for (int i = 0; i < 20; i++) { stage.World.Get<WorldTransform>(id).Position += new Vector3(2, 0, 0); stage.World.Get<WorldTransform>(stage.Ears).Position += new Vector3(.5f, 0, 0); stage.Tick(); }
        Check.That(stage.Library.Loops.Real == 1, "past the ears and through the rooms");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++) stage.Tick();
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, $"a frame allocates nothing: {GC.GetAllocatedBytesForCurrentThread() - before}");
        stage.System.FrameTime = -1; stage.Tick(2);
        Check.That(stage.Library.Loops.Real == 1, "by the clock as well");
    }
}
