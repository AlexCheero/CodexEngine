using CodexEngine.Audio;

namespace CodexEngine.Tests;

/// <summary>Which of too many loops sound, against voices that only remember what they were told.</summary>
static class AudioLoopBudgetTests
{
    sealed class Voices(params int[] perClip) : ILoopVoices
    {
        public readonly List<string> Log = new();
        public readonly Dictionary<(int, int), (float Volume, float Speed, float Pan, float Offset)> On = new();
        int ILoopVoices.Voices(int clip) => perClip[clip];
        public float Length(int clip) => 2 + clip;
        public void Start(int clip, int voice, float offset, float volume, float speed, float pan)
        {
            Check.That(On.TryAdd((clip, voice), (volume, speed, pan, offset)), "a voice in use is not started");
            Check.That(offset >= 0 && offset < Length(clip), "inside its clip");
            Log.Add($"start {clip}");
        }
        public void Set(int clip, int voice, float volume, float speed, float pan)
        {
            Check.That(On.ContainsKey((clip, voice)), "a silent voice is not set");
            On[(clip, voice)] = (volume, speed, pan, On[(clip, voice)].Offset);
        }
        public void Stop(int clip, int voice) { Check.That(On.Remove((clip, voice)), "a silent voice is not stopped"); Log.Add($"stop {clip}"); }
        public void Shape(int clip, int voice, float cutoffHz, bool inRoom) => Log.Add($"shape {clip} {cutoffHz} {inRoom}");
    }

    [Test]
    public static void ALoopFadesInAndOut()
    {
        var voices = new Voices(1);
        var budget = new LoopBudget(voices, 1) { FadeIn = .1f, FadeOut = .2f };
        var loop = budget.Create(0);
        Check.That(loop.IsValid && !default(LoopEmitter).IsValid && budget.Live == 1 && !budget.IsReal(loop), "there, not yet heard");
        budget.Tick(.05f);
        Check.That(voices.On.Count == 0, "silent until it is set");
        budget.Set(loop, .8f, 1.5f, -.5f);
        budget.Tick(.05f);
        Check.That(budget.IsReal(loop) && budget.Real == 1 && budget.Virtual == 0 && budget.Promotions == 1, "real");
        Check.Near(voices.On[(0, 0)].Volume, .4f, 1e-5f, "half way in"); Check.Near(voices.On[(0, 0)].Offset, .125f, 1e-5f, "where it would be had it sounded from the start");
        budget.Tick(.05f);
        Check.That(MathF.Abs(voices.On[(0, 0)].Volume - .8f) < 1e-5f && voices.On[(0, 0)].Speed == 1.5f && voices.On[(0, 0)].Pan == -.5f, "all of it");
        budget.Set(loop, 7, 9, -3); budget.Tick(.05f);
        Check.That(voices.On[(0, 0)] is { Volume: 1, Speed: 4, Pan: -1 }, "within their bounds");
        budget.Release(loop);
        budget.Tick(.05f);
        Check.That(budget.Live == 1 && MathF.Abs(voices.On[(0, 0)].Volume - .75f) < 1e-5f, "released it fades");
        budget.Set(loop, .1f, 1, 0); budget.Tick(.05f);
        Check.Near(voices.On[(0, 0)].Volume, .5f, 1e-5f, "and is told nothing more");
        for (int i = 0; i < 4; i++) budget.Tick(.05f);
        Check.That(voices.On.Count == 0 && budget.Live == 0 && budget.Real == 0 && budget.Demotions == 0 && !budget.IsReal(loop) && budget.Phase(loop) == 0, "gone, which is no loss");
        budget.Release(loop); budget.Set(loop, 1, 1, 0); budget.Pause(loop, true); budget.Shape(loop, 100, true);
        var next = budget.Create(0);
        Check.That(!budget.IsReal(loop) && budget.Live == 1, "an old handle holds nothing, though its place is taken");
        budget.Release(next);
        Check.That(budget.Live == 0, "one that never sounded goes at once");
    }

    [Test]
    public static void TheImportantAndTheLoudSound()
    {
        var voices = new Voices(8, 8);
        var budget = new LoopBudget(voices, 2) { MaxReal = 2, FadeIn = 0, FadeOut = 0, Hysteresis = 1.25f };
        LoopEmitter quiet = budget.Create(0), loud = budget.Create(0), dear = budget.Create(1, 10), dumb = budget.Create(1, 0);
        budget.Set(quiet, .3f, 1, 0); budget.Set(loud, .5f, 1, 0); budget.Set(dear, .01f, 1, 0); budget.Set(dumb, .001f, 1, 0);
        budget.Tick(.01f);
        Check.That(budget.IsReal(dear) && budget.IsReal(loud) && !budget.IsReal(quiet) && !budget.IsReal(dumb), "priority first, then volume; none that cannot be heard");
        Check.That(budget.Real == 2 && budget.Virtual == 1, "one would sound");
        budget.Set(quiet, .6f, 1, 0); budget.Tick(.01f);
        Check.That(budget.IsReal(loud) && !budget.IsReal(quiet), "a little louder does not take a voice");
        budget.Set(quiet, .7f, 1, 0); budget.Tick(.01f);
        Check.That(!budget.IsReal(loud) && budget.IsReal(quiet) && budget.Demotions == 1, "much louder does");
        budget.Set(loud, .1f, 1, 0, 5); budget.Tick(.01f);
        Check.That(budget.IsReal(loud) && budget.IsReal(dear) && !budget.IsReal(quiet), "nor does volume help against priority");
        budget.Suspend();
        Check.That(voices.On.Count == 0 && budget.Real == 0 && budget.Live == 4, "suspended none sounds, all are there");
        budget.Tick(.01f);
        Check.That(voices.On.Count == 2, "until the next tick");
        budget.Clear();
        Check.That(voices.On.Count == 0 && budget.Live == 0 && !budget.IsReal(loud), "cleared");
    }

    [Test]
    public static void AShapeIsToldOnceAndAgainToANewVoice()
    {
        var voices = new Voices(1);
        var budget = new LoopBudget(voices, 1) { FadeIn = 0, FadeOut = 0 };
        var loop = budget.Create(0);
        budget.Set(loop, 1, 1, 0);
        budget.Tick(.1f);
        Check.That(voices.Log.SequenceEqual(["start 0"]), "open and in no room, unless it is said");
        budget.Shape(loop, 500, true); budget.Tick(.1f); budget.Shape(loop, 501, true); budget.Tick(.1f);
        Check.That(voices.Log.SequenceEqual(["start 0", "shape 0 500 True"]), "said once, and not for a hundredth");
        budget.Suspend(); budget.Tick(.1f);
        Check.That(voices.Log.TakeLast(3).SequenceEqual(["stop 0", "shape 0 500 True", "start 0"]), "a new voice is shaped before it starts");
    }

    /// <summary>Hundreds of loops coming, going and changing: the voices are never held twice, and who sounds is who should.</summary>
    [Test]
    public static void ACrowdSharesTheVoices()
    {
        var random = new Random(31);
        int[] perClip = [3, 5, 0, 2];
        var voices = new Voices(perClip);
        var budget = new LoopBudget(voices, 4, 4) { MaxReal = 7, Hysteresis = 1, FadeIn = 0, FadeOut = 0 };
        var all = new List<(LoopEmitter Handle, int Clip, int Priority, float Volume)>();
        for (int step = 0; step < 3000; step++)
        {
            for (int n = random.Next(3); n > 0 && all.Count < 60; n--) { int clip = random.Next(4), priority = random.Next(3); all.Add((budget.Create(clip, priority), clip, priority, 0)); }
            for (int i = all.Count - 1; i >= 0; i--)
            {
                var (handle, clip, priority, _) = all[i];
                if (random.Next(30) == 0) { budget.Release(handle); all.RemoveAt(i); continue; }
                if (random.Next(4) == 0) { float volume = random.NextSingle(); budget.Set(handle, volume, 1, 0); all[i] = (handle, clip, priority, volume); }
            }
            budget.Tick(random.NextSingle() * .1f);
            Check.That(budget.Real == voices.On.Count && budget.Real <= 7 && budget.Live == all.Count, "it knows how many");
            // The same choice made the plain way: from the best down, each that finds a voice of its clip.
            var left = perClip.ToArray();
            int free = 7;
            foreach (var e in all.Where(e => e.Volume >= budget.MinAudible).OrderBy(e => e.Priority).ThenByDescending(e => e.Volume))
            {
                bool real = free > 0 && left[e.Clip] > 0;
                if (real) { free--; left[e.Clip]--; }
                Check.That(budget.IsReal(e.Handle) == real, $"step {step}: clip {e.Clip}, priority {e.Priority}, {e.Volume}");
            }
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        var still = new LoopBudget(new Still(), 1);
        for (int i = 0; i < 40; i++) still.Set(still.Create(0), i / 40f, 1, 0);
        still.Tick(.1f);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) still.Tick(.1f);
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "a tick allocates nothing");
        try { budget.Create(4); throw new TestFailure("no such clip"); } catch (ArgumentOutOfRangeException) { }
    }

    sealed class Still : ILoopVoices
    {
        public int Voices(int clip) => 4;
        public float Length(int clip) => 0;
        public void Start(int clip, int voice, float offset, float volume, float speed, float pan) { }
        public void Set(int clip, int voice, float volume, float speed, float pan) { }
        public void Stop(int clip, int voice) { }
    }
}
