using System.Text.Json.Nodes;
using CodexEngine.Audio;

namespace CodexEngine.Tests;

/// <summary>What AudioBusTests leaves: solo, cutoffs, rooms, ducks in time, and mixers read from a file.</summary>
static class AudioMixerTests
{
    static Exception Thrown(Action call) { try { call(); return null; } catch (Exception e) { return e; } }

    [Test]
    public static void SoloSilencesTheRest()
    {
        var mixer = new AudioMixer();
        AudioBus music = mixer.Add("Music"), effects = mixer.Add("Effects"), guns = mixer.Add("Guns", effects), steps = mixer.Add("Steps", effects);
        guns.Solo = true; mixer.Update(0);
        Check.That(guns.Gain == 1 && effects.Gain == 1 && mixer.Master.Gain == 1 && music.Gain == 0 && steps.Gain == 0, "it and what it goes through");
        guns.Solo = false; effects.Solo = true; mixer.Update(0);
        Check.That(guns.Gain == 1 && steps.Gain == 1 && music.Gain == 0, "all below it");
        music.Solo = true; mixer.Update(0);
        Check.That(music.Gain == 1 && guns.Gain == 1, "two at once");
        effects.Mute = true; mixer.Update(0);
        Check.That(guns.Gain == 0 && music.Gain == 1, "mute is mute");
        Check.That(guns.IsUnder(effects) && guns.IsUnder(mixer.Master) && guns.IsUnder(guns) && !effects.IsUnder(guns), "who is under whom");
    }

    [Test]
    public static void CutoffsPausesAndRoomsGoDown()
    {
        var mixer = new AudioMixer();
        AudioBus a = mixer.Add("A"), b = mixer.Add("B", a);
        a.LowPass = 900; b.LowPass = 5000; a.Reverb = false; a.Paused = true;
        mixer.Update(0);
        Check.That(b.Cutoff == 900 && !b.HasReverb && b.IsPaused && !mixer.Master.IsPaused && mixer.Master.Cutoff == AudioBus.Open, "the lowest on the way");
        a.LowPass = -5; a.Volume = -1; mixer.Update(0);
        Check.That(a.Cutoff == 20 && a.Gain == 0, "none below what is heard");
        a.Volume = 1; b.UserVolume = 3; mixer.Update(0);
        Check.That(b.Gain == 1, "a player's volume is at most all");
        b.Sounding(.5f); b.Sounding(.25f); mixer.Update(.1f);
        Check.That(b.Level == .5f && a.Level == .5f && mixer.Master.Level == .5f, "the loudest is heard above");
        mixer.Update(.1f);
        Check.That(b.Level == 0, "for one frame");
    }

    /// <summary>A snapshot that shuts a bus altogether is left as well as any other.</summary>
    [Test]
    public static void AClosedCutoffOpensAgain()
    {
        var mixer = new AudioMixer();
        var bus = mixer.Add("Bus");
        mixer.AddSnapshot("shut", (bus, .5f, 0));
        mixer.FadeTo("shut", 1);
        mixer.Update(.5f); Check.That(bus.Cutoff is >= 20 and < 5000, $"closing: {bus.Cutoff}");
        mixer.Update(.6f); Check.That(bus.Cutoff == 20 && bus.Gain == .5f, "shut");
        mixer.FadeTo(null, 1);
        mixer.Update(.5f); Check.That(bus.Cutoff is > 20 and < AudioBus.Open, $"half open: {bus.Cutoff}");
        mixer.Update(.6f); Check.That(bus.Cutoff == AudioBus.Open && bus.Gain == 1, $"open: {bus.Cutoff}");
        mixer.FadeTo("shut", 0); mixer.Update(0); Check.That(bus.Cutoff == 20 && mixer.Snapshot == "shut", "at once");
        Check.That(Thrown(() => mixer.FadeTo("other", 1)) is KeyNotFoundException && mixer.Snapshot == "shut", "one there is not");
    }

    [Test]
    public static void ADuckHoldsAndLetsGo()
    {
        var mixer = new AudioMixer();
        AudioBus music = mixer.Add("Music"), voice = mixer.Add("Voice");
        mixer.Add(new AudioDuck { Bus = music, By = voice, To = .5f, Attack = .1f, Hold = .2f, Release = 1, Threshold = .1f });
        void Step(float dt, float level) { if (level > 0) voice.Sounding(level); mixer.Update(dt); }
        Step(.05f, .05f); Check.That(music.Gain == 1, "too quiet to make way for");
        Step(.05f, 1); Check.Near(music.Gain, .75f, 1e-5f, "half way down"); Step(.05f, 1); Step(.05f, 1); Check.Near(music.Gain, .5f, 1e-5f, "down, and no farther");
        Step(.1f, 0); Check.Near(music.Gain, .5f, 1e-5f, "it waits"); Step(.15f, 0); Check.Near(music.Gain, .575f, 1e-5f, "then lets go");
        Step(5, 0); Check.That(music.Gain == 1, "all the way");
        Check.That(Thrown(() => mixer.Add(new AudioDuck { Bus = mixer.Master, By = voice })) is ArgumentException && Thrown(() => mixer.Add(new AudioDuck { Bus = music })) is ArgumentException && mixer.Ducks.Count == 1, "none makes way for itself");
    }

    [Test]
    public static void AMixerIsReadFromItsFile()
    {
        var mixer = AudioMixer.Parse("""
            { // all of it
              "buses": { "All": { "volume": 0.9, "buses": { "Music": { "lowPass": 8000 }, "World": { "reverb": false, "buses": { "Steps": null } } } } },
              "ducks": [ { "bus": "Music", "by": "World", "to": 0.2, "hold": 1 } ],
              "snapshots": { "Under": { "World": { "volume": 0.5, "lowPass": 400 }, "Music": 0.25 }, },
            }
            """);
        Check.That(mixer.Buses.Select(b => b.Name).SequenceEqual(["All", "Music", "World", "Steps"]) && mixer.Master.Volume == .9f && mixer.Find("Music").LowPass == 8000 && !mixer.Find("World").Reverb && mixer.Find("Steps").Parent.Name == "World", "its buses");
        Check.That(mixer.Ducks.Single() is { To: .2f, Hold: 1, Attack: .15f, Release: .8f, Threshold: .02f, Bus.Name: "Music", By.Name: "World" }, "its ducks");
        mixer.FadeTo("Under", 0); mixer.Update(0);
        Check.That(mixer.Find("Steps").Cutoff == 400 && MathF.Abs(mixer.Find("Music").Gain - .225f) < 1e-6f, "its snapshots");
        Check.That(mixer.FindOrMaster("None") == mixer.Master && mixer.Find("steps") == null, "by its exact name");
        foreach (string wrong in new[] { "[]", "{}", """{ "buses": { "A": {}, "B": {} } }""", """{ "buses": { "A": { "loud": 1 } } }""", """{ "buses": { "A": {} }, "ducks": [ { "bus": "A", "by": "B" } ] }""", """{ "buses": { "A": {} }, "snapshots": { "x": { "B": 1 } } }""" })
            Check.That(Thrown(() => AudioMixer.Parse(wrong)) is FormatException, wrong);
        string path = Path.Combine(Path.GetTempPath(), "codex-mixer-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{ broken");
            Check.That(Thrown(() => AudioMixer.Load(path)) is FormatException e && e.Message.Contains(path), "which file it was");
            File.WriteAllText(path, """{ "buses": { "A": { "buses": { "B": {} } } } }""");
            Check.That(AudioMixer.Load(path).Buses.Count == 2, "from the disk");
        }
        finally { File.Delete(path); }
        mixer.LoadUser(JsonNode.Parse("""{ "Music": { "volume": 4, "mute": true }, "Gone": { "volume": 0 } }""").AsObject());
        Check.That(mixer.Find("Music") is { UserVolume: 1, UserMute: true } && mixer.Find("World").UserVolume == 1, "a player's own, within bounds");
        mixer.LoadUser(null);
        Check.That(!mixer.Find("Music").UserMute, "none is as it was");
    }

    [Test]
    public static void RoomsMixEveryNumber()
    {
        var random = new Random(5);
        ReverbSettings Make() => new() { Wet = .1f + random.NextSingle(), Decay = random.NextSingle(), DecayHighs = random.NextSingle(), Highs = random.NextSingle(), Diffusion = random.NextSingle(), Density = random.NextSingle(), EarlyGain = random.NextSingle(), EarlyDelay = random.NextSingle(), LateGain = random.NextSingle(), LateDelay = random.NextSingle() };
        ReverbSettings a = Make(), b = Make(), mid = ReverbSettings.Lerp(in a, in b, .25f), dry = default;
        foreach (var field in typeof(ReverbSettings).GetFields()) Check.Near((float)field.GetValue(mid), (float)field.GetValue(a) * .75f + (float)field.GetValue(b) * .25f, 1e-6f, field.Name);
        Check.That(ReverbSettings.Lerp(in a, in b, -1).Equals(a) && ReverbSettings.Lerp(in a, in b, 2).Equals(b), "no farther than either");
        var away = ReverbSettings.Lerp(in a, in dry, .75f);
        Check.That(away.Decay == a.Decay && MathF.Abs(away.Wet - a.Wet * .25f) < 1e-6f, "a room goes as itself");
    }
}
