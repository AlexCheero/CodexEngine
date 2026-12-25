using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CodexEngine.Navigation;

/// <summary>
/// One square chunk of a ground-plane walk grid, as a streamed world loads it: <see cref="Size"/>² cells of
/// <see cref="CellSize"/> metres whose <see cref="Cost"/> is the price of stepping into the cell (0 = blocked,
/// 1 = open pavement; a road or lawn costs more). Chunks of one world share size and cell size and tile it from
/// <see cref="ChunkedFlowGrid.Origin"/>, so chunk (x,z) covers cells [x*Size, (x+1)*Size).
/// </summary>
public sealed class FlowChunk
{
    public readonly int X, Z, Size;
    public readonly byte[] Cost;
    /// <summary>Baked fields: for each, a direction code per cell (see <see cref="FlowDirections"/>).</summary>
    public readonly byte[][] Fields;
    public FlowChunk(int x, int z, int size, byte[] cost, byte[][] fields = null)
    {
        if (cost.Length != size * size) throw new ArgumentException("A chunk's cost grid must be Size x Size.");
        X = x; Z = z; Size = size; Cost = cost; Fields = fields ?? [];
    }
}

/// <summary>Direction codes: 0-7 step to one of the eight neighbours, <see cref="None"/> where there is no way on.</summary>
public static class FlowDirections
{
    public const byte None = 255;
    public static readonly int[] Dx = [1, 1, 0, -1, -1, -1, 0, 1];
    public static readonly int[] Dz = [0, 1, 1, 1, 0, -1, -1, -1];
    /// <summary>Unit ground-plane direction (X, Z) of a code, zero for <see cref="None"/>.</summary>
    public static Vector2 Vector(byte code) => vectors[Math.Min(code, (byte)8)];
    static readonly Vector2[] vectors = [.. Enumerable.Range(0, 8).Select(k => Vector2.Normalize(new Vector2(Dx[k], Dz[k]))), Vector2.Zero];
}

/// <summary>
/// The walk grid of a streamed world: chunks come and go with the cells that hold them. Lookups are lock-free
/// (a concurrent map of immutable chunks), so crowd jobs read it while the game thread adds and removes chunks.
/// </summary>
public sealed class ChunkedFlowGrid
{
    public readonly Vector2 Origin;
    public readonly int ChunkSize;
    public readonly float CellSize;
    readonly ConcurrentDictionary<(int, int), FlowChunk> chunks = new();
    int revision;

    public ChunkedFlowGrid(Vector2 origin, int chunkSize, float cellSize) { Origin = origin; ChunkSize = chunkSize; CellSize = cellSize; }

    /// <summary>Changes whenever a chunk is added or removed.</summary>
    public int Revision => Volatile.Read(ref revision);
    public int Count => chunks.Count;
    public IEnumerable<FlowChunk> Chunks => chunks.Values;

    public void Add(FlowChunk chunk) { chunks[(chunk.X, chunk.Z)] = chunk; Interlocked.Increment(ref revision); }
    public void Remove(int x, int z) { if (chunks.TryRemove((x, z), out _)) Interlocked.Increment(ref revision); }
    public bool TryGet(int x, int z, out FlowChunk chunk) => chunks.TryGetValue((x, z), out chunk);

    /// <summary>The global cell under a ground-plane point.</summary>
    public (int X, int Z) Cell(Vector3 p) => ((int)MathF.Floor((p.X - Origin.X) / CellSize), (int)MathF.Floor((p.Z - Origin.Y) / CellSize));
    public Vector3 Center(int x, int z) => new(Origin.X + (x + .5f) * CellSize, 0, Origin.Y + (z + .5f) * CellSize);

    public (int X, int Z) ChunkOf(int cx, int cz) => (FloorDiv(cx, ChunkSize), FloorDiv(cz, ChunkSize));
    static int FloorDiv(int a, int b) => a >= 0 ? a / b : (a - b + 1) / b;

    /// <summary>The cost of a global cell: 0 where blocked or not loaded.</summary>
    public byte Cost(int cx, int cz)
    {
        var (x, z) = ChunkOf(cx, cz);
        if (!chunks.TryGetValue((x, z), out var c)) return 0;
        return c.Cost[(cz - z * ChunkSize) * ChunkSize + cx - x * ChunkSize];
    }

    /// <summary>A baked field's direction code at a global cell, <see cref="FlowDirections.None"/> off the grid.</summary>
    public byte Baked(int field, int cx, int cz)
    {
        var (x, z) = ChunkOf(cx, cz);
        if (!chunks.TryGetValue((x, z), out var c) || field >= c.Fields.Length) return FlowDirections.None;
        return c.Fields[field][(cz - z * ChunkSize) * ChunkSize + cx - x * ChunkSize];
    }

    /// <summary>A baked field's direction at a point, blended over the four nearest cells so agents turn smoothly.
    /// Allocates nothing.</summary>
    public Vector2 Sample(int field, Vector3 p) => Blend(p, new BakedCodes(this, field));

    readonly struct BakedCodes : ICellCodes
    {
        readonly ChunkedFlowGrid grid;
        readonly int field;
        public BakedCodes(ChunkedFlowGrid grid, int field) { this.grid = grid; this.field = field; }
        public byte[] Codes(int x, int z) => grid.chunks.TryGetValue((x, z), out var c) && field < c.Fields.Length ? c.Fields[field] : null;
    }

    // Generic over a struct source of codes: the blend calls it with no delegate and no boxing.
    internal Vector2 Blend<T>(Vector3 p, in T codes) where T : struct, ICellCodes
    {
        float fx = (p.X - Origin.X) / CellSize - .5f, fz = (p.Z - Origin.Y) / CellSize - .5f;
        int x0 = (int)MathF.Floor(fx), z0 = (int)MathF.Floor(fz);
        float tx = fx - x0, tz = fz - z0;
        // Nearly always the four cells lie in one chunk, which is then looked up once.
        int n = ChunkSize;
        var (cx, cz) = ChunkOf(x0, z0);
        int lx = x0 - cx * n, lz = z0 - cz * n;
        byte a, b, c, d;
        if (lx + 1 < n && lz + 1 < n)
        {
            var near = codes.Codes(cx, cz);
            if (near == null) return Vector2.Zero;
            int i = lz * n + lx;
            a = near[i]; b = near[i + 1]; c = near[i + n]; d = near[i + n + 1];
        }
        else { a = Code(codes, x0, z0); b = Code(codes, x0 + 1, z0); c = Code(codes, x0, z0 + 1); d = Code(codes, x0 + 1, z0 + 1); }
        var sum = FlowDirections.Vector(a) * (1 - tx) * (1 - tz) + FlowDirections.Vector(b) * tx * (1 - tz)
                + FlowDirections.Vector(c) * (1 - tx) * tz + FlowDirections.Vector(d) * tx * tz;
        float len = sum.Length();
        return len > 1e-4f ? sum / len : FlowDirections.Vector(Code(codes, (int)MathF.Round(fx), (int)MathF.Round(fz)));
    }

    byte Code<T>(in T codes, int cx, int cz) where T : struct, ICellCodes
    {
        var (x, z) = ChunkOf(cx, cz);
        var of = codes.Codes(x, z);
        return of == null ? FlowDirections.None : of[(cz - z * ChunkSize) * ChunkSize + cx - x * ChunkSize];
    }
}

/// <summary>Direction codes by chunk, read by <see cref="ChunkedFlowGrid"/>'s blend.</summary>
internal interface ICellCodes
{
    /// <summary>A chunk's codes, row by row; null where there is none.</summary>
    byte[] Codes(int x, int z);
}

/// <summary>
/// Integrates cost fields over a walk grid: a multi-seed Dijkstra over eight-connected cells, a diagonal step
/// costing √2 times its cell's cost and never cutting a blocked corner. Static: safe on any thread.
/// </summary>
public static class FlowIntegrator
{
    public const int Unreached = int.MaxValue;
    internal static readonly int[] StepCost = [10, 14, 10, 14, 10, 14, 10, 14];

    /// <summary>
    /// Distances from the seeds over a w×h grid of costs (0 blocked). <paramref name="distance"/> holds the seeds'
    /// starting values on entry (<see cref="Unreached"/> elsewhere) and every cell's integrated cost on return.
    /// <paramref name="penalty"/>, when given, adds a price per cell (danger nearby, say).
    /// </summary>
    public static void Integrate(int w, int h, ReadOnlySpan<byte> cost, Span<int> distance, ReadOnlySpan<int> penalty = default)
        => Integrate(w, h, cost, distance, penalty, new FlowQueue());

    /// <summary>
    /// The same with a queue the caller keeps (cleared here), so integrating again allocates nothing once the queue has
    /// grown. The distances do not depend on the queue's history or on the order equal costs come out.
    /// </summary>
    public static void Integrate(int w, int h, ReadOnlySpan<byte> cost, Span<int> distance, ReadOnlySpan<int> penalty, FlowQueue queue)
    {
        // (the loops below reach into the grids unchecked)
        if (w < 0 || h < 0 || cost.Length < (long)w * h || distance.Length < (long)w * h || !penalty.IsEmpty && penalty.Length < (long)w * h)
            throw new ArgumentException("A grid is smaller than w x h.");
        if (penalty.IsEmpty) Integrate(w, h, cost, distance, new NoPrice(), queue);
        else Integrate(w, h, cost, distance, new CellPrice(penalty), queue);
    }

    // What a cell costs on top. A struct type parameter, so the loop is compiled apart for each: without a penalty nothing is left of it.
    interface IPrice { int Of(int cell); }
    readonly struct NoPrice : IPrice { public int Of(int cell) => 0; }
    readonly ref struct CellPrice(ReadOnlySpan<int> penalty) : IPrice
    {
        readonly ref int first = ref MemoryMarshal.GetReference(penalty);
        public int Of(int cell) => Unsafe.Add(ref first, cell);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void Integrate<TPrice>(int w, int h, ReadOnlySpan<byte> costs, Span<int> distances, TPrice price, FlowQueue queue) where TPrice : struct, IPrice, allows ref struct
    {
        ref byte cost = ref MemoryMarshal.GetReference(costs);
        ref int distance = ref MemoryMarshal.GetReference(distances);
        queue.Clear();
        for (int i = 0; i < w * h; i++) if (distances[i] != Unreached && costs[i] != 0) queue.Enqueue(i, distances[i]);
        while (queue.TryDequeue(out int i, out int d))
        {
            if (d != Unsafe.Add(ref distance, i)) continue;
            int z = i / w, x = i - z * w;
            // (a step off the grid is as one into a blocked cell)
            int east = x + 1 < w ? Unsafe.Add(ref cost, i + 1) : 0, west = x > 0 ? Unsafe.Add(ref cost, i - 1) : 0;
            int down = z + 1 < h ? Unsafe.Add(ref cost, i + w) : 0, up = z > 0 ? Unsafe.Add(ref cost, i - w) : 0;
            if (east != 0)
            {
                Step(i + 1, 10 * east, d, ref distance, in price, queue);
                if (down != 0) Step(i + w + 1, 14 * Unsafe.Add(ref cost, i + w + 1), d, ref distance, in price, queue);
                if (up != 0) Step(i - w + 1, 14 * Unsafe.Add(ref cost, i - w + 1), d, ref distance, in price, queue);
            }
            if (west != 0)
            {
                Step(i - 1, 10 * west, d, ref distance, in price, queue);
                if (down != 0) Step(i + w - 1, 14 * Unsafe.Add(ref cost, i + w - 1), d, ref distance, in price, queue);
                if (up != 0) Step(i - w - 1, 14 * Unsafe.Add(ref cost, i - w - 1), d, ref distance, in price, queue);
            }
            if (down != 0) Step(i + w, 10 * down, d, ref distance, in price, queue);
            if (up != 0) Step(i - w, 10 * up, d, ref distance, in price, queue);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Step<TPrice>(int to, int step, int d, ref int distance, in TPrice price, FlowQueue queue) where TPrice : struct, IPrice, allows ref struct
    {
        if (step == 0) return; // blocked
        int there = d + step + price.Of(to);
        ref int known = ref Unsafe.Add(ref distance, to);
        if (there < known) { known = there; queue.Enqueue(to, there); }
    }

    /// <summary>For each cell the neighbour to step to: downhill toward the seeds, or uphill (away) with <paramref name="ascend"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Directions(int w, int h, ReadOnlySpan<byte> cost, ReadOnlySpan<int> distance, Span<byte> directions, bool ascend = false)
    {
        if (w < 0 || h < 0 || cost.Length < (long)w * h || distance.Length < (long)w * h || directions.Length < (long)w * h) throw new ArgumentException("A grid is smaller than w x h.");
        for (int z = 0; z < h; z++)
        {
            bool inside = z > 0 && z < h - 1;
            for (int x = 0; x < w; x++)
                directions[z * w + x] = inside && x > 0 && x < w - 1 ? Inside(w, ref MemoryMarshal.GetReference(cost), ref MemoryMarshal.GetReference(distance), z * w + x, ascend) : DirectionAt(w, h, cost, distance, x, z, ascend);
        }
    }

    // DirectionAt for a cell with all its neighbours: the same order, so ties fall the same.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static byte Inside(int w, ref byte cost, ref int distance, int i, bool ascend)
    {
        int best = FlowDirections.None, value = Unsafe.Add(ref distance, i);
        if (Unsafe.Add(ref cost, i) == 0 || value == Unreached) return (byte)best;
        bool east = Unsafe.Add(ref cost, i + 1) != 0, west = Unsafe.Add(ref cost, i - 1) != 0, down = Unsafe.Add(ref cost, i + w) != 0, up = Unsafe.Add(ref cost, i - w) != 0;
        if (east) Better(ref distance, i + 1, 0, ascend, ref value, ref best);
        if (east && down && Unsafe.Add(ref cost, i + w + 1) != 0) Better(ref distance, i + w + 1, 1, ascend, ref value, ref best);
        if (down) Better(ref distance, i + w, 2, ascend, ref value, ref best);
        if (down && west && Unsafe.Add(ref cost, i + w - 1) != 0) Better(ref distance, i + w - 1, 3, ascend, ref value, ref best);
        if (west) Better(ref distance, i - 1, 4, ascend, ref value, ref best);
        if (west && up && Unsafe.Add(ref cost, i - w - 1) != 0) Better(ref distance, i - w - 1, 5, ascend, ref value, ref best);
        if (up) Better(ref distance, i - w, 6, ascend, ref value, ref best);
        if (up && east && Unsafe.Add(ref cost, i - w + 1) != 0) Better(ref distance, i - w + 1, 7, ascend, ref value, ref best);
        return (byte)best;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Better(ref int distance, int j, int k, bool ascend, ref int value, ref int best)
    {
        int v = Unsafe.Add(ref distance, j);
        if (v != Unreached && (ascend ? v > value : v < value)) { value = v; best = k; }
    }

    /// <summary>The same for one cell: it hangs on the costs and distances of that cell and the eight round it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte DirectionAt(int w, int h, ReadOnlySpan<byte> cost, ReadOnlySpan<int> distance, int x, int z, bool ascend = false)
    {
        int i = z * w + x;
        byte best = FlowDirections.None;
        long bestValue = distance[i];
        if (cost[i] == 0 || bestValue == Unreached) return best;
        for (int k = 0; k < 8; k++)
        {
            int nx = x + FlowDirections.Dx[k], nz = z + FlowDirections.Dz[k];
            if ((uint)nx >= (uint)w || (uint)nz >= (uint)h) continue;
            int j = nz * w + nx;
            if (cost[j] == 0 || distance[j] == Unreached) continue;
            if ((k & 1) == 1 && (cost[z * w + nx] == 0 || cost[nz * w + x] == 0)) continue;
            long v = distance[j];
            if (ascend ? v > bestValue : v < bestValue) { bestValue = v; best = (byte)k; }
        }
        return best;
    }
}

/// <summary>
/// The integrator's priority queue: a radix heap of (cell, cost) on non-negative costs, monotone (a cost enqueued is never
/// below the last one taken out, as in Dijkstra). Several times quicker than <see cref="PriorityQueue{TElement, TPriority}"/>
/// on a chunk's cells; equal costs come out in no particular order. Reuse one to allocate nothing once it has grown.
/// </summary>
public sealed class FlowQueue
{
    // Bucket 0 holds costs equal to the last taken; bucket b > 0 those whose highest bit differing from it is b - 1.
    readonly int[][] costs = new int[33][], cells = new int[33][];
    readonly int[] counts = new int[33];
    uint last;
    int size;

    public int Count => size;

    /// <summary>Grows every bucket to hold at least <paramref name="perBucket"/> entries now, so the first fields over
    /// busy windows do not grow it later (a queue made at load time and reused allocates nothing in play).</summary>
    public void Reserve(int perBucket)
    {
        for (int b = 0; b < costs.Length; b++)
            if (costs[b] == null || costs[b].Length < perBucket)
            {
                Array.Resize(ref costs[b], perBucket);
                Array.Resize(ref cells[b], perBucket);
            }
    }

    public void Clear()
    {
        Array.Clear(counts);
        last = 0;
        size = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int BucketOf(uint cost, uint last) => cost == last ? 0 : 32 - BitOperations.LeadingZeroCount(cost ^ last);

    public void Enqueue(int cell, int cost)
    {
        if (cost < 0 || (uint)cost < last) throw new ArgumentOutOfRangeException(nameof(cost), "A FlowQueue is monotone: no cost below the last taken.");
        Push(BucketOf((uint)cost, last), (uint)cost, cell);
        size++;
    }

    void Push(int b, uint cost, int cell)
    {
        int n = counts[b];
        var c = costs[b];
        if (c == null || n == c.Length)
        {
            int grown = Math.Max(64, n * 2);
            Array.Resize(ref costs[b], grown);
            Array.Resize(ref cells[b], grown);
            c = costs[b];
        }
        c[n] = (int)cost;
        cells[b][n] = cell;
        counts[b] = n + 1;
    }

    /// <summary>Takes a cell of the lowest cost; false when empty.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool TryDequeue(out int cell, out int cost)
    {
        if (size == 0) { cell = 0; cost = 0; return false; }
        if (counts[0] == 0)
        {
            int b = 1;
            while (counts[b] == 0) b++;
            var bc = costs[b]; var bv = cells[b];
            int n = counts[b];
            uint min = uint.MaxValue;
            for (int i = 0; i < n; i++) min = Math.Min(min, (uint)bc[i]);
            last = min;
            counts[b] = 0;
            // Every entry of the bucket now differs from the new last in a lower bit: they all move down.
            for (int i = 0; i < n; i++) Push(BucketOf((uint)bc[i], min), (uint)bc[i], bv[i]);
        }
        int k = --counts[0];
        cell = cells[0][k];
        cost = (int)last;
        size--;
        return true;
    }
}

/// <summary>
/// A flowfield computed at runtime over the chunks loaded now, one chunk at a time on a worker, nearest chunks to
/// its source first: agents near the source get their directions within a frame or two, farther ones as the
/// wave reaches them. Each chunk's result is published as soon as it is done and read lock-free.
/// <para>
/// A flee field (<see cref="StartFlee"/>) first measures the walking cost from the danger outward, with a price
/// on cells near it, and publishes "away" directions (uphill on that cost) chunk by chunk. When every chunk is
/// done it takes, in each of eight directions around the danger, the reachable cell farthest from it as a refuge and
/// integrates a second pass toward the nearest refuge, which replaces the first chunk by chunk: everyone heads for the
/// place as far from the danger as the loaded world allows on their own side, instead of stopping at the nearest dead
/// end or crossing past the danger to one common refuge.
/// </para>
/// <para>
/// It depends on when the task gets where, so a simulation that must replay, or run the same on any number of threads,
/// uses a <see cref="DeterministicFlowField"/> instead, with its own passes (an <see cref="IFlowPlan"/>).
/// </para>
/// </summary>
public sealed partial class DynamicFlowField : IDisposable
{
    readonly ChunkedFlowGrid grid;
    readonly ConcurrentDictionary<(int, int), byte[]> published = new();
    CancellationTokenSource cancel;
    Task work;
    int generation;

    public DynamicFlowField(ChunkedFlowGrid grid)
    {
        this.grid = grid;
    }

    /// <summary>Increases with every start; agents keep the generation they started following.</summary>
    public int Generation => Volatile.Read(ref generation);
    public bool Active { get; private set; }
    /// <summary>Chunks published in the current generation, and how many there are to do.</summary>
    public int ChunksDone => published.Count;
    public int ChunksTotal { get; private set; }
    /// <summary>True once the refuge pass has replaced every chunk.</summary>
    public bool Complete { get; private set; }
    public Vector3 Source { get; private set; }
    public Vector3 Refuge { get; private set; }
    /// <summary>The far points the crowd heads for, one per direction around the danger that has room to run.</summary>
    public Vector3[] Refuges => refugeArray;
    Vector3[] refugeArray = [];
    /// <summary>Wall-clock milliseconds from the start until the first chunk and until everything was done.</summary>
    public double FirstChunkMilliseconds { get; private set; }
    public double TotalMilliseconds { get; private set; }

    /// <summary>Direction at a point (unit X,Z), or zero where the field has not reached yet. Allocates nothing.</summary>
    public Vector2 Sample(Vector3 p) => grid.Blend(p, new PublishedCodes(this));

    public bool Ready(Vector3 p)
    {
        var (cx, cz) = grid.Cell(p);
        return published.ContainsKey(grid.ChunkOf(cx, cz));
    }

    readonly struct PublishedCodes : ICellCodes
    {
        readonly DynamicFlowField field;
        public PublishedCodes(DynamicFlowField field) => this.field = field;
        public byte[] Codes(int x, int z) => field.published.TryGetValue((x, z), out var codes) ? codes : null;
    }

    /// <summary>Stops the field; agents fall back to their baked fields.</summary>
    public void Stop()
    {
        // (one lock with Publish: a worker past its last look at the token would put a chunk into the emptied field)
        lock (published)
        {
            cancel?.Cancel();
            Active = false;
            published.Clear();
        }
    }

    /// <summary>
    /// Starts a flee field from <paramref name="danger"/> over the chunks loaded now. Cells within
    /// <paramref name="dangerRadius"/> cost more the closer they are, so routes bend away from it.
    /// </summary>
    public void StartFlee(Vector3 danger, float dangerRadius = 40)
    {
        Stop();
        var token = (cancel = new CancellationTokenSource()).Token;
        Interlocked.Increment(ref generation);
        Active = true; Complete = false; Source = danger; Refuge = danger;
        // A snapshot: chunks streamed in later join the next start; chunks streamed out keep their data until then.
        var chunks = new List<FlowChunk>(grid.Chunks);
        ChunksTotal = chunks.Count;
        var previous = work;
        work = Task.Run(() =>
        {
            try { previous?.Wait(); } catch { }
            Run(chunks, danger, dangerRadius, token);
        });
    }

    void Run(List<FlowChunk> chunks, Vector3 danger, float dangerRadius, CancellationToken token)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int n = grid.ChunkSize;
        var byKey = new Dictionary<(int, int), FlowChunk>();
        foreach (var c in chunks) byKey[(c.X, c.Z)] = c;
        var (dx, dz) = grid.Cell(danger);
        var center = (X: (dx + .5f) / n, Z: (dz + .5f) / n);
        float Order(FlowChunk c) { float x = c.X + .5f - center.X, z = c.Z + .5f - center.Z; return x * x + z * z; }
        chunks.Sort((a, b) => Order(a).CompareTo(Order(b)) is not 0 and var o ? o : ByPlace(a, b));

        // Pass one: walking cost away from the danger, nearest chunks first, each seeded from its finished neighbours' borders.
        var away = new Dictionary<(int, int), int[]>();
        int padded = n + 2;
        var cost = new byte[padded * padded];
        var dist = new int[padded * padded];
        var penalty = new int[padded * padded];
        var directions = new byte[padded * padded];
        bool first = true;
        foreach (var c in chunks)
        {
            if (token.IsCancellationRequested) return;
            Gather(c, byKey, away, danger, dangerRadius, cost, dist, penalty, seedDanger: true, null);
            FlowIntegrator.Integrate(padded, padded, cost, dist, penalty);
            var own = new int[n * n];
            for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) own[z * n + x] = dist[(z + 1) * padded + x + 1];
            away[(c.X, c.Z)] = own;
            FlowIntegrator.Directions(padded, padded, cost, dist, directions, ascend: true);
            Publish(c, directions, token);
            if (first) { FirstChunkMilliseconds = clock.Elapsed.TotalMilliseconds; first = false; }
        }

        // The refuges: in each of eight directions around the danger, the reachable cell with the greatest walking cost
        // from it. Each person heads for the far refuge on their own side instead of all crossing to one place.
        const int Sectors = 8;
        var best = new (int Value, int X, int Z)[Sectors];
        for (int k = 0; k < Sectors; k++) best[k] = (-1, 0, 0);
        int farthest = 0, least = -1;
        foreach (var (key, d) in away)
            for (int i = 0; i < d.Length; i++)
            {
                if (d[i] == FlowIntegrator.Unreached) continue;
                farthest = Math.Max(farthest, d[i]);
                // (nearer than the farthest of every sector: no matter in which it lies)
                if (d[i] <= least) continue;
                int cx = key.Item1 * n + i % n, cz = key.Item2 * n + i / n;
                float angle = MathF.Atan2(cz - dz, cx - dx);
                int sector = ((int)MathF.Floor((angle + MathF.PI) / MathF.Tau * Sectors) % Sectors + Sectors) % Sectors;
                if (d[i] <= best[sector].Value) continue;
                best[sector] = (d[i], cx, cz);
                least = int.MaxValue;
                foreach (var b in best) least = Math.Min(least, b.Value);
            }
        var refuges = best.Where(b => b.Value >= farthest / 3).Select(b => (b.X, b.Z)).ToArray();
        if (refuges.Length == 0) { Finish(); return; }
        var places = refuges.Select(r => grid.Center(r.X, r.Z)).ToArray();
        lock (published)
        {
            if (token.IsCancellationRequested) return;
            refugeArray = places;
            Refuge = places[0];
        }

        // Pass two: toward the nearest refuge, chunks nearest a refuge first so each chunk is seeded from finished
        // neighbours. Until a chunk is redone its away-from-danger directions stand.
        var toward = new Dictionary<(int, int), int[]>();
        var refugeChunks = refuges.Select(r => grid.ChunkOf(r.X, r.Z)).ToArray();
        int RefugeDistance(FlowChunk c) => refugeChunks.Min(k => ChunkDistance(c, k));
        chunks.Sort((a, b) => RefugeDistance(a).CompareTo(RefugeDistance(b)) is not 0 and var o ? o : ByPlace(a, b));
        foreach (var c in chunks)
        {
            if (token.IsCancellationRequested) return;
            Gather(c, byKey, toward, danger, dangerRadius * 2, cost, dist, penalty, seedDanger: false, refuges);
            FlowIntegrator.Integrate(padded, padded, cost, dist, penalty);
            var own = new int[n * n];
            for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) own[z * n + x] = dist[(z + 1) * padded + x + 1];
            toward[(c.X, c.Z)] = own;
            FlowIntegrator.Directions(padded, padded, cost, dist, directions);
            // Where pass two found no way (cut off from every refuge), keep running away.
            if (published.TryGetValue((c.X, c.Z), out var old))
                for (int z = 0; z < n; z++) for (int x = 0; x < n; x++)
                    if (directions[(z + 1) * padded + x + 1] == FlowDirections.None) directions[(z + 1) * padded + x + 1] = old[z * n + x];
            Publish(c, directions, token);
        }
        Finish();

        // (a run stopped at its very end says nothing about the next one)
        void Finish()
        {
            lock (published)
            {
                if (token.IsCancellationRequested) return;
                TotalMilliseconds = clock.Elapsed.TotalMilliseconds;
                Complete = true;
            }
        }
    }

    // Chunks alike otherwise: in one order, whatever the map they come from gives.
    static int ByPlace(FlowChunk a, FlowChunk b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Z.CompareTo(b.Z);

    static int ChunkDistance(FlowChunk c, (int X, int Z) k) => Math.Max(Math.Abs(c.X - k.X), Math.Abs(c.Z - k.Z));

    /// <summary>Fills the padded working grid of a chunk: its costs, a one-cell ring of its neighbours' costs, the
    /// danger price, and seeds from the source and from the finished neighbours' distances on that ring.</summary>
    void Gather(FlowChunk c, Dictionary<(int, int), FlowChunk> byKey, Dictionary<(int, int), int[]> done, Vector3 danger, float radius,
        byte[] cost, int[] dist, int[] penalty, bool seedDanger, (int X, int Z)[] refuges)
    {
        int n = grid.ChunkSize, padded = n + 2;
        var (dx, dz) = grid.Cell(danger);
        float radiusCells = radius / grid.CellSize;
        // The nine chunks round this one, each with the part of the grid that is its own.
        for (int oz = -1; oz <= 1; oz++)
            for (int ox = -1; ox <= 1; ox++)
            {
                byKey.TryGetValue((c.X + ox, c.Z + oz), out var owner);
                int[] known = null;
                // A finished neighbour's distances seed the ring; an unfinished one leaves it to be filled by this chunk.
                if (owner != null && (ox != 0 || oz != 0)) done.TryGetValue((owner.X, owner.Z), out known);
                int x0 = ox < 0 ? 0 : ox == 0 ? 1 : n + 1, z0 = oz < 0 ? 0 : oz == 0 ? 1 : n + 1, wide = ox == 0 ? n : 1, deep = oz == 0 ? n : 1;
                for (int row = 0; row < deep; row++)
                {
                    int to = (z0 + row) * padded + x0, from = (oz < 0 ? n - 1 : row) * n + (ox < 0 ? n - 1 : 0);
                    if (owner == null) Array.Clear(cost, to, wide); else Array.Copy(owner.Cost, from, cost, to, wide);
                    if (known == null) Array.Fill(dist, FlowIntegrator.Unreached, to, wide); else Array.Copy(known, from, dist, to, wide);
                }
            }
        for (int pz = 0; pz < padded; pz++)
        {
            float ddz = c.Z * n + pz - 1 - dz;
            for (int px = 0; px < padded; px++)
            {
                float ddx = c.X * n + px - 1 - dx, squared = ddx * ddx + ddz * ddz;
                float r = squared < radiusCells * radiusCells * 1.01f ? MathF.Sqrt(squared) : radiusCells;
                penalty[pz * padded + px] = r < radiusCells ? (int)(400 * (1 - r / radiusCells)) : 0;
            }
        }
        if (seedDanger) Seed(dx, dz); else foreach (var r in refuges) Seed(r.X, r.Z);

        void Seed(int gx, int gz)
        {
            int px = gx - c.X * n + 1, pz = gz - c.Z * n + 1;
            if ((uint)px < (uint)padded && (uint)pz < (uint)padded) dist[pz * padded + px] = 0;
        }
        // When the danger stands on a blocked cell (inside a car, on a wall) the nearest open cells take the seed.
        if (seedDanger && c.X * n <= dx && dx < c.X * n + n && c.Z * n <= dz && dz < c.Z * n + n)
        {
            int i = (dz - c.Z * n + 1) * padded + dx - c.X * n + 1;
            if (cost[i] == 0)
                for (int r = 1; r < 6; r++)
                {
                    bool any = false;
                    for (int oz = -r; oz <= r; oz++) for (int ox = -r; ox <= r; ox++)
                    {
                        int x = dx - c.X * n + 1 + ox, z = dz - c.Z * n + 1 + oz;
                        if ((uint)x < (uint)padded && (uint)z < (uint)padded && cost[z * padded + x] != 0) { dist[z * padded + x] = r * 10; any = true; }
                    }
                    if (any) break;
                }
        }
    }

    void Publish(FlowChunk c, byte[] padded, CancellationToken token)
    {
        int n = grid.ChunkSize, p = n + 2;
        var own = new byte[n * n];
        for (int z = 0; z < n; z++) Array.Copy(padded, (z + 1) * p + 1, own, z * n, n);
        lock (published) if (!token.IsCancellationRequested) published[(c.X, c.Z)] = own;
    }

    public void Dispose() { cancel?.Cancel(); try { work?.Wait(1000); } catch { } }
}
