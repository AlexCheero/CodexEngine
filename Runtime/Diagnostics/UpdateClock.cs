using System.Diagnostics;
using CodexECS;

namespace CodexEngine.Diagnostics;

/// <summary>
/// An update's CPU time over a run of frames: split into the game's sections, and the simulation's into its systems (the
/// pipeline's own profile), with the dearest single frames of a system. After the warm frames it measures the given ones, prints
/// the medians, and is <see cref="Done"/>. Each frame: <see cref="Start"/>, a <see cref="Lap"/> at each section's end,
/// <see cref="End{T}"/> with the simulation's pipeline, <see cref="Drawn"/> after the draw. Allocates nothing a frame once its
/// arrays are made.
/// </summary>
public sealed class UpdateClock
{
    readonly SectionClock clock;
    const int Shown = 30;
    /// <summary>One more line for the report, from the simulation's world (null: none).</summary>
    public Func<EcsWorld, string> More;

    /// <param name="names">The sections, in the order they run.</param>
    public UpdateClock(string[] names, int warm = 600, int count = 600)
    {
        clock = new SectionClock(names) { On = true };
        // (the profile begins at the end of a warm frame, so there is one at least)
        this.warm = Math.Max(1, warm); total = new double[count]; whole = new double[count]; outside = new double[count];
        sections = new double[names.Length][];
        for (int i = 0; i < names.Length; i++) sections[i] = new double[count];
    }

    readonly int warm;
    int frame, taken, collections;
    readonly double[] total, whole, outside;
    long lastStart, drawTicks;
    // (per system: its profile at the last frame's end, its dearest frame)
    long[] seen, worst;
    /// <summary>A system over this in one frame (ms) is a spike, listed by its frame.</summary>
    const double Spike = 2;
    readonly (int Frame, int System, double Ms)[] spikes = new (int, int, double)[40];
    int spiked;
    readonly double[][] sections;
    long start;
    public bool Done { get; private set; }

    public void Start()
    {
        start = Stopwatch.GetTimestamp();
        // (the frame before, now whole: what of it was neither the update nor the draw, the presenting and its waits)
        if (taken > 0 && !Done)
        {
            whole[taken - 1] = Stopwatch.GetElapsedTime(lastStart, start).TotalMilliseconds;
            outside[taken - 1] = whole[taken - 1] - total[taken - 1] - Stopwatch.GetElapsedTime(0, drawTicks).TotalMilliseconds;
        }
        lastStart = start;
        clock.Start();
    }

    /// <summary>After the draw: its time (Stopwatch ticks).</summary>
    public void Drawn(long ticks) => drawTicks = ticks;

    /// <summary>The time since the last lap goes to a section.</summary>
    public void Lap(int section) => clock.Lap(section);

    /// <summary>At the update's end, with the simulation's pipeline.</summary>
    public void End<T>(EcsPipeline<T> simulation) where T : struct, Enum
    {
        double all = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (Done) return;
        if (taken == total.Length) { simulation.Profile = false; Print(simulation); Done = true; return; }
        if (++frame == warm) { seen = new long[simulation.Registrations.Count()]; worst = new long[seen.Length]; simulation.ResetProfile(); simulation.Profile = true; collections = GC.CollectionCount(0); }
        if (frame <= warm) return;
        total[taken] = all;
        for (int i = 0; i < sections.Length; i++) sections[i][taken] = clock.Ms[i];
        int at = 0;
        foreach (var r in simulation.Registrations)
        {
            long now = r.ProfiledTicks + r.ProfiledSyncTicks;
            double spent = (now - seen[at]) * 1000.0 / Stopwatch.Frequency;
            if (spent > Spike) { if (spiked < spikes.Length) spikes[spiked] = (taken, at, spent); spiked++; }
            worst[at] = Math.Max(worst[at], now - seen[at]);
            seen[at++] = now;
        }
        taken++;
    }

    void Print<T>(EcsPipeline<T> simulation) where T : struct, Enum
    {
        int n = total.Length;
        Array.Sort(total);
        Console.WriteLine($"UPDATETIME {n} frames after {warm}: median {total[n / 2]:F2} ms (p10 {total[n / 10]:F2}, p90 {total[n * 9 / 10]:F2}, p99 {total[n * 99 / 100]:F2}, worst {total[n - 1]:F2}), {GC.CollectionCount(0) - collections} collections");
        for (int i = 0; i < sections.Length; i++)
        {
            Array.Sort(sections[i]);
            Console.WriteLine($"UPDATETIME   {clock.Names[i],-26} median {sections[i][n / 2]:F2} ms (p90 {sections[i][n * 9 / 10]:F2}, worst {sections[i][n - 1]:F2})");
        }
        Array.Sort(whole); Array.Sort(outside);
        Console.WriteLine($"UPDATETIME whole frame median {whole[n / 2]:F2} ms (p90 {whole[n * 9 / 10]:F2}, p99 {whole[n * 99 / 100]:F2}), of it outside the update and the draw {outside[n / 2]:F2} ms (p90 {outside[n * 9 / 10]:F2})");
        double scale = 1000.0 / Stopwatch.Frequency / n, own = 0, sync = 0;
        foreach (var r in simulation.Registrations) { own += r.ProfiledTicks * scale; sync += r.ProfiledSyncTicks * scale; }
        Console.WriteLine($"UPDATETIME systems, mean ms a frame: {own:F2} in {simulation.Registrations.Count()} systems, {sync:F2} in the waits before them, {simulation.ProfiledGroupSyncTicks * scale:F2} in the groups' last waits");
        foreach (var r in simulation.Registrations.OrderByDescending(r => r.ProfiledTicks + r.ProfiledSyncTicks).Take(Shown))
            Console.WriteLine($"UPDATETIME   {r.System.GetType().Name,-34} {r.ProfiledTicks * scale:F3} + wait {r.ProfiledSyncTicks * scale:F3} ({r.ProfiledRuns} runs)");
        Console.WriteLine("UPDATETIME dearest single frames of a system:");
        foreach (var (r, w) in simulation.Registrations.Zip(worst).OrderByDescending(x => x.Second).Take(10))
            Console.WriteLine($"UPDATETIME   {r.System.GetType().Name,-34} {w * 1000.0 / Stopwatch.Frequency:F2}");
        var systems = simulation.Registrations.ToArray();
        Console.WriteLine($"UPDATETIME {spiked} times a system took over {Spike} ms in a frame:");
        for (int i = 0; i < Math.Min(spiked, spikes.Length); i++)
            Console.WriteLine($"UPDATETIME   frame {spikes[i].Frame,4} {systems[spikes[i].System].System.GetType().Name,-34} {spikes[i].Ms:F2}");
        if (More?.Invoke(simulation.World) is { } line) Console.WriteLine("UPDATETIME " + line);
    }
}
