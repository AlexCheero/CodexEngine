using System.Diagnostics;

namespace CodexEngine.Diagnostics;

/// <summary>
/// A stretch of a frame's CPU time split into sections the game names, in the order they run: <see cref="Start"/> at its
/// beginning, then <see cref="Lap"/> at each section's end adds the time since the last lap to it. A section left out leaves its
/// time to the next lap's. Off it costs a test a lap; it allocates nothing.
/// </summary>
public sealed class SectionClock
{
    public readonly string[] Names;
    /// <summary>What each section took since <see cref="Start"/> (ms).</summary>
    public readonly double[] Ms;
    public bool On;
    long last;

    public SectionClock(params string[] names) { Names = names; Ms = new double[names.Length]; }

    public void Start()
    {
        if (!On) return;
        Array.Clear(Ms);
        last = Stopwatch.GetTimestamp();
    }

    public void Lap(int section)
    {
        if (!On) return;
        long now = Stopwatch.GetTimestamp();
        Ms[section] += Stopwatch.GetElapsedTime(last, now).TotalMilliseconds;
        last = now;
    }

    /// <summary>What a measurement is asked for with: "warm frames[,measured frames]" (600 each unless told); false for no text.</summary>
    public static bool ParseFrames(string text, out int warm, out int count)
    {
        warm = count = 600;
        if (string.IsNullOrEmpty(text)) return false;
        var parts = text.Split(',');
        if (int.TryParse(parts[0], out int w) && w > 1) warm = w;
        if (parts.Length > 1 && int.TryParse(parts[1], out int c) && c > 1) count = c;
        return true;
    }
}
