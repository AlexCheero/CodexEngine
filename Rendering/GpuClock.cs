using System.Diagnostics;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Diagnostics;

/// <summary>
/// A frame's GPU time over a run of frames. The GPU is waited for before the draw (so it starts the frame idle) and after it;
/// that last wait is the frame's GPU work (a 1x1 texture read back, which flushes the device and waits). After the warm frames
/// it measures the given ones, prints the medians of the draw's CPU time, of each of its sections and of the GPU's time, and is
/// <see cref="Done"/>. This serialises the frame, so the run's frame rate is not the game's. Allocates nothing a frame once its
/// arrays are made.
/// </summary>
public sealed class GpuClock : IDisposable
{
    readonly SectionClock clock;

    /// <param name="draw">The draw's sections, which the game laps; turned on here.</param>
    public GpuClock(SectionClock draw, int warm = 600, int count = 600)
    {
        clock = draw; draw.On = true;
        this.warm = warm; cpu = new double[count]; gpu = new double[count];
        sections = new double[draw.Names.Length][];
        for (int i = 0; i < sections.Length; i++) sections[i] = new double[count];
    }

    readonly int warm;
    int frame, taken;
    readonly double[] cpu, gpu;
    readonly double[][] sections;
    Texture2D fence;
    readonly Microsoft.Xna.Framework.Color[] texel = new Microsoft.Xna.Framework.Color[1];
    public bool Done { get; private set; }

    void Wait(GraphicsDevice device)
    {
        fence ??= new Texture2D(device, 1, 1);
        // (reading a texture back flushes the device and waits for it)
        fence.GetData(texel);
    }

    /// <summary>Before the draw: lets the GPU finish what came before.</summary>
    public void Before(GraphicsDevice device) => Wait(device);

    /// <summary>After the draw (its CPU time given): waits for the GPU and counts the wait.</summary>
    public void After(double drawMs, GraphicsDevice device)
    {
        long start = Stopwatch.GetTimestamp();
        Wait(device);
        double gpuMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (++frame <= warm || Done) return;
        cpu[taken] = drawMs; gpu[taken] = gpuMs;
        for (int i = 0; i < sections.Length; i++) sections[i][taken] = clock.Ms[i];
        if (++taken < gpu.Length) return;
        Array.Sort(cpu); Array.Sort(gpu);
        int n = gpu.Length;
        Console.WriteLine($"GPUTIME {n} frames after {warm}: gpu median {gpu[n / 2]:F2} ms (p10 {gpu[n / 10]:F2}, p90 {gpu[n * 9 / 10]:F2}), draw cpu median {cpu[n / 2]:F2} ms");
        for (int i = 0; i < sections.Length; i++)
        {
            Array.Sort(sections[i]);
            Console.WriteLine($"GPUTIME   cpu {clock.Names[i],-28} median {sections[i][n / 2]:F2} ms (p90 {sections[i][n * 9 / 10]:F2})");
        }
        Done = true;
    }

    public void Dispose() => fence?.Dispose();
}
