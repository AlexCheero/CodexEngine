using System;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace CodexEngine.Navigation;

/// <summary>
/// Layered navigation of a streamed world: <see cref="LayeredNavChunk"/>s on a square lattice come and go with the cells
/// that hold them (<see cref="Add"/>, <see cref="Remove"/>; their border steps are stitched to the loaded neighbours),
/// small runtime grids (<see cref="NavPatch"/>, an opened building's rooms) plug in by links, and links
/// (<see cref="NavLink"/>: the chunks' baked ladders and manholes, and runtime doors, lifts, hatches) join spans the grid
/// does not.
/// <para><see cref="FindPath(Vector3, Vector3, Span{Vector3}, Span{NavCornerLink}, out int, uint)"/> runs A* over the spans
/// in a window round the start and the goal with a node budget; a goal beyond the window is planned over the coarse graph
/// first (border crossings and link ends, with the walking costs baked per chunk), then walked leg by leg with the fine
/// search. The route is string-pulled within a layer and comes back as corners with their floor heights, and per corner the
/// link (or vault, or drop) to take from it to the next. It is an <see cref="IPathfinder"/> too (corners only).</para>
/// <para>Queries are safe from any number of threads at once, allocate nothing once warm (scratch is lent from a pool) and
/// depend only on the loaded data and the query. Adding and removing chunks, patches and links is for one thread at a time
/// (it locks); a query running meanwhile sees the data before or after a change, so change it between query batches where
/// results must be reproducible.</para>
/// </summary>
public sealed class ChunkedLayeredNav : IPathfinder
{
    public readonly Vector2 Origin;
    public readonly int Columns;
    public readonly float Step;
    readonly int reachCm, dropCm, stepCm;
    readonly ConcurrentDictionary<long, LayeredNavChunk> chunks = new();
    readonly object gate = new();
    readonly ScratchPool<Search> scratch;
    int revision, lastExpanded;

    // patches by id (0 unused), and spare ones to rent
    NavPatch[] patches = new NavPatch[8];
    int patchHigh;
    NavPatch[] pool = new NavPatch[8];
    int pooled;

    // links by id: the link, its ends' node keys, its cost, enabled, owning chunk (0 = runtime), the next entry of each
    // end's chain (entry = 2 * id + end)
    NavLink[] links = new NavLink[32];
    ulong[] ends = new ulong[64];
    int[] linkCost = new int[32];
    byte[] linkState = new byte[32]; // 0 free, 1 enabled, 2 disabled
    long[] linkOwner = new long[32];
    int[] entryNext = new int[64];
    int linkHigh;
    int[] freeLinks = new int[32];
    int freeCount;
    readonly KeyIndex heads = new();

    const byte Free = 0, Enabled = 1, Disabled = 2;
    const long Runtime = long.MinValue;

    /// <summary>The longest side of the fine search's window, in columns.</summary>
    public int MaxWindow { get; init; } = 400;
    /// <summary>Columns added round the box of the start and the goal.</summary>
    public int Margin { get; init; } = 32;
    /// <summary>The most spans one fine search (a leg of a long route) expands.</summary>
    public int MaxExpanded { get; init; } = 40000;
    /// <summary>The most spans the legs of one long route expand together.</summary>
    public int MaxRouteExpanded { get; init; } = 200000;
    /// <summary>The most coarse nodes a long route's coarse search expands.</summary>
    public int MaxCoarseExpanded { get; init; } = 20000;
    /// <summary>How far (columns) a start or goal off the spans moves to the nearest one.</summary>
    public int SnapCells { get; init; } = 3;
    /// <summary>String-pull the span route into corners.</summary>
    public bool Smooth { get; init; } = true;
    /// <summary>Half a body's width (metres) a smoothed straight line keeps on walkable spans to each side.</summary>
    public float Clearance { get; init; } = .3f;
    /// <summary>A point stands on the highest floor at most this far above it (metres).</summary>
    public float SupportRise { get; init; } = .6f;
    /// <summary>The most a patch's walk rises or falls between neighbouring columns onto or off a
    /// <see cref="NavSpanFlags.Stairs"/> span (metres): a flight of 0.19 m risers on 0.25 m treads rises 0.65 m over a
    /// diagonal of 0.6 m columns. Other walks keep to the body's step.</summary>
    public float StairRise { get; init; } = .7f;

    /// <param name="settings">The bake's settings: lattice, column size, body, vault and drop heights.</param>
    public ChunkedLayeredNav(LayeredNavChunkSettings settings)
    {
        Origin = settings.Origin; Columns = settings.Columns; Step = settings.Step;
        reachCm = (int)MathF.Round(Math.Max(settings.MantleHeight, settings.Body.Step) * 100);
        dropCm = (int)MathF.Round(settings.DropHeight * 100);
        stepCm = (int)MathF.Round(settings.Body.Step * 100);
        scratch = new ScratchPool<Search>(() => new Search(this));
    }

    /// <summary>Called before every change of the chunks, patches and links, on the thread that makes it: whoever searches on
    /// other threads finishes there, so that a search sees the data as it stood, whatever the timing.</summary>
    public event Action Changing;

    /// <summary>Changes whenever a chunk, patch or link is added or removed.</summary>
    public int Revision => Volatile.Read(ref revision);
    public int Count => chunks.Count;
    /// <summary>Spans the last query to finish expanded (fine and coarse).</summary>
    public int LastExpanded => Volatile.Read(ref lastExpanded);

    static long ChunkKey(int x, int z) => ((long)x << 32) | (uint)z;
    static int FloorDiv(int a, int b) => a >= 0 ? a / b : (a - b + 1) / b;
    public bool TryGet(int x, int z, out LayeredNavChunk chunk) => chunks.TryGetValue(ChunkKey(x, z), out chunk);
    internal LayeredNavChunk ChunkOfColumn(int gx, int gz) =>
        chunks.TryGetValue(ChunkKey(FloorDiv(gx, Columns), FloorDiv(gz, Columns)), out var c) ? c : null;

    // ---- chunks

    /// <summary>Adds (or replaces) a chunk, stitches its borders to the loaded neighbours and adds its baked links.</summary>
    public void Add(LayeredNavChunk chunk)
    {
        if (chunk.Columns != Columns || chunk.Step != Step || chunk.LatticeOrigin != Origin || chunk.ReachCm != reachCm || chunk.DropCm != dropCm)
            throw new ArgumentException("The chunk was baked with other lattice or body settings.");
        Changing?.Invoke();
        lock (gate)
        {
            if (chunks.ContainsKey(ChunkKey(chunk.X, chunk.Z))) RemoveLocked(chunk.X, chunk.Z);
            chunks[ChunkKey(chunk.X, chunk.Z)] = chunk;
            StitchAround(chunk.X, chunk.Z);
            long owner = ChunkKey(chunk.X, chunk.Z);
            foreach (ref readonly var link in chunk.Links) AddLinkLocked(link, owner);
            ResolvePending();
            Interlocked.Increment(ref revision);
        }
    }

    /// <summary>Removes a chunk with its baked links; links of other owners that ended on it wait for it to come back.</summary>
    public bool Remove(int x, int z)
    {
        Changing?.Invoke();
        lock (gate)
        {
            bool removed = RemoveLocked(x, z);
            if (removed) Interlocked.Increment(ref revision);
            return removed;
        }
    }

    bool RemoveLocked(int x, int z)
    {
        long owner = ChunkKey(x, z);
        if (!chunks.TryGetValue(owner, out var chunk)) return false;
        for (int id = 0; id < linkHigh; id++)
        {
            if (linkState[id] == Free) continue;
            if (linkOwner[id] == owner) { RemoveLinkLocked(id); continue; }
            for (int end = 0; end < 2; end++)
            {
                ulong k = ends[2 * id + end];
                if (k != NavKey.None && !NavKey.IsPatch(k) && ChunkOfKey(k) == chunk) Unresolve(id, end);
            }
        }
        chunks.TryRemove(owner, out _);
        StitchAround(x, z);
        return true;
    }

    LayeredNavChunk ChunkOfKey(ulong key) => ChunkOfColumn(NavKey.X(key), NavKey.Z(key));

    /// <summary>Works out the landing spans of the border steps of chunk (x, z) and its eight neighbours.</summary>
    void StitchAround(int x, int z)
    {
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                if (chunks.TryGetValue(ChunkKey(x + dx, z + dz), out var c)) Stitch(c);
    }

    void Stitch(LayeredNavChunk c)
    {
        int C = Columns, bx = c.X * C, bz = c.Z * C;
        for (int lz = 0; lz < C; lz++)
            for (int lx = 0; lx < C; lx++)
            {
                if (lz > 0 && lz < C - 1 && lx > 0 && lx < C - 1) { lx = C - 2; continue; } // only the border columns
                for (int s = c.First(lx, lz), e = c.End(lx, lz); s < e; s++)
                {
                    uint targets = c.Targets[s];
                    ushort steps = c.Steps[s];
                    for (int d = 0; d < 8; d++)
                    {
                        var kind = (NavStep)((steps >> (d * 2)) & 3);
                        int nx = lx + NavSpanGrid.Dx[d], nz = lz + NavSpanGrid.Dz[d];
                        if (kind == NavStep.None || (uint)nx < (uint)C && (uint)nz < (uint)C) continue;
                        int t = NavSpanGrid.NoTarget;
                        var n = ChunkOfColumn(bx + nx, bz + nz);
                        if (n != null)
                        {
                            int mx = bx + nx - n.X * C, mz = bz + nz - n.Z * C;
                            int r = n.Resolve(kind, c.Height[s], n.First(mx, mz), n.End(mx, mz));
                            if (r >= 0) t = r;
                        }
                        targets = NavSpanGrid.SetTarget(targets, d, t);
                    }
                    Volatile.Write(ref c.Targets[s], targets);
                }
            }
    }

    // ---- patches

    /// <summary>A cleared patch of width x length columns (the world's column size) from world corner <paramref name="min"/>,
    /// from the pool. Fill it, then <see cref="AddPatch"/>.</summary>
    public NavPatch RentPatch(int width, int length, Vector2 min)
    {
        NavPatch p;
        lock (gate) p = pooled > 0 ? pool[--pooled] : null;
        p ??= new NavPatch();
        p.Reset(width, length, min, Step);
        return p;
    }

    /// <summary>Lays a filled patch's spans out and joins them (what <see cref="AddPatch"/> does first), so that the work can
    /// be done off the thread that adds it: safe from any thread on a patch no world holds yet. Does nothing to a sealed one.</summary>
    public void SealPatch(NavPatch patch) => patch.Seal(stepCm, (int)MathF.Round(StairRise * 100));

    /// <summary>Joins a filled patch's spans (unless <see cref="SealPatch"/> did) and adds it; returns its id. Links to it
    /// resolve from now on.</summary>
    public int AddPatch(NavPatch patch)
    {
        if (patch.Id != 0) throw new InvalidOperationException("The patch is already added.");
        SealPatch(patch);
        Changing?.Invoke();
        lock (gate)
        {
            int id = 1;
            while (id < patchHigh && patches[id] != null) id++;
            if (id >= patches.Length)
            {
                var grown = new NavPatch[patches.Length * 2];
                Array.Copy(patches, grown, patches.Length);
                patches = grown;
            }
            patch.Id = id;
            patches[id] = patch;
            if (id >= patchHigh) Volatile.Write(ref patchHigh, id + 1);
            ResolvePending();
            Interlocked.Increment(ref revision);
            return id;
        }
    }

    /// <summary>Removes a patch and returns it to the pool; links that ended in it wait unresolved (remove them too).</summary>
    public void RemovePatch(int id) => RemovePatch(id, keep: false);

    /// <summary>Removes a patch; with <paramref name="keep"/> it is not pooled but stays the caller's, sealed, to be added
    /// again (<see cref="AddPatch"/>) or given back (<see cref="ReturnPatch"/>). Links that ended in it wait unresolved.</summary>
    public void RemovePatch(int id, bool keep)
    {
        Changing?.Invoke();
        lock (gate)
        {
            if ((uint)id >= (uint)patchHigh || patches[id] == null) return;
            var patch = patches[id];
            for (int l = 0; l < linkHigh; l++)
            {
                if (linkState[l] == Free) continue;
                for (int end = 0; end < 2; end++)
                {
                    ulong k = ends[2 * l + end];
                    if (k != NavKey.None && NavKey.IsPatch(k) && NavKey.PatchId(k) == id) Unresolve(l, end);
                }
            }
            patches[id] = null;
            while (patchHigh > 1 && patches[patchHigh - 1] == null) patchHigh--;
            patch.Id = 0;
            patch.Anchor = NavKey.None;
            if (!keep)
            {
                if (pooled == pool.Length) Array.Resize(ref pool, pooled * 2);
                pool[pooled++] = patch;
            }
            Interlocked.Increment(ref revision);
        }
    }

    /// <summary>Gives a patch no world holds (rented and never added, or removed with keep) back to the pool. Any thread.</summary>
    public void ReturnPatch(NavPatch patch)
    {
        if (patch == null) return;
        if (patch.Id != 0) throw new InvalidOperationException("The patch is still added.");
        lock (gate)
        {
            for (int i = 0; i < pooled; i++) if (pool[i] == patch) return;
            if (pooled == pool.Length) Array.Resize(ref pool, pooled * 2);
            pool[pooled++] = patch;
        }
    }

    /// <summary>Patches held by the world now, and spare ones in its pool (checks).</summary>
    public int PatchCount
    {
        get { lock (gate) { int n = 0; for (int i = 1; i < patchHigh; i++) if (patches[i] != null) n++; return n; } }
    }
    public int PooledPatches { get { lock (gate) return pooled; } }

    internal NavPatch Patch(int id)
    {
        var all = patches;
        return (uint)id < (uint)all.Length ? all[id] : null;
    }

    // ---- links

    /// <summary>Adds a runtime link (a door, a lift stop, a hatch); returns its id. An end whose span is not loaded resolves
    /// when its chunk or patch is added.</summary>
    public int AddLink(in NavLink link)
    {
        Changing?.Invoke();
        lock (gate)
        {
            int id = AddLinkLocked(link, Runtime);
            Interlocked.Increment(ref revision);
            return id;
        }
    }

    public void RemoveLink(int id)
    {
        Changing?.Invoke();
        lock (gate)
        {
            if ((uint)id >= (uint)linkHigh || linkState[id] == Free) return;
            RemoveLinkLocked(id);
            Interlocked.Increment(ref revision);
        }
    }

    /// <summary>A disabled link stays but no route takes it (a locked door).</summary>
    public void SetLinkEnabled(int id, bool enabled)
    {
        Changing?.Invoke();
        lock (gate)
        {
            if ((uint)id < (uint)linkHigh && linkState[id] != Free)
            {
                linkState[id] = enabled ? Enabled : Disabled;
                Interlocked.Increment(ref revision);
            }
        }
    }

    public ref readonly NavLink Link(int id) => ref links[id];
    /// <summary>Whether a link is there and enabled (routes may take it); a disabled or removed one is not.</summary>
    public bool LinkEnabled(int id) => (uint)id < (uint)Volatile.Read(ref linkHigh) && linkState[id] == Enabled;
    /// <summary>Whether both ends of a link stand on loaded spans.</summary>
    public bool LinkResolved(int id) => (uint)id < (uint)linkHigh && linkState[id] != Free && ends[2 * id] != NavKey.None && ends[2 * id + 1] != NavKey.None;

    int AddLinkLocked(in NavLink link, long owner)
    {
        int id;
        if (freeCount > 0) id = freeLinks[--freeCount];
        else
        {
            id = linkHigh;
            if (id == links.Length)
            {
                int n = id * 2;
                var l2 = new NavLink[n]; Array.Copy(links, l2, id);
                var e2 = new ulong[2 * n]; Array.Copy(ends, e2, 2 * id);
                var c2 = new int[n]; Array.Copy(linkCost, c2, id);
                var s2 = new byte[n]; Array.Copy(linkState, s2, id);
                var o2 = new long[n]; Array.Copy(linkOwner, o2, id);
                var x2 = new int[2 * n]; Array.Copy(entryNext, x2, 2 * id);
                links = l2; ends = e2; linkCost = c2; linkOwner = o2; entryNext = x2;
                linkState = s2;
            }
            linkHigh = id + 1;
        }
        links[id] = link;
        linkCost[id] = NavCosts.LinkCost(link, Step);
        linkOwner[id] = owner;
        ends[2 * id] = ends[2 * id + 1] = NavKey.None;
        linkState[id] = Enabled;
        Resolve(id);
        return id;
    }

    void RemoveLinkLocked(int id)
    {
        Unresolve(id, 0); Unresolve(id, 1);
        linkState[id] = Free;
        if (freeCount == freeLinks.Length) Array.Resize(ref freeLinks, freeCount * 2);
        freeLinks[freeCount++] = id;
    }

    void ResolvePending()
    {
        for (int id = 0; id < linkHigh; id++)
            if (linkState[id] != Free && (ends[2 * id] == NavKey.None || ends[2 * id + 1] == NavKey.None)) Resolve(id);
    }

    void Resolve(int id)
    {
        for (int end = 0; end < 2; end++)
        {
            int entry = 2 * id + end;
            if (ends[entry] != NavKey.None) continue;
            ulong key = EndKey(end == 0 ? links[id].A : links[id].B);
            if (key == NavKey.None) continue;
            ends[entry] = key;
            entryNext[entry] = heads.TryGet(key, out int head) ? head : -1;
            heads.Set(key, entry);
            Mark(key, true);
        }
        // a patch's anchor: the lattice end of a link into it
        ulong a = ends[2 * id], b = ends[2 * id + 1];
        if (a == NavKey.None || b == NavKey.None) return;
        if (NavKey.IsPatch(a) && !NavKey.IsPatch(b) && Patch(NavKey.PatchId(a)) is { Anchor: NavKey.None } pa) pa.Anchor = b;
        if (NavKey.IsPatch(b) && !NavKey.IsPatch(a) && Patch(NavKey.PatchId(b)) is { Anchor: NavKey.None } pb) pb.Anchor = a;
    }

    void Unresolve(int id, int end)
    {
        int entry = 2 * id + end;
        ulong key = ends[entry];
        if (key == NavKey.None) return;
        if (heads.TryGet(key, out int head))
        {
            if (head == entry)
            {
                if (entryNext[entry] >= 0) heads.Set(key, entryNext[entry]);
                else { heads.Remove(key); Mark(key, false); }
            }
            else
                for (int e = head; e >= 0; e = entryNext[e])
                    if (entryNext[e] == entry) { entryNext[e] = entryNext[entry]; break; }
        }
        ends[entry] = NavKey.None;
        ulong other = ends[entry ^ 1];
        if (NavKey.IsPatch(other) && Patch(NavKey.PatchId(other)) is { } p && p.Anchor == key) p.Anchor = NavKey.None;
    }

    void Mark(ulong key, bool on)
    {
        if (!GridOf(key, out var grid, out int span)) return;
        grid.MarkLink(span, on);
    }

    /// <summary>The node key of the span a link end stands on (patches first), <see cref="NavKey.None"/> if not loaded.</summary>
    ulong EndKey(Vector3 p)
    {
        for (int id = 1; id < patchHigh; id++)
        {
            var patch = patches[id];
            if (patch == null) continue;
            int s = LayeredNavChunkBuilder.SpanAt(patch, p);
            if (s < 0) continue;
            LayeredNavChunkBuilder.ColumnOfSpan(patch, s, out int x, out int z, out int o);
            return NavKey.Patch(id, x, z, o);
        }
        int gx = (int)MathF.Floor((p.X - Origin.X) / Step), gz = (int)MathF.Floor((p.Z - Origin.Y) / Step);
        var chunk = ChunkOfColumn(gx, gz);
        if (chunk == null) return NavKey.None;
        int span = LayeredNavChunkBuilder.SpanAt(chunk, p);
        if (span < 0) return NavKey.None;
        return NavKey.Span(gx, gz, span - chunk.First(gx - chunk.X * Columns, gz - chunk.Z * Columns));
    }

    /// <summary>The grid and span index of a node key, false if it is not loaded (or no longer holds that span).</summary>
    internal bool GridOf(ulong key, out NavSpanGrid grid, out int span)
    {
        int x, z, o = NavKey.Ordinal(key);
        if (NavKey.IsPatch(key))
        {
            grid = Patch(NavKey.PatchId(key));
            x = NavKey.PatchX(key); z = NavKey.PatchZ(key);
        }
        else
        {
            x = NavKey.X(key); z = NavKey.Z(key);
            var c = ChunkOfColumn(x, z);
            grid = c;
            if (c != null) { x -= c.X * Columns; z -= c.Z * Columns; }
        }
        span = -1;
        if (grid == null || (uint)x >= (uint)grid.Width || (uint)z >= (uint)grid.Length) return false;
        int first = grid.First(x, z);
        if (first + o >= grid.End(x, z)) return false;
        span = first + o;
        return true;
    }

    internal bool LinkHead(ulong key, out int entry) => heads.TryGet(key, out entry);
    internal int NextEntry(int entry) => entryNext[entry];
    internal ulong EndOf(int entry) => ends[entry];
    internal byte LinkState(int id) => linkState[id];
    internal int LinkCost(int id) => linkCost[id];
    internal ref readonly NavLink LinkRef(int id) => ref links[id];

    // ---- points

    /// <summary>The floor under a point: the highest span at most <see cref="SupportRise"/> above it in its column, on a patch
    /// whose columns hold one, else on the lattice.</summary>
    public bool TryGetFloor(Vector3 p, out float floor, out NavSpanFlags flags)
    {
        var s = scratch.Rent();
        try
        {
            s.Forget();
            ulong key = s.Locate(p, 0);
            floor = 0; flags = 0;
            if (key == NavKey.None || !GridOf(key, out var grid, out int span)) return false;
            floor = grid.Floor(span); flags = grid.Flags(span);
            return true;
        }
        finally { scratch.Return(s); }
    }

    // ---- queries

    public PathStatus FindPath(Vector3 from, Vector3 to, Span<Vector3> corners, out int count) =>
        FindPath(from, to, corners, default, out count, NavLinkKinds.All);

    /// <summary>
    /// The route from <paramref name="from"/> to <paramref name="to"/>: corners after the start with their floor heights (the
    /// last the goal, or with <see cref="PathStatus.Partial"/> the reachable point nearest it), and in
    /// <paramref name="links"/> (when not empty) what to do at each corner to reach the next: a link to take, a vault
    /// (<see cref="NavLinkKind.Jump"/>) or a drop, or <see cref="NavCornerLink.None"/> to walk. Where the route starts by
    /// taking a link, the first corner is the start itself. <paramref name="allowed"/> masks the link kinds (and grid
    /// vaults and drops) the body may take (<see cref="NavLinkKinds"/>).
    /// </summary>
    public PathStatus FindPath(Vector3 from, Vector3 to, Span<Vector3> corners, Span<NavCornerLink> links, out int count, uint allowed = NavLinkKinds.All) =>
        FindPath(from, to, corners, links, out count, out _, allowed, 0);

    /// <summary>
    /// <see cref="FindPath(Vector3, Vector3, Span{Vector3}, Span{NavCornerLink}, out int, uint)"/> with a node budget:
    /// the search (fine legs and the coarse graph together) expands at most <paramref name="budget"/> spans (0: the
    /// finder's own limits only); past it the route so far comes back as <see cref="PathStatus.Partial"/>, ending at the
    /// expanded span nearest the goal, to be planned on from there. <paramref name="expanded"/> is what this query expanded
    /// (for a caller spreading queries over ticks by a node budget). Deterministic: the same budget gives the same route.
    /// </summary>
    public PathStatus FindPath(Vector3 from, Vector3 to, Span<Vector3> corners, Span<NavCornerLink> links, out int count, out int expanded, uint allowed, int budget)
    {
        var s = scratch.Rent();
        try
        {
            var status = s.Find(from, to, corners, links, out count, allowed, budget);
            expanded = s.Expanded;
            Volatile.Write(ref lastExpanded, s.Expanded);
            return status;
        }
        finally { scratch.Return(s); }
    }

    /// <summary>
    /// A route search spread over calls, for a caller with a budget per frame or tick (a game's queue of NPC routes): start it
    /// with <see cref="BeginPath"/>, go on with <see cref="ContinuePath"/> a few thousand spans at a time until it says it is
    /// over, then take the route with <see cref="EndPath"/>. It does the same work in the same order as
    /// <see cref="FindPath(Vector3, Vector3, Span{Vector3}, Span{NavCornerLink}, out int, uint)"/> and gives the same route,
    /// whatever the budgets. The navigation changing between two calls (a chunk, patch or link added or removed:
    /// <see cref="Revision"/>) starts it over from its ends. The caller owns it and reuses it; its scratch is made on its first
    /// use (allocation-free after). One thread at a time per search; any number of searches at once.
    /// </summary>
    public sealed class RouteSearch
    {
        internal Search Scratch;
        internal Vector3 From, To;
        internal uint Allowed;
        internal int Revision, Restarts;
        /// <summary>Whether a search is begun and not yet ended.</summary>
        public bool Running { get; internal set; }
        /// <summary>Whether it is over (its route ready for <see cref="EndPath"/>).</summary>
        public bool Over { get; internal set; }
        /// <summary>Spans expanded since it was begun (or last started over).</summary>
        public int Expanded => Scratch?.Expanded ?? 0;
        /// <summary>Times it started over because the navigation changed.</summary>
        public int StartedOver => Restarts;
    }

    /// <summary>Begins a route search from <paramref name="from"/> to <paramref name="to"/> (nothing expanded yet).</summary>
    public void BeginPath(RouteSearch search, Vector3 from, Vector3 to, uint allowed = NavLinkKinds.All)
    {
        search.Scratch ??= new Search(this);
        search.From = from; search.To = to; search.Allowed = allowed; search.Restarts = 0;
        search.Revision = Revision;
        search.Scratch.Begin(from, to, allowed, 0);
        search.Running = true; search.Over = false;
    }

    /// <summary>Goes on with a search, expanding about <paramref name="budget"/> spans at most (what it spent is taken off;
    /// a long route's coarse search is spent at once and may overdraw it). True when it is over.</summary>
    public bool ContinuePath(RouteSearch search, ref int budget)
    {
        if (!search.Running) return true;
        if (search.Over) return true;
        if (search.Revision != Revision)
        {
            // (the navigation changed under it: its nodes may name spans that are gone)
            search.Revision = Revision; search.Restarts++;
            search.Scratch.Begin(search.From, search.To, search.Allowed, 0);
        }
        search.Over = search.Scratch.Step(ref budget);
        Volatile.Write(ref lastExpanded, search.Scratch.Expanded);
        return search.Over;
    }

    /// <summary>The route of a search that is over (as <see cref="FindPath(Vector3, Vector3, Span{Vector3}, Span{NavCornerLink}, out int, uint)"/>
    /// gives it); the search may be begun again.</summary>
    public PathStatus EndPath(RouteSearch search, Span<Vector3> corners, Span<NavCornerLink> links, out int count)
    {
        count = 0;
        if (!search.Running || !search.Over) return PathStatus.None;
        search.Running = false;
        return search.Scratch.End(corners, links, out count);
    }

    /// <summary>Drops a search not yet ended.</summary>
    public void CancelPath(RouteSearch search) { search.Running = false; search.Over = false; }

    public bool Walkable(Vector3 from, Vector3 to)
    {
        var s = scratch.Rent();
        try { return s.Walkable(from, to); }
        finally { scratch.Return(s); }
    }

    // ---- per-query scratch

    /// <summary>An A* node set: an open-addressed table of node keys stamped by a generation (nothing is cleared between
    /// queries) over dense per-query node arrays, and a binary heap of (f, key), ties broken by the key.</summary>
    sealed class NodeSet
    {
        ulong[] tableKey = new ulong[1 << 12];
        int[] tableSlot = new int[1 << 12], tableStamp = new int[1 << 12];
        int mask = (1 << 12) - 1, generation;
        public ulong[] Key = new ulong[1024];
        public int[] G = new int[1024], Parent = new int[1024], Link = new int[1024];
        public byte[] Via = new byte[1024], Closed = new byte[1024];
        public int Count;
        int[] heap = new int[1024], heapF = new int[1024];
        int heapCount;

        public void Begin()
        {
            Count = 0; heapCount = 0;
            if (++generation == int.MaxValue) { Array.Clear(tableStamp); generation = 1; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int Hash(ulong key) => (int)((key * 0x9E3779B97F4A7C15UL) >> 40);

        public int Get(ulong key, out bool added)
        {
            int i = Hash(key) & mask;
            while (tableStamp[i] == generation)
            {
                if (tableKey[i] == key) { added = false; return tableSlot[i]; }
                i = (i + 1) & mask;
            }
            added = true;
            if (Count == Key.Length)
            {
                int n = Count * 2;
                Array.Resize(ref Key, n); Array.Resize(ref G, n); Array.Resize(ref Parent, n); Array.Resize(ref Link, n);
                Array.Resize(ref Via, n); Array.Resize(ref Closed, n);
            }
            int slot = Count++;
            Key[slot] = key; Closed[slot] = 0;
            tableStamp[i] = generation; tableKey[i] = key; tableSlot[i] = slot;
            if (Count * 2 > mask) Grow();
            return slot;
        }

        void Grow()
        {
            int size = (mask + 1) * 2;
            tableKey = new ulong[size]; tableSlot = new int[size]; tableStamp = new int[size];
            mask = size - 1; generation = 1;
            for (int s = 0; s < Count; s++)
            {
                int i = Hash(Key[s]) & mask;
                while (tableStamp[i] == generation) i = (i + 1) & mask;
                tableStamp[i] = generation; tableKey[i] = Key[s]; tableSlot[i] = s;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool Less(int fa, int a, int fb, int b) => fa < fb || fa == fb && Key[a] < Key[b];

        public void Push(int slot, int f)
        {
            if (heapCount == heap.Length) { Array.Resize(ref heap, heapCount * 2); Array.Resize(ref heapF, heapCount * 2); }
            int i = heapCount++;
            while (i > 0)
            {
                int p = (i - 1) >> 1;
                if (!Less(f, slot, heapF[p], heap[p])) break;
                heap[i] = heap[p]; heapF[i] = heapF[p]; i = p;
            }
            heap[i] = slot; heapF[i] = f;
        }

        public bool Pop(out int slot)
        {
            if (heapCount == 0) { slot = -1; return false; }
            slot = heap[0];
            int last = heap[--heapCount], lastF = heapF[heapCount], i = 0;
            while (true)
            {
                int l = 2 * i + 1;
                if (l >= heapCount) break;
                int r = l + 1, m = r < heapCount && Less(heapF[r], heap[r], heapF[l], heap[l]) ? r : l;
                if (!Less(heapF[m], heap[m], lastF, last)) break;
                heap[i] = heap[m]; heapF[i] = heapF[m]; i = m;
            }
            if (heapCount > 0) { heap[i] = last; heapF[i] = lastF; }
            return true;
        }
    }

    /// <summary>A walker over spans for straight-line tests: its grid, column (lattice-global or patch-local) and span.</summary>
    struct Cursor
    {
        public NavSpanGrid Grid;
        public int PatchId, X, Z, Span;
    }

    internal sealed class Search
    {
        const ulong VirtualStart = NavKey.None - 1, VirtualGoal = NavKey.None - 2;
        readonly ChunkedLayeredNav nav;
        readonly NodeSet fine = new(), coarse = new();
        // the route, start to end: node key, link taken into it (-1 none), step taken into it
        ulong[] routeKey = new ulong[256];
        int[] routeLink = new int[256];
        byte[] routeVia = new byte[256];
        int routeCount;
        ulong[] waypoints = new ulong[64];
        int waypointCount;
        LayeredNavChunk cached;
        int cachedX = int.MinValue, cachedZ = int.MinValue;
        int boxX0, boxZ0, boxX1, boxZ1;
        float goalX, goalZ;
        ulong goalKey;
        uint allowed;
        // the query's node budget (int.MaxValue: none) and whether it ran out
        int limit = int.MaxValue;
        bool exhausted;
        public int Expanded;

        public Search(ChunkedLayeredNav nav) { this.nav = nav; }

        /// <summary>Drops the chunk looked up last: between queries it may have been removed (and its storage reused).</summary>
        public void Forget() { cached = null; cachedX = cachedZ = int.MinValue; }

        LayeredNavChunk Chunk(int gx, int gz)
        {
            int C = nav.Columns, cx = FloorDiv(gx, C), cz = FloorDiv(gz, C);
            if (cx != cachedX || cz != cachedZ || cached == null)
            {
                cachedX = cx; cachedZ = cz;
                nav.chunks.TryGetValue(ChunkKey(cx, cz), out cached);
            }
            return cached;
        }

        /// <summary>The world x, z of a node's column centre.</summary>
        void Position(ulong key, out float x, out float z)
        {
            if (NavKey.IsPatch(key))
            {
                var p = nav.Patch(NavKey.PatchId(key));
                var min = p?.Min ?? Vector2.Zero;
                x = min.X + (NavKey.PatchX(key) + .5f) * nav.Step; z = min.Y + (NavKey.PatchZ(key) + .5f) * nav.Step;
            }
            else
            {
                x = nav.Origin.X + (NavKey.X(key) + .5f) * nav.Step; z = nav.Origin.Y + (NavKey.Z(key) + .5f) * nav.Step;
            }
        }

        float FloorOf(ulong key) => nav.GridOf(NavKey.Plain(key), out var g, out int s) ? g.Floor(s) : 0;

        /// <summary>The span under a point (patches first), moved up to <paramref name="snap"/> columns onto the nearest one.</summary>
        public ulong Locate(Vector3 p, int snap)
        {
            float rise = nav.SupportRise;
            var all = nav.patches;
            for (int id = 1, high = Volatile.Read(ref nav.patchHigh); id < high && id < all.Length; id++)
            {
                var patch = all[id];
                if (patch == null || p.Y < patch.Bottom - 1 || p.Y > patch.Top + 2.5f) continue;
                int px = (int)MathF.Floor((p.X - patch.Min.X) / nav.Step), pz = (int)MathF.Floor((p.Z - patch.Min.Y) / nav.Step);
                if ((uint)px >= (uint)patch.Width || (uint)pz >= (uint)patch.Length) continue;
                int o = Support(patch, px, pz, p.Y, rise);
                if (o >= 0 && p.Y - patch.Floor(patch.First(px, pz) + o) < 2.5f) return NavKey.Patch(id, px, pz, o);
            }
            int gx = (int)MathF.Floor((p.X - nav.Origin.X) / nav.Step), gz = (int)MathF.Floor((p.Z - nav.Origin.Y) / nav.Step);
            ulong best = NavKey.None;
            int bestD = int.MaxValue;
            float bestDy = float.MaxValue;
            for (int r = 0; r <= snap && best == NavKey.None; r++)
                for (int dz = -r; dz <= r; dz++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != r) continue;
                        var c = Chunk(gx + dx, gz + dz);
                        if (c == null) continue;
                        int lx = gx + dx - c.X * nav.Columns, lz = gz + dz - c.Z * nav.Columns;
                        int o = Support(c, lx, lz, p.Y, rise);
                        if (o < 0) continue;
                        int d = dx * dx + dz * dz;
                        float dy = MathF.Abs(c.Floor(c.First(lx, lz) + o) - p.Y);
                        if (d < bestD || d == bestD && dy < bestDy) { bestD = d; bestDy = dy; best = NavKey.Span(gx + dx, gz + dz, o); }
                    }
            return best;
        }

        static int Support(NavSpanGrid grid, int x, int z, float y, float rise)
        {
            int first = grid.First(x, z);
            for (int s = grid.End(x, z) - 1; s >= first; s--)
                if (grid.Floor(s) <= y + rise) return s - first;
            return -1;
        }

        void Box(ulong a, ulong b)
        {
            Position(a, out float ax, out float az); Position(b, out float bx, out float bz);
            int sx = Col(ax, nav.Origin.X), sz = Col(az, nav.Origin.Y), gx = Col(bx, nav.Origin.X), gz = Col(bz, nav.Origin.Y);
            int margin = nav.Margin, max = Math.Max(16, nav.MaxWindow);
            boxX0 = Math.Min(sx, gx) - margin; boxX1 = Math.Max(sx, gx) + margin;
            boxZ0 = Math.Min(sz, gz) - margin; boxZ1 = Math.Max(sz, gz) + margin;
            if (boxX1 - boxX0 + 1 > max) { if (gx >= sx) { boxX0 = sx - Math.Min(margin, max / 4); boxX1 = boxX0 + max - 1; } else { boxX1 = sx + Math.Min(margin, max / 4); boxX0 = boxX1 - max + 1; } }
            if (boxZ1 - boxZ0 + 1 > max) { if (gz >= sz) { boxZ0 = sz - Math.Min(margin, max / 4); boxZ1 = boxZ0 + max - 1; } else { boxZ1 = sz + Math.Min(margin, max / 4); boxZ0 = boxZ1 - max + 1; } }
        }

        int Col(float w, float origin) => (int)MathF.Floor((w - origin) / nav.Step);

        void Column(ulong key, out int x, out int z)
        {
            Position(key, out float px, out float pz);
            x = Col(px, nav.Origin.X); z = Col(pz, nav.Origin.Y);
        }

        /// <summary>Widens a box of columns to take in a span.</summary>
        void Cover(ulong key, ref int x0, ref int x1, ref int z0, ref int z1)
        {
            Column(key, out int x, out int z);
            x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); z0 = Math.Min(z0, z); z1 = Math.Max(z1, z);
        }

        bool Fits(ulong a, ulong b)
        {
            Position(a, out float ax, out float az); Position(b, out float bx, out float bz);
            int span = Math.Max(16, nav.MaxWindow) - 2 * nav.Margin;
            return MathF.Abs(ax - bx) / nav.Step < span && MathF.Abs(az - bz) / nav.Step < span;
        }

        /// <summary>A fine search's budget: the finder's per-leg limit, cut to what is left of the query's.</summary>
        int Leg() => Math.Max(0, Math.Min(nav.MaxExpanded, limit - Expanded));

        public PathStatus Find(Vector3 from, Vector3 to, Span<Vector3> corners, Span<NavCornerLink> markers, out int count, uint allowedKinds, int budget = 0)
        {
            Begin(from, to, allowedKinds, budget);
            int steps = int.MaxValue;
            while (!Step(ref steps)) steps = int.MaxValue;
            return End(corners, markers, out count);
        }

        // ---- the search as steps (FindPath at once, or RouteSearch over calls): the same work in the same order

        const byte Done = 0, Window = 1, LongStart = 2, AnchorLeg = 3, NextLeg = 4, LegRun = 5, FallbackRun = 6;
        // the query: kind (no goal span, fits one window, long), its phase, its ends, whether reached
        const byte NoGoal = 0, OneWindow = 1, LongWay = 2;
        byte kind, phase;
        bool reachedGoal, none;
        ulong qStart, qGoal;
        Vector3 qFrom, qTo;
        // a long route's legs: where the last ended, the waypoint it goes to, spans spent on legs
        ulong legCurrent, legTarget;
        int legNext, legTo, legSpent, legBefore;
        // a fine search in progress: its best node so far and heuristic, spans expanded, budget, whether it reached its goal
        int fBest, fBestH, fExpanded, fBudget;
        float goalFloor;
        bool fReached;

        /// <summary>Starts a query: the ends located, the first phase set up (nothing expanded yet).</summary>
        public void Begin(Vector3 from, Vector3 to, uint allowedKinds, int budget)
        {
            Forget();
            Expanded = 0; routeCount = 0; waypointCount = 0; allowed = allowedKinds;
            limit = budget > 0 ? budget : int.MaxValue; exhausted = false; reachedGoal = false; none = false;
            qFrom = from; qTo = to;
            qStart = Locate(from, nav.SnapCells);
            if (qStart == NavKey.None) { none = true; phase = Done; return; }
            qGoal = Locate(to, nav.SnapCells);
            if (qGoal == NavKey.None)
            {
                // no span there: walk toward it as far as the window goes
                kind = NoGoal;
                Box(qStart, qStart);
                int gx = Col(to.X, nav.Origin.X), gz = Col(to.Z, nav.Origin.Y);
                boxX0 = Math.Min(boxX0, gx); boxX1 = Math.Max(boxX1, gx); boxZ0 = Math.Min(boxZ0, gz); boxZ1 = Math.Max(boxZ1, gz);
                ClampBox(qStart);
                FineBegin(qStart, NavKey.None, to.X, to.Z, Leg());
                phase = Window;
            }
            else if (Fits(qStart, qGoal))
            {
                kind = OneWindow;
                Box(qStart, qGoal);
                Position(qGoal, out float gx, out float gz);
                FineBegin(qStart, qGoal, gx, gz, Leg());
                phase = Window;
            }
            else { kind = LongWay; phase = LongStart; }
        }

        /// <summary>Goes on with the query, expanding at most about <paramref name="steps"/> spans (taken off it; a coarse
        /// search is one step and may overdraw it); true when the query is over.</summary>
        public bool Step(ref int steps)
        {
            Forget();
            while (true)
            {
                switch (phase)
                {
                    case Done: return true;
                    case Window:
                    {
                        if (!FineRun(ref steps)) return false;
                        bool reached = fReached;
                        FineEnd();
                        if (kind == NoGoal) { phase = Done; break; }
                        if (reached) { reachedGoal = true; phase = Done; break; }
                        // (out of budget: the route so far, not a long search over it again)
                        phase = exhausted ? Done : LongStart;
                        break;
                    }
                    case LongStart:
                    {
                        if (steps <= 0) return false;
                        // A long route: the coarse graph's waypoints, then the fine search leg by leg. Replaces the route.
                        ulong s0 = qStart, g0 = qGoal;
                        if (NavKey.IsPatch(s0)) s0 = nav.Patch(NavKey.PatchId(s0))?.Anchor ?? NavKey.None;
                        if (NavKey.IsPatch(g0)) g0 = nav.Patch(NavKey.PatchId(g0))?.Anchor ?? NavKey.None;
                        int before = Expanded;
                        if (s0 == NavKey.None || g0 == NavKey.None || !Coarse(s0, g0)) { LongFailed(); break; }
                        steps -= Expanded - before;
                        // waypoints: the anchors and the goal itself
                        if (g0 != qGoal) AddWaypoint(qGoal);
                        routeCount = 0;
                        legCurrent = qStart; legNext = 0; legSpent = 0;
                        if (s0 != qStart)
                        {
                            Box(qStart, s0);
                            Position(s0, out float ax, out float az);
                            FineBegin(qStart, s0, ax, az, Leg());
                            legTarget = s0;
                            phase = AnchorLeg;
                        }
                        else phase = NextLeg;
                        break;
                    }
                    case AnchorLeg:
                    {
                        if (!FineRun(ref steps)) return false;
                        bool ok = fReached;
                        FineEnd();
                        if (!ok) { LongFailed(); break; }
                        legCurrent = legTarget;
                        phase = NextLeg;
                        break;
                    }
                    case NextLeg:
                    {
                        if (legNext >= waypointCount) { reachedGoal = true; phase = Done; break; }
                        if (steps <= 0) return false;
                        int j = legNext;
                        // (waypoints skipped in one leg stay inside its window: a way round to a near goal, such as a far
                        //  door of the building beside, leaves the box of the leg's two ends)
                        Column(legCurrent, out int wx0, out int wz0);
                        int wx1 = wx0, wz1 = wz0;
                        Cover(waypoints[j], ref wx0, ref wx1, ref wz0, ref wz1);
                        int span = Math.Max(16, nav.MaxWindow) - 2 * nav.Margin;
                        while (j + 1 < waypointCount)
                        {
                            int x0 = wx0, x1 = wx1, z0 = wz0, z1 = wz1;
                            Cover(waypoints[j + 1], ref x0, ref x1, ref z0, ref z1);
                            if (x1 - x0 >= span || z1 - z0 >= span) break;
                            wx0 = x0; wx1 = x1; wz0 = z0; wz1 = z1;
                            j++;
                        }
                        legTarget = waypoints[j]; legTo = j;
                        if (j == legNext) Box(legCurrent, legTarget);
                        else { boxX0 = wx0 - nav.Margin; boxX1 = wx1 + nav.Margin; boxZ0 = wz0 - nav.Margin; boxZ1 = wz1 + nav.Margin; }
                        Position(legTarget, out float tx, out float tz);
                        legBefore = Expanded;
                        FineBegin(legCurrent, legTarget, tx, tz, Leg());
                        phase = LegRun;
                        break;
                    }
                    case LegRun:
                    {
                        if (!FineRun(ref steps)) return false;
                        bool ok = fReached;
                        FineEnd();
                        legSpent += Expanded - legBefore;
                        if (!ok) { LongFailed(); break; }
                        legCurrent = legTarget; legNext = legTo + 1;
                        if (legSpent > nav.MaxRouteExpanded && legNext < waypointCount) { LongFailed(); break; }
                        phase = NextLeg;
                        break;
                    }
                    case FallbackRun:
                    {
                        if (!FineRun(ref steps)) return false;
                        FineEnd();
                        phase = Done;
                        break;
                    }
                }
            }
        }

        /// <summary>A long route that did not get there: one that fits a window keeps what it has; a long one with nothing
        /// routed goes as far toward the goal as the window goes.</summary>
        void LongFailed()
        {
            if (kind == LongWay && routeCount == 0)
            {
                Box(qStart, qGoal);
                Position(qGoal, out float gx, out float gz);
                FineBegin(qStart, qGoal, gx, gz, Leg());
                phase = FallbackRun;
                return;
            }
            phase = Done;
        }

        /// <summary>The query's route as corners and markers (call once <see cref="Step"/> says it is over).</summary>
        public PathStatus End(Span<Vector3> corners, Span<NavCornerLink> markers, out int count)
        {
            count = 0;
            if (none || routeCount == 0) return PathStatus.None;
            var status = reachedGoal ? PathStatus.Complete : PathStatus.Partial;
            Emit(qFrom, qTo, reachedGoal, corners, markers, ref count);
            return status;
        }

        void ClampBox(ulong start)
        {
            Position(start, out float ax, out float az);
            int sx = Col(ax, nav.Origin.X), sz = Col(az, nav.Origin.Y), max = Math.Max(16, nav.MaxWindow);
            boxX0 = Math.Max(boxX0, sx - max / 2); boxX1 = Math.Min(boxX1, sx + max / 2);
            boxZ0 = Math.Max(boxZ0, sz - max / 2); boxZ1 = Math.Min(boxZ1, sz + max / 2);
        }

        void AddWaypoint(ulong key)
        {
            if (waypointCount == waypoints.Length) Array.Resize(ref waypoints, waypointCount * 2);
            waypoints[waypointCount++] = key;
        }

        /// <summary>The coarse route from lattice span s to lattice span g into <see cref="waypoints"/> (crossings and link ends,
        /// then g).</summary>
        bool Coarse(ulong s, ulong g)
        {
            waypointCount = 0;
            if (!nav.GridOf(s, out var sg, out int ss) || !nav.GridOf(g, out var gg, out int gs)) return false;
            var sChunk = (LayeredNavChunk)sg; var gChunk = (LayeredNavChunk)gg;
            int sRegion = sChunk.Region[ss], gRegion = gChunk.Region[gs];
            Position(s, out float sx, out float sz);
            Position(g, out float gx, out float gz);
            var set = coarse;
            set.Begin();
            int root = set.Get(VirtualStart, out _);
            set.G[root] = 0; set.Parent[root] = -1;
            set.Push(root, NavCosts.Estimate(gx - sx, gz - sz, nav.Step));
            int found = -1, expanded = 0;
            while (set.Pop(out int slot))
            {
                if (set.Closed[slot] != 0) continue;
                set.Closed[slot] = 1;
                ulong key = set.Key[slot];
                if (key == VirtualGoal) { found = slot; break; }
                if (++expanded > nav.MaxCoarseExpanded || Expanded + expanded > limit) { exhausted |= Expanded + expanded > limit; break; }
                if (key == VirtualStart)
                {
                    for (int i = 0; i < sChunk.CoarseKeys.Length; i++)
                    {
                        if (sChunk.CoarseRegion[i] != sRegion) continue;
                        Position(NavKey.Plain(sChunk.CoarseKeys[i]), out float nx, out float nz);
                        CoarseRelax(slot, sChunk.CoarseKeys[i], NavCosts.Estimate(nx - sx, nz - sz, nav.Step), gx, gz);
                    }
                    if (sChunk == gChunk && sRegion == gRegion) CoarseRelax(slot, VirtualGoal, NavCosts.Estimate(gx - sx, gz - sz, nav.Step), gx, gz);
                    continue;
                }
                int x = NavKey.X(key), z = NavKey.Z(key);
                ulong type = key & NavKey.TypeMask;
                for (int side = 0; side < 2; side++)
                {
                    LayeredNavChunk c;
                    if (side == 0) c = nav.ChunkOfColumn(x, z);
                    else if (type == NavKey.CrossX) c = nav.ChunkOfColumn(x + 1, z);
                    else if (type == NavKey.CrossZ) c = nav.ChunkOfColumn(x, z + 1);
                    else break;
                    if (c == null) continue;
                    int at = c.CoarseIndex(key);
                    if (at < 0) continue;
                    for (int e = c.CoarseEdgeStart[at]; e < c.CoarseEdgeStart[at + 1]; e++)
                    {
                        ulong to = c.CoarseKeys[c.CoarseTo[e]];
                        if ((to & NavKey.TypeMask) == NavKey.LinkEnd && !LinkEdgeAllowed(c, at, c.CoarseTo[e])) continue;
                        CoarseRelax(slot, to, c.CoarseCost[e], gx, gz);
                    }
                    if (c == gChunk && c.CoarseRegion[at] == gRegion)
                    {
                        Position(NavKey.Plain(key), out float nx, out float nz);
                        CoarseRelax(slot, VirtualGoal, NavCosts.Estimate(gx - nx, gz - nz, nav.Step), gx, gz);
                    }
                }
            }
            Expanded += expanded;
            if (found < 0) return false;
            // waypoints, start to goal (the virtual start left out)
            int n = 0;
            for (int at = found; at >= 0 && set.Key[at] != VirtualStart; at = set.Parent[at]) n++;
            while (waypoints.Length < n + 2) Array.Resize(ref waypoints, waypoints.Length * 2);
            int k = n;
            for (int at = found; at >= 0 && set.Key[at] != VirtualStart; at = set.Parent[at])
                waypoints[--k] = set.Key[at] == VirtualGoal ? g : NavKey.Plain(set.Key[at]);
            waypointCount = n;
            return true;
        }

        /// <summary>Whether a coarse edge between two link ends may be taken: a baked link's kind must be allowed (a walk
        /// between two ends of different links always may).</summary>
        bool LinkEdgeAllowed(LayeredNavChunk c, int from, int to)
        {
            if ((c.CoarseKeys[from] & NavKey.TypeMask) != NavKey.LinkEnd) return true;
            ulong a = NavKey.Plain(c.CoarseKeys[from]), b = NavKey.Plain(c.CoarseKeys[to]);
            var baked = c.BakedLinks;
            bool any = false;
            for (int i = 0; i < baked.Length; i++)
            {
                ulong ea = SpanKeyIn(c, baked[i].A), eb = SpanKeyIn(c, baked[i].B);
                if (ea == a && eb == b || eb == a && ea == b && !baked[i].OneWay)
                {
                    if (NavLinkKinds.Allows(allowed, baked[i].Kind)) return true;
                    any = true;
                }
            }
            return !any;
        }

        ulong SpanKeyIn(LayeredNavChunk c, Vector3 p)
        {
            int s = LayeredNavChunkBuilder.SpanAt(c, p);
            if (s < 0) return NavKey.None;
            int gx = (int)MathF.Floor((p.X - nav.Origin.X) / nav.Step), gz = (int)MathF.Floor((p.Z - nav.Origin.Y) / nav.Step);
            return NavKey.Span(gx, gz, s - c.First(gx - c.X * nav.Columns, gz - c.Z * nav.Columns));
        }

        void CoarseRelax(int from, ulong key, int cost, float gx, float gz)
        {
            var set = coarse;
            int s = set.Get(key, out bool added);
            if (!added && set.Closed[s] != 0) return;
            int ng = set.G[from] + cost;
            if (!added && ng >= set.G[s]) return;
            set.G[s] = ng; set.Parent[s] = from;
            float x = gx, z = gz;
            if (key != VirtualGoal) Position(NavKey.Plain(key), out x, out z);
            set.Push(s, ng + NavCosts.Estimate(gx - x, gz - z, nav.Step));
        }

        /// <summary>Sets up A* from <paramref name="start"/> toward <paramref name="goal"/> (or, with none, toward the point)
        /// within the box, expanding at most <paramref name="budget"/> spans (<see cref="FineRun"/>, then <see cref="FineEnd"/>
        /// appends the route: to the goal, or to the expanded node nearest it).</summary>
        void FineBegin(ulong start, ulong goal, float gx, float gz, int budget)
        {
            var set = fine;
            set.Begin();
            goalX = gx; goalZ = gz; goalKey = goal;
            int root = set.Get(start, out _);
            set.G[root] = 0; set.Parent[root] = -1; set.Link[root] = -1; set.Via[root] = 0;
            Position(start, out float sx, out float sz);
            goalFloor = goal == NavKey.None ? float.NaN : FloorOf(goal);
            int h = NavCosts.Estimate(gx - sx, gz - sz, nav.Step);
            fBestH = h + OffFloor(start); fBest = root;
            set.Push(root, h);
            fReached = false; fExpanded = 0; fBudget = budget;
        }

        /// <summary>Expands up to <paramref name="steps"/> spans of the fine search (taken off it); true when it is over (the
        /// goal reached, the budget spent or nothing left to expand).</summary>
        bool FineRun(ref int steps)
        {
            var set = fine;
            while (true)
            {
                if (steps <= 0) return false;
                if (!set.Pop(out int slot)) return true;
                if (set.Closed[slot] != 0) continue;
                set.Closed[slot] = 1;
                ulong key = set.Key[slot];
                if (key == goalKey) { fBest = slot; fReached = true; return true; }
                if (++fExpanded > fBudget) { exhausted |= Expanded + fExpanded > limit - 1; return true; }
                steps--;
                Position(key, out float x, out float z);
                int h = NavCosts.Estimate(goalX - x, goalZ - z, nav.Step);
                if (h <= fBestH)
                {
                    h += OffFloor(key);
                    if (h < fBestH || h == fBestH && set.G[slot] < set.G[fBest]) { fBestH = h; fBest = slot; }
                }
                Expand(slot, key);
            }
        }

        /// <summary>What a span on another floor than the goal's counts as farther from it (the height between, as if walked):
        /// a route that cannot get to a spot in a room ends beside it in the room, not on the roof over it.</summary>
        int OffFloor(ulong key)
        {
            float d = MathF.Abs(FloorOf(key) - goalFloor);
            return d > 1.5f ? NavCosts.Estimate(d, 0, nav.Step) : 0;
        }

        /// <summary>Appends the fine search's route (a leg after the first starts where the last ended).</summary>
        void FineEnd()
        {
            var set = fine;
            // (the original counted the span that broke the budget too)
            Expanded += Math.Min(fExpanded, fBudget + 1);
            int best = fBest;
            int n = 0;
            for (int at = best; at >= 0; at = set.Parent[at]) n++;
            int skip = routeCount > 0 ? 1 : 0;
            while (routeKey.Length < routeCount + n)
            {
                int size = routeKey.Length * 2;
                Array.Resize(ref routeKey, size); Array.Resize(ref routeLink, size); Array.Resize(ref routeVia, size);
            }
            int end = routeCount + n - skip, k = end;
            for (int at = best; at >= 0; at = set.Parent[at])
            {
                if (--k < routeCount) break;
                routeKey[k] = set.Key[at]; routeLink[k] = set.Link[at]; routeVia[k] = set.Via[at];
            }
            routeCount = end;
        }

        void Expand(int slot, ulong key)
        {
            if (!nav.GridOf(key, out var grid, out int span)) return;
            bool patch = NavKey.IsPatch(key);
            int x, z, lx, lz, id = 0;
            if (patch) { id = NavKey.PatchId(key); x = lx = NavKey.PatchX(key); z = lz = NavKey.PatchZ(key); }
            else
            {
                x = NavKey.X(key); z = NavKey.Z(key);
                var c = (LayeredNavChunk)grid;
                lx = x - c.X * nav.Columns; lz = z - c.Z * nav.Columns;
            }
            ushort steps = grid.Steps[span];
            uint targets = Volatile.Read(ref grid.Targets[span]);
            for (int d = 0; d < 8; d++)
            {
                var kind = (NavStep)((steps >> (d * 2)) & 3);
                if (kind == NavStep.None) continue;
                if (kind == NavStep.Climb && !NavLinkKinds.Allows(allowed, NavLinkKind.Jump)) continue;
                if (kind == NavStep.Drop && !NavLinkKinds.Allows(allowed, NavLinkKind.Drop)) continue;
                int t = NavSpanGrid.Target(targets, d);
                if (t == NavSpanGrid.NoTarget) continue;
                int nx = x + NavSpanGrid.Dx[d], nz = z + NavSpanGrid.Dz[d];
                ulong next;
                if (patch)
                {
                    if ((uint)nx >= (uint)grid.Width || (uint)nz >= (uint)grid.Length) continue;
                    next = NavKey.Patch(id, nx, nz, t);
                }
                else
                {
                    if (nx < boxX0 || nx > boxX1 || nz < boxZ0 || nz > boxZ1) continue;
                    next = NavKey.Span(nx, nz, t);
                }
                Relax(slot, next, NavCosts.StepCost(d, kind), -1, (byte)kind);
            }
            if (!grid.HasLink(span) || !nav.LinkHead(key, out int entry)) return;
            for (; entry >= 0; entry = nav.NextEntry(entry))
            {
                int link = entry >> 1;
                if (nav.LinkState(link) != Enabled) continue;
                ref readonly var l = ref nav.LinkRef(link);
                if ((entry & 1) == 1 && l.OneWay || !NavLinkKinds.Allows(allowed, l.Kind)) continue;
                ulong other = nav.EndOf(entry ^ 1);
                if (other == NavKey.None) continue;
                if (!NavKey.IsPatch(other))
                {
                    int ox = NavKey.X(other), oz = NavKey.Z(other);
                    if ((ox < boxX0 || ox > boxX1 || oz < boxZ0 || oz > boxZ1) && other != goalKey) continue;
                }
                Relax(slot, other, nav.LinkCost(link), link, 0);
            }
        }

        void Relax(int from, ulong key, int cost, int link, byte via)
        {
            var set = fine;
            int s = set.Get(key, out bool added);
            if (!added && set.Closed[s] != 0) return;
            int ng = set.G[from] + cost;
            if (!added && ng >= set.G[s]) return;
            set.G[s] = ng; set.Parent[s] = from; set.Link[s] = link; set.Via[s] = via;
            Position(key, out float x, out float z);
            set.Push(s, ng + NavCosts.Estimate(goalX - x, goalZ - z, nav.Step));
        }

        // ---- corners

        bool Special(int i) => routeLink[i] >= 0 || routeVia[i] is (byte)NavStep.Climb or (byte)NavStep.Drop;

        NavCornerLink Marker(int i)
        {
            if (routeLink[i] >= 0)
            {
                ref readonly var l = ref nav.LinkRef(routeLink[i]);
                return new NavCornerLink(routeLink[i], l.Kind, l.Payload);
            }
            return routeVia[i] == (byte)NavStep.Climb ? new NavCornerLink(-1, NavLinkKind.Jump, 0)
                 : routeVia[i] == (byte)NavStep.Drop ? new NavCornerLink(-1, NavLinkKind.Drop, 0) : NavCornerLink.None;
        }

        Vector3 Corner(ulong key)
        {
            Position(key, out float x, out float z);
            return new Vector3(x, FloorOf(key), z);
        }

        void Emit(Vector3 from, Vector3 to, bool complete, Span<Vector3> corners, Span<NavCornerLink> markers, ref int count)
        {
            int n = routeCount;
            if (corners.Length == 0) return;
            int anchor = 0;
            if (n > 1 && Special(1)) Put(Corner(routeKey[0]), Marker(1), corners, markers, ref count);
            while (anchor < n - 1 && count < corners.Length)
            {
                int pick = anchor + 1;
                if (!Special(anchor + 1) && nav.Smooth)
                {
                    int limit = anchor + 1;
                    while (limit + 1 < n && !Special(limit + 1) && limit - anchor < 64) limit++;
                    for (int j = anchor + 2; j <= limit; j++)
                    {
                        if (!Clear(routeKey[anchor], routeKey[j])) break;
                        pick = j;
                    }
                }
                var marker = pick + 1 < n ? Marker(pick + 1) : NavCornerLink.None;
                Vector3 at = Corner(routeKey[pick]);
                if (pick == n - 1 && complete) at = new Vector3(to.X, at.Y, to.Z);
                Put(at, marker, corners, markers, ref count);
                anchor = pick;
            }
        }

        static void Put(Vector3 at, NavCornerLink marker, Span<Vector3> corners, Span<NavCornerLink> markers, ref int count)
        {
            if (count >= corners.Length) return;
            if (count < markers.Length) markers[count] = marker;
            corners[count++] = at;
        }

        // ---- straight lines over spans

        bool Start(ulong key, out Cursor c)
        {
            c = default;
            if (!nav.GridOf(key, out c.Grid, out c.Span)) return false;
            if (NavKey.IsPatch(key)) { c.PatchId = NavKey.PatchId(key); c.X = NavKey.PatchX(key); c.Z = NavKey.PatchZ(key); }
            else { c.X = NavKey.X(key); c.Z = NavKey.Z(key); }
            return true;
        }

        /// <summary>Moves a cursor one column in straight direction d along a walk; false where there is none.</summary>
        bool Move(ref Cursor c, int d)
        {
            var grid = c.Grid;
            if ((NavStep)((grid.Steps[c.Span] >> (d * 2)) & 3) != NavStep.Walk) return false;
            int t = NavSpanGrid.Target(Volatile.Read(ref grid.Targets[c.Span]), d);
            if (t == NavSpanGrid.NoTarget) return false;
            int nx = c.X + NavSpanGrid.Dx[d], nz = c.Z + NavSpanGrid.Dz[d];
            if (c.PatchId != 0)
            {
                c.Span = grid.First(nx, nz) + t;
            }
            else
            {
                var chunk = Chunk(nx, nz);
                if (chunk == null) return false;
                c.Grid = chunk;
                c.Span = chunk.First(nx - chunk.X * nav.Columns, nz - chunk.Z * nav.Columns) + t;
            }
            c.X = nx; c.Z = nz;
            return true;
        }

        /// <summary>Whether a body walks straight from node a to node b on one layer, <see cref="Clearance"/> to each side.</summary>
        bool Clear(ulong a, ulong b)
        {
            if (NavKey.IsPatch(a) != NavKey.IsPatch(b) || NavKey.IsPatch(a) && NavKey.PatchId(a) != NavKey.PatchId(b)) return false;
            if (!Start(a, out var c)) return false;
            float ax = c.X + .5f, az = c.Z + .5f, bx, bz;
            if (NavKey.IsPatch(b)) { bx = NavKey.PatchX(b) + .5f; bz = NavKey.PatchZ(b) + .5f; }
            else { bx = NavKey.X(b) + .5f; bz = NavKey.Z(b) + .5f; }
            if (!Trace(ref c, ax, az, bx, bz) || !Same(c, b)) return false;
            float dx = bx - ax, dz = bz - az, len = MathF.Sqrt(dx * dx + dz * dz), off = nav.Clearance / nav.Step;
            if (off <= 0 || len < 1e-4f) return true;
            float nx = -dz / len * off, nz = dx / len * off;
            float hb = FloorOf(b);
            return Side(a, ax + nx, az + nz, bx + nx, bz + nz, hb) && Side(a, ax - nx, az - nz, bx - nx, bz - nz, hb);
        }

        bool Same(in Cursor c, ulong key) => NavKey.IsPatch(key)
            ? c.PatchId == NavKey.PatchId(key) && c.X == NavKey.PatchX(key) && c.Z == NavKey.PatchZ(key) && c.Span - c.Grid.First(c.X, c.Z) == NavKey.Ordinal(key)
            : c.PatchId == 0 && c.X == NavKey.X(key) && c.Z == NavKey.Z(key) && c.Span == SpanIndex(key);

        int SpanIndex(ulong key) => nav.GridOf(key, out _, out int s) ? s : -1;

        /// <summary>A line beside the main one: it starts on the span at the start's height in its own column (a walk from
        /// the start's) and must end within a metre of the end's floor.</summary>
        bool Side(ulong a, float ax, float az, float bx, float bz, float hb)
        {
            if (!Start(a, out var c)) return false;
            int sx = (int)MathF.Floor(ax), sz = (int)MathF.Floor(az);
            if (sx != c.X || sz != c.Z)
            {
                // step into the side column the way a body would
                int ddx = Math.Sign(sx - c.X), ddz = Math.Sign(sz - c.Z);
                if (ddx != 0 && !Move(ref c, ddx > 0 ? 0 : 4)) return false;
                if (ddz != 0 && !Move(ref c, ddz > 0 ? 2 : 6)) return false;
                if (c.X != sx || c.Z != sz) return false;
            }
            if (!Trace(ref c, ax, az, bx, bz)) return false;
            return MathF.Abs(c.Grid.Floor(c.Span) - hb) <= 1;
        }

        /// <summary>Walks a cursor along the segment (column units) through every column it crosses.</summary>
        bool Trace(ref Cursor c, float ax, float az, float bx, float bz)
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
                if (x == ex && z == ez) return true;
                if (tMaxX < tMaxZ) { tMaxX += tDeltaX; x += stepX; if (!Move(ref c, stepX > 0 ? 0 : 4)) return false; }
                else { tMaxZ += tDeltaZ; z += stepZ; if (!Move(ref c, stepZ > 0 ? 2 : 6)) return false; }
            }
            return false;
        }

        public bool Walkable(Vector3 from, Vector3 to)
        {
            Forget();
            ulong a = Locate(from, 0);
            if (a == NavKey.None) return false;
            if (!Start(a, out var c)) return false;
            float ox = c.PatchId != 0 ? c.Grid.Min.X : nav.Origin.X, oz = c.PatchId != 0 ? c.Grid.Min.Y : nav.Origin.Y;
            float ax = (from.X - ox) / nav.Step, az = (from.Z - oz) / nav.Step, bx = (to.X - ox) / nav.Step, bz = (to.Z - oz) / nav.Step;
            if (MathF.Abs(bx - ax) > nav.MaxWindow || MathF.Abs(bz - az) > nav.MaxWindow) return false;
            if (!Trace(ref c, ax, az, bx, bz) || MathF.Abs(c.Grid.Floor(c.Span) - to.Y) > 1.5f) return false;
            float dx = bx - ax, dz = bz - az, len = MathF.Sqrt(dx * dx + dz * dz), off = nav.Clearance / nav.Step;
            if (off <= 0 || len < 1e-4f) return true;
            float nx = -dz / len * off, nz = dx / len * off;
            return Side(a, ax + nx, az + nz, bx + nx, bz + nz, to.Y) && Side(a, ax - nx, az - nz, bx - nx, bz - nz, to.Y);
        }
    }
}

/// <summary>A map from node keys to ints that one thread writes (under the world's lock) while any number read without
/// locking: open addressing with linear probing over arrays that are swapped whole when they grow or are cleaned of
/// removed keys. Reading allocates nothing.</summary>
sealed class KeyIndex
{
    sealed class Table(int size)
    {
        public readonly ulong[] Keys = CreateKeys(size);
        public readonly int[] Values = new int[size];
        static ulong[] CreateKeys(int size) { var k = new ulong[size]; Array.Fill(k, Empty); return k; }
    }

    const ulong Empty = ulong.MaxValue, Removed = ulong.MaxValue - 1;
    Table table = new(256);
    int used, removed;

    static int Hash(ulong key, int mask) => (int)((key * 0x9E3779B97F4A7C15UL) >> 40) & mask;

    public bool TryGet(ulong key, out int value)
    {
        var t = Volatile.Read(ref table);
        int mask = t.Keys.Length - 1;
        for (int i = Hash(key, mask), n = 0; n <= mask; i = (i + 1) & mask, n++)
        {
            ulong k = Volatile.Read(ref t.Keys[i]);
            if (k == key) { value = t.Values[i]; return true; }
            if (k == Empty) break;
        }
        value = -1;
        return false;
    }

    public void Set(ulong key, int value)
    {
        var t = table;
        int mask = t.Keys.Length - 1, free = -1;
        for (int i = Hash(key, mask), n = 0; n <= mask; i = (i + 1) & mask, n++)
        {
            ulong k = t.Keys[i];
            if (k == key) { Volatile.Write(ref t.Values[i], value); return; }
            if (k == Removed && free < 0) free = i;
            if (k == Empty) { if (free < 0) free = i; break; }
        }
        if ((used + removed + 1) * 2 > t.Keys.Length || free < 0)
        {
            Rebuild(used + 1);
            Set(key, value);
            return;
        }
        if (t.Keys[free] == Removed) removed--;
        t.Values[free] = value;
        Volatile.Write(ref t.Keys[free], key);
        used++;
    }

    public void Remove(ulong key)
    {
        var t = table;
        int mask = t.Keys.Length - 1;
        for (int i = Hash(key, mask), n = 0; n <= mask; i = (i + 1) & mask, n++)
        {
            ulong k = t.Keys[i];
            if (k == key) { Volatile.Write(ref t.Keys[i], Removed); used--; removed++; return; }
            if (k == Empty) return;
        }
    }

    void Rebuild(int need)
    {
        var old = table;
        int size = old.Keys.Length;
        while (need * 4 > size) size *= 2;
        var t = new Table(size);
        int mask = size - 1;
        for (int i = 0; i < old.Keys.Length; i++)
        {
            ulong k = old.Keys[i];
            if (k == Empty || k == Removed) continue;
            int j = Hash(k, mask);
            while (t.Keys[j] != Empty) j = (j + 1) & mask;
            t.Keys[j] = k; t.Values[j] = old.Values[i];
        }
        removed = 0;
        Volatile.Write(ref table, t);
    }
}
