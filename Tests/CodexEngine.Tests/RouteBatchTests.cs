using System.Diagnostics;
using CodexEngine.Navigation;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>The escape query (X9) and budgeted, job-parallel field builds (X10).</summary>
static class RouteBatchTests
{
    static uint seed;
    static int Rand(int n) { seed = seed * 1664525 + 1013904223; return (int)((seed >> 8) % (uint)n); }

    static readonly int[] Radii = [50, 150, 212, 250];

    // Clumps and scattered cells of 1 m cells.
    static NavigationRaster Clumps(int side, int density)
    {
        var t = new byte[side * side];
        for (int i = 0; i < side * side; i++) if (Rand(100) < density / 2) t[i] = 1;
        for (int i = 0; i < side * side * density / 1000; i++)
        {
            int x = Rand(side), z = Rand(side), w = 1 + Rand(6), h = 1 + Rand(6);
            for (int zz = z; zz < Math.Min(side, z + h); zz++) for (int xx = x; xx < Math.Min(side, x + w); xx++) t[zz * side + xx] = 1;
        }
        return new NavigationRaster(side, side, 100, -side * 50, 200, t);
    }

    // ---- X9

    // The rule of Escape, by brute force over every cell of the window.
    static int EscapeBrute(LayeredNavigationGrid g, NavPoint p, int radius, int profile, int component, int maxCells, int owner, out NavPoint standAt, out NavPoint step, out int tied)
    {
        var r = g.Raster;
        tied = 0;
        standAt = step = p;
        int tx = r.CellX(p.X), tz = r.CellZ(p.Z);
        bool Ok(int x, int z)
        {
            int n = z * g.Width + x;
            if (profile >= 0 && (g.Occupancy[n] & (1 << profile)) == 0) return false;
            if (profile >= 0 && component >= 0 && g.Component(n, profile) != component) return false;
            return r.ClearSweep(r.CenterX(x), r.CenterZ(z), r.CenterX(x), r.CenterZ(z), radius, owner);
        }
        bool here = r.ClearSweep(p.X, p.Z, p.X, p.Z, radius, owner);
        if (here && r.InRange(tx, tz) && Ok(tx, tz)) { standAt = new(p.X, g.FloorUnits(tz * g.Width + tx), p.Z); step = standAt; return tz * g.Width + tx; }
        int best = -1; long bestD = long.MaxValue;
        for (int z = 0; z < g.Length; z++)
            for (int x = 0; x < g.Width; x++)
            {
                if (Math.Max(Math.Abs(x - tx), Math.Abs(z - tz)) > maxCells || !Ok(x, z)) continue;
                long dx = r.CenterX(x) - (long)p.X, dz = r.CenterZ(z) - (long)p.Z, d = dx * dx + dz * dz;
                if (d < bestD) { bestD = d; best = z * g.Width + x; tied = 0; }   // row-major scan: ties keep the lower node
                else if (d == bestD) tied++;
            }
        if (best < 0) return -1;
        standAt = g.CenterOf(best);
        if (here)
        {
            int k = r.SweepLimit(p.X, p.Z, standAt.X, standAt.Z, radius, owner);
            step = k == 1024 ? standAt : new(p.X + (int)(((long)standAt.X - p.X) * k / 1024), p.Y, p.Z + (int)(((long)standAt.Z - p.Z) * k / 1024));
        }
        return best;
    }

    [Test]
    public static void EscapeMatchesBruteForce()
    {
        seed = 4242;
        int queries = 0, found = 0, ties = 0, inside = 0, walkable = 0, stayed = 0;
        for (int round = 0; round < 12; round++)
        {
            int side = 24 + Rand(24);
            var raster = Clumps(side, 6 + Rand(20));
            var grid = LayeredNavigationGrid.FromRaster(raster, [], Radii, 100);
            // footprints of a few owners, some overlapping
            var stamps = new List<(int Owner, int X, int Z, int W, int H)>();
            for (int i = 0; i < 6; i++)
            {
                int w = 1 + Rand(5), h = 1 + Rand(5), x = Rand(side) - 1, z = Rand(side) - 1;
                var mask = new byte[w * h]; Array.Fill(mask, (byte)1);
                raster.Stamp(10 + i, x, z, w, h, mask);
                stamps.Add((10 + i, x, z, w, h));
            }
            if (round % 3 != 2) grid.Refresh();   // and a grid one stamp behind its raster
            int cell = raster.CellUnits;
            for (int q = 0; q < 700; q++)
            {
                NavPoint p;
                int owner = 0, kind = Rand(5);
                var s = stamps[Rand(stamps.Count)];
                if (kind == 0)
                {   // inside a footprint, its owner left out or not
                    int x = s.X + Rand(s.W), z = s.Z + Rand(s.H);
                    p = new(raster.OriginX + x * cell + Rand(cell + 1), 0, raster.OriginZ + z * cell + Rand(cell + 1));
                    owner = Rand(2) == 0 ? s.Owner : 0;
                }
                else if (kind == 1)  // on a cell corner or centre: ties
                    p = new(raster.OriginX + Rand(side + 1) * cell + (Rand(2) == 0 ? 0 : cell / 2), 0, raster.OriginZ + Rand(side + 1) * cell + (Rand(2) == 0 ? 0 : cell / 2));
                else if (kind == 2)  // at and past the edges
                    p = new(raster.OriginX - 3 * cell + Rand((side + 6) * cell), 0, Rand(2) == 0 ? raster.OriginZ + Rand(2 * cell) - cell : raster.OriginZ + (side - 1) * cell + Rand(2 * cell));
                else
                {
                    p = new(raster.OriginX + Rand(side * cell), 0, raster.OriginZ + Rand(side * cell));
                    if (Rand(3) == 0) owner = s.Owner;
                }
                int profile = Rand(5) - 1;
                int radius = Rand(3) == 0 ? Rand(320) : profile >= 0 ? Radii[profile] : Radii[Rand(4)];
                int component = profile < 0 || Rand(3) == 0 ? -1 : Rand(2) == 0 ? grid.MainComponent(profile) : Rand(Math.Max(1, grid.ComponentCount(profile)));
                int maxCells = Rand(4) == 0 ? Rand(3) : Rand(side);
                int a = grid.Escape(p, radius, profile, component, maxCells, owner, out var at, out var step);
                int b = EscapeBrute(grid, p, radius, profile, component, maxCells, owner, out var at2, out var step2, out int tied);
                Check.That(a == b && at == at2 && step == step2,
                    $"round {round} query {q}: p {p} r {radius} class {profile} comp {component} rings {maxCells} owner {owner}: {a} {at} {step} vs brute {b} {at2} {step2}");
                queries++;
                if (a < 0) continue;
                found++;
                if (step == at) { if (at == new NavPoint(p.X, at.Y, p.Z)) stayed++; else walkable++; }
                if (!raster.ClearSweep(p.X, p.Z, p.X, p.Z, radius, owner)) inside++;
                if (tied > 0) ties++;
            }
        }
        Console.WriteLine($"     {queries} queries: {found} found ({inside} from an overlapping start, {walkable} walkable, {stayed} already free), {ties} with a tie broken row-major");
        Check.That(found > queries / 3 && inside > 200 && walkable > 50 && ties > 20, "the cases occur");
    }

    [Test]
    public static void EscapeThroughOwnFootprintOnly()
    {
        // An open 30 x 30 field; a 5 x 5 footprint stamped on a body in its middle.
        var raster = new NavigationRaster(30, 30, 100, 0, 0, new byte[900]);
        var block = new byte[25]; Array.Fill(block, (byte)1);
        raster.Stamp(7, 12, 12, 5, 5, block);
        var grid = LayeredNavigationGrid.FromRaster(raster, [], Radii, 100);
        var body = new NavPoint(1430, 0, 1450);
        // its own footprint: it walks out
        int a = grid.Escape(body, 40, 0, grid.MainComponent(0), 10, 7, out var at, out var step);
        Check.That(a >= 0 && step == at && grid.Raster.ClearSweep(body.X, body.Z, at.X, at.Z, 40, 7), $"walks out of its own footprint ({at}, step {step})");
        Check.That(at.X == 1150 && at.Z == 1450, $"the nearest side, the left ({at})");
        // another's: placed out, not walked
        a = grid.Escape(body, 40, 0, grid.MainComponent(0), 10, 8, out at, out step);
        Check.That(a >= 0 && step == body && at.X == 1150, $"another's footprint: the same place, no walk ({at}, step {step})");
        // not found past the rings
        Check.That(grid.Escape(body, 40, 0, -1, 1, 8, out _, out _) == -1, "none within one ring");
        // a wider class stands farther out
        a = grid.Escape(body, 150, 1, -1, 10, 7, out at, out _);
        Check.That(a >= 0 && at.X == 1050, $"class 1 stands at its clearance ({at})");
        // equal from many threads, 0 B
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        var points = new NavPoint[4000];
        seed = 99;
        for (int i = 0; i < points.Length; i++) points[i] = new(1000 + Rand(1000), 0, 1000 + Rand(1000));
        var serial = new long[points.Length];
        var jobs = new long[points.Length];
        void Run(int s, int e, long[] into)
        {
            for (int i = s; i < e; i++)
            {
                int n = grid.Escape(points[i], 20 + i % 200, i % 5 - 1, -1, 12, i % 3 == 0 ? 7 : 0, out var x, out var y);
                into[i] = n * 1_000_003L + x.X * 31L + x.Z * 17L + y.X * 7L + y.Z;
            }
        }
        Run(0, points.Length, serial);
        workers.Run(points.Length, 16, (s, e) => Run(s, e, jobs));
        Check.That(serial.AsSpan().SequenceEqual(jobs), "equal on one thread and on jobs");
        long before = GC.GetTotalAllocatedBytes(true);
        long sum = 0;
        for (int i = 0; i < points.Length; i++) sum += grid.Escape(points[i], 60, 1, grid.MainComponent(1), 12, 7, out _, out _);
        long bytes = GC.GetTotalAllocatedBytes(true) - before;
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < points.Length; i++) sum += grid.Escape(points[i], 60, 1, grid.MainComponent(1), 12, 7, out _, out _);
        Console.WriteLine($"     Escape {clock.Elapsed.TotalMilliseconds * 1000 / points.Length:F2} µs a query around a 5 x 5 footprint");
        Check.That(bytes == 0 && sum != 0, $"0 B ({bytes} B)");
    }

    // ---- X10

    // Every route of a router's classes: Next of every node.
    static long[] Routes(LayeredNavigation nav, int mask)
    {
        var g = nav.Grid;
        var all = new long[g.NodeCount * 4];
        for (int p = 0; p < 4; p++)
            if ((mask & (1 << p)) != 0)
                for (int n = 0; n < g.NodeCount; n++) all[p * g.NodeCount + n] = nav.Next(n, p) * 8L + (nav.Goal(p) & 7);
        return all;
    }

    sealed record Plan(NavPoint Target, int Mask, int Priority, long Key);

    // Several ticks of requests against one set of routers; returns the keys taken per tick and the final routes.
    static (string Taken, List<long[]> Routes) Ticks(LayeredNavigationGrid grid, NavigationRaster raster, CodexECS.JobScheduler jobs, int routers, int maxBuilds, int maxCost, out int[] budgetBreaks)
    {
        seed = 515;
        var navs = new LayeredNavigation[routers];
        for (int i = 0; i < routers; i++) navs[i] = new LayeredNavigation(grid);
        var batch = new LayeredRouteBatch(8);
        var log = new System.Text.StringBuilder();
        int breaks = 0, overBudget = 0;
        var masks = new int[routers];
        var block = new byte[16]; Array.Fill(block, (byte)1);
        for (int tick = 0; tick < 40; tick++)
        {
            int requests = tick < 30 ? Rand(8) : 0;
            for (int k = 0; k < requests; k++)
            {
                int i = Rand(routers), mask = 1 + Rand(15);
                masks[i] |= mask;
                batch.Request(navs[i], grid.CenterOf(Rand(grid.NodeCount)), mask, Rand(3), 1000 + i);
            }
            if (tick == 12 || tick == 24)
            {   // a blocker: every built router goes stale and is asked again
                raster.Stamp(5 + tick, 10 + tick, 20, 4, 4, block);
                grid.Refresh();
                for (int i = 0; i < routers; i++) if (navs[i].Stale) batch.Request(navs[i], navs[i].Target(FirstClass(masks[i])), masks[i], 2, 1000 + i);
            }
            batch.Run(jobs, maxBuilds, maxCost);
            log.Append(tick).Append(':');
            for (int k = 0; k < batch.TakenCount; k++) log.Append(batch.TakenKey(k)).Append(',');
            if (batch.TakenCount > 1 && (batch.BuiltCount > maxBuilds || batch.BuiltCost > maxCost)) overBudget++;
            if (batch.Pending > 0) breaks++;
            log.Append(';');
        }
        while (batch.Pending > 0) batch.Run(jobs, maxBuilds, maxCost);
        budgetBreaks = [breaks, overBudget];
        var routes = new List<long[]>();
        for (int i = 0; i < routers; i++) routes.Add(Routes(navs[i], masks[i]));
        return (log.ToString(), routes);
    }

    static int FirstClass(int mask) => System.Numerics.BitOperations.TrailingZeroCount(mask);

    [Test]
    public static void BatchEqualAcrossThreadCounts()
    {
        using var one = new R.RangeWorkers(1);
        using var many = new R.RangeWorkers(Environment.ProcessorCount);
        string first = null;
        List<long[]> reference = null;
        foreach (var jobs in new[] { null, one.Scheduler, many.Scheduler })
        {
            seed = 31;
            var raster = Clumps(72, 12);
            var grid = LayeredNavigationGrid.FromRaster(raster, [], Radii, 100);
            var (taken, routes) = Ticks(grid, raster, jobs, 24, 9, int.MaxValue, out var b);
            Check.That(b[1] == 0, $"budget kept ({b[1]} ticks over)");
            Check.That(b[0] > 5, $"requests wait ({b[0]} ticks left some)");
            if (first == null) { first = taken; reference = routes; continue; }
            Check.That(taken == first, $"the same requests taken on {jobs?.ThreadCount} threads");
            for (int i = 0; i < routes.Count; i++) Check.That(routes[i].AsSpan().SequenceEqual(reference[i]), $"router {i}: equal routes on {jobs?.ThreadCount} threads");
        }
        // the cost budget too
        seed = 31;
        var r2 = Clumps(72, 12);
        var g2 = LayeredNavigationGrid.FromRaster(r2, [], Radii, 100);
        var (_, _) = Ticks(g2, r2, many.Scheduler, 24, 100, 3 * new LayeredNavigation(g2).BuildCost(0), out var b2);
        Check.That(b2[1] == 0 && b2[0] > 5, $"cost budget kept ({b2[1]} over, {b2[0]} waits)");
    }

    [Test]
    public static void BatchFieldsEqualRebuild()
    {
        // A batch's fields equal a plain Rebuild's, Target included, and nothing changes before the batch runs.
        seed = 808;
        var raster = Clumps(80, 10);
        var grid = LayeredNavigationGrid.FromRaster(raster, [], Radii, 100);
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        var batch = new LayeredRouteBatch(4);
        var navs = new LayeredNavigation[20];
        var plain = new LayeredNavigation[20];
        var targets = new NavPoint[20];
        for (int i = 0; i < navs.Length; i++)
        {
            navs[i] = new LayeredNavigation(grid); plain[i] = new LayeredNavigation(grid);
            targets[i] = grid.CenterOf(Rand(grid.NodeCount));
            navs[i].Rebuild(grid.CenterOf(Rand(grid.NodeCount)), 0b1111);
        }
        var before = Routes(navs[3], 0b1111);
        var target3 = navs[3].Target(0);
        for (int i = 0; i < navs.Length; i++) batch.Request(navs[i], targets[i], 0b1111, 0, i);
        Check.That(Routes(navs[3], 0b1111).AsSpan().SequenceEqual(before) && navs[3].Target(0) == target3, "a request changes nothing until the batch runs");
        int ticks = 0;
        while (batch.Pending > 0) { batch.Run(workers.Scheduler, 12); ticks++; }
        Check.That(ticks is 6 or 7, $"12 builds a tick: 3 routers of 4 classes, 7 ticks ({ticks})");
        for (int i = 0; i < navs.Length; i++)
        {
            plain[i].Rebuild(targets[i], 0b1111);
            Check.That(Routes(navs[i], 0b1111).AsSpan().SequenceEqual(Routes(plain[i], 0b1111)) && navs[i].Target(2) == targets[i], $"router {i} as Rebuild");
        }
        // asking again for the same target builds nothing and is taken free
        for (int i = 0; i < navs.Length; i++) batch.Request(navs[i], targets[i], 0b1111, 0, i);
        int built = batch.Run(workers.Scheduler, 1);
        Check.That(built == 0 && batch.TakenCount == 20 && batch.Pending == 0, $"unchanged goals are free ({built} built, {batch.TakenCount} taken)");
        // a request again replaces its target and adds classes
        batch.Request(navs[0], targets[1], 0b0001, 5, 0);
        batch.Request(navs[0], targets[2], 0b0010, 5, 0);
        Check.That(batch.Pending == 1, "one request per router");
        batch.Run(null, 8);
        Check.That(navs[0].Target(0) == targets[2] && navs[0].Target(1) == targets[2] && batch.BuiltCount == 2, "the latest target for both classes");
        Check.That(!batch.Cancel(navs[0]), "nothing to cancel");
        batch.Request(navs[0], targets[3], 1, 0, 0);
        Check.That(batch.Cancel(navs[0]) && batch.Pending == 0, "cancelled");
    }

    [Test]
    public static void BatchOrderStaleFirstThenPriorityAndKey()
    {
        seed = 909;
        var raster = Clumps(60, 8);
        var grid = LayeredNavigationGrid.FromRaster(raster, [], Radii, 100);
        var batch = new LayeredRouteBatch(4);
        var built = new LayeredNavigation[6];
        var fresh = new LayeredNavigation[6];
        for (int i = 0; i < 6; i++)
        {
            built[i] = new LayeredNavigation(grid); fresh[i] = new LayeredNavigation(grid);
            built[i].Rebuild(grid.CenterOf(Rand(grid.NodeCount)), 1);
        }
        var block = new byte[9]; Array.Fill(block, (byte)1);
        raster.Stamp(3, 30, 30, 3, 3, block);
        grid.Refresh();
        Check.That(built[0].Stale && !fresh[0].Stale, "stale after the refresh");
        // fresh routers ask first and more urgently; keys out of order
        int[] priorities = [3, 0, 1, 0, 2, 1];
        for (int i = 0; i < 6; i++) batch.Request(fresh[i], grid.CenterOf(Rand(grid.NodeCount)), 1, priorities[i] - 10, 600 - i);
        for (int i = 0; i < 6; i++) batch.Request(built[i], grid.CenterOf(Rand(grid.NodeCount)), 1, priorities[i], 100 + (i * 7) % 6);
        var order = new List<long>();
        while (batch.Pending > 0)
        {
            batch.Run(null, 2);
            Check.That(batch.BuiltCount <= 2, "two builds a tick");
            for (int k = 0; k < batch.TakenCount; k++) order.Add(batch.TakenKey(k));
        }
        var stale = Enumerable.Range(0, 6).OrderBy(i => priorities[i]).ThenBy(i => 100 + (i * 7) % 6).Select(i => (long)(100 + (i * 7) % 6));
        var then = Enumerable.Range(0, 6).OrderBy(i => priorities[i]).ThenBy(i => 600 - i).Select(i => (long)(600 - i));
        var expected = stale.Concat(then).ToList();
        Check.That(order.SequenceEqual(expected), $"order {string.Join(",", order)}, expected {string.Join(",", expected)}");
        // the first request is taken even over the budget; a later one that does not fit waits
        batch.Request(fresh[0], grid.CenterOf(5), 0b1111, 0, 1);
        batch.Request(fresh[1], grid.CenterOf(9), 0b0001, 1, 2);
        batch.Run(null, 2);
        Check.That(batch.TakenCount == 1 && batch.BuiltCount == 4 && batch.Pending == 1, "a big first request goes alone");
        Check.That(batch.Run(null, 0) == 0 && batch.Pending == 1, "no budget, nothing built");
    }

    [Test]
    public static void BatchAllocatesNothingOnceWarm()
    {
        seed = 2024;
        var raster = Clumps(96, 10);
        var grid = LayeredNavigationGrid.FromRaster(raster, [], Radii, 100);
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        var navs = new LayeredNavigation[16];
        for (int i = 0; i < navs.Length; i++) navs[i] = new LayeredNavigation(grid);
        var batch = new LayeredRouteBatch(4);
        var targets = new NavPoint[64];
        for (int i = 0; i < targets.Length; i++) targets[i] = grid.CenterOf(Rand(grid.NodeCount));
        var block = new byte[9]; Array.Fill(block, (byte)1);
        long sum = 0;
        void Round(CodexECS.JobScheduler jobs, int round)
        {
            for (int i = 0; i < navs.Length; i++) batch.Request(navs[i], targets[(i * 5 + round) % targets.Length], 0b1111, i % 3, i);
            if (round % 4 == 0) { raster.Stamp(9, 40, 40, 3, 3, block); grid.Refresh(); }
            if (round % 4 == 2) { raster.Unstamp(9, 40, 40, 3, 3, block); grid.Refresh(); }
            while (batch.Pending > 0) sum += batch.Run(jobs, 10);
            for (int i = 0; i < navs.Length; i++) sum += navs[i].Next(targets[i].X & 1023, 0);
        }
        // every worker's own build scratch grows to the largest build it has met: warm them all
        for (int round = 0; round < 160; round++) Round((round & 3) == 0 ? null : workers.Scheduler, round);
        long before = GC.GetTotalAllocatedBytes(true);
        for (int round = 0; round < 40; round += 2) Round(null, round);
        long serial = GC.GetTotalAllocatedBytes(true) - before;
        before = GC.GetTotalAllocatedBytes(true);
        for (int round = 1; round < 40; round += 2) Round(workers.Scheduler, round);
        long bytes = GC.GetTotalAllocatedBytes(true) - before;
        Check.That(serial == 0 && bytes == 0 && sum != 0, $"0 B once warm ({serial} B on this thread, {bytes} B on jobs over 20 rounds each)");
    }

    [Test]
    public static void BatchThroughput()
    {
        // Fields per ms: routers of 4 classes toward random targets, all in one tick, on 1 and on all threads.
        using var one = new R.RangeWorkers(1);
        using var many = new R.RangeWorkers(Math.Min(12, Environment.ProcessorCount));
        foreach (int side in new[] { 256, 512 })
        {
            seed = 77;
            var raster = Clumps(side, 10);
            var grid = LayeredNavigationGrid.FromRaster(raster, [], Radii, 100, many.Scheduler);
            int routers = side == 256 ? 50 : 24;
            var navs = new LayeredNavigation[routers];
            for (int i = 0; i < routers; i++) navs[i] = new LayeredNavigation(grid);
            var batch = new LayeredRouteBatch(routers);
            var line = new System.Text.StringBuilder($"     {side}², {routers} routers x 4 classes in one tick:");
            double tick200 = 0;
            // warm the JIT (tiered compilation) and every worker's scratch first
            for (int attempt = 0; attempt < 4; attempt++)
            {
                for (int i = 0; i < routers; i++) batch.Request(navs[i], grid.CenterOf(Rand(grid.NodeCount)), 0b1111, 0, i);
                batch.Run(attempt % 2 == 0 ? many.Scheduler : null, int.MaxValue);
            }
            Thread.Sleep(200);
            foreach (var w in new[] { one, many })
            {
                double best = double.MaxValue;
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    for (int i = 0; i < routers; i++) batch.Request(navs[i], grid.CenterOf(Rand(grid.NodeCount)), 0b1111, 0, i);
                    var clock = Stopwatch.StartNew();
                    int built = batch.Run(w.Scheduler, int.MaxValue);
                    double ms = clock.Elapsed.TotalMilliseconds;
                    Check.That(built > routers * 3, "built");
                    if (attempt > 0) best = Math.Min(best, ms);
                    if (attempt == 2) Thread.Sleep(100);
                }
                line.Append($" {w.Scheduler.ThreadCount} thread(s) {routers * 4 / best:F2} fields/ms ({best:F1} ms);");
            }
            if (side == 256)
            {
                // 200 requests (800 fields) in one tick on all threads
                var many200 = new LayeredNavigation[200];
                for (int i = 0; i < 200; i++) many200[i] = new LayeredNavigation(grid);
                var big = new LayeredRouteBatch(200);
                for (int i = 0; i < 200; i++) big.Request(many200[i], grid.CenterOf(Rand(grid.NodeCount)), 0b1111, 0, i);
                var clock = Stopwatch.StartNew();
                big.Run(many.Scheduler, int.MaxValue);
                tick200 = clock.Elapsed.TotalMilliseconds;
                line.Append($" 200 requests in one tick {tick200:F0} ms");
                Check.That(tick200 < 5000, "200 requests within 5 s");
            }
            Console.WriteLine(line);
        }
    }
}
