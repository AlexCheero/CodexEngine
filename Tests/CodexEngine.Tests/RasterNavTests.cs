using System.Diagnostics;
using System.Numerics;
using CodexEngine.Navigation;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>Raster navigation: the integer API (X2), exact sweeps on a raster (X6), raster grids with clearance classes (X5).</summary>
static class RasterNavTests
{
    // ---- helpers

    static uint seed;
    static int Rand(int n) { seed = seed * 1664525 + 1013904223; return (int)((seed >> 8) % (uint)n); }

    static NavigationRaster RandomRaster(int w, int l, int cell, int ox, int oz, int blockedPercent)
    {
        var t = new byte[w * l];
        for (int i = 0; i < t.Length; i++) t[i] = (byte)(Rand(100) < blockedPercent ? 1 : 0);
        return new NavigationRaster(w, l, cell, ox, oz, t);
    }

    // Distance from a point to the raster's blocked set (blocked cells, the outside) by brute force, ignoring an owner.
    static double BlockedDistance(NavigationRaster r, double px, double pz, int ignoredOwner = 0)
    {
        double left = r.OriginX, top = r.OriginZ, right = left + r.Width * r.CellUnits, bottom = top + r.Length * r.CellUnits;
        double best = px <= left || px >= right || pz <= top || pz >= bottom ? 0 : Math.Min(Math.Min(px - left, right - px), Math.Min(pz - top, bottom - pz));
        for (int z = 0; z < r.Length; z++)
            for (int x = 0; x < r.Width; x++)
            {
                if (!r.Blocked(x, z) || ignoredOwner != 0 && r.Owner(x, z) == ignoredOwner) continue;
                double l = left + x * r.CellUnits, t = top + z * r.CellUnits;
                double dx = Math.Max(Math.Max(l - px, px - (l + r.CellUnits)), 0), dz = Math.Max(Math.Max(t - pz, pz - (t + r.CellUnits)), 0);
                best = Math.Min(best, Math.Sqrt(dx * dx + dz * dz));
            }
        return best;
    }

    // ---- X6: exact sweeps

    [Test]
    public static void SweepMatchesBruteForce()
    {
        seed = 7;
        int queries = 0, hits = 0, zeroLength = 0, zeroRadius = 0;
        for (int round = 0; round < 12; round++)
        {
            var raster = RandomRaster(16, 14, 20, -137 + round * 11, 53 - round * 7, 3 + round);
            // a few owned stamps, two of them overlapping
            for (int s = 0; s < 4; s++)
            {
                int w = 1 + Rand(3), h = 1 + Rand(3);
                var mask = new byte[w * h]; Array.Fill(mask, (byte)1);
                raster.Stamp(10 + s % 3, Rand(16), Rand(14), w, h, mask);
            }
            for (int q = 0; q < 300; q++)
            {
                int ax = raster.OriginX - 10 + Rand(16 * 20 + 20), az = raster.OriginZ - 10 + Rand(14 * 20 + 20);
                int bx = ax, bz = az;
                if (Rand(10) != 0) { bx = ax - 80 + Rand(161); bz = az - 80 + Rand(161); } else zeroLength++;
                int radius = Rand(4) == 0 ? 0 : Rand(30);
                if (radius == 0) zeroRadius++;
                int ignored = Rand(3) == 0 ? 10 + Rand(3) : 0;
                bool clear = raster.ClearSweep(ax, az, bx, bz, radius, ignored);
                Check.That(clear == raster.Sweep(ax, az, bx, bz, radius, ignored, false), $"fast and plain paths agree {ax},{az} -> {bx},{bz} r {radius}");
                double length = Math.Sqrt((double)(bx - ax) * (bx - ax) + (double)(bz - az) * (bz - az));
                int samples = Math.Max(1, (int)Math.Ceiling(length));
                double nearest = double.MaxValue;
                for (int j = 0; j <= samples; j++)
                    nearest = Math.Min(nearest, BlockedDistance(raster, ax + (bx - ax) * (double)j / samples, az + (bz - az) * (double)j / samples, ignored));
                // A clear capsule keeps every point at least the radius away (radius 0: off every closed blocked box);
                // a hit capsule comes within the radius somewhere, so a sample within a unit more.
                if (clear) Check.That(radius > 0 ? nearest >= radius - 1e-9 : nearest > 0, $"clear but a sample is {nearest} from blocked: {ax},{az} -> {bx},{bz} r {radius}");
                else { hits++; Check.That(nearest < radius + 1, $"hit but every sample is {nearest} from blocked: {ax},{az} -> {bx},{bz} r {radius}"); }
                queries++;
            }
        }
        Console.WriteLine($"     {queries} sweeps ({hits} hit, {zeroLength} zero length, {zeroRadius} radius 0) agree with 1-unit samples");
        Check.That(hits > queries / 5 && hits < queries * 4 / 5, "a fair share of both answers");
    }

    [Test]
    public static void SweepGrazesAndCorners()
    {
        // one blocked cell, box [0, 100] x [0, 100], in a 20 x 20 raster around it
        var t = new byte[400];
        t[10 * 20 + 10] = 1;
        var r = new NavigationRaster(20, 20, 100, -1000, -1000, t);
        Check.That(r.Blocked(10, 10) && !r.Blocked(9, 10), "the cell");
        // grazing the top face at exactly the radius: touching is not a hit
        Check.That(r.ClearSweep(-300, -40, 400, -40, 40), "a graze at the radius is clear");
        Check.That(!r.ClearSweep(-300, -40, 400, -40, 41), "a unit more is a hit");
        // a corner at exactly the radius along a 3-4-5 line: the corner (100, 100), the line's normal (3, 4) / 5
        Check.That(r.ClearSweep(-270, 440, 530, -160, 50), "a corner graze at the radius is clear");
        Check.That(!r.ClearSweep(-270, 440, 530, -160, 51), "a unit more is a hit");
        // zero length: a disc
        Check.That(r.DiscClear(150, 50, 50) && !r.DiscClear(149, 50, 50), "a disc touching the face");
        Check.That(r.DiscClear(130, 140, 50) && !r.DiscClear(130, 139, 50), "a disc touching the corner");
        // radius 0: a segment touching the box hits it
        Check.That(!r.ClearSweep(-200, 0, 50, 0, 0), "radius 0 along the face hits");
        Check.That(r.ClearSweep(-200, -1, 50, -1, 0), "radius 0 a unit off is clear");
        Check.That(!r.ClearSweep(200, 200, 100, 100, 0), "radius 0 ending on the corner hits");
        Check.That(!r.DiscClear(100, 50, 0) && r.DiscClear(101, 50, 0), "a point on the face, and beside it");
        // two diagonal cells: no zero-width slip through their shared corner
        t[11 * 20 + 11] = 1;
        var d = new NavigationRaster(20, 20, 100, -1000, -1000, t);
        Check.That(!d.ClearSweep(50, 150, 150, 50, 0), "radius 0 through a shared corner hits");
        // the outside is blocked
        Check.That(r.DiscClear(-950, -950, 50) && !r.DiscClear(-951, -950, 50) && !r.DiscClear(-1000, 0, 0), "the raster's edge");
        // the clear prefix
        Check.That(r.SweepLimit(-500, 50, 500, 50, 10) is > 0 and < 1024, "a blocked sweep has a prefix");
        int k = r.SweepLimit(-500, 50, 500, 50, 10);
        Check.That(r.ClearSweep(-500, 50, -500 + 1000 * k / 1024, 50, 10) && !r.ClearSweep(-500, 50, -500 + 1000 * (k + 1) / 1024, 50, 10), $"prefix {k} is the last clear one");
        Check.That(r.SweepLimit(-500, -500, 500, -500, 10) == 1024, "a clear sweep is whole");
    }

    [Test]
    public static void ClearanceIsExact()
    {
        seed = 99;
        for (int round = 0; round < 6; round++)
        {
            int cell = round % 2 == 0 ? 100 : 50;
            var r = RandomRaster(40, 30, cell, -2000, 300, 2 + round * 3);
            void Compare(string when)
            {
                for (int z = 0; z < r.Length; z++)
                    for (int x = 0; x < r.Width; x++)
                    {
                        int expected = r.Blocked(x, z) ? 0 : (int)Math.Min(Math.Floor(BlockedDistance(r, r.CenterX(x), r.CenterZ(z)) + 1e-9), r.ClearanceCap);
                        Check.That(r.Clearance(x, z) == expected, $"{when}: clearance of ({x}, {z}) is {r.Clearance(x, z)}, expected {expected}");
                    }
            }
            Compare("fresh");
            var mask = new byte[] { 1, 1, 0, 1, 1, 1 };
            int version = r.Version;
            bool terrain = r.Blocked(7, 9);
            r.Stamp(5, 7, 9, 3, 2, mask);
            r.Stamp(6, 8, 9, 3, 2, mask);
            Check.That(r.Version > version, "stamps raise the version");
            Check.That(r.Owner(7, 9) == (terrain ? 0 : 5) && r.Blocked(7, 9), "a single stamper owns its cell; terrain is owned by none");
            Compare("stamped");
            r.Unstamp(5, 7, 9, 3, 2, mask);
            r.Unstamp(6, 8, 9, 3, 2, mask);
            Compare("unstamped");
        }
    }

    [Test]
    public static void OwnersAndIgnoredSweeps()
    {
        var r = new NavigationRaster(20, 20, 100, 0, 0, new byte[400]);
        var block = new byte[] { 1, 1, 1, 1 };
        r.Stamp(7, 8, 8, 2, 2, block);   // cells (8..9, 8..9)
        r.Stamp(9, 9, 9, 2, 2, block);   // cells (9..10, 9..10), sharing (9, 9)
        Check.That(r.Owner(8, 8) == 7 && r.Owner(10, 10) == 9 && r.Owner(9, 9) == 0 && r.Owner(3, 3) == 0, "owners: single, single, shared, open");
        // a body inside owner 7's cells leaves through them but not through owner 9's
        Check.That(!r.ClearSweep(850, 850, 850, 300, 30), "blocked without ignoring");
        Check.That(r.ClearSweep(850, 850, 850, 300, 30, 7), "out through its own owner's cells");
        Check.That(!r.ClearSweep(850, 850, 1050, 1050, 30, 7), "not through another's or a shared cell");
        r.Unstamp(9, 9, 9, 2, 2, block);
        Check.That(r.Owner(9, 9) == 7 && !r.Blocked(10, 10), "unstamping is exact");
        r.Unstamp(7, 8, 8, 2, 2, block);
        var open = new NavigationRaster(20, 20, 100, 0, 0, new byte[400]);
        bool same = true;
        for (int z = 0; z < 20; z++) for (int x = 0; x < 20; x++) same &= !r.Blocked(x, z) && r.Clearance(x, z) == open.Clearance(x, z);
        Check.That(same, "all open again, clearance as fresh");
    }

    // ---- X5: clearance classes and raster grids

    [Test]
    public static void CollapseTables()
    {
        int[] bands = [50, 75, 100, 125, 150, 175, 200, 225, 250];
        var classOf = new int[bands.Length];
        var radius = new int[bands.Length];
        int n = ClearanceClasses.Collapse(100, bands, classOf, radius);
        Check.That(n == 4 && radius.AsSpan(0, n).SequenceEqual([50, 150, 212, 250]), $"100 cm classes: {string.Join(",", radius[..n])}");
        Check.That(classOf.AsSpan().SequenceEqual([0, 1, 1, 1, 1, 2, 2, 3, 3]), $"100 cm bands: {string.Join(",", classOf)}");
        n = ClearanceClasses.Collapse(50, bands, classOf, radius);
        Check.That(n == 7 && radius.AsSpan(0, n).SequenceEqual([75, 106, 125, 175, 215, 225, 257]), $"50 cm classes: {string.Join(",", radius[..n])}");
        Check.That(classOf.AsSpan().SequenceEqual([0, 0, 1, 2, 3, 3, 4, 5, 6]), $"50 cm bands: {string.Join(",", classOf)}");
        n = ClearanceClasses.Collapse(100, [0, 30, 70], classOf, radius);
        Check.That(n == 2 && radius[0] == 50 && radius[1] == 70 && classOf[0] == 0 && classOf[1] == 0 && classOf[2] == 1, "small radii: an open cell, then the diagonal");
    }

    [Test]
    public static void MasksMatchDiscClear()
    {
        seed = 4242;
        foreach (int cell in new[] { 100, 50 })
        {
            var r = RandomRaster(48, 40, cell, -2400, -1600, 12);
            int[] radii = cell == 100 ? [0, 50, 150, 212, 250] : [0, 75, 106, 125, 175, 215, 225, 257];
            var grid = LayeredNavigationGrid.FromRaster(r, [], radii, 100);
            Check.That(grid.ProfileCount == radii.Length && grid.ProfileRadius(2) == radii[2] && grid.Raster == r, "profiles");
            for (int z = 0; z < r.Length; z++)
                for (int x = 0; x < r.Width; x++)
                {
                    int node = z * r.Width + x;
                    for (int p = 0; p < radii.Length; p++)
                    {
                        bool brute = r.DiscClear(r.CenterX(x), r.CenterZ(z), radii[p]);
                        Check.That(((grid.Profiles(node) >> p) & 1) == (brute ? 1 : 0), $"{cell}: mask of ({x}, {z}) class {p} radius {radii[p]}");
                    }
                }
        }
    }

    // A raster with heights, and the same grid through the public constructor (with units), spans and links equal.
    static (NavigationRaster Raster, int[] Heights, LayeredNavigationGrid RasterGrid, LayeredNavigationGrid Built) Twins(int w, int l, int[] radii)
    {
        const int pm = 128, cell = 128;
        var r = RandomRaster(w, l, cell, -w * 64, 256, 14);
        var heights = new int[w * l];
        for (int z = 0; z < l; z++)
            for (int x = 0; x < w; x++) heights[z * w + x] = (int)(48 * Math.Sin(x * .3) + 32 * Math.Cos(z * .25)) / 4 * 4;
        var fromRaster = LayeredNavigationGrid.FromRaster(r, heights, radii, pm);
        int n = w * l;
        var columns = new int[n + 1];
        var spans = new LayeredSpan[n];
        var edgeStarts = new int[n + 1];
        var edges = new List<LayeredEdge>();
        for (int i = 0; i < n; i++)
        {
            columns[i + 1] = i + 1;
            spans[i] = new(heights[i] / (float)pm, float.PositiveInfinity, (byte)fromRaster.Profiles(i), 0);
            edgeStarts[i] = edges.Count;
            for (int s = 0; s < fromRaster.NeighborCount(i); s++)
            {
                var e = fromRaster.Edge(i, s);
                if (e.Profiles != 0) edges.Add(e);
            }
        }
        edgeStarts[n] = edges.Count;
        var built = new LayeredNavigationGrid(w, l, cell / (float)pm, new Vector3(r.OriginX / (float)pm, 0, r.OriginZ / (float)pm), radii.Length,
            columns, spans, edgeStarts, edges.ToArray(), [], pm);
        return (r, heights, fromRaster, built);
    }

    [Test]
    public static void FromRasterRoutesLikeConstructorGrid()
    {
        // The same spans and links passed to the constructor give a grid with the legacy region costs. Both route the
        // same nodes to the same goals, every descent arrives along links, and the raster grid's descents (X11 costs)
        // are no longer on average.
        seed = 31337;
        int[] radii = [0, 64, 192];
        var (r, _, grid, built) = Twins(60, 52, radii);
        var a = new LayeredNavigation(grid);
        var b = new LayeredNavigation(built);
        using var workers = new R.RangeWorkers(2);
        int compared = 0, routed = 0;
        double rasterSum = 0, legacySum = 0;
        for (int g = 0; g < 12; g++)
        {
            int goal = Rand(grid.NodeCount);
            var center = grid.CenterOf(goal);
            a.Rebuild(center, 0b111);
            b.Rebuild(built.CenterNode(goal), 0b111, workers);
            Check.That(a.Target(1) == center, "the target is kept");
            for (int p = 0; p < radii.Length; p++)
            {
                Check.That(a.Goal(p) == b.Goal(p), $"goal {g} class {p}: {a.Goal(p)} vs {b.Goal(p)}");
                for (int node = 0; node < grid.NodeCount; node++)
                {
                    bool here = a.Next(node, p) >= 0;
                    Check.That(here == b.Next(node, p) >= 0 && here == (a.RouteCost(node, p) != int.MaxValue),
                        $"goal {g} class {p} node {node}: next {a.Next(node, p)} vs {b.Next(node, p)}, cost {a.RouteCost(node, p)}");
                    compared++;
                    if (!here) continue;
                    routed++;
                    long x = DescentCost(a, grid, p, node, grid.NodeCount), y = DescentCost(b, built, p, node, built.NodeCount);
                    Check.That(x >= 0 && y >= 0, $"goal {g} class {p} node {node}: both descents arrive");
                    rasterSum += x; legacySum += y;
                }
            }
        }
        Console.WriteLine($"     {compared} (node, class, goal) routes, {routed} with a route on both; raster descents {rasterSum / legacySum:F4} of the legacy length");
        Check.That(routed > compared / 4, "most nodes route");
        Check.That(rasterSum <= legacySum, "raster descents are no longer");
    }

    // ---- X2: integer and float parity

    /// <summary>
    /// A grid built through the constructor with units (128 per metre, 1 m cells, so every unit is an exact float):
    /// rolling ground, a deck 4 m up over part of it, holes, a narrow class, steep steps that need a climb.
    /// </summary>
    static LayeredNavigationGrid ParityGrid(int w, int l)
    {
        const int pm = 128;
        var ground = new int[w * l];
        for (int z = 0; z < l; z++)
            for (int x = 0; x < w; x++) ground[z * w + x] = (int)(40 * Math.Sin(x * .4) + 40 * Math.Cos(z * .35)) + (Rand(12) == 0 ? 50 : 0);
        var columns = new int[w * l + 1];
        var spans = new List<LayeredSpan>();
        var units = new List<int>();
        for (int c = 0; c < w * l; c++)
        {
            int x = c % w, z = c / w;
            byte mask = (byte)(Rand(20) == 0 ? 0 : Rand(6) == 0 ? 1 : 3);
            if (mask != 0) { spans.Add(new(ground[c] / (float)pm, float.PositiveInfinity, mask, 0)); units.Add(ground[c]); }
            if (x >= 8 && x < 20 && z >= 6 && z < 14 && Rand(15) != 0) { spans.Add(new(512 / (float)pm, float.PositiveInfinity, 3, 0)); units.Add(512); }
            columns[c + 1] = spans.Count;
        }
        var edgeStarts = new int[spans.Count + 1];
        var edges = new List<LayeredEdge>();
        for (int c = 0; c < w * l; c++)
            for (int a = columns[c]; a < columns[c + 1]; a++)
            {
                edgeStarts[a] = edges.Count;
                int x = c % w, z = c / w;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0 || (uint)(x + dx) >= w || (uint)(z + dz) >= l) continue;
                        int c2 = (z + dz) * w + x + dx;
                        for (int b = columns[c2]; b < columns[c2 + 1]; b++)
                        {
                            int rise = Math.Abs(units[a] - units[b]);
                            if (rise > 64) continue;
                            byte mask = (byte)(spans[a].Profiles & spans[b].Profiles);
                            if (dx != 0 && dz != 0)
                            {
                                // a diagonal needs the same storey in both side columns
                                byte Side(int col) { byte m = 0; for (int s = columns[col]; s < columns[col + 1]; s++) if (Math.Abs(units[s] - units[a]) <= 64) m |= spans[s].Profiles; return m; }
                                mask &= (byte)(Side(z * w + x + dx) & Side((z + dz) * w + x));
                            }
                            if (mask != 0) edges.Add(new(b, mask, (byte)(rise > 40 ? mask & 1 : 0)));
                        }
                    }
            }
        edgeStarts[spans.Count] = edges.Count;
        return new LayeredNavigationGrid(w, l, 1, new Vector3(-8, 0, 4), 2, columns, spans.ToArray(), edgeStarts, edges.ToArray(), [], pm);
    }

    static Vector3 F(NavPoint p) => new(p.X / 128f, p.Y / 128f, p.Z / 128f);

    // Whether the segment passes within eps units of a cell corner: where the float walk's 1e-5 tie test can differ.
    static bool NearCorner(LayeredNavigationGrid g, NavPoint a, NavPoint b)
    {
        var u = g.Units;
        double dx = b.X - a.X, dz = b.Z - a.Z, length = Math.Sqrt(dx * dx + dz * dz);
        if (length == 0) return false;
        double eps = 2e-5 * length + 1e-3;
        int x0 = (int)Math.Floor((Math.Min(a.X, b.X) - u.OriginX) / (double)u.Cell), x1 = (int)Math.Ceiling((Math.Max(a.X, b.X) - u.OriginX) / (double)u.Cell);
        int z0 = (int)Math.Floor((Math.Min(a.Z, b.Z) - u.OriginZ) / (double)u.Cell), z1 = (int)Math.Ceiling((Math.Max(a.Z, b.Z) - u.OriginZ) / (double)u.Cell);
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                double cx = u.OriginX + x * u.Cell - a.X, cz = u.OriginZ + z * u.Cell - a.Z;
                if (Math.Abs(cx * dz - cz * dx) / length <= eps) return true;
            }
        return false;
    }

    [Test]
    public static void IntegerMatchesFloat()
    {
        seed = 2026;
        const int w = 32, l = 24;
        var grid = ParityGrid(w, l);
        var nav = new LayeredNavigation(grid);
        var u = grid.Units;
        Check.That(u.PerMetre == 128 && u.Cell == 128 && u.OriginX == -1024 && u.OriginZ == 512, "units from the constructor");
        int resolves = 0, walks = 0, walkTies = 0, seeks = 0, seekTies = 0, clear = 0;
        var ties = new List<string>();
        NavPoint RandomPoint()
        {
            int x = u.OriginX + Rand(w * u.Cell), z = u.OriginZ + Rand(l * u.Cell);
            int column = grid.Cell(x, z);
            int y = grid.FirstNode(column) < grid.EndNode(column) && Rand(4) != 0 ? grid.FloorUnits(grid.EndNode(column) - 1 - Rand(grid.EndNode(column) - grid.FirstNode(column))) : Rand(700) - 100;
            return new(x, y + Rand(40) - 10, z);
        }
        for (int q = 0; q < 10000; q++)
        {
            var a = RandomPoint();
            // mostly short walks, some exactly through cell corners
            NavPoint b;
            if (q % 5 == 0)
            {
                int k = 1 + Rand(4), sx = Rand(2) * 2 - 1, sz = Rand(2) * 2 - 1;
                int cx = u.OriginX + (int)NavMath.FloorDiv(a.X - u.OriginX, u.Cell) * u.Cell + (sx > 0 ? u.Cell : 0);
                int cz = u.OriginZ + (int)NavMath.FloorDiv(a.Z - u.OriginZ, u.Cell) * u.Cell + (sz > 0 ? u.Cell : 0);
                // through the corner (cx, cz) on the line from a
                b = new(a.X + (cx - a.X) * k, a.Y, a.Z + (cz - a.Z) * k);
                if (grid.Cell(b.X, b.Z) < 0) b = a;
            }
            else
            {
                b = new(Math.Clamp(a.X - 600 + Rand(1201), u.OriginX, u.OriginX + w * u.Cell - 1), a.Y + Rand(60) - 30, Math.Clamp(a.Z - 600 + Rand(1201), u.OriginZ, u.OriginZ + l * u.Cell - 1));
            }
            int p = Rand(2);
            Check.That(nav.Resolve(a, p) == nav.Resolve(F(a), p), $"resolve {a}");
            resolves++;
            bool fw = nav.ClearWalkSegment(F(a), F(b), p), iw = nav.ClearWalkSegment(a, b, p);
            walks++;
            if (iw) clear++;
            if (fw != iw)
            {
                Check.That(NearCorner(grid, a, b), $"walk {a} -> {b} class {p}: float {fw}, integer {iw}, not near a corner");
                walkTies++;
                if (ties.Count < 5) ties.Add($"walk {a} -> {b}");
            }
            int look = 64 + Rand(600), side = Rand(2) * 2 - 1;
            var fh = nav.Seek(F(a), F(b), p, look / 128f, side);
            int step = nav.Seek(a, b, p, look, side, out int hx, out int hz);
            seeks++;
            bool same = fh == Vector3.Zero ? step < 0 : step >= 0 && Math.Abs(fh.X * 16384 - hx) < 8 && Math.Abs(fh.Z * 16384 - hz) < 8;
            if (!same)
            {
                seekTies++;
                if (ties.Count < 10) ties.Add($"seek {a} -> {b} look {look}: float {fh}, integer {step} ({hx}, {hz})");
            }
        }
        Console.WriteLine($"     {resolves} resolves equal; {walks} walks ({clear} clear), {walkTies} corner ties; {seeks} seeks, {seekTies} rounding ties");
        foreach (var t in ties) Console.WriteLine("       tie: " + t);
        Check.That(walkTies <= walks / 100, "corner ties are rare");
        Check.That(seekTies <= seeks / 50, "seek ties are rare");
        Check.That(clear > walks / 10 && clear < walks * 9 / 10, "a fair share of clear walks");

        // goals: the float and integer rebuilds snap to the same spans
        var fnav = new LayeredNavigation(grid);
        int goals = 0;
        for (int q = 0; q < 600; q++)
        {
            var t = RandomPoint();
            int p = Rand(2);
            nav.Rebuild(t, 1 << p);
            fnav.Rebuild(F(t), 1 << p, (R.RangeWorkers)null);
            Check.That(nav.Goal(p) == fnav.Goal(p) && nav.SnapGoal(t, p) == nav.Goal(p), $"goal of {t} class {p}: integer {nav.Goal(p)}, float {fnav.Goal(p)}");
            if (nav.Goal(p) >= 0) goals++;
        }
        Check.That(goals > 300, $"{goals} goals found");
    }

    [Test]
    public static void ExactCornerDiagonals()
    {
        // 3 x 3 cells of 100 units; spans everywhere except the centre-right column (2, 1): a diagonal (1, 1) -> (2, 2)
        // through the corner (200, 200) is linked, the side (2, 1) is not there.
        var columns = new int[10];
        var spans = new List<LayeredSpan>();
        for (int c = 0; c < 9; c++) { if (c != 5) spans.Add(new(0, float.PositiveInfinity, 1, 0)); columns[c + 1] = spans.Count; }
        int Node(int c) => columns[c];
        var edgeStarts = new int[spans.Count + 1];
        var edges = new List<LayeredEdge>();
        for (int c = 0; c < 9; c++)
        {
            if (c == 5) continue;
            edgeStarts[Node(c)] = edges.Count;
            for (int d = 0; d < 9; d++)
            {
                if (d == c || d == 5 || Math.Abs(d % 3 - c % 3) > 1 || Math.Abs(d / 3 - c / 3) > 1) continue;
                edges.Add(new(Node(d), 1, 0));
            }
        }
        edgeStarts[spans.Count] = edges.Count;
        var grid = new LayeredNavigationGrid(3, 3, 1, Vector3.Zero, 1, columns, spans.ToArray(), edgeStarts, edges.ToArray(), [], 100);
        var nav = new LayeredNavigation(grid);
        Check.That(nav.ClearWalkSegment(new NavPoint(150, 0, 150), new NavPoint(250, 0, 250), 0), "exactly through the corner: a diagonal step");
        Check.That(!nav.ClearWalkSegment(new NavPoint(150, 0, 149), new NavPoint(250, 0, 250), 0), "a unit below the corner crosses the missing column");
        Check.That(nav.ClearWalkSegment(new NavPoint(150, 0, 151), new NavPoint(250, 0, 250), 0), "a unit above crosses (1, 2)");
        Check.That(nav.ClearWalkSegment(new NavPoint(110, 0, 110), new NavPoint(290, 0, 290), 0), "the long diagonal");
    }

    // ---- allocation and cost

    [Test]
    public static void QueriesAllocateNothingOnceWarm()
    {
        seed = 555;
        int[] radii = [0, 64, 192];
        var (r, _, grid, _) = Twins(40, 40, radii);
        var nav = new LayeredNavigation(grid);
        var u = grid.Units;
        var points = new NavPoint[64];
        for (int i = 0; i < points.Length; i++) points[i] = new(u.OriginX + 64 + Rand(38 * 128), 0, u.OriginZ + 64 + Rand(38 * 128));
        int sum = 0;
        void Pass()
        {
            for (int i = 0; i < points.Length; i++)
            {
                var a = points[i]; var b = points[(i + 7) % points.Length];
                int p = i % 3;
                sum += nav.Resolve(a, p) + (nav.ClearWalkSegment(a, b, p) ? 1 : 0) + nav.Seek(a, b, p, 400, 1, out int dx, out _) + dx;
                sum += nav.SnapGoal(a, p) + (nav.ClearSweep(a, b, 40) ? 1 : 0) + (nav.ClearProfileSweep(a, b, p, 0) ? 1 : 0);
                sum += r.SweepLimit(a.X, a.Z, b.X, b.Z, 30) + (r.DiscClear(a.X, a.Z, 60) ? 1 : 0) + r.Clearance(i % r.Width, i % r.Length);
                nav.Rebuild(points[i % 4], 0b111);
                sum += nav.Next(grid.Cell(a.X, a.Z), p) + nav.Target(p).X;
                // every region's page of every class
                for (int n = i % 5; n < grid.NodeCount; n += 5)
                    for (int q = 0; q < 3; q++) sum += nav.Next(n, q) + nav.RouteCost(n, q);
            }
        }
        for (int i = 0; i < 3; i++) Pass();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) Pass();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(bytes == 0, $"{bytes} bytes over {20 * points.Length} rounds of queries");
        Check.That(sum != 0, "queries ran");
    }

    [Test]
    public static void SweepAndBuildCost()
    {
        seed = 8080;
        // 256 x 256 cells of 100 units, 8 % blocked in clumps
        const int side = 256;
        var t = new byte[side * side];
        for (int i = 0; i < 700; i++)
        {
            int x = Rand(side), z = Rand(side), w = 1 + Rand(4), h = 1 + Rand(4);
            for (int zz = z; zz < Math.Min(side, z + h); zz++) for (int xx = x; xx < Math.Min(side, x + w); xx++) t[zz * side + xx] = 1;
        }
        var clock = Stopwatch.StartNew();
        var raster = new NavigationRaster(side, side, 100, -12800, -12800, t);
        double rasterMs = clock.Elapsed.TotalMilliseconds;
        var queries = new (int, int, int, int)[4096];
        for (int i = 0; i < queries.Length; i++)
        {
            int ax = -12000 + Rand(24000), az = -12000 + Rand(24000);
            queries[i] = (ax, az, ax - 1500 + Rand(3001), az - 1500 + Rand(3001));
        }
        int clear = 0;
        double fast = double.MaxValue, plain = double.MaxValue;
        // the best of several rounds, so tiered compilation has finished
        for (int attempt = 0; attempt < 6; attempt++)
        {
            clock.Restart();
            foreach (var (ax, az, bx, bz) in queries) clear += raster.ClearSweep(ax, az, bx, bz, 60) ? 1 : 0;
            fast = Math.Min(fast, clock.Elapsed.TotalMilliseconds * 1e6 / queries.Length);
            clock.Restart();
            foreach (var (ax, az, bx, bz) in queries) clear += raster.Sweep(ax, az, bx, bz, 60, 0, false) ? 1 : 0;
            plain = Math.Min(plain, clock.Elapsed.TotalMilliseconds * 1e6 / queries.Length);
            if (attempt == 2) Thread.Sleep(200);
        }
        int clearOnce = 0;
        foreach (var (ax, az, bx, bz) in queries)
        {
            bool yes = raster.ClearSweep(ax, az, bx, bz, 60);
            Check.That(yes == raster.Sweep(ax, az, bx, bz, 60, 0, false) && raster.ClearSweep(ax, az, bx, bz, 0) == raster.Sweep(ax, az, bx, bz, 0, 0, false), "fast and plain paths agree");
            clearOnce += yes ? 1 : 0;
        }
        int[] radii = [50, 150, 212, 250];
        LayeredNavigationGrid.FromRaster(raster, [], radii, 100); // warm the code
        clock.Restart();
        var one = LayeredNavigationGrid.FromRaster(raster, [], radii, 100);
        double serial = clock.Elapsed.TotalMilliseconds;
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        clock.Restart();
        var many = LayeredNavigationGrid.FromRaster(raster, [], radii, 100, workers.Scheduler);
        double parallel = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"     raster 256²: {rasterMs:F1} ms; ClearSweep (15 m reach, r 60 cm): {fast:F0} ns with clearance skips, {plain:F0} ns plain ({clearOnce} of {queries.Length} clear); " +
                          $"FromRaster 256², 4 classes: {serial:F0} ms on one thread, {parallel:F0} ms on {workers.Scheduler.ThreadCount}");
        // the same grid on any number of threads
        var a = new LayeredNavigation(one);
        var b = new LayeredNavigation(many);
        var target = one.CenterOf(side * side / 2 + side / 2);
        a.Rebuild(target, 0b1111); b.Rebuild(target, 0b1111);
        for (int node = 0; node < one.NodeCount; node += 7)
            for (int p = 0; p < 4; p++)
                Check.That(one.Profiles(node) == many.Profiles(node) && a.Next(node, p) == b.Next(node, p) && a.RouteCost(node, p) == b.RouteCost(node, p), $"same grid on threads at {node}");
        Check.That(clear > 0, "some sweeps clear");
    }

    // ---- X11: the hierarchical descent against an exact grid Dijkstra

    // A raster of one of several kinds: 0 scattered cells, 1 rectangular clumps, 2 long walls with gaps, 3 a mix.
    static NavigationRaster DescentRaster(int side, int kind, int density)
    {
        var t = new byte[side * side];
        void Rect(int x, int z, int w, int h) { for (int zz = Math.Max(0, z); zz < Math.Min(side, z + h); zz++) for (int xx = Math.Max(0, x); xx < Math.Min(side, x + w); xx++) t[zz * side + xx] = 1; }
        int area = side * side;
        if (kind is 0 or 3) for (int i = 0; i < area; i++) if (Rand(100) < density / (kind == 3 ? 2 : 1)) t[i] = 1;
        if (kind is 1 or 3) for (int i = 0; i < area * density / 1000; i++) Rect(Rand(side), Rand(side), 1 + Rand(7), 1 + Rand(7));
        if (kind is 2 or 3)
            for (int i = 0; i < side * density / 60 + 2; i++)
            {
                bool across = Rand(2) == 0;
                int at = Rand(side), from = Rand(side), length = side / 4 + Rand(side / 2);
                for (int k = 0; k < length; k++)
                {
                    if (Rand(14) == 0) { k += 1 + Rand(3); continue; }
                    int x = across ? from + k : at, z = across ? at : from + k;
                    if ((uint)x < side && (uint)z < side) t[z * side + x] = 1;
                }
            }
        return new NavigationRaster(side, side, 100, -side * 50, -side * 50, t);
    }

    // Exact grid distances to a goal over a class's links (raster links are two-way with equal costs on flat ground).
    static void ExactCosts(LayeredNavigationGrid g, int p, int goal, int[] dist, PriorityQueue<int, int> q)
    {
        Array.Fill(dist, int.MaxValue);
        dist[goal] = 0; q.Enqueue(goal, 0);
        while (q.TryDequeue(out int v, out int d))
        {
            if (d != dist[v]) continue;
            for (int e = g.Edges[v]; e < g.Edges[v + 1]; e++)
            {
                var link = g.Links[e];
                if ((link.Profiles & (1 << p)) == 0 || link.To == v) continue;
                int nd = d + link.ForwardCost;
                if (nd < dist[link.To]) { dist[link.To] = nd; q.Enqueue(link.To, nd); }
            }
        }
    }

    // The cost of following Next from a node to the goal, or -1 when the descent leaves the links or loops.
    static long DescentCost(LayeredNavigation nav, LayeredNavigationGrid g, int p, int node, int limit)
    {
        long cost = 0;
        for (int steps = 0; steps <= limit; steps++)
        {
            int next = nav.Next(node, p);
            if (next == node) return cost;
            if (next < 0) return -1;
            int link = -1;
            for (int e = g.Edges[node]; e < g.Edges[node + 1]; e++) if (g.Links[e].To == next && (g.Links[e].Profiles & (1 << p)) != 0) { link = e; break; }
            if (link < 0) return -1;
            cost += g.Links[link].ForwardCost;
            node = next;
        }
        return -1;
    }

    // Descent / exact ratios over random rasters (every kind, three densities), every clearance class, several goals
    // per class, every routed node as a start.
    internal static List<double> DescentRatios(int rasters, int side, int goalsPerClass, int startsPerGoal)
    {
        var ratios = new List<double>();
        int[] radii = [50, 150, 212, 250];
        int[] densities = [4, 10, 18];
        var q = new PriorityQueue<int, int>();
        for (int round = 0; round < rasters; round++)
        {
            var r = DescentRaster(side, round % 4, densities[round / 4 % 3]);
            var g = LayeredNavigationGrid.FromRaster(r, [], radii, 100);
            var nav = new LayeredNavigation(g);
            var dist = new int[g.NodeCount];
            for (int p = 0; p < radii.Length; p++)
                for (int k = 0; k < goalsPerClass; k++)
                {
                    int goal = -1;
                    for (int t = 0; t < 1000 && goal < 0; t++) { int n = Rand(g.NodeCount); if ((g.Occupancy[n] & (1 << p)) != 0) goal = n; }
                    if (goal < 0) continue;
                    nav.Rebuild(g.CenterOf(goal), 1 << p);
                    Check.That(nav.Goal(p) == goal, "the goal is the target's span");
                    ExactCosts(g, p, goal, dist, q);
                    for (int s = 0; s < startsPerGoal; s++)
                    {
                        int start = Rand(g.NodeCount);
                        if (start == goal || dist[start] == int.MaxValue) continue;
                        Check.That(nav.Next(start, p) >= 0, $"a node the goal reaches routes ({start}, class {p})");
                        long cost = DescentCost(nav, g, p, start, g.NodeCount);
                        Check.That(cost > 0, $"the descent from {start} (class {p}) reaches the goal along links");
                        Check.That(cost <= nav.RouteCost(start, p), $"RouteCost {nav.RouteCost(start, p)} bounds the descent {cost}");
                        ratios.Add(cost / (double)dist[start]);
                    }
                }
        }
        return ratios;
    }

    internal static string Distribution(List<double> ratios, out double mean, out double max)
    {
        var sorted = ratios.ToArray(); Array.Sort(sorted);
        mean = sorted.Average(); max = sorted[^1];
        double p95 = sorted[(int)(sorted.Length * .95)], p99 = sorted[(int)(sorted.Length * .99)];
        int worse = sorted.Count(x => x > 1 + 1e-9);
        return $"{sorted.Length} routes: mean {mean:F4}, p95 {p95:F4}, p99 {p99:F4}, max {max:F4}, {100.0 * worse / sorted.Length:F1}% longer than the exact path";
    }

    [Test]
    public static void FieldBuildAndQueryCost()
    {
        // Rebuilding a router's 4 class fields toward random targets, and Next / RouteCost once the regions' pages are
        // filled, on 256² and 512² rasters of clumps (10 %).
        seed = 77;
        foreach (int side in new[] { 256, 512 })
        {
            var r = DescentRaster(side, 1, 10);
            var g = LayeredNavigationGrid.FromRaster(r, [], [50, 150, 212, 250], 100);
            var nav = new LayeredNavigation(g);
            var targets = new NavPoint[40];
            for (int i = 0; i < targets.Length; i++) targets[i] = g.CenterOf(Rand(g.NodeCount));
            double build = double.MaxValue;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var clock = Stopwatch.StartNew();
                foreach (var t in targets) nav.Rebuild(t, 0b1111);
                build = Math.Min(build, clock.Elapsed.TotalMilliseconds / targets.Length);
                if (attempt == 1) Thread.Sleep(200);
            }
            var nodes = new int[100000];
            for (int i = 0; i < nodes.Length; i++) nodes[i] = Rand(g.NodeCount);
            long sum = 0;
            var fill = Stopwatch.StartNew();
            foreach (int n in nodes) sum += nav.Next(n, 0);
            double first = fill.Elapsed.TotalMilliseconds;
            double next = double.MaxValue, cost = double.MaxValue, walk = double.MaxValue;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var clock = Stopwatch.StartNew();
                foreach (int n in nodes) sum += nav.Next(n, 0);
                next = Math.Min(next, clock.Elapsed.TotalMilliseconds * 1e6 / nodes.Length);
                clock.Restart();
                foreach (int n in nodes) sum += nav.RouteCost(n, 0);
                cost = Math.Min(cost, clock.Elapsed.TotalMilliseconds * 1e6 / nodes.Length);
                clock.Restart();
                long steps = 0;
                for (int i = 0; i < 300; i++)
                    for (int n = nodes[i], k = 0; k < 4 * side; k++) { int m = nav.Next(n, 0); steps++; if (m == n || m < 0) break; n = m; }
                walk = Math.Min(walk, clock.Elapsed.TotalMilliseconds * 1e6 / steps);
            }
            int regions = 0, portals = 0, pairs = 0;
            for (int p = 0; p < 4; p++)
            {
                var a = g.State(0).Atlases[p];
                regions += a.SectorCount;
                for (int k = 0; k < a.SectorCount; k++)
                {
                    var s = a.Sectors[k];
                    portals += s.ExitCount;
                    for (int j = 0; j < s.ExitCount; j++) { int earlier = 0; while (s.Exits[earlier].To != s.Exits[j].To) earlier++; if (earlier == j) pairs++; }
                }
            }
            Console.WriteLine($"     {side}²: {regions} regions, {portals} portals ({pairs} neighbour pairs) over 4 classes; Rebuild of 4 classes {build:F2} ms; " +
                              $"Next {next:F0} ns, RouteCost {cost:F0} ns at random nodes, Next {walk:F0} ns along descents; pages of class 0 filled by 100k random queries in {first:F1} ms");
            Check.That(sum != 0, "queries ran");
        }
    }

    [Test]
    public static void PagesFillAlikeFromManyJobs()
    {
        // Many jobs query one router at once, racing to fill its regions' pages; every answer equals a lone thread's.
        seed = 2468;
        var r = DescentRaster(120, 3, 10);
        var g = LayeredNavigationGrid.FromRaster(r, [], [50, 150, 212, 250], 100);
        var shared = new LayeredNavigation(g);
        var alone = new LayeredNavigation(g);
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        var next = new int[g.NodeCount];
        var cost = new int[g.NodeCount];
        int checkedNodes = 0;
        for (int round = 0; round < 6; round++)
        {
            var target = g.CenterOf(Rand(g.NodeCount));
            shared.Rebuild(target, 0b1111);
            alone.Rebuild(target, 0b1111);
            for (int p = 0; p < 4; p++)
            {
                // nodes in a scattered order, so jobs meet in the same regions
                workers.Run(g.NodeCount, 64, (a, b) => { for (int i = a; i < b; i++) { int n = (int)((long)i * 7919 % g.NodeCount); next[n] = shared.Next(n, p); cost[n] = shared.RouteCost(n, p); } });
                for (int n = 0; n < g.NodeCount; n++)
                {
                    Check.That(next[n] == alone.Next(n, p) && cost[n] == alone.RouteCost(n, p), $"round {round} class {p} node {n}: {next[n]}/{cost[n]} vs {alone.Next(n, p)}/{alone.RouteCost(n, p)}");
                    checkedNodes++;
                }
            }
        }
        Console.WriteLine($"     {checkedNodes} (node, class) answers from {workers.Scheduler.ThreadCount} threads equal one thread's");
    }

    [Test]
    public static void DescentNearOptimal()
    {
        seed = 1111;
        var ratios = DescentRatios(24, 96, 3, 400);
        Console.WriteLine($"     descent against exact Dijkstra, {Distribution(ratios, out double mean, out double max)}");
        Check.That(mean <= 1.02, $"mean ratio {mean:F4} within 2%");
        Check.That(max <= 1.25, $"worst ratio {max:F4} within 25%");
    }
}
