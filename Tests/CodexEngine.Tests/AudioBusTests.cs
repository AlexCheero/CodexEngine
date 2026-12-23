using System.Buffers.Binary;
using System.Text.Json.Nodes;
using CodexEngine.Audio;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using CodexEngine.Sound;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

namespace CodexEngine.Tests;

/// <summary>What sound works out before it reaches a device: buses, rooms, distances, files, playlists.</summary>
static class AudioBusTests
{
    const string Json = """
        {
          "buses": { "Master": { "buses": {
            "Music": { "volume": 0.8, "reverb": false },
            "World": { "buses": { "Guns": { "volume": 0.5 }, "Steps": {} } },
            "Voices": {}
          } } },
          "ducks": [{ "bus": "Music", "by": "Voices", "to": 0.25, "attack": 0.1, "hold": 0.2, "release": 0.5 }],
          "snapshots": { "Menu": { "World": { "volume": 0, "lowPass": 500 }, "Music": 0.5 } }
        }
        """;

    [Test]
    public static void BusesMultiply()
    {
        var mixer = AudioMixer.Parse(Json);
        AudioBus guns = mixer.Find("Guns"), world = mixer.Find("World"), music = mixer.Find("Music");
        world.UserVolume = .5f; mixer.Master.UserVolume = .8f; world.LowPass = 3000;
        mixer.Update(.1f);
        Check.Near(guns.Gain, .5f * .5f * .8f, 1e-6f, "down the tree");
        Check.That(guns.Cutoff == 3000 && music.Cutoff == AudioBus.Open && !music.HasReverb && guns.HasReverb, "with the low-pass and the room");
        world.Paused = true; world.UserMute = true;
        mixer.Update(.1f);
        Check.That(guns.IsPaused && !music.IsPaused && guns.Gain == 0 && music.Gain > 0, "paused and mute with what is above");
        world.UserMute = false; guns.Solo = true;
        mixer.Update(.1f);
        Check.That(guns.Gain > 0 && music.Gain == 0 && mixer.Find("Steps").Gain == 0, "one alone");
    }

    [Test]
    public static void SpeechDucksMusic()
    {
        var mixer = AudioMixer.Parse(Json);
        AudioBus music = mixer.Find("Music"), voices = mixer.Find("Voices");
        for (int i = 0; i < 4; i++) { voices.Sounding(.6f); mixer.Update(.05f); }
        Check.Near(music.Gain, .8f * .25f, 1e-4f, "down while someone speaks");
        mixer.Update(.1f);
        Check.Near(music.Gain, .8f * .25f, 1e-4f, "and between two words");
        for (int i = 0; i < 20; i++) mixer.Update(.05f);
        Check.Near(music.Gain, .8f, 1e-4f, "then up again");
    }

    [Test]
    public static void SnapshotsFade()
    {
        var mixer = AudioMixer.Parse(Json);
        AudioBus world = mixer.Find("World"), music = mixer.Find("Music");
        mixer.FadeTo("Menu", 1);
        mixer.Update(.5f);
        Check.Near(world.Gain, .5f, 1e-4f, "half way"); Check.That(world.Cutoff is > 500 and < AudioBus.Open, "muffled on the way");
        mixer.FadeTo(null, 1);
        mixer.Update(.5f);
        Check.Near(world.Gain, .75f, 1e-4f, "back from where it was");
        mixer.FadeTo("Menu", 0);
        mixer.Update(0);
        Check.That(world.Gain == 0 && world.Cutoff == 500, "at once"); Check.Near(music.Gain, .4f, 1e-5f, "times its own");
    }

    [Test]
    public static void OnlyChangedVolumesAreSaved()
    {
        var mixer = AudioMixer.Parse(Json);
        Check.That(mixer.SaveUser().Count == 0, "nothing at first");
        mixer.Find("Music").UserVolume = .3f; mixer.Find("Voices").UserMute = true;
        var saved = (JsonObject)JsonNode.Parse(mixer.SaveUser().ToJsonString());
        Check.That(saved.Count == 2, "two");
        var other = AudioMixer.Parse(Json);
        other.Find("Guns").UserVolume = .1f;
        other.LoadUser(saved);
        Check.That(other.Find("Music").UserVolume == .3f && other.Find("Voices").UserMute && other.Find("Guns").UserVolume == 1, "they come back, and the rest is as it was");
    }

    [Test]
    public static void UpdatesAllocateNothing()
    {
        var mixer = AudioMixer.Parse(Json);
        mixer.FadeTo("Menu", 5);
        mixer.Update(.01f);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) { mixer.Find("Voices").Sounding(1); mixer.Update(.01f); }
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "nothing");
    }

    [Test]
    public static void SoundsAreWhereTheyAre()
    {
        Check.That(Hearing.Gain(SoundFalloff.Natural, 1, 2, 40) == 1 && Hearing.Gain(SoundFalloff.Natural, 40, 2, 40) == 0, "near and far");
        Check.Near(Hearing.Gain(SoundFalloff.Natural, 4, 2, 40), .5f, 1e-5f, "half at twice the distance");
        Check.Near(Hearing.Gain(SoundFalloff.Linear, 21, 2, 40), .5f, 1e-5f, "half way");
        float last = 1;
        for (float d = 0; d <= 41; d += .5f) { float g = Hearing.Gain(SoundFalloff.Natural, d, 2, 40); Check.That(g <= last, "never louder farther off"); last = g; }
        var ears = new WorldTransform { Rotation = Quaternion.Identity, Scale = 1 };
        Check.That(Hearing.Pan(in ears, new(10, 0, 0), 2) > .99f && Hearing.Pan(in ears, new(-10, 0, -10), 2) < -.5f && Hearing.Pan(in ears, new(0, 0, -5), 2) == 0, "left and right");
        Check.That(Hearing.Doppler(new(0, 0, -100), new(0, 0, 30), default, default, 1) > 1.05f && Hearing.Doppler(new(0, 0, -100), new(0, 0, -30), default, default, 1) < .95f, "higher as it comes");
        Check.That(Hearing.Doppler(new(0, 0, -100), new(0, 0, 30), default, default, 0) == 1, "or not");
    }

    [Test]
    public static void RoomsBlend()
    {
        var zone = new ReverbZone { HalfExtents = new(2, 2, 2), Blend = 4 };
        var at = new WorldTransform { Position = new(10, 0, 0), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), Scale = 1 };
        Check.That(zone.Weight(in at, new(11, 1, 1)) == 1 && zone.Weight(in at, new(20, 0, 0)) == 0, "inside and far off");
        Check.Near(zone.Weight(in at, new(6, 0, 0)), .5f, 1e-4f, "half way out");
        ReverbSettings none = default, hall = new() { Wet = .4f, Decay = 4 }, cave = new() { Wet = .8f, Decay = 2 };
        var into = ReverbSettings.Lerp(in none, in hall, .5f);
        Check.That(into.Decay == 4 && MathF.Abs(into.Wet - .2f) < 1e-6f, "a room comes up as itself");
        Check.Near(ReverbSettings.Lerp(in hall, in cave, .5f).Decay, 3, 1e-5f, "two rooms mix");
    }

    static byte[] Wave(int frames, int loopStart = -1, int loopEnd = 0)
    {
        bool loop = loopStart >= 0;
        var file = new byte[44 + frames * 2 + (loop ? 68 : 0)];
        "RIFF"u8.CopyTo(file); BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), file.Length - 8);
        "WAVEfmt "u8.CopyTo(file.AsSpan(8)); BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 16);
        file[20] = 1; file[22] = 1; BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(24), 1000); BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(28), 2000); file[32] = 2; file[34] = 16;
        "data"u8.CopyTo(file.AsSpan(36)); BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(40), frames * 2);
        for (int i = 0; i < frames; i++) BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(44 + i * 2), (short)i);
        if (!loop) return file;
        var smpl = file.AsSpan(44 + frames * 2);
        "smpl"u8.CopyTo(smpl); smpl[4] = 60; smpl[8 + 28] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(smpl[(8 + 44)..], loopStart); BinaryPrimitives.WriteInt32LittleEndian(smpl[(8 + 48)..], loopEnd - 1);
        return file;
    }

    /// <summary>A loop goes round without a sample too many or too few, whatever the pieces it is read in.</summary>
    [Test]
    public static void FilesLoopWithoutAGap()
    {
        using var file = AudioFile.Open(new MemoryStream(Wave(100, 20, 90)));
        Check.That(file.Frames == 100 && file.Rate == 1000 && file.LoopStart == 20 && file.LoopEnd == 90, "it knows its loop");
        var piece = new short[2 * 33];
        int expected = 0;
        for (int n = 0; n < 10; n++)
        {
            Check.That(file.Read(piece, true) == 33, "it never ends");
            for (int i = 0; i < 33; i++)
            {
                Check.That(piece[2 * i] == expected && piece[2 * i + 1] == expected, "in order, on both sides");
                if (++expected == 90) expected = 20;
            }
        }
        file.Seek(95);
        Check.That(file.Read(piece, false) == 5 && file.Read(piece, false) == 0, "played once it ends");
    }

    [Test]
    public static void PlaylistsDoNotRepeat()
    {
        var list = new MusicPlaylist(["a", "b", "c"], seed: 7);
        string last = null;
        var count = new Dictionary<string, int>();
        for (int i = 0; i < 300; i++)
        {
            string next = list.Next();
            Check.That(next != last, "not twice running");
            count[next] = count.GetValueOrDefault(next) + 1;
            last = next;
        }
        Check.That(count.Values.All(n => n == 100), "all as often");
        var once = new MusicPlaylist(["a", "b"], again: false);
        Check.That(once.Next() == "a" && once.Next() == "b" && once.Next() == null, "once through");
    }

    sealed class Voices : ILoopVoices
    {
        public float Offset;
        public int Started, Stopped;
        int ILoopVoices.Voices(int clip) => 1;
        public float Length(int clip) => 10;
        public void Start(int clip, int voice, float offset, float volume, float speed, float pan) { Offset = offset; Started++; }
        public void Set(int clip, int voice, float volume, float speed, float pan) { }
        public void Stop(int clip, int voice) => Stopped++;
    }

    /// <summary>A loop whose bus is paused goes on where it was; clips may come after the budget.</summary>
    [Test]
    public static void HeldLoopsKeepTheirPlace()
    {
        var voices = new Voices();
        var budget = new LoopBudget(voices, 0);
        budget.Grow(1);
        var loop = budget.Create(0);
        budget.Set(loop, 1, 1, 0);
        for (int i = 0; i < 10; i++) budget.Tick(.1f);
        budget.Pause(loop, true);
        for (int i = 0; i < 30; i++) budget.Tick(.1f);
        Check.That(voices.Stopped == 1 && !budget.IsReal(loop), "it gave its voice back");
        budget.Pause(loop, false);
        budget.Tick(.1f);
        Check.That(voices.Started == 2, "and has one again"); Check.Near(voices.Offset, 1.1f, .11f, "where it was");
    }
}
