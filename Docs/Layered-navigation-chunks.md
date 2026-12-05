# Streamed layered navigation

Routes over streets, roofs, storeys and sewers in a world that streams by cells. Everything is in
`Runtime/Navigation/` (namespace `CodexEngine.Navigation`): `LayeredNavChunk.cs` (data, save and load, patches, links),
`LayeredNavChunkBuilder.cs` (the bake), `ChunkedLayeredNav.cs` (the world and its search). Checks:
`Tests/CodexEngine.Tests` (`dotnet run -c Release`, a test name filter as the argument).

## Data

- A chunk (`LayeredNavChunk`) is one square cell of a lattice: `Columns`² columns of `Step` metres from the lattice
  `Origin` (a city cell of 192 m is 320 columns of 0.6 m). Chunk (x, z) covers columns `[x*Columns, (x+1)*Columns)`.
- A column holds its walkable spans, lowest first, at most 15: the floor in centimetres (`short`), `NavSpanFlags`
  (`Surface`, `Indoor`, `Sewer`, `Roof`, `Stairs`, `Crossing`, two spare bits) and per direction (the eight of
  `FlowDirections`) a `NavStep`: `Walk`, `Climb` (a vault up or down to `MantleHeight`) or `Drop` (one way, to
  `DropHeight`).
- Which span of the next column a step lands on is not stored. It follows from the heights (`NavSpanGrid.ResolveWalk`:
  the nearest within the vault height; `ResolveDrop`: the highest below), worked out when the chunk loads and, across a
  border, when the neighbour does (stitching). The bake uses the same rule, so the two always agree.
- `Links` are the chunk's baked `NavLink`s (ladders, manholes, summary links): kind, two world points on the floors of
  their spans, a cost in metres of walking (raised to at least the ends' horizontal distance), a game payload, `OneWay`.
- The coarse graph: one node per stretch of a border crossed on one layer (at most `MaxCrossing` columns) and per baked
  link end, with the walking cost between every pair of nodes of the chunk (a Dijkstra from each, at bake time).
- Files: `chunk.Save(path)` / `LayeredNavChunk.Load(path)`, gzip, magic `CLC1`. Heights are stored as differences
  from the span before, which compresses well.
- Streaming: `LayeredNavChunk.Load(path, into)` reads into a chunk no world holds any more (removed, kept in a pool),
  reusing its span and column arrays where they are large enough; the file is inflated into a buffer kept per thread.
  Searches forget the chunk they looked up last at the start of each query, so a removed chunk's storage can be reused
  between queries.

## Baking

1. Load the cell's collision into a `CollisionWorld` (and the ring of columns round it: a chunk bakes one column of each
   neighbour so its border steps match theirs), then `OptimizeBroadPhase()`.
2. `var builder = new LayeredNavChunkBuilder(world, settings)`; settings: `Columns`, `Step`, `Origin`, `Body`
   (height, radius, step), `Bottom`, `Top`, `WalkLayers`, `MantleHeight`, `DropHeight`, `DiagonalsNeedSides` (default true: a diagonal walk needs both straight legs round the corner walked too; false tests
   the diagonal's own sweep alone, so a passage under two columns wide at an angle to the lattice still joins), `Watertight` (closed colliders:
   a floor inside one is solid), `Flags` (a `NavColumnFlags` callback that sets each column's span flags from its
   centre; without it a span under the sky is `Surface` when lowest, else `Roof`, and one under a ceiling `Indoor`).
3. `builder.Build(x, z, links, workers)` with the chunk's baked links (both ends inside it) and a `RangeWorkers`. Each
   column, step and coarse source is one work item writing only its own result: the chunk is the same, byte for byte,
   on any number of threads.

The column and step tests are `LayeredNavigationBuilder`'s (`BakeSpans`, `Connect`, `DropMask`), shared with the fixed
grid. Walls higher than `MantleHeight` are not climbed: put a ladder link there.

## Runtime

```csharp
var nav = new ChunkedLayeredNav(settings) { MaxWindow = 400, MaxExpanded = 40000 };
nav.Add(LayeredNavChunk.Load(path));                // as a cell streams in; Remove(x, z) as it goes
int door = nav.AddLink(new NavLink(NavLinkKind.Door, outside, inside, 2, doorEntity));
nav.SetLinkEnabled(door, false);                    // locked
var patch = nav.RentPatch(width, length, corner);   // an opened building's rooms, pooled
patch.AddSpan(x, z, floor, NavSpanFlags.Indoor, openDirections);
int id = nav.AddPatch(patch);                       // RemovePatch(id) gives it back to the pool
PathStatus s = nav.FindPath(from, to, corners, links, out int count, NavLinkKinds.All);
```

- `FindPath` writes corners with their floor heights and, per corner, a `NavCornerLink`: the link to take from it to the
  next (`Link` id, `Kind`, `Payload`), a grid vault (`Jump`) or drop (`Drop`, both with `Link` -1), or `None`. Where the
  route starts by taking a link, the first corner is the start itself. `allowed` masks link kinds, vaults and drops.
- It is also an `IPathfinder` (corners only), so `GridPathfinder` callers switch by changing the service.
- A node budget: `FindPath(from, to, corners, links, out count, out expanded, allowed, budget)` stops after `budget`
  spans in all (0: none but the limits above) with a `Partial` route to the expanded span nearest the goal; `expanded`
  is the spans it took.
- A search spread over calls (a per-tick route queue): `var search = new ChunkedLayeredNav.RouteSearch();`
  `nav.BeginPath(search, from, to, allowed)`, then each tick `nav.ContinuePath(search, ref budget)` (expands at most
  `budget` spans, lowers it by what it took; true once the search is over), then `nav.EndPath(search, corners, links,
  out count)` for the result, the same corners and links as one `FindPath` call; `CancelPath(search)` drops a search
  half done. A search whose navigation changed between calls (`Revision`: a chunk, patch or link added, removed or
  switched) starts over by itself (counted in `StartedOver`). `Running`, `Over`, `Expanded` say where it
  is. One `RouteSearch` holds its scratch from the pool until it ends; it allocates nothing once warm.
- `LayeredNavChunk.Cut(toWorld, min, max)` takes the spans in a box (a frame and its local bounds) off the walk before the
  chunk is added: an opening the bake saw open that is shut in play (a door). Spans whose column centre, a little over
  the floor, lies in the box lose their steps, and the chunk's spans stepping onto them lose those steps (steps in from
  a neighbouring chunk stay: a dead end). The coarse graph stays as baked. Allocation-free; returns the spans cut.
- `LinkEnabled(id)`: whether a link is there and on (a route waiting on a building's summary link replans once it goes off).
- The search: A* over spans in a window round the start and the goal (`MaxWindow`, `Margin`) with a budget
  (`MaxExpanded`); past either the result is `Partial`, ending at the expanded span nearest the goal. A goal beyond the
  window, or not reached within it, is planned on the coarse graph first (`MaxCoarseExpanded`), then walked leg by leg
  with the fine search (`MaxRouteExpanded` in all). Runtime links and patches are taken by the fine search only; a
  route into a patch from afar plans to its anchor (the lattice end of its first link).
- Corners are string-pulled within a layer: a corner is skipped where a straight walk to a later one stays on `Walk`
  steps, `Clearance` metres to each side. Links, vaults and drops always keep their corners.
- Patches: `AddPatch` seals a patch (joins its spans: a walk within the body's step height, or within `StairRise`, 0.7 m
  by default, where either span is `NavSpanFlags.Stairs`, so a flight drawn as one rising span a column is walked);
  `SealPatch(patch)` does it ahead on any thread (an opening's job) for a patch not added yet, and a sealed patch takes
  no more spans. `RemovePatch(id, keep: true)` takes it out without pooling it (an interior that may go up again: add the
  same patch back), `ReturnPatch(patch)` pools it later. `PatchCount` (added), `PooledPatches`.
- `TryGetFloor(point)` gives the span under a point (the highest at most `SupportRise` above it) and its flags;
  `Walkable(a, b)` tests a straight walk.
- Queries run from any thread at once, borrow scratch from a pool and allocate nothing once warm (the test checks with
  `GC.GetAllocatedBytesForCurrentThread`). The result depends only on the loaded data and the query. Adding and
  removing chunks, patches and links locks and is for one thread; change them between query batches when results must
  be reproducible.
