using System.Diagnostics;
using System.Numerics;
using CodexEngine.Navigation;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>Streamed layered navigation: chunks baked from collision, stitched, links, patches, the layered A*.</summary>
static class LayeredNavTests
{
    // ---- scenes

    static void Box(R.CollisionWorld world, float x0, float y0, float z0, float x1, float y1, float z1)
    {
        var node = world.CreateNode("box");
        node.position = new R.Vector3((x0 + x1) * .5f, (y0 + y1) * .5f, (z0 + z1) * .5f);
        node.AddBox(new R.Vector3(x1 - x0, y1 - y0, z1 - z0));
    }

    static LayeredNavChunkSettings Small(int columns = 32) => new()
    {
        Columns = columns, Step = .6f, Origin = Vector2.Zero, Bottom = -12, Top = 30,
        Flags = (center, spans) =>
        {
            for (int i = 0; i < spans.Length; i++)
                if (spans[i].Floor < -2) spans[i] = spans[i] with { Flags = (byte)NavSpanFlags.Sewer };
                else if (spans[i].Floor > 2 && spans[i].Flags == (byte)NavSpanFlags.Surface) spans[i] = spans[i] with { Flags = (byte)NavSpanFlags.Roof };
        },
    };

    /// <summary>
    /// Three by two chunks of 32 columns (57.6 x 38.4 m) of ground at y 0 over a sewer tunnel (floor -6, z 30..34), with a
    /// solid 6 m block (roof), a walled yard with no gap (a door link through its wall), a wall across the border between
    /// chunks (0, 0) and (1, 0), a ladder to the roof and a manhole to the sewer baked into their chunks.
    /// </summary>
    sealed class Town : IDisposable
    {
        public readonly R.CollisionWorld World = new();
        public readonly LayeredNavChunkSettings Settings = Small();
        public readonly LayeredNavChunk[] Chunks = new LayeredNavChunk[6];
        public static readonly NavLink Ladder = new(NavLinkKind.Ladder, new(23.1f, 0, 11.1f), new(24.9f, 6, 11.1f), 7, 101);
        public static readonly NavLink Manhole = new(NavLinkKind.Manhole, new(10.5f, 0, 32.1f), new(10.5f, -6, 32.1f), 7, 202);
        public static readonly NavLink Door = new(NavLinkKind.Door, new(39.3f, 0, 8.1f), new(41.1f, 0, 8.1f), 2, 303);

        public Town()
        {
            Box(World, 0, -1, 0, 57.6f, 0, 38.4f);                  // ground
            Box(World, 2, -7, 30, 55, -6, 34);                       // sewer floor
            Box(World, 24, 0, 8, 30, 6, 14);                         // a solid block with a roof
            Box(World, 40, 0, 4, 48, 3, 4.3f);                       // the yard's walls
            Box(World, 40, 0, 11.7f, 48, 3, 12);
            Box(World, 40, 0, 4, 40.3f, 3, 12);
            Box(World, 47.7f, 0, 4, 48, 3, 12);
            Box(World, 18, 0, 6, 21, 3, 6.4f);                       // a wall across the border x = 19.2
            World.OptimizeBroadPhase();
            using var builder = new LayeredNavChunkBuilder(World, Settings);
            using var workers = new R.RangeWorkers(Environment.ProcessorCount);
            for (int z = 0; z < 2; z++)
                for (int x = 0; x < 3; x++)
                {
                    NavLink[] links = (x, z) switch { (1, 0) => [Ladder], (0, 1) => [Manhole], _ => [] };
                    Chunks[z * 3 + x] = builder.Build(x, z, links, workers);
                }
        }

        public ChunkedLayeredNav Nav(int maxWindow = 400)
        {
            var nav = new ChunkedLayeredNav(Settings) { MaxWindow = maxWindow };
            foreach (var c in Chunks) nav.Add(c);
            return nav;
        }

        public void Dispose() => World.Dispose();
    }

    static Town town;
    static Town Shared => town ??= new Town();

    static (PathStatus Status, Vector3[] Corners, NavCornerLink[] Links) Route(ChunkedLayeredNav nav, Vector3 from, Vector3 to, uint allowed = NavLinkKinds.All)
    {
        var corners = new Vector3[64];
        var links = new NavCornerLink[64];
        var status = nav.FindPath(from, to, corners, links, out int count, allowed);
        return (status, corners[..count], links[..count]);
    }

    static int IndexOf(NavCornerLink[] links, NavLinkKind kind) => Array.FindIndex(links, l => l.Kind == kind);

    // ---- tests

    [Test]
    public static void CrossesChunkBorders()
    {
        var nav = Shared.Nav();
        // round the wall that stands across the border of chunks (0, 0) and (1, 0), on to chunk (2, 1)
        var (status, corners, _) = Route(nav, new(19.5f, 0, 3), new(19.5f, 0, 9));
        Check.That(status == PathStatus.Complete, $"round the wall: {status}");
        Check.That(corners.Length >= 2, "round the wall takes a corner");
        Check.That(corners.Any(c => c.X < 18 || c.X > 21), "the route goes round the wall's end");
        (status, corners, _) = Route(nav, new(2, 0, 2), new(55, 0, 36));
        Check.That(status == PathStatus.Complete, $"across three chunks: {status}");
        Check.Near(corners[^1].X, 55, .01f, "ends at the goal");
        Check.That(corners.All(c => MathF.Abs(c.Y) < .05f), "on the ground all the way");
        var at = new Vector3(2, 0, 2);
        foreach (var c in corners) { Check.That(nav.Walkable(at, c), $"walkable leg to {c}"); at = c; }
        Check.That(!nav.Walkable(new(19.5f, 0, 3), new(19.5f, 0, 9)), "not walkable through the wall");
    }

    [Test]
    public static void NodeBudget()
    {
        var nav = Shared.Nav();
        var corners = new Vector3[64];
        var links = new NavCornerLink[64];
        Vector3 from = new(2, 0, 2), to = new(55, 0, 36);
        var whole = nav.FindPath(from, to, corners, links, out int n, out int spent, NavLinkKinds.All, 0);
        Check.That(whole == PathStatus.Complete && spent > 200, $"unbudgeted: {whole}, {spent} spans expanded");
        // a tenth of what it needs: part of the way, toward the goal, and no more spans than the budget (a node over at most)
        int budget = spent / 10;
        var part = nav.FindPath(from, to, corners, links, out int pn, out int partSpent, NavLinkKinds.All, budget);
        Check.That(part == PathStatus.Partial && pn >= 1 && partSpent <= budget + 1, $"budget {budget}: {part}, {pn} corners, {partSpent} expanded");
        Check.That(Vector3.Distance(corners[pn - 1], to) < Vector3.Distance(from, to), "the partial route ends nearer the goal than it started");
        var last = corners[pn - 1];
        var again = nav.FindPath(from, to, corners, links, out int an, out int againSpent, NavLinkKinds.All, budget);
        Check.That(again == part && an == pn && againSpent == partSpent && corners[an - 1] == last, "the same budget gives the same route");
        // planned on from the partial route's end with the whole budget: the goal
        var on = nav.FindPath(last, to, corners, links, out int on1, out _, NavLinkKinds.All, spent);
        Check.That(on == PathStatus.Complete && corners[on1 - 1].X == 55, $"planned on from the end: {on}");
    }

    [Test]
    public static void SearchOverCallsGivesTheSameRoute()
    {
        var nav = Shared.Nav(maxWindow: 48);
        var search = new ChunkedLayeredNav.RouteSearch();
        (Vector3 From, Vector3 To)[] queries =
        [
            (new(2, 0, 2), new(55, 0, 36)),        // long: coarse, then legs
            (new(15, 0, 15), new(27, 6, 11)),       // up the ladder
            (new(4, 0, 20), new(30, -6, 32)),       // down the manhole
            (new(35, 0, 8), new(44, 0, 8)),         // through the door
            (new(19.5f, 0, 3), new(19.5f, 0, 9)),   // round the wall
        ];
        var a = new Vector3[64]; var al = new NavCornerLink[64];
        var b = new Vector3[64]; var bl = new NavCornerLink[64];
        foreach (var (from, to) in queries)
        {
            var whole = nav.FindPath(from, to, a, al, out int n);
            int calls = 0;
            nav.BeginPath(search, from, to);
            while (true)
            {
                int budget = 37;
                calls++;
                if (nav.ContinuePath(search, ref budget)) break;
                Check.That(budget <= 0, "a call stops only when its budget is spent");
            }
            var spread = nav.EndPath(search, b, bl, out int m);
            Check.That(spread == whole && m == n, $"{from} -> {to}: {whole} {n} corners at once, {spread} {m} over {calls} calls");
            for (int i = 0; i < n; i++) Check.That(a[i] == b[i] && al[i] == bl[i], $"corner {i} the same");
            Check.That(calls > 1, $"{from} -> {to} took more than one call ({calls})");
        }
        // the navigation changed between two calls: started over, the same route in the end
        var (f, t) = queries[1];
        var once = nav.FindPath(f, t, a, al, out int count);
        nav.BeginPath(search, f, t);
        int first = 20;
        nav.ContinuePath(search, ref first);
        int door = nav.AddLink(new NavLink(NavLinkKind.Door, new(5.1f, 0, 5.1f), new(6.3f, 0, 5.1f), 2));
        nav.RemoveLink(door);
        int left = int.MaxValue;
        Check.That(nav.ContinuePath(search, ref left) && search.StartedOver == 1, "started over after a change");
        var again = nav.EndPath(search, b, bl, out int c2);
        Check.That(again == once && c2 == count && b[c2 - 1] == a[count - 1], "the same route after starting over");
    }

    [Test]
    public static void UpALadderOntoARoof()
    {
        var nav = Shared.Nav();
        Check.That(nav.TryGetFloor(new(27, 6.2f, 11), out float roof, out var flags) && MathF.Abs(roof - 6) < .05f && flags == NavSpanFlags.Roof, $"a roof span: {roof} {flags}");
        var (status, corners, links) = Route(nav, new(15, 0, 15), new(27, 6, 11));
        Check.That(status == PathStatus.Complete, $"street to roof: {status}");
        int at = IndexOf(links, NavLinkKind.Ladder);
        Check.That(at >= 0 && links[at].Payload == 101, "takes the ladder");
        Check.Near(corners[at].Y, 0, .05f, "the ladder's foot on the street");
        Check.Near(corners[at + 1].Y, 6, .05f, "the ladder's top on the roof");
        Check.Near(corners[^1].Y, 6, .05f, "ends on the roof");
        // without ladders the roof is out of reach
        (status, _, _) = Route(nav, new(15, 0, 15), new(27, 6, 11), NavLinkKinds.All & ~NavLinkKinds.Of(NavLinkKind.Ladder));
        Check.That(status == PathStatus.Partial, $"no ladders, no roof: {status}");
    }

    [Test]
    public static void ThroughADoor()
    {
        var nav = Shared.Nav();
        var (status, _, _) = Route(nav, new(35, 0, 8), new(44, 0, 8));
        Check.That(status == PathStatus.Partial, $"the yard is closed without its door: {status}");
        int door = nav.AddLink(Town.Door);
        Check.That(nav.LinkResolved(door), "the door's ends stand on spans");
        (status, var corners, var links) = Route(nav, new(35, 0, 8), new(44, 0, 8));
        Check.That(status == PathStatus.Complete, $"through the door: {status}");
        int at = IndexOf(links, NavLinkKind.Door);
        Check.That(at >= 0 && links[at].Link == door && links[at].Payload == 303, "the corner before the door names it");
        Check.That(corners[at].X < 40 && corners[at + 1].X > 40.3f, "the door's two sides");
        nav.SetLinkEnabled(door, false);
        (status, _, _) = Route(nav, new(35, 0, 8), new(44, 0, 8));
        Check.That(status == PathStatus.Partial, $"a locked door: {status}");
        nav.RemoveLink(door);
    }

    [Test]
    public static void DownAManholeIntoTheSewer()
    {
        var nav = Shared.Nav();
        Check.That(nav.TryGetFloor(new(30, -5.5f, 32), out float floor, out var flags) && flags == NavSpanFlags.Sewer && MathF.Abs(floor + 6) < .05f, $"a sewer span: {floor} {flags}");
        var (status, corners, links) = Route(nav, new(5, 0, 25), new(40, -6, 32));
        Check.That(status == PathStatus.Complete, $"street to sewer: {status}");
        int at = IndexOf(links, NavLinkKind.Manhole);
        Check.That(at >= 0 && links[at].Payload == 202, "down the manhole");
        Check.Near(corners[at + 1].Y, -6, .05f, "the manhole's foot");
        Check.That(corners.Skip(at + 1).All(c => MathF.Abs(c.Y + 6) < .05f), "on in the sewer, across the chunk border");
        Check.Near(corners[^1].X, 40, .01f, "at the goal");
    }

    [Test]
    public static void RuntimePatchByADoor()
    {
        var nav = Shared.Nav();
        // a floor at 10 m that no collision holds: a building's upper storey made at run time
        for (int round = 0; round < 3; round++)
        {
            var patch = nav.RentPatch(6, 6, new Vector2(44, 20));
            for (int z = 0; z < 6; z++)
                for (int x = 0; x < 6; x++)
                    patch.AddSpan(x, z, 10, NavSpanFlags.Indoor, (byte)(x == 3 && z < 5 ? 0x7E : 0xFF)); // a wall east of x 3, open at z 5
            int id = nav.AddPatch(patch);
            int stairs = nav.AddLink(new NavLink(NavLinkKind.Stairs, new(43.5f, 0, 21.5f), new(44.3f, 10, 21.5f), 12, 404));
            Check.That(nav.LinkResolved(stairs), "the stairs end on the patch");
            var (status, corners, links) = Route(nav, new(36, 0, 25), new(47.3f, 10, 20.3f));
            Check.That(status == PathStatus.Complete, $"onto the patch: {status}");
            int at = IndexOf(links, NavLinkKind.Stairs);
            Check.That(at >= 0 && links[at].Payload == 404, "by the stairs");
            Check.Near(corners[^1].Y, 10, .01f, "on the patch's floor");
            Check.That(corners.Skip(at + 1).Any(c => c.Z > 23), "round the wall's open end");
            nav.RemovePatch(id);
            Check.That(!nav.LinkResolved(stairs), "the stairs' top waits for its patch");
            (status, corners, _) = Route(nav, new(36, 0, 25), new(47.3f, 10, 20.3f));
            Check.That(corners.All(c => c.Y < 1), $"no patch, no route up: {status}");
            nav.RemoveLink(stairs);
        }
    }

    [Test]
    public static void PatchStairsKeptAndAddedAgain()
    {
        var nav = Shared.Nav();
        // two floors (10 m and 13 m) of a 6 x 10 patch, a flight along z on x 0..1 rising 0.5 m a column from z 2 to z 7,
        // a wall between the flight and the rest (x 2) on both floors but at z 0..1 and z 8..9 (the landings)
        var patch = nav.RentPatch(6, 10, new Vector2(44, 20));
        for (int z = 0; z < 10; z++)
            for (int x = 0; x < 6; x++)
            {
                bool flight = x < 2 && z >= 2 && z <= 7, wall = z >= 2 && z <= 7;
                byte open = (byte)(x == 1 && wall ? 0xFF & ~(1 << 0) & ~(1 << 1) & ~(1 << 7) : x == 2 && wall ? 0xFF & ~(1 << 4) & ~(1 << 3) & ~(1 << 5) : 0xFF);
                if (flight) patch.AddSpan(x, z, 10 + (z - 1) * .5f, NavSpanFlags.Indoor | NavSpanFlags.Stairs, open);
                else
                {
                    if (!(x < 2 && z >= 8)) patch.AddSpan(x, z, 10, NavSpanFlags.Indoor, open);
                    if (!(x < 2 && z < 2)) patch.AddSpan(x, z, 13, NavSpanFlags.Indoor, open);
                }
            }
        // sealed on another thread, as a game's opening job would
        System.Threading.Tasks.Task.Run(() => nav.SealPatch(patch)).Wait();
        Check.That(patch.Sealed, "sealed off the world's thread");
        int id = nav.AddPatch(patch);
        int door = nav.AddLink(new NavLink(NavLinkKind.Door, new(43.5f, 0, 20.3f), new(44.9f, 10, 20.3f), 2, 505));
        for (int round = 0; round < 2; round++)
        {
            var (status, corners, links) = Route(nav, new(36, 0, 25), new(47.3f, 13, 20.3f));
            Check.That(status == PathStatus.Complete, $"up the stairs (round {round}): {status}");
            Check.That(IndexOf(links, NavLinkKind.Door) >= 0, "in by the door");
            Check.Near(corners[^1].Y, 13, .01f, "on the upper floor");
            Check.That(corners.Any(c => c.Y > 10.4f && c.Y < 12.6f), "a corner on the flight");
            nav.RemovePatch(id, keep: true);
            Check.That(!nav.LinkResolved(door) && patch.Sealed && patch.Id == 0, "kept out of the world, sealed");
            int pooled = nav.PooledPatches;
            id = nav.AddPatch(patch);
            Check.That(nav.LinkResolved(door) && nav.PooledPatches == pooled, "added again from the caller's hands");
        }
        // walls of a step only: no stairs flag, no way up
        var flat = nav.RentPatch(2, 4, new Vector2(50, 20));
        for (int z = 0; z < 4; z++) for (int x = 0; x < 2; x++) flat.AddSpan(x, z, 10 + z * .5f, NavSpanFlags.Indoor);
        int fid = nav.AddPatch(flat);
        int up = nav.AddLink(new NavLink(NavLinkKind.Door, new(49.5f, 0, 20.3f), new(50.3f, 10, 20.3f), 2, 506));
        var (st2, c2, _) = Route(nav, new(48, 0, 21), new(50.3f, 11.5f, 22.1f));
        Check.That(st2 != PathStatus.Complete || c2[^1].Y < 10.6f, $"0.5 m rises are no walk without stairs: {st2}");
        nav.RemoveLink(up); nav.RemovePatch(fid);
        nav.RemoveLink(door);
        nav.RemovePatch(id, keep: true);
        nav.ReturnPatch(patch);
        Check.That(nav.PatchCount == 0, "no patch left");
    }

    [Test]
    public static void PartialUnderBudget()
    {
        var full = Shared.Nav();
        var (status, _, _) = Route(full, new(2, 0, 2), new(55, 0, 36));
        Check.That(status == PathStatus.Complete, "the full search reaches it");
        int fullExpanded = full.LastExpanded;
        var nav = new ChunkedLayeredNav(Shared.Settings) { MaxExpanded = 200 };
        foreach (var c in Shared.Chunks) nav.Add(c);
        (status, var corners, _) = Route(nav, new(2, 0, 2), new(55, 0, 36));
        Check.That(status == PathStatus.Partial, $"200 spans do not reach it: {status}");
        Check.That(corners.Length > 0 && Vector3.Distance(corners[^1], new(55, 0, 36)) < Vector3.Distance(new(2, 0, 2), new(55, 0, 36)), "partial ends nearer the goal");
        Check.That(nav.LastExpanded < fullExpanded, $"expanded {nav.LastExpanded} of {fullExpanded}");
    }

    [Test]
    public static void StitchesAsChunksComeAndGo()
    {
        var nav = new ChunkedLayeredNav(Shared.Settings);
        nav.Add(Shared.Chunks[0]);
        var (status, _, _) = Route(nav, new(5, 0, 5), new(25, 0, 5));
        Check.That(status != PathStatus.Complete, $"the neighbour is not loaded: {status}");
        nav.Add(Shared.Chunks[1]);
        (status, _, _) = Route(nav, new(5, 0, 5), new(25, 0, 5));
        Check.That(status == PathStatus.Complete, $"stitched: {status}");
        nav.Remove(1, 0);
        (status, _, _) = Route(nav, new(5, 0, 5), new(25, 0, 5));
        Check.That(status != PathStatus.Complete, $"unstitched: {status}");
        nav.Add(Shared.Chunks[1]);
        (status, _, var links) = Route(nav, new(15, 0, 15), new(27, 6, 11));
        Check.That(status == PathStatus.Complete && IndexOf(links, NavLinkKind.Ladder) >= 0, "the baked ladder is back with its chunk");
    }

    [Test]
    public static void LongRoutesGoCoarseFirst()
    {
        // eight chunks in a row, a wall across the whole street at x 75 and a sewer under it with a manhole each side
        using var world = new R.CollisionWorld();
        float length = 8 * 19.2f;
        Box(world, 0, -1, 0, length, 0, 19.2f);
        Box(world, 60, -7, 8, 92, -6, 12);
        Box(world, 75, 0, -1, 75.5f, 5, 20.2f);
        for (int i = 0; i < 6; i++) Box(world, 20 + i * 20, 0, 4 + (i % 2) * 6, 21, 3, 9 + (i % 2) * 6); // walls to go round
        world.OptimizeBroadPhase();
        var settings = Small();
        var west = new NavLink(NavLinkKind.Manhole, new(65.1f, 0, 10.1f), new(65.1f, -6, 10.1f), 7, 1);
        var east = new NavLink(NavLinkKind.Manhole, new(85.5f, 0, 10.1f), new(85.5f, -6, 10.1f), 7, 2);
        using var builder = new LayeredNavChunkBuilder(world, settings);
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        var nav = new ChunkedLayeredNav(settings) { MaxWindow = 80, Margin = 12 };
        for (int x = 0; x < 8; x++) nav.Add(builder.Build(x, 0, x == 3 ? [west] : x == 4 ? [east] : [], workers));
        var (status, corners, links) = Route(nav, new(3, 0, 10), new(150, 0, 10));
        Check.That(status == PathStatus.Complete, $"150 m through the sewer: {status}");
        int down = IndexOf(links, NavLinkKind.Manhole);
        Check.That(down >= 0 && links[down].Payload == 1, "down the west manhole");
        int up = Array.FindIndex(links, down + 1, l => l.Kind == NavLinkKind.Manhole);
        Check.That(up > down && links[up].Payload == 2, "up the east manhole");
        Check.Near(corners[^1].X, 150, .01f, "at the goal");
        Check.That(corners.All(c => c.X < 75 || c.X > 75.5f || c.Y < -5), "never through the wall");
        // only the fine search would give up at the window
        var narrow = new ChunkedLayeredNav(settings) { MaxWindow = 80, Margin = 12, MaxCoarseExpanded = 0 };
        for (int x = 0; x < 8; x++) if (nav.TryGet(x, 0, out var c)) narrow.Add(c);
        (status, _, _) = Route(narrow, new(3, 0, 10), new(150, 0, 10));
        Check.That(status == PathStatus.Partial, $"without the coarse graph: {status}");
    }

    [Test]
    public static void ANearGoalTheLongWayRound()
    {
        // two by four chunks: a wall between the start and a goal nine metres off, open only 56 m away
        using var world = new R.CollisionWorld();
        Box(world, 0, -1, 0, 38.4f, 0, 76.8f);
        Box(world, 19, 0, -1, 19.5f, 5, 66);
        Box(world, 28, 0, 20, 34, 6, 20.4f);                   // a room with no door, a roof and a ladder up to it
        Box(world, 28, 0, 25.6f, 34, 6, 26);
        Box(world, 28, 0, 20, 28.4f, 6, 26);
        Box(world, 33.6f, 0, 20, 34, 6, 26);
        Box(world, 28, 5.7f, 20, 34, 6, 26);
        world.OptimizeBroadPhase();
        var settings = Small();
        var ladder = new NavLink(NavLinkKind.Ladder, new(27.1f, 0, 23.1f), new(29.1f, 6, 23.1f), 7, 1);
        using var builder = new LayeredNavChunkBuilder(world, settings);
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        var nav = new ChunkedLayeredNav(settings) { MaxWindow = 160, Margin = 12 };
        for (int z = 0; z < 4; z++)
            for (int x = 0; x < 2; x++) nav.Add(builder.Build(x, z, (x, z) == (1, 1) ? [ladder] : [], workers));
        var (status, corners, _) = Route(nav, new(15, 0, 10), new(24, 0, 10));
        Check.That(status == PathStatus.Complete, $"round the wall's far end: {status}");
        Check.That(corners.Any(c => c.Z > 66), "by the wall's far end");
        // the shut room: beside it on the ground, not on the roof over the goal
        (status, corners, _) = Route(nav, new(24, 0, 10), new(31, 6, 23.1f));
        Check.That(status == PathStatus.Complete, $"up the ladder: {status}");
        (status, corners, _) = Route(nav, new(24, 0, 10), new(31, 0, 23.1f));
        Check.That(status == PathStatus.Partial && corners[^1].Y < 1, $"the shut room: {status}, ends at {corners[^1]}");
    }

    static void Slab(List<float> at, List<int> tri, float x0, float y0, float z0, float x1, float y1, float z1)
    {
        int first = at.Count / 3;
        for (int k = 0; k < 8; k++) { at.Add((k & 1) == 0 ? x0 : x1); at.Add((k & 2) == 0 ? y0 : y1); at.Add((k & 4) == 0 ? z0 : z1); }
        foreach (int i in new[] { 0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3 }) tri.Add(first + i);
    }

    [Test]
    public static void ChunksFromTriangles()
    {
        // two chunks side by side of ground at y 1: a thin wall across the first with a 1.8 m gap, a platform 0.7 m up with a ramp onto it, a house with a flat roof on
        // the border between them, ground under the water's surface at the far end
        var at = new List<float>(); var tri = new List<int>();
        Slab(at, tri, -5, 0, -5, 50, 1, 25);
        Slab(at, tri, 8, 1, -5, 8.2f, 4, 12); Slab(at, tri, 8, 1, 13.8f, 8.2f, 4, 25);
        Slab(at, tri, 12, 1, 2, 15, 1.7f, 10);
        int ramp = at.Count / 3;                                  // (from (13.5, 1.7, 10) down to z 17)
        foreach (var v in new Vector3[] { new(12, 1.7f, 10), new(15, 1.7f, 10), new(12, 1, 17), new(15, 1, 17) }) { at.Add(v.X); at.Add(v.Y); at.Add(v.Z); }
        foreach (int i in new[] { 0, 1, 2, 1, 3, 2 }) tri.Add(ramp + i);
        Slab(at, tri, 17, 1, 4, 23, 5, 10);
        Slab(at, tri, 50, -4, -5, 60, -3, 25);
        var settings = Small(); settings.Flags = null; settings.Bottom = .1f;
        using var builder = LayeredNavChunkBuilder.ForTriangles(settings);
        var positions = at.ToArray(); var indices = tri.ToArray();
        LayeredNavChunk a = builder.FromTriangles(0, 0, positions, indices), b = builder.FromTriangles(1, 0, positions, indices);
        var nav = new ChunkedLayeredNav(settings);
        nav.Add(a); nav.Add(b);
        var (status, corners, _) = Route(nav, new(4, 1, 4), new(11, 1, 4));
        Check.That(status == PathStatus.Complete && corners.Any(c => c.Z > 11.5f && c.Z < 14.3f), $"through the gap in the wall: {status}");
        (status, corners, _) = Route(nav, new(13.5f, 1, 18), new(13.5f, 1.7f, 4));
        Check.That(status == PathStatus.Complete && MathF.Abs(corners[^1].Y - 1.7f) < .05f, $"up the ramp onto the platform: {status}");
        (status, corners, _) = Route(nav, new(16, 1, 7), new(24.5f, 1, 7));
        Check.That(status == PathStatus.Complete && corners.Any(c => c.Z < 4 || c.Z > 10), $"round the house over the border: {status}");
        bool roof = false, inside = false, wet = false;
        for (int z = 0; z < 32; z++)
            for (int x = 0; x < 32; x++)
                for (int s = a.First(x, z); s < a.End(x, z); s++)
                {
                    float px = (x + .5f) * .6f, pz = (z + .5f) * .6f;
                    if (px > 17.5f && pz > 4.5f && pz < 9.5f) { roof |= a.Flags(s) == NavSpanFlags.Roof && MathF.Abs(a.Floor(s) - 5) < .01f; inside |= a.Floor(s) < 4 && a.Flags(s) != NavSpanFlags.Indoor; }
                    wet |= a.Floor(s) < 0;
                }
        Check.That(roof && !inside && !wet, $"a roof {roof}, open ground in the house {inside}, floors under water {wet}");
        // into a chunk used before: the same
        var again = builder.FromTriangles(0, 0, positions, indices, b);
        Check.That(again == b && again.SameAs(a), "made again into another's arrays: the same");
        // a city cell's size
        var large = Small(320); large.Flags = null;
        using var full = LayeredNavChunkBuilder.ForTriangles(large);
        at.Clear(); tri.Clear();
        for (int z = -1; z < 81; z++) for (int x = -1; x < 81; x++) { int f = at.Count / 3; foreach (var (i, j) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) }) { at.Add((x + i) * 2.4f); at.Add(MathF.Sin((x + i) * .2f) * MathF.Cos((z + j) * .15f)); at.Add((z + j) * 2.4f); } foreach (int i in new[] { 0, 1, 2, 1, 3, 2 }) tri.Add(f + i); }
        for (int z = 0; z < 6; z++) for (int x = 0; x < 6; x++) Slab(at, tri, x * 32 + 6, -2, z * 32 + 6, x * 32 + 22, 12, z * 32 + 24);
        positions = at.ToArray(); indices = tri.ToArray();
        LayeredNavChunk cell = null;
        for (int i = 0; i < 3; i++) cell = full.FromTriangles(0, 0, positions, indices, cell);
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++) cell = full.FromTriangles(0, 0, positions, indices, cell);
        Console.WriteLine($"  a 192 m cell from triangles: {watch.Elapsed.TotalMilliseconds / 10:F0} ms, {cell.SpanCount} spans, {cell.CoarseNodeCount} crossings");
    }

    [Test]
    public static void SameChunkOnAnyNumberOfThreads()
    {
        var t = Shared;
        using var builder = new LayeredNavChunkBuilder(t.World, t.Settings);
        using var one = new R.RangeWorkers(1);
        using var many = new R.RangeWorkers(Math.Max(2, Environment.ProcessorCount));
        var a = builder.Build(1, 0, [Town.Ladder], one);
        var b = builder.Build(1, 0, [Town.Ladder], many);
        Check.That(a.SameAs(b) && a.SameAs(t.Chunks[1]), "one thread and many bake the same chunk");
        Check.That(Bytes(a).AsSpan().SequenceEqual(Bytes(b)), "and save the same bytes");
    }

    static byte[] Bytes(LayeredNavChunk c)
    {
        using var m = new MemoryStream();
        c.Save(m);
        return m.ToArray();
    }

    [Test]
    public static void SaveLoadRoundTrip()
    {
        var nav = Shared.Nav();
        var loadedNav = new ChunkedLayeredNav(Shared.Settings);
        string dir = Path.Combine(Path.GetTempPath(), "codex-nav-test-" + Environment.ProcessId);
        try
        {
            foreach (var c in Shared.Chunks)
            {
                string path = Path.Combine(dir, $"{c.X}_{c.Z}.nav");
                c.Save(path);
                var back = LayeredNavChunk.Load(path);
                Check.That(back.SameAs(c), $"chunk {c.X},{c.Z} reads back the same");
                loadedNav.Add(back);
            }
            // a pooled chunk read again with another chunk's file reuses its arrays and holds that chunk exactly
            var reused = LayeredNavChunk.Load(Path.Combine(dir, $"{Shared.Chunks[0].X}_{Shared.Chunks[0].Z}.nav"), null);
            foreach (var c in Shared.Chunks)
            {
                var into = LayeredNavChunk.Load(Path.Combine(dir, $"{c.X}_{c.Z}.nav"), reused);
                Check.That(ReferenceEquals(into, reused) && into.SameAs(c), $"chunk {c.X},{c.Z} reads back the same into a reused chunk");
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        foreach (var (from, to) in new (Vector3, Vector3)[] { (new(2, 0, 2), new(55, 0, 36)), (new(15, 0, 15), new(27, 6, 11)), (new(5, 0, 25), new(40, -6, 32)) })
        {
            var a = Route(nav, from, to);
            var b = Route(loadedNav, from, to);
            Check.That(a.Status == b.Status && a.Corners.AsSpan().SequenceEqual(b.Corners) && a.Links.AsSpan().SequenceEqual(b.Links), $"same route {from} -> {to}");
        }
    }

    [Test]
    public static void CutShutsAnOpening()
    {
        // one chunk of ground split by a wall along z 10..10.3 with a 1.8 m gap at x 9..10.8 (a door's opening)
        using var world = new R.CollisionWorld();
        Box(world, 0, -1, 0, 19.2f, 0, 19.2f);
        Box(world, 0, 0, 10, 9, 3, 10.3f);
        Box(world, 10.8f, 0, 10, 19.2f, 3, 10.3f);
        world.OptimizeBroadPhase();
        var settings = Small();
        using var builder = new LayeredNavChunkBuilder(world, settings);
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        var chunk = builder.Build(0, 0, [], workers);
        Vector3 a = new(9.9f, 0, 5), b = new(9.9f, 0, 15);
        var open = new ChunkedLayeredNav(settings);
        open.Add(chunk);
        var through = Route(open, a, b);
        Check.That(through.Status == PathStatus.Complete && through.Corners.All(c => MathF.Abs(c.X - 9.9f) < 1), $"through the opening: {through.Status}, {string.Join(" ", through.Corners)}");
        open.Remove(0, 0);
        // the door shut: its box (in a frame turned a quarter, to check the transform) cut off the walk
        var turn = Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(9.9f, 0, 10.15f);
        int cut = chunk.Cut(turn, new(-.45f, -.6f, -.9f), new(.45f, 2.5f, .9f));
        Check.That(cut > 0, $"spans cut: {cut}");
        var shut = new ChunkedLayeredNav(settings);
        shut.Add(chunk);
        var (status, corners, _) = Route(shut, a, b);
        Check.That(status != PathStatus.Complete && !shut.Walkable(a, b), $"no way through once cut: {status}, {corners.Length} corners");
        Check.That(Route(shut, a, new(2, 0, 5)).Status == PathStatus.Complete, "the rest of the ground still walked");
    }

    [Test]
    public static void FindPathAllocatesNothingOnceWarm()
    {
        var nav = Shared.Nav();
        nav.AddLink(Town.Door);
        var corners = new Vector3[32];
        var links = new NavCornerLink[32];
        (Vector3, Vector3)[] queries = [(new(2, 0, 2), new(55, 0, 36)), (new(15, 0, 15), new(27, 6, 11)), (new(5, 0, 25), new(40, -6, 32)), (new(35, 0, 8), new(44, 0, 8)), (new(2, 0, 2), new(100, 0, 100))];
        for (int i = 0; i < 3; i++) foreach (var (a, b) in queries) { nav.FindPath(a, b, corners, links, out _); nav.Walkable(a, b); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        int total = 0;
        for (int i = 0; i < 50; i++)
            foreach (var (a, b) in queries)
            {
                nav.FindPath(a, b, corners, links, out int n);
                IPathfinder finder = nav;
                finder.FindPath(a, b, corners, out int m);
                total += n + m + (nav.Walkable(a, b) ? 1 : 0);
            }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(bytes == 0, $"{bytes} bytes over 500 queries");
        Check.That(total > 0, "routes were found");
    }

    /// <summary>A 192 m city cell (320 x 320 columns): streets, 64 blocks of solid and storeyed buildings with door gaps,
    /// sewers under the streets. Reports the bake time and the chunk's size.</summary>
    [Test]
    public static void CityChunkBakeCost()
    {
        using var world = new R.CollisionWorld();
        var watertight = new HashSet<R.Collider>();
        float size = 192;
        Box(world, -20, -1, -20, size + 20, 0, size + 20);
        uint seed = 12345;
        float Next() { seed = seed * 1664525 + 1013904223; return (seed >> 8) / 16777216f; }
        for (int bz = 0; bz < 8; bz++)
            for (int bx = 0; bx < 8; bx++)
            {
                float x0 = bx * 24 + 4, z0 = bz * 24 + 4, x1 = x0 + 16, z1 = z0 + 16;
                int floors = 2 + (int)(Next() * 8);
                float top = floors * 3.5f;
                if (((bx + bz) & 1) == 0)
                {
                    var node = world.CreateNode("block");
                    node.position = new R.Vector3((x0 + x1) * .5f, top * .5f, (z0 + z1) * .5f);
                    watertight.Add(node.AddBox(new R.Vector3(16, top, 16)));
                    continue;
                }
                // a storeyed shell: walls with a door gap on the south side, a slab per floor, a roof
                Box(world, x0, 0, z0, x0 + 7, top, z0 + .3f);
                Box(world, x0 + 9, 0, z0, x1, top, z0 + .3f);
                Box(world, x0 + 7, 2.4f, z0, x0 + 9, top, z0 + .3f);
                Box(world, x0, 0, z1 - .3f, x1, top, z1);
                Box(world, x0, 0, z0, x0 + .3f, top, z1);
                Box(world, x1 - .3f, 0, z0, x1, top, z1);
                for (int f = 1; f <= floors; f++)
                {
                    float y = f * 3.5f;
                    if (f < floors) { Box(world, x0, y - .2f, z0, x0 + 12, y, z1); Box(world, x0 + 14, y - .2f, z0, x1, y, z1); } // a stairwell gap
                    else Box(world, x0, y - .2f, z0, x1, y, z1);
                }
            }
        for (int i = 0; i < 4; i++) Box(world, -10, -7, i * 48 + 1, size + 10, -6, i * 48 + 3);                 // sewers under the streets
        world.OptimizeBroadPhase();
        var settings = new LayeredNavChunkSettings { Columns = 320, Step = .6f, Bottom = -10, Top = 40, Watertight = watertight };
        using var builder = new LayeredNavChunkBuilder(world, settings);
        using var workers = new R.RangeWorkers(Environment.ProcessorCount);
        var clock = Stopwatch.StartNew();
        var chunk = builder.Build(0, 0, [], workers);
        double ms = clock.Elapsed.TotalMilliseconds;
        var bytes = Bytes(chunk);
        int roofs = 0, indoor = 0, sewer = 0;
        for (int i = 0; i < chunk.SpanCount; i++)
        {
            var f = chunk.Flags(i);
            if (f == NavSpanFlags.Roof) roofs++;
            else if (f == NavSpanFlags.Indoor && chunk.Floor(i) > -2) indoor++;
            else if (chunk.Floor(i) < -2) sewer++;
        }
        Console.WriteLine($"     192 m chunk on {Environment.ProcessorCount} threads: {ms:F0} ms, {chunk.SpanCount} spans ({roofs} roof, {indoor} indoor, {sewer} sewer), " +
                          $"{chunk.CoarseNodeCount} coarse nodes, {chunk.CoarseEdgeCount} coarse edges, {chunk.MemoryBytes / 1024} KB in memory, {bytes.Length / 1024} KB on disk");
        Check.That(roofs > 1000 && indoor > 10000 && sewer > 1000, "roofs, storeys and sewers baked");
        var nav = new ChunkedLayeredNav(settings);
        nav.Add(chunk);
        var corners = new Vector3[64];
        clock.Restart();
        var status = nav.FindPath(new(2, 0, 2), new(190, 0, 190), corners, out int count);
        Console.WriteLine($"     corner to corner: {status}, {count} corners, {nav.LastExpanded} spans expanded, {clock.Elapsed.TotalMilliseconds:F1} ms (cold)");
        Check.That(status == PathStatus.Complete, "across the cell");
        // into the storeyed building at block (1, 0) through its door gap
        status = nav.FindPath(new(2, 0, 2), new(36, 0, 10), corners, out count);
        Check.That(status == PathStatus.Complete, $"into a building through its door gap: {status}");
    }
}
