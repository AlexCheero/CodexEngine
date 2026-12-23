using System.Diagnostics;
using System.Globalization;
using System.Text;
using N = System.Numerics;

namespace CodexEngine.Diagnostics;

/// <summary>
/// The frame-pacing probe: in a windowed run it records, frame by frame, how long the frame really took, the time the simulation was fed, the ticks stepped, and how far the drawn
/// thing (what the camera follows) and the camera's eye moved; after its frames it prints a summary.
/// Motion on screen is smooth when every frame moves the scene by speed x the display's period and the camera keeps
/// its distance: the summary gives both errors, and the frames that ran long (with what ran in them).
/// </summary>
public sealed class PacingProbe
{
    public readonly record struct Frame(double Wall, double Fed, int Steps, float Alpha, N.Vector3 Drawn, N.Vector3 At, N.Vector3 Eye, N.Vector3 Forward, float Speed, double UpdateMs, double DrawMs, int Gen0, int Gen2, string Note);

    readonly List<Frame> log = new();
    readonly Stopwatch wall = Stopwatch.StartNew();
    readonly int frames, skip;
    readonly string file;
    double last = -1;
    public double DrawMs;
    /// <summary>What the frame did besides the usual (cells streamed in, a stall): set by the game, printed with long frames.</summary>
    public string Note;
    long mark, lap;
    /// <summary>The running probe, for the renderer's own parts (<see cref="Lap"/>); null when nothing is measured.</summary>
    public static PacingProbe Current;
    /// <summary>A part inside a timed part: named in the note if it took over 4 ms since the last lap (null: just restart).</summary>
    public void Lap(string name)
    {
        double ms = Stopwatch.GetElapsedTime(lap).TotalMilliseconds;
        if (name != null && ms > 4) Note += $"[{name} {ms:F1}] ";
        lap = Stopwatch.GetTimestamp();
    }
    /// <summary>Starts timing a part of the frame; <see cref="Part"/> adds it to the note if it ran long.</summary>
    public void Begin() => mark = Stopwatch.GetTimestamp();
    public void Part(string name, double overMs = 4)
    {
        double ms = Stopwatch.GetElapsedTime(mark).TotalMilliseconds;
        if (ms > overMs) Note += $"{name} {ms:F1} ms; ";
        mark = Stopwatch.GetTimestamp();
    }

    PacingProbe(int frames, string file, int skip) { this.frames = frames; this.file = file; this.skip = skip; }

    /// <summary>The probe a text asks for: "frames[,file.csv[,skip]]" (240 frames skipped unless told); null for none.</summary>
    public static PacingProbe Parse(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var parts = text.Split(',');
        if (!int.TryParse(parts[0], out int frames) || frames <= 0) return null;
        return Current = new PacingProbe(frames, parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null, parts.Length > 2 && int.TryParse(parts[2], out int s) ? s : 240);
    }

    /// <summary>One frame, after the camera is placed. Returns true when the run is over (the summary is printed).</summary>
    public bool Record(double fed, int steps, float alpha, N.Vector3 drawn, N.Vector3 at, N.Vector3 eye, N.Vector3 forward, float speed, double updateMs)
    {
        double now = wall.Elapsed.TotalSeconds;
        if (last >= 0)
            log.Add(new Frame(now - last, fed, steps, alpha, drawn, at, eye, forward, speed, updateMs, DrawMs, GC.CollectionCount(0), GC.CollectionCount(2), Note));
        Note = null;
        last = now;
        if (log.Count < frames + skip) return false;
        Console.WriteLine(Summary(log.Skip(skip).ToList(), out _));
        if (file != null) File.WriteAllText(file, Csv());
        return true;
    }

    /// <summary>Uneven: the frame-to-frame change of the travel in parts of a frame's travel; Follow: the drawn thing's jump against the eye, m.</summary>
    public readonly record struct Result(double Period, int LongFrames, double DrawnUneven, double DrawnUnevenMax, double EyeUneven, double EyeUnevenMax, double FollowRms, double FollowMax, double Speed);

    /// <summary>The summary of a run of frames; synthetic frame times do as well.</summary>
    public static string Summary(IReadOnlyList<Frame> f, out Result result)
    {
        var inv = CultureInfo.InvariantCulture;
        var times = f.Select(x => x.Wall).OrderBy(x => x).ToArray();
        double period = times[times.Length / 2];
        int longFrames = f.Count(x => x.Wall > period * 1.5);
        var text = new StringBuilder();
        text.AppendLine(string.Format(inv, "pacing: {0} frames, period {1:F2} ms ({2:F0} Hz), frame min {3:F2} p99 {4:F2} max {5:F2} ms, {6} long (> 1.5 periods)",
            f.Count, period * 1000, 1 / period, times[0] * 1000, times[(int)(times.Length * .99)] * 1000, times[^1] * 1000, longFrames));
        text.AppendLine("pacing: ticks per frame " + string.Join(", ", f.GroupBy(x => x.Steps).OrderBy(g => g.Key).Select(g => $"{g.Key}: {g.Count()}")));
        // Moving frames only. Smooth motion is every frame moving the scene as far as the one before it: so, frame to
        // frame, how much the drawn thing's travel and the eye's change (in parts of a frame's travel at that speed), and
        // how much the eye's offset from the drawn thing changes its own rate of change (what the car does on screen).
        double sum = 0, worst = 0, eyeSum = 0, eyeWorst = 0, follow = 0, followWorst = 0, speedSum = 0; int n = 0;
        for (int i = 2; i < f.Count; i++)
        {
            if (f[i].Speed < 5 || f[i - 1].Speed < 5 || f[i - 2].Speed < 5) continue;
            double ideal = f[i].Speed * period;
            double e = ((f[i].Drawn - f[i - 1].Drawn).Length() - (f[i - 1].Drawn - f[i - 2].Drawn).Length()) / ideal;
            double ee = ((f[i].Eye - f[i - 1].Eye).Length() - (f[i - 1].Eye - f[i - 2].Eye).Length()) / ideal;
            var off = f[i].Drawn - f[i].Eye; var off1 = f[i - 1].Drawn - f[i - 1].Eye; var off2 = f[i - 2].Drawn - f[i - 2].Eye;
            double d = (off - off1 - (off1 - off2)).Length();
            sum += e * e; worst = Math.Max(worst, Math.Abs(e)); eyeSum += ee * ee; eyeWorst = Math.Max(eyeWorst, Math.Abs(ee));
            follow += d * d; followWorst = Math.Max(followWorst, d); speedSum += f[i].Speed; n++;
        }
        result = default;
        if (n > 0)
        {
            result = new Result(period, longFrames, Math.Sqrt(sum / n), worst, Math.Sqrt(eyeSum / n), eyeWorst, Math.Sqrt(follow / n), followWorst, speedSum / n);
            text.AppendLine(string.Format(inv, "pacing: {0} moving frames at {1:F0} km/h mean: frame to frame the drawn travel changes by rms {2:F1} % max {3:F0} % of a frame's travel, the eye's by rms {4:F1} % max {5:F0} %",
                n, speedSum / n * 3.6, Math.Sqrt(sum / n) * 100, worst * 100, Math.Sqrt(eyeSum / n) * 100, eyeWorst * 100));
            text.AppendLine(string.Format(inv, "pacing: the drawn thing jumps against the eye by rms {0:F2} cm max {1:F1} cm a frame", Math.Sqrt(follow / n) * 100, followWorst * 100));
        }
        int shown = 0;
        for (int i = 1; i < f.Count && shown < 12; i++)
            if (f[i].Wall > period * 1.5)
            {
                text.AppendLine(string.Format(inv, "pacing: long frame {0}: {1:F1} ms (update {2:F1}, draw {3:F1}, {4} ticks, gen0 {5}, gen2 {6}) {7}",
                    i, f[i].Wall * 1000, f[i].UpdateMs, f[i].DrawMs, f[i].Steps, f[i].Gen0 - f[i - 1].Gen0, f[i].Gen2 - f[i - 1].Gen2, f[i].Note));
                shown++;
            }
        return text.ToString().TrimEnd();
    }

    string Csv()
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder("frame,wall_ms,fed_ms,ticks,alpha,speed,sim_step,drawn_step,eye_step,eye_to_drawn,update_ms,draw_ms,gen0,gen2,note\n");
        for (int i = 1; i < log.Count; i++)
        {
            var a = log[i - 1]; var b = log[i];
            text.AppendLine(string.Format(inv, "{0},{1:F3},{2:F3},{3},{4:F3},{5:F2},{14:F4},{6:F4},{7:F4},{8:F4},{9:F2},{10:F2},{11},{12},{13}",
                i, b.Wall * 1000, b.Fed * 1000, b.Steps, b.Alpha, b.Speed, (b.Drawn - a.Drawn).Length(), (b.Eye - a.Eye).Length(), (b.Drawn - b.Eye).Length(), b.UpdateMs, b.DrawMs, b.Gen0 - a.Gen0, b.Gen2 - a.Gen2, b.Note, (b.At - a.At).Length()));
        }
        return text.ToString();
    }
}
