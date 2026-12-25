using System.Numerics;
using CodexEngine.Navigation;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>Grids baked whole from collision: what stands and links where, the part baked again against the whole, gates, drops, files, routes against Dijkstra.</summary>
static class RuntimeLayeredBuilderTests
{
    const int Side = 20;
    const float Cell = .5f;
    static readonly NavigationBody[] Bodies = [new(1.8f, .3f, .4f), new(1f, .2f, .4f), new(2.4f, .7f, .4f)];

    static R.CollisionNode Box(R.CollisionWorld world, Vector3 low, Vector3 high, int layer = 0)
    {
        var node = world.CreateNode("box"); node.layer = layer;
        node.AddBox(new R.Vector3(high.X - low.X, high.Y - low.Y, high.Z - low.Z));
        node.position = new R.Vector3((low.X + high.X) / 2, (low.Y + high.Y) / 2, (low.Z + high.Z) / 2);
        return node;
    }

    static LayeredNavigationBuildSettings Settings(float drop = 0) => new() { Width = Side, Length = Side, CellSize = Cell, Origin = Vector3.Zero, Profiles = Bodies, Bottom = -1, Top = 8, DropHeight = drop, MaxDegreeOfParallelism = 2 };

    static LayeredNavigationGrid Bake(R.CollisionWorld world, LayeredNavigationBuildSettings settings)
    {
        world.OptimizeBroadPhase();
        using var builder = new LayeredNavigationBuilder(world, settings);
        return builder.Build();
    }

    /// <summary>A ground of 10 by 10 m with a deck over a part of it, a stair up to that, and blocks about.</summary>
    static List<R.CollisionNode> Scenery(R.CollisionWorld world, Random random, int blocks)
    {
        var made = new List<R.CollisionNode> { Box(world, new(-1, -1, -1), new(11, 0, 11)), Box(world, new(4, 2.7f, 4), new(8, 3, 8)) };
        for (int i = 0; i < 10; i++) made.Add(Box(world, new(4 - (i + 1) * .3f, 0, 5), new(4 - i * .3f, 3 - i * .3f, 6.5f)));
        for (int i = 0; i < blocks; i++)
        {
            float x = random.NextSingle() * 9, z = random.NextSingle() * 9;
            made.Add(Box(world, new(x, 0, z), new(x + .3f + random.NextSingle(), .2f + random.NextSingle() * 3, z + .3f + random.NextSingle())));
        }
        return made;
    }

    static string Told(LayeredNavigationGrid g)
    {
        var text = new System.Text.StringBuilder();
        for (int c = 0; c < g.ColumnCount; c++)
            for (int n = g.FirstNode(c); n < g.EndNode(c); n++)
            {
                text.Append($"{c}/{n - g.FirstNode(c)}: {g.Floor(n)} {g.Ceiling(n)} {g.Profiles(n)} {g.Flags(n)} |");
                var edges = Enumerable.Range(0, g.NeighborCount(n)).Select(i => (Edge: g.Edge(n, i), At: g.Edges[n] + i)).OrderBy(e => e.Edge.To);
                foreach (var (e, at) in edges)
                    text.Append($" {e.To}:{e.Profiles}:{e.Climb}").Append(string.Concat(g.GateEdges.ToArray().Where(x => x.Edge == at).OrderBy(x => x.Group).Select(x => $"({x.Group},{x.Blocked})")));
                text.Append('\n');
            }
        return text.ToString();
    }

    static void Same(LayeredNavigationGrid a, LayeredNavigationGrid b, string what)
    {
        string[] x = Told(a).Split('\n'), y = Told(b).Split('\n');
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++) Check.That(x[i] == y[i], $"{what}: \n{x[i]}\n{y[i]}");
        Check.That(x.Length == y.Length, what);
    }

    [Test]
    public static void APartBakedAgainIsAsTheWhole()
    {
        for (int seed = 0; seed < 4; seed++)
        {
            using var world = new R.CollisionWorld();
            var random = new Random(seed);
            var things = Scenery(world, random, 8);
            var settings = Settings(seed % 2 * 3);
            var gate = Box(world, new(0, 0, 3), new(10, 2.5f, 3.2f), 5);
            settings.Gates = [new(2, 1 << 5, new(0, 0, 3), new(10, 2.5f, 3.2f))];
            settings.Flags = (column, spans) => { for (int i = 0; i < spans.Length; i++) spans[i].Flags = (byte)(spans[i].Floor > 1 ? 3 : 1); };
            world.OptimizeBroadPhase();
            using var builder = new LayeredNavigationBuilder(world, settings);
            var grid = builder.Build();
            for (int step = 0; step < 4; step++)
            {
                Vector3 low, high;
                if (step == 1)
                {
                    // One is moved: both places have changed.
                    var node = things[^1]; var was = node.position.ToNumerics(); var now = new Vector3(random.NextSingle() * 9, was.Y, random.NextSingle() * 9);
                    node.position = new R.Vector3(now.X, now.Y, now.Z);
                    low = Vector3.Min(was, now) - new Vector3(.7f, 2, .7f); high = Vector3.Max(was, now) + new Vector3(.7f, 2, .7f);
                }
                else if (step == 2)
                {
                    int one = 12 + random.Next(7); var at = things[one].position.ToNumerics(); things[one].Dispose(); things.RemoveAt(one);
                    low = at - new Vector3(.7f, 2, .7f); high = at + new Vector3(.7f, 2, .7f);
                }
                else
                {
                    low = new(random.NextSingle() * 9, 0, random.NextSingle() * 9); high = low + new Vector3(.2f + random.NextSingle(), random.NextSingle() * 3 + .1f, .2f + random.NextSingle());
                    things.Add(Box(world, low, high));
                }
                grid = builder.Rebuild(grid, low, high);
                Same(grid, builder.Build(), $"level {seed}, change {step}");
            }
            Check.That(ReferenceEquals(builder.Rebuild(grid, new(50, 0, 50), new(51, 1, 51)), grid), "a change beside the grid is none");
            bool refused = false;
            try { builder.Rebuild(LayeredNavigationGrid.Read(Written(new(1, 1, 1, default, 3, [0, 0], [], [0], [], []))), default, default); } catch (ArgumentException) { refused = true; }
            Check.That(refused, "a grid of other settings is refused");
        }
    }

    static MemoryStream Written(LayeredNavigationGrid grid) { var s = new MemoryStream(); grid.Write(s); s.Position = 0; return s; }

    // ---------------------------------------------------------------- what stands and links
    [Test]
    public static void FloorsHoldWhoFitsThere()
    {
        using var world = new R.CollisionWorld();
        Box(world, new(-1, -1, -1), new(11, 0, 11));
        Box(world, new(2, 1.3f, 2), new(5, 1.6f, 5));       // a table: under it only the small one
        Box(world, new(7, 0, -1), new(7.4f, 5, 4.4f));       // walls with a gap of 1.2 m between them
        Box(world, new(7, 0, 5.6f), new(7.4f, 5, 11));
        Box(world, new(-1, 4.8f, -1), new(11, 5, 11));       // (and a ceiling, or one climbs over them)
        var grid = Bake(world, Settings());
        int Who(float x, float z, float y) { int n = grid.Support(new(x, y, z)); return n < 0 ? 0 : grid.Profiles(n); }
        Check.That(Who(6.75f, 1.25f, 0) == 2, "a hand from a wall only the small one stands"); Check.That(Who(1, 9, 0) == 7, "in the open all do");
        Check.That(Who(3.25f, 3.25f, 0) == 2, "under the table the small one");
        Check.That(Who(3.25f, 3.25f, 1.6f) == 7, "on it all");
        int deck = grid.Support(new(3.25f, 1.6f, 3.25f)), under = grid.Support(new(3.25f, 0, 3.25f));
        Check.That(deck == under + 1 && Math.Abs(grid.Ceiling(under) - 1.3f) < 1e-3f && Math.Abs(grid.Ceiling(deck) - 4.8f) < 1e-3f, "two storeys");
        var nav = new LayeredNavigation(grid);
        using var workers = new R.RangeWorkers(1);
        nav.Rebuild(new Vector3(9, 0, 5), 7, workers);
        int from = grid.Support(new(1, 0, 9));
        Check.That(nav.Routes(from, 0) && nav.Routes(from, 1) && !nav.Routes(from, 2), "through the gap go those that fit");
        // On the table one comes only by climbing (it is no step), and nowhere through it.
        for (int n = 0; n < grid.NodeCount; n++)
            for (int i = 0; i < grid.NeighborCount(n); i++)
            {
                var e = grid.Edge(n, i);
                float rise = Math.Abs(grid.Floor(n) - grid.Floor(e.To));
                Check.That((rise > .5f) == (e.Climb != 0) && (e.Climb == 0 || e.Climb == e.Profiles), $"a link of {rise} m");
                Check.That((e.Profiles & ~(grid.Profiles(n) & grid.Profiles(e.To))) == 0 && e.Profiles != 0, "a link is for those that stand at both its ends");
                int dx = Math.Abs(grid.ColumnOf(n) % Side - grid.ColumnOf(e.To) % Side), dz = Math.Abs(grid.ColumnOf(n) / Side - grid.ColumnOf(e.To) / Side);
                Check.That(Math.Max(dx, dz) == 1, "between neighbours");
                Check.That(Enumerable.Range(0, grid.NeighborCount(e.To)).Any(j => grid.Edge(e.To, j) is var b && b.To == n && b.Profiles == e.Profiles), "and back");
            }
    }

    [Test]
    public static void ClosedColliderInsidesAreNoFloors()
    {
        // A hollow-looking closed box made of a mesh, with a slab inside it.
        using var world = new R.CollisionWorld();
        Box(world, new(-1, -1, -1), new(11, 0, 11));
        var rock = world.CreateNode("rock");
        float[] p = [3, -.5f, 3, 7, -.5f, 3, 7, -.5f, 7, 3, -.5f, 7, 3, 4, 3, 7, 4, 3, 7, 4, 7, 3, 4, 7];
        int[] t = [0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6, 0, 4, 5, 0, 5, 1, 1, 5, 6, 1, 6, 2, 2, 6, 7, 2, 7, 3, 3, 7, 4, 3, 4, 0];
        var solid = rock.AddMesh(p, t);
        var settings = Settings();
        var hollow = Bake(world, settings);
        settings.Watertight = new HashSet<R.Collider> { solid };
        var filled = Bake(world, settings);
        int c = hollow.Cell(new(5.25f, 0, 5.25f)), open = hollow.Cell(new(1, 0, 1));
        Check.That(hollow.EndNode(c) - hollow.FirstNode(c) == 2, "the ground goes on under it");
        Check.That(filled.EndNode(c) - filled.FirstNode(c) == 1 && Math.Abs(filled.Floor(filled.FirstNode(c)) - 4) < 1e-3f, "in a solid one there is no floor, only its top");
        Check.That(filled.EndNode(open) - filled.FirstNode(open) == 1, "beside it there is");
    }

    [Test]
    public static void LedgesAreLeftDownward()
    {
        using var world = new R.CollisionWorld();
        Box(world, new(-1, -1, -1), new(11, 0, 11));
        Box(world, new(5.1f, 2.2f, -1), new(11, 2.5f, 11));       // a deck with no wall below its edge: nothing to climb
        Check.That(Links(Bake(world, Settings())) == (0, 0) && Links(Bake(world, Settings(2))) == (0, 0), "not without drops, nor from too high");
        var grid = Bake(world, Settings(3));
        var (down, up) = Links(grid);
        Check.That(down > 10 && up == 0, $"{down} lead down and {up} up");
        using var workers = new R.RangeWorkers(1);
        var nav = new LayeredNavigation(grid);
        int above = grid.Support(new(8, 2.5f, 5)), below = grid.Support(new(1, 0, 5));
        nav.Rebuild(new Vector3(1, 0, 5), 1, workers);
        Check.That(nav.Routes(above, 0), "from the deck to the ground");
        nav = new LayeredNavigation(grid) { ApproachSearchCells = 0 }; nav.Rebuild(new Vector3(8, 2.5f, 5), 1, workers);
        Check.That(nav.Goal(0) == above && !nav.Routes(below, 0) && nav.Next(below, 0) == -1, "and never back");

        static (int, int) Links(LayeredNavigationGrid g)
        {
            int down = 0, up = 0;
            for (int n = 0; n < g.NodeCount; n++)
                for (int i = 0; i < g.NeighborCount(n); i++)
                    if (g.Floor(n) - g.Floor(g.Edge(n, i).To) is var d && Math.Abs(d) > 1) { if (d > 0) down++; else up++; }
            return (down, up);
        }
    }

    [Test]
    public static void GatesCloseTheirOpenings()
    {
        using var world = new R.CollisionWorld();
        Box(world, new(-1, -1, -1), new(11, 0, 11));
        Box(world, new(5, 0, -1), new(5.3f, 3, 4)); Box(world, new(5, 0, 6), new(5.3f, 3, 11));
        Box(world, new(5.1f, 0, 4), new(5.2f, 2.5f, 6), 5);
        Box(world, new(-1, 2.6f, -1), new(11, 3, 11));
        var settings = Settings();
        settings.Gates = [new(3, 1 << 5, new(5.1f, 0, 4), new(5.2f, 2.5f, 6))];
        var grid = Bake(world, settings);
        Check.That(grid.HasGates, "there is a gate");
        settings.Gates = [];
        var without = Bake(world, settings);
        settings.WalkLayers = 1 | 1 << 5;
        var shut = Bake(world, settings);
        using var workers = new R.RangeWorkers(1);
        var nav = new LayeredNavigation(grid);
        int left = grid.Support(new(1, 0, 5));
        nav.Rebuild(new Vector3(9, 0, 5), 3, workers);
        Check.That(!nav.Routes(left, 0) && !nav.Routes(left, 1), "closed, none goes through");
        nav.SetOpenGates(1 << 3);
        Check.That(!nav.Routes(left, 0), "a new state wants its routes made"); nav.Rebuild(new Vector3(9, 0, 5), 3, workers);
        Check.That(nav.Routes(left, 0) && nav.Routes(left, 1), "open, it does");
        nav.SetOpenGates(1 << 2); nav.Rebuild(new Vector3(9, 0, 5), 3, workers);
        Check.That(!nav.Routes(left, 0), "another group's opening is not this one's");
        // Open it is the level without the leaf; closed, all that crosses the leaf where it is scenery is cut.
        Check.That(grid.NodeCount == without.NodeCount && grid.EdgeCount == without.EdgeCount, "the leaf is no scenery");
        var closed = grid.State(0).Links;
        for (int n = 0; n < grid.NodeCount; n++)
            for (int i = grid.Edges[n]; i < grid.Edges[n + 1]; i++)
            {
                var a = grid.CenterNode(n); var b = grid.CenterNode(closed[i].To);
                if (closed[i].Profiles != 0 && a.Y < 1) Check.That(a.X < 5.1f == b.X < 5.1f, $"no link goes through the leaf ({a} {b})");
                int sa = shut.Support(a), sb = shut.Support(b);
                // (what is linked with the leaf standing there is linked with it closed)
                if (sa >= 0 && sb >= 0) for (int j = 0; j < shut.NeighborCount(sa); j++) if (shut.Edge(sa, j) is var e && e.To == sb) Check.That((e.Profiles & ~closed[i].Profiles) == 0, $"a link beside the leaf is kept ({a} {b})");
            }
        foreach (int group in new[] { 0, 8 })
        {
            bool refused = false;
            settings.Gates = [new(group, 1, default, default)];
            try { new LayeredNavigationBuilder(world, settings); } catch (ArgumentException) { refused = true; }
            Check.That(refused, "groups run from 1 to 7");
        }
    }

    // ---------------------------------------------------------------- routes
    [Test]
    public static void RoutesArriveAndAreShort()
    {
        using var workers = new R.RangeWorkers(2);
        for (int seed = 10; seed < 13; seed++)
        {
            using var world = new R.CollisionWorld();
            var random = new Random(seed);
            Scenery(world, random, 14);
            var grid = Bake(world, Settings(seed == 11 ? 4 : 0));
            var nav = new LayeredNavigation(grid) { ApproachSearchCells = 0 };
            long all = 0, least = 0;
            for (int query = 0; query < 12; query++)
            {
                int to = random.Next(grid.NodeCount);
                nav.Rebuild(grid.CenterNode(to), 7, workers);
                for (int k = 0; k < 3; k++)
                {
                    int goal = nav.Goal(k);
                    if (goal < 0) continue;
                    if ((grid.Profiles(to) >> k & 1) != 0 && grid.NeighborCount(to) > 0) Check.That(goal == to, "the goal is where it was put");
                    var cost = Distances(grid, goal, k);
                    for (int n = 0; n < grid.NodeCount; n++)
                    {
                        bool stands = (grid.Profiles(n) >> k & 1) != 0;
                        Check.That(nav.Routes(n, k) == (stands && cost[n] != int.MaxValue), $"level {seed}: whether one gets from {n} to {goal}");
                        if (!nav.Routes(n, k)) { Check.That(nav.Next(n, k) == -1, "no way on"); continue; }
                        if (n == goal) Check.That(nav.Next(n, k) == n && nav.RouteCost(n, k) == 0, "there");
                        // (its regions' order is an estimate: the way is legal, nearer with each step and short, not always the shortest)
                        int walked = 0;
                        for (int at = n; at != goal;)
                        {
                            int next = nav.Next(at, k), link = Enumerable.Range(grid.Edges[at], grid.NeighborCount(at)).First(i => grid.Links[i].To == next);
                            Check.That((grid.Links[link].Profiles >> k & 1) != 0 && nav.RouteCost(next, k) < nav.RouteCost(at, k), $"level {seed}: every step is a link and nearer");
                            walked += grid.Links[link].ForwardCost; at = next;
                        }
                        Check.That(walked >= cost[n], "never less than the least");
                        all += walked; least += cost[n];
                    }
                }
            }
            Check.That(all < least * 1.35, $"level {seed}: the ways are {(double)all / least:F2} times the shortest");
        }
    }

    static int[] Distances(LayeredNavigationGrid grid, int goal, int profile)
    {
        var into = new List<(int From, int Cost)>[grid.NodeCount];
        for (int n = 0; n < into.Length; n++) into[n] = [];
        for (int n = 0; n < into.Length; n++)
            for (int i = grid.Edges[n]; i < grid.Edges[n + 1]; i++)
                if ((grid.Links[i].Profiles >> profile & 1) != 0) into[grid.Links[i].To].Add((n, grid.Links[i].ForwardCost));
        var cost = Enumerable.Repeat(int.MaxValue, grid.NodeCount).ToArray();
        var open = new PriorityQueue<int, int>(); cost[goal] = 0; open.Enqueue(goal, 0);
        while (open.TryDequeue(out int n, out int at))
        {
            if (at != cost[n]) continue;
            foreach (var (from, step) in into[n]) if (at + step < cost[from]) { cost[from] = at + step; open.Enqueue(from, at + step); }
        }
        return cost;
    }

    [Test]
    public static void StraightWalksStayOnLinks()
    {
        using var world = new R.CollisionWorld();
        var random = new Random(20);
        Scenery(world, random, 10);
        var grid = Bake(world, Settings());
        var nav = new LayeredNavigation(grid);
        int clear = 0, blocked = 0, sought = 0;
        for (int i = 0; i < 3000; i++)
        {
            Vector3 a = new(random.NextSingle() * 10, random.Next(2) * 3, random.NextSingle() * 10), b = new(random.NextSingle() * 10, random.Next(2) * 3, random.NextSingle() * 10);
            int from = nav.Resolve(a, 0), to = nav.Resolve(b, 0);
            if (from < 0 || to < 0) { Check.That(!nav.ClearWalkSegment(a, b, 0), "from nowhere"); continue; }
            a.Y = grid.Floor(from); b.Y = grid.Floor(to);
            bool walks = nav.ClearWalkSegment(a, b, 0);
            if (walks) clear++; else blocked++;
            // Sampled: every cell on the line has a floor on the way that this class stands on.
            if (walks)
                for (int s = 1; s < 60; s++)
                {
                    var p = Vector3.Lerp(a, b, s / 60f); int c = grid.Cell(p);
                    Check.That(Enumerable.Range(grid.FirstNode(c), grid.EndNode(c) - grid.FirstNode(c)).Any(n => (grid.Profiles(n) & 1) != 0) , $"{a} to {b}: nothing to stand on at {p}");
                }
            else if (grid.ColumnOf(from) == grid.ColumnOf(to)) Check.That(from != to, "within one floor one always walks");
            var heading = nav.Seek(a, b, 0, 1.5f, i % 2 == 0 ? 1 : -1);
            if (walks && (b - a).Length() > .01f && MathF.Abs(a.Y - b.Y) < .01f && new Vector2(b.X - a.X, b.Z - a.Z).Length() < 1.5f)
                Check.That(Vector3.Dot(heading, Vector3.Normalize(b - a)) > .999f, "a clear way is taken straight");
            if (heading != default) { sought++; Check.That(MathF.Abs(heading.Length() - 1) < 1e-4f && heading.Y == 0 && Vector3.Dot(heading, new(b.X - a.X, 0, b.Z - a.Z)) > -1e-3f, "a heading is flat, of length one, and not away"); }
        }
        Check.That(clear > 100 && blocked > 100 && sought > 500, $"{clear} clear, {blocked} not, {sought} sought");
        Check.That(nav.Seek(new(-5, 0, 0), default, 0, 1) == default && float.IsPositiveInfinity(nav.Height(new(-5, 0, 0))), "beside the grid there is nothing");
    }

    // ---------------------------------------------------------------- files
    [Test]
    public static void GridsAreKeptInFiles()
    {
        using var world = new R.CollisionWorld();
        Scenery(world, new Random(30), 6);
        Box(world, new(0, 0, 3), new(10, 2.5f, 3.2f), 5);
        var settings = Settings(3); settings.Gates = [new(1, 1 << 5, new(0, 0, 3), new(10, 2.5f, 3.2f))];
        var grid = Bake(world, settings);
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            foreach (string name in new[] { "a/g.nav", "a/g.nav.gz" })
            {
                string path = Path.Combine(folder, name);
                grid.Save(path);
                var back = LayeredNavigationGrid.Load(path);
                Same(grid, back, name);
                Check.That(back.CellSize == grid.CellSize && back.Origin == grid.Origin && back.ProfileCount == 3 && back.HasGates && back.LowestFloor == grid.LowestFloor, "all of it");
            }
            Check.That(Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories).Length == 0 && new FileInfo(Path.Combine(folder, "a/g.nav.gz")).Length < new FileInfo(Path.Combine(folder, "a/g.nav")).Length, "the packed one is smaller");
        }
        finally { Directory.Delete(folder, true); }

        // Cut short or damaged, a file is refused as bad data; it never reads past its arrays or asks for all the memory.
        var whole = Written(grid).ToArray();
        void Refused(byte[] bytes, string what)
        {
            try { LayeredNavigationGrid.Read(new MemoryStream(bytes)); }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException) { return; }
            catch (Exception e) { throw new TestFailure($"{what}: {e.GetType().Name}: {e.Message}"); }
            throw new TestFailure($"{what}: read");
        }
        for (int cut = 0; cut < whole.Length; cut += 1 + whole.Length / 40) Refused(whole[..cut], $"cut at {cut}");
        byte[] With(int at, int value) { var copy = (byte[])whole.Clone(); BitConverter.TryWriteBytes(copy.AsSpan(at), value); return copy; }
        Refused(With(0, 1), "other magic");
        foreach (int value in new[] { -1, 0, 1 << 20, int.MaxValue }) foreach (int at in new[] { 4, 8, 28, 32, 36 }) Refused(With(at, value), $"{value} at {at}");
        int columns = 40, spans = columns + 4 * (Side * Side + 1), starts = spans + 10 * grid.NodeCount, edges = starts + 4 * (grid.NodeCount + 1);
        Refused(With(columns, 5), "a first column that does not start at 0"); Refused(With(columns + 40, 1 << 29), "a column's start past the spans"); Refused(With(columns + 40, -1), "or before them");
        Refused(With(starts + 40, 1 << 29), "a span's edges past them"); Refused(With(starts + 40, -5), "or before");
        Refused(With(edges, grid.NodeCount), "a link to no span"); Refused(With(edges, -1), "or before the first");
    }
}
