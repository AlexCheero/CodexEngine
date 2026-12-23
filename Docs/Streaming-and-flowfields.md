# Level streaming, prepared shapes and chunked flowfields

Added for GTA-Like's open city; nothing in them is specific to it.

## WorldStreamer (`Runtime/Streaming/WorldStreamer.cs`, namespace `CodexEngine.Streaming`)

A world is cut into square cells of one or more detail levels (`StreamingLevel`: cell size, load radius, unload radius,
optional inner radius). A game supplies an `ICellSource<T>`: `Exists` (from a manifest), `Load` (on the streamer's worker
threads: file reads, decoding, mesh building, `PreparedShape`s; no device and no simulation), `Activate` (on the calling
thread: GPU uploads, adding bodies; returns a cost), `Deactivate` and `Discard` (a cell that loaded after it stopped being
wanted). Call `Update(focus, velocity)` or `Update(ReadOnlySpan<StreamingFocus>)` once a frame or tick: it queues missing
cells nearest first (counting from the focus and from where its velocity takes it in `Lookahead` seconds; finer levels
first at equal distance), activates finished cells within `ActivationBudget`, deactivates cells past their unload radius
and cancels loads no longer wanted. A focus with a `Reach` (`new StreamingFocus(p, v) { Reach = 200 }`) wants only that
much round it (each level's load radius cut to it, the unload radius in proportion): a secondary point of interest, such as
where a player looks through a scope. `Active` lists the active cells, `IsReady(position)` tells whether the finest cell under a
point is in (hold a body still until it is), `Preload` blocks for a loading screen, `Stats` counts what is loading.

Hierarchical levels of detail: with a coarse level whose cells are whole multiples (up to 8) of the next finer level's,
`ActiveChildren(coarseKey)` returns a bit per fine child that is active. Draw the coarse cell only for the clear bits and
the two levels never overlap, while the coarse content keeps covering a fine cell until it has loaded.

The terrain's part of `Load`: `TerrainFiles.Load(x, z, buffers)` reads a tile with its grids from a `TerrainBuffers`, and
`Terrain.Prepare(tile, buffers)` computes what `Terrain.Add` would otherwise on the calling thread; both on any thread. Give the grids
of a tile that was removed back with `buffers.Return(tile)`, once nothing reads it any more.

The editor streams a scene with the same class (`Editor/SceneLoading.cs` its cells, `TerrainLoading.cs` its ground, `FarView.cs` the
bake's far cells). `LooseScenery` (`Rendering/Frame`) is for such a tool: a service of the world with baked cells that are drawn without
a `SceneSet`, each piece hidden or shown as the tool says.

## Cells of a game's own

There is one streaming path, `WorldStreamer`, and two ways to fill it:

| | `SceneCells` ([Scenes-and-level-editor.md](Scenes-and-level-editor.md), sections 6 and 11) | an `ICellSource<T>` of the game's, from the parts below |
|---|---|---|
| Use it when | the scene is what the stock bake wrote | a cell needs the game's rules while it loads (collision with openings cut, walls left out, navigation, plans), or its own renderer |
| Comes and goes | inside the streamer's update, in the order cells finish | at a point of the tick the game picks, in the order of their keys |
| Collision | one shape for each mesh, shared by all places it stands | what the game puts into the cell's mesh |
| Ground | shared terrain tiles | a grid of heights in each cell |
| Far cells | each piece shows while no nearer cell is there (`HasNearer`) | blocks and children by `ActiveChildren` |

`SceneCells` was not made the base of the second kind. It has no step between "loaded" and "in the world", spawns prefabs, and its
shapes, tiles and draw items are shared by mesh or tile; hooks for all of that would leave little of it but the streamer, which
both have already. A game's own source can still read its cells from a baked scene (`SceneReader`).

The parts, each usable without the others:

| Part | What it does |
|---|---|
| `WorldStreamer.UpdateUntilReady(foci, waits)` | an update that waits (1 ms at a time) until all the foci want is in, so that a run does not depend on the workers' timing. A cell that fails to load makes every call wait to its end (60,000 waits, about a minute) |
| `AllReady(foci)`, `AllReady(position)` | whether that is so now, at every level. `IsReady(position)` asks only for the cell under a point |
| `Distance(key, position)` | what the radii are held against |
| `CellChanges<T>` (`Runtime/Streaming`) | the cells that came and went, noted from `Activate` and `Deactivate`, sorted by level, Z, X and acted on later |
| `CellStorage<T>` (`Runtime/Streaming`) | arrays of cells that went, for the next loads: at most so many wait, any thread takes and returns |
| `CellGround` (`Runtime/Streaming`) | the triangles of a cell's ground: blocks, one for each finer cell, the skirt, and a cell's own list with triangles left out (`Without`). `AddSolid` adds the ground to a collision mesh, running on under the neighbours so that nothing catches on the seam |
| `CellGroundMesh`, `CellGroundView` (`Rendering`) | a cell's points, worked out on a worker, uploaded once; drawing with the caller's effect pass, whole or some blocks |
| `CellBounds` (`Rendering`) | a cell's box and its finer cells' boxes, widened by what stands in them; `Shows` and `NextRun` say what of a coarse cell to draw |

```csharp
// the simulation's side: the source only notes; the tick opens and closes in the same order on every run
public int Activate(CellKey key, MyCell cell) { changes.Activate(key, cell); return 1; }
public void Deactivate(CellKey key, MyCell cell) => changes.Retire(key, cell);
// in a system, first in the tick:
if (blocking) streamer.UpdateUntilReady(foci); else streamer.Update(foci);
changes.Sort();
foreach (var (key, cell) in changes.Activated) Open(cell);      // bodies, navigation, entities
foreach (var (key, cell) in changes.Retired) Close(cell);       // and storage.Return(...)
changes.Clear();

// the client's side, on a worker, with ground = new CellGround(quads: 80, blocks: 4) made once:
var mesh = new CellGroundMesh(ground, corner, step, heights, weights, skirt: 4, drawSkirt: key.Level == 0);
var bounds = new CellBounds(corner, size, mesh.Lowest - 10, mesh.Highest + 70, across: key.Level == 0 ? 0 : 4);
// each frame, with view = new CellGroundView(gpu, ground):
if (key.Level == 0) view.Draw(mesh, pass);
else for (int at = 0; bounds.NextRun(streamer.ActiveChildren(key), frustum, ref at, out int first, out int count); ) view.DrawBlocks(mesh, first, count, pass);
```

Limits: `CellGround` has one number of quads for all levels and one diagonal, and four weights a point; finer patches, mixed
diagonals, brushes and level of detail inside a cell are `Terrain`'s and `TerrainRenderer`'s. A `CellChanges` that is not cleared holds on to its
cells. A cell that came and went between two `Clear`s is in both lists, so open first, then close. After the streamer's own `Dispose` close what is in
`Retired` and release what is in `Activated` and was never opened.
Tests: `CellStreamingTests`.

## PreparedShape (`Runtime/Physics/PreparedShape.cs`)

`PreparedShape.Mesh(positions, indices)` and `PreparedShape.Compound(parts)` build Jolt shapes on any thread (degenerate
triangles left out). `node.Add(prepared)` adds the static body on the simulation thread; dispose the prepared shape after.

## Chunked flowfields (`Runtime/Navigation/ChunkedFlowFields.cs`)

A* routes over the same grid (and over a navigation mesh, through one interface): [Pathfinding-and-utility-ai.md](Pathfinding-and-utility-ai.md).

`ChunkedFlowGrid` is a walk grid of `FlowChunk`s (a cost per cell, 0 blocked, and any number of baked direction fields as
one byte per cell) that come and go with the streamed world; lookups are lock-free. `Sample(field, position)` blends the
four nearest cells' directions. `FlowIntegrator.Integrate` is a multi-seed eight-neighbour Dijkstra (diagonals never cut a
blocked corner, an optional per-cell penalty) and `Directions` turns integrated costs into steps downhill or uphill.

`DynamicFlowField.StartFlee(danger, radius)` snapshots the loaded chunks and works on a background task. Pass one
integrates the walking cost from the danger (dearer near it) chunk by chunk, nearest the danger first, each chunk seeded
from its finished neighbours' borders, and publishes "away" directions per chunk as soon as each is done. Pass two takes,
in each of eight directions around the danger, the reachable cell farthest from it as a refuge, integrates toward the
nearest refuge and replaces the chunks' directions. `Sample`, `Ready`, `ChunksDone`, `FirstChunkMilliseconds` and
`TotalMilliseconds` report progress; on GTA-Like's downtown (17 chunks of 80 x 80 cells) the first chunk is published in
about 10 ms and all of them in about 140 ms.

For a simulation that replays or must run the same on any number of threads, use `DeterministicFlowField`
(`Runtime/Navigation/DeterministicFlowField.cs`) with the caller's rules as an `IFlowPlan`:
`Start(jobs, plan, center, range, stamp, spread)` snapshots the chunks within `range` metres of `center` and runs the plan's
passes (`Passes`, each chunk's place in a pass's order from `Order`, `Seed` filling a chunk's window with prices and
seeds, `Ascend`, `KeepEarlier`, `ChunkDone` per chunk and `PassDone` between passes). Each pass runs level by level on
the `JobScheduler` (chunks that do not border each other in parallel; the result does not depend on the thread count),
and nothing shows until `TryTake()` or `Take()` (waits) at a tick the caller picks. With `spread` and no helper thread
(no jobs, or one thread) `Advance(callsLeft)` computes it a share a tick instead of all at once. `Taken`, `Pending`,
`Center`, `Stamp`, `Range`, `Levels`, `ChunksTotal` describe it; `Sample` allocates nothing, and neither do a start, the
job and the steps once the pools have grown. The plan's `Seed` and `ChunkDone` run on workers, several at once: they
write only their chunk's slot. GTA-Like's flee field (`Game/Services/FleeField.cs`: `FleeField`, `FleePlan`) is the
example: the task-based mode's two passes as a plan. On its downtown: 6 chunks within 150 m, 8 levels, about 10-14 ms on
1 thread and 10 ms on 12, at most about 1 ms a tick spread over 30 ticks.
`FlowIntegrator.Integrate` has an overload taking a reusable `FlowQueue` (a monotone radix heap). `FlowQueue.Reserve(perBucket)` sizes its buckets up front; `DeterministicFlowField` reserves 1024 entries a bucket for each scratch it makes, so a field started later over busier chunks grows nothing in play.

### A field made again round what changed (`Runtime/Navigation/FlowRepair.cs`)

For a tool that keeps a whole map's fields and changes a few places of it. `FlowRepair(width, height, chunk)`: keep the costs, the directions and
`Borders(distance)` (the distances within two cells of the chunks' borders) of a field made whole, then

```csharp
var done = repair.Repair(costsBefore, seedBefore, costsNow, seedNow, ref borders, directions, workspace);   // done.Touched: the chunks to write again
```

It makes the changed chunks again with the distances just outside held fixed, looks whether the cells right outside still have the least they can, takes in
the chunks where they have not, and goes round until none is left. The result is `FlowIntegrator`'s over the whole map, to the last bit: every step costs
something, so there is only one set of distances in which each cell has the least its neighbours allow, and that is what it ends with. How far it
reaches has no fixed width (closing an island's one bridge reaches all of it); once it has done more than the map's worth of chunks it integrates the map whole. `FlowRepairTests`.

## RigidBody additions (`Runtime/Physics/Dynamics.cs`)

`AngularVelocity`, `PointVelocity(point)`, `AddAngularImpulse`, `Teleport(position, rotation, linear, angular)` and
`SetContinuous` (linear-cast motion quality), for raycast-wheel vehicles.
