using System.Diagnostics;
using System.Numerics;
using CodexEngine.Navigation;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>Raster grids after stamps: incremental refresh (X3), connectivity labels (X8), approachability (X4).</summary>
static class RasterRefreshTests
{
    static uint seed;
    static int Rand(int n) { seed = seed * 1664525 + 1013904223; return (int)((seed >> 8) % (uint)n); }

    static NavigationRaster RandomRaster(int w, int l, int cell, int blockedPercent, int clumps = 0)
    {
        var t = new byte[w * l];
        for (int i = 0; i < t.Length; i++) t[i] = (byte)(Rand(100) < blockedPercent ? 1 : 0);
        for (int i = 0; i < clumps; i++)
        {
            int x = Rand(w), z = Rand(l), cw = 1 + Rand(4), ch = 1 + Rand(4);
            for (int zz = z; zz < Math.Min(l, z + ch); zz++) for (int xx = x; xx < Math.Min(w, x + cw); xx++) t[zz * w + xx] = 1;
        }
        return new NavigationRaster(w, l, cell, -w * cell / 2, 300, t);
    }

    static int[] Heights(int w, int l)
    {
        var h = new int[w * l];
        for (int z = 0; z < l; z++) for (int x = 0; x < w; x++) h[z * w + x] = (int)(40 * Math.Sin(x * .3) + 30 * Math.Cos(z * .25)) / 2 * 2;
        return h;
    }

    // ---- bit-for-bit comparison of two raster grids (spans, links, regions, portals, labels)

    static string Difference(LayeredNavigationGrid a, LayeredNavigationGrid b)
    {
        if (a.NodeCount != b.NodeCount || a.ProfileCount != b.ProfileCount) return "shape";
        for (int n = 0; n < a.NodeCount; n++)
            if (a.Occupancy[n] != b.Occupancy[n]) return $"occupancy of {n}: {a.Occupancy[n]} vs {b.Occupancy[n]}";
        for (int e = 0; e < a.Links.Length; e++)
            if (a.Links[e] != b.Links[e]) return $"link {e}: {a.Links[e]} vs {b.Links[e]}";
        for (int p = 0; p < a.ProfileCount; p++)
        {
            var x = a.State(0).Atlases[p];
            var y = b.State(0).Atlases[p];
            if (x.SectorCount != y.SectorCount) return $"class {p}: {x.SectorCount} vs {y.SectorCount} regions";
            for (int n = 0; n < a.NodeCount; n++)
                if (x.Region[n] != y.Region[n] || x.Local[n] != y.Local[n]) return $"class {p} node {n}: region {x.Region[n]}/{y.Region[n]}, local {x.Local[n]}/{y.Local[n]}";
            var incoming = new int[x.SectorCount];
            for (int q = 0; q < x.SectorCount; q++) for (int k = 0; k < x.Sectors[q].ExitCount; k++) incoming[x.Sectors[q].Exit(k).To]++;
            for (int r = 0; r < x.SectorCount; r++)
            {
                var s = x.Sectors[r];
                var t = y.Sectors[r];
                if (s.Count != t.Count || s.SumX != t.SumX || s.SumZ != t.SumZ || s.SumH != t.SumH) return $"class {p} region {r}: size or sums";
                for (int i = 0; i < s.Count; i++) if (s.Node(i) != t.Node(i)) return $"class {p} region {r}: node order";
                if (s.ExitCount != t.ExitCount || s.EntranceCount != t.EntranceCount) return $"class {p} region {r}: {s.ExitCount}/{t.ExitCount} exits, {s.EntranceCount}/{t.EntranceCount} entrances";
                for (int j = 0; j < s.ExitCount; j++)
                {
                    var u = s.Exit(j);
                    var v = t.Exit(j);
                    if (u.To != v.To || u.From != v.From || u.From != r || u.TransitCost != v.TransitCost) return $"class {p} region {r} exit {j}: to {u.To}/{v.To}, from {u.From}/{v.From}, cost {u.TransitCost}/{v.TransitCost}";
                    if (u.Run != v.Run) return $"class {p} region {r} exit {j}: run {u.Run}/{v.Run}";
                    if (u.Reverse == null || v.Reverse == null || u.Reverse.From != v.Reverse.From || u.Reverse.To != v.Reverse.To || u.Reverse.Run != v.Reverse.Run || u.Reverse.To != r) return $"class {p} region {r} exit {j}: reverse";
                    // the reverse: the target's first portal back, of the same run when there is one
                    var backs = Enumerable.Range(0, x.Sectors[u.To].ExitCount).Select(x.Sectors[u.To].Exit).Where(q => q.To == r).ToList();
                    if (!ReferenceEquals(backs.FirstOrDefault(q => q.Run == u.Run) ?? backs.FirstOrDefault(), u.Reverse)) return $"class {p} region {r} exit {j}: reverse object";
                    for (int i = 0; i < s.Count; i++)
                        if (u.Next[i] != v.Next[i] || u.Distance[i] != v.Distance[i]) return $"class {p} region {r} exit {j} local {i}: next {u.Next[i]}/{v.Next[i]}, distance {u.Distance[i]}/{v.Distance[i]}";
                    if (u.LandCount != v.LandCount || !u.Lands.AsSpan(0, u.LandCount).SequenceEqual(v.Lands.AsSpan(0, v.LandCount))) return $"class {p} region {r} exit {j}: landings";
                    if (s.ExitId(j) != u.Index || t.ExitId(j) != v.Index) return $"class {p} region {r} exit {j}: ids";
                    // relaxations: one per entrance, in entrance order (ids differ between the grids; weights must not)
                    int ua = u.Index * x.RelaxStride, va = v.Index * y.RelaxStride;
                    if (x.Relax[ua] != s.EntranceCount || y.Relax[va] != t.EntranceCount) return $"class {p} region {r} exit {j}: relaxation count";
                    for (int i = 0; i < s.EntranceCount; i++)
                        if (x.Relax[ua + 1 + 2 * i] != s.Entrance(i).Index || y.Relax[va + 1 + 2 * i] != t.Entrance(i).Index || x.Relax[ua + 2 + 2 * i] != y.Relax[va + 2 + 2 * i])
                            return $"class {p} region {r} exit {j} entrance {i}: weight {x.Relax[ua + 2 + 2 * i]}/{y.Relax[va + 2 + 2 * i]}";
                }
                // entrances: every neighbour portal into the region, in a fixed order
                if (incoming[r] != s.EntranceCount) return $"class {p} region {r}: {s.EntranceCount} entrances of {incoming[r]} portals in";
                for (int j = 0; j < s.EntranceCount; j++)
                    if (s.Entrance(j).From != t.Entrance(j).From || s.Entrance(j).Run != t.Entrance(j).Run || s.Entrance(j).To != r || t.Entrance(j).To != r) return $"class {p} region {r} entrance {j}";
                if (x.Label[r] != y.Label[r]) return $"class {p} region {r}: label {x.Label[r]} vs {y.Label[r]}";
            }
            if (x.LabelCount != y.LabelCount || x.Main != y.Main) return $"class {p}: labels {x.LabelCount}/{y.LabelCount}, main {x.Main}/{y.Main}";
            for (int n = 0; n < a.NodeCount; n++)
                if (a.Approachable(n, p) != b.Approachable(n, p)) return $"class {p} node {n}: approachable";
        }
        return null;
    }

    static string RouteDifference(LayeredNavigationGrid a, LayeredNavigationGrid b, int goals)
    {
        var ra = new LayeredNavigation(a);
        var rb = new LayeredNavigation(b);
        int all = (1 << a.ProfileCount) - 1;
        for (int g = 0; g < goals; g++)
        {
            var target = a.CenterOf(Rand(a.NodeCount));
            ra.Rebuild(target, all);
            rb.Rebuild(target, all);
            for (int p = 0; p < a.ProfileCount; p++)
            {
                if (ra.Goal(p) != rb.Goal(p)) return $"goal {g} class {p}";
                for (int n = 0; n < a.NodeCount; n++)
                    if (ra.Next(n, p) != rb.Next(n, p) || ra.RouteCost(n, p) != rb.RouteCost(n, p)) return $"goal {g} class {p} node {n}: next {ra.Next(n, p)}/{rb.Next(n, p)}";
            }
        }
        return null;
    }

    sealed record StampRecord(int Owner, int X, int Z, int W, int H, byte[] Mask);

    static StampRecord RandomStamp(NavigationRaster r, int owner)
    {
        int w = 1 + Rand(8), h = 1 + Rand(8);
        var mask = new byte[w * h];
        bool solid = Rand(2) == 0;
        for (int i = 0; i < mask.Length; i++) mask[i] = (byte)(solid || Rand(3) != 0 ? 1 : 0);
        // sometimes hanging off the raster's edge
        return new(owner, Rand(r.Width + 6) - 4, Rand(r.Length + 6) - 4, w, h, mask);
    }

    // ---- X3: incremental equals fresh

    [Test]
    public static void RefreshEqualsFresh()
    {
        seed = 303;
        int checks = 0, rebuilt = 0, steps = 0, routeChecks = 0;
        using var workers = new R.RangeWorkers(4);
        for (int round = 0; round < 10; round++)
        {
            int cell = round % 3 == 2 ? 50 : 100;
            int w = 30 + Rand(40), l = 25 + Rand(40);
            var raster = RandomRaster(w, l, cell, 4 + round, 20);
            int[] radii = cell == 100 ? [0, 150, 212, 250] : round % 2 == 0 ? [0, 75, 125] : [125];
            var heights = round % 2 == 0 ? Heights(w, l) : [];
            var eager = LayeredNavigationGrid.FromRaster(raster, heights, radii, 100);
            var lazy = LayeredNavigationGrid.FromRaster(raster, heights, radii, 100, workers.Scheduler);
            var live = new List<StampRecord>();
            int owner = 1;
            for (int step = 0; step < 60; step++)
            {
                steps++;
                // a burst of changes: mostly one, sometimes several
                int changes = Rand(5) == 0 ? 2 + Rand(4) : 1;
                for (int c = 0; c < changes; c++)
                {
                    if (live.Count > 0 && Rand(5) < 2)
                    {
                        int k = Rand(live.Count);
                        var s = live[k];
                        live.RemoveAt(k);
                        raster.Unstamp(s.Owner, s.X, s.Z, s.W, s.H, s.Mask);
                    }
                    else
                    {
                        var s = RandomStamp(raster, owner++);
                        live.Add(s);
                        raster.Stamp(s.Owner, s.X, s.Z, s.W, s.H, s.Mask);
                    }
                }
                int version = eager.Version;
                rebuilt += eager.Refresh(step % 2 == 0 ? null : workers.Scheduler);
                Check.That(eager.Refresh() == 0 && eager.Version >= version, "a second refresh does nothing");
                var fresh = LayeredNavigationGrid.FromRaster(raster, heights, radii, 100);
                string d = Difference(eager, fresh);
                Check.That(d == null, $"round {round} step {step}: refreshed differs from fresh: {d}");
                checks++;
                // a grid that refreshes rarely reads a merged dirty log (more than 32 changes behind)
                if (step % 23 == 22 || step == 59)
                {
                    lazy.Refresh(workers.Scheduler);
                    d = Difference(lazy, fresh);
                    Check.That(d == null, $"round {round} step {step}: rarely refreshed grid differs: {d}");
                    checks++;
                }
                if (step % 20 == 19)
                {
                    d = RouteDifference(eager, fresh, 3);
                    Check.That(d == null, $"round {round} step {step}: routes differ: {d}");
                    routeChecks += 3;
                }
            }
            // take everything back: the grid built before any stamp
            foreach (var s in live) raster.Unstamp(s.Owner, s.X, s.Z, s.W, s.H, s.Mask);
            eager.Refresh();
            string back = Difference(eager, LayeredNavigationGrid.FromRaster(raster, heights, radii, 100));
            Check.That(back == null, $"round {round}: all unstamped: {back}");
        }
        Console.WriteLine($"     {steps} stamp steps, {checks} grids equal to fresh builds bit for bit ({rebuilt} tile rebuilds), {routeChecks * 4} goals' Next/Cost equal");
    }

    // ---- X8: labels and nearest connected

    // Components by a plain flood over the nodes' links, numbered in order of their lowest node.
    static int[] Flood(LayeredNavigationGrid g, int p)
    {
        var label = new int[g.NodeCount];
        Array.Fill(label, -1);
        var queue = new int[g.NodeCount];
        int labels = 0;
        for (int root = 0; root < g.NodeCount; root++)
        {
            if (label[root] >= 0 || (g.Profiles(root) & (1 << p)) == 0) continue;
            int head = 0, tail = 0;
            label[root] = labels; queue[tail++] = root;
            while (head < tail)
            {
                int n = queue[head++];
                for (int s = 0; s < g.NeighborCount(n); s++)
                {
                    var e = g.Edge(n, s);
                    if ((e.Profiles & (1 << p)) != 0 && label[e.To] < 0) { label[e.To] = labels; queue[tail++] = e.To; }
                }
            }
            labels++;
        }
        return label;
    }

    [Test]
    public static void LabelsMatchFlood()
    {
        seed = 77;
        int nodes = 0, components = 0, pairs = 0;
        for (int round = 0; round < 12; round++)
        {
            var raster = RandomRaster(20 + Rand(50), 20 + Rand(50), 100, 8 + round * 2, 30);
            int[] radii = [0, 150, 250];
            var g = LayeredNavigationGrid.FromRaster(raster, [], radii, 100);
            for (int p = 0; p < radii.Length; p++)
            {
                var flood = Flood(g, p);
                int floods = flood.Max() + 1;
                // the same partition: a bijection between flood components and labels
                var toLabel = new int[floods];
                Array.Fill(toLabel, -1);
                var seen = new HashSet<int>();
                var weight = new long[Math.Max(1, g.ComponentCount(p))];
                for (int n = 0; n < g.NodeCount; n++)
                {
                    int c = g.Component(n, p);
                    Check.That(c == -1 == (flood[n] == -1), $"labelled where the class stands ({n})");
                    if (c < 0) continue;
                    weight[c]++;
                    if (toLabel[flood[n]] < 0) { toLabel[flood[n]] = c; Check.That(seen.Add(c), "one label per component"); }
                    else Check.That(toLabel[flood[n]] == c, $"node {n}: label {c}, its flood component has {toLabel[flood[n]]}");
                    nodes++;
                }
                Check.That(g.ComponentCount(p) == floods, $"{g.ComponentCount(p)} labels for {floods} components");
                components += floods;
                // labels in order of their first region (tile-major)
                var atlas = g.State(0).Atlases[p];
                int next = 0;
                for (int r = 0; r < atlas.SectorCount; r++)
                {
                    if (atlas.Label[r] == next) next++;
                    else Check.That(atlas.Label[r] < next, "labels count up in region order");
                }
                // the main component: the heaviest, ties to the lowest label
                int main = -1;
                for (int c = 0; c < weight.Length; c++) if (main < 0 || weight[c] > weight[main]) main = c;
                Check.That(g.MainComponent(p) == (floods == 0 ? -1 : main), $"main component {g.MainComponent(p)} vs {main}");
                for (int q = 0; q < 300; q++)
                {
                    int a = Rand(g.NodeCount), b = Rand(g.NodeCount);
                    bool same = flood[a] >= 0 && flood[a] == flood[b];
                    Check.That(g.Connected(a, b, p) == same, $"connected {a} {b}");
                    if (same) pairs++;
                }
            }
        }
        Console.WriteLine($"     {nodes} labelled nodes in {components} components equal a plain flood; {pairs} connected random pairs");
    }

    [Test]
    public static void NearestConnectedMatchesBruteForce()
    {
        seed = 4040;
        int queries = 0, found = 0, ties = 0;
        for (int round = 0; round < 8; round++)
        {
            int cell = round % 2 == 0 ? 100 : 50;
            var raster = RandomRaster(30 + Rand(30), 30 + Rand(30), cell, 15, 40);
            var g = LayeredNavigationGrid.FromRaster(raster, [], [0, cell * 3 / 2], 100);
            var u = g.Units;
            for (int q = 0; q < 400; q++)
            {
                int p = Rand(2);
                int component = Rand(10) == 0 ? g.MainComponent(p) : g.Component(Rand(g.NodeCount), p);
                if (component < 0) component = Rand(3);
                // targets on the grid and a little off it
                var target = new NavPoint(u.OriginX - 3 * cell + Rand((g.Width + 6) * cell), 0, u.OriginZ - 3 * cell + Rand((g.Length + 6) * cell));
                int maxCells = Rand(4) == 0 ? 1000 : Rand(12);
                int got = g.NearestConnected(target, p, component, maxCells, out var at);
                long tx = NavMath.FloorDiv(target.X - u.OriginX, u.Cell), tz = NavMath.FloorDiv(target.Z - u.OriginZ, u.Cell);
                int best = -1; long bestD = long.MaxValue; int equal = 0;
                for (int n = 0; n < g.NodeCount; n++)
                {
                    int x = n % g.Width, z = n / g.Width;
                    if (Math.Max(Math.Abs(x - tx), Math.Abs(z - tz)) > maxCells || g.Component(n, p) != component) continue;
                    var c = g.CenterOf(n);
                    long dx = c.X - target.X, dz = c.Z - target.Z, d = dx * dx + dz * dz;
                    if (d < bestD) { bestD = d; best = n; equal = 0; }
                    else if (d == bestD) equal++;
                }
                Check.That(got == best, $"nearest of {target} class {p} component {component} within {maxCells}: {got} vs brute force {best}");
                Check.That(got < 0 ? at == default : at == g.CenterOf(got), "the point is the node's centre");
                queries++;
                if (got >= 0) found++;
                if (equal > 0) ties++;
            }
        }
        Console.WriteLine($"     {queries} queries ({found} found, {ties} with distance ties) equal a brute force");
    }

    // ---- X4: approachability

    [Test]
    public static void ApproachableMatchesLegacy()
    {
        seed = 9191;
        int compared = 0, tieRounds = 0, approachable = 0;
        for (int round = 0; round < 12; round++)
        {
            int w = 30 + Rand(30), l = 30 + Rand(30);
            var raster = RandomRaster(w, l, 128, 10 + round * 3, 25);
            int[] radii = [0, 64, 192];
            var g = LayeredNavigationGrid.FromRaster(raster, Heights(w, l), radii, 128);
            // the same spans and links through the public constructor: the legacy algorithm
            int n = w * l;
            var columns = new int[n + 1];
            var spans = new LayeredSpan[n];
            var starts = new int[n + 1];
            var edges = new List<LayeredEdge>();
            for (int i = 0; i < n; i++)
            {
                columns[i + 1] = i + 1;
                spans[i] = new(g.Floor(i), float.PositiveInfinity, (byte)g.Profiles(i), 0);
                starts[i] = edges.Count;
                for (int s = 0; s < g.NeighborCount(i); s++) { var e = g.Edge(i, s); if (e.Profiles != 0) edges.Add(e); }
            }
            starts[n] = edges.Count;
            var legacy = new LayeredNavigationGrid(w, l, 1, Vector3.Zero, radii.Length, columns, spans, starts, edges.ToArray(), []);
            legacy.Prepare(0);
            for (int p = 0; p < radii.Length; p++)
            {
                // two heaviest components of equal weight: the legacy rule takes the one whose lowest node comes first
                int main = g.MainComponent(p);
                bool tie = false;
                for (int c = 0; c < g.ComponentCount(p); c++)
                    if (c != main && main >= 0 && g.State(0).Atlases[p].Weight(c) == g.State(0).Atlases[p].Weight(main)) tie = true;
                if (tie) { tieRounds++; continue; }
                for (int i = 0; i < n; i++)
                {
                    Check.That(g.Approachable(i, p) == legacy.Approachable(i, p), $"round {round} class {p} node {i}: raster {g.Approachable(i, p)}, legacy {legacy.Approachable(i, p)}");
                    compared++;
                    if (g.Approachable(i, p)) approachable++;
                }
            }
        }
        Console.WriteLine($"     {compared} (node, class) equal to the legacy Tarjan ({approachable} approachable); {tieRounds} classes skipped for a weight tie");
        Check.That(approachable > compared / 4 && approachable < compared, "a fair share");
    }

    // ---- routers and any-angle legs after a refresh

    [Test]
    public static void RoutersAfterRefresh()
    {
        seed = 515;
        var raster = RandomRaster(60, 60, 100, 6, 30);
        int[] radii = [50, 150];
        var grid = LayeredNavigationGrid.FromRaster(raster, [], radii, 100);
        var nav = new LayeredNavigation(grid);
        var target = grid.CenterOf(30 * 60 + 30);
        nav.Rebuild(target, 0b11);
        int start = 5 * 60 + 5;
        Check.That(!nav.Stale, "fresh");
        int before = nav.Anchor(start, 0);
        var wall = new byte[20 * 2];
        Array.Fill(wall, (byte)1);
        raster.Stamp(1, 20, 20, 20, 2, wall);
        Check.That(grid.Refresh() > 0 && nav.Stale, "stale after a refresh that changed the grid");
        Check.That(nav.Next(start, 0) == -1 && nav.RouteCost(start, 0) == int.MaxValue, "no route until rebuilt");
        nav.Rebuild(target, 0b11);
        Check.That(!nav.Stale, "rebuilt");
        var fresh = new LayeredNavigation(LayeredNavigationGrid.FromRaster(raster, [], radii, 100));
        fresh.Rebuild(target, 0b11);
        for (int p = 0; p < 2; p++)
            for (int node = 0; node < grid.NodeCount; node++)
            {
                Check.That(nav.Next(node, p) == fresh.Next(node, p) && nav.RouteCost(node, p) == fresh.RouteCost(node, p), $"class {p} node {node}: routes as fresh");
                Check.That(nav.Anchor(node, p) == fresh.Anchor(node, p) && nav.Remaining(node, p) == fresh.Remaining(node, p), $"class {p} node {node}: anchors as fresh");
            }
        var from = grid.CenterOf(start);
        int a = nav.Leg(from, 0, 40, 2000, -1, out var end);
        int b = fresh.Leg(from, 0, 40, 2000, -1, out var end2);
        Check.That(a == b && end == end2 && nav.ClearSweep(from, end, 40), "legs as fresh, and clear");
        Console.WriteLine($"     anchor of the start {before} before the wall, {nav.Anchor(start, 0)} after");
    }

    // ---- allocation, threads, cost

    // A 512 x 512 raster of 1 m cells, 8 % blocked in clumps.
    static NavigationRaster BigRaster()
    {
        seed = 8181;
        const int side = 512;
        var t = new byte[side * side];
        for (int i = 0; i < 2800; i++)
        {
            int x = Rand(side), z = Rand(side), w = 1 + Rand(4), h = 1 + Rand(4);
            for (int zz = z; zz < Math.Min(side, z + h); zz++) for (int xx = x; xx < Math.Min(side, x + w); xx++) t[zz * side + xx] = 1;
        }
        return new NavigationRaster(side, side, 100, -25600, -25600, t);
    }

    [Test]
    public static void RefreshAllocatesNothingOnceWarm()
    {
        var raster = BigRaster();
        int[] radii = [50, 150, 212, 250];
        using var workers = new R.RangeWorkers(4);
        var grid = LayeredNavigationGrid.FromRaster(raster, [], radii, 100, workers.Scheduler);
        var block = new byte[36];
        Array.Fill(block, (byte)1);
        var spots = new (int X, int Z)[16];
        for (int i = 0; i < spots.Length; i++) spots[i] = (20 + Rand(470), 20 + Rand(470));
        long sum = 0;
        void Round(R.RangeWorkers jobs)
        {
            for (int i = 0; i < spots.Length; i++)
            {
                raster.Stamp(7, spots[i].X, spots[i].Z, 6, 6, block);
                sum += grid.Refresh(jobs?.Scheduler);
                int node = spots[i].Z * 512 + spots[i].X - 3;
                sum += grid.Component(node, 1) + (grid.Connected(node, node + 1000, 0) ? 1 : 0) + (grid.Approachable(node, 2) ? 1 : 0);
                sum += grid.NearestConnected(grid.CenterOf(node + 3), 3, grid.MainComponent(3), 20, out var at) + at.X;
                raster.Unstamp(7, spots[i].X, spots[i].Z, 6, 6, block);
                sum += grid.Refresh(jobs?.Scheduler);
            }
        }
        for (int i = 0; i < 4; i++) { Round(null); Round(workers); }
        long before = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 5; i++) Round(null);
        long serial = GC.GetTotalAllocatedBytes(true) - before;
        before = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 5; i++) Round(workers);
        long parallel = GC.GetTotalAllocatedBytes(true) - before;
        Check.That(serial == 0 && parallel == 0, $"{serial} B on one thread, {parallel} B on jobs over {5 * spots.Length * 2} stamps and refreshes");
        Check.That(sum != 0, "ran");
    }

    // ---- X12: a reserved grid allocates nothing, whatever is stamped

    [Test]
    public static void ReservedGridAllocatesNothing()
    {
        seed = 12012;
        // 125 x 100 cells (partial tiles on two sides), 8 % clumps, rolling heights and an 8 m plateau (links of 300+, so
        // the heap paths and a wide weight ring run too), classes from bare cells to 2.5 m.
        const int w = 125, l = 100;
        var raster = RandomRaster(w, l, 100, 0, 0);
        var clumps = new byte[w * l];
        for (int i = 0; i < 260; i++)
        {
            int x = Rand(w), z = Rand(l), cw = 1 + Rand(4), ch = 1 + Rand(4);
            for (int zz = z; zz < Math.Min(l, z + ch); zz++) for (int xx = x; xx < Math.Min(w, x + cw); xx++) clumps[zz * w + xx] = 1;
        }
        raster.Stamp(1, 0, 0, w, l, clumps);
        var heights = Heights(w, l);
        for (int z = 60; z < 80; z++) for (int x = 20; x < 45; x++) heights[z * w + x] += 800;
        int[] radii = [0, 75, 150, 250];
        using var workers = new R.RangeWorkers(4);
        var grid = LayeredNavigationGrid.FromRaster(raster, heights, radii, 100, workers.Scheduler);
        var built = new LayeredNavigationGrid.RoutingCapacity[radii.Length];
        for (int p = 0; p < radii.Length; p++) built[p] = grid.Capacity(p);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        long memory = GC.GetTotalMemory(true);
        grid.ReserveWorstCase();
        long reserved = GC.GetTotalMemory(true) - memory;
        for (int p = 0; p < radii.Length; p++)
        {
            var c = grid.Capacity(p);
            Check.That(c.RegionCapacity == c.MaxRegions && c.PortalCapacity == c.MaxPortals && c.Regions == built[p].Regions && c.Portals == built[p].Portals,
                $"class {p}: reserved to the bounds ({c})");
        }

        // Masks, made before anything is measured: small blocks (solid or with holes), structures, checkerboards (the most
        // regions a tile can hold), "portal storms" (singleton cells along tile edges facing open regions: nearly the
        // most portals) and stripes.
        var masks = new List<(int W, int H, byte[] Mask)>();
        for (int i = 0; i < 40; i++)
        {
            int mw = 1 + Rand(8), mh = 1 + Rand(8);
            var m = new byte[mw * mh];
            bool solid = Rand(2) == 0;
            for (int k = 0; k < m.Length; k++) m[k] = (byte)(solid || Rand(3) != 0 ? 1 : 0);
            masks.Add((mw, mh, m));
        }
        int structures = masks.Count;
        for (int i = 0; i < 8; i++)
        {
            int mw = 16 + Rand(25), mh = 16 + Rand(25);
            var m = new byte[mw * mh];
            Array.Fill(m, (byte)1);
            if (i % 2 == 1) for (int z = 2; z < mh - 2; z++) for (int x = 2; x < mw - 2; x++) m[z * mw + x] = 0; // a walled yard
            if (i % 4 == 3) for (int z = mh / 2 - 1; z <= mh / 2 + 1; z++) m[z * mw] = 0;                        // with a gate
            masks.Add((mw, mh, m));
        }
        int checkers = masks.Count;
        foreach (int side in new[] { 12, 24, 37 })
            for (int phase = 0; phase < 2; phase++)
            {
                var m = new byte[side * side];
                for (int z = 0; z < side; z++) for (int x = 0; x < side; x++) m[z * side + x] = (byte)((x + z + phase) % 2);
                masks.Add((side, side, m));
            }
        int fullChecker = masks.Count;
        for (int phase = 0; phase < 2; phase++)
        {
            var m = new byte[w * l];
            for (int z = 0; z < l; z++) for (int x = 0; x < w; x++) m[z * w + x] = (byte)((x + z + phase) % 2);
            masks.Add((w, l, m));
        }
        static byte Storm(int x, int z)
        {
            int lx = x % 12, lz = z % 12;
            if (lx == 1 || lz == 1) return 1;                         // cut the tile's first column and row off its inside
            if (lx == 0 || lx == 11) return (byte)(lz & 1);           // alternate cells along the vertical tile edges
            if (lz == 0 || lz == 11) return (byte)(lx & 1);           // and along the horizontal ones
            return 0;
        }
        int storms = masks.Count;
        foreach (int side in new[] { 36, 48 })
        {
            var m = new byte[side * side];
            for (int z = 0; z < side; z++) for (int x = 0; x < side; x++) m[z * side + x] = Storm(x, z);
            masks.Add((side, side, m));
        }
        int fullStorm = masks.Count;
        {
            var m = new byte[w * l];
            for (int z = 0; z < l; z++) for (int x = 0; x < w; x++) m[z * w + x] = Storm(x, z);
            masks.Add((w, l, m));
        }
        int stripes = masks.Count;
        for (int i = 0; i < 4; i++)
        {
            int side = 30;
            var m = new byte[side * side];
            for (int z = 0; z < side; z++) for (int x = 0; x < side; x++) m[z * side + x] = (byte)((i < 2 ? z : x) % (2 + i % 2) == 0 ? 1 : 0);
            masks.Add((side, side, m));
        }
        var maskArray = masks.ToArray();

        // Live stamps in a fixed array (owner, x, z, mask).
        const int MaxLive = 48;
        var live = new (int Owner, int X, int Z, int Mask)[MaxLive];
        int liveCount = 0, owner = 2;
        int[] ops = new int[8];
        void Place(int mask, int x, int z)
        {
            if (liveCount == MaxLive) Remove(0);
            var (mw, mh, m) = maskArray[mask];
            raster.Stamp(owner, x, z, mw, mh, m);
            live[liveCount++] = (owner++, x, z, mask);
        }
        void Remove(int k)
        {
            var s = live[k];
            var (mw, mh, m) = maskArray[s.Mask];
            raster.Unstamp(s.Owner, s.X, s.Z, mw, mh, m);
            live[k] = live[--liveCount];
        }
        // One step's changes: blocks, structures, clusters, edges and corners, worst-case fragmentation, removals.
        void Change()
        {
            int changes = Rand(4) == 0 ? 2 + Rand(3) : 1;
            for (int c = 0; c < changes; c++)
            {
                int kind = Rand(100);
                if (kind < 30 && liveCount > 0) { Remove(Rand(liveCount)); ops[0]++; }
                else if (kind < 52) { int m = Rand(structures); Place(m, Rand(w + 6) - 4, Rand(l + 6) - 4); ops[1]++; }
                else if (kind < 62) { int m = structures + Rand(checkers - structures); Place(m, Rand(w) - 10, Rand(l) - 10); ops[2]++; }
                else if (kind < 70)
                {
                    int cx = Rand(w), cz = Rand(l), n = 3 + Rand(3);
                    for (int i = 0; i < n; i++) Place(Rand(structures), cx + Rand(9) - 4, cz + Rand(9) - 4);
                    ops[3]++;
                }
                else if (kind < 78)
                {
                    // along an edge or in a corner, partly off the raster
                    int m = Rand(structures);
                    int x = Rand(2) == 0 ? -Rand(4) : w - maskArray[m].W + Rand(4), z = Rand(3) == 0 ? Rand(l) : Rand(2) == 0 ? -Rand(4) : l - maskArray[m].H + Rand(4);
                    Place(m, x, z);
                    ops[4]++;
                }
                else if (kind < 86)
                {
                    bool full = Rand(6) == 0;
                    int m = full ? fullChecker + Rand(2) : checkers + Rand(fullChecker - checkers);
                    Place(m, full ? 0 : Rand(w) - 6, full ? 0 : Rand(l) - 6);
                    ops[5]++;
                }
                else if (kind < 94)
                {
                    bool full = Rand(6) == 0;
                    int m = full ? fullStorm : storms + Rand(fullStorm - storms);
                    // aligned to the tiles, so the pattern sits on their edges
                    Place(m, full ? 0 : Rand(w / 12) * 12, full ? 0 : Rand(l / 12) * 12);
                    ops[6]++;
                }
                else { Place(stripes + Rand(masks.Count - stripes), Rand(w) - 8, Rand(l) - 8); ops[7]++; }
            }
        }

        const int Routers = 4;
        var navs = new LayeredNavigation[Routers];
        for (int i = 0; i < Routers; i++) { navs[i] = new LayeredNavigation(grid); navs[i].SetLegRadius(0, -1); } // (its radius table: load-time)
        var batch = new LayeredRouteBatch(8);
        var peakRegions = new int[radii.Length];
        var peakPortals = new int[radii.Length];
        long sum = 0;
        // Any-angle queries (X13): per router and step, bodies at random points (chosen on this thread), each asking
        // for its leg (with a lane offset and the key of last step), anchors, remaining lengths, the farthest leg end,
        // and TryAnchor into the next router's cache. On jobs: one job per router, all at once.
        const int Bodies = 40;
        var bodies = new NavPoint[Routers * Bodies];
        var keeps = new int[Routers * Bodies];
        var answers = new long[Routers];
        Array.Fill(keeps, -1);
        void Query(int i)
        {
            var nav = navs[i];
            var next = navs[(i + 1) % Routers];
            long s = 0;
            for (int b = 0; b < Bodies; b++)
            {
                int k = i * Bodies + b, p = b & 3;
                var from = bodies[k];
                var beside = b % 3 == 0 ? new NavPoint(60 - b * 3, 0, b * 2 - 40) : default;
                keeps[k] = nav.Leg(from, p, radii[p] / 2 + 10, 900 + b * 40, keeps[k], out var end, beside);
                int node = nav.LegNode(from, p);
                s += keeps[k] + end.X + end.Z + nav.RemainingFrom(from, node, p);
                s += nav.FarthestLegEnd(from, node, p, radii[p] / 2, 4, out var far) ? far.X : 1;
                int at = grid.Cell(from.X, from.Z);
                s += nav.Anchor(at, p) + nav.Remaining(at, p) + (next.TryAnchor(at, p, out int other) ? other : 3);
            }
            answers[i] = s;
        }
        Action<int, int> queryRange = (a, b) => { for (int i = a; i < b; i++) Query(i); };
        void Queries(bool jobs)
        {
            for (int k = 0; k < bodies.Length; k++)
            {
                var c = grid.CenterOf(Rand(grid.NodeCount));
                bodies[k] = new NavPoint(c.X - 45 + Rand(91), c.Y, c.Z - 45 + Rand(91));
                if (Rand(8) == 0) keeps[k] = -1;
            }
            // now and then a new leg radius: the class's cache starts again
            if (Rand(5) == 0) navs[Rand(Routers)].SetLegRadius(Rand(4), Rand(3) == 0 ? -1 : 20 + Rand(200));
            if (jobs) workers.Run(Routers, 1, queryRange); else queryRange(0, Routers);
            for (int i = 0; i < Routers; i++) sum += answers[i];
        }
        void Step(int step, bool jobs)
        {
            Change();
            sum += grid.Refresh(jobs ? workers.Scheduler : null);
            if (!jobs) for (int i = 0; i < Routers; i++) navs[i].Rebuild(grid.CenterOf(Rand(grid.NodeCount)), 0b1111);
            else
            {
                for (int i = 0; i < Routers; i++) batch.Request(navs[i], grid.CenterOf(Rand(grid.NodeCount)), 0b1111, i % 2, i);
                while (batch.Pending > 0) sum += batch.Run(workers.Scheduler, 6);
            }
            // queries fill the routers' pages
            for (int q = 0; q < 48; q++)
            {
                int node = Rand(grid.NodeCount), p = q & 3;
                var nav = navs[q % Routers];
                sum += nav.Next(node, p) + (nav.Routes(node, p) ? 1 : 0) + (nav.RouteCost(node, p) & 7);
            }
            Queries(jobs);
            for (int p = 0; p < radii.Length; p++)
            {
                var c = grid.Capacity(p);
                peakRegions[p] = Math.Max(peakRegions[p], c.Regions);
                peakPortals[p] = Math.Max(peakPortals[p], c.Portals);
            }
        }

        // Warm: the routers' fields, every worker's build scratch, every code path.
        for (int step = 0; step < 80; step++) Step(step, step % 4 != 0);
        Array.Clear(ops);
        // A router whose fields were just made: its very first any-angle queries, from every node, allocate nothing.
        {
            var newcomer = new LayeredNavigation(grid);
            newcomer.Rebuild(grid.CenterOf(Rand(grid.NodeCount)), 0b1111);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int p = 0; p < radii.Length; p++)
                for (int node = 0; node < grid.NodeCount; node++)
                {
                    var c = grid.CenterOf(node);
                    sum += newcomer.Anchor(node, p) + newcomer.Remaining(node, p) + newcomer.Leg(c, p, 40, 1500, -1, out _) + newcomer.RemainingFrom(c, node, p);
                }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Check.That(bytes == 0, $"{bytes} B for the first any-angle queries of a new router, every node of every class");
        }
        const int Steps = 600;
        long serialBytes = 0, jobBytes = 0;
        int allocatingSteps = 0, checks = 0;
        string first = null;
        for (int step = 0; step < Steps; step++)
        {
            bool jobs = step % 2 == 1;
            long before = jobs ? GC.GetTotalAllocatedBytes(true) : GC.GetAllocatedBytesForCurrentThread();
            Step(step, jobs);
            long bytes = (jobs ? GC.GetTotalAllocatedBytes(true) : GC.GetAllocatedBytesForCurrentThread()) - before;
            if (jobs) jobBytes += bytes; else serialBytes += bytes;
            if (bytes != 0) { allocatingSteps++; first ??= $"step {step} ({(jobs ? "jobs" : "one thread")}): {bytes} B"; }
            // exact all along (outside the measurement): equal to a fresh build, and routes equal
            if (step % 150 == 149)
            {
                var fresh = LayeredNavigationGrid.FromRaster(raster, heights, radii, 100);
                string d = Difference(grid, fresh);
                Check.That(d == null, $"step {step}: reserved grid differs from fresh: {d}");
                d = RouteDifference(grid, fresh, 1);
                Check.That(d == null, $"step {step}: routes differ: {d}");
                checks++;
            }
        }
        string peaks = string.Join(", ", Enumerable.Range(0, radii.Length).Select(p =>
            $"{peakRegions[p]}/{grid.Capacity(p).MaxRegions} regions, {peakPortals[p]}/{grid.Capacity(p).MaxPortals} portals"));
        Console.WriteLine($"     {Steps} steps ({ops[0]} removals, {ops[1]} blocks, {ops[2]} structures, {ops[3]} clusters, {ops[4]} at edges, {ops[5]} checkerboards, {ops[6]} portal storms, {ops[7]} stripes), {checks} checks against fresh builds");
        Console.WriteLine($"     peak per class (of the proven bound): {peaks}; worst-case reserve {reserved / 1048576.0:F1} MB on {w} x {l}");
        Console.WriteLine($"     {serialBytes} B on one thread, {jobBytes} B on jobs; {allocatingSteps} steps allocated{(first != null ? ", first " + first : "")}");
        Check.That(serialBytes == 0 && jobBytes == 0 && sum != 0, $"0 B per step once reserved ({serialBytes} B one thread, {jobBytes} B jobs, {allocatingSteps} steps; first {first})");
        Check.That(ops[5] > 20 && ops[6] > 20, "the worst cases ran");
    }

    // X13: a descent longer than the anchor cache's chain segment (2,048 nodes) is filled a segment at a time, far end
    // first; every entry equals one filled in another order.
    [Test]
    public static void LongDescentsFillInSegments()
    {
        const int side = 150;
        var t = new byte[side * side];
        for (int row = 3; row < side - 1; row += 4)
            for (int x = 0; x < side; x++) t[row * side + x] = (byte)(((row / 4) % 2 == 0 ? x < side - 4 : x >= 4) ? 1 : 0);
        var grid = LayeredNavigationGrid.FromRaster(new NavigationRaster(side, side, 100, 0, 0, t), [], [50, 150], 100);
        var far = new LayeredNavigation(grid);
        var near = new LayeredNavigation(grid);
        var goal = grid.CenterOf(side + 1);
        far.Rebuild(goal, 0b11); near.Rebuild(goal, 0b11);
        int start = grid.NodeCount - 1, length = 0;
        for (int n = start; far.Next(n, 0) != n; n = far.Next(n, 0)) length++;
        Check.That(length > 2 * 2048, $"a serpentine descent of {length} nodes");
        for (int p = 0; p < 2; p++)
        {
            far.Anchor(start, p);                                            // the whole descent at once
            for (int n = 0; n < grid.NodeCount; n++) near.Anchor(n, p);      // from the goal outward
            for (int n = 0; n < grid.NodeCount; n++)
                Check.That(far.Anchor(n, p) == near.Anchor(n, p) && far.Remaining(n, p) == near.Remaining(n, p), $"class {p} node {n}: the same in any order");
        }
        Console.WriteLine($"     a descent of {length} nodes; remaining from its start {far.Remaining(start, 0)}");
    }

    [Test]
    public static void RefreshCost()
    {
        var raster = BigRaster();
        int[] radii = [50, 150, 212, 250];
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        var clock = Stopwatch.StartNew();
        var grid = LayeredNavigationGrid.FromRaster(raster, [], radii, 100, workers.Scheduler);
        double build = clock.Elapsed.TotalMilliseconds;
        // a structure-sized blocker: 8 x 8 m, at random places
        var block = new byte[64];
        Array.Fill(block, (byte)1);
        var spots = new (int X, int Z)[64];
        for (int i = 0; i < spots.Length; i++) spots[i] = (8 + Rand(490), 8 + Rand(490));
        var single = new List<double>();
        var multi = new List<double>();
        var stamp = new List<double>();
        for (int pass = 0; pass < 6; pass++)
        {
            var times = pass % 2 == 0 ? single : multi;
            var jobs = pass % 2 == 0 ? null : workers.Scheduler;
            if (pass < 2) times = new List<double>(); // warm-up
            foreach (var (x, z) in spots)
            {
                clock.Restart();
                raster.Stamp(3, x, z, 8, 8, block);
                stamp.Add(clock.Elapsed.TotalMilliseconds);
                clock.Restart();
                grid.Refresh(jobs);
                times.Add(clock.Elapsed.TotalMilliseconds);
                raster.Unstamp(3, x, z, 8, 8, block);
                clock.Restart();
                grid.Refresh(jobs);
                times.Add(clock.Elapsed.TotalMilliseconds);
            }
        }
        int incremental = 0, full = 0;
        for (int p = 0; p < radii.Length; p++) { incremental += grid.State(0).Atlases[p].IncrementalLabels; full += grid.State(0).Atlases[p].FullLabels - 1; }
        static string Stats(List<double> t) { var s = t.OrderBy(v => v).ToList(); return $"median {s[s.Count / 2]:F2} ms, mean {s.Average():F2}, p95 {s[s.Count * 95 / 100]:F2}, max {s[^1]:F2}"; }
        Console.WriteLine($"     512² raster, 4 classes: FromRaster {build:F0} ms on {workers.Scheduler.ThreadCount} threads; Stamp of 8 x 8 cells {Stats(stamp)}");
        Console.WriteLine($"     Refresh after placing or removing it: one thread {Stats(single)}; {workers.Scheduler.ThreadCount} threads {Stats(multi)}");
        Console.WriteLine($"     labels: {incremental} class refreshes by union, {full} by a full flood");
        var fresh = LayeredNavigationGrid.FromRaster(raster, [], radii, 100, workers.Scheduler);
        Check.That(Difference(grid, fresh) == null, "still equal to a fresh build");
        double median = Math.Min(single.OrderBy(v => v).ElementAt(single.Count / 2), multi.OrderBy(v => v).ElementAt(multi.Count / 2));
        Check.That(median < 2, $"a structure's refresh under 2 ms (median {median:F2} ms)");
    }
}
