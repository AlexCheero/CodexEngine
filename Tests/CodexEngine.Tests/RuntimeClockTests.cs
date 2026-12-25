using System.Diagnostics;
using CodexECS;
using CodexEngine.Diagnostics;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>The clocks: the frames' time snapped to a display, the pacing summary, the update's report. Times are given, none is waited for.</summary>
static class RuntimeClockTests
{
    /// <summary>Frames of a display: whole periods, each measured a little off, some frames dropped.</summary>
    static IEnumerable<double> Frames(int seed, double period, double wander, int count, double dropped = 0)
    {
        var random = new Random(seed);
        double shown = 0, last = 0;
        for (int i = 0; i < count; i++)
        {
            shown += period * (random.NextDouble() < dropped ? 2 : 1);
            double read = shown + (random.NextDouble() * 2 - 1) * wander;
            yield return read - last;
            last = read;
        }
    }

    [Test]
    public static void FramesAreSnappedToTheDisplay()
    {
        foreach (var (rate, hint) in new[] { (60.0, 60.0), (59.94, 60.0), (144.0, 144.0), (60.0, 0.0), (75.0, 0.0), (120.0, 60.0) })
            for (int seed = 1; seed <= 3; seed++)
            {
                double period = 1 / rate, wall = 0, fed = 0, worst = 0;
                var clock = new FrameClock(hint);
                int i = 0, locked = 0;
                foreach (double raw in Frames(seed, period, period * .06, 3000, .003))
                {
                    double time = clock.Step(raw);
                    wall += raw; fed += time;
                    if (++i <= 1500) continue;
                    if (clock.Locked) { locked++; worst = Math.Max(worst, Math.Abs(time / period - Math.Round(time / period))); }
                    Check.That(Math.Abs(fed - wall) < period * 3, $"{rate} Hz: the time fed is {fed - wall} s off the wall's");
                }
                Check.That(locked > 1400, $"{rate} Hz told as {hint}: snapped in {locked} of 1500 frames");
                Check.That(worst < .01, $"{rate} Hz: a frame is {worst} of a period uneven");
                Check.Near((float)(clock.Period * rate), 1, .004f, "the period is learned");
            }
    }

    [Test]
    public static void FramesWithoutCadenceGoThrough()
    {
        var clock = new FrameClock(60);
        var random = new Random(2);
        for (int i = 0; i < 600; i++)
        {
            double raw = .004 + random.NextDouble() * .03;
            double fed = clock.Step(raw);
            if (i > 60) Check.That(!clock.Locked && fed == raw, "with no cadence the time is as measured");
        }
        Check.That(clock.Step(0) == 0 && clock.Step(-1) == 0 && clock.Step(3) == 3, "nothing, and a stall");
        // Once locked, it lets go when the cadence goes.
        clock = new FrameClock(60);
        foreach (double raw in Frames(1, 1 / 60.0, 0, 200)) clock.Step(raw);
        Check.That(clock.Locked, "locked");
        for (int i = 0; i < 200; i++) clock.Step(.004 + random.NextDouble() * .03);
        Check.That(!clock.Locked, "let go");
        Check.That(new FrameClock(5).Period == 1 / 60.0 && FrameClock.DisplayRefreshRate() >= 0, "a rate that cannot be is not taken");
    }

    static PacingProbe.Frame Frame(double wall, float at, float speed = 20, string note = null, int steps = 1) => new(wall, wall, steps, 0, new(at, 0, 0), new(at, 0, 0), new(at - 5, 0, 0), N.Vector3.UnitX, speed, 1, 2, 0, 0, note);

    [Test]
    public static void ASummaryTellsUnevenMotion()
    {
        const double period = 1 / 60.0;
        float step = (float)(20 * period);
        var even = Enumerable.Range(0, 200).Select(i => Frame(period, i * step)).ToList();
        string text = PacingProbe.Summary(even, out var r);
        Check.That(r.LongFrames == 0 && r.DrawnUnevenMax < 1e-3 && r.EyeUnevenMax < 1e-3 && r.FollowMax < 1e-3 && r.Speed == 20 && r.Period == period && text.Contains("60 Hz"), "even motion has no error");
        // One frame shows the thing half a frame's travel further, and one is long.
        even[100] = Frame(period * 3, 100 * step + step * .5f, note: "cells", steps: 3);
        text = PacingProbe.Summary(even, out r);
        Check.That(r.LongFrames == 1 && text.Contains("long frame 100") && text.Contains("cells") && text.Contains("1: 199, 3: 1"), text);
        Check.Near((float)r.DrawnUnevenMax, 1, .01f, "from half a travel more to half a travel less");
        PacingProbe.Summary(Enumerable.Range(0, 20).Select(i => Frame(period, 0, 0)).ToList(), out r);
        Check.That(r == default, "what stands still says nothing of motion");
    }

    [Test]
    public static void AProbeRecordsItsFrames()
    {
        string file = Path.GetTempFileName();
        var was = Console.Out;
        try
        {
            Console.SetOut(TextWriter.Null);
            Check.That(PacingProbe.Parse(null) == null && PacingProbe.Parse("x") == null && PacingProbe.Parse("0") == null, "none is asked for");
            var probe = PacingProbe.Parse($"5,{file},2");
            Check.That(PacingProbe.Current == probe, "the running one");
            int calls = 1;
            for (; ; calls++)
            {
                probe.Begin(); probe.Part("quick", 10000); probe.Lap(null); probe.Lap("lap");
                probe.Part("part", -1);
                if (probe.Record(.016, 1, .5f, new(calls, 0, 0), default, default, N.Vector3.UnitX, 10, 1)) break;
                Check.That(probe.Note == null && calls < 20, "a frame's note goes with it");
            }
            Check.That(calls == 8, $"two frames are left out and five kept, after the first: {calls}");
            var lines = File.ReadAllLines(file);
            Check.That(lines.Length == 7 && lines[0].Split(',').Length == 15 && lines.Skip(1).All(l => l.Split(',').Length == 15 && l.Contains("part") && !l.Contains("quick")), "a line a frame, as many columns as names");
            Check.That(lines[1].Split(',')[7] == "1.0000", "the drawn thing's step");
        }
        finally { Console.SetOut(was); PacingProbe.Current = null; File.Delete(file); }
    }

    sealed class Sleeper(EcsWorld world) : EcsSystem { public int Ticks; public override void Tick(EcsWorld w) { Ticks++; if (Ticks == 6) Thread.Sleep(4); _ = world; } }

    static string Report(int warm, int count)
    {
        var world = new EcsWorld();
        using var pipeline = new EcsPipeline<ESystemCategory>(world, ESystemCategory.Update);
        pipeline.Register(ESystemCategory.Update, w => new Sleeper(w));
        var clock = new UpdateClock(["input", "simulation"], warm, count) { More = _ => "one more" };
        var was = Console.Out; var said = new StringWriter();
        Console.SetOut(said);
        try
        {
            int frames = 0;
            while (!clock.Done)
            {
                Check.That(++frames < 100, "it comes to an end");
                clock.Start(); clock.Lap(0); pipeline.Tick(ESystemCategory.Update); clock.Lap(1); clock.End(pipeline); clock.Drawn(Stopwatch.Frequency / 1000);
            }
            clock.End(pipeline);
            Check.That(frames == Math.Max(1, warm) + count + 1 && !pipeline.Profile, "the warm frames, those measured, and the one that prints");
        }
        finally { Console.SetOut(was); }
        return said.ToString();
    }

    [Test]
    public static void AnUpdateIsReported()
    {
        string text = Report(3, 5);
        Check.That(text.Contains("5 frames after 3") && text.Contains("input") && text.Contains("simulation") && text.Contains("Sleeper") && text.Contains("one more"), text);
        Check.That(text.Contains("1 times a system took over 2 ms") && text.Contains("frame    2 Sleeper"), "the dear frame is named: " + text);
        Check.That(Report(0, 2).Contains("2 frames after"), "with no warm frames too");
        Check.That(!SectionClock.ParseFrames("", out int w, out int c) && w == 600 && c == 600 && SectionClock.ParseFrames("10,20", out w, out c) && w == 10 && c == 20 && SectionClock.ParseFrames("x,-4", out w, out c) && w == 600 && c == 600, "what is asked for");
    }

    [Test]
    public static void SectionsAddUp()
    {
        var clock = new SectionClock("a", "b");
        clock.Start(); clock.Lap(0);
        Check.That(clock.Ms[0] == 0, "off, nothing is measured");
        clock.On = true;
        long at = Stopwatch.GetTimestamp();
        clock.Start(); Thread.Sleep(2); clock.Lap(0); clock.Lap(1); clock.Lap(0);
        double all = Stopwatch.GetElapsedTime(at).TotalMilliseconds;
        Check.That(clock.Ms[0] >= 1.5 && clock.Ms[0] + clock.Ms[1] <= all, "a section takes what passed since the last lap");
        clock.Start();
        Check.That(clock.Ms[0] == 0, "a new frame begins at nothing");
    }

    [Test]
    public static void AProfilerReportsWhatRan()
    {
        var world = new EcsWorld();
        using var pipeline = new EcsPipeline<ESystemCategory>(world, ESystemCategory.Update);
        pipeline.Register(ESystemCategory.Update, w => new Sleeper(w));
        var sections = new SectionClock("work");
        var profiler = new FrameProfiler();
        profiler.Add("game", pipeline); profiler.Add("clock", sections);
        Check.That(profiler.Take() == null && !pipeline.Profile && !sections.On, "off it measures nothing");
        profiler.Switch(true);
        Check.That(pipeline.Profile && sections.On && profiler.On && profiler.Take() == null, "on, with no frame yet");
        for (int i = 0; i < 5; i++) { profiler.Frame(); sections.Start(); pipeline.Tick(ESystemCategory.Update); _ = new byte[5000]; sections.Lap(0); }
        profiler.Frame();
        var report = profiler.Take();
        Check.That(report.FrameMs.Length == 5 && report.Frame == 5 && report.FrameBytes.All(b => b is >= 5000 and < 100000) && report.Pipelines.Single().Name == "game" && report.Spans.Single() is { Of: "clock", Name: "work" }, "five frames, and what was in them");
        Check.That(profiler.Take() == null && profiler.Frames == 0, "it starts anew");
        for (int i = 0; i < FrameProfiler.MostFrames + 10; i++) profiler.Frame();
        Check.That(profiler.Frames == FrameProfiler.MostFrames + 10 && profiler.Take().FrameMs.Length == FrameProfiler.MostFrames, "a late report keeps a bounded number");
        profiler.Clear();
        Check.That(!pipeline.Profile && !sections.On, "what is taken off is switched off");
        profiler.Switch(false);
        string file = Path.Combine(Path.GetTempPath(), $"codex-profile-{Guid.NewGuid():N}.json");
        try
        {
            report.PauseMs = double.NaN;
            new ProfileRecording { Game = "x", Reports = { report } }.Save(file);
            var read = ProfileRecording.Load(file);
            Check.That(read.Game == "x" && read.Reports.Single().FrameMs.SequenceEqual(report.FrameMs), "a recording is read back");
            foreach (string wrong in new[] { "", "null", "{", "{\"Version\":99}" })
            {
                File.WriteAllText(file, wrong);
                bool refused = false;
                try { ProfileRecording.Load(file); } catch (InvalidDataException) { refused = true; }
                Check.That(refused, $"\"{wrong}\" is refused");
            }
        }
        finally { File.Delete(file); }
    }

    [Test]
    public static void DebugShapesRunOut()
    {
        var shapes = new DebugShapes { On = false };
        shapes.AddLine(default, N.Vector3.One, DebugColor.Red); shapes.AddText(default, "x", DebugColor.Red); shapes.AddBox(-N.Vector3.One, N.Vector3.One, DebugColor.Red); shapes.AddSphere(default, 1, DebugColor.Red);
        shapes.AddArrow(default, N.Vector3.One, DebugColor.Red); shapes.AddCross(default, 1, DebugColor.Red); shapes.AddAxes(default, N.Quaternion.Identity, 1); shapes.AddCircle(default, N.Vector3.One, 1, DebugColor.Red); shapes.AddCapsule(default, N.Vector3.One, 1, DebugColor.Red);
        Check.That(shapes.Lines.Length == 0 && shapes.Labels.Length == 0, "off, nothing is taken");
        shapes.On = true;
        N.Vector3 a = new(1, 2, 3), b = new(2, 5, 1);
        void All(string what, Func<N.Vector3, float> off) { Check.That(shapes.Lines.Length > 0, what); foreach (var l in shapes.Lines) { Check.Near(off(l.A), 0, 1e-3f, what); Check.Near(off(l.B), 0, 1e-3f, what); } shapes.Drawn(1); Check.That(shapes.Lines.Length == 0, "one drawn frame"); }
        shapes.AddSphere(a, 2, DebugColor.Red); All("a sphere's lines are on it", p => N.Vector3.Distance(p, a) - 2);
        shapes.AddCircle(a, b, 3, DebugColor.Red); All("a circle is square to its axis", p => MathF.Abs(N.Vector3.Distance(p, a) - 3) + MathF.Abs(N.Vector3.Dot(p - a, N.Vector3.Normalize(b))));
        static float Segment(N.Vector3 p, N.Vector3 a, N.Vector3 b) => N.Vector3.Distance(p, a + (b - a) * Math.Clamp(N.Vector3.Dot(p - a, b - a) / (b - a).LengthSquared(), 0, 1));
        shapes.AddCapsule(a, b, .5f, DebugColor.Red); All("a capsule's lines are on it", p => Segment(p, a, b) - .5f);
        shapes.AddCapsule(a, a, .5f, DebugColor.Red); All("one of no length is a ball", p => N.Vector3.Distance(p, a) - .5f);
        shapes.AddBox(a, a + new N.Vector3(1, 2, 3), DebugColor.Red);
        Check.That(shapes.Lines.Length == 12 && shapes.Lines.ToArray().Select(l => N.Vector3.Distance(l.A, l.B)).Order().SequenceEqual([1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3]), "a box has twelve edges");
        shapes.Drawn(0);
        shapes.AddArrow(a, a, DebugColor.Red); shapes.AddCircle(a, default, 1, DebugColor.Red); shapes.AddText(a, "", DebugColor.Red);
        Check.That(shapes.Lines.Length == 0 && shapes.Labels.Length == 0, "nothing for no length, no axis, no words");
        shapes.AddArrow(a, b, DebugColor.Red, 1); shapes.AddCross(a, 1, DebugColor.Blue, 3, true); shapes.AddAxes(a, N.Quaternion.Identity, 1, 2); shapes.AddText(a, "one", DebugColor.White, 1); shapes.AddText(a, "two", DebugColor.White, 3);
        Check.That(shapes.Lines.Length == 11, "an arrow's five, a cross's and the axes' three each");
        shapes.Drawn(1.5f);
        Check.That(shapes.Lines.Length == 6 && shapes.Lines[0].OnTop && shapes.Lines[0].Color == DebugColor.Blue && shapes.Lines[3].Color == DebugColor.Red && shapes.Labels.Length == 1 && shapes.Labels[0].Text == "two", "what has run out goes, the rest keeps its order");
        for (int i = 0; i < DebugShapes.MostLabels + 5; i++) shapes.AddText(a, "x", DebugColor.White, 9);
        Check.That(shapes.Labels.Length == DebugShapes.MostLabels && shapes.Dropped == 6, "too many are counted");
    }
}
