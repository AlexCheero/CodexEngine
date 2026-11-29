using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using CodexECS;

namespace CodexEngine.Navigation;

// The deterministic flee mode of DynamicFlowField: started by StartFlee(JobScheduler, ...), read only after Take.
public sealed partial class DynamicFlowField
{
    /// <summary>The default reach of a deterministic flee field: chunks wholly farther from the danger are left out.</summary>
    public const float DefaultFleeRange = 150;

    // One chunk of the snapshot and what the passes made of it. Reused from field to field (a pool, not per chunk key).
    sealed class FleeChunk
    {
        public FlowChunk Chunk;
        public int[] Away, Toward;
        public byte[] Code;
        // The chunk and its eight neighbours in the snapshot (row by row from -1,-1; null where none), for the gather.
        public readonly FleeChunk[] Near = new FleeChunk[9];
        // Places in the two passes' orders, and the dependency level the place gives.
        public int Order1, Order2, Level;
        public float Distance, RefugeNear;
        public int RefugeDistance;
        // The farthest reachable cell of pass one in each of the eight sectors round the danger.
        public readonly int[] BestValue = new int[Sectors], BestX = new int[Sectors], BestZ = new int[Sectors];
        public int Farthest;
    }

    // A worker's padded working grid and queue; one per chunk a level can hold at once.
    sealed class FleeScratch
    {
        public byte[] Cost, Directions;
        public int[] Distance, Penalty;
        public readonly FlowQueue Queue = new();
    }

    const int Sectors = 8;

    readonly Action runJob;
    readonly Action<int, int> levelBody;
    readonly Comparison<FleeChunk> byDanger, byRefuge;
    readonly List<FleeChunk> snapshot = new(16), pool = new(16), order1 = new(16), order2 = new(16), levelOrder = new(16);
    readonly List<FleeScratch> scratches = new(16);
    readonly List<int> levelStarts = new(16);
    FleeChunk[] dense = [];
    int denseX, denseZ, denseWidth;
    bool deterministic, taken, running;
    volatile bool abandon;
    JobHandle job;
    JobScheduler fleeJobs;
    // The job's inputs, written before it is scheduled.
    float fleeRadius;
    int dangerX, dangerZ;
    // The level the workers are on (written by the driver before each level's range job).
    int levelOffset;
    bool levelSecond;
    // The result, written by the job and read after the take-up.
    readonly (int X, int Z)[] refugeCells = new (int, int)[Sectors];
    readonly (int X, int Z)[] refugeChunks = new (int, int)[Sectors];
    int refugeCount;
    Vector3[] refugeRead;

    /// <summary>The caller's key of the deterministic field (its start tick, say), as given to the start.</summary>
    public int Stamp { get; private set; }
    /// <summary>The deterministic field's reach in metres and the danger's priced radius, as given to the start.</summary>
    public float Range { get; private set; }
    public float DangerRadius { get; private set; }
    /// <summary>Started in the deterministic mode and taken up: <see cref="Sample"/> reads it.</summary>
    public bool Taken => deterministic && taken;
    /// <summary>Started in the deterministic mode and not taken up yet.</summary>
    public bool Pending => deterministic && Active && !taken;
    /// <summary>Dependency levels of the two passes of the last deterministic field (each level's chunks run in parallel).</summary>
    public int Levels { get; private set; }
    /// <summary>Refuges of the field taken up (0 before), and the centre of one: allocate nothing.</summary>
    public int RefugeCount => deterministic ? (taken ? refugeCount : 0) : refugeArray.Length;
    public Vector3 RefugeAt(int i) => deterministic ? grid.Center(refugeCells[i].X, refugeCells[i].Z) : refugeArray[i];

    /// <summary>
    /// Starts a deterministic flee field from <paramref name="danger"/>: the same two passes as
    /// <see cref="StartFlee(Vector3, float)"/> (away from the danger with a price on cells within
    /// <paramref name="dangerRadius"/>, then toward the farthest reachable cell in each of eight directions round it), over a
    /// snapshot taken now of the streamed chunks that come within <paramref name="range"/> metres of the danger.
    /// <para>
    /// The chunks are processed in a fixed order (pass one by distance from the danger, pass two by distance from the
    /// nearest refuge, then nearest its refuge cell; ties by chunk coordinates), each seeded from the borders of the
    /// neighbours before it in that order. Chunks that do not depend on each other run in parallel on
    /// <paramref name="jobs"/> (one level of that order at a time), so the result is the same on any number of threads and
    /// a pure function of (danger, radius, range, snapshot): a rollback that starts it again gets the same field.
    /// </para>
    /// <para>
    /// Nothing of it is visible until <see cref="Take"/> (or a <see cref="TryTake"/> that succeeds) at a tick the caller
    /// picks: <see cref="Sample"/> returns zero until then. With <paramref name="jobs"/> null it is computed here, at once.
    /// A field still being computed is abandoned (and waited for) first. Call from one thread (an ordered system), not
    /// while anything samples. After the pool of chunk buffers has grown to the most chunks in range, a start, the job and
    /// the sampling allocate nothing. <paramref name="stamp"/> is kept as <see cref="Stamp"/> for the caller's bookkeeping.
    /// </para>
    /// </summary>
    public void StartFlee(JobScheduler jobs, Vector3 danger, float dangerRadius = 45, float range = DefaultFleeRange, int stamp = 0)
    {
        Stop();
        Interlocked.Increment(ref generation);
        deterministic = true; Active = true; Complete = false; taken = false; refugeRead = null;
        Source = danger; Refuge = danger; Stamp = stamp; Range = range; DangerRadius = dangerRadius;
        FirstChunkMilliseconds = 0; TotalMilliseconds = 0;
        fleeRadius = dangerRadius;
        fleeJobs = jobs;
        int n = grid.ChunkSize;
        (dangerX, dangerZ) = grid.Cell(danger);
        var (cx, cz) = grid.ChunkOf(dangerX, dangerZ);
        float chunkMetres = n * grid.CellSize;
        int reach = (int)Math.Clamp(MathF.Ceiling(range / chunkMetres), 0, 64);
        denseX = cx - reach; denseZ = cz - reach; denseWidth = 2 * reach + 1;
        if (dense.Length < denseWidth * denseWidth) dense = new FleeChunk[denseWidth * denseWidth];
        else Array.Clear(dense);
        snapshot.Clear();
        int used = 0;
        for (int z = denseZ; z < denseZ + denseWidth; z++)
            for (int x = denseX; x < denseX + denseWidth; x++)
            {
                if (!grid.TryGet(x, z, out var chunk)) continue;
                // The nearest point of the chunk's square to the danger.
                float x0 = grid.Origin.X + x * chunkMetres, z0 = grid.Origin.Y + z * chunkMetres;
                float ox = MathF.Max(0, MathF.Max(x0 - danger.X, danger.X - (x0 + chunkMetres)));
                float oz = MathF.Max(0, MathF.Max(z0 - danger.Z, danger.Z - (z0 + chunkMetres)));
                if (ox * ox + oz * oz > range * range) continue;
                if (used == pool.Count) pool.Add(new FleeChunk());
                var s = pool[used++];
                s.Chunk = chunk;
                if (s.Away == null || s.Away.Length != n * n) { s.Away = new int[n * n]; s.Toward = new int[n * n]; s.Code = new byte[n * n]; }
                dense[(z - denseZ) * denseWidth + x - denseX] = s;
                snapshot.Add(s);
            }
        foreach (var s in snapshot)
            for (int k = 0; k < 9; k++) s.Near[k] = SlotOf(s.Chunk.X + k % 3 - 1, s.Chunk.Z + k / 3 - 1);
        ChunksTotal = snapshot.Count;
        int padded = (n + 2) * (n + 2);
        while (scratches.Count < Math.Max(1, snapshot.Count))
            scratches.Add(new FleeScratch { Cost = new byte[padded], Directions = new byte[padded], Distance = new int[padded], Penalty = new int[padded] });
        abandon = false;
        if (jobs == null) { RunDeterministic(); return; }
        running = true;
        job = jobs.Schedule(runJob);
    }

    /// <summary>Takes up the deterministic field if its job has finished (true), else leaves it pending (false). True also
    /// when it was taken up before; false with no deterministic field.</summary>
    public bool TryTake()
    {
        if (!deterministic || !Active) return false;
        if (!taken && running && !job.IsCompleted) return false;
        Take();
        return true;
    }

    /// <summary>Takes up the deterministic field, waiting for its job (helping with it) if it is still running; from then on
    /// <see cref="Sample"/> reads it. Rethrows the job's failure.</summary>
    public void Take()
    {
        if (!deterministic || !Active || taken) return;
        if (running) { running = false; job.Complete(); }
        taken = true;
        Complete = true;
        if (refugeCount > 0) Refuge = grid.Center(refugeCells[0].X, refugeCells[0].Z);
    }

    void StopDeterministic()
    {
        if (running)
        {
            abandon = true;
            running = false;
            try { job.Complete(); }
            finally { abandon = false; }
        }
        deterministic = false;
        taken = false;
    }

    Vector3[] DeterministicRefuges()
    {
        if (!taken) return [];
        if (refugeRead == null)
        {
            refugeRead = new Vector3[refugeCount];
            for (int i = 0; i < refugeCount; i++) refugeRead[i] = RefugeAt(i);
        }
        return refugeRead;
    }

    FleeChunk SlotOf(int x, int z)
    {
        int ix = x - denseX, iz = z - denseZ;
        if ((uint)ix >= (uint)denseWidth || (uint)iz >= (uint)denseWidth) return null;
        return dense[iz * denseWidth + ix];
    }

    readonly struct TakenCodes : ICellCodes
    {
        readonly DynamicFlowField field;
        public TakenCodes(DynamicFlowField field) => this.field = field;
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

    int ByDanger(FleeChunk a, FleeChunk b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance)
        : a.Chunk.X != b.Chunk.X ? a.Chunk.X.CompareTo(b.Chunk.X) : a.Chunk.Z.CompareTo(b.Chunk.Z);

    int ByRefuge(FleeChunk a, FleeChunk b) => a.RefugeDistance != b.RefugeDistance ? a.RefugeDistance.CompareTo(b.RefugeDistance)
        : a.RefugeNear != b.RefugeNear ? a.RefugeNear.CompareTo(b.RefugeNear)
        : a.Chunk.X != b.Chunk.X ? a.Chunk.X.CompareTo(b.Chunk.X) : a.Chunk.Z.CompareTo(b.Chunk.Z);

    // ---------------------------------------------------------------- the job's driver (one call; the levels fan out)

    void RunDeterministic()
    {
        long start = Stopwatch.GetTimestamp();
        int n = grid.ChunkSize;
        refugeCount = 0;
        Levels = 0;
        float centerX = (dangerX + .5f) / n, centerZ = (dangerZ + .5f) / n;
        order1.Clear();
        foreach (var s in snapshot) { float x = s.Chunk.X + .5f - centerX, z = s.Chunk.Z + .5f - centerZ; s.Distance = x * x + z * z; order1.Add(s); }
        order1.Sort(byDanger);
        for (int i = 0; i < order1.Count; i++) order1[i].Order1 = i;
        // Pass one: walking cost away from the danger.
        if (!RunPass(order1, second: false)) return;
        FirstChunkMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        // The refuges: in each of eight directions round the danger, the reachable cell with the greatest walking cost from
        // it (the first such in pass one's order, cells in row order), kept where it is at least a third of the farthest.
        Span<int> bestValue = stackalloc int[Sectors];
        Span<int> bestX = stackalloc int[Sectors];
        Span<int> bestZ = stackalloc int[Sectors];
        for (int k = 0; k < Sectors; k++) { bestValue[k] = -1; bestX[k] = 0; bestZ[k] = 0; }
        int farthest = 0;
        foreach (var s in order1)
        {
            for (int k = 0; k < Sectors; k++)
                if (s.BestValue[k] > bestValue[k]) { bestValue[k] = s.BestValue[k]; bestX[k] = s.BestX[k]; bestZ[k] = s.BestZ[k]; }
            farthest = Math.Max(farthest, s.Farthest);
        }
        for (int k = 0; k < Sectors; k++)
            if (bestValue[k] >= farthest / 3) { refugeCells[refugeCount] = (bestX[k], bestZ[k]); refugeChunks[refugeCount] = grid.ChunkOf(bestX[k], bestZ[k]); refugeCount++; }
        if (refugeCount > 0)
        {
            // Pass two: toward the nearest refuge, chunks nearest a refuge first, then nearest its cell.
            order2.Clear();
            foreach (var s in snapshot)
            {
                int best = int.MaxValue; float near = float.MaxValue;
                for (int r = 0; r < refugeCount; r++)
                {
                    best = Math.Min(best, Math.Max(Math.Abs(s.Chunk.X - refugeChunks[r].X), Math.Abs(s.Chunk.Z - refugeChunks[r].Z)));
                    float fx = s.Chunk.X + .5f - (refugeCells[r].X + .5f) / n, fz = s.Chunk.Z + .5f - (refugeCells[r].Z + .5f) / n;
                    near = Math.Min(near, fx * fx + fz * fz);
                }
                s.RefugeDistance = best; s.RefugeNear = near;
                order2.Add(s);
            }
            order2.Sort(byRefuge);
            for (int i = 0; i < order2.Count; i++) order2[i].Order2 = i;
            if (!RunPass(order2, second: true)) return;
        }
        TotalMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    // Runs one pass level by level: a chunk's level is one more than the highest of its neighbours before it in the
    // order, so the chunks of a level never border each other and every neighbour a chunk reads is done before it starts,
    // which is exactly what the order alone would give one chunk at a time. False when abandoned.
    bool RunPass(List<FleeChunk> order, bool second)
    {
        int levels = 0;
        foreach (var s in order)
        {
            int level = 0, mine = second ? s.Order2 : s.Order1;
            for (int k = 0; k < 9; k++)
            {
                var o = s.Near[k];
                if (o == null || o == s || (second ? o.Order2 : o.Order1) >= mine) continue;
                level = Math.Max(level, o.Level + 1);
            }
            s.Level = level;
            levels = Math.Max(levels, level + 1);
        }
        Levels += levels;
        // The chunks grouped by level, each level in the pass's order.
        levelStarts.Clear();
        levelOrder.Clear();
        for (int l = 0; l < levels; l++)
        {
            levelStarts.Add(levelOrder.Count);
            foreach (var s in order) if (s.Level == l) levelOrder.Add(s);
        }
        levelStarts.Add(levelOrder.Count);
        var jobs = fleeJobs;
        for (int l = 0; l < levels; l++)
        {
            if (abandon) return false;
            int width = levelStarts[l + 1] - levelStarts[l];
            levelOffset = levelStarts[l];
            levelSecond = second;
            if (jobs == null || width == 1 || jobs.ThreadCount == 1) RunLevel(0, width);
            else jobs.ScheduleRange(width, 1, levelBody, default, width).Complete();
        }
        return true;
    }

    // A slice of the current level; the slice's first index names its scratch (slices of one level never share it).
    void RunLevel(int start, int end)
    {
        var scratch = scratches[start];
        for (int i = start; i < end; i++) RunChunk(levelOrder[levelOffset + i], scratch, levelSecond);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void RunChunk(FleeChunk s, FleeScratch w, bool second)
    {
        int n = grid.ChunkSize, padded = n + 2;
        Gather(s, w, second);
        FlowIntegrator.Integrate(padded, padded, w.Cost, w.Distance, w.Penalty, w.Queue);
        var own = second ? s.Toward : s.Away;
        for (int z = 0; z < n; z++) Array.Copy(w.Distance, (z + 1) * padded + 1, own, z * n, n);
        FlowIntegrator.Directions(padded, padded, w.Cost, w.Distance, w.Directions, ascend: !second);
        if (second)
        {
            // Where pass two found no way (cut off from every refuge), keep running away.
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                    if (w.Directions[(z + 1) * padded + x + 1] == FlowDirections.None) w.Directions[(z + 1) * padded + x + 1] = s.Code[z * n + x];
        }
        for (int z = 0; z < n; z++) Array.Copy(w.Directions, (z + 1) * padded + 1, s.Code, z * n, n);
        if (second) return;
        // This chunk's share of the refuge search, reduced in pass one's order by the driver.
        for (int k = 0; k < Sectors; k++) { s.BestValue[k] = -1; s.BestX[k] = 0; s.BestZ[k] = 0; }
        int farthest = 0;
        var d = s.Away;
        for (int i = 0; i < d.Length; i++)
        {
            if (d[i] == FlowIntegrator.Unreached) continue;
            int cx = s.Chunk.X * n + i % n, cz = s.Chunk.Z * n + i / n;
            float angle = MathF.Atan2(cz - dangerZ, cx - dangerX);
            int sector = ((int)MathF.Floor((angle + MathF.PI) / MathF.Tau * Sectors) % Sectors + Sectors) % Sectors;
            if (d[i] > s.BestValue[sector]) { s.BestValue[sector] = d[i]; s.BestX[sector] = cx; s.BestZ[sector] = cz; }
            farthest = Math.Max(farthest, d[i]);
        }
        s.Farthest = farthest;
    }

    bool IsRefugeCell(int x, int z)
    {
        for (int r = 0; r < refugeCount; r++) if (refugeCells[r].X == x && refugeCells[r].Z == z) return true;
        return false;
    }

    // Fills a chunk's padded working grid: its costs and a ring of its neighbours', the danger's price, the seeds (the
    // danger or the refuges) and the distances on the ring of the neighbours before it in the pass's order.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void Gather(FleeChunk s, FleeScratch w, bool second)
    {
        int n = grid.ChunkSize, padded = n + 2;
        float radiusCells = (second ? fleeRadius * 2 : fleeRadius) / grid.CellSize;
        int mine = second ? s.Order2 : s.Order1;
        var c = s.Chunk;
        var cost = w.Cost; var dist = w.Distance; var penalty = w.Penalty;
        for (int pz = 0; pz < padded; pz++)
        {
            int oz = pz == 0 ? 0 : pz == padded - 1 ? 2 : 1, lz = pz == 0 ? n - 1 : pz == padded - 1 ? 0 : pz - 1;
            int gz = c.Z * n + pz - 1;
            for (int px = 0; px < padded; px++)
            {
                int ox = px == 0 ? 0 : px == padded - 1 ? 2 : 1, lx = px == 0 ? n - 1 : px == padded - 1 ? 0 : px - 1;
                int gx = c.X * n + px - 1;
                int i = pz * padded + px;
                var owner = s.Near[oz * 3 + ox];
                int local = lz * n + lx;
                cost[i] = owner != null ? owner.Chunk.Cost[local] : (byte)0;
                dist[i] = FlowIntegrator.Unreached;
                if (owner != null && owner != s && (second ? owner.Order2 : owner.Order1) < mine) dist[i] = second ? owner.Toward[local] : owner.Away[local];
                float ddx = gx - dangerX, ddz = gz - dangerZ, r = MathF.Sqrt(ddx * ddx + ddz * ddz);
                penalty[i] = r < radiusCells ? (int)(400 * (1 - r / radiusCells)) : 0;
                if (second ? IsRefugeCell(gx, gz) : gx == dangerX && gz == dangerZ) dist[i] = 0;
            }
        }
        // When the danger stands on a blocked cell (inside a car, on a wall) the nearest open cells take the seed.
        if (!second && c.X * n <= dangerX && dangerX < c.X * n + n && c.Z * n <= dangerZ && dangerZ < c.Z * n + n)
        {
            int i = (dangerZ - c.Z * n + 1) * padded + dangerX - c.X * n + 1;
            if (cost[i] == 0)
                for (int r = 1; r < 6; r++)
                {
                    bool any = false;
                    for (int oz = -r; oz <= r; oz++)
                        for (int ox = -r; ox <= r; ox++)
                        {
                            int x = dangerX - c.X * n + 1 + ox, z = dangerZ - c.Z * n + 1 + oz;
                            if ((uint)x < (uint)padded && (uint)z < (uint)padded && cost[z * padded + x] != 0) { dist[z * padded + x] = r * 10; any = true; }
                        }
                    if (any) break;
                }
        }
    }
}
