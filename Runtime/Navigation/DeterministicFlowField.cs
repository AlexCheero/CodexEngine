using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using CodexECS;

namespace CodexEngine.Navigation;

/// <summary>
/// What a <see cref="DeterministicFlowField"/> computes, decided by its caller (a flee field, a gathering, a route to
/// exits): how many passes, the order of the chunks in each, where each pass starts and what it costs to walk near
/// things, which way its directions point, and what the caller keeps of each chunk between passes. The field does the
/// rest: the snapshot, the order's levels, the jobs, the integration and the sampling.
/// <para>
/// <see cref="Seed"/> and <see cref="ChunkDone"/> run on worker threads, several at once for chunks of one level: they
/// may read what the plan set before the pass and write only what belongs to their own chunk's slot. The other members
/// run on the thread driving the field. Each is called once per chunk or per pass, never per cell, so an interface
/// call costs nothing worth counting. The field is a pure function of the plan's answers and the snapshot.
/// </para>
/// </summary>
public interface IFlowPlan
{
    /// <summary>Passes at most (one or more); <see cref="PassDone"/> may end the field earlier.</summary>
    int Passes { get; }

    /// <summary>Before the first pass: the snapshot's chunks, slots 0 to <paramref name="chunks"/> - 1.</summary>
    void Begin(int chunks);

    /// <summary>A chunk's place in <paramref name="pass"/>'s order: lower first, by <c>Major</c> then <c>Minor</c>; ties by
    /// the chunk's coordinates. Called for every chunk before the pass (after the previous pass's <see cref="PassDone"/>).</summary>
    (int Major, float Minor) Order(int pass, int chunkX, int chunkZ);

    /// <summary>The pass's directions point uphill on its walking cost (away from its seeds) rather than downhill.</summary>
    bool Ascend(int pass);

    /// <summary>Where the pass finds no way (cut off from its seeds), the chunk keeps the previous pass's direction rather
    /// than none. Not asked of the first pass.</summary>
    bool KeepEarlier(int pass);

    /// <summary>
    /// Fills a chunk's working window for the pass: a price on every cell (<see cref="FlowWindow.Penalty"/>), and the
    /// seeds, cells set to 0 (or another start cost) in <see cref="FlowWindow.Distance"/>, which comes holding the costs
    /// of the neighbours done before this chunk and <see cref="FlowIntegrator.Unreached"/> elsewhere.
    /// </summary>
    void Seed(int pass, in FlowWindow window);

    /// <summary>The chunk's walking costs of the pass (its own cells, row by row; <see cref="FlowIntegrator.Unreached"/>
    /// where it found no way), for what the plan keeps per chunk.</summary>
    void ChunkDone(int pass, int slot, int chunkX, int chunkZ, ReadOnlySpan<int> distance);

    /// <summary>After every chunk of the pass, with the slots in the pass's order: true runs the next pass.</summary>
    bool PassDone(int pass, ReadOnlySpan<int> order);
}

/// <summary>
/// A chunk's working window: its cells and a ring of its neighbours' (<see cref="Size"/> by <see cref="Size"/>, the
/// chunk's size plus two), row by row, from global cell (<see cref="CellX"/>, <see cref="CellZ"/>).
/// </summary>
public readonly ref struct FlowWindow
{
    public readonly int CellX, CellZ, Size;
    public readonly int ChunkX, ChunkZ, ChunkSize;
    /// <summary>The walk costs (0 blocked); read only.</summary>
    public readonly ReadOnlySpan<byte> Cost;
    public readonly Span<int> Distance, Penalty;

    internal FlowWindow(int chunkX, int chunkZ, int chunkSize, ReadOnlySpan<byte> cost, Span<int> distance, Span<int> penalty)
    {
        ChunkX = chunkX; ChunkZ = chunkZ; ChunkSize = chunkSize;
        CellX = chunkX * chunkSize - 1; CellZ = chunkZ * chunkSize - 1; Size = chunkSize + 2;
        Cost = cost; Distance = distance; Penalty = penalty;
    }
}

/// <summary>
/// A flow field computed in passes over the streamed chunks within a range of a centre, deterministic: the result is a
/// pure function of the plan's answers and the chunks taken at the start, the same on any number of threads, and nothing
/// of it is visible until <see cref="Take"/> at a tick the caller picks (a rollback that starts it again gets the same field).
/// <para>
/// Each pass integrates the chunks in the plan's order, each seeded from the borders of its neighbours before it in that
/// order. Run level by level (a chunk's level is one past the highest of its neighbours before it, so a level's chunks
/// never border each other and each reads exactly what the order alone would give it), the chunks of a level in
/// parallel on a <see cref="JobScheduler"/>. The plan's rules: <see cref="IFlowPlan"/>.
/// </para>
/// <para>
/// After the pool of chunk buffers has grown to the most chunks in range, a start, the job, the spread steps and the
/// sampling allocate nothing. Start, take up, advance and stop from one thread (an ordered system), not while anything
/// samples; sampling is safe on any number of threads at once.
/// </para>
/// </summary>
public sealed class DeterministicFlowField : IDisposable
{
    // One chunk of the snapshot and what the passes made of it. Reused from field to field (a pool, not per chunk key).
    sealed class Slot
    {
        public FlowChunk Chunk;
        public int Index;
        // Each pass's walking costs, and the directions of the last pass that ran.
        public int[][] Distance = [];
        public byte[] Code;
        // The chunk and its eight neighbours in the snapshot (row by row from -1,-1; null where none), for the gather.
        public readonly Slot[] Near = new Slot[9];
        // The place in the current pass's order (its key and index) and the dependency level the place gives.
        public int Major, Order, Level;
        public float Minor;
    }

    /// <summary>Entries each bucket of a scratch's queue holds from the start (a chunk's fronts stay well under it).</summary>
    const int QueueReserve = 1024;

    // A worker's padded working grid and queue; one per chunk a level can hold at once.
    sealed class Scratch
    {
        public byte[] Cost, Directions;
        public int[] Distance, Penalty;
        public readonly FlowQueue Queue = new();
    }

    readonly ChunkedFlowGrid grid;
    readonly Action runJob;
    readonly Action<int, int> levelBody;
    readonly Comparison<Slot> byKey;
    readonly List<Slot> snapshot = new(16), pool = new(16), order = new(16), levelOrder = new(16);
    readonly List<Scratch> scratches = new(16);
    readonly List<int> levelStarts = new(16);
    int[] orderSlots = [];
    Slot[] dense = [];
    int denseX, denseZ, denseWidth;
    IFlowPlan plan;
    bool taken, running;
    volatile bool abandon;
    JobHandle job;
    JobScheduler jobs;
    // The level the workers are on (written by the driver before each level's range job).
    int levelOffset, levelPass;
    // The spread mode (no helper thread): pass -1 not begun, then each pass's chunks a share at a time, done when Passes.
    bool stepping;
    int stepPass, stepAt;
    double stepMilliseconds;

    public DeterministicFlowField(ChunkedFlowGrid grid)
    {
        this.grid = grid;
        runJob = Run;
        levelBody = RunLevel;
        byKey = ByKey;
    }

    public ChunkedFlowGrid Grid => grid;
    /// <summary>Started (and not stopped): pending or taken up.</summary>
    public bool Active { get; private set; }
    /// <summary>Taken up: <see cref="Sample"/> reads it.</summary>
    public bool Taken => Active && taken;
    /// <summary>Started and not taken up yet.</summary>
    public bool Pending => Active && !taken;
    /// <summary>The centre, reach in metres and the caller's key (its start tick, say), as given to the start.</summary>
    public Vector3 Center { get; private set; }
    public float Range { get; private set; }
    public int Stamp { get; private set; }
    /// <summary>Chunks in the snapshot, and the dependency levels of the passes that ran (each level's chunks in parallel).</summary>
    public int ChunksTotal { get; private set; }
    public int Levels { get; private set; }
    /// <summary>Milliseconds spent on the first pass and on all of them (spread: the sum of the shares).</summary>
    public double FirstPassMilliseconds { get; private set; }
    public double TotalMilliseconds { get; private set; }

    /// <summary>
    /// Starts a field of <paramref name="plan"/> over a snapshot, taken now, of the streamed chunks that come within
    /// <paramref name="range"/> metres of <paramref name="center"/>. A field still being computed is abandoned (and waited
    /// for) first. On <paramref name="jobs"/> it runs as a job, each level's chunks in parallel; with no jobs it is computed
    /// here, at once; with <paramref name="spread"/> and no helper thread (no jobs, or one thread) nothing is computed here:
    /// <see cref="Advance"/>, called once a tick until the take-up, computes it a share at a time, and <see cref="Take"/>
    /// finishes what is left. <paramref name="stamp"/> is kept as <see cref="Stamp"/>.
    /// </summary>
    public void Start(JobScheduler jobs, IFlowPlan plan, Vector3 center, float range, int stamp = 0, bool spread = false)
    {
        Stop();
        this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
        this.jobs = jobs;
        Active = true; taken = false;
        Center = center; Range = range; Stamp = stamp;
        FirstPassMilliseconds = 0; TotalMilliseconds = 0; Levels = 0;
        int n = grid.ChunkSize, passes = Math.Max(1, plan.Passes);
        var (cellX, cellZ) = grid.Cell(center);
        var (cx, cz) = grid.ChunkOf(cellX, cellZ);
        float chunkMetres = n * grid.CellSize;
        int reach = (int)Math.Clamp(MathF.Ceiling(range / chunkMetres), 0, 64);
        denseX = cx - reach; denseZ = cz - reach; denseWidth = 2 * reach + 1;
        if (dense.Length < denseWidth * denseWidth) dense = new Slot[denseWidth * denseWidth];
        else Array.Clear(dense);
        snapshot.Clear();
        for (int z = denseZ; z < denseZ + denseWidth; z++)
            for (int x = denseX; x < denseX + denseWidth; x++)
            {
                if (!grid.TryGet(x, z, out var chunk)) continue;
                // The nearest point of the chunk's square to the centre.
                float x0 = grid.Origin.X + x * chunkMetres, z0 = grid.Origin.Y + z * chunkMetres;
                float ox = MathF.Max(0, MathF.Max(x0 - center.X, center.X - (x0 + chunkMetres)));
                float oz = MathF.Max(0, MathF.Max(z0 - center.Z, center.Z - (z0 + chunkMetres)));
                if (ox * ox + oz * oz > range * range) continue;
                if (snapshot.Count == pool.Count) pool.Add(new Slot());
                var s = pool[snapshot.Count];
                s.Chunk = chunk;
                s.Index = snapshot.Count;
                if (s.Code == null || s.Code.Length != n * n) { s.Code = new byte[n * n]; s.Distance = []; }
                if (s.Distance.Length != passes)
                {
                    var kept = s.Distance;
                    s.Distance = new int[passes][];
                    for (int p = 0; p < passes; p++) s.Distance[p] = p < kept.Length ? kept[p] : new int[n * n];
                }
                dense[(z - denseZ) * denseWidth + x - denseX] = s;
                snapshot.Add(s);
            }
        foreach (var s in snapshot)
            for (int k = 0; k < 9; k++) s.Near[k] = SlotOf(s.Chunk.X + k % 3 - 1, s.Chunk.Z + k / 3 - 1);
        ChunksTotal = snapshot.Count;
        if (orderSlots.Length < snapshot.Count) orderSlots = new int[Math.Max(16, snapshot.Count)];
        int padded = (n + 2) * (n + 2);
        while (scratches.Count < Math.Max(1, snapshot.Count))
        {
            var scratch = new Scratch { Cost = new byte[padded], Directions = new byte[padded], Distance = new int[padded], Penalty = new int[padded] };
            // (its queue's buckets sized with it, for a chunk's busiest fronts: a later field elsewhere grows nothing)
            scratch.Queue.Reserve(QueueReserve);
            scratches.Add(scratch);
        }
        plan.Begin(snapshot.Count);
        abandon = false;
        if (spread && (jobs == null || jobs.ThreadCount == 1)) { stepping = true; stepPass = -1; stepAt = 0; stepMilliseconds = 0; return; }
        if (jobs == null) { Run(); return; }
        running = true;
        job = jobs.Schedule(runJob);
    }

    /// <summary>Takes up the field if it is done (true), else leaves it pending (false); true also when taken up before.</summary>
    public bool TryTake()
    {
        if (!Active) return false;
        if (!taken && (stepping || running && !job.IsCompleted)) return false;
        Take();
        return true;
    }

    /// <summary>Takes up the field, waiting for its job (helping with it) or finishing its spread share; from then on
    /// <see cref="Sample"/> reads it. Rethrows the job's failure.</summary>
    public void Take()
    {
        if (!Active || taken) return;
        if (running) { running = false; job.Complete(); }
        if (stepping) Step(int.MaxValue);
        taken = true;
    }

    /// <summary>
    /// Computes a share of a spread field: the chunks left divided over <paramref name="callsLeft"/> calls, this one
    /// included (all of them at 1 or less), in the order the levels give on one thread, so the field is the same. Does
    /// nothing for a field that is not spread.
    /// </summary>
    public void Advance(int callsLeft)
    {
        if (!stepping || taken) return;
        int passes = Math.Max(1, plan.Passes);
        int left = stepPass < 0 ? passes * snapshot.Count : levelOrder.Count - stepAt + (passes - 1 - stepPass) * snapshot.Count;
        Step(callsLeft <= 1 ? int.MaxValue : Math.Max(1, (left + callsLeft - 1) / callsLeft));
    }

    /// <summary>Stops the field: nothing is sampled until the next start.</summary>
    public void Stop()
    {
        stepping = false;
        if (running)
        {
            abandon = true;
            running = false;
            try { job.Complete(); }
            finally { abandon = false; }
        }
        Active = false;
        taken = false;
    }

    /// <summary>Direction at a point (unit X,Z), or zero before the take-up and outside the field's chunks. Allocates nothing.</summary>
    public Vector2 Sample(Vector3 p) => taken ? grid.Blend(p, new TakenCodes(this)) : Vector2.Zero;

    /// <summary>The field covers the point's chunk and is taken up.</summary>
    public bool Ready(Vector3 p)
    {
        var (cx, cz) = grid.Cell(p);
        var (x, z) = grid.ChunkOf(cx, cz);
        return taken && SlotOf(x, z) != null;
    }

    public void Dispose() { try { Stop(); } catch { } }

    Slot SlotOf(int x, int z)
    {
        int ix = x - denseX, iz = z - denseZ;
        if ((uint)ix >= (uint)denseWidth || (uint)iz >= (uint)denseWidth) return null;
        return dense[iz * denseWidth + ix];
    }

    readonly struct TakenCodes : ICellCodes
    {
        readonly DeterministicFlowField field;
        public TakenCodes(DeterministicFlowField field) => this.field = field;
        public byte Code(int cx, int cz)
        {
            var grid = field.grid;
            var (x, z) = grid.ChunkOf(cx, cz);
            var s = field.SlotOf(x, z);
            if (s == null) return FlowDirections.None;
            int n = grid.ChunkSize;
            return s.Code[(cz - z * n) * n + cx - x * n];
        }
    }

    static int ByKey(Slot a, Slot b) => a.Major != b.Major ? a.Major.CompareTo(b.Major)
        : a.Minor != b.Minor ? a.Minor.CompareTo(b.Minor)
        : a.Chunk.X != b.Chunk.X ? a.Chunk.X.CompareTo(b.Chunk.X) : a.Chunk.Z.CompareTo(b.Chunk.Z);

    // ---------------------------------------------------------------- the driver (one call; the levels fan out)

    void Run()
    {
        long start = Stopwatch.GetTimestamp();
        int passes = Math.Max(1, plan.Passes);
        for (int pass = 0; pass < passes; pass++)
        {
            BeginPass(pass);
            if (!RunPass(pass)) return;
            bool next = EndPass(pass);
            if (pass == 0) FirstPassMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (!next) break;
        }
        TotalMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    // Runs up to budget chunks of a spread field, one at a time in level order (the order RunPass gives on one thread).
    void Step(int budget)
    {
        long start = Stopwatch.GetTimestamp();
        int passes = Math.Max(1, plan.Passes);
        while (stepPass < passes)
        {
            if (stepPass < 0) { stepPass = 0; stepAt = 0; BeginPass(0); continue; }
            if (stepAt == levelOrder.Count)
            {
                bool next = EndPass(stepPass);
                if (stepPass == 0) FirstPassMilliseconds = stepMilliseconds + Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                stepPass = next ? stepPass + 1 : passes;
                stepAt = 0;
                if (stepPass < passes) BeginPass(stepPass);
                continue;
            }
            if (budget-- <= 0) break;
            RunChunk(levelOrder[stepAt++], scratches[0], stepPass);
        }
        stepMilliseconds += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (stepPass >= passes) { stepping = false; TotalMilliseconds = stepMilliseconds; }
    }

    // The pass's order (the plan's keys) and levels: a chunk's level is one more than the highest of its neighbours before
    // it in the order. levelOrder holds the chunks level by level, each level in the pass's order.
    void BeginPass(int pass)
    {
        order.Clear();
        foreach (var s in snapshot)
        {
            (s.Major, s.Minor) = plan.Order(pass, s.Chunk.X, s.Chunk.Z);
            order.Add(s);
        }
        order.Sort(byKey);
        for (int i = 0; i < order.Count; i++) order[i].Order = i;
        int levels = 0;
        foreach (var s in order)
        {
            int level = 0;
            for (int k = 0; k < 9; k++)
            {
                var o = s.Near[k];
                if (o == null || o == s || o.Order >= s.Order) continue;
                level = Math.Max(level, o.Level + 1);
            }
            s.Level = level;
            levels = Math.Max(levels, level + 1);
        }
        Levels += levels;
        levelStarts.Clear();
        levelOrder.Clear();
        for (int l = 0; l < levels; l++)
        {
            levelStarts.Add(levelOrder.Count);
            foreach (var s in order) if (s.Level == l) levelOrder.Add(s);
        }
        levelStarts.Add(levelOrder.Count);
    }

    bool EndPass(int pass)
    {
        for (int i = 0; i < order.Count; i++) orderSlots[i] = order[i].Index;
        return plan.PassDone(pass, orderSlots.AsSpan(0, order.Count));
    }

    // Runs the prepared pass level by level, a level's chunks in parallel. False when abandoned.
    bool RunPass(int pass)
    {
        int levels = levelStarts.Count - 1;
        for (int l = 0; l < levels; l++)
        {
            if (abandon) return false;
            int width = levelStarts[l + 1] - levelStarts[l];
            levelOffset = levelStarts[l];
            levelPass = pass;
            if (jobs == null || width == 1 || jobs.ThreadCount == 1) RunLevel(0, width);
            else jobs.ScheduleRange(width, 1, levelBody, default, width).Complete();
        }
        return true;
    }

    // A slice of the current level; the slice's first index names its scratch (slices of one level never share it).
    void RunLevel(int start, int end)
    {
        var scratch = scratches[start];
        for (int i = start; i < end; i++) RunChunk(levelOrder[levelOffset + i], scratch, levelPass);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void RunChunk(Slot s, Scratch w, int pass)
    {
        int n = grid.ChunkSize, padded = n + 2;
        Gather(s, w, pass);
        plan.Seed(pass, new FlowWindow(s.Chunk.X, s.Chunk.Z, n, w.Cost, w.Distance, w.Penalty));
        FlowIntegrator.Integrate(padded, padded, w.Cost, w.Distance, w.Penalty, w.Queue);
        var own = s.Distance[pass];
        for (int z = 0; z < n; z++) Array.Copy(w.Distance, (z + 1) * padded + 1, own, z * n, n);
        FlowIntegrator.Directions(padded, padded, w.Cost, w.Distance, w.Directions, ascend: plan.Ascend(pass));
        if (pass > 0 && plan.KeepEarlier(pass))
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                    if (w.Directions[(z + 1) * padded + x + 1] == FlowDirections.None) w.Directions[(z + 1) * padded + x + 1] = s.Code[z * n + x];
        for (int z = 0; z < n; z++) Array.Copy(w.Directions, (z + 1) * padded + 1, s.Code, z * n, n);
        plan.ChunkDone(pass, s.Index, s.Chunk.X, s.Chunk.Z, own);
    }

    // Fills a chunk's padded window: its costs and a ring of its neighbours', and the pass's costs on the ring of the
    // neighbours before it in the order (Unreached elsewhere). The plan adds its prices and seeds.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void Gather(Slot s, Scratch w, int pass)
    {
        int n = grid.ChunkSize, padded = n + 2;
        var cost = w.Cost; var dist = w.Distance;
        for (int pz = 0; pz < padded; pz++)
        {
            int oz = pz == 0 ? 0 : pz == padded - 1 ? 2 : 1, lz = pz == 0 ? n - 1 : pz == padded - 1 ? 0 : pz - 1;
            for (int px = 0; px < padded; px++)
            {
                int ox = px == 0 ? 0 : px == padded - 1 ? 2 : 1, lx = px == 0 ? n - 1 : px == padded - 1 ? 0 : px - 1;
                int i = pz * padded + px;
                var owner = s.Near[oz * 3 + ox];
                int local = lz * n + lx;
                cost[i] = owner != null ? owner.Chunk.Cost[local] : (byte)0;
                dist[i] = owner != null && owner != s && owner.Order < s.Order ? owner.Distance[pass][local] : FlowIntegrator.Unreached;
            }
        }
    }
}
