using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace CodexEngine.Navigation;

/// <summary>How a path query ended.</summary>
public enum PathStatus : byte
{
    /// <summary>No path: the start is off the walkable ground, or nothing is loaded there.</summary>
    None,
    /// <summary>The corners end at the goal.</summary>
    Complete,
    /// <summary>The goal could not be reached (or lies past the search's window or budget): the corners end at the reachable
    /// point nearest it. Plan again from there later.</summary>
    Partial,
}

/// <summary>
/// One route-finding interface over the engine's two kinds of walkable data, so a game chooses its data and not its
/// agents' code: <see cref="GridPathfinder"/> runs A* over a <see cref="ChunkedFlowGrid"/> (a streamed, cost-weighted walk
/// grid); <see cref="NavMeshPathfinder"/> runs A* over a <see cref="CodexEngine.Runtime.NavigationMesh"/> (a triangle mesh
/// with off-mesh links). Both return the route as string-pulled corners and both are safe to query from any number of
/// threads at once (a query borrows scratch from the finder's pool: made only when more queries run at once than ever
/// before, so a batch that lands on a different worker each tick allocates nothing); the result depends only on the data
/// and the query, never on the thread, so a deterministic simulation may query from parallel batches. Allocation-free
/// once warm.
/// </summary>
public interface IPathfinder
{
    /// <summary>
    /// The route from <paramref name="from"/> to <paramref name="to"/>: its corners after the start, the last one the goal
    /// (or, <see cref="PathStatus.Partial"/>, the reachable point nearest it), written into <paramref name="corners"/>.
    /// A route with more corners than fit gives the first ones; plan again from the last of them.
    /// </summary>
    PathStatus FindPath(Vector3 from, Vector3 to, Span<Vector3> corners, out int count);

    /// <summary>Whether walking straight from <paramref name="from"/> to <paramref name="to"/> stays on walkable ground.</summary>
    bool Walkable(Vector3 from, Vector3 to);
}

/// <summary>
/// A* over a <see cref="ChunkedFlowGrid"/>: eight-connected cells, a step costing the cell's cost (×√2 diagonally, as
/// <see cref="FlowIntegrator"/> prices them), no blocked corner cut, an octile heuristic (admissible: no cell costs less
/// than 1). The search runs in a window round the start and the goal (<see cref="Margin"/> cells about both, at most
/// <see cref="MaxWindow"/> cells a side) and expands at most <see cref="MaxExpanded"/> cells; past either it returns a
/// <see cref="PathStatus.Partial"/> route to the cell nearest the goal. A start or goal on a blocked cell (an agent pressed
/// against a wall, a goal inside a car) moves to the nearest open cell within <see cref="SnapCells"/>. The cell route is then
/// string-pulled (<see cref="Smooth"/>): a corner is skipped where the straight line to the next stays on open cells, a body's
/// <see cref="Clearance"/> to each side, and never on cells dearer than those the route took (a route that kept to the
/// pavement is not smoothed across the road). Corner heights are the start's and goal's, blended along the route: the grid
/// is a ground plane.
/// </summary>
public sealed class GridPathfinder : IPathfinder, IDisposable
{
    readonly ChunkedFlowGrid grid;
    readonly ScratchPool<Search> scratch;
    int lastExpanded;

    /// <summary>The longest side of the search window, in cells.</summary>
    public int MaxWindow { get; init; } = 256;
    /// <summary>Cells added round the box of the start and the goal: room to go round what stands between them.</summary>
    public int Margin { get; init; } = 24;
    /// <summary>The most cells one query expands.</summary>
    public int MaxExpanded { get; init; } = 24000;
    /// <summary>How far (cells) a blocked start or goal moves to the nearest open cell.</summary>
    public int SnapCells { get; init; } = 3;
    /// <summary>String-pull the cell route into corners.</summary>
    public bool Smooth { get; init; } = true;
    /// <summary>Half a body's width (metres) that a smoothed straight line keeps clear of blocked cells.</summary>
    public float Clearance { get; init; } = .4f;

    public GridPathfinder(ChunkedFlowGrid grid)
    {
        this.grid = grid ?? throw new ArgumentNullException(nameof(grid));
        scratch = new ScratchPool<Search>(() => new Search(this));
    }

    public ChunkedFlowGrid Grid => grid;

    /// <summary>Cells the last query to finish expanded (a measure of its cost).</summary>
    public int LastExpanded => Volatile.Read(ref lastExpanded);

    public PathStatus FindPath(Vector3 from, Vector3 to, Span<Vector3> corners, out int count)
    {
        var s = scratch.Rent();
        try { var status = s.Find(from, to, corners, out count); Volatile.Write(ref lastExpanded, s.Expanded); return status; }
        finally { scratch.Return(s); }
    }

    public bool Walkable(Vector3 from, Vector3 to)
    {
        var s = scratch.Rent();
        try { return s.Walkable(from, to); }
        finally { scratch.Return(s); }
    }

    public void Dispose() { }

    /// <summary>One thread's working memory: arrays stamped by a generation so a query clears nothing.</summary>
    sealed class Search
    {
        readonly GridPathfinder owner;
        readonly ChunkedFlowGrid grid;
        // What a query knows of a window cell, side by side in memory; of another query while Stamp is not this one's.
        struct Node { public int Stamp, G, Parent; public byte Cost; public State State; }
        enum State : byte { New, Open, Closed }
        Node[] nodes = [];
        ulong[] heap = new ulong[256];
        int heapCount;
        int[] route = new int[256];
        int generation;
        int ox, oz, w, h;
        // the chunk read last: most lookups fall in it
        FlowChunk chunk;
        int chunkX = int.MinValue, chunkZ = int.MinValue;
        public int Expanded;

        public Search(GridPathfinder owner) { this.owner = owner; grid = owner.grid; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        byte GlobalCost(int cx, int cz)
        {
            var (x, z) = grid.ChunkOf(cx, cz);
            if (x != chunkX || z != chunkZ)
            {
                chunkX = x; chunkZ = z;
                if (!grid.TryGet(x, z, out chunk)) chunk = null;
            }
            if (chunk == null) return 0;
            int n = grid.ChunkSize;
            return chunk.Cost[(cz - z * n) * n + cx - x * n];
        }

        /// <summary>A window cell, its cost read from the grid the first time this query asks.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        ref Node At(int i, int x, int z)
        {
            ref var node = ref nodes[i];
            if (node.Stamp != generation) node = new Node { Stamp = generation, Cost = GlobalCost(ox + x, oz + z) };
            return ref node;
        }

        byte Cost(int i) => At(i, i % w, i / w).Cost;

        void Window(int minX, int minZ, int maxX, int maxZ)
        {
            ox = minX; oz = minZ; w = maxX - minX + 1; h = maxZ - minZ + 1;
            // (chunks come and go between queries)
            chunkX = chunkZ = int.MinValue; chunk = null;
            int n = w * h;
            if (nodes.Length < n)
            {
                nodes = new Node[Math.Max(n, nodes.Length * 2)];
                generation = 0;
            }
            if (++generation == int.MaxValue)
            {
                Array.Clear(nodes);
                generation = 1;
            }
        }

        static int Octile(int dx, int dz)
        {
            dx = Math.Abs(dx); dz = Math.Abs(dz);
            return dx > dz ? 14 * dz + 10 * (dx - dz) : 14 * dx + 10 * (dz - dx);
        }

        /// <summary>The nearest open window cell to (x, z) within <paramref name="reach"/> rings, -1 if none (rings in a fixed order).</summary>
        int Snap(int x, int z, int reach)
        {
            if ((uint)x < (uint)w && (uint)z < (uint)h && Cost(z * w + x) != 0) return z * w + x;
            for (int r = 1; r <= reach; r++)
            {
                int best = -1, bestD = int.MaxValue;
                for (int dz = -r; dz <= r; dz++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != r) continue;
                        int nx = x + dx, nz = z + dz;
                        if ((uint)nx >= (uint)w || (uint)nz >= (uint)h || Cost(nz * w + nx) == 0) continue;
                        int d = dx * dx + dz * dz;
                        if (d < bestD) { bestD = d; best = nz * w + nx; }
                    }
                if (best >= 0) return best;
            }
            return -1;
        }

        public PathStatus Find(Vector3 from, Vector3 to, Span<Vector3> corners, out int count)
        {
            count = 0; Expanded = 0;
            var (sx, sz) = grid.Cell(from);
            var (gx, gz) = grid.Cell(to);
            int margin = owner.Margin, max = Math.Max(8, owner.MaxWindow);
            int minX = Math.Min(sx, gx) - margin, maxX = Math.Max(sx, gx) + margin;
            int minZ = Math.Min(sz, gz) - margin, maxZ = Math.Max(sz, gz) + margin;
            // Too wide: the window keeps the start and reaches toward the goal as far as it may.
            if (maxX - minX + 1 > max) { if (gx >= sx) { minX = sx - Math.Min(margin, max / 4); maxX = minX + max - 1; } else { maxX = sx + Math.Min(margin, max / 4); minX = maxX - max + 1; } }
            if (maxZ - minZ + 1 > max) { if (gz >= sz) { minZ = sz - Math.Min(margin, max / 4); maxZ = minZ + max - 1; } else { maxZ = sz + Math.Min(margin, max / 4); minZ = maxZ - max + 1; } }
            Window(minX, minZ, maxX, maxZ);
            int start = Snap(sx - ox, sz - oz, owner.SnapCells);
            if (start < 0) return PathStatus.None;
            int lgx = Math.Clamp(gx - ox, 0, w - 1), lgz = Math.Clamp(gz - oz, 0, h - 1);
            int goal = Snap(lgx, lgz, owner.SnapCells);
            bool goalInWindow = gx - ox == lgx && gz - oz == lgz;
            int hx = goal >= 0 ? goal % w : lgx, hz = goal >= 0 ? goal / w : lgz;

            heapCount = 0;
            ref var first = ref At(start, start % w, start / w);
            first.State = State.Open; first.Parent = -1;
            Push(start, Octile(start % w - hx, start / w - hz));
            int best = start, bestH = Octile(start % w - hx, start / w - hz), bestG = 0;
            bool reached = false;
            int budget = owner.MaxExpanded;
            while (heapCount > 0)
            {
                int c = Pop();
                ref var node = ref nodes[c];
                if (node.State == State.Closed) continue;
                node.State = State.Closed;
                if (c == goal) { best = c; reached = true; break; }
                if (++Expanded > budget) break;
                int z = c / w, x = c - z * w;
                int hc = Octile(x - hx, z - hz), gc = node.G;
                if (hc < bestH || hc == bestH && gc < bestG) { bestH = hc; bestG = gc; best = c; }
                // (a step out of the window is as one into a blocked cell)
                bool east = x + 1 < w && Step(c, c + 1, x + 1, z, 10, gc, hx, hz), west = x > 0 && Step(c, c - 1, x - 1, z, 10, gc, hx, hz);
                bool down = z + 1 < h && Step(c, c + w, x, z + 1, 10, gc, hx, hz), up = z > 0 && Step(c, c - w, x, z - 1, 10, gc, hx, hz);
                if (down)
                {
                    if (east) Step(c, c + w + 1, x + 1, z + 1, 14, gc, hx, hz);
                    if (west) Step(c, c + w - 1, x - 1, z + 1, 14, gc, hx, hz);
                }
                if (up)
                {
                    if (east) Step(c, c - w + 1, x + 1, z - 1, 14, gc, hx, hz);
                    if (west) Step(c, c - w - 1, x - 1, z - 1, 14, gc, hx, hz);
                }
            }

            // The cell route, start to end.
            int n = 0;
            for (int c = best; c >= 0; c = nodes[c].Parent)
            {
                if (n == route.Length) Array.Resize(ref route, n * 2);
                route[n++] = c;
            }
            Array.Reverse(route, 0, n);
            var status = reached && goalInWindow ? PathStatus.Complete : PathStatus.Partial;
            if (n == 1 && start != goal && !reached) status = PathStatus.Partial;
            var end = status == PathStatus.Complete && grid.Cell(to) == (ox + goal % w, oz + goal / w) ? to : Center(route[n - 1], to.Y);
            Emit(from, to, end, n, corners, ref count);
            return status;
        }

        /// <summary>Tries the way to cell <paramref name="j"/> through <paramref name="c"/>; false where the cell is blocked.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool Step(int c, int j, int x, int z, int price, int gc, int hx, int hz)
        {
            ref var node = ref At(j, x, z);
            if (node.Cost == 0) return false;
            if (node.State == State.Closed) return true;
            int g = gc + price * node.Cost;
            if (node.State == State.Open && g >= node.G) return true;
            node.State = State.Open; node.G = g; node.Parent = c;
            Push(j, g + Octile(x - hx, z - hz));
            return true;
        }

        Vector3 Center(int i, float y)
        {
            var p = grid.Center(ox + i % w, oz + i / w);
            return new Vector3(p.X, y, p.Z);
        }

        void Emit(Vector3 from, Vector3 to, Vector3 end, int n, Span<Vector3> corners, ref int count)
        {
            if (corners.Length == 0) return;
            float cs = grid.CellSize;
            // Window-cell coordinates (in cells, fractional) of the start.
            float px = (from.X - grid.Origin.X) / cs - ox, pz = (from.Z - grid.Origin.Y) / cs - oz;
            int anchor = 0;
            while (anchor < n - 1 && count < corners.Length)
            {
                int pick = anchor + 1;
                if (owner.Smooth)
                {
                    int limit = Cost(route[anchor]);
                    limit = Math.Max(limit, Cost(route[anchor + 1]));
                    for (int j = anchor + 2; j < n; j++)
                    {
                        limit = Math.Max(limit, Cost(route[j]));
                        float tx = route[j] % w + .5f, tz = route[j] / w + .5f;
                        if (!Clear(px, pz, tx, tz, limit)) break;
                        pick = j;
                    }
                }
                if (pick == n - 1) break;
                float t = (float)pick / Math.Max(1, n - 1);
                corners[count++] = Center(route[pick], from.Y + (to.Y - from.Y) * t);
                px = route[pick] % w + .5f; pz = route[pick] / w + .5f;
                anchor = pick;
            }
            if (count < corners.Length) corners[count++] = end;
        }

        /// <summary>Whether the straight line between two window points (cells) and its two parallels a body's clearance to each
        /// side cross only open cells no dearer than <paramref name="limit"/>.</summary>
        bool Clear(float ax, float az, float bx, float bz, int limit)
        {
            float dx = bx - ax, dz = bz - az, len = MathF.Sqrt(dx * dx + dz * dz);
            if (len < 1e-4f) return Line(ax, az, bx, bz, limit);
            float off = owner.Clearance / grid.CellSize;
            float nx = -dz / len * off, nz = dx / len * off;
            return Line(ax, az, bx, bz, limit) && Line(ax + nx, az + nz, bx + nx, bz + nz, limit) && Line(ax - nx, az - nz, bx - nx, bz - nz, limit);
        }

        /// <summary>Every cell a segment passes through (a grid traversal), open and within the limit.</summary>
        bool Line(float ax, float az, float bx, float bz, int limit)
        {
            int x = (int)MathF.Floor(ax), z = (int)MathF.Floor(az);
            int ex = (int)MathF.Floor(bx), ez = (int)MathF.Floor(bz);
            float dx = bx - ax, dz = bz - az;
            int stepX = dx > 0 ? 1 : dx < 0 ? -1 : 0, stepZ = dz > 0 ? 1 : dz < 0 ? -1 : 0;
            float tDeltaX = stepX != 0 ? MathF.Abs(1 / dx) : float.MaxValue, tDeltaZ = stepZ != 0 ? MathF.Abs(1 / dz) : float.MaxValue;
            float tMaxX = stepX > 0 ? (x + 1 - ax) * tDeltaX : stepX < 0 ? (ax - x) * tDeltaX : float.MaxValue;
            float tMaxZ = stepZ > 0 ? (z + 1 - az) * tDeltaZ : stepZ < 0 ? (az - z) * tDeltaZ : float.MaxValue;
            for (int guard = 0; guard < 4096; guard++)
            {
                if ((uint)x >= (uint)w || (uint)z >= (uint)h) return false;
                byte c = Cost(z * w + x);
                if (c == 0 || c > limit) return false;
                if (x == ex && z == ez) return true;
                if (tMaxX < tMaxZ) { tMaxX += tDeltaX; x += stepX; }
                else { tMaxZ += tDeltaZ; z += stepZ; }
            }
            return false;
        }

        public bool Walkable(Vector3 from, Vector3 to)
        {
            var (sx, sz) = grid.Cell(from);
            var (gx, gz) = grid.Cell(to);
            if (Math.Abs(gx - sx) + 3 > owner.MaxWindow || Math.Abs(gz - sz) + 3 > owner.MaxWindow) return false;
            Window(Math.Min(sx, gx) - 2, Math.Min(sz, gz) - 2, Math.Max(sx, gx) + 2, Math.Max(sz, gz) + 2);
            float cs = grid.CellSize;
            float ax = (from.X - grid.Origin.X) / cs - ox, az = (from.Z - grid.Origin.Y) / cs - oz;
            float bx = (to.X - grid.Origin.X) / cs - ox, bz = (to.Z - grid.Origin.Y) / cs - oz;
            return Clear(ax, az, bx, bz, byte.MaxValue);
        }

        // ---- a heap with four children a node, of f and the cell in one number: ties are broken by the cell index, a fixed
        // order, so what comes out does not depend on the heap's shape
        void Push(int cell, int f)
        {
            if (heapCount == heap.Length) Array.Resize(ref heap, heapCount * 2);
            ulong key = (ulong)(uint)f << 32 | (uint)cell;
            var a = heap;
            int i = heapCount++;
            while (i > 0)
            {
                int p = (i - 1) >> 2;
                if (key >= a[p]) break;
                a[i] = a[p];
                i = p;
            }
            a[i] = key;
        }

        int Pop()
        {
            var a = heap.AsSpan(0, heapCount--);
            int top = (int)(uint)a[0];
            ulong key = a[^1];
            a = a[..^1];
            int i = 0;
            while (true)
            {
                int m = 4 * i + 1;
                if (m >= a.Length) break;
                ulong least = a[m];
                int end = Math.Min(m + 4, a.Length);
                for (int k = m + 1; k < end; k++) if (a[k] < least) { least = a[k]; m = k; }
                if (least >= key) break;
                a[i] = least;
                i = m;
            }
            if (a.Length > 0) a[i] = key;
            return top;
        }
    }
}

/// <summary>
/// <see cref="IPathfinder"/> over a <see cref="CodexEngine.Runtime.NavigationMesh"/>: its own A* over triangles and its
/// string-pulling (<see cref="CodexEngine.Runtime.NavigationMesh.Path"/>), with route buffers lent from a pool.
/// </summary>
public sealed class NavMeshPathfinder : IPathfinder, IDisposable
{
    readonly CodexEngine.Runtime.NavigationMesh mesh;
    readonly ScratchPool<Scratch> scratch;
    /// <summary>How far (metres) a start or goal off the mesh is moved onto it.</summary>
    public float SampleRange { get; init; } = 3;

    sealed class Scratch
    {
        public CodexEngine.Runtime.NavigationMesh.Route Route;
        public readonly List<CodexEngine.Runtime.Vector3> Points = new(64);
    }

    public NavMeshPathfinder(CodexEngine.Runtime.NavigationMesh mesh)
    {
        this.mesh = mesh ?? throw new ArgumentNullException(nameof(mesh));
        scratch = new ScratchPool<Scratch>(() => new Scratch { Route = mesh.NewRoute() });
    }

    public CodexEngine.Runtime.NavigationMesh Mesh => mesh;

    public PathStatus FindPath(Vector3 from, Vector3 to, Span<Vector3> corners, out int count)
    {
        count = 0;
        var s = scratch.Rent();
        try
        {
            if (!mesh.Path(s.Route, CodexEngine.Runtime.Vector3.FromNumerics(from), CodexEngine.Runtime.Vector3.FromNumerics(to), s.Points, out bool complete)) return PathStatus.None;
            // (the mesh's route starts with the start itself)
            for (int i = 1; i < s.Points.Count && count < corners.Length; i++) corners[count++] = s.Points[i].ToNumerics();
            return complete ? PathStatus.Complete : PathStatus.Partial;
        }
        finally { scratch.Return(s); }
    }

    public bool Walkable(Vector3 from, Vector3 to)
    {
        int triangle = mesh.Sample(CodexEngine.Runtime.Vector3.FromNumerics(from), SampleRange, out var on);
        if (triangle < 0) return false;
        mesh.Trace(triangle, on, CodexEngine.Runtime.Vector3.FromNumerics(to), out bool reached);
        return reached;
    }

    public void Dispose() { }
}

/// <summary>Working memory lent to one query at a time: taken from the pool, or made when every one is out (as many are
/// made as ever run at once), and given back after. A lock round two array steps; allocation-free once warm.</summary>
sealed class ScratchPool<T> where T : class
{
    readonly Func<T> make;
    readonly object gate = new();
    T[] free = new T[4];
    int count;

    public ScratchPool(Func<T> make) => this.make = make;

    public T Rent()
    {
        lock (gate) if (count > 0) { var s = free[--count]; free[count] = null; return s; }
        return make();
    }

    public void Return(T s)
    {
        lock (gate)
        {
            if (count == free.Length) Array.Resize(ref free, count * 2);
            free[count++] = s;
        }
    }
}
