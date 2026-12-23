using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodexECS;

namespace CodexEngine.Diagnostics;

/// <summary>A pipeline's groups as measured over a report's frames.</summary>
public sealed class ProfiledPipeline
{
    public string Name { get; set; }
    public List<GroupMeasure> Groups { get; set; } = new();
}

/// <summary>A named stretch of time or a pass: milliseconds a frame.</summary>
public sealed class ProfiledSpan
{
    /// <summary>What it belongs to: a clock's name, "GPU".</summary>
    public string Of { get; set; }
    public string Name { get; set; }
    public double Ms { get; set; }
}

/// <summary>What some frames in a row took. Averages are per frame, or per tick inside <see cref="Pipelines"/>.</summary>
public sealed class ProfileReport
{
    /// <summary>The number of its last frame since the profiler was switched on.</summary>
    public long Frame { get; set; }
    /// <summary>Each frame's length (ms) and what was allocated in it by the measuring thread (bytes), the oldest first; at most <see cref="FrameProfiler.MostFrames"/>.</summary>
    public float[] FrameMs { get; set; } = [];
    public float[] FrameBytes { get; set; } = [];
    /// <summary>Bytes a frame allocated by all threads together.</summary>
    public double AllBytes { get; set; }
    /// <summary>Collections of each generation in these frames, and how long they held the program up (ms, all of them).</summary>
    public int[] Collections { get; set; } = [0, 0, 0];
    public double PauseMs { get; set; }
    /// <summary>The managed heap and the whole program's memory (bytes), as the report was made.</summary>
    public long Heap { get; set; }
    public long Memory { get; set; }
    public List<ProfiledPipeline> Pipelines { get; set; } = new();
    /// <summary>Clocks' sections and the GPU's passes, in the order they run.</summary>
    public List<ProfiledSpan> Spans { get; set; } = new();
}

/// <summary>Something that measures while a <see cref="FrameProfiler"/> is on: a pipeline, a clock, the GPU's passes.</summary>
public abstract class ProfileSource
{
    /// <summary>The profiler is switched on or off. Off, it costs nothing.</summary>
    public abstract void Switch(bool on);
    /// <summary>A frame has ended. Allocates nothing.</summary>
    public virtual void Frame() { }
    /// <summary>Adds what the frames since the last report took, and starts anew.</summary>
    /// <param name="frames">How many there were, at least 1.</param>
    public abstract void Report(ProfileReport to, int frames);
}

/// <summary>
/// What a game's frames take: its pipelines' systems with their waits, stages and allocations, its clocks, the GPU's passes, garbage
/// collections and memory, gathered into a <see cref="ProfileReport"/> as often as one is asked for. The game says what there is
/// (<see cref="Add(ProfileSource)"/>) and calls <see cref="Frame"/> once a frame, or leaves that to the editor's link. Off it costs one
/// test a frame; on, frames allocate nothing and reports do. It resets the profiles of the pipelines given: not to be on together with
/// an <see cref="UpdateClock"/>.
/// </summary>
public sealed class FrameProfiler
{
    public const int MostFrames = 600;

    readonly List<ProfileSource> sources = new();
    readonly float[] ms = new float[MostFrames], bytes = new float[MostFrames];
    int taken, frames;
    long number, began, allocated, allocatedAll, outside;
    readonly int[] collections = new int[3];
    TimeSpan paused;
    bool running;

    public bool On { get; private set; }
    /// <summary>Frames measured since the last report.</summary>
    public int Frames => frames;

    public void Add(ProfileSource source) { sources.Add(source); if (On) source.Switch(true); }
    /// <summary>A pipeline: what its systems take and allocate.</summary>
    public void Add<TGroup>(string name, EcsPipeline<TGroup> pipeline) where TGroup : struct, Enum => Add(new PipelineSource<TGroup>(name, pipeline));
    /// <summary>A clock the game starts and laps each frame.</summary>
    public void Add(string name, SectionClock clock) => Add(new ClockSource(name, clock));
    public void Remove(ProfileSource source) { if (sources.Remove(source) && On) source.Switch(false); }
    /// <summary>What it measures is taken off: a game that makes its pipelines anew adds them again.</summary>
    public void Clear() { foreach (var source in sources) if (On) source.Switch(false); sources.Clear(); }

    public void Switch(bool on)
    {
        if (on == On) return;
        On = on;
        foreach (var source in sources) source.Switch(on);
        if (!on) return;
        number = 0;
        running = false;
        Restart();
    }

    void Restart()
    {
        taken = frames = 0;
        outside = 0;
        for (int i = 0; i < 3; i++) collections[i] = GC.CollectionCount(i);
        paused = GC.GetTotalPauseDuration();
        allocatedAll = GC.GetTotalAllocatedBytes();
    }

    /// <summary>Once a frame, always at the same point between ticks, on the thread that ticks (and draws).</summary>
    public void Frame() { if (On) { End(); Begin(); } }

    /// <summary>The two halves of <see cref="Frame"/>, for who works between them and is not to be counted in what the frame allocates.</summary>
    public void End()
    {
        if (!On || !running) return;
        long now = Stopwatch.GetTimestamp();
        // (more frames than are kept, a report is late: the newest stay out of the graph and in the averages)
        if (taken < MostFrames)
        {
            ms[taken] = (float)Stopwatch.GetElapsedTime(began, now).TotalMilliseconds;
            bytes[taken] = GC.GetAllocatedBytesForCurrentThread() - allocated;
            taken++;
        }
        frames++;
        number++;
        foreach (var source in sources) source.Frame();
        began = now;
        allocated = GC.GetAllocatedBytesForCurrentThread();
    }

    public void Begin()
    {
        if (!On) return;
        long now = GC.GetAllocatedBytesForCurrentThread();
        if (running) outside += now - allocated; else began = Stopwatch.GetTimestamp();
        allocated = now;
        running = true;
    }

    /// <summary>What was measured since the last one; null when no frame was.</summary>
    public ProfileReport Take()
    {
        if (!On || frames == 0) return null;
        var report = new ProfileReport
        {
            Frame = number, FrameMs = ms[..taken], FrameBytes = bytes[..taken], AllBytes = Math.Max(0, (double)(GC.GetTotalAllocatedBytes() - allocatedAll - outside) / frames),
            PauseMs = (GC.GetTotalPauseDuration() - paused).TotalMilliseconds, Heap = GC.GetTotalMemory(false), Memory = Environment.WorkingSet,
        };
        for (int i = 0; i < 3; i++) report.Collections[i] = GC.CollectionCount(i) - collections[i];
        foreach (var source in sources) source.Report(report, frames);
        Restart();
        return report;
    }

    sealed class PipelineSource<TGroup>(string name, EcsPipeline<TGroup> pipeline) : ProfileSource where TGroup : struct, Enum
    {
        public override void Switch(bool on) { pipeline.ResetProfile(); pipeline.Profile = on; }
        public override void Report(ProfileReport to, int frames)
        {
            to.Pipelines.Add(new ProfiledPipeline { Name = name, Groups = pipeline.Measure() });
            pipeline.ResetProfile();
        }
    }

    sealed class ClockSource(string name, SectionClock clock) : ProfileSource
    {
        readonly double[] sums = new double[clock.Names.Length];
        bool was;
        public override void Switch(bool on) { if (on) was = clock.On; clock.On = on || was; Array.Clear(sums); }
        public override void Frame() { for (int i = 0; i < sums.Length; i++) sums[i] += clock.Ms[i]; }
        public override void Report(ProfileReport to, int frames)
        {
            for (int i = 0; i < sums.Length; i++) to.Spans.Add(new ProfiledSpan { Of = name, Name = clock.Names[i], Ms = sums[i] / frames });
            Array.Clear(sums);
        }
    }
}

/// <summary>Reports in a row as a file: what the editor's profiler saves and opens again, and a game can write by itself.</summary>
public sealed class ProfileRecording
{
    public const int Current = 1;
    /// <summary>With NaN and infinity as words, which plain JSON does not have.</summary>
    public static readonly JsonSerializerOptions Format = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, Converters = { new JsonStringEnumConverter() } };

    public int Version { get; set; } = Current;
    public string Game { get; set; }
    public List<ProfileReport> Reports { get; set; } = new();

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        using var file = File.Create(path);
        JsonSerializer.Serialize(file, this, Format);
    }

    public static ProfileRecording Load(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var read = JsonSerializer.Deserialize<ProfileRecording>(file, Format) ?? throw new InvalidDataException($"{path} is empty");
            if (read.Version != Current) throw new InvalidDataException($"{path} is a recording of version {read.Version}, this reads {Current}");
            read.Reports ??= new();
            read.Reports.RemoveAll(r => r == null);
            foreach (var report in read.Reports) Check(report);
            return read;
        }
        catch (JsonException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    /// <summary>A report from outside: what it leaves out is empty, not null.</summary>
    public static ProfileReport Check(ProfileReport report)
    {
        report.FrameMs ??= []; report.FrameBytes ??= []; report.Pipelines ??= new(); report.Spans ??= new();
        if (report.Collections is not { Length: 3 }) report.Collections = [0, 0, 0];
        report.Spans.RemoveAll(s => s == null);
        report.Pipelines.RemoveAll(p => p == null);
        foreach (var pipeline in report.Pipelines)
        {
            (pipeline.Groups ??= new()).RemoveAll(g => g == null);
            foreach (var group in pipeline.Groups) (group.Systems ??= new()).RemoveAll(s => s == null);
        }
        return report;
    }
}
