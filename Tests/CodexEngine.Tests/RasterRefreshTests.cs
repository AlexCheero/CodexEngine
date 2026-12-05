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
            for (int q = 0; q < x.SectorCount; q++) for (int k = 0; k < x.Sectors[q].ExitCount; k++) incoming[x.Sectors[q].Exits[k].To]++;
            for (int r = 0; r < x.SectorCount; r++)
            {
                var s = x.Sectors[r];
                var t = y.Sectors[r];
                if (s.Count != t.Count || s.SumX != t.SumX || s.SumZ != t.SumZ || s.SumH != t.SumH) return $"class {p} region {r}: size or sums";
                for (int i = 0; i < s.Count; i++) if (s.Nodes[i] != t.Nodes[i]) return $"class {p} region {r}: node order";
                if (s.ExitCount != t.ExitCount || s.EntranceCount != t.EntranceCount) return $"class {p} region {r}: {s.ExitCount}/{t.ExitCount} exits, {s.EntranceCount}/{t.EntranceCount} entrances";
                for (int j = 0; j < s.ExitCount; j++)
                {
                    var u = s.Exits[j];
                    var v = t.Exits[j];
                    if (u.To != v.To || u.From != v.From || u.From != r || u.TransitCost != v.TransitCost) return $"class {p} region {r} exit {j}: to {u.To}/{v.To}, from {u.From}/{v.From}, cost {u.TransitCost}/{v.TransitCost}";
                    if (u.Run != v.Run) return $"class {p} region {r} exit {j}: run {u.Run}/{v.Run}";
                    if (u.Reverse == null || v.Reverse == null || u.Reverse.From != v.Reverse.From || u.Reverse.To != v.Reverse.To || u.Reverse.Run != v.Reverse.Run || u.Reverse.To != r) return $"class {p} region {r} exit {j}: reverse";
                    // the reverse: the target's first portal back, of the same run when there is one
                    var backs = x.Sectors[u.To].Exits.AsSpan(0, x.Sectors[u.To].ExitCount).ToArray().Where(q => q.To == r).ToList();
                    if (!ReferenceEquals(backs.FirstOrDefault(q => q.Run == u.Run) ?? backs.FirstOrDefault(), u.Reverse)) return $"class {p} region {r} exit {j}: reverse object";
                    for (int i = 0; i < s.Count; i++)
                        if (u.Next[i] != v.Next[i] || u.Distance[i] != v.Distance[i]) return $"class {p} region {r} exit {j} local {i}: next {u.Next[i]}/{v.Next[i]}, distance {u.Distance[i]}/{v.Distance[i]}";
                    if (u.LandCount != v.LandCount || !u.Lands.AsSpan(0, u.LandCount).SequenceEqual(v.Lands.AsSpan(0, v.LandCount))) return $"class {p} region {r} exit {j}: landings";
                    if (s.ExitIndex[j] != u.Index || t.ExitIndex[j] != v.Index) return $"class {p} region {r} exit {j}: ids";
                    // relaxations: one per entrance, in entrance order (ids differ between the grids; weights must not)
                    int ua = u.Index * x.RelaxStride, va = v.Index * y.RelaxStride;
                    if (x.Relax[ua] != s.EntranceCount || y.Relax[va] != t.EntranceCount) return $"class {p} region {r} exit {j}: relaxation count";
                    for (int i = 0; i < s.EntranceCount; i++)
                        if (x.Relax[ua + 1 + 2 * i] != s.Entrances[i].Index || y.Relax[va + 1 + 2 * i] != t.Entrances[i].Index || x.Relax[ua + 2 + 2 * i] != y.Relax[va + 2 + 2 * i])
                            return $"class {p} region {r} exit {j} entrance {i}: weight {x.Relax[ua + 2 + 2 * i]}/{y.Relax[va + 2 + 2 * i]}";
                }
                // entrances: every neighbour portal into the region, in a fixed order
                if (incoming[r] != s.EntranceCount) return $"class {p} region {r}: {s.EntranceCount} entrances of {incoming[r]} portals in";
                for (int j = 0; j < s.EntranceCount; j++)
                    if (s.Entrances[j].From != t.Entrances[j].From || s.Entrances[j].Run != t.Entrances[j].Run || s.Entrances[j].To != r || t.Entrances[j].To != r) return $"class {p} region {r} entrance {j}";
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
