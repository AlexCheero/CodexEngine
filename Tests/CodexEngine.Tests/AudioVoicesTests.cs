using System.Runtime.InteropServices;
using CodexEngine.Audio;
using CodexEngine.Framework.Audio;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Vector3 = System.Numerics.Vector3;

namespace CodexEngine.Tests;

/// <summary>OpenAL with no sound card: its own null output, which plays in time and is heard by nobody.</summary>
static class Quiet
{
    [DllImport("libc")] static extern int setenv(string name, string value, int overwrite);
    static readonly bool ready = Start();

    static bool Start()
    {
        if (!OperatingSystem.IsLinux()) return false;
        setenv("ALSOFT_DRIVERS", "null", 1);
        Check.That(AudioOutput.IsThere, "OpenAL opens its null output");
        return true;
    }

    /// <summary>Whether there is one here: elsewhere than on Linux the sounds would be heard, and the test has nothing to do.</summary>
    public static bool Ready() => ready;

    /// <summary>A folder with long, short, stereo and broken sounds, taken away at the end.</summary>
    public sealed class Folder : IDisposable
    {
        public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "codex-sounds-" + Guid.NewGuid().ToString("N"));
        public Folder()
        {
            Directory.CreateDirectory(Path);
            Write("long.wav", Wav.Silence(30)); Write("other.wav", Wav.Silence(30)); Write("short.wav", Wav.Silence(.05f));
            Write("stereo.wav", Wav.Riff(Wav.Format(1, 2, 8000, 16), Wav.Chunk("data", new byte[4 * 80000]), Wav.Loop(8000, 15999)));
            Write("broken.wav", [1, 2, 3, 4, 5, 6, 7, 8]);
        }
        public void Write(string name, byte[] data) => File.WriteAllBytes(this[name], data);
        public string this[string name] => System.IO.Path.Combine(Path, name);
        public void Dispose() => Directory.Delete(Path, true);
    }

    /// <summary>Waits for what another thread or the output itself does.</summary>
    public static bool Until(Func<bool> done, int milliseconds = 10000)
    {
        for (long end = Environment.TickCount64 + milliseconds; Environment.TickCount64 < end; Thread.Sleep(2)) if (done()) return true;
        return done();
    }
}

/// <summary>Sounds, voices, budgets and music on an output nobody hears.</summary>
static class AudioVoicesTests
{
    static Exception Thrown(Action call) { try { call(); return null; } catch (Exception e) { return e; } }

    [Test]
    public static void ASoundsMeasures()
    {
        Check.That(SoundEffect.GetSampleDuration(16000, 8000, AudioChannels.Mono) == TimeSpan.FromSeconds(1) && SoundEffect.GetSampleDuration(16000, 8000, AudioChannels.Stereo) == TimeSpan.FromSeconds(.5), "how long");
        Check.That(SoundEffect.GetSampleSizeInBytes(TimeSpan.FromSeconds(1), 8000, AudioChannels.Stereo) == 32000, "how large");
        Check.That(Thrown(() => SoundEffect.FromStream(null)) is ArgumentNullException && Thrown(() => SoundEffect.FromStream(new MemoryStream("no sound at all"u8.ToArray()))) is NotSupportedException, "refused");
    }

    [Test]
    public static void EveryKindOfWavBecomesASound()
    {
        if (!Quiet.Ready()) return;
        foreach (var (kind, bits, channels) in new[] { (1, 8, 1), (1, 8, 2), (1, 16, 1), (1, 16, 2), (3, 32, 1), (3, 32, 2) })
            foreach (bool extensible in new[] { false, true })
            {
                using var it = SoundEffect.FromStream(new MemoryStream(Wav.Riff(Wav.Format(kind, channels, 8000, bits, extensible), Wav.Chunk("data", new byte[4000 * channels * bits / 8]))));
                Check.That(it.Duration == TimeSpan.FromSeconds(.5), $"{kind}, {bits} bits, {channels}: {it.Duration}");
            }
        Exception Of(params byte[][] chunks) => Thrown(() => SoundEffect.FromStream(new MemoryStream(Wav.Riff(chunks))));
        Check.That(Of(Wav.Format(1, 1, 8000, 24), Wav.Chunk("data", new byte[30])) is NotSupportedException && Of(Wav.Format(1, 6, 8000, 16), Wav.Chunk("data", new byte[120])) is NotSupportedException, "what it does not play");
    }

    /// <summary>A chunk of an odd size has a byte after it: tools that write a file's title there write such files.</summary>
    [Test]
    public static void OddChunksDoNotSpoilASound()
    {
        if (!Quiet.Ready()) return;
        byte[] odd = Wav.Chunk("LIST", [1, 2, 3, 4, 5]), format = Wav.Format(1, 1, 8000, 8), data = Wav.Chunk("data", new byte[801]);
        foreach (var chunks in new[] { new[] { odd, format, data }, [format, odd, data], [format, data, odd, Wav.Loop(100, 200)] })
        {
            using var it = SoundEffect.FromStream(new MemoryStream(Wav.Riff(chunks)));
            Check.Near((float)it.Duration.TotalSeconds, 801 / 8000f, 1e-5f, "all of it");
        }
    }

    [Test]
    public static void AnInstancePlaysPausesAndStops()
    {
        if (!Quiet.Ready()) return;
        var effect = new SoundEffect(new byte[16000 * 20], 8000, AudioChannels.Mono);
        var it = effect.CreateInstance();
        Check.That(it.State == SoundState.Stopped && it is { Volume: 1, Pitch: 0, Pan: 0, IsLooped: false }, "at rest");
        it.Volume = .5f; it.Pitch = 4; it.Pan = -1; it.IsLooped = true;
        Check.That(it is { Volume: .5f, Pitch: 1, Pan: -1, IsLooped: true }, "as it is told");
        Check.That(Thrown(() => it.Pan = 1.1f) is ArgumentOutOfRangeException && Thrown(() => it.Volume = -1) is ArgumentOutOfRangeException, "refused");
        it.Resume(); Check.That(it.State == SoundState.Stopped, "nothing to go on with");
        it.Play(); Check.That(it.State == SoundState.Playing, "playing");
        it.Pause(); Check.That(it.State == SoundState.Paused, "paused"); it.Resume(); Check.That(it.State == SoundState.Playing, "again");
        it.Apply3D(new AudioListener(), new AudioEmitter { Position = new(5, 0, 0) }); it.Apply3D([new AudioListener()], new AudioEmitter());
        Check.That(Thrown(() => it.Apply3D((AudioListener)null, new AudioEmitter())) is ArgumentNullException && Thrown(() => it.Apply3D(new AudioListener(), null)) is ArgumentNullException && Thrown(() => it.Apply3D((AudioListener[])null, new AudioEmitter())) is ArgumentNullException, "null is refused");
        OneShotBank.SetLowPass(it, 500); OneShotBank.SetLowPass(it, 22000);
        it.Stop(); Check.That(it.State == SoundState.Stopped, "stopped");
        it.Play(); Check.That(effect.Play(.1f, 0, 0), "one of its own");
        effect.Dispose(); effect.Dispose();
        Check.That(effect.IsDisposed && it.IsDisposed && it.State == SoundState.Stopped, "its instances go with it");
        float was = SoundEffect.MasterVolume;
        SoundEffect.MasterVolume = .25f; Check.That(SoundEffect.MasterVolume == .25f, "all of them"); SoundEffect.MasterVolume = was;
    }

    [Test]
    public static void OneShotsShareTheirVoices()
    {
        if (!Quiet.Ready()) return;
        using var folder = new Quiet.Folder();
        using var bank = new OneShotBank(folder.Path, 3);
        bank.Load("long.wav"); bank.Load("LONG.WAV"); bank.Load("short.wav"); bank.Load("stereo.wav");
        Check.That(bank.Has("long.wav") && !bank.Has("other.wav") && MathF.Abs(bank.Length("long.wav") - 30) < 1e-3f, "what it has");
        // Three voices for the mono clips and three for the stereo one, all of one pool.
        var voices = Enumerable.Range(0, 6).Select(_ => bank.Play("long.wav", 1, 1, 0)).ToArray();
        Check.That(voices.All(v => v.IsValid && bank.IsPlaying(v)) && !default(OneShotBank.Voice).IsValid && !bank.IsPlaying(default), "each has its own");
        var seventh = bank.Play("stereo.wav", 5, 9, -7);
        Check.That(bank.IsPlaying(seventh) && !bank.IsPlaying(voices[0]) && bank.IsPlaying(voices[1]), "one more takes the oldest's");
        bank.Stop(voices[0]); bank.SetVolume(voices[0], 0); bank.Set(voices[0], 0, 1, 0); bank.Pause(voices[0], true); bank.Shape(voices[0], 100, true);
        Check.That(bank.IsPlaying(seventh), "whose handle no longer reaches it");
        bank.Pause(seventh, true); Check.That(!bank.IsPlaying(seventh), "paused"); bank.Pause(seventh, false); Check.That(bank.IsPlaying(seventh), "and on");
        bank.Pause(voices[1], true);
        Check.That(!Enumerable.Range(0, 5).Select(_ => bank.Play("long.wav", 1, 1, 0)).Any(v => !bank.IsPlaying(v)), "a full bank still plays the new");
        bank.SetLowPass(300); bank.Shape(seventh, 5000, true); bank.SetLowPass(22000);
        bank.Stop(seventh); Check.That(!bank.IsPlaying(seventh), "stopped");
        var brief = bank.Play("short.wav", 1, 1, 0);
        Check.That(Quiet.Until(() => !bank.IsPlaying(brief)), "it ends by itself");
        Check.That(Thrown(() => bank.Load("none.wav")) is FileNotFoundException && Thrown(() => bank.Load("broken.wav")) is NotSupportedException && Thrown(() => new OneShotBank(folder.Path, 0)) is ArgumentOutOfRangeException && Thrown(() => bank.Play("none.wav", 1, 1, 0)) is KeyNotFoundException, "refused");
    }

    static readonly SoundCategory Few = new("Few", 2, 40, 3, .1f, 100, .5f), Many = new("Many", 99, 40, 3, .1f, 100, 1);

    [Test]
    public static void ABudgetChoosesWhatIsHeard()
    {
        if (!Quiet.Ready()) return;
        using var folder = new Quiet.Folder();
        using var bank = new OneShotBank(folder.Path, 16);
        bank.Load("long.wav");
        var budget = new SoundBudget { MaxActive = 4 };
        int Start(SoundCategory of, Vector3? at = null, int group = 0, int priority = -1, float volume = 1) => budget.Start(bank, "long.wav", of, volume, 1, 0, at, group, priority);
        Check.That(budget.Start(null, "long.wav", Few, 1, 1, 0) == 0 && budget.Start(bank, null, Few, 1, 1, 0) == 0 && Start(Few, volume: 0) == 0 && Start(Few, new(40, 0, 0)) == 0 && budget.Refused == 4, "no bank, no clip, nothing to hear, too far");
        int near = Start(Few, new(5, 0, 0)), far = Start(Few, new(20, 0, 0));
        Check.That(near != 0 && far != 0 && budget.IsPlaying(near) && budget.IsPlaying(far), "two");
        Check.That(Start(Few, new(17, 0, 0)) == 0, "a little nearer than the farthest is not enough");
        int nearer = Start(Few, new(10, 0, 0));
        Check.That(nearer != 0 && !budget.IsPlaying(far) && budget.IsPlaying(near), "much nearer takes its place");
        Check.That(Start(Few, new(1, 0, 0), priority: 101) == 0, "one that matters less does not");
        int dear = Start(Few, new(39, 0, 0), priority: 1);
        Check.That(dear != 0 && !budget.IsPlaying(nearer), "one that matters more does, from afar");
        budget.Tick(.01f);
        Check.That(budget.Active == 2, "those that fade are not counted");
        int a = Start(Many), b = Start(Many);
        Check.That(a != 0 && b != 0 && Start(Many, new(30, 0, 0)) == 0, "all four are taken");
        int c = Start(Many, priority: 50);
        Check.That(c != 0 && new[] { near, a, b }.Count(budget.IsPlaying) == 2, "one gives way");
        budget.Tick(.2f); Check.That(budget.Active == 4, "still four");
        budget.Stop(c); budget.Stop(c); budget.Stop(0); budget.Tick(.01f);
        Check.That(budget.Active == 3 && !budget.IsPlaying(c), "stopped");
        budget.Listener = new(100, 0, 0); budget.Tick(.01f);
        Check.That(!budget.IsPlaying(dear), "left behind it ends");
        budget.Clear();
        Check.That(budget.Active == 0 && !budget.IsPlaying(a) && !budget.IsPlaying(b), "cleared");
    }

    [Test]
    public static void ABudgetMergesABurst()
    {
        if (!Quiet.Ready()) return;
        using var folder = new Quiet.Folder();
        using var bank = new OneShotBank(folder.Path, 16);
        bank.Load("long.wav");
        var budget = new SoundBudget { MaxActive = 90 };
        bool Play(int group, Vector3? at) => budget.Play(bank, "long.wav", Many, 1, 1, 0, at, group);
        Check.That(Play(1, Vector3.Zero) && !Play(1, new(2, 0, 0)), "one of a burst");
        Check.That(Play(2, Vector3.Zero) && Play(1, new(4, 0, 0)) && Play(1, null) && Play(0, Vector3.Zero) && Play(0, Vector3.Zero), "another group, another place, none");
        budget.Tick(.05f); Check.That(!Play(1, Vector3.Zero), "for as long as it says"); budget.Tick(.06f); Check.That(Play(1, Vector3.Zero), "and no longer");
        budget.Clear(); Check.That(Play(1, Vector3.Zero), "cleared it has heard nothing");
    }

    [Test]
    public static void ABudgetFollowsTheBus()
    {
        if (!Quiet.Ready()) return;
        using var folder = new Quiet.Folder();
        using var reverb = new AudioReverb();
        using var bank = new OneShotBank(folder.Path, 4) { Reverb = reverb };
        bank.Load("long.wav");
        var mixer = new AudioMixer();
        var bus = mixer.Add("Bus");
        var budget = new SoundBudget();
        int play = budget.Start(bank, "long.wav", Many with { Bus = bus, Volume = .5f }, 1, 2, 0);
        mixer.Update(.1f);
        Check.That(bus.Level == .5f, "it is heard on it");
        budget.Tick(10);
        bus.Paused = true; bus.LowPass = 500; mixer.Update(.1f); budget.Tick(1);
        for (int i = 0; i < 10; i++) budget.Tick(10);
        Check.That(budget.IsPlaying(play) && budget.Active == 1, "paused it does not run out");
        bus.Paused = false; mixer.Update(.1f); budget.Tick(1);
        Check.That(budget.IsPlaying(play), "and goes on");
        Check.That(budget.Move(play, .5f, .5f, 0, new(1, 0, 0)), "at a quarter of the speed what is left takes four times as long");
        budget.Tick(12); Check.That(budget.IsPlaying(play), "not over yet"); budget.Tick(9); Check.That(!budget.IsPlaying(play) && !budget.Move(play, 1, 1, 0, default), "over");
        reverb.Set(new ReverbSettings { Wet = .5f, Decay = 2 }); reverb.Set(new ReverbSettings { Wet = .5f, Decay = 2 }); reverb.Set(default);
    }

    [Test]
    public static void LoopsOnRealVoices()
    {
        if (!Quiet.Ready()) return;
        using var folder = new Quiet.Folder();
        using var bank = new LoopBank { MaxSpeed = 2 };
        int mono = bank.Load(folder["long.wav"], 2), stereo = bank.Load(folder["stereo.wav"], 1);
        Check.That(bank.Count == 2 && bank.Voices(mono) == 2 && MathF.Abs(bank.Length(stereo) - 10) < 1e-3f, "what it has");
        bank.Start(mono, 1, 95, 1, 1, 0); bank.Start(stereo, 0, 9.5f, 1, 5, 2);
        Check.That(bank.Sounding(mono, 1) && !bank.Sounding(mono, 0) && bank.Sounding(stereo, 0), "started, from past the end too");
        bank.Set(mono, 1, .5f, 1, -1); bank.Shape(mono, 1, 400, false);
        bank.Stop(mono, 1); Check.That(!bank.Sounding(mono, 1), "stopped");
        int brief = bank.Load(folder["short.wav"], 1);
        bank.Start(brief, 0, 0, 1, 1, 0); Thread.Sleep(150);
        Check.That(bank.Sounding(brief, 0), "a loop does not end");
        Check.That(Thrown(() => bank.Load(folder["long.wav"], 0)) is ArgumentOutOfRangeException && Thrown(() => bank.Load(folder["none.wav"], 1)) is FileNotFoundException, "refused");
    }

    [Test]
    public static void SamplesOnesOwnStream()
    {
        if (!Quiet.Ready()) return;
        using var stream = new SampleStream(8000, 3) { Volume = .5f, Pan = .5f };
        Check.That(stream.Free == 3 && !stream.Write(new short[1]) && stream.Heard == 0, "empty");
        var piece = new short[2 * 160];
        Check.That(stream.Write(piece) && stream.Write(piece) && stream.Write(piece) && !stream.Write(piece) && stream.Free == 0, "three pieces and no more");
        stream.Playing = true;
        Check.That(Quiet.Until(() => stream.Free > 0) && stream.Heard >= 160, "one is played");
        Check.That(Quiet.Until(() => stream.Heard == 480) && stream.Free == 3, "all are");
        Check.That(stream.Write(piece) && Quiet.Until(() => stream.Heard == 640), "it goes on when there is more");
        stream.Playing = false;
        Check.That(stream.Write(piece) && stream.Free == 2 && stream.Heard == 640, "what comes while it is held is kept, though it had run dry");
        stream.Playing = true;
        Check.That(Quiet.Until(() => stream.Heard == 800), "for when it goes on");
        stream.Playing = false; stream.Write(piece); stream.Clear();
        Check.That(stream.Heard == 0 && stream.Free == 3, "cleared");
        stream.Dispose(); stream.Dispose();
        Check.That(!stream.Write(piece), "disposed it takes nothing");
    }

    [Test]
    public static void MusicPlaysFadesAndEnds()
    {
        if (!Quiet.Ready()) return;
        using var folder = new Quiet.Folder();
        var mixer = new AudioMixer();
        var bus = mixer.Add("Music");
        using var player = new MusicPlayer(bus);
        mixer.Update(0);
        player.Play(folder["long.wav"], 1);
        player.Update(.5f);
        var first = player.Current;
        Check.Near(first.Volume, MathF.Sin(MathF.PI / 4), 1e-4f, "half way in, as loud as two that cross");
        Check.That(Quiet.Until(() => first.Position > .02f) && player.Playing == folder["long.wav"] && MathF.Abs(first.Length - 30) < 1e-3f, "it plays");
        player.Play(folder["long.wav"]); Check.That(player.Current == first, "the same again is no change");
        bus.Paused = true; mixer.Update(0); player.Update(1); Check.That(!first.Playing && first.Volume < .8f, "paused it does not fade"); bus.Paused = false; mixer.Update(0);
        first.Seek(20); Check.That(Quiet.Until(() => { player.Update(0); return first.Position >= 20; }), "sought");
        player.Play(folder["other.wav"], 1); player.Update(.5f);
        Check.That(player.Current != first && first.Volume > .1f && player.Current.Volume > .1f, "two cross"); player.Update(.6f);
        Check.That(player.Playing == folder["other.wav"], "one is left");
        player.Stop(0); player.Update(.01f); Check.That(player.Playing == null, "stopped");
        player.Play(folder["short.wav"], 0, false);
        Check.That(Quiet.Until(() => { player.Update(.001f); return player.Playing == null; }), "it ends"); Check.That(player.Error == null, "well");
        player.Play(folder["broken.wav"], 0);
        Check.That(Quiet.Until(() => { player.Update(.001f); return player.Error != null; }) && player.Error.Contains("broken.wav"), "which file it was");
    }

    /// <summary>Held music is sought to its place and waits there, whether it has been heard before or not.</summary>
    [Test]
    public static void HeldMusicWaitsWhereItIsSought()
    {
        if (!Quiet.Ready()) return;
        using var folder = new Quiet.Folder();
        using var fresh = new MusicStream(folder["long.wav"]);
        Check.That(Quiet.Until(() => fresh.Length > 0), "read ahead");
        foreach (float to in new[] { 20, 3 })
        {
            fresh.Seek(to); Thread.Sleep(100);
            Check.Near(fresh.Position, to, .01f, "it waits");
            fresh.Playing = true; Check.That(Quiet.Until(() => fresh.Position > to + .02f) && fresh.Position < to + 2, $"and goes on from there: {fresh.Position}");
            fresh.Playing = false;
        }
    }

    [Test]
    public static void APlaylistGoesOn()
    {
        if (!Quiet.Ready()) return;
        using var folder = new Quiet.Folder();
        folder.Write("second.wav", Wav.Silence(.05f, 11025));
        var bus = new AudioMixer().Add("Music");
        foreach (float cross in new[] { 0, .02f })
        {
            using var player = new MusicPlayer(bus);
            player.Play(new MusicPlaylist([folder["short.wav"], folder["second.wav"]], again: false), cross, 0);
            var heard = new List<string>();
            Check.That(Quiet.Until(() => { player.Update(.005f); if (player.Playing is { } now && !heard.Contains(now)) heard.Add(now); return player.Playing == null; }), "it ends");
            // (without a pause between them the next is read ahead; what is named is what is heard)
            Check.That(heard.SequenceEqual([folder["short.wav"], folder["second.wav"]]) && player.Error == null, $"one after the other, {cross} s across: {string.Join(", ", heard)} {player.Error}");
        }
    }

    [Test]
    public static void TheWholeOutputPauses()
    {
        if (!Quiet.Ready()) return;
        AudioOutput.Paused = true; bool could = AudioOutput.Paused; AudioOutput.Paused = false;
        Check.That(could && !AudioOutput.Paused, "held and let go");
    }

    /// <summary>Sounds nobody holds any more: their sources and their places on the effect's list go too.</summary>
    [Test]
    public static void SoundsLetGoOfAreFreed()
    {
        if (!Quiet.Ready()) return;
        const System.Reflection.BindingFlags inner = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var effect = new SoundEffect(new byte[800], 8000, AudioChannels.Mono);
        var list = (List<WeakReference>)typeof(SoundEffect).GetField("Instances", inner).GetValue(effect);
        for (int i = 0; i < 20; i++) effect.CreateInstance().Dispose();
        Check.That(list.Count == 0, $"{list.Count} of those disposed are listed yet");
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void Many(SoundEffect of) { for (int i = 0; i < 20; i++) of.CreateInstance().Play(); }
        Many(effect);
        int Sources() => (int)typeof(SoundEffect).GetField("sources", inner).GetValue(effect);
        Check.That(Sources() == 20, "each has a source");
        Check.That(Quiet.Until(() => { GC.Collect(); GC.WaitForPendingFinalizers(); return Sources() == 0; }) && list.Count == 0, $"{Sources()} sources and {list.Count} places are kept");
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference Whole() { var one = new SoundEffect(new byte[8000], 8000, AudioChannels.Mono); one.CreateInstance().Play(); return new WeakReference(one, true); }
        var gone = Whole();
        Check.That(Quiet.Until(() => { GC.Collect(); GC.WaitForPendingFinalizers(); return !gone.IsAlive; }), "an effect nobody holds goes once it is silent");
        effect.Dispose();
    }

    /// <summary>A file's loop names its last frame, which is heard.</summary>
    [Test]
    public static void ALoopHasItsLastFrame()
    {
        if (!Quiet.Ready()) return;
        const System.Reflection.BindingFlags inner = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        foreach (var (start, last, length) in new[] { (100, 199, 100u), (100, 799, 700u), (100, 800, 700u), (0, 0, 0u) })
        {
            byte[] file = Wav.Riff(Wav.Format(1, 1, 8000, 8), Wav.Chunk("data", new byte[800]), Wav.Loop(start, last));
            using var it = SoundEffect.FromStream(new MemoryStream(file));
            Check.That((uint)typeof(SoundEffect).GetField("loopLength", inner).GetValue(it) == length, $"{start} to {last}");
            using var music = AudioFile.Open(new MemoryStream(file));
            Check.That(length == 0 || music.LoopStart == start && music.LoopEnd == start + length, $"{start} to {last} as music: {music.LoopStart} to {music.LoopEnd}");
        }
    }
}

/// <summary>The sound moves to another output while it plays (the null output stands for both).</summary>
static class AudioFollowerTests
{
    [Test]
    public static void WhatPlaysGoesOnAtAnotherOutput()
    {
        if (!Quiet.Ready()) return;
        using var folder = new Quiet.Folder();
        using var file = File.OpenRead(folder["long.wav"]);
        using var effect = SoundEffect.FromStream(file);
        using var playing = effect.CreateInstance();
        using var paused = effect.CreateInstance();
        playing.Play(); paused.Play(); paused.Pause();
        int moves = AudioFollower.Moves;
        // (the system tells of one change several times)
        for (int i = 0; i < 3; i++) AudioFollower.Changed();
        Check.That(Quiet.Until(() => AudioFollower.Moves == moves + 1), "it moved");
        Check.That(playing.State == SoundState.Playing && paused.State == SoundState.Paused, "sounds are as they were");
        Check.That(AudioDevice.Connected && !Quiet.Until(() => AudioFollower.Moves > moves + 1, 1500), "once for one change");

        AudioOutput.Paused = true;
        Check.That(AudioDevice.Reopen() && AudioOutput.Paused && playing.State == SoundState.Playing, "moved while all is held");
        AudioOutput.Paused = false;
    }
}
