using CodexECS;
using CodexEngine.Rendering.Frame;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Diagnostics;

/// <summary>
/// What each pass of the frame takes on the GPU, for a <see cref="FrameProfiler"/>: every <see cref="FramePass"/> of the pipelines it
/// watches by itself, and whatever a game draws between <see cref="Begin(string)"/> and <see cref="End()"/>. Measured with timestamps that are
/// read a few frames later, so it does not hold the frame up as <see cref="GpuClock"/> does. A pass's time is what ran on the GPU from
/// its first to its last command; work the driver moves across passes is counted where it ran. Off it costs a test a pass.
/// <code>
/// var gpu = new GpuPassTimes(GraphicsDevice);
/// gpu.Watch(frameHost.Pipeline);                 // the passes of the Draw list
/// link.Profiler.Add(gpu);
/// gpu.Begin("hud"); hud.Draw(); gpu.End();       // what is drawn outside of it
/// </code>
/// </summary>
public sealed class GpuPassTimes : ProfileSource, IDisposable
{
    sealed class Pass
    {
        public string Name;
        public GpuTimer Timer;
        public double Sum;
        public int Read;
    }

    sealed class PassProbe(GpuPassTimes owner) : SystemProbe
    {
        public override void Begin(EcsSystem system) { if (system is FramePass) owner.Open(system, null); }
        public override void End(EcsSystem system) { if (system is FramePass) owner.End(); }
    }

    readonly GraphicsDevice device;
    readonly PassProbe probe;
    readonly Dictionary<object, Pass> passes = new();
    /// <summary>In the order they first came.</summary>
    readonly List<Pass> all = new();
    readonly List<Pass> open = new();
    readonly bool supported;

    /// <summary>A profiler has it on.</summary>
    public bool On { get; private set; }

    public GpuPassTimes(GraphicsDevice device) { this.device = device; probe = new PassProbe(this); supported = GpuTimer.IsSupported(device); }

    /// <summary>Times this pipeline's frame passes while it is profiled.</summary>
    public void Watch<TGroup>(EcsPipeline<TGroup> pipeline) where TGroup : struct, Enum => pipeline.Probe = probe;

    /// <summary>What is drawn from here to <see cref="End()"/>, by a name that stays the same object from frame to frame (a constant). May stand inside another.</summary>
    public void Begin(string name) { if (On) Open(name, name); }

    void Open(object key, string name)
    {
        if (!On || !supported) return;
        if (!passes.TryGetValue(key, out var pass))
        {
            passes[key] = pass = new Pass { Name = name ?? key.GetType().Name, Timer = new GpuTimer(device) };
            all.Add(pass);
        }
        open.Add(pass);
        pass.Timer.Begin();
    }

    public void End()
    {
        if (open.Count == 0) return;
        open[^1].Timer.End();
        open.RemoveAt(open.Count - 1);
    }

    public override void Switch(bool on)
    {
        On = on;
        foreach (var pass in all)
        {
            // (what is still on its way is of the time before)
            while (pass.Timer.TryRead(out _)) { }
            (pass.Sum, pass.Read) = (0, 0);
        }
    }

    public override void Frame()
    {
        foreach (var pass in all) while (pass.Timer.TryRead(out double ms)) { pass.Sum += ms; pass.Read++; }
    }

    public override void Report(ProfileReport to, int frames)
    {
        foreach (var pass in all)
        {
            // (by the frames that went by, not by what was read: a pass that runs every other frame costs half)
            if (pass.Read > 0) to.Spans.Add(new ProfiledSpan { Of = "GPU", Name = pass.Name, Ms = pass.Sum / frames });
            (pass.Sum, pass.Read) = (0, 0);
        }
    }

    public void Dispose() { foreach (var pass in all) pass.Timer.Dispose(); all.Clear(); passes.Clear(); open.Clear(); }
}
