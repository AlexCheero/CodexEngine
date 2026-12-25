# ECS-first playbook for CodexEngine games

Rules and procedure for porting a game to an ECS-first design on `CodexECS` and `CodexNetworking`, and for writing
new ECS code in a game that already is one. Nothing here is specific to one game. Each game keeps its own plan in its
own repository (GTA-Like: `Design/EcsPort.md`); FpsDeathmatch and Griefborn are to be ported by the same rules.
Paths that do not start with a game's name are in this repository. Every engine type and call named here was read at
commit `13292ad` (2026-11-28); check a name still exists before relying on it at a later commit.

Contents: 1 what "done" means, 2 engine API in one table, 3 where state goes, 4 components, 5 systems,
6 `ref` / `in`, 7 cached reference types and allocations, 8 parallel work and determinism, 9 one entity acting on
another, 10 events, 11 networking, 12 presentation, 13 port procedure, 14 acceptance gates, 15 per-system review
checklist, 16 templates, 17 engine gaps.

## 1. What "ECS-first" means (definition of done)

A port is done when all of these hold:

1. Every piece of simulation state is a component in one `EcsWorld`, or read-only data behind `world.Service<T>()`.
   No simulation state in class fields, static fields, dictionaries keyed by id, or lists owned by a manager object.
2. Every component that is simulation state is an unmanaged struct marked `[SimulationState]`, so
   `EcsWorld.CaptureState` can snapshot it and `WorldHash` can hash it.
3. All behaviour that changes simulation state runs in `EcsSystem` / `EcsBatchSystem` classes ticked by one pipeline
   in a fixed order. No "manager.Step()" call chains, no behaviour methods on data types.
4. The simulation is driven only by an unmanaged input struct per player per tick, and one tick is one call of
   `ISimulationStep.Step` (through `IServerStep<TInput>` / `IPredictionStep<TInput>`).
5. Networking replicates components through `ReplicationRegistry` and `StateSyncServer` / `StateSyncClient`.
   No hand-written state messages.
6. Presentation reads components and never writes simulation state. The only way from presentation to simulation is
   the input struct (plus debug commands that run as simulation systems).
7. The acceptance gates of section 14 pass: no allocation per tick, the same world hash on 1 thread and on N threads,
   the same hash after rollback and replay, and a loopback network session.

## 2. Engine API in one table

| Need | Use | Where |
|---|---|---|
| World | `new EcsWorld()`; entities are `int` ids (slots); `Entity` is a versioned handle (`world.GetById(id)`, `world.IsEntityValid(entity)`) | `CodexECS/EcsWorld.cs`, `Entity.cs` |
| Create / delete | `world.Create()`, `world.Delete(id)`; in jobs `commands.Create(sortKey)`, `commands.Delete(id, sortKey)` | `EcsWorld.cs`, `Jobs/EntityCommandBuffer.cs` |
| Add / remove | `world.Add<T>(id, value)`, `Remove<T>(id)`, `TryAdd`, `TryRemove`, `GetOrAddComponent<T>(id)`, `RemoveAll<T>()`; in jobs `commands.Add / Set / Remove` | same |
| Read / write | `ref var c = ref world.Get<T>(id)`; faster in loops: a cached `ComponentsPool<T>` and `ref var c = ref pool[id]` | `Collections/ComponentsPool.cs` |
| Has | `world.Have<T>(id)`; `pool.Has(id)` | |
| Singleton | `ref var c = ref world.GetFirst<T>()`, `world.HasAny<T>()` | `EcsWorld.cs` |
| Filter | `world.Filter().With<A>().Without<B>().Build()` in the system's constructor; `foreach (int id in filter)` | `Structures/EcsFilter.cs` |
| Typed rows | `foreach (var row in filter.Rows<A, B>()) { ref var a = ref row.Item1; int id = row.Id; }` (up to 6 types, each a data include of the filter) | `Structures/FilterRows.cs` |
| Loop with a struct job | `filter.ForEach(pool, reader, ref job)`, `batch.ForEach(...)`; the job is a struct with `IForEach<...>` or `IForEachReadN<...>` (the last N types read only), 1 to 4 types; compiled anew and inlined for each job, about the speed of plain arrays (`Docs/CodeGeneration.md`) | `Structures/FilterForEach.cs` |
| Page loops | `foreach (var c in filter.Chunks())` or `batch.Chunks()`: `c.Base`, `c.Mask` (bit i = slot `Base + i` matches), `c.Full`; `pool.Page(c)` = the 64 components of the page as a `Span<T>`, slot i at index i in every pool. Write only slots whose bit is set (all of them on a full page). Kernels over a page: `ChunkMath.Within(points, center, radius)` -> 64 bits, the scalar test's bits (AVX2 or scalar); integer kernels for lockstep simulations with integer positions: `Within(xs, ys[, zs], c, rangeSquared)`, `WithinXY<T>` / `WithinXYZ<T>` (a struct page read in place at a field offset) and `Overlapping` / `OverlappingXY<T>` (disc overlap, (r_i + r)^2), exact in 64 bits for values within ±2^30 (`ChunkMath.CoordinateLimit`) | `Structures/FilterChunks.cs`, `Structures/ChunkMath.cs` |
| System | class deriving `EcsSystem`, constructor `(EcsWorld world)`, `Tick(EcsWorld world)`; attribute `[System(ESystemCategory.FixedUpdate)]` | `EcsSystem.cs`, `Pipeline/SystemCatalog.cs` |
| Batch system | `EcsBatchSystem`: `Entities`, `Begin`, `Run(EcsFilter.Batch batch, EntityCommandBuffer commands)`, `End`, `PagesPerBatch`, `JoinsGroup` | `EcsBatchSystem.cs` |
| Job system | `EcsJobSystem`: `Run(EntityCommandBuffer commands)`, one job on any thread; needs a declaration | `EcsJobSystem.cs` |
| Declared access | in the constructor: `Read<T>(world)` gives a `ComponentsReader<T>`, `Write<T>(world)` a `ComponentsPool<T>`, `ReadService<T>(world)` / `WriteService<T>(world)` the service, each declaring it at once; `Declare().Read<T>().Write<T>().ReadResource<T>().WriteResource<T>().Detached().Nothing()` (8.1) | `EcsSystem.cs`, `Jobs/JobDependencies.cs`, `Collections/ComponentsReader.cs` |
| Parallel job | `filter.ScheduleParallel(body, pagesPerBatch, dependsOn)`; `Dependency`, `CompleteDependency()` | `Jobs/FilterJobs.cs`, `EcsSystem.cs` |
| What a pipeline does | `pipeline.Describe(Console.Out)`, `pipeline.Profile`, `ExportProfile(path)`; `SyncPointSystem` in the list; `Sequential`, `InlineBelow`; tests: `-c Checked`, `ShuffleSeed`, `JobScheduler.FuzzSeed` (8.2) | `EcsPipeline.*.cs`, `Pipeline/PipelineStages.cs` |
| Scheduler | `world.Jobs = new RangeWorkers(n).Scheduler`; `JobScheduler.ScheduleRange / Run / Schedule`; `JobScheduler.CurrentThreadIndex` | `Jobs/JobScheduler.cs`, `Runtime/Jobs/RangeWorkers.cs` |
| Structural changes from jobs | `world.CreateCommandBuffer()` each tick; played back at the next sync point ordered by sort key; `world.ReserveCommands<T>()` once at setup for a T that batches add or set (no allocation at the first such command on a thread) | `Jobs/EntityCommandBuffer.cs`, `EcsWorld.Jobs.cs` |
| Pipeline | `PipelineAsset.Load(path)` or built in code with `asset.Add<TSystem>(category)`; `new PipelineHost(world, asset)`, `host.Start()`, `host.Tick(category)`; `asset.Where(type => ...)` for a subset; named groups of systems, to any depth: `asset.Group(category, "Frame").Add<TSystem>()`, `host.Switch(category, "Frame", on)`, `host.Tick(category, host.Node(category, "Frame"))` | `Pipeline/PipelineAsset.cs`, `EcsPipeline.cs` |
| Freeing a handle a component holds | a static `Cleanup(ref T)` method on the component struct: the ECS calls it when the component is removed, its entity deleted, or a restore drops the slot | `ComponentMeta.cs` |
| Services | `world.SetService<T>(obj)`, `world.Service<T>()`, `world.TryService<T>(out s)` | `EcsWorld.Jobs.cs` |
| Snapshot / rollback | `SimulationRegistry` (`RegisterFromAttributes`, `Seal`), `SimulationLoop` (`Start`, `Advance`, `Rollback`, `TryHash`), `WorldHash` | `CodexNetworking/History/` |
| Replication | `[Replicated(ReplicationFlags.X)]`, `ReplicationRegistry.Register<T>()`, `Seal(simulation)`; field attributes `[Quantize]`, `[NetBits]`, `[NetRange]`, `[NetEntity]`; serializers from `Tools/NetSerializerGen` (`codex-netgen`) or the default `BlitSerializer<T>` | `CodexNetworking/Serialization/`, `Sync/StateSync/ReplicationRegistry.cs` |
| Server / client | `StateSyncServer<TInput>` + `IServerStep<TInput>`; `StateSyncClient<TInput>` + `IPredictionStep<TInput>`; `StateSyncConfig`; `TickClock` | `Sync/StateSync/`, `History/TickClock.cs` |
| Identity on the wire | `NetworkId`, `NetworkOwner` components; `GhostTable` (server), `GhostMap` (client) | `Sync/StateSync/NetworkId.cs`, `GhostTable.cs` |
| Relevance and priority | `GridRelevance<TPosition>`, `RadiusRelevance<TPosition>`, `ExplicitRelevance`, `PriorityAccumulator` / `IPriorityWeight` | `Sync/StateSync/` |
| Remote entities on screen | `Interpolated<T>` written by `client.UpdateInterpolation(renderTick)`; `NetInterpolator<T>` binds the blend | `Sync/StateSync/Interpolation.cs` |
| Corrections on screen | `CorrectionOffset<T>` component, `CorrectionSmoother<T>`, `IOffsetMath<T>` | `Sync/StateSync/CorrectionSmoothing.cs` |
| Hit tests against the past | `ViewLag.Encode / Decode`, `LagCompensator` | `Sync/StateSync/LagCompensation.cs` |
| Random numbers in state | `FixRandom` (xorshift64*, unmanaged) | `CodexNetworking/FixedPoint/FixRandom.cs` |
| Tests without sockets | `SimulatedNetwork`, `NetworkConditions` | `CodexNetworking/Transport/Simulator/` |
| Physics | `CollisionWorld` service, `PhysicsStepRequest`, `PhysicsStepSystem`, `BodySampleSystem`, `BodySample` | `Runtime/Physics/` |
| Streaming | `WorldStreamer<T>`, `ICellSource<T>` | `Runtime/Streaming/` |
| Navigation | Layered grids and flow fields (`LayeredNavigationGrid`, `LayeredNavigation`: `Rebuild`, `Next`, `RouteCost`); lockstep-safe raster grids: `NavigationRaster` (blocked cells, owner stamps, exact `ClearSweep` / `DiscClear`, `Clearance`), `LayeredNavigationGrid.FromRaster` with `ClearanceClasses.Collapse`, the integer API on `NavPoint` (`Resolve`, `ClearWalkSegment`, `Seek`, `SnapGoal`, `Rebuild`), and any-angle legs over a raster grid's field (`Anchor`, `Remaining`, `Leg`, `RemainingFrom`, `FarthestLegEnd`) | `Runtime/Navigation/`, `Docs/Raster-navigation.md` |
| Sound | `SoundBudget`, `OneShotBank` (one-shots); `LoopBudget`, `LoopBank` (looped voices, virtualized) | `Audio/` |
| Local lights | `LocalLight`, `LightFlash`, `world.Spawn(light)`, `LightFlashSystem` | `Runtime/Lighting/` |
| The sun as an entity | `SunLight` | `Runtime/Lighting/` |
| Cameras | `Camera`, `ActiveCamera`, `CameraSystem`; read `CameraView` on the `MainCamera` entity | `Runtime/Cameras/` |
| A scene's source files, for tools and bakes | `SceneSource`, `SceneGrid`, `SceneLayer`, `GroundSnap`; `FromScene` on what a scene spawned | `Runtime/Scenes/` |
| The frame itself | `StockFrame.Default()`, a pipeline of `FramePass` systems; `StockFrame.Apply`, `Check` | `Rendering/Frame/` |
| What a frame draws | `FrameContext` service, `MeshGatherSystem` (from `MeshRef`), `MeshLibrary` | `Rendering/Frame/` |

## 3. Where state goes

Decide for every field of the old object model. Take the first row that fits.

| The data is | It becomes | Captured each tick | Replicated |
|---|---|---|---|
| Read-only after load (catalogs, level geometry, road graph, tuning tables) | a class registered with `world.SetService<T>()`; components hold an index into it | no | no (both sides load the same files) |
| State of one thing that affects the simulation | a field of an unmanaged `[SimulationState]` component on that thing's entity | yes | when a client needs it: `[Replicated]` |
| State of the whole world (clock, weather, shared RNG, id counters) | components on one singleton entity, read with `world.GetFirst<T>()` | yes | yes, with no position so it is relevant to everyone |
| Simulation state only the server needs (AI plans, spawn bookkeeping) | `[SimulationState]` component, `[Replicated(ReplicationFlags.ServerOnly)]` or not registered for replication | yes | no |
| Something that happened this tick (shot, hit, break) | an event component (section 10) | for one tick | `ReplicationFlags.Event` |
| What presentation needs per entity, small and unmanaged (render pose, smoothing offset, animation phase) | a presentation component on the same entity, NOT marked `[SimulationState]` | no (rollback leaves it alone) | no |
| What presentation needs per entity, managed (rig, mesh, sound voice) | a slot in a client-side table indexed by entity id, checked against the entity's version (section 12) | no | no |
| Things only the picture has (particles, decals, light flashes, debris with no gameplay effect) | entities of a separate view world owned by the client | no | no |
| Bulk data derived from simulation state (a deformed mesh from a dent list, a path from a goal) | a cache in a service, keyed by entity, rebuilt when a revision counter in a component changes | no | no (each side rebuilds it) |
| Scratch for one tick (neighbour grid, contact list, sort keys) | arrays owned by the system or by a service, sized once, cleared each tick | no | no |
| An engine handle (`RigidBody`, `CharacterMotor`, `Collider`) | a managed, non-simulation component next to an unmanaged component that holds everything needed to rebuild or re-seat the handle | no | no |
| A thing that every peer can derive from baked level data when its cell streams in (a standing prop, a ladder, a building shell) | a local entity created by each peer from the cell, with no `NetworkId`; its identity is (cell, index) | its mutable part, yes | no; only a departure from the baked state is replicated, as an override entity (broken, moved, opened) keyed by (cell, index) that each peer applies to its local entity |
| State of a thing while it is streamed out or between sessions (a looted room, an opened door) | a save store behind a service; loaded into components when the thing's entity appears, written back when it goes | while streamed in | while streamed in |
| Bulk simulation state with no small bound that cannot be derived (last resort; name each case in the game's plan) | a store service keyed by entity, written only by ordered server systems, with a revision and a content hash in a component | no; the hash in the component stands for it | by events that let clients rebuild it; never read by predicted systems |

Rules that follow from the table:

- A component marked `[SimulationState]` is copied into the history every tick on every peer (`SimulationLoop.Advance`
  saves the whole registry). Keep those components small: split rarely changing or large data into its own component,
  move anything derived out.
- `world.AddMultiple<T>` stores its extra items in a managed list, so it cannot be simulation state. Use an inline
  buffer or child entities (section 4).
- If state lives outside the world (a body in the physics engine, a cache), rollback does not restore it. Either it must
  be rebuildable from components on demand, or the entities that own it must never be predicted on a client.

## 4. Components

1. A component is a `struct` implementing `IComponent`, with public fields and no logic. Helper functions are static
   methods elsewhere that take the component by `in` or `ref`.
2. Unmanaged where it is simulation state: numbers, `bool`, enums, `Vector2/3`, `Quaternion`, `Entity`, catalog
   indices, `FixRandom`, inline buffers of those. No `string`, array, `List`, delegate or class reference.
3. One concern per component (`Health`, `Seat`, `Drive`), named by what it is, not by who owns it. A field that is only
   meaningful in one mode belongs to that mode's component.
4. A mode that changes which systems run on an entity is a component whose presence means "in this mode" (`InCover`,
   `Seated`, `Swimming`, `Dead`). A timer or a phase inside a mode is a field. A system whose filters are all empty is
   skipped by the pipeline, so presence components make idle features free.
5. Mutually exclusive modes: adding one removes the others in one place (one transition system or one static helper),
   never by hand at each call site.
6. References to other entities are `Entity` fields, marked `[NetEntity]` when replicated. Check
   `world.IsEntityValid(e)` before use; a dead target is a normal case, not an error. Never store another entity's
   plain `int` id across ticks.
7. References to data are indices into a service's catalog (`int`/`ushort`/`byte`), resolved from names once at load.
8. Variable-length data, in order of preference:
   - fixed capacity known and small: an inline buffer (`[InlineArray(N)]` struct of unmanaged elements) plus a count;
   - items with their own lifetime or behaviour (bullets, dropped items, wounds that time out): one entity each, with
     an `Entity` field naming the owner, found through a filter;
   - large or unbounded and derivable: a service cache (section 3).
9. Tags are structs with no fields. A flag that many systems filter on is a tag, not a `bool`.
10. Time is a tick count (`int`) or seconds since the session's tick 0 derived from it, never wall-clock time. Store
    "ends at tick N" rather than a float countdown where both work: it needs no write per tick.
11. No field overloading (one float meaning two things by sign or by state) and no "+1 so that 0 means none"
    encodings: use a separate field, a presence component or `Entity` null.
12. Presentation never rides in a simulation component: HUD strings, debug counters and "shown" copies go to
    presentation components or client tables.
13. Attributes: `[SimulationState]` on every simulation component; `[Replicated(flags)]` when clients need it;
    `[Quantize(min, max, precision)]` on replicated floats, `[NetBits]` / `[NetRange]` on replicated integers. Put them
    on when the component is written, not in a later networking pass.
14. No hidden padding in a simulation component: `[StructLayout(LayoutKind.Sequential)]`, fields ordered from the
    widest to the narrowest, and explicit `Pad` fields where bytes would be left over, so the struct is a whole number
    of its widest field. `WorldHash` hashes the raw bytes; a gap the runtime never wrote makes two equal worlds hash
    differently. Build values with `default` or an object initializer, never from uninitialised stack memory
    (`Unsafe.SkipInit`, `stackalloc` without clearing).

## 5. Systems

1. One system, one job: it reads a few components and writes fewer. If its summary needs "and", split it.
2. The constructor takes the `EcsWorld` and nothing else. In it: build filters, fetch pools and services, create
   scratch buffers and delegates, call `Declare()` if the system schedules jobs. `Tick` does none of these.
3. Systems hold no simulation state. Their fields are caches of reference types (section 7) and scratch that is
   rebuilt every tick. Anything that must survive a tick is a component.
4. Order is the pipeline's order and nothing else. A system never calls another system. Shared code is static
   functions over components.
5. Structural changes (create, delete, add, remove) are made directly only in a plain `EcsSystem` that declares
   nothing (a sync point). Inside `EcsBatchSystem.Run` or a `ScheduleParallel` body they go to the command buffer with
   the entity's id as the sort key.
6. Iterating a filter locks the world: `Delete` inside the loop is deferred to the loop's end. Adding or removing the
   component a filter tests while iterating that filter is done through a command buffer or after the loop.
7. A filter built in a constructor gates the system: with every such filter empty, `Tick` is not called. Build a
   filter with `Build(gateSystem: false)` when it is a lookup aid and must not gate.
8. Categories: simulation systems are `FixedUpdate` (and `LateFixedUpdate` for end-of-tick bookkeeping); presentation
   systems are `Update` / `LateUpdate` / `Draw`; `Init` creates the first entities. Simulation and presentation systems are
   never in the same category list.
9. The pipeline is built in code (`new PipelineAsset().Add<T>(category)...`) or loaded from `*.pipeline.json`; either
   way one place lists every system in order. When the list is a JSON asset, write `systems.json` from
   `SystemCatalog.ExportJson()` so the Godot editor's Pipeline dock can edit it. Either kind can be looked at in the native
   editor (`PIPELINES`, `Docs/Editor.md`); for that, build it in a public static method that returns the asset.
10. A system that only the server runs (AI, spawning) and one that the predicting client also runs (movement of the
    owned avatar) are told apart by a game-side marker (an attribute or an interface), and the client's prediction
    pipeline is `asset.Where(type => marked)`.
11. Where a wrong order has cost time, state it: `Order().Needs<GridBuilt>()` in the reader's constructor and
    `Order().Makes<GridBuilt>()` in the maker's (`Pipeline/SystemOrder.cs`). Building the pipeline, or a subset of it,
    then fails naming both systems. It checks the list, it does not sort it. A pipeline filled by hand calls `CheckOrder`.

## 6. `ref` and `in`

Engine rule (`AGENTS.md`): pass components by `ref` or `in`; read them from the world with `ref` or
`ref readonly`; copy only when the copy is the point.

1. Reading: `ref readonly var body = ref bodies[id];`. Writing: `ref var body = ref bodies[id];`.
   Not `var body = bodies[id];` followed by a write-back.
2. Parameters: a component, or any struct larger than 16 bytes, is passed `in` (read) or `ref` (write). Results larger
   than 16 bytes come back through `out` / `ref` parameters or are written into the component. Small values
   (`float`, `Vector3`, `Entity`, enums) go by value.
3. Loops over struct arrays and spans: `for` with `ref var x = ref items[i]`, or `foreach (ref var x in span)`.
   `foreach (var x in array)` copies every element.
4. `in` only saves the copy when nothing forces a hidden one: call only `readonly` members on an `in` /
   `ref readonly` struct. Components have no methods (rule 4.1), so this concerns math and helper structs: mark them
   `readonly struct` or their methods `readonly`.
5. A `ref` into a component pool stays valid while entities and components are added (pool storage is 256-slot
   segments that never move). It is not valid after the entity may have been deleted, the component removed, a command
   buffer played back (`world.Sync()`, the end of a batch group) or `RestoreState`. Take the `ref` again after any of
   these.
6. The copy is the point when: a value is handed to another thread that outlives the call, a value must be kept as it
   was before a structural change, or two snapshots are compared (previous and current). Say so in a comment.
7. `ref` locals cannot be captured by lambdas or kept across `yield` / `await`: one more reason tick code has none.
8. Records and tuples of more than 16 bytes are structs like any other: `in` when passed, never returned from a hot
   call by value.

## 7. Cached reference types and allocations

Nothing on the tick or frame path makes garbage: repeated, short-lived heap allocations. The way to get there is to obtain every reference-typed
object once and keep it in a `readonly` field of the system (or view) that uses it.

Cache in the constructor:

| What | How |
|---|---|
| Filters | `_movers = world.Filter().With<Body>().With<Drive>().Build();` |
| Pools | `_bodies = world.GetComponentsPool<Body>();` then `ref var b = ref _bodies[id];` (`world.Get<T>` looks the pool up on every call) |
| Row views | `_rows = _movers.Rows<Body, Drive>();` (`filter.Rows<...>()` is a dictionary lookup per call) |
| Services | `_city = world.Service<CityWorld>();` |
| Delegates | `_run = RunBatch;` once, then `filter.ScheduleParallel(_run)`. Converting an instance method to a delegate at the call site allocates every time; a lambda that captures allocates every time |
| Scratch collections | `new List<T>(capacity)` / arrays once; `Clear()` per tick; grow by doubling and keep the larger buffer |
| Per-thread scratch | an array of buffers sized `world.Jobs?.ThreadCount ?? 1`, indexed by `JobScheduler.CurrentThreadIndex` inside a batch |
| Catalog rows | resolve `name -> index` at load; a component holds the index; a system indexes the catalog's array |
| Engine query objects | `ShapeProbe`, `PreparedShape`, ray result buffers: one per system or per thread |
| Comparers, `StringBuilder`, `WorldState` | one instance, reused |

Do not cache: a `ref` across the points listed in 6.5; a command buffer across ticks (`world.CreateCommandBuffer()`
is pooled by the world, take it each tick); another entity's plain id.

Forbidden on the tick and frame path:

- LINQ, `foreach` over an interface-typed collection (boxes the enumerator), iterator methods (`yield`);
- lambdas and local functions that capture; method-group conversions at the call site;
- `new` of a class, array, list, dictionary or string; `params` calls; `ToArray` / `ToList`;
- string interpolation, concatenation, `ToString()`, `Enum.ToString()`; keep debug text behind a flag that is off by
  default and build it only when read;
- boxing: a struct passed as `object` or as a non-generic interface, `Dictionary` keyed by a struct without
  `IEquatable<T>`;
- `Task`, `Parallel.For`, `ThreadLocal<T>`, raw threads: use the world's `JobScheduler`.

Allowed: allocation at load, when a level cell streams in, when an entity kind appears for the first time, in tools,
and in debug paths that are off by default. Memory that is allocated and kept is not garbage, wherever it happens: a
buffer, pool, cache or page growing to a new high-water mark, a table built on first use. Do not pre-size, pre-build or
reserve at load only to keep such growth out of a measured window; the allocation gate counts garbage (bytes allocated
less the live heap's growth over the window), not every byte. A rare, tiny allocation that would cost much readability to remove may
stay if the system's header comment names it; the allocation gate (section 14) then needs an explicit allowance for it.

## 8. Parallel work and determinism

1. Use jobs where many entities are updated independently: per-entity decisions, movement against static geometry,
   ray casts, animation, culling, pathing, loading. Do not use them for a handful of entities or for work whose order
   matters; when the gain is unclear, measure both and record the numbers.
2. The default shape is an `EcsBatchSystem`. A batch may read and write the components of its own entities and read
   anything that no batch of the group writes. Everything else goes to `End` or to the command buffer.
3. Put batch systems that work on the same entities next to each other in the pipeline: they run as one parallel
   group, each thread taking a batch through all of them in order.
4. A plain system that schedules its own job declares what it reads and writes, schedules with `Dependency`, stores
   the returned handle in `Dependency`, and calls `CompleteDependency()` before touching those components itself.
5. Results must not depend on the thread count or on timing:
   - command buffer sort key = the entity's id (or the batch index), each key used by one batch only;
   - no shared counter, list or RNG is written from batches; per-thread results are merged in `End` in a fixed order
     (by entity id or batch index);
   - services read from batches are immutable for the duration of the group, and their query methods use no shared
     scratch (pass scratch in, or index it by `JobScheduler.CurrentThreadIndex`);
   - nothing a background thread finishes "when it is ready" may change simulation results. A background result is
     taken up at a tick fixed in advance (requested at tick T, applied at tick T+K, waiting for it if needed), or the
     work is done inside the tick as a job.
6. Random numbers: no `System.Random` and no shared stream in simulation code.
   - a decision about one entity at one time: a hash of (world seed, entity's stable id, tick, purpose) -> number;
   - an entity that needs a sequence: its own `FixRandom` in a component, seeded from the world seed and its stable id;
   - world-level sequences (weather): a `FixRandom` on the singleton, drawn only by ordered (non-batch) systems.
   `HashCode.Combine` and `string.GetHashCode` are seeded per process: never use them for simulation decisions.
7. "Stable id" is a number given to an entity when it is spawned, kept in a component, and worked out only from
   things that are the same on every run: (cell, index) for what a level cell spawns, the parent's stable id and a
   per-parent counter for what an entity spawns, a counter on the singleton (advanced only by ordered systems) for the
   rest. It is the seed of the entity's random numbers and the tie-breaker of contests. The entity's slot id is fine
   as a sort key within one world but is not a seed (it differs between server and client, and with streaming
   timing). `NetworkId` is a wire handle, handed out in spawn order; do not seed from it unless spawn order is itself
   deterministic.
8. Iteration order is slot order (filters, rows, batches). Never rely on `Dictionary` / `HashSet` enumeration order.
   "First one wins" contests are resolved by an explicit rule (lowest stable id, nearest, highest priority).
9. Vector (SIMD) code in the simulation must give the scalar code's bits: element-wise IEEE operations in the scalar
   code's order, fixed widths (`Vector256` / `Vector128`, never `Vector<T>`, whose width depends on the CPU), no
   `FusedMultiplyAdd`, no estimates (`ReciprocalSqrtEstimate`), no sums across lanes or pages. A yes/no test over a
   page (`ChunkMath.Within`) is the best fit: it gives a 64-bit mask, ANDed with the chunk's. Check a new kernel
   against the scalar code on random and edge inputs (GTA-Like's `--verify --only chunks` does it for `Within`).
   A page loop only pays where the pages are full: entities created together get neighbouring slots.
10. Floats are fine for server-authoritative state sync on one CPU architecture. Cross-machine bit-exact determinism
   (input sync, replays across machines) needs `Fix64`; do not promise it for a float simulation.

### 8.1 Systems beside each other

All of this is opt-in: a system that declares nothing runs alone, as it always did. The rule for the rest: with one list
and one set of declarations, the world after a tick is the same bit for bit with any number of threads, namely what
running the list in order on one thread gives.

| Kind | How a system says so | Where it runs | Sync point |
|---|---|---|---|
| exclusive | plain `EcsSystem`, no declaration | calling thread, in its turn | before it |
| in turn | plain `EcsSystem` that declares | calling thread, in its turn, beside jobs it does not conflict with; calls `CompleteDependency()` before it touches what it declared | none |
| batch group | neighbouring `EcsBatchSystem`s | batches on every thread, the caller waits | before and after |
| detached batch group | neighbours that all declare and say `.Detached()` | `Begin`, the batches and `End` are jobs behind what they conflict with; the caller goes on | none |
| job system | derives from `EcsJobSystem`, declares | one job on any thread, behind what it conflicts with | none |

1. A sync point finishes every job and applies every recorded command. The systems between two of them are a stage: in
   it no entity is made or deleted and no component added or removed, so filters and `Has` need no declaration.
2. Two systems conflict when one writes a component or resource the other reads or writes. The earlier in the list then
   finishes before the later starts. Marks of `Order()` count: `Needs` reads the mark, `Makes` and `Ends` write it, and
   `After` / `Before` a system keeps the two apart.
3. Declare by taking things through the helpers, so that what is used and what is declared cannot drift apart:

   ```csharp
   sealed class SteerSystem : EcsBatchSystem
   {
       readonly ComponentsPool<Velocity> velocities; readonly ComponentsReader<Goal> goals; readonly Grid grid;
       public override EcsFilter Entities { get; }
       public SteerSystem(EcsWorld world)
       {
           velocities = Write<Velocity>(world); goals = Read<Goal>(world); grid = ReadService<Grid>(world);
           Declare().Detached();
           Entities = world.Filter().With<Velocity>().With<Goal>().Build();
       }
   ```
   The helpers refuse a tag (it has no value; `Has` is free). `Declare().Write<PhysicsBodies>()` with a component no
   entity owns still stands for a shared thing.
4. **What a system accepts by detaching:** it does not see commands recorded earlier in its stage, and its own are applied
   at the end of the stage. If it needs them, leave it not detached or put a `SyncPointSystem` before it in the list (it
   may stand in a category more than once).
5. In a detached or job system: iterate `filter.All` or the batch, never a filter's `foreach`, rows or `First`; take no
   command buffer (one is given); no `world.Add`, `Create`, `Sync`, `ScheduleParallel`. A detached group's `End` has no
   buffer: a job system after the group records what comes of it. A job of its own is made with
   `world.Jobs.ScheduleRange` and completed before `Run` returns.
6. One exclusive system between them cuts the stage in two: let the cheap plain systems in between declare as well.
7. Small job systems, and detached groups of one batch, run on the calling thread while they take less than
   `pipeline.InlineBelow` (20 microseconds) on average. That is timing choosing a place, which cannot change a result.
   `Sequential`, of the pipeline, of a node or of a group in a `*.pipeline.json`, puts all detached and job systems there;
   batch groups that are not detached still use every thread.
8. `Draw` takes neither kind: `PipelineAsset.Build` refuses them there. A failure in a job is thrown by `Tick` at the next
   sync point, the first in list order; systems after it may have run by then.

### 8.2 Proving the declarations

1. **`-c Checked`** is Release with the symbol `CODEX_ACCESS_CHECKS` (engine `Directory.Build.props`; in any other
   configuration `-p:CodexAccessChecks=true`). In it an undeclared access by a declaring system throws an
   `EcsAccessException` that names the system, the type and what to write instead, on the first tick and with no thread
   needed: a write or read not declared, a batch touching another entity's component that the group writes, a structural
   change, a filter's `foreach` or the world's lock on a worker's path, a second command buffer, a service not declared, a
   component touched before `CompleteDependency()`. A service taken in the constructor with `world.Service` refuses a
   detached or job system and is a line of `pipeline.AccessWarnings` for one in turn. A batch group is held to its
   declarations only when all its members have one. A game's own project is not optimized in this configuration unless it
   says so (`<Optimize Condition="'$(Configuration)' == 'Checked'">true</Optimize>`).
2. **What the trap does not see:** what a system does with a service it holds (writing one it took with `ReadService`),
   static fields, a reference kept from an earlier tick, slots of a page beside the batch's own entities. A writable reference used only to read counts as a write: take a reader.
3. **`pipeline.ShuffleSeed`** finds those: without threads (`world.Jobs` null, or `Sequential`) it runs detached and job
   systems as late as the declarations allow, in a random order that respects them, and batches in a random order. Hash
   the world after each tick: every seed must give the hash of seed 0. One that does not repeats exactly, so bisect by
   seed, then tick, then stage.
4. **`JobScheduler.FuzzSeed`** (checked build only) makes threads take ready jobs at random, for long runs.
5. **`pipeline.Describe(Console.Out)`** prints each group's systems with their kind, stage and what they wait for and why,
   and the reason of every sync point. After ticks with `Profile` on it adds the times and "with unlimited threads this
   cannot run faster than": look there before writing more declarations. `ExportProfile(path)` gives the same times to the
   editor (`Docs/Editor.md`, `--profile`).

## 9. One entity acting on another

A batch may not write another entity's components, and "A hits B" must give the same result whatever order A and B
were processed in. Use the same three steps everywhere:

1. **Decide** (parallel, batch system): each entity works out what it wants to do from its own components and a
   read-only view of the others (positions as they were at the start of the tick, a spatial grid built before the
   group). It writes the intent into its own component or records a request entity through the command buffer.
2. **Resolve** (ordered, plain system): requests are processed in a fixed order (sort key, then stable id). Contests
   are settled here: one driver per seat, one taker per pick-up, the nearest of several hits.
3. **Apply** (ordered or parallel per target): the outcome is written to the targets (damage, impulse, state change)
   and the event components are added.

Consequences:

- Damage, impulses, grabs and seat claims are request components / request entities, not method calls into the
  victim's data.
- A reaction that used to happen "immediately, in the middle of the attacker's update" happens later in the same tick
  (a later system) or in the next tick. Decide which per interaction and keep the rule in the plan; a one-tick delay
  (16 ms at 60 Hz) is acceptable for most reactions.
- Neighbour queries read a spatial structure built once per tick by its own system (a grid in a service, filled from
  the positions at that point). No all-pairs scans, no linear `IndexOf(id)`.

## 10. Events

"Something happened this tick" is data too.

1. An event is a component with `ReplicationFlags.Event` on the entity it happened to (`Fired` on the shooter, `Hit`
   on the victim). The server delivers it reliably once and removes it at the start of the next tick; the client adds
   it to the ghost for one tick, so presentation sees each exactly once.
2. An event with no lasting entity (an explosion at a point) is a short-lived entity created for it, with a position
   so relevance can cull it, deleted by an end-of-tick system.
3. An entity holds one event of a type per tick; adding a second replaces the first. Where several can happen (hits
   on one body), give the event component a count and the strongest instance's data, or use one event entity per
   instance. Do not use `AddMultiple`.
3a. An event travels with its entity's relevance. Put it on an entity that everyone who should perceive it receives:
    a gunshot heard across a district does not sit on a character that relevance hides at 150 m.
4. Simulation systems react to events through filters in the same tick (after the system that adds them).
   Presentation reads them in its own systems after the tick. Nothing "drains and clears" a shared list.
5. During resimulation (`resimulating == true` in the step) events that only presentation consumes must not be
   emitted again: the step exposes the flag to systems through a small service, and event-emitting code checks it.
6. A history of events for gameplay to query (a journal) is a server-side service filled from the tick's event
   components by an end-of-tick system. It is derived data unless gameplay reads it back; if gameplay does, what it
   reads must be reproducible on rollback (keep the read window inside what the server, which never rolls back, owns).
7. Counters that presentation used to watch for change ("ShotCount went up") become events.

## 11. Networking

Model: server-authoritative state sync (`StateSyncServer` / `StateSyncClient`), the fit for worlds with streaming,
relevance and players who come and go. Input sync (`InputSyncSession`) is only for small, fully deterministic
(fixed-point) simulations.

1. **Input** is one unmanaged struct per player per tick (`TInput`). Everything a player can cause goes through it.
   Presentation-derived values in it (an aim point, a muzzle position) are hints the server validates, never trusted
   state. Buttons are held states, not presses: the simulation finds the edges itself against the previous tick's
   input kept in a component, so a tick whose input was lost and repeated by the server never invents a second press.
   The client does not clear a button after one tick.
2. **Step**: one class implements `IServerStep<TInput>` (writes each connected client's input into its avatar's input
   component, ticks the full pipeline) and `IPredictionStep<TInput>` (writes the local input, ticks the prediction
   subset). Both run the same system classes; there are never two hand-written step methods that repeat rules.
   Modes: offline (the server step with one client slot and no transport; presentation reads the authoritative world),
   solo over loopback (server and client worlds in one process over `SimulatedNetwork`: the test mode for netcode),
   host, dedicated, join. Offline has no `StateSyncServer` to clear event components, so its step calls
   `ReplicationRegistry.EventClearerAt(i)(world)` for every event type at the start of a tick.
3. **Registries**: `SimulationRegistry.RegisterFromAttributes(assembly)` then `Seal()`; `ReplicationRegistry.Register<T>()`
   for each `[Replicated]` component then `Seal(simulation)`. Both sort by type name, so the order is the same on
   every peer. `NetworkId` and `NetworkOwner` are simulation state.
4. **Flags**: `Predicted` for what the owning client simulates ahead (its avatar's movement, its vehicle);
   `Interpolated` for what others see between snapshots (poses); `OwnerOnly` for private state (inventory, ammo
   reserve); `ServerOnly` for AI and bookkeeping; `Event` for one-shots.
5. **Prediction scope**: the client predicts only entities whose `NetworkOwner.Client` is its own slot. Whatever those
   systems read must be either predicted too or tolerant of being a few ticks old. Keep the predicted set small: the
   avatar's movement and the vehicle it drives. Everything else is interpolated.
6. **Resimulation safety**: a predicted system must give the same result when run again for the same tick: no state
   outside components, no events re-emitted (10.5), no use of handles that rollback does not restore (3, last rule).
   A rollback restores the ECS world only. Caches built from it (grids, handle positions) are rebuilt when the step
   sees a tick that is not the previous tick plus one.
7. **Presentation of remote entities** reads `Interpolated<T>`, never `T`. Presentation of predicted entities reads
   `T` plus `CorrectionOffset<T>.Offset`. A view that works in all modes reads a render-pose presentation
   component that one system fills from whichever source the entity has (section 12).
   A predicted system that aims at a remote entity is neither: its tick is replayed with every snapshot, so it samples
   the entity at its input's own view time (`client.TrySample<T>(netId, ViewLag.Decode(tick, lag), out value)`), where
   the server's `LagCompensator` puts it, never at `Interpolated<T>`, which has moved on by then.
8. **Relevance**: `GridRelevance<TPosition>` over the one position component every placed entity has; the server sets
   each client's viewpoint every tick. Entities without that component go to everyone, so only true globals lack it.
   With `SnapshotWriter.DespawnIrrelevant` on, set `StateSyncConfig.EventsCreateGhosts = false`.
9. **Quantization**: replicated floats carry `[Quantize]` with a range and a precision chosen from what the field
   means; then generate serializers with `Tools/NetSerializerGen`. Components left on `BlitSerializer` are sent raw
   and cannot translate `Entity` fields: any replicated component with an `Entity` field needs a generated or
   hand-written serializer.
10. **Hit tests** of a client's shots use `LagCompensator` with the view lag stamped in the input (`ViewLag.Encode`).
11. **Spawn and despawn** replicate by themselves: an entity with a `NetworkId` appears in snapshots while relevant.
    No spawn messages.
12. **Budget**: components captured per tick and components sent are both costs. Measure bytes per client per second
    and capture time per tick in the loopback gate, and keep the numbers in the plan.

## 12. Presentation

1. Presentation is a set of systems in the client's `Update` / `LateUpdate` categories plus renderer classes they
   feed. Systems gather (iterate filters, write presentation components and draw lists); renderers draw.
2. Presentation writes only presentation components and client tables. A debug or cheat action that must change the
   simulation is a request the simulation consumes (a debug input or a debug request entity), so it also works over
   the network and in replays.
3. Per-entity managed view state lives in a table: an array indexed by entity id holding the object and the entity's
   version. A slot whose version does not match the live entity is stale: dispose it and create a new one. One
   reactive or end-of-frame pass releases slots of dead entities. Never key by object reference.
4. Between ticks: one system writes `RenderPose` per entity each frame, from `Interpolated<Pose>` where the entity
   has it, otherwise from the previous and current tick's pose and the clock's `Alpha` (plus the smoothing offset on
   predicted entities). Everything drawn reads `RenderPose`.
5. Appearance and disappearance are detected from the world (an entity gained or lost a component), not announced by
   the simulation: reactive subscriptions (`SubscribeOnAdd<T>` / `SubscribeOnRemove<T>`) or the version check of rule 3.
   `world.Delete` does not raise remove subscriptions, so a deleted entity is found by the version check only.
5a. Bodies that only the picture needs (ragdolls, casings) are on a collision layer that no simulation layer collides
    with and no simulation query includes, and only client code creates them. When a simulated body must still push
    them (a car shoving a ragdoll), the client gives that body a kinematic proxy on a second view-only layer: same
    shape, moved every tick to the simulated body's pose and velocity, colliding only with the view bodies. A
    kinematic body pushes and is never pushed, so the picture reacts and the simulation is not touched.
5b. Queries that both sides need (where the aim falls, eye height, the nearest cover) are static functions over
    components and services, with no state of their own, so a view can call them without touching the simulation.
6. Sounds and effects are triggered by event components (section 10) and go through `SoundBudget` / `OneShotBank` (loops: `LoopBudget` / `LoopBank`)
   and the engine's light and particle facilities before any game-side replacement.
7. The frame path is allocation-free under the same rules as the tick path (section 7). HUD text is rebuilt only when
   its value changes.

## 13. Port procedure

No backwards compatibility: the game may not build or run between milestones. What is kept working at all times is a
headless build of the simulation with its checks.

1. **Freeze and tag.** Commit or shelve all work in progress, tag the commit (`pre-ecs-port`). From here on other
   feature work on the old object model stops; it would have to be redone.
2. **Record the reference.** From the tagged build keep: the full regression log, a set of deterministic captures,
   and numeric traces of scripted runs (positions, speeds, health over time). These are what the port is compared
   with. Keep the tagged build runnable in its own folder until the port ends.
3. **Inventory.** For every old type: its fields grouped by concern, where instances live, who writes it, the step
   order, the RNG it draws from, what the client reads. The inventory decides the component and system lists.
4. **Decide the awkward cases before coding**: variable-length data, engine handles, order-dependent interactions,
   identity across forms, background threads. Write each decision into the plan.
5. **Skeleton.** New project layout, world, services, pipeline, input struct, registries, the step class, a headless
   host, and the four gates of section 14 running on an empty world. The client is taken out of the build.
6. **Port in slices by dependency**, each slice: components, systems, their checks ported from the old regression
   suite, gates green. A slice is written new against the old code as a reference (`git show pre-ecs-port:path`), not
   by editing the old file in place. Delete the old file when its slice is done.
7. **Bring the client back** area by area on top of the finished simulation (section 12).
8. **Networking**: loopback first (server and client worlds in one process over `SimulatedNetwork`), then prediction,
   then relevance and budgets, then real sockets.
9. **Close.** Compare with the reference (step 2), update the docs that name old paths and symbols, delete the
   reference build and the old code, remove temporary switches.

Working rules during the port:

- Do not improve gameplay while porting. Behaviour changes are limited to those the ECS rules force (order of
  cross-entity effects, per-entity RNG) and each is listed in the plan with its expected visible effect.
- Tuning constants move as they are. A table that was in code stays in code (as a static readonly table or a catalog
  service) unless the plan says it becomes data.
- A slice that cannot be made allocation-free or thread-independent in reasonable time is finished single-threaded
  and correct first, with the shortfall listed in the plan; do not leave it half parallel.
- Every slice ends with the docs that describe that area updated to the new paths and names.

## 14. Acceptance gates

Four checks every ported game has, runnable headless, each a section of the game's regression command.

| Gate | What it does | Passes when |
|---|---|---|
| `alloc` | warms up, then runs a busy scripted scene for N ticks (and, once the client is back, N frames) and reads `GC.GetAllocatedBytesForCurrentThread()` on the simulation thread and `GC.GetTotalAllocatedBytes(true)` for the process | no garbage on the simulation thread (allocated bytes less the live heap's growth over the window, full collection at each end); process total within the listed allowances |
| `threads` | runs the same scripted scene twice from the same seed, once with `world.Jobs = null` and once with all workers, and compares `SimulationLoop.TryHash(tick)` every tick | every hash equal |
| `rollback` | on a client-style world running the prediction subset: runs K ticks, calls `SimulationLoop.Rollback(tick - R)` with unchanged inputs, compares the hash of the last tick with the first run's | equal |
| `loopback` | a server world and one or more client worlds over `SimulatedNetwork` with loss and delay from `NetworkConditions`; a scripted input run | the client's predicted avatar stays within a stated distance of the server's; no hard snaps in steady state; bytes per second per client under the plan's budget |

Text checks run with the gates (a script that greps the simulation folder):

- no `System.Linq`, `System.Threading.Tasks`, `Parallel.`, `new Random`, `HashCode.Combine`, `DateTime`, `Stopwatch`
  in simulation code outside an explicit allow-list;
- no `class` in the components folder; no instance field of a simulation system that is not `readonly` or documented
  scratch;
- every struct implementing `IComponent` in the simulation assembly carries `[SimulationState]` or is on the
  presentation list.

## 15. Review checklist for one system

Paste into a work-package brief; every line must be answerable with "yes".

- Reads and writes are listed in its header comment, and it writes at most three component types.
- The constructor caches every filter, pool, row view, service and delegate; `Tick` / `Run` contain no
  `world.Filter()`, `world.Service`, `GetComponentsPool`, `Rows<`, `new`, lambda or LINQ.
- Components are taken with `ref` / `ref readonly`; no component is copied and written back; helpers take `in` / `ref`.
- It keeps nothing between ticks except caches and cleared scratch.
- Structural changes go through the command buffer wherever it runs in batches; sort key is the entity id.
- Other entities are reached through `Entity` fields checked with `IsEntityValid`, and written only in ordered systems.
- No shared RNG; randomness is a hash of stable id and tick or the entity's own `FixRandom`.
- It runs the same when resimulated, and emits no presentation-only event while `resimulating`.
- New components have `[SimulationState]` (or are on the presentation list), `[Replicated]` flags where clients need
  them, and quantization on replicated floats.
- Its old regression checks are ported and pass, and the four gates still pass.

## 16. Templates: what to copy and what not to

None of the existing games is ECS-first (surveyed 2026-11-28), so copy patterns from these places only:

| Pattern | Copy from |
|---|---|
| Plain system with cached rows, declared access, command buffer | `Runtime/Lighting/LocalLights.cs` (`LightFlashSystem`) |
| Batch system with cached pool and delegate; a system that leaves a job running | `Runtime/Physics/PhysicsSystems.cs` (`BodySampleSystem`, `PhysicsStepSystem`) |
| `Begin` / `Run` with commands / `End`, `JoinsGroup`, structural changes from jobs | `Griefborn/Verification/BatchGroupVerification.cs`, `JobVerification.cs` (checks of the engine contract; they allocate lambdas per tick, production code must not) |
| World, scheduler, services, `PipelineAsset.Load`, `PipelineHost`, ticking categories | `Griefborn/Game/Expedition.cs`, `Game/Pipeline/GamePipelines.cs` |
| Unmanaged components with `Entity` handles, catalog indices, explicit padding, `[InlineArray]` buffers; a simulation assembly with no FNA | `MassFrontier/Game/Components.cs`, `Game/MassFrontier.Game.csproj` |
| Registries, `[Replicated]` / `[Quantize]` / `[NetBits]`, generated serializers, ghosts, event components, `Interpolated<T>`, correction smoothing, `ViewLag` and `LagCompensator`, session modes over `SimulatedNetwork` | `FpsDeathmatch/Authority/Net/NetSetup.cs`, `GameServer.cs`, `GameClient.cs`, `StandaloneSession.cs`, `Authority/Sim/Components.cs` |

Do not copy, although the games do it:

- manager classes registered as services with one-line wrapper systems calling into them (Griefborn, MassFrontier);
- simulation state in class fields, lists and dictionaries next to the world (bullets, grenades and per-player slots
  in FpsDeathmatch; rosters and queues in Griefborn);
- managed lists and strings inside components (Griefborn's inventory);
- one hand-written step for the server and another for the client (FpsDeathmatch);
- a renderer writing into simulation components (Griefborn's visibility flags);
- previous-tick positions kept in client fields or inside simulation components for the picture's sake;
- parallel work over manager-owned arrays with copy-in and copy-out where a batch system would touch the entities'
  components directly;
- game ids (`PlayerId`, "vehicle id plus one") where an `Entity` field would do.

## 17. Engine gaps

Things a port is likely to need that the engine did not have at commit `13292ad`. Raise each in the engine (or add it
there) instead of working around it per game; a game-side stand-in is acceptable only until the engine has it.
`MassFrontier/Docs/EngineGaps.md` keeps that game's list.

| Gap | Why a port needs it |
|---|---|
| `EntityExtension` (`GetId`, `IsNull`, `GetVersion`) is `internal` | game code that stores `Entity` in components has to turn it back into an id; today only by reading `entity.Val` |
| No inline fixed-capacity buffer type | variable-length unmanaged data (4.8); each game would write its own `[InlineArray]` wrappers |
| `PipelineStep` drops `resimulating` | systems need the flag (10.5); a game must write its own `ISimulationStep` and a service to expose it |
| No entity-indexed view table | every client needs 12.3 |
| `MultipleComponents<T>` is managed | cannot be simulation state (3) |
| A history captures its whole `SimulationRegistry` | a state-sync server needs only the replicated components plus what relevance and lag compensation read (`Position`/`Facing`); a predicting client only its predicted subset. N1/N2 build per-use filtered registries and give each `StateHistory` its own (the capture cost and memory then scale with the subset, not with every simulation component; GTA-Like builds them game-side, `Game/Core/Registries.cs` `Server` and `Client`, by the replication flags) |
| Physics bodies are outside `CaptureState` | predicted entities cannot own a Jolt body unless its state is mirrored in components and pushed back after a restore |
| A delta's baseline is the server's world history, at most `ReplicationRegistry.ReceivedHistoryLength` (32) ticks old | every ghost in sight must reach the client at least every ~20 ticks (with a 12-tick round trip): a busy city (870 ghosts) needs two datagrams a tick to keep its baselines (GTA-Like N2, 152 KB/s). A per-client store of acknowledged values would let baselines age without the server keeping 32 ticks of its world (33 MB there with shared pages, most of it moving vehicles' per-wheel arrays on partly filled pages) |
| The client's prediction history captures every ghost's predicted components | the `SimulationRegistry` is per type, not per entity, so a client keeps 32 ticks of every ghost's pose where only its own avatar is predicted (3 MB in GTA-Like's busy scene with shared pages, 25 MB without) |

Fixed since:

- Snapshot memory and the client's entities (GTA-Like's N2, second pass): a capture whose page has the same bytes as
  the pool's newest capture of that page shares its buffer (`SharedPage<T>`, counted references; `WorldStatePool.LiveBytes`
  counts each once, `LiveBytesOf(component)`), so a ring's memory follows what changes between ticks: GTA-Like's server
  window 116 -> 33 MB, its client's 25 -> 3 MB. `EcsWorld.RestoreValues` puts back only the listed components on
  entities alive then and now (`StateHistory.ValuesOnly`, set by `StateSyncClient`): a full restore deleted the ghosts a
  client made since the restored tick and brought despawned ones back with their old versions, so a handle a received
  value kept could come back naming another ghost. `GhostTable` reuses released ids once its `Gate` allows
  (`StateSyncServer` answers: every connected client has forgotten the id, `SnapshotWriter.HasForgotten`), and
  `ReleaseDead` releases the ids of deleted entities; every table indexed by id stops growing (GTA-Like: allocation per
  frame 20 KB -> about 1 KB once the pools are warm). `SimulatedNetwork.Update` made a comparer and, through `Array.Sort` with a comparer, a delegate per call:
  it sorts the due packets with an insertion sort now.

- State sync at scale (GTA-Like's N2, a server and a client over `SimulatedNetwork` with 870 ghosts in sight): the
  snapshot writer wrote every `Entity` field as absent (its map knew no ghost); now it writes the net id the entity has
  in the state being encoded, and `GhostMap.ShellsForReferences` lets a client map an id it has not received yet to an
  empty ghost the snapshot fills. Tag components threw in the writer and in event writing (no payload): presence only.
  The writer stopped at the first ghost that did not fit, so one ghost larger than a datagram starved every packet: the
  budget is soft (`WriteSnapshot(..., budget)`, `StateSyncConfig.SnapshotBudget`), the first ghost of a packet that is
  not a refresh may fill a fragmented one, later misses are skipped. A delta whose ghost has its baseline's components
  sends its component mask as one bit (`CompactMasks`; the client reads it from what it received for that tick).
  `SnapshotWriter.RefreshAge` sends a ghost whose baseline is getting old ahead of all, so with more ghosts than a
  packet carries in the baseline window sends stay deltas. A fragmented message was acknowledged by the transport on its
  first fragment, so the server took baselines the client never had: a sequence is acknowledged once the message is
  whole (`Connection.HandleSessionPacket`). `IViewerWeight`: a priority weight per client (nearness). The client's
  received values were a 32-tick ring of every component per net id ever seen (531 MB after 20 s): rows only for ghosts
  that have the component, reused after a despawn. `NetSerializerGenerator` sent a changed inline array whole: a delta
  has a change bit per element (and per field of a struct holding one). The writer's ring of sent ids was sized for 64 ghosts a
  packet on average over the ack window; `SentIdsPerPacket` (256) now, as cheap deltas fill packets with more. Diagnostics: `SnapshotWriter.FullGhosts`, `DeltaGhosts`, `SameMasks`,
  `ExpiredFulls`, `Refreshes`, `OversizedSent`; `SnapshotReader.Despawns`; `GhostMap.Lost`, `ShellsMade`.

- Full ghosts were written field by field whatever they held: a game component with fixed arrays (16 wheel slots for a
  4-wheeled car, 40 scratch slots on a clean one) sent every unused slot, and GTA-Like's full car ghost was about 3 KB,
  over the snapshot writer's soft budget. Now (GTA-Like, 2026-12-01) `ReplicationRegistry` writes a full value as a delta
  against the zero value (a zero field, element or part costs its change bit); the generator skips `[NetSkip]` fields
  (derived or unneeded on a receiver) and fields named `Pad` / `Pad` and digits, and a `[NetCount("Count")]` inline
  array sends its count first and only its used elements (in a delta an element the baseline did not use always goes).
  GTA-Like's full car ghost: about 580 bytes.
- Every client got a ghost's predicted state exact though only its owner predicts it. Now a serializer has an owner's and
  an others' form (`[NetOwner]` fields only to the owner, `[QuantizeForOthers]` exact to it and quantized to the rest;
  `INetSerializerForms`; one bit per ghost says which, a ghost that changed hands since its baseline goes in full), and
  `NetworkController` makes a client the owner of a ghost it predicts without owning it (a driven vehicle). Deltas got
  smaller everywhere: a quantized value goes as its change from the baseline as the client holds it
  (`BitWriter.WriteRelative`), integers as few bits as they need (`WriteVar`, `GeneratorOptions.VarInts`), a double that
  is a whole number of ticks as that number (`WriteTickTime`, `GeneratorOptions.TickSeconds`). GTA-Like's busy scene sends
  half again as many ghosts a tick in the same bandwidth.
- `NetSerializerGenerator` threw on a component holding a game's generic buffer (`Buffer16<Trick>`: the generic name came
  out as the CLR's) or an `[InlineArray]` (its one private field), and on a nested struct with a non-public field; a
  quantized double went through float. Now (GTA-Like's N1) generic types are named in C#, an inline array is written
  element by element (the field's `[Quantize]` and `[NetEntity]` apply to each), a nested struct with a non-public field
  travels as raw bytes (a top-level component still needs public fields), and a double is quantized as a double
  (`Quantize.DoubleToBits` / `BitsToDouble`). `Quantize.FloatToBits` subtracted the range's minimum in float before
  widening, so on a wide range (-8192..8192 at 1/1024) a value came back up to 1.5 steps off; it works in double now.

- `DynamicFlowField.StartFlee` published from `Task.Run` chunk by chunk, so what an agent read depended on thread timing
  (8.5); it also sorted its chunks unstably on distance alone, and `Sample` (like `ChunkedFlowGrid.Sample`) made a delegate
  per call. Now (GTA-Like's P8 stand-in moved into the engine) `StartFlee(jobs, danger, radius, range, stamp)` is a
  deterministic mode: a snapshot of the streamed chunks within `range` (default 150 m) at the start, fixed orders (chunks by
  distance, then coordinates; in the refuge pass nearest refuge chunk, then nearest its cell), each pass run level by level
  on a `JobScheduler` (a level's chunks border none of each other, so the result is the one-at-a-time order's on any
  thread count), nothing visible until `TryTake` / `Take` at a tick the caller picks, a pure function of (danger, radius,
  range, snapshot). Per-chunk buffers and scratch are pooled, `FlowIntegrator.Integrate` takes a reusable `FlowQueue`
  (a radix heap, about 3x the `PriorityQueue`), and both `Sample`s blend through a struct: start, job and sampling allocate
  nothing once the pools have grown. The old `StartFlee(danger, radius)` is unchanged.
  (2026-11-30) The flee rules went back to the game: the engine keeps the mechanism as `DeterministicFlowField` with
  an `IFlowPlan` from the caller (passes, orders, prices and seeds, the kept results between passes), `spread` /
  `Advance` for a world with no helper thread; GTA-Like's `FleeField` / `FleePlan` hold the danger's price, the eight
  refuges and the fallback. The field came out bit for bit the same. `DynamicFlowField` is the task-based mode alone.
- `SimulationLoop` captured the whole registry every tick into dense snapshots (`StorageState<T>` held one
  `T[pages × 64]` per component, so every component type × every slot × the history: one GTA-Like run peaked at
  22.9 GB). Now snapshots are sparse: a `WorldState` keeps one `T[64]` buffer per page with owners per component (none
  for empty pages), taken from and given back to a `WorldStatePool` free list per component type; a `StateHistory`'s
  snapshots share one pool (`StateHistory.Pool`, or pass one in), so a warm ring allocates nothing per tick. The byte
  format of `Serialize` and the readers (`WorldState.Payload<T>`, which reads a page without owners as defaults) are
  unchanged; the live world's layout is untouched. `StateHistory` capacity 0 turns the history off (`Save` does nothing,
  lookups and `SimulationLoop.Rollback` fail), and `WorldHash.Compute(EcsWorld, SimulationRegistry)` hashes the live world
  bit for bit as a capture of it would hash (through `EcsWorld.LiveAliveWords`, `LiveVersions`, `LiveMembershipWords`,
  `LivePayload<T>`), so `SimulationLoop.HashCurrent` needs no snapshot. GTA-Like's busy scene: 2.48 ms a tick to 1.85
  on one thread with the history off; a ring of 64 of it holds about 290 MB.
- `JobScheduler` made a `Job` object (and its dependents list) on every `Schedule`, `ScheduleRange`, `Run`, `Combine` and
  filter `ScheduleParallel`, so every batch group cost a world with workers about 170 bytes a tick; job objects are
  pooled now and handles carry a version (a kept handle reads complete after its object is reused).
  `EntityCommandBuffer` playback made a sort delegate each time (64 bytes); cached. With both, a tick of batch groups
  and command buffers allocates nothing, and an `alloc` gate needs no allowance for jobs.
- A state-sync client's rollback history captured the predicted components of every ghost, and its values-only restore
  put a ghost's older received values back when the snapshot being applied did not mention it. A capture can be scoped
  to the entities owning one component (`EcsWorld.CaptureState(state, ids, scope)`, `StateHistory.Scope`): only those
  are captured, and a restore puts back only the entities in scope then (`RestoreState` refuses a scoped state).
- `LagCompensator` rewound every entity owning a tracked component (rounds in flight, vehicles); `Scope<T>()` limits a
  rewind to the entities owning any of the scope's components (characters).
