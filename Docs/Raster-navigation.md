# Raster navigation and the integer API

Lockstep-safe routing over a blocked/open raster, beside the float, multi-storey `LayeredNavigationGrid`. Everything is in
`Runtime/Navigation/` (namespace `CodexEngine.Navigation`): `NavUnits.cs` (`NavPoint`, `NavUnits`, `NavMath`,
`ClearanceClasses`), `NavigationRaster.cs`, `LayeredNavigationGrid.Raster.cs` (units, `FromRaster`) and
`LayeredNavigation.Integer.cs` (integer queries), `LayeredAnyAngle.cs` (any-angle legs),
`LayeredNavigationGrid.Refresh.cs` and `LayeredFlowAtlas.Raster.cs` (refresh, labels, approachability, portal costs),
`LayeredFlowField.cs` (the routes of raster grids, X11), `LayeredNavigationGrid.Escape.cs` (the escape query, X9),
`LayeredRouteBatch.cs` (budgeted, job-parallel field builds, X10); capacity and `Reserve` (X12) in
`LayeredNavigationGrid.Refresh.cs`. Checks:
`Tests/CodexEngine.Tests/RasterNavTests.cs`, `AnyAngleTests.cs`, `RasterRefreshTests.cs`, `RouteBatchTests.cs`.

## Units

- A `NavPoint(X, Y, Z)` is in integer units, X/Z on the ground plane, Y up. `NavUnits(PerMetre, Cell, OriginX, OriginY,
  OriginZ)` is a grid's frame; `PerMetre` 0 means the grid only takes float queries.
- A raster grid takes its units from its raster. A constructor-built grid takes them from the constructor overload with
  `unitsPerMetre`, which throws unless the cell size and origin are whole numbers of units. Its floors are rounded to units.
- Grid queries in units: `Cell(x, z)`, `Support(column, y)`, `CenterOf(node)` (cell centre at the floor; odd cells round
  down), `FloorUnits(node)`.

## The integer router API (`LayeredNavigation`)

The float queries' rules on `NavPoint`, with exact tie rules, so every machine gets the same answer:

| Query | Rule |
|---|---|
| `Resolve(feet, profile)` | the float rule; the support tolerance floored to units |
| `ClearWalkSegment(from, to, profile[, node, end])` | integer grid walk; the next boundary by a `long` cross-multiplied compare; an exact tie (the segment crosses a cell corner) steps diagonally |
| `Seek(from, to, profile, lookAhead, side, out dirX, out dirZ)` | the float probes in 30° steps from a Q14 table, unit vector by integer square root; returns the step (0 straight, odd toward `side`, -1 none) and a Q14 heading |
| `SnapGoal(target, profile)` | the float goal search and ledge approach; ties go to the smallest `long` squared distance, then row-major order |
| `Rebuild(target, mask[, workers])` | as the float rebuild, goals from `SnapGoal`; `Target(profile)` returns the target last used |
| `Routes(node, profile)` | whether the node has a route to the class's goal (`RouteCost` finite) without computing it: on raster grids its region lies in the goal's component; false for a class never built or stale since a `Refresh` |
| `ClearSweep(a, b, radius[, ignoredOwner])`, `ClearProfileSweep(a, b, profile[, ignoredOwner])` | raster grids only: the exact capsule sweep below, at a radius or at a class's radius |

They allocate nothing once warm. The read-only ones are safe from any number of jobs while nobody rebuilds.
Parity with the float API on a grid whose units are exact floats (128 per metre): `Resolve`, `ClearWalkSegment` and goal
snapping agree on 10,000 random queries; `ClearWalkSegment` may differ only where the float walk's 1e-5 tie test
meets a cell corner. `Seek` differs on under 1% of queries, where an integer probe point rounds across a cell boundary
(its probe lengths and headings are whole units).

## `NavigationRaster`

- `new NavigationRaster(width, length, cellUnits, originX, originZ, terrain)`: one terrain byte per cell, row-major (Z
  outer), non-zero blocked. Cells must be an even number of units, so cell centres are integral. The outside counts as
  blocked.
- Stamps: `Stamp(owner, cx0, cz0, w, h, mask)` / `Unstamp(...)` with a non-zero owner key. A cell keeps a `ushort`
  stamp count and the XOR of its stampers' keys, so `Owner(cx, cz)` (the single stamper, else 0) and unstamping are
  exact for any blocker shape. `Version` rises on every change. Clearance is brought up to date around a stamp.
  Each change that flips cells between blocked and open goes to a small dirty log:
  `DirtySince(version, out x0, out z0, out x1, out z1)` gives a rectangle holding every cell flipped after a version
  (false when none). The log keeps 32 entries; older ones merge, so a reader far behind gets a slightly larger
  rectangle. Grids built from the raster follow it at their next `Refresh`.
- `Clearance(cx, cz)`: the exact distance from the cell centre to the nearest blocked cell (or the outside), floored, at
  most `ClearanceCap` (16 cells). Computed separably: the nearest blocked cell per row, then rows outward.
- `DiscClear(x, z, r)`, `ClearSweep(ax, az, bx, bz, r, ignoredOwner)`: the exact capsule-box test (`CapsuleHitsBox`,
  `Int128` cross products). For r > 0 touching is not a hit; r = 0 is a segment, which hits any blocked cell it touches,
  so it never slips between two diagonal cells. Cells whose single owner is `ignoredOwner` are left out (a body leaving
  its own footprint). The sweep goes in one-cell pieces; a piece is accepted at once when the clearance under its middle
  covers the radius plus its farther end, otherwise every blocked cell near it is tested exactly against the whole
  segment, so the result does not depend on the pieces. Both paths agree bit for bit (checked).
- `SweepLimit(...)`: the clear prefix in 1024ths of the sweep (largest k whose sweep to a + (b - a)·k / 1024 is clear).
- Read-only queries are safe from any number of jobs; stamping is not.

## Raster grids (`LayeredNavigationGrid.FromRaster`)

```csharp
var classes = new int[radii.Length]; var classRadius = new int[radii.Length];
int count = ClearanceClasses.Collapse(raster.CellUnits, radii, classes, classRadius);   // radii in units, any order
var grid = LayeredNavigationGrid.FromRaster(raster, heights, classRadius[..count], perMetre, jobs);
```

- One span per cell at `heights` (units; empty = 0), eight links per span in a fixed slot order (ascending neighbour
  index; `RasterSlots`), so node and edge numbering never moves. Slots off the grid link a span to itself with no class.
- Body class p stands where the cell is open and `Clearance >= radius[p]` (ascending, at most 8 classes, 0 = any open
  cell); `ProfileRadius(p)` returns it. Links: `occ[a] & occ[b]`, a diagonal also needs both side cells.
- On square cells a centre's clearance only takes the values (cell / 2)·√(u² + v²), u and v 0 or odd, so
  `ClearanceClasses.Collapse` merges radii that erode the same cells. On 100 cm cells the 25 cm bands from 50 to 250 cm
  become 4 classes (50, 150, 212, 250); on 50 cm cells 7 (75, 106, 125, 175, 215, 225, 257).
- Costs are integers: link costs as the float rule (40 per cell of rise, half to even), and portal costs by what lies
  beyond each portal (see "Route quality" below), so routes are the same on every machine. A raster grid routes the
  same nodes to the same goals as the same spans and links passed to the constructor, along descents 9 % shorter on
  average (checked on every node); grids built any other way keep the legacy region costs exactly.
- No gates, one storey; the routing tables of every class are built in `FromRaster` (on `jobs` when given), so routers
  never take the lock of the gate-state cache. `Save` writes a raster grid as a plain grid.
- Cost on a shared 12-thread PC (`SweepAndBuildCost`): the 256² raster with its clearance about 5 ms; `FromRaster` with
  4 classes 210-340 ms on one thread, 115-165 ms on 12 (the same runs without X11: 180-230 and 90-100 ms); a sweep of
  up to 15 m at 60 cm about 0.2 µs (0.25 µs without the clearance skips).

## Route quality: portal costs by what lies beyond (X11)

A raster grid's routes come from a hierarchical field: flows inside 12 × 12 tiles (regions) and a search over the portals
between them. The legacy costs (each region's exit by its centre's distance to the next region's, one exit per region,
each portal flow heading for its nearest crossing) made the descent take a longer way round than the grid's own
shortest path: up to 3.4× on random rasters, and 75 % of routes longer than the exact path. Pulling a route taut (the
any-angle legs) cannot undo that. Raster grids now cost the portal graph by what lies beyond each portal:

- **Portals in runs.** A region's crossings into one neighbour are split into runs of `PortalRun` (4) cells along the
  tile edge (a corner crossing is a run of its own), so a node heading for a portal heads for a crossing near the one
  its route needs. About 1.75× the portals of one per neighbour.
- **Weights.** For every exit of a region and every entrance into it (each portal of a neighbour into the region), the
  farthest of the entrance's landings from the exit, by the exit's flow. Static: rebuilt with the region by `Refresh`.
- **A field** (`Rebuild`) integrates the exact flow over the 3 × 3 tiles around the goal's tile (every link of the
  class inside that window), then runs a Dijkstra over the portals: an entrance into the window starts at its farthest
  landing's local cost, and an exit's value F carries to the entrances of its region by the weights.
- **A node** takes the least of its local cost in the window and, over its region's exits, the exit's flow distance plus
  F; a node on a tile's edge also looks one step across the edge onto the neighbour's value. `Next` steps toward the
  least (ties to the local flow, then exits in order, then slots in order); `RouteCost` is that least value, in link
  cost units (10 a cell, 14 a diagonal, plus climbs).
- **Always arrives.** A portal's F is at least the value of every node it lands on, so a node's value falls by at least
  the link cost on every step: no descent loops, and `RouteCost` bounds the cost of the descent from the node (checked
  on every route below).
- **Pages.** A field keeps per region a page of each node's step (a byte), filled on the first `Next` there and
  published lock-free; a page is a pure function of the field, so jobs racing to fill one agree (checked: 12 threads
  against one). The pages live in a slab of one 144-byte block per tile, each region's page at its place in its tile
  (X12), marked filled per region by the build's stamp: no pool, 0 B.
  `RouteCost` is computed per call (0.3-1.4 µs); `LegNode` and the other any-angle queries test for a route by the
  node's component instead.

Measured (`DescentNearOptimal`: 24 random 96 × 96 rasters, scattered cells, clumps, long walls with gaps and a mix at
4/10/18 % density, the four classes of 100 cm cells (50/150/212/250 cm), 3 goals per class, 400 random starts per goal;
the descent's cost against an exact grid Dijkstra over the class's links):

| | mean | p95 | p99 | max | longer than exact |
|---|---|---|---|---|---|
| legacy costs | 1.057 | 1.187 | 1.350 | 3.43 | 74.6 % |
| X11 | 1.003 | 1.017 | 1.031 | 1.08 | 22.5 % |

The test holds the mean within 2 % and the worst within 25 %. Runs of 6 cells give a mean of 1.006 and a worst of 1.21;
no runs (one portal per neighbour) a worst of 1.32; without the exact window around the goal, short routes across a tile
edge next to the goal reach 1.32.

Cost (shared 12-thread PC under load, so ranges; `FieldBuildAndQueryCost`, the same runs without X11 in brackets):
- `Rebuild` of a router's 4 classes: 256² 2-5.5 ms (0.4-1.1), 512² 10-15 ms (3-6.5). Most of it is the portal
  Dijkstra (on 256² about 5,000 portals and 56,000 relaxations a class); X10 should budget builds by this. A goal that
  moves to another span of its region now costs a whole build too (legacy grids only reintegrate the region).
- `Next` 15-30 ns once its page is filled (8-25 ns); filling a page costs a few µs.
- `FromRaster` and `Refresh` take 1.1-1.3× as long (more portal flows to integrate, now over a per-region neighbour
  table on a bucket ring).
- Memory: per portal its flow (2 × 144 ints) and weights; per field its F per portal (and per thread a list link per
  portal), a byte per region, and the page slab (144 B a tile).

## Any-angle legs (`LayeredAnyAngle.cs`)

A raster grid's flow field descends cell by cell. These queries pull that descent taut into straight legs, so bodies walk
straight lines between the bends of the route, and give each body the leg it can actually walk. Integer, raster grids
only, targets from the integer `Rebuild`.

| Query | Answer |
|---|---|
| `Anchor(node, profile)` | the end of the node's straight leg: the goal span, or the node where the route bends round an obstruction; -1 without a route |
| `TryAnchor(node, profile, out anchor)` | the same from the cache alone, false when not filled yet; fills nothing |
| `Remaining(node, profile)` | the taut route's length from the node's centre (ground plane, units) |
| `Bend(node, profile)` | where a leg ending at the node bends: its centre, or the target for the goal span (when the target lies in its column) |
| `RemainingFrom(from, node, profile)` | the straight distance from a point to the end of its node's leg plus the route beyond |
| `LegNode(from, profile)` | the node a point routes from: its own span, or the nearest routed span within two cells (a body just off the class's ground) |
| `Leg(from, profile, bodyRadius, reach, keep, out end, beside)` | the point a body walks toward this tick, and a key to pass back as `keep` |
| `FarthestLegEnd(from, node, profile, bodyRadius, lookahead, out end)` | the farthest of the next leg ends a body reaches in a clear sweep (vehicles, lone movers) |
| `SetLegRadius(profile, radius)`, `LegRadius(profile)` | the radius anchors are drawn at; default the class's band radius (`ProfileRadius`) |

- **Anchors.** A node takes its successor's anchor when the capsule from its centre to that anchor's bend sweeps clear
  at the leg radius. Otherwise it takes the farthest node it sees on its successor's descent toward that anchor; the scan
  gives up after `AnchorPatience` (4) hidden nodes in a row, and the successor is the least it takes. `Remaining` adds the
  integer square root distance to the bend. An anchor is a pure function of the field, the raster's version, the leg
  radius and the node, so the order queries fill the cache in never changes an answer (checked against shuffled and
  reversed orders).
- **Cache.** One fixed array of packed `long` (anchor, route length) per class, an entry per node of the grid, and a
  fill mark per region of the class's atlas (X13, see "Capacity"). A class's cache starts again after a rebuild that
  moved its goal, a gate or grid change, a raster stamp (`Version`) or a new leg radius: a new fill stamp, and a region's
  old entries are cleared when it takes its first entry under it. Filling a node fills its whole descent, a segment
  of at most 2,048 nodes at a time from the far end (`LongDescentsFillInSegments`: a 5,368-node serpentine descent
  filled at once equals one filled from the goal outward).
- **The start rule.** `Leg` takes a candidate only when the whole capsule from the body to it sweeps clear at the body's
  radius. A piece of a clear capsule is clear, so walking toward the target keeps it valid: the body never gets a
  target, steps, and loses it again. Candidates, in order:
  1. with a `beside` offset (the body's offset from its group's centre), the lane leg: the leg of that centre moved by
     the offset, so a group walks parallel and turns together;
  2. the own leg's bend, or when that bend lies within `reach` the end of the next leg;
  3. the farthest node down the descent within `reach`;
  4. the node's own centre, unswept when even that is not clear.

  The target of `keep` (last tick's key) stays while it sweeps clear, lies more than a quarter cell away and its route is
  at most `LegKeepSlack` (default half a cell) longer than the best candidate's. A body whose disc already overlaps
  blocked ground (pressed against a wall, a unit off by rounding) sweeps at the largest radius its start is clear at.
  The key is node · 2, plus 1 for a lane leg; -1 means no route.
- **Why.** The old rule tested only a short reach of the leg with a sampled test and stepped back toward the node's
  centre when that failed. Near a corner the reach window slid onto the corner as the body walked, the step back cleared
  it, and the target flipped between the bend and the centre with a 70-90° pivot each time. The fixture
  `StartRuleNeverReverses` walks bodies tangent to a footprint's corners 8 units a tick: the old rule returns to the
  previous target 758 times over 364 starts (up to 11 in one approach); the start rule never does, and every body
  arrives.
- **Threads.** Queries fill the router's cache: one job at a time per router, any number of routers in parallel (equal
  results on 1 and 12 threads, checked). `TryAnchor` only reads, and is safe from other jobs while the owner fills (the
  cache's generation rises before every restart or new array and a region's mark is published after its old entries
  are cleared, so a reader never takes an entry cleared or rewritten under it). Its answer
  depends on what the owner has filled, so a lockstep simulation reads another router's anchors after the owner's fill,
  or uses them only where they cannot change results.
- **Allocation.** None from any query: the arrays are made with the class's field (see "Capacity").
- **Measured** (`AnyAngleTests`, shared 12-thread PC):
  - Taut routes on random 40 × 40 rasters, classes of 50 and 150: every leg sweeps clear. Against a visibility-graph
    optimum (points on every convex corner's arc and the exact grid path's turns, exact sweeps), mean 1.011, worst 1.17,
    on the routes whose field descent is as short as the exact grid path, and 1.011 over all routes (1.040 before X11,
    when the field's descent sometimes took a longer way round).
  - `RemainingFrom` falls by the distance walked (±1) on 98% of ticks and by the whole walk within 0.01%; where a body
    walking past a corner crosses a node whose centre does not see its bend, it rises a little and falls back.
  - 256² raster: filling the anchors of a route across the map about 110 µs; `Leg` about 2-4 µs a body (one or two
    whole-leg sweeps, often tens of metres), `RemainingFrom` about 0.5 µs once filled.


## Refreshing a raster grid (`Refresh`)

```csharp
raster.Stamp(owner, cx0, cz0, w, h, mask);   // any blocker shape; Unstamp takes it back exactly
int rebuilt = grid.Refresh(jobs);            // one ordered system, no queries or jobs on the grid meanwhile
// grid.Version rose; every router is Stale and answers no route until its next Rebuild
```

- **What it does.** Reads the raster's dirty rectangle since the last refresh, recomputes the spans' classes in it
  grown by the largest class radius plus two cells, and the link masks one cell further. Then, per body class (classes
  on `jobs` when given), it rebuilds the 12 × 12 tiles whose spans or links of that class changed: regions, exits,
  transit costs, reverses and entrances. Exits of the regions beside them are rescanned; their portals into unchanged
  tiles are kept as they were. Returns the (tile, class) pairs rebuilt, 0 when nothing changed.
- **Exact.** Region ids are canonical: tile-major (tiles in row-major order), then by each region's lowest node. When a
  tile's region count changes, a remap pass moves the later regions (portals name regions by object, so only the
  sectors and the region of each node move). `FromRaster` builds through the same procedure with every tile changed,
  so a refreshed grid equals a fresh `FromRaster` of the same raster bit for bit: spans, links, regions, portals, labels
  and approachability (checked over 600 random stamp/unstamp steps, bursts of several stamps, and a grid that
  refreshes only every 23 steps), and therefore every `Next` and `RouteCost`. The result does not depend on the thread
  count, and nor do routes on the ids portals happen to get from the pool.
- **Routers.** A field built before the refresh answers no route (`Next` -1, `RouteCost` int.MaxValue) until a rebuild
  that includes its class; `LayeredNavigation.Stale` says whether any is out of date. The next `Rebuild` snaps goals
  again and rebuilds every requested field even when its goal span is the same. Any-angle caches start again
  (they also key on `Grid.Version`), so legs and anchors after the rebuild equal those on a fresh grid (checked).
- **Allocation.** Sectors and portals come from per-class pools, and every other array is sized to the class's
  capacity: 0 B while each class stays within it, on one thread and on jobs. Past it the tables grow (allocating,
  still exact). `Reserve` sets the capacity up to proven bounds; see "Capacity" below.
- **Portal costs** (X11) are part of the rebuilt tiles: runs, landings and the weights of the rebuilt regions and
  the regions beside them. Portal ids stay with pooled portals.
- **Cost** (`RefreshCost`, 512 × 512 raster of 1 m cells, 8 % blocked in clumps, 4 classes 50/150/212/250 cm, an
  8 × 8 m blocker placed and removed at 64 places, shared 12-thread PC under load): `Stamp` about 0.1 ms; `Refresh`
  median 3.2-3.5 ms on one thread, 1.0-1.3 ms on 12 threads (without X11, in the same runs: 2.5-2.9 and 0.95-1.05 ms).
  Most of it is the portal integrations of the rebuilt regions and their neighbours. The old full rebuild took
  118-1,707 ms.

## Capacity: a refresh that never allocates (X12)

```csharp
var grid = LayeredNavigationGrid.FromRaster(raster, heights, radii, perMetre, jobs);
grid.ReserveWorstCase();                          // or per class: grid.Reserve(p, regions, portals)
var c = grid.Capacity(p);                         // Regions, Portals, RegionCapacity, PortalCapacity, MaxRegions, MaxPortals
```

Before X12 the per-class pools only grew to the most a refresh had needed, so a long game kept finding new high-water
marks (a game's alloc gate saw 15 of 400 random placements allocate, 160 B to 2.1 MB, up to placement 390).

- **Proven bounds** (per class, `MaxRegions`, `MaxPortals`):
  - Regions: two 4-adjacent spans of a class always share a region (their straight link carries the class), so a
    tile holds at most one region per domino of a domino tiling: `ceil(w / 2) · h` for a w × h tile, 72 for 12 × 12
    (a checkerboard reaches it).
  - Portals: along a tile edge, the straight crossings of one run (4 cells) whose both sides hold the class form at
    most 2 groups of neighbouring cells, and a group is one (region, neighbour) pair. A diagonal crossing has its
    straight neighbour as a side cell, in the same neighbour region, so it adds a portal only at a tile corner. So at
    most `4 · 3 · 2 + 4` = 28 portals leave a tile and 28 enter it (`TilePortals`; a hill-climbing search over
    random rasters reaches exactly 28 and never more). Partial tiles at the grid's edge count fewer.
  - On a 256² grid of 1 m cells that is 32,768 regions and 12,516 portals per class; on 512², 131,072 and 50,064
    (built from the test map below: about 500-2,400 regions and 4,800-27,500 portals per class).
- **Layout.** A region's nodes, exits, exit ids and entrances now live in per-class arrays with a fixed block per tile
  (144 node slots, 28 exit and 28 entrance slots), so a sector is a small object and those arrays never grow. Every
  other per-region array (labels, the remap's spare arrays, the label update's scratch) is sized to the region
  capacity, the weight table to the portal capacity with a stride for 28 entrances. A field's F array, its per-region
  fill marks and its page slab (144 B a tile) are sized from the atlas when the field is made. The portal Dijkstra
  keeps each pending portal once in its bucket (a list link per portal id instead of one entry per relaxation) and
  takes the seeds as the sweep reaches them, so its ring only has to exceed the heaviest weight, which is bounded by
  144 times the grid's dearest link (costs never change after `FromRaster`).
- **`Reserve(profile, regions, portals)`** fills a class's pools up to those totals (clamped to the bounds; less than
  the class holds changes nothing) and widens its weights to 28 entrances. `ReserveWorstCase()` reserves every class to
  its bounds: afterwards no sequence of stamps and refreshes allocates, nor do the routers' field builds (`Rebuild`,
  `LayeredRouteBatch`), `Next` or, since X13, the any-angle queries.
  Without a reserve nothing changes from before: the tables grow as needed. Load-time:
  call it after `FromRaster`, before the routers' first builds (a field made earlier grows once at its next build).
  Past the reserved capacity the tables grow again, allocating, and stay exact; `Capacity(p)` shows how close a class is.
- **Per-thread scratch.** Each worker's build scratch is sized on its first build for the grid: one link per portal
  id, and a weight ring of the smallest power of two above 144 times the dearest link (1 m cells: 2,048 entries on
  flat ground, 65,536 with 10 m cliffs; capped at 2^20). Warm every worker once (the test runs 80 rounds).
- **Memory** (`FromRaster` of the `RefreshCost` raster, 1 m cells, 8 % blocked in clumps, 4 classes 50/150/212/250 cm;
  managed heap after a full collection):

  | | 256² | 512² |
  |---|---|---|
  | `FromRaster` before X12 | 48.9 MB | 198.6 MB |
  | `FromRaster` now, no reserve | 48.6 MB | 197.2 MB |
  | + `Reserve(p, 2 × regions + 1,024, 1.5 × portals)` per class | +20 MB | +75 MB |
  | + `Reserve(p, int.MaxValue, portals as built)` (regions to the bound) | +28 MB | +108 MB |
  | + `ReserveWorstCase()` | +67 MB (115 MB in all) | +263 MB (460 MB in all) |
  | the worst case with the old layout (estimated: 144-node and 3 × 32-slot arrays per sector) | about 0.25 GB more | about 1 GB more |
  | a router of 4 classes after a build (before X12: after a build / with every page filled) | 0.54 MB (0.28 / 0.62) | 1.53 MB (0.83 / 2.12) |
  | the same router on a worst-case reserved grid | 0.67 MB | 2.49 MB |

  A region at its bound costs about 210 B (the sector, its slots in the label and remap arrays); a portal about 1.4 KB
  (its flow of 2 × 144 ints and its weights). Most of a worst-case reserve is portals.
- **Choosing.** `ReserveWorstCase` is the guarantee. A game that knows its maps can reserve less: for example regions to
  the bound (cheap per region, and the one that checkerboard-like stamps exhaust) and portals at a margin over what its
  heaviest play-test reached, watching `Capacity` in development builds.
- **Cost.** Unchanged within the noise of a shared 12-thread PC: `Refresh` of an 8 × 8 m blocker on 512² median
  2.0-3.6 ms on one thread and 0.8-1.2 ms on 12 (the same runs before X12: 2.1-3.1 and 0.85-1.2 ms), with or without a
  reserve; `Rebuild` of 4 classes on 512² on one thread, median of 240: 9.4, 10.2 and 18.0 ms in three runs against
  17.3, 10.4 and 11.2 ms before, alternating (the load swings more than the change). A reserved grid's builds sweep
  F over every portal id (`MaxPortals`), a few µs more per field.
- **Checked** (`ReservedGridAllocatesNothing`): a 125 × 100 grid (partial tiles) with rolling heights and an 8 m
  plateau (links over 256, so the heap paths and a wide weight ring run), classes 0/75/150/250 cm, reserved to the
  worst case, 4 routers. 600 steps of blocks, structures (walled yards, gates), clusters, edge and corner stamps,
  checkerboards (local and the whole raster), "portal storms" (singleton cells along tile edges facing open regions)
  and stripes, with removals; each step refreshes, rebuilds every router (alternately with `Rebuild` on this thread
  and a `LayeredRouteBatch` on jobs) and queries `Next`, `Routes` and `RouteCost`. 0 B on this thread
  (`GC.GetAllocatedBytesForCurrentThread`) and on jobs (`GC.GetTotalAllocatedBytes(true)`); bare-cell regions reach
  75 % of their bound and portals 55 %; the grid equals a fresh `FromRaster` (tables and routes) at four points.
- **Any-angle caches (X13).** Before X13 a router's anchor cache took a 145-`long` page from a pool for every region its
  queries touched, at query time, and sized its page table to the region capacity on first use. Now each class's cache
  is one `long` per node of the grid, one byte per region of the atlas's capacity (the fill marks) and, per router, a
  descent chain of 2,048 ints, made when the class's field is made (`Rebuild`, `PrepareBuild`; checked again there on
  every build, so a later `Reserve` grows them once at the next build, not at a query). `Anchor`, `TryAnchor`,
  `Remaining`, `RemainingFrom`, `Leg` and `FarthestLegEnd` allocate nothing whatever they touch, after any number of
  refreshes and rebuilds; past the reserved region capacity the marks grow with the atlas. A router of 4 classes,
  managed heap after a full collection (`RefreshCost`-style rasters, 1 m cells, 8 % in clumps, 50/150/212/250 cm, goal
  in the middle):

  | | 256² | 512² |
  |---|---|---|
  | before X13: after a build / with every anchor filled | 0.56 / 3.08 MB | 1.55 / 11.5 MB |
  | the same on a worst-case reserved grid | 0.69 / 4.74 MB | 2.51 / 18.4 MB |
  | X13, after a build (unchanged when every anchor is filled) | 2.57 MB | 9.56 MB |
  | X13 on a worst-case reserved grid | 2.80 MB | 11.0 MB |

  That is 8 B a node per class built (0.5 MB a class on 256², 2 MB on 512²), less than the old pages once routes
  cover the map. `ReservedGridAllocatesNothing` also runs, in every step, 40 bodies per router asking for `Leg` (with
  lane offsets and last step's key), `LegNode`, `RemainingFrom`, `FarthestLegEnd`, `Anchor`, `Remaining` and
  `TryAnchor` into another router's cache, on this thread or one job per router at once, with leg radii changed now and
  then: 0 B. A router made after the warm-up answers `Anchor`, `Remaining`, `Leg` and `RemainingFrom` for every node of
  every class right after its first `Rebuild` with 0 B (before X13: 3.9 MB).

## Connectivity labels (X8)

| Query (`LayeredNavigationGrid`, raster grids) | Answer |
|---|---|
| `Component(node, profile)` | the node's component for the class, -1 where the class does not stand |
| `Connected(a, b, profile)` | whether a and b are in one component: each routes to the other |
| `MainComponent(profile)`, `ComponentCount(profile)` | the heaviest component (most nodes, ties to the lowest label); how many |
| `NearestConnected(target, profile, component, maxCells, out at)` | the node of the component whose centre lies nearest the target (ground plane), searched in square rings out to `maxCells` rings; ties to the smallest `long` squared distance, then row-major; -1 for none. The fallback goal for a target with no route |

- Every raster link is two-way, so the components of the region graph are its strongly connected components.
- Labels count from 0 in order of each component's first region. A `Refresh` may renumber them, so keep a node, not a
  label, across refreshes.
- A refresh updates them without flooding the whole graph. Old components and the new regions are united over the
  new regions' exits. A component that lost regions is checked for a split: every piece keeps a region beside the
  change with an exit into it, and those must still join through the new and neighbouring regions. When that check
  is inconclusive (a component joined only by a long way round) the class floods all its regions: about 3 % of class
  refreshes in `RefreshCost`.
- Checked against a plain flood over the node links (partition, numbering, main component, `Connected`), and
  `NearestConnected` against a brute force over the window. All 0 B, safe from any number of threads.

## Approachability without allocation (X4)

- `LayeredNavigationGrid.Approachable(node, profile)` (and the router's `Approachable`, which now forwards to it): a span
  walkable from the level's main mass.
  - Raster grids: the span's region is in the main component; kept by `Refresh`.
  - Other grids: the same Tarjan algorithm as before, built once per class on first use or at `Prepare`, then shared by
    every router (it was built per router).
- Equal to the legacy algorithm on random rasters, except where two heaviest components weigh the same: the legacy rule
  takes the one whose lowest node comes first, raster grids the one whose first region comes first (tile-major).
- 0 B and lock-free once built.

## Escaping blocked ground (X9)

```csharp
int node = grid.Escape(p, radius, profile, component, maxCells, ignoredOwner, out NavPoint standAt, out NavPoint step);
```

For a body whose disc overlaps blocked ground (a blocker stamped on top of it, a push into a wall), the nearest place it
can stand. Raster grids only; integer, exact, 0 B, safe from any number of jobs while nobody stamps or refreshes.

- **A cell qualifies** when the disc of `radius` at its centre touches no blocked cell (the exact `ClearSweep` test,
  with the cells whose single owner is `ignoredOwner` left out: the body's own footprint; 0 leaves out none), and, for
  `profile` 0 or more, the class stands on it (occupancy at the last `Refresh`) and, for `component` 0 or more, it lies
  in that component (`MainComponent(profile)` for the main mass; -1 any).
- **The answer** is the qualifying centre nearest to p on the ground plane, searched in square rings out to `maxCells`;
  ties to the smallest `long` squared distance, then the lower node (row-major). -1 when none qualifies within the
  rings. When the disc at p is already clear and p's own cell qualifies, the answer is p itself (no escape needed).
- **`step`**: the farthest point toward `standAt` the body sweeps to from p at its radius (`SweepLimit`, the same owner
  left out). `step == standAt`: walk there (a body leaving its own footprint). `step == p`: its disc already overlaps
  another's blocked cells, so no walk leaves; place or push it to `standAt`.
- **Not a BFS** (the design's sketch): a body caught inside another owner's blocker has no clear path out, so a search
  over passable cells finds nothing; the straight nearest place plus `step` covers both cases, and needs no scratch.
- Checked against a brute force over the whole window (8,400 queries on random rasters with overlapping footprints of
  six owners, all classes and none, random radii 0-320, components, ring limits, points inside footprints, on cell
  corners and centres (ties), at and past the raster's edges, and a grid one stamp behind its raster); a body walks out
  of its own footprint but not another's; equal on one thread and on jobs; about 0.3 µs a query beside a 5 × 5 footprint.

## Budgeted, job-parallel field builds (X10)

```csharp
var batch = new LayeredRouteBatch(capacity);
batch.Request(router, target, profileMask, priority, key);  // any system, any time (one thread)
int built = batch.Run(jobs, maxBuilds, maxCost);           // once a tick, in one ordered system
// or: var h = batch.Start(jobs, maxBuilds, maxCost); ...other work...; batch.Complete();
```

A field build is the expensive part of routing since X11 (a per-field portal Dijkstra; see the costs above), and a goal
that moves within its region now costs a whole build. The batch spreads builds over ticks and over threads.

- **Requests.** `Request` asks for `router.Rebuild(target, profileMask)` at a later tick. A router waits in one batch at a
  time; asking again takes the new target, priority and key and adds the classes. Until it is taken the router keeps
  answering from its old fields (`Target` included). `Cancel` withdraws a request. Keys break ties: keep them unique
  (an entity or squad id).
- **Order.** Stale routers first (`LayeredNavigation.Stale`: the grid refreshed since a field of theirs was built), then
  the lower priority, then the lower key, then the earlier request. After a `Refresh`, request every stale router again
  (decision 5).
- **Budget.** `maxBuilds` field builds and `maxCost` cost units a tick; a field costs `router.BuildCost(profile)`, the
  regions of its class (equal on a refreshed and a fresh grid, so a joiner chooses alike). Requests are taken in order
  while they fit; the first that does not ends the tick, so nothing overtakes a waiting request. The first request that
  needs a build is always taken, whatever its size (a router of 4 classes under a budget of 2 still makes progress);
  `maxBuilds` 0 takes nothing. A request whose goals did not move (same snapped goal, grid unchanged) is taken free.
  Never wall-clock time: every machine takes the same requests on the same tick.
- **Threads.** Goals are snapped and the requests chosen on the calling thread; then every field of the tick is its own
  job on the `JobScheduler` (null builds inline). A field is a pure function of the grid and its goal and build scratch
  is per thread, so routes and the requests taken per tick are the same on any thread count (checked: no jobs, 1 and 12
  threads give the same keys per tick and the same `Next` on every node, across two refreshes). Between `Start` and
  `Complete` the routers being built answer nothing and the grid must not refresh; other routers may be queried.
  `TakenCount` / `TakenKey(i)` / `Taken(i)`, `BuiltCount`, `BuiltCost` describe the last tick.
- **Same as `Rebuild`.** The integer `Rebuild` now runs the same two halves (snap and choose, then build), so a batch's
  fields, `Target` and any-angle caches equal a plain `Rebuild`'s (checked).
- **No double buffering** (the design's `BeginRebuild` / `BuildPending` / `Publish`): a build reads the atlas that
  `Refresh` changes in place, so builds cannot run across a refresh anyway, and `Start`/`Complete` within a tick lets
  other work overlap. A tick-spanning build (start at T, take at T+K) would need the atlas frozen as well.
- **Allocation.** None once warm: the batch's arrays only grow (to the most requests waiting), a field's arrays are
  sized to its class's capacity when the field is made, and each worker's build scratch is sized on its first build
  for the grid (a link per portal id, a weight ring sized from the grid's dearest link). With a reserved grid nothing
  allocates whatever is stamped (checked over 80 rounds with refreshes, and in `ReservedGridAllocatesNothing`).
- **Measured** (`BatchThroughput`, rasters of 1 m cells with 10 % clumps, 4 classes 50/150/212/250 cm, routers toward
  random targets, all in one tick; shared 12-thread PC under load, three runs):

  | | 1 thread | 12 threads |
  |---|---|---|
  | 256², 50 routers (200 fields) | 1.9-2.6 fields/ms (77-107 ms) | 20-30 fields/ms (7-10 ms) |
  | 512², 24 routers (96 fields) | 0.4-0.6 fields/ms (164-250 ms) | 6-9 fields/ms (11-16 ms) |

  200 routers (800 fields) on 256² in one tick on 12 threads: 47-74 ms. One field on one thread takes 0.4-0.5 ms on 256² and
  1.7-2.6 ms on 512², so a tick of as many fields as threads takes about one field's time; budget by that.

