using System;
using System.Collections.Generic;
using System.Numerics;
using RangeWorkers = CodexEngine.Runtime.RangeWorkers;
using CollisionWorld = CodexEngine.Runtime.CollisionWorld;
using J = CodexEngine.Runtime;

namespace CodexEngine.Navigation;

/// <summary>Sets the <see cref="NavSpanFlags"/> of one baked column's spans (lowest first; <see cref="LayeredSpan.Flags"/>
/// holds the default guess on entry) from its centre in the world. Runs on worker threads.</summary>
public delegate void NavColumnFlags(Vector3 center, Span<LayeredSpan> spans);

/// <summary>What a <see cref="LayeredNavChunkBuilder"/> bakes: the lattice, the one body class, the scenery's extent.</summary>
public sealed class LayeredNavChunkSettings
{
    /// <summary>Columns along a chunk's side (320 at 0.6 m makes a 192 m city cell).</summary>
    public int Columns = 320;
    /// <summary>Column size, metres.</summary>
    public float Step = .6f;
    /// <summary>World x and z of chunk (0, 0)'s lower corner.</summary>
    public Vector2 Origin;
    /// <summary>The body routes are for: standing height, radius, highest step walked.</summary>
    public NavigationBody Body = new(1.8f, .35f, .35f);
    /// <summary>Vertical extent of the scenery.</summary>
    public float Bottom = -30, Top = 150;
    /// <summary>Collision layers of walkable and blocking scenery.</summary>
    public int WalkLayers = 1;
    /// <summary>Highest rise a body vaults (a <see cref="NavStep.Climb"/>); higher walls need a link (a ladder).</summary>
    public float MantleHeight = 1.1f;
    /// <summary>Deepest drop off a ledge (a one-way <see cref="NavStep.Drop"/>); zero bakes none.</summary>
    public float DropHeight = 3;
    public float Skin = .035f, MinNormal = .66f, SoleRise = .22f;
    /// <summary>Closed colliders: a floor inside one is solid, not a span.</summary>
    public IReadOnlySet<J.Collider> Watertight;
    /// <summary>Sets each column's span flags; without it a span under the sky is <see cref="NavSpanFlags.Surface"/> (the
    /// lowest) or <see cref="NavSpanFlags.Roof"/>, and one under a ceiling <see cref="NavSpanFlags.Indoor"/>.</summary>
    public NavColumnFlags Flags;
    /// <summary>A diagonal walk needs both of its sides (the two straight legs round the corner) walked to the same span
    /// first, then its own sweep. False tests the diagonal's sweep alone: a passage under two columns wide that runs at an
    /// angle to the lattice (a sewer's walkway at 45 degrees) is then a chain of diagonal walks instead of no walk at all;
    /// it costs a sweep more where a side is blocked.</summary>
    public bool DiagonalsNeedSides = true;
    /// <summary>Longest stretch of a border (columns) one coarse crossing stands for.</summary>
    public int MaxCrossing = 64;
}

/// <summary>Step and link costs shared by the bake's coarse graph and the search: 10 per column walked straight.</summary>
internal static class NavCosts
{
    public const int Straight = 10, Diagonal = 14, Climb = 30, Drop = 10;

    public static int StepCost(int direction, NavStep step) =>
        ((direction & 1) == 0 ? Straight : Diagonal) + (step == NavStep.Climb ? Climb : step == NavStep.Drop ? Drop : 0);

    /// <summary>A link's cost in cost units: its <see cref="NavLink.Cost"/>, at least the ends' horizontal distance.</summary>
    public static int LinkCost(in NavLink link, float step)
    {
        float flat = MathF.Sqrt((link.B.X - link.A.X) * (link.B.X - link.A.X) + (link.B.Z - link.A.Z) * (link.B.Z - link.A.Z));
        return Math.Max(1, (int)MathF.Ceiling(Math.Max(link.Cost, flat) / step * Straight));
    }

    /// <summary>A lower bound of the walk between two ground points (octile, metres to units).</summary>
    public static int Estimate(float dx, float dz, float step)
    {
        dx = MathF.Abs(dx); dz = MathF.Abs(dz);
        float d = dx > dz ? Diagonal * dz + Straight * (dx - dz) : Diagonal * dx + Straight * (dz - dx);
        return (int)(d / step);
    }
}

/// <summary>
/// Bakes <see cref="LayeredNavChunk"/>s from a collision world with the column and link tests of
/// <see cref="LayeredNavigationBuilder"/>: vertical rays find each column's floors, body sweeps test standing room and
/// every step. A chunk bakes its columns and a ring of its neighbours' (so its border steps match theirs), its links'
/// ends, and its part of the coarse graph: one node per stretch of a border crossed on one layer and per link end, with
/// the walking cost between every pair (a Dijkstra from each). Columns, steps and the coarse costs run on the given
/// <see cref="RangeWorkers"/>; each item writes only its own result, so the chunk is the same on any number of threads.
/// Queries only read the world: nothing may change it while a bake runs.
/// </summary>
public sealed partial class LayeredNavChunkBuilder : IDisposable
{
    readonly LayeredNavigationBuilder core;
    readonly LayeredNavChunkSettings settings;
    readonly int reach, drop;

    public LayeredNavChunkBuilder(CollisionWorld world, LayeredNavChunkSettings settings)
    {
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        if (settings.Columns < 2 || !(settings.Step > 0)) throw new ArgumentException("Chunk columns and step must be positive.");
        core = new LayeredNavigationBuilder(world, new LayeredNavigationBuildSettings
        {
            Width = 1, Length = 1, CellSize = settings.Step, Origin = new Vector3(settings.Origin.X, 0, settings.Origin.Y),
            Profiles = [settings.Body], Bottom = settings.Bottom, Top = settings.Top, WalkLayers = settings.WalkLayers,
            Watertight = settings.Watertight, Skin = settings.Skin, MinNormal = settings.MinNormal,
            MantleHeight = settings.MantleHeight, SoleRise = settings.SoleRise, DropHeight = settings.DropHeight,
        });
        reach = (int)MathF.Round(Math.Max(settings.MantleHeight, settings.Body.Step) * 100);
        drop = (int)MathF.Round(settings.DropHeight * 100);
    }

    public LayeredNavChunkSettings Settings => settings;
    public void Dispose() => core?.Dispose();

    static void Run(RangeWorkers workers, int count, Action<int, int> body)
    {
        if (workers == null) body(0, count);
        else workers.Run(count, 1, body);
    }

    /// <summary>Bakes chunk (<paramref name="chunkX"/>, <paramref name="chunkZ"/>) with its <paramref name="links"/> (ladders,
    /// manholes: both ends inside the chunk; ends that are not join no coarse node but still route).</summary>
    public LayeredNavChunk Build(int chunkX, int chunkZ, ReadOnlySpan<NavLink> links = default, RangeWorkers workers = null)
    {
        int C = settings.Columns, E = C + 2, x0 = chunkX * C - 1, z0 = chunkZ * C - 1;
        var bakedLinks = links.ToArray();

        // 1. Columns of the chunk and the ring round it.
        var columns = new LayeredNavigationBuilder.Node[E * E][];
        Run(workers, E * E, (a, b) =>
        {
            for (int i = a; i < b; i++)
            {
                var col = core.BakeSpans(core.Center(x0 + i % E, z0 + i / E, 0));
                if (col.Length > NavSpanGrid.MaxSpansPerColumn) col = col[..NavSpanGrid.MaxSpansPerColumn];
                columns[i] = col;
            }
        });
        var start = new int[E * E + 1];
        for (int i = 0; i < E * E; i++) start[i + 1] = start[i] + columns[i].Length;
        int total = start[E * E];
        var heights = new short[total];
        var nodes = new LayeredNavigationBuilder.Node[total];
        for (int i = 0, s = 0; i < E * E; i++)
            foreach (var n in columns[i]) { nodes[s] = n; heights[s++] = (short)Math.Clamp(MathF.Round(n.Floor * 100), short.MinValue, short.MaxValue); }
        var steps = new ushort[total];
        var ext = new Ext(this, E, x0, z0, start, heights, nodes, steps);

        // 2. Straight steps over the whole ring (crossings and diagonals read them), forward then back.
        Run(workers, E * E, (a, b) => { for (int i = a; i < b; i++) ext.Straight(i, true); });
        Run(workers, E * E, (a, b) => { for (int i = a; i < b; i++) ext.Straight(i, false); });
        // 3. Drops and diagonals of the chunk's own columns.
        var extra = new ushort[total];
        Run(workers, C * C, (a, b) => { for (int i = a; i < b; i++) ext.Extra((i / C + 1) * E + i % C + 1, extra); });
        for (int i = 0; i < total; i++) steps[i] |= extra[i];

        // 4. The chunk's own spans, flagged.
        var counts = new byte[C * C];
        int own = 0;
        for (int z = 0; z < C; z++)
            for (int x = 0; x < C; x++) { int e = (z + 1) * E + x + 1; counts[z * C + x] = (byte)(start[e + 1] - start[e]); own += counts[z * C + x]; }
        var ownHeights = new short[own];
        var ownFlags = new byte[own];
        var ownSteps = new ushort[own];
        var ownStart = new int[C * C + 1];
        for (int i = 0; i < C * C; i++) ownStart[i + 1] = ownStart[i] + counts[i];
        Run(workers, C * C, (a, b) =>
        {
            var spans = new LayeredSpan[NavSpanGrid.MaxSpansPerColumn];
            for (int i = a; i < b; i++)
            {
                int e = (i / C + 1) * E + i % C + 1, n = start[e + 1] - start[e];
                for (int k = 0; k < n; k++)
                {
                    var node = nodes[start[e] + k];
                    var flags = float.IsPositiveInfinity(node.Ceiling) ? (k == 0 ? NavSpanFlags.Surface : NavSpanFlags.Roof) : NavSpanFlags.Indoor;
                    spans[k] = new LayeredSpan(node.Floor, node.Ceiling, node.Fits, (byte)flags);
                }
                settings.Flags?.Invoke(core.Center(x0 + e % E, z0 + e / E, 0), spans.AsSpan(0, n));
                for (int k = 0; k < n; k++)
                {
                    ownHeights[ownStart[i] + k] = heights[start[e] + k];
                    ownFlags[ownStart[i] + k] = spans[k].Flags;
                    ownSteps[ownStart[i] + k] = steps[start[e] + k];
                }
            }
        });
        var chunk = new LayeredNavChunk();
        chunk.Init(chunkX, chunkZ, C, settings.Step, settings.Origin, reach, drop);
        chunk.SetBaked(counts, ownHeights, ownFlags, ownSteps);
        chunk.LabelRegions(new int[own]);
        chunk.BakedLinks = bakedLinks;

        // 5. The coarse graph: border crossings and link ends, and the cost between each pair.
        Coarse(chunk, ext, workers);
        return chunk;
    }

    /// <summary>The chunk and its ring as flat arrays during a bake.</summary>
    sealed class Ext(LayeredNavChunkBuilder owner, int e, int x0, int z0, int[] start, short[] heights, LayeredNavigationBuilder.Node[] nodes, ushort[] steps)
    {
        public readonly int E = e, X0 = x0, Z0 = z0;
        public readonly int[] Start = start;
        public readonly short[] Heights = heights;
        public readonly ushort[] Steps = steps;

        public ReadOnlySpan<short> Column(int c) => Heights.AsSpan(Start[c], Start[c + 1] - Start[c]);
        public NavStep Kind(int span, int d) => (NavStep)((Steps[span] >> (d * 2)) & 3);
        Vector3 Center(int c, float y) => owner.core.Center(X0 + c % E, Z0 + c / E, y);

        /// <summary>The neighbour of ring column c in direction d, -1 outside the ring.</summary>
        public int Neighbour(int c, int d)
        {
            int x = c % E + NavSpanGrid.Dx[d], z = c / E + NavSpanGrid.Dz[d];
            return (uint)x < (uint)E && (uint)z < (uint)E ? z * E + x : -1;
        }

        NavStep Walk(int a, int ca, int b, int cb)
        {
            var link = owner.core.Connect(nodes[a], nodes[b], Center(ca, nodes[a].Floor), Center(cb, nodes[b].Floor), 0);
            return (link.Mask & 1) == 0 ? NavStep.None : (link.Climb & 1) != 0 ? NavStep.Climb : NavStep.Walk;
        }

        /// <summary>Walks and vaults of column c's spans: +x and +z forward; -x and -z back, reusing the forward test of the
        /// same pair.</summary>
        public void Straight(int c, bool forward)
        {
            for (int d = forward ? 0 : 4; d < (forward ? 4 : 8); d += 2)
            {
                int c2 = Neighbour(c, d);
                if (c2 < 0) continue;
                for (int a = Start[c]; a < Start[c + 1]; a++)
                {
                    int t = NavSpanGrid.ResolveWalk(Heights[a], Column(c2), owner.reach);
                    if (t < 0) continue;
                    int b = Start[c2] + t;
                    NavStep kind;
                    if (!forward && NavSpanGrid.ResolveWalk(Heights[b], Column(c), owner.reach) == a - Start[c])
                        kind = Kind(b, d - 4); // the forward test of this pair
                    else kind = Walk(a, c, b, c2);
                    if (kind != NavStep.None) Steps[a] |= (ushort)((int)kind << (d * 2));
                }
            }
        }

        /// <summary>Drops (straight directions with no walk) and diagonal walks of column c, into <paramref name="extra"/>.</summary>
        public void Extra(int c, ushort[] extra)
        {
            var core = owner.core;
            for (int a = Start[c]; a < Start[c + 1]; a++)
            {
                ushort bits = 0;
                for (int d = 0; d < 8; d++)
                {
                    int c2 = Neighbour(c, d);
                    if (c2 < 0) continue;
                    if ((d & 1) == 0)
                    {
                        if (owner.drop == 0 || Kind(a, d) != NavStep.None) continue;
                        int t = NavSpanGrid.ResolveDrop(Heights[a], Column(c2), owner.drop);
                        if (t < 0) continue;
                        if ((core.DropMask(nodes[a], nodes[Start[c2] + t], Center(c, 0), Center(c2, 0), 0) & 1) != 0)
                            bits |= (ushort)((int)NavStep.Drop << (d * 2));
                    }
                    else
                    {
                        int t = NavSpanGrid.ResolveWalk(Heights[a], Column(c2), owner.reach);
                        if (t < 0) continue;
                        int b = Start[c2] + t;
                        int dX = NavSpanGrid.Dx[d] > 0 ? 0 : 4, dZ = NavSpanGrid.Dz[d] > 0 ? 2 : 6;
                        if (owner.settings.DiagonalsNeedSides && (!Leg(c, a, dX, dZ, b) || !Leg(c, a, dZ, dX, b))) continue;
                        if (Walk(a, c, b, c2) == NavStep.Walk) bits |= (ushort)((int)NavStep.Walk << (d * 2));
                    }
                }
                extra[a] = bits;
            }
        }

        bool Leg(int c, int a, int first, int second, int target)
        {
            if (Kind(a, first) != NavStep.Walk) return false;
            int cs = Neighbour(c, first);
            int t = NavSpanGrid.ResolveWalk(Heights[a], Column(cs), owner.reach);
            if (t < 0) return false;
            int side = Start[cs] + t;
            if (Kind(side, second) != NavStep.Walk) return false;
            int c2 = Neighbour(cs, second);
            int t2 = NavSpanGrid.ResolveWalk(Heights[side], Column(c2), owner.reach);
            return t2 >= 0 && Start[c2] + t2 == target;
        }

        /// <summary>Whether lower span l (ring column cl) and the span it faces in column cu are joined: a walk or vault
        /// either way. Gives the upper span.</summary>
        public bool Crossing(int l, int cl, int cu, int up, out int u)
        {
            u = -1;
            int t = NavSpanGrid.ResolveWalk(Heights[l], Column(cu), owner.reach);
            if (t < 0) return false;
            u = Start[cu] + t;
            if (Kind(l, up) is NavStep.Walk or NavStep.Climb) return true;
            int down = (up + 4) & 7;
            return Kind(u, down) is NavStep.Walk or NavStep.Climb &&
                   NavSpanGrid.ResolveWalk(Heights[u], Column(cl), owner.reach) == l - Start[cl];
        }
    }

    // ---- coarse graph

    readonly struct CoarseNode(ulong key, short height, int span)
    {
        public readonly ulong Key = key;
        public readonly short Height = height;
        /// <summary>The chunk's own span the node stands on (or faces, across its border).</summary>
        public readonly int Span = span;
    }

    void Coarse(LayeredNavChunk chunk, Ext ext, RangeWorkers workers)
    {
        int C = settings.Columns, E = ext.E;
        var found = new List<CoarseNode>();
        int Own(int extSpan, int c) => chunk.First(c % E - 1, c / E - 1) + extSpan - ext.Start[c];
        // Crossings: along each border, runs of joined pairs on one layer, cut every MaxCrossing columns.
        for (int side = 0; side < 4; side++)
        {
            bool alongZ = side < 2; // east, west borders cross along x; north, south along z
            int up = alongZ ? 0 : 2, along = alongZ ? 2 : 0;
            // ring coordinates of the lower column at index 0 of the border
            int lowerX = side == 0 ? C : side == 1 ? 0 : 1, lowerZ = side == 2 ? C : side == 3 ? 0 : 1;
            bool lowerOwn = side is 0 or 2;
            var runs = new List<(int Last, int Length, List<(int L, int U)> Members)>();
            var next = new List<(int Last, int Length, List<(int L, int U)> Members)>();
            for (int i = 0; i < C; i++)
            {
                int cl = alongZ ? (lowerZ + i) * E + lowerX : lowerZ * E + lowerX + i;
                int cu = ext.Neighbour(cl, up);
                next.Clear();
                for (int l = ext.Start[cl]; l < ext.Start[cl + 1]; l++)
                {
                    if (!ext.Crossing(l, cl, cu, up, out int u)) continue;
                    int run = -1;
                    for (int r = 0; r < runs.Count && run < 0; r++)
                    {
                        if (runs[r].Length >= settings.MaxCrossing || ext.Kind(runs[r].Last, along) != NavStep.Walk) continue;
                        if (NavSpanGrid.ResolveWalk(ext.Heights[runs[r].Last], ext.Column(cl), reach) == l - ext.Start[cl]) run = r;
                    }
                    if (run >= 0)
                    {
                        var (_, length, members) = runs[run];
                        members.Add((l, u));
                        next.Add((l, length + 1, members));
                        runs.RemoveAt(run);
                    }
                    else next.Add((l, 1, [(l, u)]));
                }
                foreach (var r in runs) AddCrossing(r.Members);
                (runs, next) = (next, runs);
            }
            foreach (var r in runs) AddCrossing(r.Members);

            void AddCrossing(List<(int L, int U)> members)
            {
                var (l, u) = members[(members.Count - 1) / 2];
                int cl = ColumnOf(ext, l), cu = ColumnOf(ext, u);
                ulong key = NavKey.Span(ext.X0 + cl % E, ext.Z0 + cl / E, l - ext.Start[cl]) | (alongZ ? NavKey.CrossX : NavKey.CrossZ);
                found.Add(new CoarseNode(key, ext.Heights[l], lowerOwn ? Own(l, cl) : Own(u, cu)));
            }
        }
        // Link ends inside the chunk.
        var linkEnds = new (int A, int B)[chunk.BakedLinks.Length];
        for (int i = 0; i < chunk.BakedLinks.Length; i++)
        {
            ref var link = ref chunk.BakedLinks[i];
            int a = SpanAt(chunk, link.A), b = SpanAt(chunk, link.B);
            linkEnds[i] = (a, b);
            if (a < 0 || b < 0) continue;
            found.Add(new CoarseNode(EndKey(chunk, a), chunk.Height[a], a));
            found.Add(new CoarseNode(EndKey(chunk, b), chunk.Height[b], b));
        }
        found.Sort((p, q) => p.Key.CompareTo(q.Key));
        for (int i = found.Count - 1; i > 0; i--) if (found[i].Key == found[i - 1].Key) found.RemoveAt(i);
        int n = found.Count;
        chunk.CoarseKeys = new ulong[n]; chunk.CoarseHeight = new short[n]; chunk.CoarseRegion = new ushort[n];
        var firstAt = new Dictionary<int, int>();
        var nextAt = new int[n];
        for (int i = 0; i < n; i++)
        {
            chunk.CoarseKeys[i] = found[i].Key; chunk.CoarseHeight[i] = found[i].Height; chunk.CoarseRegion[i] = chunk.Region[found[i].Span];
            nextAt[i] = firstAt.TryGetValue(found[i].Span, out int f) ? f : -1;
            firstAt[found[i].Span] = i;
        }
        // A Dijkstra over the chunk from each node.
        var rows = new List<(int To, int Cost)>[n];
        // (each span's steps as the spans they lead to and their costs, end to end: target << 6 | cost)
        int spanCount = chunk.SpanCount;
        if (wayStart == null || wayStart.Length < spanCount + 1) { wayStart = new int[spanCount + 1]; ways = new int[spanCount * 8]; coarseOf = new int[spanCount]; }
        int[] starts = wayStart, steps = ways, coarseAt = coarseOf;
        int count = 0;
        for (int z = 0; z < C; z++)
            for (int x = 0; x < C; x++)
                for (int sp = chunk.First(x, z), e = chunk.End(x, z); sp < e; sp++)
                {
                    starts[sp] = count;
                    ushort stepBits = chunk.Steps[sp];
                    if (stepBits == 0) continue;
                    uint targets = chunk.Targets[sp];
                    for (int d = 0; d < 8; d++)
                    {
                        var kind = (NavStep)((stepBits >> (d * 2)) & 3);
                        if (kind == NavStep.None) continue;
                        int t = NavSpanGrid.Target(targets, d);
                        if (t == NavSpanGrid.NoTarget) continue;
                        int nx = x + NavSpanGrid.Dx[d], nz = z + NavSpanGrid.Dz[d];
                        if ((uint)nx >= (uint)C || (uint)nz >= (uint)C) continue;
                        steps[count++] = chunk.First(nx, nz) + t << 6 | NavCosts.StepCost(d, kind);
                    }
                }
        starts[spanCount] = count;
        Array.Fill(coarseAt, -1, 0, spanCount);
        foreach (var (sp, first) in firstAt) coarseAt[sp] = first;
        Run(workers, n, (a, b) =>
        {
            var dist = distances;
            if (dist == null || dist.Length < chunk.SpanCount) distances = dist = new int[chunk.SpanCount];
            var queue = waves ??= new Waves();
            for (int s = a; s < b; s++)
            {
                Array.Fill(dist, int.MaxValue, 0, chunk.SpanCount);
                var row = new List<(int, int)>();
                int source = found[s].Span, left = n - 1;
                dist[source] = 0; queue.Clear(); queue.Add(source, 0);
                // (done once every other node is reached: what lies past the last of them is nobody's cost)
                while (left > 0 && queue.Next(out int span, out int g))
                {
                    if (g != dist[span]) continue;
                    for (int ci = coarseAt[span]; ci >= 0; ci = nextAt[ci]) if (ci != s) { row.Add((ci, g)); left--; }
                    for (int w = starts[span], last = starts[span + 1]; w < last; w++)
                    {
                        int to = steps[w] >> 6, ng = g + (steps[w] & 63);
                        if (ng < dist[to]) { dist[to] = ng; queue.Add(to, ng); }
                    }
                }
                rows[s] = row;
            }
        });
        // The links themselves.
        for (int i = 0; i < chunk.BakedLinks.Length; i++)
        {
            var (a, b) = linkEnds[i];
            if (a < 0 || b < 0) continue;
            int ia = chunk.CoarseIndex(EndKey(chunk, a)), ib = chunk.CoarseIndex(EndKey(chunk, b));
            int cost = NavCosts.LinkCost(chunk.BakedLinks[i], settings.Step);
            rows[ia].Add((ib, cost));
            if (!chunk.BakedLinks[i].OneWay) rows[ib].Add((ia, cost));
        }
        chunk.CoarseEdgeStart = new int[n + 1];
        var to = new List<int>(); var costs = new List<int>();
        for (int i = 0; i < n; i++)
        {
            var row = rows[i];
            row.Sort((p, q) => p.To != q.To ? p.To.CompareTo(q.To) : p.Cost.CompareTo(q.Cost));
            for (int k = 0; k < row.Count; k++)
            {
                if (k > 0 && row[k].To == row[k - 1].To) continue;
                to.Add(row[k].To); costs.Add(row[k].Cost);
            }
            chunk.CoarseEdgeStart[i + 1] = to.Count;
        }
        chunk.CoarseTo = to.ToArray(); chunk.CoarseCost = costs.ToArray();
    }

    [ThreadStatic] static int[] distances, wayStart, ways, coarseOf;
    [ThreadStatic] static Waves waves;

    /// <summary>The Dijkstra's open list: every step costs under <see cref="Size"/>, so the open spans lie in a ring of as many costs (Dial's buckets).
    /// A span whose cost was improved since is met again under its old cost: skipped there.</summary>
    sealed class Waves
    {
        const int Size = 64; // (over the dearest step: a diagonal vault, NavCosts.StepCost)
        readonly List<int>[] rings = new List<int>[Size];
        int at, open;
        public Waves() { for (int i = 0; i < Size; i++) rings[i] = new(); }
        public void Clear() { foreach (var r in rings) r.Clear(); at = open = 0; }
        public void Add(int span, int cost) { rings[cost % Size].Add(span); open++; }
        public bool Next(out int span, out int cost)
        {
            span = cost = 0;
            if (open == 0) return false;
            while (rings[at % Size].Count == 0) at++;
            var ring = rings[at % Size];
            span = ring[^1]; ring.RemoveAt(ring.Count - 1); open--; cost = at;
            return true;
        }
    }

    static int ColumnOf(Ext ext, int span)
    {
        int lo = 0, hi = ext.E * ext.E - 1;
        while (lo < hi) { int mid = (lo + hi + 1) >> 1; if (ext.Start[mid] <= span) lo = mid; else hi = mid - 1; }
        return lo;
    }

    static ulong EndKey(LayeredNavChunk chunk, int span)
    {
        ColumnOfSpan(chunk, span, out int x, out int z, out int ordinal);
        return NavKey.Span(chunk.X * chunk.Columns + x, chunk.Z * chunk.Columns + z, ordinal) | NavKey.LinkEnd;
    }

    internal static void ColumnOfSpan(NavSpanGrid grid, int span, out int x, out int z, out int ordinal)
    {
        int lo = 0, hi = grid.Length - 1;
        while (lo < hi) { int mid = (lo + hi + 1) >> 1; if (grid.RowStart[mid] <= span) lo = mid; else hi = mid - 1; }
        z = lo;
        int a = 0, b = grid.Width - 1;
        while (a < b) { int mid = (a + b + 1) >> 1; if (grid.First(mid, z) <= span) a = mid; else b = mid - 1; }
        // columns with no spans share a start: take the one that holds the span
        while (a < grid.Width - 1 && grid.End(a, z) <= span) a++;
        x = a; ordinal = span - grid.First(x, z);
    }

    /// <summary>The chunk's span whose floor is nearest the point's height (within a metre) in the column under it, -1 if none.</summary>
    internal static int SpanAt(NavSpanGrid grid, Vector3 p)
    {
        int x = (int)MathF.Floor((p.X - grid.Min.X) / grid.Step), z = (int)MathF.Floor((p.Z - grid.Min.Y) / grid.Step);
        if ((uint)x >= (uint)grid.Width || (uint)z >= (uint)grid.Length) return -1;
        int best = -1; float bestD = 1.0001f;
        for (int s = grid.First(x, z), e = grid.End(x, z); s < e; s++)
        {
            float d = MathF.Abs(grid.Floor(s) - p.Y);
            if (d < bestD) { bestD = d; best = s; }
        }
        return best;
    }
}
