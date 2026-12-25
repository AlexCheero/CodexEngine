using System.Reflection;
using System.Numerics;
using CodexECS;
using CodexEngine.Navigation;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>The path searches and flow fields of the ground grid and the triangle mesh, against a plain search that tries everything.</summary>
static class RuntimeNavigationTests
{
    const int Size = 16;

    /// <summary>A grid of chunks of random costs (0 blocked), its origin off zero so that cells below it are used too.</summary>
    static ChunkedFlowGrid Random(int seed, int chunksX, int chunksZ, double blocked, int dearest, float cell = 1, int firstX = -1, int firstZ = -1)
    {
        var random = new Random(seed);
        var grid = new ChunkedFlowGrid(new(3.5f, -7.25f), Size, cell);
        for (int z = firstZ; z < firstZ + chunksZ; z++)
            for (int x = firstX; x < firstX + chunksX; x++)
            {
                var cost = new byte[Size * Size];
                for (int i = 0; i < cost.Length; i++) cost[i] = random.NextDouble() < blocked ? (byte)0 : (byte)random.Next(1, dearest + 1);
                grid.Add(new FlowChunk(x, z, Size, cost));
            }
        return grid;
    }

    static ChunkedFlowGrid Open(int chunksX, int chunksZ, float cell = 1)
    {
        var grid = new ChunkedFlowGrid(Vector2.Zero, Size, cell);
        for (int z = 0; z < chunksZ; z++) for (int x = 0; x < chunksX; x++) grid.Add(new FlowChunk(x, z, Size, Enumerable.Repeat((byte)1, Size * Size).ToArray()));
        return grid;
    }

    /// <summary>The cost from a cell to all others: the same rules (10 and 14 a step times the cost, no corner cut), searched without any cleverness.</summary>
    static Dictionary<(int, int), int> Reach(ChunkedFlowGrid grid, (int X, int Z) from)
    {
        var done = new Dictionary<(int, int), int> { [from] = 0 };
        var open = new PriorityQueue<(int X, int Z), int>();
        open.Enqueue(from, 0);
        while (open.TryDequeue(out var c, out int d))
        {
            if (done[c] != d) continue;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int cost = grid.Cost(c.X + dx, c.Z + dz);
                    if (dx == 0 && dz == 0 || cost == 0) continue;
                    bool diagonal = dx != 0 && dz != 0;
                    if (diagonal && (grid.Cost(c.X + dx, c.Z) == 0 || grid.Cost(c.X, c.Z + dz) == 0)) continue;
                    int next = d + (diagonal ? 14 : 10) * cost;
                    var to = (c.X + dx, c.Z + dz);
                    if (done.TryGetValue(to, out int known) && known <= next) continue;
                    done[to] = next;
                    open.Enqueue(to, next);
                }
        }
        return done;
    }

    static (int X, int Z) OpenCell(ChunkedFlowGrid grid, Random random, int chunksX, int chunksZ)
    {
        while (true)
        {
            var c = (X: random.Next(-Size, (chunksX - 1) * Size), Z: random.Next(-Size, (chunksZ - 1) * Size));
            if (grid.Cost(c.X, c.Z) != 0) return c;
        }
    }

    [Test]
    public static void AGridRouteIsTheCheapest()
    {
        int complete = 0, partial = 0;
        for (int seed = 1; seed <= 12; seed++)
        {
            var random = new Random(seed * 77);
            var grid = Random(seed, 3, 3, .3, 4, seed % 2 == 0 ? 1 : .5f);
            using var finder = new GridPathfinder(grid) { Smooth = false, Margin = 64 };
            var corners = new Vector3[2048];
            for (int q = 0; q < 12; q++)
            {
                var a = OpenCell(grid, random, 3, 3); var b = OpenCell(grid, random, 3, 3);
                var truth = Reach(grid, a);
                Vector3 from = grid.Center(a.X, a.Z), to = grid.Center(b.X, b.Z);
                var status = finder.FindPath(from, to, corners, out int count);
                Check.That((status == PathStatus.Complete) == truth.ContainsKey(b), $"seed {seed}: {status}, though a way {(truth.ContainsKey(b) ? "is" : "is not")} there");
                // The corners unsmoothed are the cells of the route.
                var at = a; int sum = 0;
                for (int i = 0; i < count; i++)
                {
                    var next = grid.Cell(corners[i]);
                    if (next == at) continue;
                    int dx = next.X - at.X, dz = next.Z - at.Z, cost = grid.Cost(next.X, next.Z);
                    Check.That(Math.Abs(dx) <= 1 && Math.Abs(dz) <= 1 && cost > 0, "each step is to an open neighbour");
                    Check.That(dx == 0 || dz == 0 || grid.Cost(at.X + dx, at.Z) != 0 && grid.Cost(at.X, at.Z + dz) != 0, "no blocked corner is cut");
                    sum += (dx != 0 && dz != 0 ? 14 : 10) * cost;
                    at = next;
                }
                if (status == PathStatus.Complete)
                {
                    complete++;
                    Check.That(at == b && sum == truth[b], $"seed {seed}: costs {sum}, the cheapest {truth[b]}");
                }
                else
                {
                    partial++;
                    Check.That(sum == truth[at], $"seed {seed}: the way to the nearest place costs {sum}, the cheapest {truth[at]}");
                    static int Octile((int X, int Z) p, (int X, int Z) q) { int x = Math.Abs(p.X - q.X), z = Math.Abs(p.Z - q.Z); return 10 * Math.Max(x, z) + 4 * Math.Min(x, z); }
                    Check.That(Octile(at, b) == truth.Keys.Min(c => Octile(c, b)), "it ends at the reachable cell nearest the goal");
                }
            }
        }
        Check.That(complete > 40 && partial > 5, $"both ends are met ({complete} and {partial})");
    }

    [Test]
    public static void ASmoothedRouteStaysOnOpenGround()
    {
        int saved = 0;
        for (int seed = 20; seed < 30; seed++)
        {
            var random = new Random(seed);
            var grid = Random(seed, 3, 3, .12, 3);
            using var finder = new GridPathfinder(grid) { Margin = 64, Clearance = 0 };
            using var plain = new GridPathfinder(grid) { Margin = 64, Smooth = false };
            var corners = new Vector3[512]; var cells = new Vector3[2048];
            for (int q = 0; q < 10; q++)
            {
                var a = OpenCell(grid, random, 3, 3); var b = OpenCell(grid, random, 3, 3);
                Vector3 from = grid.Center(a.X, a.Z), to = grid.Center(b.X, b.Z);
                var status = finder.FindPath(from, to, corners, out int count);
                if (status != PathStatus.Complete || a == b) continue;
                plain.FindPath(from, to, cells, out int all);
                saved += all - count;
                Check.That(corners[count - 1] == to, "the last corner is the goal");
                var at = from;
                for (int i = 0; i < count; i++)
                {
                    // (points along the segment, a little inside so that a corner touched exactly does not count)
                    for (int s = 1; s < 200; s++)
                    {
                        var p = Vector3.Lerp(at, corners[i], s / 200f);
                        var (x, z) = grid.Cell(p);
                        if (grid.Cost(x, z) != 0) continue;
                        var c = grid.Center(x, z);
                        float into = .5f * grid.CellSize - Math.Max(Math.Abs(p.X - c.X), Math.Abs(p.Z - c.Z));
                        Check.That(into < 1e-3f, $"seed {seed}: a corner's line crosses a blocked cell by {into} m");
                    }
                    at = corners[i];
                }
            }
        }
        Check.That(saved > 100, "straight stretches are pulled tight");
    }

    [Test]
    public static void AGridRouteKeepsToThePavement()
    {
        // A dear road beside a cheap pavement that goes round it.
        var cost = Enumerable.Repeat((byte)9, Size * Size).ToArray();
        for (int i = 0; i < Size; i++) { cost[i] = 1; cost[i * Size] = 1; cost[i * Size + Size - 1] = 1; }
        var grid = new ChunkedFlowGrid(Vector2.Zero, Size, 1);
        grid.Add(new FlowChunk(0, 0, Size, cost));
        using var finder = new GridPathfinder(grid) { Clearance = 0 };
        var corners = new Vector3[64];
        var status = finder.FindPath(new(.5f, 2, 10.5f), new(15.5f, 4, 10.5f), corners, out int count);
        Check.That(status == PathStatus.Complete, "a way is there");
        Vector3 at = new(.5f, 2, 10.5f);
        for (int i = 0; i < count; i++)
        {
            for (int s = 0; s <= 100; s++)
            {
                var p = Vector3.Lerp(at, corners[i], s / 100f);
                // (a line may touch the corner of the road)
                Check.That(grid.Cost((int)p.X, (int)p.Z) == 1 || p.X % 1 < 1e-3f || p.Z % 1 < 1e-3f, $"it leaves the pavement at {p}");
            }
            Check.That(corners[i].Y >= at.Y, "it climbs from the start's height to the goal's");
            at = corners[i];
        }
    }

    [Test]
    public static void BlockedEndsMoveToOpenGround()
    {
        var grid = Open(2, 1);
        grid.TryGet(0, 0, out var chunk);
        chunk.Cost[5 * Size + 5] = 0;
        using var finder = new GridPathfinder(grid);
        var corners = new Vector3[8];
        Check.That(finder.FindPath(new(5.5f, 0, 5.5f), new(20.5f, 0, 5.5f), corners, out int n) == PathStatus.Complete && corners[n - 1] == new Vector3(20.5f, 0, 5.5f), "a start in a blocked cell steps out");
        Check.That(finder.FindPath(new(20.5f, 0, 5.5f), new(5.5f, 0, 5.5f), corners, out n) == PathStatus.Complete, "a goal in one is replaced");
        var end = grid.Cell(corners[n - 1]);
        Check.That(Math.Max(Math.Abs(end.X - 5), Math.Abs(end.Z - 5)) == 1, "by a neighbour of it");
        Check.That(finder.FindPath(new(-50, 0, -50), new(5, 0, 5), corners, out n) == PathStatus.None && n == 0, "far off the grid there is no route");
        Check.That(finder.FindPath(new(1, 0, 1), new(1.2f, 0, 1.2f), corners, out n) == PathStatus.Complete && n == 1 && corners[0] == new Vector3(1.2f, 0, 1.2f), "within one cell the goal is the one corner");
        Check.That(finder.FindPath(new(1, 0, 1), new(30, 0, 1), [], out n) == PathStatus.Complete && n == 0, "with no room for corners it still answers");
    }

    [Test]
    public static void LongRoutesComeInParts()
    {
        var grid = Open(20, 1);
        using var finder = new GridPathfinder(grid) { MaxWindow = 64, Margin = 8 };
        var corners = new Vector3[4];
        Vector3 at = new(2.5f, 0, 8.5f), goal = new(310.5f, 0, 8.5f);
        int plans = 0;
        while (true)
        {
            var status = finder.FindPath(at, goal, corners, out int n);
            Check.That(n > 0 && corners[n - 1].X > at.X, "each part gets on");
            at = corners[n - 1];
            if (status == PathStatus.Complete) break;
            Check.That(++plans < 20, "and there is an end");
        }
        Check.That(at == goal && plans >= 4, $"the goal is reached after {plans} parts");
        // The other way round, and with a budget of few cells.
        using var poor = new GridPathfinder(grid) { MaxExpanded = 50 };
        Check.That(poor.FindPath(goal, new(200.5f, 0, 3.5f), corners, out int m) == PathStatus.Partial && m > 0 && poor.LastExpanded <= 51, "a budget spent gives what was found");
    }

    /// <summary>A finder kept while the world streams: what it read of a chunk before must not outlive the chunk.</summary>
    [Test]
    public static void AFinderSeesChunksComeAndGo()
    {
        var grid = Open(1, 1);
        using var finder = new GridPathfinder(grid);
        var corners = new Vector3[64];
        Vector3 a = new(1.5f, 0, 1.5f), b = new(14.5f, 0, 1.5f);
        Check.That(finder.FindPath(a, b, corners, out _) == PathStatus.Complete && finder.Walkable(a, b), "open ground");
        // The same chunk anew with a wall across it.
        var walled = Enumerable.Repeat((byte)1, Size * Size).ToArray();
        for (int z = 0; z < Size; z++) walled[z * Size + 8] = 0;
        grid.Add(new FlowChunk(0, 0, Size, walled));
        Check.That(!finder.Walkable(a, b), "the new wall is seen by the straight walk");
        Check.That(finder.FindPath(a, b, corners, out _) == PathStatus.Partial, "and by the search");
        grid.Remove(0, 0);
        Check.That(finder.FindPath(a, b, corners, out _) == PathStatus.None, "a chunk gone is no ground");
        grid.Add(new FlowChunk(0, 0, Size, Enumerable.Repeat((byte)1, Size * Size).ToArray()));
        Check.That(finder.FindPath(a, b, corners, out _) == PathStatus.Complete, "one come back is");
    }

    [Test]
    public static void AStraightWalkIsWhatSamplesSay()
    {
        var random = new Random(5);
        var grid = Random(5, 3, 3, .06, 1);
        using var finder = new GridPathfinder(grid) { Clearance = 0 };
        int yes = 0, no = 0;
        for (int q = 0; q < 400; q++)
        {
            Vector3 Point() => new(3.5f - Size + random.NextSingle() * 3 * Size, 0, -7.25f - Size + random.NextSingle() * 3 * Size);
            Vector3 a = Point(), b = a + new Vector3(random.NextSingle() * 16 - 8, 0, random.NextSingle() * 16 - 8);
            // The deepest any sample goes into a blocked cell.
            float deepest = -1;
            for (int s = 0; s <= 400; s++)
            {
                var p = Vector3.Lerp(a, b, s / 400f);
                var (x, z) = grid.Cell(p);
                if (grid.Cost(x, z) != 0) continue;
                var c = grid.Center(x, z);
                deepest = Math.Max(deepest, .5f - Math.Max(Math.Abs(p.X - c.X), Math.Abs(p.Z - c.Z)));
            }
            bool walk = finder.Walkable(a, b);
            if (deepest > .001f) { Check.That(!walk, $"{a} to {b} goes {deepest} into a blocked cell"); no++; }
            else if (walk) yes++;
        }
        Check.That(yes > 40 && no > 40, $"both answers are met ({yes} and {no})");
        using var wide = new GridPathfinder(Wall()) { Clearance = .4f };
        Check.That(!wide.Walkable(new(1.5f, 0, 1.2f), new(9.5f, 0, 1.2f)) && wide.Walkable(new(1.5f, 0, 1.5f), new(9.5f, 0, 1.5f)), "a body's sides keep clear too");
        static ChunkedFlowGrid Wall() { var g = Open(1, 1); g.TryGet(0, 0, out var c); c.Cost[5] = 0; return g; }
    }

    [Test]
    public static void AFinderAnswersTheSameOnManyThreads()
    {
        var grid = Random(9, 3, 3, .25, 3);
        using var finder = new GridPathfinder(grid);
        var random = new Random(9);
        var asked = Enumerable.Range(0, 64).Select(_ => (A: OpenCell(grid, random, 3, 3), B: OpenCell(grid, random, 3, 3))).ToArray();
        string Ask(int i)
        {
            var corners = new Vector3[128];
            var status = finder.FindPath(grid.Center(asked[i].A.X, asked[i].A.Z), grid.Center(asked[i].B.X, asked[i].B.Z), corners, out int n);
            return status + string.Join(";", corners[..n]);
        }
        var one = Enumerable.Range(0, asked.Length).Select(Ask).ToArray();
        var many = new string[asked.Length];
        Parallel.For(0, asked.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => many[i] = Ask(i));
        Check.That(one.SequenceEqual(many), "the answers do not depend on the thread");
    }

    // ---------------------------------------------------------------- flow fields
    /// <summary>One pass from given cells, outward over the chunks by their distance; can run a second pass that turns the directions round.</summary>
    sealed class SeedPlan(ChunkedFlowGrid grid, (int X, int Z) seed, int passes = 1) : IFlowPlan
    {
        public readonly Dictionary<(int, int), int> Cost = new();
        public int Begun = -1, Done;
        public int Passes => passes;
        public void Begin(int chunks) => Begun = chunks;
        public (int Major, float Minor) Order(int pass, int x, int z)
        {
            var (sx, sz) = grid.ChunkOf(seed.X, seed.Z);
            return (Math.Max(Math.Abs(x - sx), Math.Abs(z - sz)), (x - sx) * (x - sx) + (z - sz) * (z - sz));
        }
        public bool Ascend(int pass) => pass == 1;
        public bool KeepEarlier(int pass) => true;
        public void Seed(int pass, in FlowWindow window)
        {
            window.Penalty.Clear();
            int x = seed.X - window.CellX, z = seed.Z - window.CellZ;
            if ((uint)x < (uint)window.Size && (uint)z < (uint)window.Size) window.Distance[z * window.Size + x] = 0;
        }
        public void ChunkDone(int pass, int slot, int chunkX, int chunkZ, ReadOnlySpan<int> distance)
        {
            lock (Cost) for (int i = 0; i < distance.Length; i++) Cost[(chunkX * Size + i % Size, chunkZ * Size + i / Size)] = distance[i];
        }
        public bool PassDone(int pass, ReadOnlySpan<int> order) { Done++; return true; }
    }

    [Test]
    public static void IntegrationIsAPlainSearch()
    {
        for (int seed = 40; seed < 52; seed++)
        {
            var grid = Random(seed, 1, 1, .3, 5, 1, 0, 0);
            grid.TryGet(0, 0, out var chunk);
            var random = new Random(seed);
            int from;
            do from = random.Next(Size * Size); while (chunk.Cost[from] == 0);
            var distance = new int[Size * Size];
            Array.Fill(distance, FlowIntegrator.Unreached);
            distance[from] = 0;
            FlowIntegrator.Integrate(Size, Size, chunk.Cost, distance);
            var truth = Reach(grid, (from % Size, from / Size));
            for (int i = 0; i < distance.Length; i++)
                Check.That(distance[i] == truth.GetValueOrDefault((i % Size, i / Size), FlowIntegrator.Unreached), $"seed {seed}: cell {i} costs {distance[i]}");
            // Every direction goes down, and following them ends at the seed.
            var codes = new byte[Size * Size];
            FlowIntegrator.Directions(Size, Size, chunk.Cost, distance, codes);
            for (int i = 0; i < codes.Length; i++)
            {
                if (distance[i] is 0 or FlowIntegrator.Unreached) { Check.That(codes[i] == FlowDirections.None, "the seed and what is cut off point nowhere"); continue; }
                int at = i, steps = 0;
                while (at != from)
                {
                    int next = at + FlowDirections.Dx[codes[at]] + FlowDirections.Dz[codes[at]] * Size;
                    Check.That(distance[next] < distance[at] && ++steps < 300, "each step goes down");
                    at = next;
                }
            }
        }
    }

    [Test]
    public static void ADeterministicFieldLeadsToItsSeed()
    {
        for (int seed = 60; seed < 66; seed++)
        {
            var grid = Random(seed, 5, 5, .15, 3, 1, -2, -2);
            var random = new Random(seed);
            (int X, int Z) goal;
            do goal = (random.Next(-8, 8), random.Next(-8, 8)); while (grid.Cost(goal.X, goal.Z) == 0);
            var truth = Reach(grid, goal);
            var plan = new SeedPlan(grid, goal);
            using var field = new DeterministicFlowField(grid);
            var centre = grid.Center(goal.X, goal.Z);
            field.Start(null, plan, centre, 200, 42);
            Check.That(field.Active && field.Pending && field.Stamp == 42 && field.Sample(centre + new Vector3(4, 0, 4)) == Vector2.Zero, "nothing is seen before the take-up");
            Check.That(field.TryTake() && field.Taken && field.ChunksTotal == 25 && plan.Begun == 25 && plan.Done == 1 && field.Levels > 1, "all chunks are done");
            foreach (var (cell, cost) in plan.Cost)
            {
                bool open = truth.TryGetValue(cell, out int least);
                Check.That(cost == FlowIntegrator.Unreached || open && cost >= least, $"{cell} costs {cost}, less than the cheapest way");
                // (a chunk is done once, so a way that winds back through it can be missed, but in the seed's own round the way is near the best)
                if (open && cost != FlowIntegrator.Unreached) Check.That(cost <= least * 3 + 400, $"{cell} costs {cost}, the cheapest {least}");
            }
            Check.That(plan.Cost.Count(c => c.Value != FlowIntegrator.Unreached) > truth.Count * .97, "nearly all that can be reached is");
            Check.That(field.Ready(centre) && !field.Ready(centre + new Vector3(1000, 0, 0)) && field.Sample(centre + new Vector3(1000, 0, 0)) == Vector2.Zero, "beyond the chunks there is nothing");
            field.Stop();
            Check.That(!field.Active && !field.TryTake() && field.Sample(centre + new Vector3(4, 0, 4)) == Vector2.Zero, "stopped, it says nothing");
        }
    }

    [Test]
    public static void AFieldIsTheSameHoweverItIsMade()
    {
        var grid = Random(71, 5, 4, .2, 4, 1, -2, -2);
        var goal = OpenCell(grid, new Random(71), 1, 1);
        var centre = grid.Center(goal.X, goal.Z);
        var points = Enumerable.Range(0, 900).Select(i => centre + new Vector3(i % 30 * 2 - 30, 0, i / 30 * 2 - 30)).ToArray();
        Vector2[] Of(DeterministicFlowField f) => points.Select(f.Sample).ToArray();
        using var field = new DeterministicFlowField(grid);
        field.Start(null, new SeedPlan(grid, goal, 2), centre, 60);
        field.Take();
        var here = Of(field);
        Check.That(here.Count(v => v != Vector2.Zero) > 300 && here.All(v => v == Vector2.Zero || Math.Abs(v.Length() - 1) < 1e-4f), "directions are units");
        using var jobs = new JobScheduler(3);
        for (int i = 0; i < 3; i++)
        {
            field.Start(jobs, new SeedPlan(grid, goal, 2), centre, 60);
            field.Take();
            Check.That(Of(field).SequenceEqual(here), "on threads it is the same");
        }
        foreach (int calls in new[] { 1, 4, 13 })
        {
            var plan = new SeedPlan(grid, goal, 2);
            field.Start(null, plan, centre, 60, 0, spread: true);
            Check.That(field.Pending && plan.Cost.Count == 0 && !field.TryTake(), "spread, nothing is done at the start");
            for (int left = calls; left > 0; left--) field.Advance(left);
            Check.That(field.TryTake() && plan.Done == 2, "after its shares it is done");
            Check.That(Of(field).SequenceEqual(here), $"in {calls} shares it is the same");
        }
        field.Start(null, new SeedPlan(grid, goal, 2), centre, 60, 0, spread: true);
        field.Advance(9);
        field.Take();
        Check.That(Of(field).SequenceEqual(here), "taken early the rest is made at once");
        // Started again while its job may be running, for another place: the last start counts.
        field.Start(jobs, new SeedPlan(grid, goal, 2), centre + new Vector3(20, 0, 0), 20);
        field.Start(jobs, new SeedPlan(grid, goal, 2), centre, 60);
        field.Take();
        Check.That(Of(field).SequenceEqual(here), "an abandoned start leaves nothing");
    }

    [Test]
    public static void OnlyChunksInRangeAreTaken()
    {
        var grid = Open(8, 8);
        using var field = new DeterministicFlowField(grid);
        var plan = new SeedPlan(grid, (64, 64));
        for (int range = 0; range < 60; range += 7)
        {
            var c = new Vector3(66, 0, 70);
            field.Start(null, plan, c, range);
            int expected = 0;
            for (int z = 0; z < 8; z++) for (int x = 0; x < 8; x++)
            {
                var near = new Vector2(Math.Clamp(c.X, x * Size, (x + 1) * Size), Math.Clamp(c.Z, z * Size, (z + 1) * Size));
                if (Vector2.Distance(near, new(c.X, c.Z)) <= range) expected++;
            }
            Check.That(field.ChunksTotal == expected, $"within {range} m are {expected} chunks, not {field.ChunksTotal}");
        }
    }

    sealed class FailingPlan(ChunkedFlowGrid grid) : IFlowPlan
    {
        readonly SeedPlan inner = new(grid, (1, 1));
        public int Passes => 1;
        public void Begin(int chunks) { }
        public (int, float) Order(int pass, int x, int z) => inner.Order(pass, x, z);
        public bool Ascend(int pass) => false;
        public bool KeepEarlier(int pass) => false;
        public void Seed(int pass, in FlowWindow window) => throw new InvalidOperationException("no seed");
        public void ChunkDone(int pass, int slot, int x, int z, ReadOnlySpan<int> d) { }
        public bool PassDone(int pass, ReadOnlySpan<int> order) => false;
    }

    [Test]
    public static void AFieldTellsItsJobsFailure()
    {
        var grid = Open(3, 3);
        using var jobs = new JobScheduler(3);
        using var field = new DeterministicFlowField(grid);
        field.Start(jobs, new FailingPlan(grid), new(8, 0, 8), 100);
        bool told = false;
        try { field.Take(); } catch (Exception e) { told = e.ToString().Contains("no seed"); }
        Check.That(told, "the plan's failure comes out at the take-up");
        field.Start(jobs, new SeedPlan(grid, (1, 1)), new(8, 0, 8), 100);
        field.Take();
        Check.That(field.Sample(new(20.5f, 0, 1.5f)).X < -.9f, "and the field works again after");
    }

    [Test]
    public static void ACrowdFleesTheDanger()
    {
        var grid = Open(6, 6);
        using var field = new DynamicFlowField(grid);
        var danger = new Vector3(48.5f, 0, 48.5f);
        int before = field.Generation;
        field.StartFlee(danger, 10);
        Check.That(field.Active && field.Generation == before + 1 && field.ChunksTotal == 36 && field.Source == danger, "it is started");
        Check.That(SpinWait.SpinUntil(() => field.Complete, 20000), "it comes to an end");
        Check.That(field.ChunksDone == 36 && field.Ready(danger) && !field.Ready(new(-5, 0, 0)), "every chunk is there");
        Check.That(field.Refuges.Length is > 1 and <= 8 && field.Refuges.All(r => Vector3.Distance(r, danger) > 30), "the refuges are far");
        var random = new Random(3);
        for (int i = 0; i < 60; i++)
        {
            var p = new Vector3(random.NextSingle() * 90 + 3, 0, random.NextSingle() * 90 + 3);
            for (int s = 0; s < 600 && field.Refuges.Min(r => Vector3.Distance(r, p)) > 2; s++) { var d = field.Sample(p); p += new Vector3(d.X, 0, d.Y) * .5f; }
            Check.That(field.Refuges.Min(r => Vector3.Distance(r, p)) <= 2, $"someone stops at {p}, at no refuge");
        }
        field.Stop();
        Check.That(!field.Active && field.Sample(new(20, 0, 20)) == Vector2.Zero && field.ChunksDone == 0, "stopped, there is nothing");
        // A danger in a blocked cell still drives people off.
        grid.TryGet(3, 3, out var chunk);
        chunk.Cost[0] = 0;
        field.StartFlee(danger, 10);
        Check.That(SpinWait.SpinUntil(() => field.Complete, 20000) && field.Sample(new(60.5f, 0, 60.5f)) != Vector2.Zero, "from inside a wall too");
    }

    [Test]
    public static void ChunksTileThePlane()
    {
        var grid = Random(4, 3, 3, .2, 9);
        Check.That(grid.Count == 9 && grid.Chunks.Count() == 9, "nine chunks");
        for (int z = -Size; z < 2 * Size; z += 3)
            for (int x = -Size; x < 2 * Size; x += 5)
            {
                Check.That(grid.Cell(grid.Center(x, z)) == (x, z), "a cell's middle is in it");
                var (cx, cz) = grid.ChunkOf(x, z);
                grid.TryGet(cx, cz, out var c);
                Check.That(grid.Cost(x, z) == c.Cost[(z - cz * Size) * Size + x - cx * Size] && (int)Math.Floor(x / (double)Size) == cx, "a cell is in the chunk under it");
            }
        int was = grid.Revision;
        grid.Remove(5, 5);
        Check.That(grid.Revision == was, "taking out what is not there changes nothing");
        grid.Remove(0, 0);
        Check.That(grid.Revision != was && grid.Cost(3, 3) == 0 && grid.Baked(0, 3, 3) == FlowDirections.None, "a chunk gone is blocked");
        bool refused = false;
        try { _ = new FlowChunk(0, 0, 4, new byte[15]); } catch (ArgumentException) { refused = true; }
        Check.That(refused, "a chunk of the wrong size is refused");
        // Baked fields: all to the right in one field, and none in one the chunk has not.
        var baked = new ChunkedFlowGrid(Vector2.Zero, 4, 1);
        baked.Add(new FlowChunk(0, 0, 4, Enumerable.Repeat((byte)1, 16).ToArray(), [new byte[16]]));
        Check.Near(baked.Sample(0, new(2, 0, 2)).X, 1, 1e-5f, "a baked direction");
        Check.That(baked.Sample(1, new(2, 0, 2)) == Vector2.Zero, "a field that is not there");
    }

    // ---------------------------------------------------------------- the triangle mesh
    static R.NavigationMesh Quads(bool[,] open, float side = 1)
    {
        var vertices = new List<R.Vector3>(); var indices = new List<int>();
        for (int z = 0; z < open.GetLength(1); z++)
            for (int x = 0; x < open.GetLength(0); x++)
            {
                if (!open[x, z]) continue;
                int at = vertices.Count;
                // (each quad with vertices of its own: the mesh finds what they share)
                vertices.Add(new(x * side, 0, z * side)); vertices.Add(new((x + 1) * side, 0, z * side)); vertices.Add(new((x + 1) * side, 0, (z + 1) * side)); vertices.Add(new(x * side, 0, (z + 1) * side));
                indices.AddRange([at, at + 2, at + 1, at, at + 3, at + 2]);
            }
        return new(vertices.ToArray(), indices.ToArray());
    }

    static bool[,] Map(int seed, int w, int h, double blocked)
    {
        var random = new Random(seed);
        var map = new bool[w, h];
        for (int z = 0; z < h; z++) for (int x = 0; x < w; x++) map[x, z] = random.NextDouble() >= blocked;
        return map;
    }

    static bool[,] Flood(bool[,] map, int sx, int sz)
    {
        int w = map.GetLength(0), h = map.GetLength(1);
        var seen = new bool[w, h];
        var open = new Stack<(int, int)>([(sx, sz)]);
        while (open.TryPop(out var c))
        {
            var (x, z) = c;
            if (x < 0 || z < 0 || x >= w || z >= h || seen[x, z] || !map[x, z]) continue;
            seen[x, z] = true;
            open.Push((x + 1, z)); open.Push((x - 1, z)); open.Push((x, z + 1)); open.Push((x, z - 1));
        }
        return seen;
    }

    [Test]
    public static void AMeshRouteIsThereWhereAFloodGoes()
    {
        int complete = 0, partial = 0;
        for (int seed = 1; seed <= 12; seed++)
        {
            const int n = 14;
            var map = Map(seed, n, n, .28);
            var mesh = Quads(map);
            using var finder = new NavMeshPathfinder(mesh);
            Check.That(finder.Mesh == mesh, "its mesh");
            var random = new Random(seed);
            var corners = new Vector3[128];
            (int X, int Z) Cell() { while (true) { int x = random.Next(n), z = random.Next(n); if (map[x, z]) return (x, z); } }
            for (int q = 0; q < 15; q++)
            {
                var a = Cell(); var b = Cell();
                Vector3 from = new(a.X + .4f, 0, a.Z + .3f), to = new(b.X + .6f, 0, b.Z + .7f);
                var flood = Flood(map, a.X, a.Z);
                var status = finder.FindPath(from, to, corners, out int count);
                Check.That((status == PathStatus.Complete) == flood[b.X, b.Z], $"seed {seed}: {status} from {a} to {b}");
                Vector3 at = from; float length = 0;
                for (int i = 0; i < count; i++)
                {
                    for (int s = 0; s <= 60; s++)
                    {
                        var p = Vector3.Lerp(at, corners[i], s / 60f);
                        // (on the edge between two cells either may be the open one)
                        bool on = false;
                        foreach (float ox in new[] { -.002f, .002f }) foreach (float oz in new[] { -.002f, .002f })
                        { int x = (int)MathF.Floor(p.X + ox), z = (int)MathF.Floor(p.Z + oz); on |= x >= 0 && z >= 0 && x < n && z < n && map[x, z]; }
                        Check.That(on, $"seed {seed}: the route leaves the mesh at {p}");
                    }
                    length += Vector3.Distance(at, corners[i]);
                    at = corners[i];
                }
                if (status == PathStatus.Complete) { complete++; Check.That(Vector3.Distance(at, to) < 1e-3f && length >= Vector3.Distance(from, to) - 1e-3f, "it ends at the goal"); }
                else partial++;
            }
        }
        Check.That(complete > 60 && partial > 10, $"both are met ({complete} and {partial})");
    }

    [Test]
    public static void AMeshWalkStopsAtTheEdge()
    {
        var map = new bool[6, 1];
        for (int x = 0; x < 6; x++) map[x, 0] = x != 4;
        var mesh = Quads(map);
        using var finder = new NavMeshPathfinder(mesh);
        Check.That(finder.Walkable(new(.5f, 0, .5f), new(3.5f, 0, .4f)), "straight on");
        Check.That(!finder.Walkable(new(.5f, 0, .5f), new(5.5f, 0, .5f)) && !finder.Walkable(new(.5f, 0, .5f), new(2, 0, 3)) && !finder.Walkable(new(50, 0, 50), new(0, 0, 0)), "not over a gap, off the side, or from nowhere");
        int start = mesh.Sample(new(.5f, 0, .5f), 1, out var on);
        float far = mesh.Trace(start, on, new(8.5f, 0, .5f), out bool reached);
        Check.That(!reached, "it does not get there");
        Check.Near(far, 3.5f / 8, 1e-3f, "it stops at the gap");
    }

    [Test]
    public static void SamplingFindsTheNearestPoint()
    {
        var map = Map(8, 12, 12, .5);
        var mesh = Quads(map);
        var random = new Random(8);
        for (int q = 0; q < 300; q++)
        {
            var p = new R.Vector3(random.NextSingle() * 16 - 2, random.NextSingle() - .5f, random.NextSingle() * 16 - 2);
            float best = float.PositiveInfinity;
            for (int z = 0; z < 12; z++) for (int x = 0; x < 12; x++)
                if (map[x, z]) best = Math.Min(best, (p - new R.Vector3(Math.Clamp(p.x, x, x + 1), 0, Math.Clamp(p.z, z, z + 1))).magnitude);
            int t = mesh.Sample(p, 1.5f, out var on);
            Check.That(t >= 0 == best <= 1.5f, $"{p}: {t}, the mesh is {best} away");
            if (t >= 0) Check.Near((on - p).magnitude, best, 1e-4f, "the nearest point");
        }
    }

    [Test]
    public static void TilesMeetAlongUnevenEdges()
    {
        // One long edge against three short ones, as tiles clipped each by itself give; and a step too high to be one floor.
        R.NavigationMesh Make(float height)
        {
            var v = new List<R.Vector3> { new(0, 0, 0), new(3, 0, 0), new(3, 0, 3), new(0, 0, 3) };
            var i = new List<int> { 0, 2, 1, 0, 3, 2 };
            for (int k = 0; k < 3; k++)
            {
                int at = v.Count;
                v.AddRange([new(3, height, k), new(6, height, k), new(6, height, k + 1), new(3, height, k + 1)]);
                i.AddRange([at, at + 2, at + 1, at, at + 3, at + 2]);
            }
            return new(v.ToArray(), i.ToArray());
        }
        using var flat = new NavMeshPathfinder(Make(0));
        var corners = new Vector3[16];
        for (int k = 0; k < 3; k++)
        {
            Vector3 a = new(.5f, 0, 1.5f), b = new(5.5f, 0, k + .5f);
            Check.That(flat.FindPath(a, b, corners, out int n) == PathStatus.Complete && n == 1 && flat.Walkable(a, b) && flat.Walkable(b, a), $"over the seam at {k}");
        }
        using var stepped = new NavMeshPathfinder(Make(.5f));
        Check.That(stepped.FindPath(new(.5f, 0, 1.5f), new(5.5f, .5f, 1.5f), corners, out _) == PathStatus.Partial, "not up a step");
    }

    [Test]
    public static void LinksCrossGapsBothWays()
    {
        var map = new bool[9, 2];
        for (int x = 0; x < 9; x++) map[x, 0] = map[x, 1] = x is < 3 or > 5;
        var mesh = Quads(map);
        using var finder = new NavMeshPathfinder(mesh);
        Vector3 a = new(.5f, 0, .5f), b = new(8.5f, 0, 1.5f);
        var corners = new Vector3[16];
        Check.That(finder.FindPath(a, b, corners, out int n) == PathStatus.Partial, "a gap");
        Check.Near(corners[n - 1].X, 3, 1.01f, "the way goes to its brink");
        mesh.AddOffMeshLink(new(2.5f, 0, .5f), new(6.5f, 0, .5f));
        foreach (var (from, to) in new[] { (a, b), (b, a) })
        {
            Check.That(finder.FindPath(from, to, corners, out n) == PathStatus.Complete, "a link crosses it");
            var on = corners[..n].Prepend(from).ToList();
            Vector3 near = from.X < 4 ? new(2.5f, 0, .5f) : new(6.5f, 0, .5f), far = from.X < 4 ? new(6.5f, 0, .5f) : new(2.5f, 0, .5f);
            int at = on.FindIndex(p => Vector3.Distance(p, near) < 1e-3f);
            Check.That(at >= 0 && Vector3.Distance(on[at + 1], far) < 1e-3f, "from its one end to the other");
        }
        mesh.AddOffMeshLink(new(100, 0, 0), new(1, 0, 1));
        Check.That(finder.FindPath(new(30, 0, 30), b, corners, out n) == PathStatus.None && n == 0, "nothing starts off the mesh");
    }

    [Test]
    public static void AMeshIsReadFromAFile()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{ "vertices": [[0,0,0],[4,0,0],[4,0,4],[0,0,4]], "indices": [0,2,1,0,3,2] }""");
            var mesh = R.NavigationMesh.Load(path);
            Check.That(mesh.Vertices.Length == 4 && mesh.Indices.Length == 6 && mesh.Vertices[2] == new R.Vector3(4, 0, 4), "it is read");
            var points = new List<R.Vector3>();
            Check.That(mesh.Path(mesh.NewRoute(), new(1, 0, 3), new(3, 0, 1), points, out bool complete) && complete && points.Count == 2, "and walked");
        }
        finally { File.Delete(path); }
    }

    /// <summary>Stopped or started again at any moment, a field holds nothing of the run before.</summary>
    [Test]
    public static void AStoppedFieldStaysEmpty()
    {
        var grid = Open(6, 6);
        using var field = new DynamicFlowField(grid);
        var random = new Random(8);
        var danger = new Vector3(48.5f, 0, 48.5f);
        for (int i = 0; i < 150; i++)
        {
            field.StartFlee(danger, 10);
            Thread.SpinWait(random.Next(60000));
            field.Stop();
            for (int look = 0; look < 20; look++)
            {
                Check.That(field.ChunksDone == 0 && !field.Ready(danger), $"round {i}: {field.ChunksDone} chunks came after the end");
                Thread.SpinWait(500);
            }
        }
    }

    /// <summary>
    /// Stopped while its worker is putting a chunk in, a field stays empty. The moment is too short to meet by chance, so the
    /// worker is held in it: this thread has the locks of the map the chunk goes into.
    /// </summary>
    [Test]
    public static void AFieldStoppedWhileAChunkGoesInStaysEmpty()
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.NonPublic;
        using var field = new DynamicFlowField(Open(1, 1));
        var danger = new Vector3(8.5f, 0, 8.5f);
        object published = typeof(DynamicFlowField).GetField("published", any).GetValue(field);
        object tables = published.GetType().GetField("_tables", any).GetValue(published);
        var locks = (object[])tables.GetType().GetField("_locks", any).GetValue(tables);
        for (int i = 0; i < 5; i++)
        {
            foreach (object one in locks) Monitor.Enter(one);
            bool stopped = false;
            try
            {
                field.StartFlee(danger, 10);
                Thread.Sleep(60);
                // Were the worker not to hold the field's own lock while it writes, Stop would run right here, before the write ends.
                if (Monitor.TryEnter(published)) { try { field.Stop(); stopped = true; } finally { Monitor.Exit(published); } }
            }
            finally { foreach (object one in locks) Monitor.Exit(one); }
            if (!stopped) field.Stop();
            Thread.Sleep(20);
            Check.That(field.ChunksDone == 0 && !field.Ready(danger), $"round {i}: {field.ChunksDone} chunks came after the end");
        }
    }

    /// <summary>A baked field sampled everywhere, over the edges of chunks and of the world, against the blend of four codes looked up one by one.</summary>
    [Test]
    public static void ASampleBlendsTheFourCellsRound()
    {
        var random = new Random(15);
        foreach (int size in new[] { 1, 2, 5 })
        {
            var grid = new ChunkedFlowGrid(new(3.5f, -7.25f), size, .5f);
            for (int z = -2; z < 3; z++)
                for (int x = -2; x < 3; x++)
                    if (random.Next(6) > 0) grid.Add(new FlowChunk(x, z, size, new byte[size * size], random.Next(8) == 0 ? null : [[.. Enumerable.Range(0, size * size).Select(_ => (byte)(random.Next(10) is var c && c > 7 ? 255 : c))]]));
            Vector2 Way(int x, int z) => grid.Baked(0, x, z) is var c && c > 7 ? Vector2.Zero : Vector2.Normalize(new(FlowDirections.Dx[c], FlowDirections.Dz[c]));
            for (int i = 0; i < 4000; i++)
            {
                var p = new Vector3(3.5f + (random.NextSingle() * 7 - 3.5f) * size * .5f, 1, -7.25f + (random.NextSingle() * 7 - 3.5f) * size * .5f);
                float fx = (p.X - 3.5f) / .5f - .5f, fz = (p.Z + 7.25f) / .5f - .5f;
                int x = (int)MathF.Floor(fx), z = (int)MathF.Floor(fz);
                float tx = fx - x, tz = fz - z;
                var sum = Way(x, z) * (1 - tx) * (1 - tz) + Way(x + 1, z) * tx * (1 - tz) + Way(x, z + 1) * (1 - tx) * tz + Way(x + 1, z + 1) * tx * tz;
                var expected = sum.Length() > 1e-4f ? sum / sum.Length() : Way((int)MathF.Round(fx), (int)MathF.Round(fz));
                Check.That(Vector2.Distance(grid.Sample(0, p), expected) < 1e-4f, $"chunks of {size}, at {p}: {grid.Sample(0, p)}, not {expected}");
            }
        }
    }

    /// <summary>Two fields from one danger are the same, in whatever order the chunks came.</summary>
    [Test]
    public static void AFleeFieldDoesNotHangOnTheOrderOfChunks()
    {
        var grid = Random(21, 5, 5, .15, 3); var other = new ChunkedFlowGrid(grid.Origin, grid.ChunkSize, grid.CellSize);
        // (chunks that came and went leave the other map in another order)
        for (int i = 0; i < 900; i++) other.Add(new FlowChunk(1000 + i, 0, grid.ChunkSize, new byte[grid.ChunkSize * grid.ChunkSize]));
        for (int i = 0; i < 900; i++) other.Remove(1000 + i, 0);
        foreach (var chunk in grid.Chunks.Reverse()) other.Add(chunk);
        Check.That(!grid.Chunks.Select(c => (c.X, c.Z)).SequenceEqual(other.Chunks.Select(c => (c.X, c.Z))), "the maps give their chunks in different orders");
        using DynamicFlowField one = new(grid), two = new(other);
        var danger = grid.Center(20, 20);
        one.StartFlee(danger, 12); two.StartFlee(danger, 12);
        Check.That(SpinWait.SpinUntil(() => one.Complete && two.Complete, 20000), "both end");
        Check.That(one.Refuges.SequenceEqual(two.Refuges), "one set of refuges");
        for (int z = -Size; z < 4 * Size; z++) for (int x = -Size; x < 4 * Size; x++) Check.That(one.Sample(grid.Center(x, z)) == two.Sample(grid.Center(x, z)), $"cell {x}, {z}");
    }
}
