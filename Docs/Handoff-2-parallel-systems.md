# Handoff 2: parallel systems, the access trap, and the stress test on Codex_RTS

## Status

P0 to P6 are written and build in Release and `Checked`. **Nothing of them has been run**: no test, no benchmark, no
editor capture. How they work now is in `Docs/EcsFirstPlaybook.md` 8.1 and 8.2.

| Package | State | Open |
| --- | --- | --- |
| P0 benchmarks | written (`Tests/CodexEngine.Tests/PipelineBench.cs`, run with the filter `Bench`) | the baseline: run it on commit `496ba90` and on the head, same machine |
| P1 access by construction | done (`ComponentAccess`, `ComponentsReader<T>`, the helpers of `EcsSystem`) | `AccessTests`; numbers unchanged |
| P2 checked build | done (`AccessCheck.cs`, `Directory.Build.props`) | `AccessTrapTests` in `Checked`; what the checks cost |
| P3 stages | done (`EcsPipeline.Stages.cs`, `Jobs/StageEntry.cs`, `EcsJobSystem`, `SyncPointSystem`) | `StageTests` in both; `BenchStages`; numbers unchanged |
| P4 describe, shuffle, fuzz | done (`EcsPipeline.Describe.cs`, `.Shuffle.cs`, `Pipeline/PipelineStages.cs`) | the tests of both in `StageTests` |
| P5 editor | done (`PipelineRows`, `PipelineView`, `PipelineProfile`) | `PipelineEditorTests`; the captures |
| P6 engine systems | the physics and light systems declare through the helpers | a batched `MeshGatherSystem`: it needs its measurement first (20,000 objects, 0 and 4 threads); `SceneryGatherSystem` likewise |
| P7, P8, P9 | not started | they convert and measure a game |

Where it differs from the text below: `Declare().Read<Tag>()` stays allowed (`PhysicsBodies` is one), only the helpers
refuse a tag; `Sequential` concerns detached groups and job systems, so ordinary batch groups pay nothing for it;
`BodySampleSystem` declares and is not detached, since a game's batch systems share its group; ticking a tree node by node
equals the flat list only with a sync point where each node ends, and the test says so; the lines at sync points show in
the editor only for categories that have a detached or job system.

Of section 5: 1, 2, 4, 5, 6 and 8 were settled by reading, and 3 did not hold (a failure could be lost when its job had
finished, was replaced, or was not the first), which P1 mended in `JobDependencies`. 7 is open with the benchmark; 9
belongs to P7.

A work order for an implementing agent. Read section 0 and section 2 (the model) whole before any code: most of the
ways to get this wrong are ruled out there, not in the packages.

Written 2026-12-19 against engine commit `8aa4c13`. **It needs steps 1 to 3 of
`Docs/Handoff-1-pipeline-frame-scenes.md` (the pipeline tree, order rules, the `Draw` category, the editor's tree
view) to be finished first.** Names from that handoff are used here as if they exist.

Contents: 0 ground rules, 1 what exists, 2 the model, 3 packages P0 to P9, 4 the stress test on Codex_RTS, 5 facts to
verify first, 6 order and sizes, 7 what to report.

## 0. Ground rules

Section 0 of handoff 1 applies whole (where you work, build and test commands, the seven rules). On top of it:

1. **The goal in one sentence:** a game that declares nothing runs the instructions it runs today; a game that
   declares what its systems touch gets them spread over the threads, with results that are bit-for-bit those of one
   thread.
2. **Release builds gain no instruction on a component access, a world call or a service lookup.** Everything that
   checks lives under the symbol `CODEX_ACCESS_CHECKS` (P2). The only cost a game that opted out may see is a field
   or two more on a registration.
3. **Nothing here may make a result depend on timing or thread count.** Placement (which thread, inline or not) may
   use measured time, because placement never changes a result (2.1). Sync points may not (2.2).
4. **Do not rewrite `JobScheduler`.** Its workers already take batches of any ready job from one queue, wait by
   helping, and carry a job's failure to whoever completes it (section 1). Change it only where a package says.
5. **Measure before and after.** P0 records numbers on this machine before any change; every later package repeats
   them. A change that makes the opted-out case slower is not done. A parallel form that saves nothing is reverted
   (MassFrontier's own rule 7, `Docs/EcsPortPlan.md`).
6. Section 4 works in the MassFrontier checkout (remote `Codex_RTS`). It is the one place this handoff changes a
   game. Commit or push nothing there, and do not move its `Engine` pointer in a commit, unless the user asks.
7. A run longer than ten minutes: say why it is long and offer the user shorter variants first.

## 1. What exists

Read these files whole before P1: `CodexECS/EcsPipeline.cs`, `CodexECS/EcsBatchSystem.cs`, `CodexECS/EcsSystem.cs`,
`CodexECS/EcsWorld.Jobs.cs`, `CodexECS/Jobs/JobDependencies.cs`, `CodexECS/Jobs/JobScheduler.cs`,
`CodexECS/Jobs/FilterJobs.cs`, `CodexECS/Jobs/EntityCommandBuffer.cs`, and section 8 of `Docs/EcsFirstPlaybook.md`.

| Thing | Fact |
| --- | --- |
| Plain system, no `Declare()` | a sync point: `world.Sync()` runs before it when anything is pending, then `Tick` on the calling thread |
| Plain system with `Declare()` | no sync; the pipeline sets `Dependency = world.Dependencies.Get(access)` before `Tick` and records the handle the system leaves in `Dependency` after it. The system calls `CompleteDependency()` before it touches those components itself (`PhysicsStepSystem`, `LightFlashSystem`) |
| Batch group | neighbouring `EcsBatchSystem`s; `TickBatchGroup` syncs first when needed; `BatchGroup.Run`: `Begin` of each on the calling thread, the batches (`pages / PagesPerBatch` of the first member) inline when `world.Jobs == null` or there is one batch, else `Jobs.ScheduleRange(...).Complete()`, then `world.Sync()`, then `End` of each. A batch is carried through every member in order |
| `world.Sync()` | `Dependencies.CompleteAll()`, then plays back the command buffers **in the order they were taken** (`CreateCommandBuffer`), each sorted by key |
| `ComponentAccess` | `Read<T>()`, `Write<T>()`, `ConflictsWith`; type ids are component ids (`ComponentMeta<T>.Id`); a type never added to an entity may stand for a shared thing (`PhysicsBodies`) |
| `JobDependencies` | per type the last writer and the readers since; `Get(access)` is the handle a new job must wait for, `Add(access, handle)` records it; `Track` for jobs that walk storage |
| `JobScheduler` | `Schedule(Action, dependsOn)`, `ScheduleRange(count, minimumPerBatch, body, dependsOn, ...)`, `Combine`; one `_ready` list under one gate; `Work` -> `Take` -> `RunBatches` claims batches with `Interlocked.Increment`; `Complete(handle)` runs the job's own batches, then whatever is queued, and waits only when nothing is; a failure is kept and rethrown by `Complete`; `CurrentThreadIndex` |
| `ComponentsPool<T>` | `ref T this[int id]`: one writable reference for reads and writes alike |
| Filters | `foreach (int id in filter)` and `FilterRows` enumerators call `world.Lock()` / `Unlock()` (a plain `_lockCounter++`) and take a pooled iterator: **owning thread only**. `EcsFilter.Batch` (`filter.All`, a batch given to `Run`) has a struct enumerator that locks nothing: safe on any thread |
| Services | `world.Service<T>()`: an array lookup by a per-type index; set once at setup |
| Who declares today | the engine's `PhysicsStepSystem` and `LightFlashSystem`. GTA-Like: 128 plain and 21 batch systems, none declares. MassFrontier: 79 plain systems, none declares, no batch system outside its checks; its parallel work is `world.Jobs.ScheduleRange(...).Complete()` inside five plain systems |

## 2. The model

### 2.1 The rule

**With the same list and the same declarations, the world after a tick is bit-for-bit the same with no worker, one
or sixteen, on every run. It is the result of running the list in order on one thread.**

Everything below follows from it. When a choice is not covered, pick what keeps this sentence true.

### 2.2 Sync points and stages

A **sync point** is a place in the list where every job is finished and every recorded command is applied. Sync
points are fixed **by the list and the declarations alone**: before each exclusive entry, before and after a batch
group that is not detached, and at the end of the category (or of the node, for `Tick(group, node)`).

A **stage** is the run of entries between two sync points. Inside a stage:

- no entity is created or deleted and no component is added or removed (commands wait for the sync point);
- so every filter has the same members for the whole stage, and gating gives the same answer whenever it is asked;
- component values change only through writes that were declared.

With no scheduler (`world.Jobs == null`) the same sync points apply and the entries of a stage run in list order on
the calling thread. That run is the definition of the right answer.

### 2.3 Kinds of entries

| Kind | How a system says so | Where it runs | Sync point | Status |
| --- | --- | --- | --- | --- |
| exclusive | plain `EcsSystem`, no `Declare()` | calling thread, in turn | before it | as today |
| in turn | plain `EcsSystem` with `Declare()` | calling thread, in turn, beside jobs it does not conflict with | none | as today |
| batch group | neighbouring `EcsBatchSystem`s | batches on every thread, the caller waits | before and after | as today |
| detached batch group | every member declares its access and `.Detached()` | `Begin`, the batches and `End` are jobs that start after what they conflict with; the caller walks on | none | **new** |
| job system | derives from `EcsJobSystem` | one job on any thread, after what it conflicts with | none | **new** |

Workers run only batch-shaped code: `EcsBatchSystem.Begin` / `Run` / `End` of a detached group, and
`EcsJobSystem.Run`. A plain system never moves to a worker: its `foreach` loops lock the world and pool iterators
without atomics, and making those atomic would tax every game. This is the answer to "workers take batches whatever
system they come from": every unit of work a worker can take is a batch of a detached group or a job system's
single batch, and one queue holds them all.

### 2.4 Conflicts

Each entry has an **effective access**: what it reads and what it writes.

| Source | Counts as |
| --- | --- |
| `Declare().Read<T>()` / `Write<T>()` (and the `Read<T>` / `Write<T>` helpers of P1) | read / write of component `T` |
| `ReadService<T>` / `WriteService<T>`, `ReadResource<T>` / `WriteResource<T>` (P1) | read / write of resource `T` |
| `Order().Needs<M>()` (handoff 1) | read of resource `M` |
| `Order().Makes<M>()`, `Ends<M>()` | write of resource `M` |
| the system itself | write of resource *its own type* |
| `Order().After<S>()`, `Before<S>()` | write of resource `S` |
| a detached group | the union of its members' |

Two entries **conflict** when one writes what the other reads or writes. Of two that conflict, the earlier in the
list finishes before the later starts. Entries that do not conflict may overlap in any way. Nothing else orders
work. The engine never infers access from code and never reorders the list.

Component **membership** (`Has`, tags, which entities a filter holds) needs no declaration: it cannot change inside
a stage.

### 2.5 Commands

A detached group or a job system gets its command buffer from the pipeline, taken on the calling thread at the
entry's turn. Buffers are played back at the next sync point in the order taken, which is list order, each sorted
by key as today (key = the entity's id or the batch index, one batch per key: playbook 8.5).

**The one change of meaning a system accepts by detaching:** it does not see commands recorded earlier in its
stage, and what it records is applied at the stage's end, not right after it. A system that needs the earlier
commands stays not detached, or the list gets a `SyncPointSystem` (P3) before it.

### 2.6 Placement

Where an entry of a stage runs is the pipeline's choice and may differ from tick to tick:

- **inline**: the calling thread completes the entry's dependency handle (helping run queued work while it waits)
  and runs the entry itself;
- **scheduled**: the entry becomes jobs that depend on that handle.

Inline when: there is no scheduler; `pipeline.Sequential` or the entry's node is `Sequential`; or the entry is
small: a job system, or a detached group of one batch, whose smoothed run time is under `pipeline.InlineBelow`
(default 20 microseconds; measured only for these two kinds). A detached group of two batches or more is always
scheduled. Placement never changes a result, so using measured time here is allowed (0.3).

### 2.7 What stays on the calling thread

Plain systems; every entry of the `Draw` category (GPU, window and UI calls); anything that calls
`world.Add` / `Remove` / `Delete` / `Create` directly. `PipelineAsset.Build` refuses a detached or job system listed
under `Draw`.

### 2.8 What this is not

- No moving of plain systems to workers, no automatic batching of a `foreach`.
- No conflict finer than a component type (not per entity, not per filter).
- No two categories at once, and no tick overlapping a frame.
- No ordering by the engine: the list is the order; the graph only says what may overlap.

### 2.9 What a game does to win

1. Per-entity work becomes `EcsBatchSystem`s (playbook 8.2), cross-entity effects are split into a parallel
   "decide" and an ordered "apply" (playbook 9).
2. Those systems declare what they touch through the helpers of P1 and say `.Detached()`.
3. The systems between them in the list declare too, even the cheap ones, so no exclusive entry cuts the stage.
4. `Checked` build and the shuffle (P2, P4) prove the declarations; `Describe` (P4) shows what waits for what and
   the best time the list could reach.

## 3. Packages

### P0. Numbers before anything changes

1. Add `Tests/CodexEngine.Tests/PipelineBench.cs`: tests named `Bench...` that print, each the median of 9 runs:
   - 200 exclusive systems that do nothing, 20,000 ticks: nanoseconds a tick;
   - `pool[id].Value++` over 1,000,000 entities through a cached `ComponentsPool<T>`: nanoseconds an access;
   - `foreach (int id in filter)` over the same: nanoseconds an entity;
   - a batch group of 4 systems over 200,000 entities with no scheduler and with 4 threads: microseconds a tick;
   - 10,000,000 `world.Service<T>()` calls: nanoseconds a call.
2. Run it in Release at the commit you start from. Keep the output: it is the baseline every later package is held
   to (within 2%).
3. `Bench` tests are not part of an unfiltered test run: have the runner skip names starting with `Bench` unless the
   filter names them.

### P1. Access by construction

A declaration that is written apart from the code it describes drifts. So a system gets the thing it reads or writes
**from** its declaration.

Files: new `CodexECS/Collections/ComponentsReader.cs`; `CodexECS/Jobs/JobDependencies.cs`; `CodexECS/EcsSystem.cs`;
`CodexECS/EcsPipeline.cs`.

```csharp
public readonly struct ComponentsReader<T>             // the read half of a pool
{
    public ref readonly T this[int id] { get; }        // release: the same code as ComponentsPool<T>'s indexer
    public bool Has(int id);
}
// ComponentsPool<T>:  public ComponentsReader<T> AsReader();
// EcsWorld:           public ComponentsReader<T> GetComponentsReader<T>();

// ComponentAccess
public ComponentAccess ReadResource<T>();              // a resource is any type used as a name: a service, a mark, a system
public ComponentAccess WriteResource<T>();
public ComponentAccess ReadResource(Type type); public ComponentAccess WriteResource(Type type);
public ComponentAccess Detached();                     // P3 gives it meaning

// EcsSystem (the base has no world field, so the world is passed)
protected ComponentsReader<T> Read<T>(EcsWorld world);                  // Declare().Read<T>() and the reader
protected ComponentsPool<T> Write<T>(EcsWorld world);                   // Declare().Write<T>() and the pool
protected T ReadService<T>(EcsWorld world) where T : class;             // Declare().ReadResource<T>() and world.Service<T>()
protected T WriteService<T>(EcsWorld world) where T : class;
```

1. Resources have **their own id space** (`ResourceIds.Of(Type)`, a locked dictionary used at construction only).
   Do not give marks, services and system types component ids: more component ids make every mask longer, which
   would tax games that never use this. `JobDependencies` gets a second set of tables for them (writer, readers,
   touched), with `Get`, `Add`, `CompleteAll` and `Any` covering both; `ConflictsWith` too. The existing
   `Read<T>()` on a non-component type keeps working as it does.
2. `Registration` gains `Effective`: a `ComponentAccess` built once when the system is registered, per the table of
   2.4 (the system's `Access` and `Ordering` are both set by then: `Register` constructs the system). Null for a
   system that declares nothing. The pipeline passes `Effective`, not `Access`, to `Dependencies.Get` / `Add`.
   This only adds waiting, so in-turn systems stay correct.
3. Tags hold no data: there is nothing to declare for them. `Read<T>` / `Write<T>` on a tag type throws with a
   message that says so.
4. Nothing is scheduled differently in this package.

Tests (`AccessTests.cs`): a reader and the pool give the same address; component and resource conflicts
(read/read no, read/write yes, write/write yes); `Effective` holds the marks, the own type and the `After` targets;
two in-turn systems related only by a mark now wait for each other (the second one's `Dependency` is the first
one's job); P0 numbers unchanged.

### P2. The checked build: a trap for undeclared access

**This package comes before anything runs in parallel.** A declaration that leaves something out gives a race that
shows up once a week on one machine. The trap turns it into an exception with a name in it, on one thread, on the
first tick that touches the thing.

#### P2.1 How it is built

1. New `Directory.Build.props` in the engine's root:
   - when `'$(Configuration)' == 'Checked'` or `'$(CodexAccessChecks)' == 'true'`: add `CODEX_ACCESS_CHECKS` to
     `DefineConstants`;
   - when `'$(Configuration)' == 'Checked'`: `Optimize` true.
   A game builds with `-c Checked`; the property reaches the engine projects it references, and `bin/Checked` and
   `obj/Checked` keep it apart from Release. Check that this file changes nothing for a Release or Debug build of
   the three games (diff the compiler command line in a binary log, or the produced assemblies' sizes).
2. Every line of the trap is inside `#if CODEX_ACCESS_CHECKS`. In Release the types of P2.2 do not exist.

#### P2.2 What it knows

```csharp
#if CODEX_ACCESS_CHECKS
internal sealed class AccessScope                      // what the code now running on this thread may touch
{
    public EcsSystem System; public ComponentAccess Access;     // Access: the entry's effective access
    public ScopeKind Kind;                              // InTurn, Batch (a batch of a group), GroupEdge (Begin or End), Job
    public int FirstId, EndId;                          // Batch: the entity ids of this batch
    public ComponentAccess GroupWrites;                 // Batch: what any member of the group writes
    [ThreadStatic] public static AccessScope Current;   // null: unrestricted (setup code, an exclusive system, a game's own loop)
}
#endif
public sealed class EcsAccessException : EcsException   // exists in every build; thrown only in a checked one
{
    public Type System { get; } public Type Subject { get; } public AccessProblem Problem { get; }
}
```

The scope is set and put back (**save the previous value and restore it**, never set null) around:

- an in-turn system's `Tick` (pipeline);
- each batch of a batch group, with its id range, and the group's `Begin` and `End` (`BatchGroup`), for every
  group whose members all declare, detached or not;
- an `EcsJobSystem.Run`;
- a job's body in `JobScheduler.RunBatches`: a job remembers the scope of the thread that scheduled it and runs
  under it, so a `ScheduleRange` inside a system's `Tick` is checked as that system.

Save and restore matters: a thread that waits in `Complete` runs other jobs' batches in the middle of a system.

An exclusive system and a batch group with a member that declares nothing run with no scope, as today.

#### P2.3 What it throws on

Each message names the system, the component or resource, the entity where there is one, and what to write instead.

| # | Inside a scope, this | Throws unless |
| --- | --- | --- |
| 1 | `pool[id]`, `pool.Get(id)`, `world.Get<T>(id)` (a writable reference) | the access writes `T` |
| 2 | `reader[id]` | the access reads or writes `T` |
| 3 | `FilterRows` enumeration | the access writes every type of the row (a row hands out writable references) |
| 4 | a writable reference to `T` of an entity outside the batch's ids (`Batch` scope) | never allowed: "writes another entity's T from a batch; record a command or do it in End" |
| 5 | `reader[id]` of an entity outside the batch's ids, for a `T` in `GroupWrites` | never allowed: another batch may be writing it |
| 6 | `world.Add` / `Remove` / `TryAdd` / `TryRemove` / `Delete` / `Create...` / `RemoveAll` / `GetOrAddComponent` / the `Multiple` family / `SetParent` and the other hierarchy changes | never allowed in a scope: "record it in a command buffer" |
| 7 | `world.Lock()` (so: `foreach` over a filter or rows) in a `Batch`, `GroupEdge` or `Job` scope | never allowed, also when the entry happens to run inline: "iterate with filter.All" |
| 8 | `world.CreateCommandBuffer()` in a `Batch`, `GroupEdge` or `Job` scope | never allowed: "use the buffer given to Run" |
| 9 | `world.Service<T>()` / `TryService<T>()` | the access reads or writes resource `T` |
| 10 | an in-turn system touching a declared component while its `Dependency` is unfinished | "call CompleteDependency() first" |

Also, when a system is registered in a checked build: record which services its constructor took with
`world.Service<T>()` (the same way `Register` already catches filters through `World.FilterResolved`). A detached
or job system that took one it did not declare fails registration: "takes SpatialIndex with world.Service: use
ReadService or WriteService". For an in-turn system it is a line in `pipeline.AccessWarnings`.

What it does not see, to be written into the playbook: what a system does to a service object's own fields (a
`ReadService` is a promise), static fields, a helper object shared by two systems. P4's shuffle is the net for
those.

#### P2.4 Done when

`AccessTrapTests.cs` (compiled under the symbol; run with `dotnet run -c Checked -- AccessTrap`):

- one test per row of the table and one for the registration rule: each throws `EcsAccessException` with the
  expected `System`, `Subject` and `Problem`, with no scheduler **and** with 4 threads (on a worker the failure
  must reach the caller of `Tick` through the sync point);
- one test per allowed thing that does not throw: own-entity writes in a batch; a reader on other entities for a
  type nobody in the group writes; `Has` and tags anywhere; commands through the given buffer; `filter.All` in a
  job system; a nested `ScheduleRange` that stays inside the declaration; code outside any pipeline;
- a nested job that leaves the declaration throws, naming the system that scheduled it;
- the whole existing test suite passes in `Checked`;
- P0 numbers in Release unchanged; and in the report, how much slower `Checked` is on the same benchmarks
  (expected: a few times; it is not a goal).

### P3. Detached groups and job systems

Files: `CodexECS/EcsPipeline.cs`, `CodexECS/EcsBatchSystem.cs`, new `CodexECS/EcsJobSystem.cs`, new
`CodexECS/Pipeline/SyncPointSystem.cs`, `CodexECS/Pipeline/PipelineAsset.cs`.

```csharp
/// <summary>A system whose tick is one job: it runs on whichever thread is free, after the entries it conflicts with.</summary>
public abstract class EcsJobSystem : EcsSystem
{
    /// <summary>Any thread. Iterate filters with filter.All; change structure only through commands.</summary>
    protected abstract void Run(EntityCommandBuffer commands);
    public sealed override void Tick(EcsWorld world);   // outside a pipeline: Run with a buffer taken here
}

[System(/* every category */)]
public sealed class SyncPointSystem : EcsSystem { }     // declares nothing and does nothing: the pipeline syncs before it

// EcsPipeline<TGroup>
public bool Sequential { get; set; }                    // every entry inline; sync points unchanged
public long InlineBelow { get; set; }                   // Stopwatch ticks; default 20 microseconds; 0: schedule whatever can be
// Node:  public bool Sequential { get; set; }          // PipelineEntry.Sequential for a group, written only when true
```

1. **Kinds** are worked out once per group, when its list last changed (a dirty flag set by `Register`), not per
   tick: exclusive, in turn, batch, detached batch, job. A batch system is detached when it declares access with
   `.Detached()`. Registration fails, naming the system, for: a detached batch system with no `Read`/`Write` at
   all and no resource (nothing declared is almost surely a mistake: allow it only with `Declare().Detached()`
   plus an explicit `.Nothing()`); an `EcsJobSystem` that did not call `Declare()`.
2. **Detached groups** are found by the same neighbour rule as today's groups (read `TickBatchGroup`: same
   `JoinsGroup` handling), among detached members only. A detached and a non-detached neighbour never share a
   group. Each static group gets **its own runner object** and its union access, made when kinds are worked out:
   two detached groups can be in flight at once, so the pipeline's single `_batchGroup` cannot serve them.
3. **The tick.** Keep today's loop as it is for a group with no detached and no job entry (one bool per group
   chooses; in that case not one new instruction runs per system). For the others, a second loop that differs only
   in these branches:
   - detached group: gather its members that are active, not paused and gated in (gating is asked now, on the
     calling thread); none: skip. Take a command buffer. `deps = world.Dependencies.Get(union)`. Inline (2.6):
     `deps.Complete()`, then `Begin` of each, the batches in order, `End` of each, on this thread. Scheduled: up to
     three jobs chained after `deps`: `Begin` of each member in order (one job; skip it when no member overrides
     `Begin`), the batches (`ScheduleRange`, as `BatchGroup.Run` calls it), `End` of each in order (one job; skip
     when none overrides `End`). `world.Dependencies.Add(union, last handle)`. **No `world.Sync()` and no
     `world.Lock()`**: neither is safe off the owning thread, and 2.2 makes both unnecessary.
   - job system: the same with one job, or inline.
   - everything else: exactly today's code. An exclusive entry and a non-detached batch group still sync first.
   - the group's end: `world.Sync()` as today. It completes what is in flight and plays the buffers back.
4. A member whose `Begin` returns false takes no part in the batches or `End`, as today; since `Begin` may now run
   as a job, the batches read that answer when they start, not when they are scheduled.
5. `world.PageCount` and the batch count are read at the entry's turn: they cannot change inside a stage, and the
   batch count never depends on the thread count.
6. **Failures.** A job that throws is rethrown by the sync point that completes it. Entries after it in the stage
   may have run. That is today's behaviour for jobs; state it in the doc comment of `Tick`.
7. **Profile.** Each member's time is added inside its jobs (each registration is written by its own jobs only;
   the per-member batch time needs the atomic add the group already uses, check how `_spent` is kept).
   `SystemTicked` for a detached or job entry is raised on the calling thread at the next sync point, in list
   order. The smoothed time of 2.6 is an exponential average (weight 1/8) of the entry's last run, kept on the
   registration, updated only for small detached and job entries.
8. `PipelineAsset.Build` refuses a detached or job system under `Draw`. `PipelineOrder` gains the same as an error
   for the editor.
9. Nothing allocates once warm: cached delegates for the three job bodies per runner, pooled jobs (the scheduler
   pools them), buffers from the world's pool.

Tests (`StageTests.cs`). Build pipelines from synthetic systems: each is exclusive, in turn, batch, detached batch
or job, with random declared reads and writes over 6 component types and 2 services, doing integer arithmetic that
depends on order (`c.Value = c.Value * 31 + other.Value + index`), some recording adds, removes and creates with the
entity's id as key. 20,000 entities, 50 ticks, a hash over every pool after each tick.

- 30 random pipelines: the hash of every tick is equal for: no scheduler; `Sequential`; 1, 2, 4, 8 threads with
  `InlineBelow = 0`; 4 threads with the default `InlineBelow`. In Release and in `Checked`.
- the same list wrapped in random groups (handoff 1's tree): equal; `Tick(group, node)` per node in order: equal.
- a pipeline with no detached and no job entry takes the old loop (assert by a counter compiled only in tests).
- a detached system whose filter is empty is not run; one whose `Begin` returns false runs no batch and no `End`.
- a detached system does not see a command recorded earlier in its stage, and sees it with a `SyncPointSystem`
  between, with any thread count.
- a batch that throws on a worker: `Tick` throws that exception.
- 2,000 ticks at 4 threads allocate nothing once warm (`GC.GetTotalAllocatedBytes(true)`).
- P0 numbers unchanged; and a new `Bench`: 40 small job systems on disjoint components, and 8 detached groups of
  50,000 entities each on disjoint components, with 0 and 4 threads, against the same systems not detached.

### P4. Describe, shuffle, fuzz

Files: `CodexECS/EcsPipeline.cs` (or a new partial `EcsPipeline.Describe.cs`), `CodexECS/Jobs/JobScheduler.cs`.

1. **`pipeline.Describe(TextWriter)`**: works on any pipeline, hand-built ones included (MassFrontier's), because
   it reads the constructed systems. For each group, each entry in order: index, tree path, system, kind, the
   entries it waits for with the component or resource that causes each, and its stage number; each sync point as a
   line saying why it is one ("exclusive: declares nothing", "batch group not detached: MoveSystem"). With
   `Profile` on, also: mean microseconds a run, share of the group's time, time waited at sync points, and per
   stage and per group:
   - the serial time (sum of the entries);
   - the **critical path**: the longest chain of entries that wait for each other, by their mean times (a batch
     group counts with its measured wall time);
   - "with unlimited threads this cannot run faster than X; it runs in Y now".
   This number says whether more declarations can help before anyone writes them.
2. **`pipeline.ShuffleSeed`** (0: off). It acts only on inline runs (no scheduler, or `Sequential`), so it is
   single-threaded and repeats exactly for a seed and a tick number:
   - a detached or job entry is held back and run at the last moment allowed: just before the first later entry
     that conflicts with it, or at the sync point;
   - entries held together run in a seeded random order that respects their conflicts (pick at random among those
     whose earlier conflicting held entries are done);
   - the batches of a detached group run in a seeded random order.
   If the declarations are complete, every seed gives the hash of the plain order. A missing one shows as a
   different hash, on one thread, the same way every time: bisect by seed, tick and stage.
3. **`JobScheduler.FuzzSeed`** (`CODEX_ACCESS_CHECKS` only): `TakeLocked` picks a pseudo-random ready job in place
   of the first, and a worker yields at random before claiming a batch. For soak runs with real threads.

Tests: 30 correct random pipelines of P3 give one hash for 50 seeds; a pipeline with a planted fault the trap
cannot see (two job systems that share a counter in a service one of them took with `ReadService`) gives at least
two different hashes within 20 seeds; `Describe` on a small hand-made pipeline equals an expected text.

### P5. The editor shows stages

Files: `Editor/PipelineCatalog.cs`, `Editor/PipelineView.cs`, `Editor/Program.cs`. The editor constructs no system,
so it works from compiled code, as it does for filters and (handoff 1) order marks.

1. `PipelineCatalog` learns: the calls of P1 (`Read<T>`, `Write<T>`, `ReadService<T>`, `WriteService<T>`,
   `ReadResource<T>`, `WriteResource<T>`), `Detached()`, and a base type of `EcsJobSystem`. With the marks it builds
   each entry's effective access and kind by the rules of 2.3 and 2.4.
2. `PipelineView`: a line across the list at every sync point with its reason; a kind word on each row; in the
   selected system's panel `WAITS FOR` (entry and cause) and `RUNS BESIDE` (the entries of its stage it does not
   conflict with).
3. A static cross-check, amber, never an error: a declaring system whose compiled code sets, adds or removes a
   component (`ComponentUse.Sets` / `Adds` / `Removes`, which the catalog already finds) that its declaration does
   not write: "sets Health, declares no Write<Health> (found in compiled code; helper methods are not followed)".
4. `--check-pipelines` (handoff 1) prints these warnings too.
5. `EcsPipeline.ExportProfile(path)` writes the per-system mean times as JSON; the editor's `--profile <file>`
   shows them on the rows with the critical path of each stage marked.

Done when: captures of a pipeline with two stages, a detached group and a planted undeclared write are in the
report.

### P6. The engine's own systems

Small, and only where a number supports it:

1. `BodySampleSystem` (`Runtime/Physics/PhysicsSystems.cs`, a batch system): declare what it reads and writes
   through P1's helpers. Detach it only if its `Run` and `End` meet 2.5 and the trap agrees.
2. Handoff 1's `MeshGatherSystem`: a batch system that culls into per-thread lists and merges them in `End` in
   batch order (the draw lists must come out in the same order for any thread count); measure on the 20,000-object
   scene of handoff 1's D3 with 0 and 4 threads.
3. `TransformSystem`, `CameraSystem`, every `FramePass`: leave as they are.
4. Update `Docs/EcsFirstPlaybook.md` section 8 (the kinds, the helpers, `Checked`, the shuffle, what the trap does
   not see), `README.md`, `Docs/Editor.md`, and the row for sync points and declared access in
   `Docs/Modularity.md` 4.1: `ComponentsReader<T>` and the trap's hooks in the pools are part of what a second ECS
   core must provide.

### P9. Only if the numbers ask for it

Do not build these on a guess. Propose one, with the numbers, when section 4 shows the need:

- **Fusing across entries.** A detached group may take in the members of a later detached group of the same stage
  when no entry between them conflicts with those members: each batch then goes through all of them in one pass
  over memory. It is correct under the same contract that lets neighbours fuse today (trap rows 4 and 5). Worth it
  when `Describe` shows two heavy groups over the same entities in one stage.
- **The scheduler's queue.** One list under one gate. Worth a per-thread queue only when a profile shows the gate
  itself (many tiny ready jobs).

## 4. The stress test on Codex_RTS

MassFrontier (remote `Codex_RTS`) is an integer, lockstep, ECS-first RTS: the right
game to break this on, since a single differing bit fails its gates. Facts below were read on 2026-12-19; check
them.

### 4.1 What is there

| Thing | Fact |
| --- | --- |
| Engine pin | `Engine` at `9491d9a`, 13 commits behind `8aa4c13` (prefabs, the editor, particles: none in `CodexECS`' tick path) |
| Pipeline | built by hand: `Game/Systems/MatchPipeline.cs`, `Build(world, extendFixedUpdate)`: 79 systems in `FixedUpdate`, 2 in `LateFixedUpdate`, all plain, none declares |
| World | `Game/Setup/MatchWorld.cs`: `MatchWorld.Create(Scenario scenario, int workers, extendFixedUpdate)`; 0 workers leaves `World.Jobs` null; 35 services set there |
| Parallel today | `world.Jobs.ScheduleRange(...).Complete()` inside `CombatSystem` (decide pass, per fighter), `SquadTravelSystem` (per router group), `VehicleDriveSystem`, `SightSystem` (team by band), `NavigationSystem` (engine jobs); per-thread scratch by `JobScheduler.CurrentThreadIndex` |
| Structure | systems call `world.Add` / `Remove` / `Delete` directly: 62 call sites in 24 system files; `EventClearSystem` deletes the last tick's event entities first every tick |
| Cross-entity writes | common and deliberate: combat's apply writes the target's `Health`; a squad's plan writes its members' `MemberTravel` inside the parallel jobs; `SightSystem` writes the team entity's `Exploration` |
| Shared bundles | `CombatRules.Of(world)`, `VisionRules.Of(world)`, `TeamRules.Of(world)`, `MovementContext`: objects that hold pools and filters for several systems |
| Checks | `.\Tools\Checks.ps1 [filter]` builds `Checks/MassFrontier.Checks.csproj` in Release and runs it (about 4 minutes unfiltered; `--list`; a filter is a package name or part of a check's name; `Long` checks run only when named) |
| Gates | `Checks/Gates/GateChecks.cs`: `gate-threads` steps one world with 0 workers and one with N through the same inputs and compares `WorldHash.Compute` every tick; `gate-alloc`, `gate-rollback`, `gate-events`, `gate-lockstep`. Every parallel system has a `threads` case in its package's checks |
| Numbers | `E12-perf` (long): large fight (12 against 12 squads) 1.15 / 1.02 / 0.75 / 0.59 ms a tick at 0 / 1 / 2 / 4 workers; skirmish 0.15 ms at any count; gate scene (281 squads, 660 units, 4,000 probes) 2.9 ms serial, 2.0 ms at 4 |
| Profile | only the engine's: `pipeline.Profile`, `ResetProfile()`, `Registration.ProfiledTicks` / `ProfiledSyncTicks`; used by `Checks/E12/PerformanceChecks.cs` |
| Making armies | `Spawning.SpawnSquad(SpawnContext ctx, int team, int blueprint, int x, int y, int members = 0, bool exact = false)` goes around the production caps; `E2CoreChecks.Populate(match, squads, salt)` scatters soldier squads; a squad is one squad entity and up to 20 unit entities; up to 10 teams; orders through `PlayerInput.TryAdd(Command...)`, 16 a team a tick (`PerformanceChecks.StepPushed` shows how) |
| Map | 257 by 257 heights at 2 m; 256 m playable |

### P7. Bring the game onto the new engine and build the stress scene

1. **The engine.** MassFrontier's `Engine` folder is its own checkout. The work of both handoffs must be a commit
   it can check out. Ask the user how: they commit the engine work and you fetch it from the local path
   (`git -C Engine fetch <GTA-Like checkout>/Engine main`, then check that commit out, detached), or another
   way they prefer. Do not push the engine and do not commit the new pointer.
2. Build and run `.\Tools\Checks.ps1` unfiltered. Fix what the 13 engine commits and handoff 1 broke in the game's
   code (list every fix in the report). **All of it green before any change of yours**: this is the first half of
   "loses nothing".
3. Run `E12-perf` and `gate` three times each on the old pin and on the new engine, game otherwise unchanged. The
   means must agree within the spread of the three runs. Report both tables. This is the second half.
4. Add a `-Checked` switch to `Tools/Checks.ps1` (builds the checks with `-c Checked` into their own folder). The
   game declares nothing yet, so the unfiltered run must pass in `Checked` too.
5. **The stress scene**: a new long check package `E13-stress` in `Checks/E13/` (pattern: `Checks/E12/`), built
   with `MatchWorld.Create`, armies made with `Spawning.SpawnSquad` over the playable area, teams facing each
   other, a script that sends attack-move orders at the enemy's ground every 30 ticks within the 16-commands cap.

   | Tier | Squads | Teams | Use |
   | --- | --- | --- | --- |
   | S | 300 | 2 | quick: runs in the ordinary gate time |
   | M | 1,000 | 4 | soak |
   | L | 3,000 | 4 | the measurement |
   | XL | as many as keep one serial tick under 50 ms | 8 | where it bends |

   The map is 256 m across: if a tier does not fit, say what the largest that fits is and use it; do not change
   the map in this package.
6. For a tier and a worker count the check prints: tick mean, median, 95th and 99th percentile and maximum over
   600 ticks after 100 of warm-up; bytes of garbage a tick (allocated and not kept, as the game's `gate-alloc`
   counts it); and `pipeline.Describe` with `Profile` on (P4): the per-system table and the critical path.
7. And it checks: the world hash of every tick at 1, 2, 4 and `ProcessorCount - 1` workers equals the hash at 0.

Done when: tier S passes inside the gate run; tiers M and L print their tables at 0, 1, 2, 4 and
`ProcessorCount - 1` workers with every hash equal; the tables are in your report. **This is the baseline.** It
also answers, before any conversion, where the time goes at scale and what the best reachable time is.

### P8. Convert, prove, measure

The order of work, for one system or one run of systems at a time:

1. **Pick from the baseline's table, not from a guess.** Take the systems that make up 80% of tier L's serial tick.
   Sort each into:

   | Shape | What to do |
   | --- | --- |
   | already runs a `ScheduleRange` inside (combat's decide, squad travel, vehicles, sight, navigation) | declare its access through P1's helpers so it becomes "in turn" and stops being a sync point; keep its jobs |
   | a loop over a filter that writes only the entity it is on | an `EcsBatchSystem`, declared, detached |
   | a loop that writes other entities | split: a batch system decides into a component of the entity it is on (or per-thread lists), an ordered step applies in a fixed order (playbook 9); the apply is the batch system's `End` or a job system |
   | order-dependent over everything, or mostly structural (`EventClearSystem`, spawning, deaths) | leave exclusive |

2. **Make stages.** An exclusive system between two converted ones is a sync point that keeps them apart. Look at
   `Describe`: for each run of the list that holds hot systems, declare the cheap ones between them too (in turn is
   enough), or move nothing and accept the cut. Three runs of the list to look at first, to be confirmed by the
   table: the per-unit effect systems (entries 20 to 36 of `FixedUpdate`: regeneration, poison, fear, lightning,
   stasis and their like: many small loops, likely over different components: the case stages are made for); the
   perception run (sight, veil, concealment, follow, squad think, tactical think, morale); the movement run (crowd
   reset to execute facing).
3. **Direct structural calls** inside a system you declare must become commands (trap row 6), with the entity's id
   as the key. Where the system relied on seeing its own change at once, it is not a candidate: leave it.
4. **The bundles** (`CombatRules`, `VisionRules`, `TeamRules`, `MovementContext`) hold raw pools. Give each a
   method that declares what it holds on a system's access (`rules.Declare(access, writes: ...)`), raw pools as
   writes; turn a pool into a `ComponentsReader<T>` where that write would serialize two hot systems for nothing.
   A bundle instance with its own scratch, shared by two systems that may overlap, is a resource: both
   `WriteResource` it.
5. **After each conversion**, in this order:
   - `.\Tools\Checks.ps1 -Checked <the system's package>` and `-Checked gate`: the trap is silent;
   - the system's own `threads` case and `gate-threads`: hashes equal;
   - stress tier S with `ShuffleSeed` 1 to 20 on no workers: one hash;
   - tier L at 0 and 4 workers: the time. **It saves nothing: revert it** and write down why.
6. **At the end**:
   - the unfiltered `Checks.ps1`, Release and `-Checked`: green;
   - tier L at every worker count, hashes equal; tier M for 20,000 ticks at 4 workers with `FuzzSeed` set, in
     `Checked`, against 0 workers: no differing tick (tell the user how long it will take before starting);
   - `gate-alloc` and the stress scene's garbage count: zero once warm;
   - `E12-perf` again: the small scenes are not slower than in P7 (the skirmish is the "games that do not need it"
     case inside this game: 0.15 ms must stay 0.15 ms).

Report: for each tier and worker count, the tick times before (P7) and after; the speed-up; the per-system table
before and after; the critical path's bound and how close the result came; every conversion kept and every one
reverted with its numbers; what stayed exclusive and why. Give the numbers as they are: if the gain is small,
`Describe`'s bound says whether the list or the engine is the limit, and that is the finding.

## 5. Facts to verify first

| # | Fact assumed | Package | If false |
| --- | --- | --- | --- |
| 1 | `ScheduleRange`'s jobs can depend on a handle and be depended on, and `Schedule(Action, dependsOn)` adds no garbage with a cached delegate | P3 | say what allocates; pool it |
| 2 | `Complete` on a worker thread helps as it does on the owning thread (a job system may schedule and complete its own jobs) | P3 | forbid nested jobs in job systems and trap it |
| 3 | A job's exception reaches `world.Sync()` through `Dependencies.CompleteAll()` | P2, P3 | carry it there |
| 4 | `BatchGroup` keeps per-member times safely across threads | P3 | make it so |
| 5 | Nothing in the three games calls `world.Lock()`, `Service<T>()` or a pool indexer from a job in a way the trap would misread when no system declares (it must be silent for them) | P2 | scope the check to what broke |
| 6 | `Directory.Build.props` in the engine's root reaches the engine projects when a game references them, and the games have none of their own that would shadow it | P2 | import it from each engine project |
| 7 | The readers' indexer compiles to the pool's indexer in Release (compare the P0 access benchmark through a reader) | P1 | mark it for inlining; look at the disassembly |
| 8 | Griefborn's `Verification/JobVerification.cs` is the only game code that uses `Declare()` | P1 | list the others; they must keep working |
| 9 | MassFrontier builds against the new engine with small fixes | P7 | report the breaks and stop before P7.5 |

## 6. Order and sizes

| Step | Package | Needs | Size |
| --- | --- | --- | --- |
| 0 | handoff 1, steps 1 to 3 | - | - |
| 1 | P0 | - | S |
| 2 | P1 | P0 | M |
| 3 | P2 | P1 | L |
| 4 | P3 | P2 | L |
| 5 | P4 | P3 | M |
| 6 | P7 | P4 (for `Describe`); the engine committed | M |
| 7 | P8 | P7 | L |
| 8 | P5, P6 | P3 (P5 also needs handoff 1's A5) | M |
| 9 | P9 | P8's numbers and the user's word | - |

Stop and report after each step. Steps 6 and 7 are the proof; steps 1 to 5 are not finished until step 6's baseline
shows the game unchanged.

## 7. What to report after each step

- What was built, with the files; the tests added and the runner's output in Release and in `Checked`.
- The P0 table next to the baseline.
- Public members whose signature or meaning changed and which game uses them.
- Each fact of section 5 you checked.
- For P7 and P8: the tables asked for there, every hash result, every revert.
- What you left out and why; what you deleted and what you kept.
