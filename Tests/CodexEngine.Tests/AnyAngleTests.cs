using System.Diagnostics;
using CodexEngine.Navigation;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>Any-angle queries over raster grids (X7): taut routes, Remaining, legs and the start rule.</summary>
static class AnyAngleTests
{
    static uint seed;
    static int Rand(int n) { seed = seed * 1664525 + 1013904223; return (int)((seed >> 8) % (uint)n); }

    const int Cell = 100;

    // An open raster with random rectangular footprints, 100 units per cell and per metre.
    static NavigationRaster Footprints(int w, int l, int count, int maxSide)
    {
        var t = new byte[w * l];
        for (int i = 0; i < count; i++)
        {
            int x = 1 + Rand(w - 2), z = 1 + Rand(l - 2), sw = 1 + Rand(maxSide), sl = 1 + Rand(maxSide);
            for (int zz = z; zz < Math.Min(l - 1, z + sl); zz++) for (int xx = x; xx < Math.Min(w - 1, x + sw); xx++) t[zz * w + xx] = 1;
        }
        return new NavigationRaster(w, l, Cell, -w * Cell / 2, -l * Cell / 2, t);
    }

    static LayeredNavigationGrid GridOf(NavigationRaster r, params int[] radii) => LayeredNavigationGrid.FromRaster(r, [], radii, 100);

    static double Length(NavPoint a, NavPoint b) => Math.Sqrt((double)(b.X - a.X) * (b.X - a.X) + (double)(b.Z - a.Z) * (b.Z - a.Z));

    // The taut route from a node's centre: its centre, then every leg's bend down to the target.
    static List<NavPoint> Taut(LayeredNavigation nav, int node, int p)
    {
        var points = new List<NavPoint> { nav.Grid.CenterOf(node) };
        for (int n = node, guard = 0; guard < 10000; guard++)
        {
            int a = nav.Anchor(n, p);
            Check.That(a >= 0, "a reachable node has an anchor");
            if (a == n)
            {
                if (points.Count == 1) points.Add(nav.Bend(a, p)); // the goal span: its leg ends at the target
                break;
            }
            points.Add(nav.Bend(a, p));
            n = a;
        }
        return points;
    }

    // ---- the visibility-graph reference

    // Shortest path for a disc of the radius between two points among the raster's blocked cells, over a visibility
    // graph of points on (just outside) every convex blocked corner's arc (five on the corner's outward quarter circle), edges by
    // the exact capsule sweep. Slightly longer than the true optimum, which wraps the corners' arcs.
    sealed class Visibility
    {
        readonly NavigationRaster r;
        readonly int radius;
        readonly List<NavPoint> points = new();
        readonly List<(int To, double Length)>[] edges;

        public Visibility(NavigationRaster raster, int radius)
        {
            r = raster; this.radius = radius;
            for (int vz = 1; vz < r.Length; vz++)
                for (int vx = 1; vx < r.Width; vx++)
                {
                    // the four cells around grid vertex (vx, vz): exactly one blocked makes a convex corner
                    int blocked = 0, bx = 0, bz = 0;
                    for (int dz = -1; dz <= 0; dz++)
                        for (int dx = -1; dx <= 0; dx++)
                            if (r.Blocked(vx + dx, vz + dz)) { blocked++; bx = dx; bz = dz; }
                    if (blocked != 1) continue;
                    int ox = bx == 0 ? -1 : 1, oz = bz == 0 ? -1 : 1; // outward from the blocked cell
                    double cx = r.OriginX + vx * Cell, cz = r.OriginZ + vz * Cell;
                    // the corner's quarter circle, on a circumscribed polygon so lines between neighbouring samples
                    // stay outside it, rounded away from the corner
                    double d = radius / Math.Cos(Math.PI / 16) + 1;
                    for (int k = 0; k <= 4; k++)
                    {
                        double angle = k * Math.PI / 8;
                        Add(new NavPoint((int)(cx + ox * Math.Ceiling(d * Math.Cos(angle))), 0, (int)(cz + oz * Math.Ceiling(d * Math.Sin(angle)))));
                    }
                    // and the centres of the three open cells at the corner, for gaps a body only just passes
                    Add(new NavPoint((int)cx + ox * Cell / 2, 0, (int)cz + oz * Cell / 2));
                    Add(new NavPoint((int)cx - ox * Cell / 2, 0, (int)cz + oz * Cell / 2));
                    Add(new NavPoint((int)cx + ox * Cell / 2, 0, (int)cz - oz * Cell / 2));
                }
            edges = new List<(int, double)>[points.Count + 2];
            for (int i = 0; i < edges.Length; i++) edges[i] = new();
            for (int i = 0; i < points.Count; i++)
                for (int j = i + 1; j < points.Count; j++)
                    if (Sweep(points[i], points[j])) { double d = Length(points[i], points[j]); edges[i].Add((j, d)); edges[j].Add((i, d)); }
        }

        public int Count => points.Count;
        public int Seen(NavPoint a) { int c = 0; foreach (var q in points) if (Sweep(a, q)) c++; return c; }
        void Add(NavPoint q) { if (r.DiscClear(q.X, q.Z, radius)) points.Add(q); }
        bool Sweep(NavPoint a, NavPoint b) => r.ClearSweep(a.X, a.Z, b.X, b.Z, radius);

        // The shortest path from s to t over the corner points plus extra points (both ends included).
        public double Shortest(NavPoint s, NavPoint t, List<NavPoint> extra)
        {
            if (Sweep(s, t)) return Length(s, t);
            var all = new List<NavPoint>(points);
            all.AddRange(extra);
            int n = all.Count, fixedCount = points.Count, T = n + 1;
            var dist = new double[n + 2]; Array.Fill(dist, double.PositiveInfinity);
            var toT = new double[n];
            for (int i = 0; i < n; i++) toT[i] = Sweep(all[i], t) ? Length(all[i], t) : double.PositiveInfinity;
            var queue = new PriorityQueue<int, double>();
            for (int i = 0; i < n; i++) if (Sweep(s, all[i])) { dist[i] = Length(s, all[i]); queue.Enqueue(i, dist[i]); }
            while (queue.TryDequeue(out int v, out double d))
            {
                if (d != dist[v]) continue;
                if (v == T) return d;
                if (toT[v] < double.PositiveInfinity && d + toT[v] < dist[T]) { dist[T] = d + toT[v]; queue.Enqueue(T, dist[T]); }
                void Relax(int to, double len) { if (d + len < dist[to]) { dist[to] = d + len; queue.Enqueue(to, dist[to]); } }
                if (v < fixedCount) foreach (var (to, len) in edges[v]) Relax(to, len);
                // edges of the extra points, tested on demand
                for (int j = fixedCount; j < n; j++) if (j != v && Sweep(all[v], all[j])) Relax(j, Length(all[v], all[j]));
                if (v >= fixedCount) for (int j = 0; j < fixedCount; j++) if (Sweep(all[v], all[j])) Relax(j, Length(all[v], all[j]));
            }
            return dist[T];
        }
    }

    // The exact shortest grid path (octile steps between centres over the class's links): its length, and the centres
    // where it turns.
    static double Octile(LayeredNavigationGrid g, int p, int s, int t, List<NavPoint> turns)
    {
        var dist = new double[g.NodeCount]; Array.Fill(dist, double.PositiveInfinity);
        var from = new int[g.NodeCount];
        var q = new PriorityQueue<int, double>(); dist[s] = 0; q.Enqueue(s, 0);
        while (q.TryDequeue(out int v, out double d))
        {
            if (d != dist[v]) continue;
            if (v == t)
            {
                turns.Clear();
                for (int n = t; n != s; n = from[n])
                {
                    int m = from[n];
                    if (m != s && g.Column[n] - g.Column[m] != g.Column[m] - g.Column[from[m]]) turns.Add(g.CenterOf(m));
                }
                return d;
            }
            for (int k = 0; k < g.NeighborCount(v); k++)
            {
                var e = g.Edge(v, k);
                if ((e.Profiles & (1 << p)) == 0 || e.To == v) continue;
                double nd = d + Length(g.CenterOf(v), g.CenterOf(e.To));
                if (nd < dist[e.To]) { dist[e.To] = nd; from[e.To] = v; q.Enqueue(e.To, nd); }
            }
        }
        return double.PositiveInfinity;
    }

    static int RandomNode(LayeredNavigation nav, int p, NavigationRaster r)
    {
        var g = nav.Grid;
        for (int tries = 0; tries < 10000; tries++)
        {
            int n = Rand(g.NodeCount);
            if ((g.Profiles(n) & (1 << p)) != 0 && nav.RouteCost(n, p) != int.MaxValue) return n;
        }
        return -1;
    }

    [Test]
    public static void TautRoutesAreClearAndNearOptimal()
    {
        // Every leg of a taut route sweeps clear at the leg radius. Its length is compared with a visibility-graph optimum
        // on the routes whose field descent is as short as the exact grid path: elsewhere the hierarchical field (portal
        // flows between 12 x 12 regions) has already taken a longer way round, which no pulling taut can undo.
        seed = 4242;
        double ratioSum = 0, worst = 0, allSum = 0; int routes = 0, legs = 0, all = 0;
        int[] radii = [50, 150];
        var turns = new List<NavPoint>();
        for (int round = 0; round < 8; round++)
        {
            var r = Footprints(40, 40, 14, 5);
            var grid = GridOf(r, radii);
            var nav = new LayeredNavigation(grid);
            for (int p = 0; p < radii.Length; p++)
            {
                var vis = new Visibility(r, radii[p]);
                for (int goalRound = 0; goalRound < 4; goalRound++)
                {
                    int goalNode = -1;
                    for (int t = 0; t < 1000 && goalNode < 0; t++) { int n = Rand(grid.NodeCount); if ((grid.Profiles(n) & (1 << p)) != 0) goalNode = n; }
                    var target = grid.CenterOf(goalNode);
                    nav.Rebuild(target, 1 << p);
                    for (int q = 0; q < 12; q++)
                    {
                        int start = RandomNode(nav, p, r);
                        if (start < 0 || start == goalNode) continue;
                        var route = Taut(nav, start, p);
                        double length = 0;
                        for (int i = 1; i < route.Count; i++)
                        {
                            Check.That(nav.ClearSweep(route[i - 1], route[i], radii[p]), $"leg {route[i - 1]} -> {route[i]} sweeps clear at {radii[p]}");
                            length += Length(route[i - 1], route[i]);
                            legs++;
                        }
                        Check.That(Math.Abs(nav.Remaining(start, p) - length) <= route.Count, $"Remaining {nav.Remaining(start, p)} is the route's length {length:F1}");
                        double descent = 0;
                        for (int n = start; nav.Next(n, p) != n; n = nav.Next(n, p)) descent += Length(grid.CenterOf(n), grid.CenterOf(nav.Next(n, p)));
                        double octile = Octile(grid, p, start, goalNode, turns);
                        double best = vis.Shortest(route[0], target, turns);
                        Check.That(best <= octile + 1e-6, "the reference is no longer than the grid path");
                        allSum += length / best; all++;
                        if (descent > octile * 1.001) continue;
                        double ratio = length / best;
                        ratioSum += ratio; worst = Math.Max(worst, ratio); routes++;
                    }
                }
            }
        }
        double mean = ratioSum / routes;
        Console.WriteLine($"     {all} taut routes, {legs} legs, all clear. Against the visibility-graph optimum: mean {mean:F4}, worst {worst:F4} " +
                          $"over the {routes} whose field descent is optimal; mean {allSum / all:F4} over all (the field's own detours included)");
        Check.That(routes >= all / 3, "most routes have an optimal descent");
        Check.That(mean <= 1.02, $"mean ratio {mean:F4} within 2%");
        Check.That(allSum / all <= 1.02, $"mean ratio over all routes {allSum / all:F4} within 2% (X11: the descent itself is near optimal)");
    }

    // ---- the start rule

    const int BodyRadius = 62, Step = 8, OldReach = 300;

    // A 30 x 30 open raster with one 4 x 4 footprint in the middle: box [-200, 200]².
    static (NavigationRaster, LayeredNavigation) Footprint()
    {
        var t = new byte[30 * 30];
        for (int z = 13; z < 17; z++) for (int x = 13; x < 17; x++) t[z * 30 + x] = 1;
        var r = new NavigationRaster(30, 30, Cell, -1500, -1500, t);
        var classes = new int[1]; var classRadius = new int[1];
        ClearanceClasses.Collapse(Cell, [BodyRadius], classes, classRadius);
        return (r, new LayeredNavigation(GridOf(r, classRadius[0])));
    }

    // The old rule (pre-ECS Travel.TravelDirection): the own leg when a sampled test over a short reach passes, else a
    // step back to the centre of the node the body routes from.
    static NavPoint OldLeg(LayeredNavigation nav, NavigationRaster r, NavPoint from)
    {
        int node = nav.LegNode(from, 0);
        var bend = nav.Bend(nav.Anchor(node, 0), 0);
        double length = Length(from, bend);
        double reach = Math.Min(length, OldReach);
        bool starts = length > 0;
        for (double d = 0; starts && d <= reach; d = d >= reach ? reach + 1 : Math.Min(reach, d + 50))
            starts = r.DiscClear((int)(from.X + (bend.X - from.X) * d / length), (int)(from.Z + (bend.Z - from.Z) * d / length), BodyRadius);
        return starts ? bend : nav.Grid.CenterOf(node);
    }

    // Walks a body 8 units a tick toward the rule's target. Returns the ticks to arrive (-1 never) and counts the
    // switches back to the target before the last one (A -> B -> A). A target is the old rule's point and the new rule's
    // key: the new rule's point for one target moves while the body rejoins a grazed line (LegSweepMargin).
    static int Walk(LayeredNavigation nav, NavigationRaster r, NavPoint start, NavPoint goal, bool old, out int reversals, out int switches)
    {
        reversals = switches = 0;
        var pos = start; int keep = -1;
        long previous = 0, last = 0; bool any = false;
        for (int tick = 0; tick < 3000; tick++)
        {
            if (Length(pos, goal) <= 1) return tick;
            NavPoint end;
            if (old) end = OldLeg(nav, r, pos);
            else { keep = nav.Leg(pos, 0, BodyRadius, OldReach, keep, out end); Check.That(keep >= 0, "the new rule finds a leg"); }
            long target = old ? ((long)end.X << 32) ^ (uint)end.Z : keep;
            if (!any || target != last)
            {
                if (any) { switches++; if (switches > 1 && target == previous) reversals++; }
                previous = last; last = target; any = true;
            }
            double d = Length(pos, end);
            if (d <= Step) pos = end;
            else pos = new NavPoint(pos.X + (int)Math.Round((end.X - pos.X) * Step / d), pos.Y, pos.Z + (int)Math.Round((end.Z - pos.Z) * Step / d));
            Check.That(old || r.DiscClear(pos.X, pos.Z, BodyRadius - 2), $"the new rule keeps the body clear at {pos}");
        }
        return -1;
    }

    [Test]
    public static void StartRuleNeverReverses()
    {
        // The livelock of NavBaseline.md (cause 1): a body tangent to a footprint corner, 8 units a tick toward its
        // target. Under the old rule (a sampled test over a short reach, else a step back to the node's centre) the
        // target flips between the bend and the centre as the reach window slides onto the corner; under the start rule
        // (the whole leg sweeps clear, with keep) the target never returns to the one before, and the body arrives.
        var (r, nav) = Footprint();
        NavPoint[] goals = [new(600, 0, 600), new(0, 0, 900), new(900, 0, 300), new(300, 0, 900), new(900, 0, -300), new(-300, 0, 900), new(700, 0, 0)];
        NavPoint[] corners = [new(-200, 0, 200), new(200, 0, 200), new(-200, 0, -200), new(200, 0, -200)];
        int starts = 0, oldReversals = 0, oldWorst = 0, oldFlipping = 0, oldSwitches = 0, newSwitches = 0;
        long oldTicks = 0, newTicks = 0;
        foreach (var goal in goals)
        {
            nav.Rebuild(goal, 1);
            foreach (var c in corners)
                for (int deg = 0; deg < 360; deg += 5)
                {
                    double a = deg * Math.PI / 180;
                    var start = new NavPoint(c.X + (int)Math.Round(BodyRadius * Math.Cos(a)), 0, c.Z + (int)Math.Round(BodyRadius * Math.Sin(a)));
                    if (!r.DiscClear(start.X, start.Z, BodyRadius)) continue; // inside the footprint's rounded box
                    starts++;
                    int tn = Walk(nav, r, start, goal, false, out int reversals, out int switches);
                    Check.That(reversals == 0, $"new rule from {start} to {goal}: {reversals} returns to the previous target");
                    Check.That(tn >= 0, $"new rule from {start} to {goal}: arrives");
                    newTicks += tn; newSwitches += switches;
                    int to = Walk(nav, r, start, goal, true, out int oldRev, out int oldSw);
                    oldReversals += oldRev; oldWorst = Math.Max(oldWorst, oldRev); oldSwitches += oldSw;
                    if (oldRev > 0) oldFlipping++;
                    oldTicks += to < 0 ? 3000 : to;
                }
        }
        Console.WriteLine($"     {starts} starts tangent to a corner: old rule {oldReversals} returns to the previous target ({oldFlipping} starts, at most {oldWorst} in one), " +
                          $"{oldSwitches} target switches, {oldTicks} ticks; start rule 0 returns, {newSwitches} switches, {newTicks} ticks, all arrive");
        Check.That(oldFlipping > 0 && oldWorst >= 4, "the fixture catches the old rule's flip-flop");
    }

    [Test]
    public static void RemainingFromDropsByTheDistanceWalked()
    {
        // Bodies walk their legs 8 units a tick on random rasters; RemainingFrom falls by the distance walked each tick.
        // Not quite every tick: the leg of the node a body stands in is drawn from the node's centre, and where a body
        // walking past a corner crosses a node whose centre does not see the body's bend, the value rises a little and
        // falls back on the next node.
        seed = 9001;
        int ticks = 0, exact = 0, worse = 0, better = 0; long walked = 0, dropped = 0; double worstExtra = 0;
        for (int round = 0; round < 6; round++)
        {
            var r = Footprints(36, 36, 12, 4);
            var nav = new LayeredNavigation(GridOf(r, 50));
            int goalNode = RandomOpen(nav.Grid);
            nav.Rebuild(nav.Grid.CenterOf(goalNode), 1);
            var goal = nav.Target(0);
            for (int q = 0; q < 8; q++)
            {
                int startNode = RandomNode(nav, 0, r);
                var pos = nav.Grid.CenterOf(startNode);
                int keep = -1;
                for (int tick = 0; tick < 4000 && Length(pos, goal) > 1; tick++)
                {
                    int before = nav.RemainingFrom(pos, nav.LegNode(pos, 0), 0);
                    keep = nav.Leg(pos, 0, 50, 300, keep, out var end);
                    Check.That(keep >= 0, "a leg");
                    double d = Length(pos, end);
                    var next = d <= Step ? end : new NavPoint(pos.X + (int)Math.Round((end.X - pos.X) * Step / d), 0, pos.Z + (int)Math.Round((end.Z - pos.Z) * Step / d));
                    int after = nav.RemainingFrom(next, nav.LegNode(next, 0), 0);
                    int step = (int)Math.Round(Length(pos, next));
                    int drop = before - after;
                    ticks++; walked += step; dropped += drop;
                    if (Math.Abs(drop - step) <= 1) exact++;
                    else if (drop < step - 1) { worse++; worstExtra = Math.Max(worstExtra, step - drop); }
                    else better++;
                    pos = next;
                }
                Check.That(Length(pos, goal) <= 1, "the body arrives");
            }
        }
        Console.WriteLine($"     {ticks} ticks: RemainingFrom fell by the step ±1 on {exact}, less on {worse} (at most {worstExtra} less), more on {better}; walked {walked}, fell {dropped}");
        Check.That(exact >= ticks * 97 / 100, "falls by the distance walked on 97% of ticks");
        Check.That(Math.Abs(dropped - walked) <= walked / 100, "and by the whole walk within 1%");
    }

    static int RandomOpen(LayeredNavigationGrid g)
    {
        while (true) { int n = Rand(g.NodeCount); if (g.Profiles(n) != 0) return n; }
    }

    // ---- determinism, threads, allocation, cost

    // Routers on one grid, each toward its own target, with bodies' points to query.
    static (LayeredNavigationGrid Grid, NavPoint[] Targets, NavPoint[] Points) Field(int routers, int points)
    {
        seed = 777;
        var r = Footprints(64, 64, 40, 5);
        var grid = GridOf(r, 50, 150);
        var targets = new NavPoint[routers];
        for (int i = 0; i < routers; i++) targets[i] = grid.CenterOf(RandomOpen(grid));
        var pts = new NavPoint[points];
        for (int i = 0; i < points; i++)
        {
            var c = grid.CenterOf(RandomOpen(grid));
            pts[i] = new(c.X - 40 + Rand(81), 0, c.Z - 40 + Rand(81));
        }
        return (grid, targets, pts);
    }

    // Every query of one router over the points, into its row of results.
    static void QueryAll(LayeredNavigation nav, NavPoint[] points, Span<long> results)
    {
        int at = 0;
        for (int i = 0; i < points.Length; i++)
        {
            int p = i & 1;
            int node = nav.LegNode(points[i], p);
            int keep = nav.Leg(points[i], p, 40, 300, i > 0 ? (int)results[at - 1] : -1, out var end, (i & 3) == 0 ? new NavPoint(60, 0, -30) : default);
            results[at++] = keep;
            var wide = end;
            nav.SpreadLeg(points[i], p, 40, 300, keep, ref wide, (i & 1) * 600, (i & 2) * 300);
            results[at++] = ((long)end.X << 32) ^ (uint)end.Z ^ ((long)wide.X << 16) ^ wide.Z;
            results[at++] = ((long)nav.Anchor(node, p) << 32) ^ (uint)nav.Remaining(node, p);
            results[at++] = nav.RemainingFrom(points[i], node, p);
            bool far = nav.FarthestLegEnd(points[i], node, p, 40, 3, out var f);
            results[at++] = far ? ((long)f.X << 32) ^ (uint)f.Z : -1;
            int choke = nav.Choke(points[i], p, 1500, 250, out var ca, out int cd);
            results[at - 1] ^= ((long)choke << 40) ^ ((long)cd << 20) ^ ca.X ^ ((long)ca.Z << 8);
        }
    }

    // A body walking toward its Leg in whole-unit steps (each component rounded, inside the step circle), refused when
    // the step would overlap blocked ground; true when it gets 2 km down toward the goal in the ticks given.
    static bool WalksIn(LayeredNavigation nav, NavigationRaster r, NavPoint from, NavPoint goal, int radius, int step, int ticks)
    {
        int key = -1;
        for (int t = 0; t < ticks; t++)
        {
            if (Math.Abs(from.Z - goal.Z) < 3000) return true;
            key = nav.Leg(from, 0, radius, 300, key, out var end);
            // A target under the body's feet yields no step (a mover arrives within its own tolerance): never within an eighth
            // of a cell unless it is the goal.
            if (nav.LegSweepMargin >= 0 && Length(from, end) < Cell / 8 && Length(end, goal) > 1) return false;
            long dx = end.X - from.X, dz = end.Z - from.Z, ax = Math.Abs(dx), az = Math.Abs(dz);
            if (dx == 0 && dz == 0) continue;
            long sx = dx, sz = dz;
            if (dx * dx + dz * dz > (long)step * step)
            {
                // Nearest components inside the step circle, trimming the one that overshoots its exact share most (a small
                // sideways share rounds away).
                long length = (long)Math.Sqrt(dx * dx + dz * dz);
                sx = (ax * step + length / 2) / length; sz = (az * step + length / 2) / length;
                while (sx * sx + sz * sz > (long)step * step)
                {
                    if (sx != 0 && (sz == 0 || sx * length - ax * step >= sz * length - az * step)) --sx; else --sz;
                }
                sx = dx < 0 ? -sx : sx; sz = dz < 0 ? -sz : sz;
            }
            var next = new NavPoint(from.X + (int)sx, 0, from.Z + (int)sz);
            if (r.DiscClear(next.X, next.Z, radius)) from = next;
        }
        return Math.Abs(from.Z - goal.Z) < 3000;
    }

    [Test]
    public static void LegToleratesRoundingAtAGrazingCorner()
    {
        // One blocked cell [8700, 8800] x [-2100, -2000]; the route runs south down x = 8650, the cell centres, 50 from its
        // west side, toward a goal 5 km away. A body of radius 48 just east of the line grazes the cell's corner (8700, -2000)
        // by a fraction of a unit: a target it sweeps to by that fraction is lost after one rounded step (the small sideways
        // share rounds away), and without a margin it turned back to its node's centre and forth again forever.
        const int w = 40, l = 80;
        var t = new byte[w * l];
        t[59 * w + 27] = 1;
        var r = new NavigationRaster(w, l, Cell, 6000, -8000, t);
        var goal = new NavPoint(8374, 0, -7151);
        foreach (int margin in new[] { -1, 0 })
        {
            var nav = new LayeredNavigation(GridOf(r, 48)) { LegSweepMargin = margin };
            nav.Rebuild(goal, 1);
            int stalled = 0, tried = 0;
            for (int x = 8645; x <= 8653; x++)
                for (int z = -1995; z <= -1940; z += 5)
                {
                    if (!r.DiscClear(x, z, 48)) continue;
                    tried++;
                    if (!WalksIn(nav, r, new NavPoint(x, 0, z), goal, 48, 8, 900)) stalled++;
                }
            if (margin < 0) Check.That(stalled > 0, $"without the margin some starts stall ({stalled} of {tried}): the case is live");
            else Check.That(tried > 50 && stalled == 0, $"every start walks past the corner: {stalled} of {tried} stalled");
            if (margin < 0) continue;
            int key = nav.Leg(new NavPoint(8653, 0, -1980), 0, 48, 300, -1, out var end);
            Check.That(key >= 0 && r.ClearSweep(8653, -1980, end.X, end.Z, 48 + 2), $"a new target sweeps clear with the margin ({end.X}, {end.Z})");
        }
    }

    [Test]
    public static void LegDoesNotTurnBackAtAGrazedCorner()
    {
        // The grazing-corner raster above: one blocked cell [8700, 8800] x [-2100, -2000], the route south down x = 8650.
        // A body just past its node's centre and a few units off the line grazes the corner on every way down the descent,
        // the next node included. It used to fall back to its own node's centre behind it (north), turning round on every
        // tick; it now walks back onto the line ahead of it, so no leg from beside the corner points north.
        const int w = 40, l = 80;
        var t = new byte[w * l];
        t[59 * w + 27] = 1;
        var r = new NavigationRaster(w, l, Cell, 6000, -8000, t);
        var goal = new NavPoint(8374, 0, -7151);
        foreach (int margin in new[] { 0, 2 })
        {
            var nav = new LayeredNavigation(GridOf(r, 48)) { LegSweepMargin = margin };
            nav.Rebuild(goal, 1);
            int tried = 0, back = 0;
            for (int x = 8640; x <= 8660; x++)
                for (int z = -2040; z <= -1950; z++)
                {
                    if (!r.DiscClear(x, z, 48)) continue;
                    tried++;
                    int key = nav.Leg(new NavPoint(x, 0, z), 0, 48, 300, -1, out var end);
                    if (key < 0 || end.Z > z) back++;
                }
            Check.That(tried > 500 && back == 0, $"margin {margin}: {back} of {tried} starts beside the corner get a leg back north");
        }
    }

    [Test]
    public static void ChokeFindsTheDoorAhead()
    {
        // A wall down x 2000..2100 with doors: one cell at z 2000..2100, five cells at z 3000..3500. The goal lies beyond it.
        const int w = 40;
        var t = new byte[w * w];
        for (int z = 0; z < w; z++) if (z != 20 && (z < 30 || z >= 35)) t[z * w + 20] = 1;
        var r = new NavigationRaster(w, w, Cell, 0, 0, t);
        var nav = new LayeredNavigation(GridOf(r, 40));
        nav.Rebuild(new NavPoint(3550, 0, 2050), 1);
        var from = new NavPoint(550, 0, 2050);
        int node = nav.Choke(from, 0, 3000, 150, out var at, out int distance);
        Check.That(node >= 0 && at.X == 2050 && at.Z == 2050, $"the one-cell door is the choke ({at.X}, {at.Z})");
        Check.That(Math.Abs(distance - 1500) <= 100, $"its route distance is about 15 m ({distance})");
        Check.That(nav.Choke(from, 0, 3000, 50, out _, out _) < 0, "a door wider than the width asked is no choke");
        Check.That(nav.Choke(from, 0, 1000, 150, out _, out _) < 0, "out of reach");
        // Through the wide door: no choke for 1.5 m, one for 6 m.
        nav.Rebuild(new NavPoint(3550, 0, 3250), 1);
        var low = new NavPoint(550, 0, 3250);
        Check.That(nav.Choke(low, 0, 3000, 150, out _, out _) < 0, "the five-cell door is no choke at 1.5 m");
        Check.That(nav.Choke(low, 0, 3000, 600, out var wide, out _) >= 0 && wide.X >= 1900 && wide.X <= 2150, $"but is one at 6 m ({wide.X}, {wide.Z})");
        // Open ground: nothing.
        Check.That(nav.Choke(new NavPoint(2550, 0, 1050), 0, 3000, 150, out _, out _) < 0, "past the wall the way is open");
    }

    [Test]
    public static void SpreadLegTakesABendWide()
    {
        // A block of cells x 10..24, z 10..24 on 40 x 40; from the north-west to the south-east the route turns clockwise
        // round the block's corner at (2500, 2500).
        const int w = 40;
        var t = new byte[w * w];
        for (int z = 10; z < 25; z++) for (int x = 10; x < 25; x++) t[z * w + x] = 1;
        var r = new NavigationRaster(w, w, Cell, 0, 0, t);
        var grid = GridOf(r, 50);
        var nav = new LayeredNavigation(grid);
        var target = new NavPoint(3550, 0, 550);
        nav.Rebuild(target, 1);
        var from = new NavPoint(550, 0, 3050);
        int key = nav.Leg(from, 0, 40, 300, -1, out var bend);
        Check.That(key >= 0 && bend.X >= 2500 && bend.Z >= 2500 && Length(bend, new NavPoint(2500, 0, 2500)) < 200, $"the leg ends at the corner ({bend.X}, {bend.Z})");
        var corner = new NavPoint(2500, 0, 2500);

        var end = bend;
        Check.That(nav.SpreadLeg(from, 0, 40, 300, key, ref end, 0, 0) == key && end.X == bend.X && end.Z == bend.Z, "no spread: the leg as it was");
        end = bend;
        Check.That(nav.SpreadLeg(from, 0, 40, 300, key, ref end, 800, 0) == key && end.X == bend.X && end.Z == bend.Z, "a counter-clockwise spread leaves a clockwise turn alone");

        end = bend;
        int wideKey = nav.SpreadLeg(from, 0, 40, 300, key, ref end, 0, 800);
        double out1 = Length(end, corner) - Length(bend, corner);
        Check.That(wideKey == key && out1 > 400 && Length(end, bend) <= 801, $"a clockwise spread of 800 moves the end out from the corner by {out1:0} ({end.X}, {end.Z})");
        Check.That(end.X > bend.X && end.Z > bend.Z, "outward: north-east of the corner");
        Check.That(r.ClearSweep(from.X, from.Z, end.X, end.Z, 40), "the body sweeps clear to it");

        // A wall north-east of the corner: the spread is halved until both sweeps are clear.
        r.Stamp(9, 27, 27, 3, 3, [1, 1, 1, 1, 1, 1, 1, 1, 1]);
        var walled = new LayeredNavigation(grid);
        walled.Rebuild(target, 1);
        int k2 = walled.Leg(from, 0, 40, 300, -1, out var b2);
        var e2 = b2;
        walled.SpreadLeg(from, 0, 40, 300, k2, ref e2, 0, 2000);
        int anchorAfter = walled.Anchor(k2 >> 1, 0);
        var onward = walled.Bend(anchorAfter, 0);
        Check.That(r.ClearSweep(from.X, from.Z, e2.X, e2.Z, 40) && r.ClearSweep(e2.X, e2.Z, onward.X, onward.Z, 40),
            $"clipped by the wall: ({e2.X}, {e2.Z}) sweeps clear both ways");
        Check.That(Length(e2, b2) < 2000, "shorter than asked");
        r.Unstamp(9, 27, 27, 3, 3, [1, 1, 1, 1, 1, 1, 1, 1, 1]);

        // Standing at its point (farther from the bend than reach), the body takes the next leg: here the goal's.
        nav.Rebuild(target, 1);
        int k3 = nav.Leg(from, 0, 40, 300, -1, out var b3);
        var far = b3;
        nav.SpreadLeg(from, 0, 40, 300, k3, ref far, 0, 1000);
        int stand = nav.Leg(far, 0, 40, 300, -1, out var b4);
        var e4 = b4;
        int moved = nav.SpreadLeg(far, 0, 40, 300, stand, ref e4, 0, 1000);
        Check.That(Length(e4, target) < 100, $"at its point the body walks on to the goal ({e4.X}, {e4.Z}), key {stand} -> {moved}");
    }

    [Test]
    public static void AnchorsIgnoreQueryOrder()
    {
        var (grid, targets, _) = Field(2, 0);
        var a = new LayeredNavigation(grid); var b = new LayeredNavigation(grid);
        a.Rebuild(targets[0], 0b11); b.Rebuild(targets[0], 0b11);
        int n = grid.NodeCount;
        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        for (int i = n - 1; i > 0; i--) { int j = Rand(i + 1); (order[i], order[j]) = (order[j], order[i]); }
        for (int p = 0; p < 2; p++)
        {
            for (int i = 0; i < n; i += 97) Check.That(!b.TryAnchor(order[i], p, out _), "nothing known before a fill; TryAnchor fills nothing");
            for (int i = 0; i < n; i++) b.Anchor(order[i], p);          // shuffled
            for (int i = n - 1; i >= 0; i--) a.Anchor(i, p);            // backward
            for (int i = 0; i < n; i++)
            {
                Check.That(a.Anchor(i, p) == b.Anchor(i, p) && a.Remaining(i, p) == b.Remaining(i, p), $"node {i} class {p}: same anchor whatever the order");
                bool known = b.TryAnchor(i, p, out int anchor);
                if ((grid.Profiles(i) & (1 << p)) != 0) Check.That(known && anchor == a.Anchor(i, p), $"TryAnchor of filled node {i}");
                else Check.That(!known && a.Anchor(i, p) == -1, $"node {i} without the class has no anchor");
            }
        }
        // a new leg radius, a stamp and a rebuild start the cache again
        a.SetLegRadius(0, 200);
        Check.That(!a.TryAnchor(order[1], 0, out _), "a new leg radius empties the cache");
        a.SetLegRadius(0, -1);
        a.Anchor(order[1], 0);
        Check.That(a.TryAnchor(order[1], 0, out _) || (grid.Profiles(order[1]) & 1) == 0, "filled again");
        grid.Raster.Stamp(5, 0, 0, 1, 1, [1]);
        Check.That(!a.TryAnchor(order[1], 0, out _), "a stamp empties the cache");
        grid.Raster.Unstamp(5, 0, 0, 1, 1, [1]);
    }

    [Test]
    public static void SameResultsOnAnyNumberOfJobs()
    {
        const int routers = 24, points = 400;
        var (grid, targets, pts) = Field(routers, points);
        long[] Run(R.RangeWorkers workers)
        {
            var results = new long[routers * points * 5];
            var navs = new LayeredNavigation[routers];
            for (int i = 0; i < routers; i++) { navs[i] = new LayeredNavigation(grid); navs[i].Rebuild(targets[i], 0b11); }
            void Range(int a, int b) { for (int i = a; i < b; i++) QueryAll(navs[i], pts, results.AsSpan(i * points * 5, points * 5)); }
            if (workers == null) Range(0, routers); else workers.Run(routers, 1, Range);
            return results;
        }
        var one = Run(null);
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        for (int round = 0; round < 3; round++)
        {
            var many = Run(workers);
            for (int i = 0; i < one.Length; i++) Check.That(one[i] == many[i], $"result {i} equal on {workers.Scheduler.ThreadCount} threads (round {round})");
        }
        Console.WriteLine($"     {routers} routers x {points} bodies: equal on 1 and {workers.Scheduler.ThreadCount} threads");
    }

    [Test]
    public static void QueriesAllocateNothingOnceWarm()
    {
        var (grid, targets, pts) = Field(4, 200);
        var navs = new LayeredNavigation[2];
        for (int i = 0; i < navs.Length; i++) navs[i] = new LayeredNavigation(grid);
        var results = new long[pts.Length * 5];
        void Pass(int round)
        {
            for (int i = 0; i < navs.Length; i++)
            {
                // a goal moved, a radius set: the cache starts again from the router's pool
                navs[i].Rebuild(targets[(i + round) % targets.Length], 0b11);
                navs[i].SetLegRadius(1, round % 2 == 0 ? -1 : 160);
                QueryAll(navs[i], pts, results);
                navs[i].TryAnchor(grid.Cell(pts[round].X, pts[round].Z), 0, out _);
            }
        }
        for (int i = 0; i < 8; i++) Pass(i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 40; i++) Pass(i);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(bytes == 0, $"{bytes} bytes over 40 rounds");
    }

    [Test]
    public static void AnchorAndLegCost()
    {
        // 256 x 256 cells of 100 units, footprints as in SweepAndBuildCost; one class of 50, routes across the map.
        seed = 8080;
        var r = Footprints(256, 256, 700, 4);
        var grid = GridOf(r, 50);
        var nav = new LayeredNavigation(grid);
        var target = grid.CenterOf(RandomOpen(grid));
        nav.Rebuild(target, 1);
        var starts = new int[64];
        for (int i = 0; i < starts.Length; i++) starts[i] = RandomNode(nav, 0, r);
        var clock = Stopwatch.StartNew();
        double fill = double.MaxValue; long filledNodes = 0; int routeNodes = 0;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            nav.SetLegRadius(0, attempt % 2 == 0 ? 51 : -1); // a fresh cache each time
            clock.Restart();
            for (int i = 0; i < starts.Length; i++) nav.Anchor(starts[i], 0);
            fill = Math.Min(fill, clock.Elapsed.TotalMilliseconds);
        }
        for (int i = 0; i < starts.Length; i++) for (int n = starts[i]; n >= 0 && nav.Next(n, 0) != n; n = nav.Next(n, 0)) routeNodes++;
        for (int n = 0; n < grid.NodeCount; n++) if (nav.TryAnchor(n, 0, out _)) filledNodes++;
        var bodies = new NavPoint[1024];
        for (int i = 0; i < bodies.Length; i++) { var c = grid.CenterOf(RandomNode(nav, 0, r)); bodies[i] = new(c.X - 40 + Rand(81), 0, c.Z - 40 + Rand(81)); }
        foreach (var b in bodies) nav.Anchor(nav.LegNode(b, 0), 0);
        var keeps = new int[bodies.Length]; Array.Fill(keeps, -1);
        double leg = double.MaxValue, remaining = double.MaxValue;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            clock.Restart();
            for (int i = 0; i < bodies.Length; i++) keeps[i] = nav.Leg(bodies[i], 0, 40, 300, keeps[i], out _);
            leg = Math.Min(leg, clock.Elapsed.TotalMilliseconds * 1e6 / bodies.Length);
            clock.Restart();
            int sum = 0;
            for (int i = 0; i < bodies.Length; i++) sum += nav.RemainingFrom(bodies[i], nav.LegNode(bodies[i], 0), 0);
            remaining = Math.Min(remaining, clock.Elapsed.TotalMilliseconds * 1e6 / bodies.Length);
            if (attempt == 2) Thread.Sleep(200);
        }
        Console.WriteLine($"     256²: anchors for {starts.Length} routes ({routeNodes} descent nodes, {filledNodes} filled) in {fill:F2} ms, {fill * 1000 / starts.Length:F0} µs a route; " +
                          $"Leg {leg:F0} ns, RemainingFrom {remaining:F0} ns a body once filled");
    }
}
