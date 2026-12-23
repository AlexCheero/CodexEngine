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
