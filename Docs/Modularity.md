# Modularity: replacing a subsystem

A plan, not a description of built code. It says which parts of the engine can be replaced, how, and in what order
the seams should be tightened. Built so far: the order rules of 5.2 (`CodexECS/Pipeline/PipelineOrder.cs`) and the
`Draw` category, both shown by the editor and checked by `CodexEditor.exe --check-pipelines`.

Measured at engine commit `8aa4c13` and on GTA-Like as of 2026-12-19 (535 files in `Game/`, 151 in `Client/`).
Check a name still exists before relying on it at a later commit.

Contents: 1 what "modular" means here, 2 the engine today, 3 the seams, 4 swapping the ECS, 5 rendering,
6 the other subsystems, 7 work packages, 8 what not to do, 9 open decisions.

Work orders written from this note: `Docs/Handoff-1-pipeline-frame-scenes.md` (M1, M7, M9 and M10 as its packages E2.3,
B1 to B3, B4 and A3; it also makes a pipeline a tree, so the stock frame is a group named `Frame` inside the `Draw`
list) and `Docs/Handoff-2-parallel-systems.md` (parallel systems; it adds to guarantee G8). Where a handoff and this
note differ, the handoff is the later word.

## 1. What "modular" means here

A subsystem is replaceable when a second implementation can be built and chosen **at compile time** without editing
game code. The engine already has three mechanisms for this, and the plan uses only these:

| Mechanism | How a replacement is chosen | Precedent |
| --- | --- | --- |
| Same public types, another assembly | the project reference | the Vulkan port: `Microsoft.Xna.Framework.*` kept its names, what sits under it changed (`Docs/Vulkan-port.md`) |
| Systems listed as data | an entry in a pipeline asset (`*.pipeline.json` or `PipelineAsset.Add<T>`) | `PhysicsStepSystem`, `BodySampleSystem` are ordinary entries |
| Services by type | `world.SetService<T>(obj)` at setup | `CollisionWorld`, `IPathfinder` |

Not used: an interface in front of every subsystem, or plug-ins loaded at run time. Reasons:

- Hot paths take components by `ref` from concrete pools and call concrete query methods (GTA-Like has 112 `Raycast`
  call sites and 151 files holding a `ComponentsPool<T>`). An interface call there cannot be inlined, and a generic
  method on an interface is slower still.
- An interface has to be the part every implementation shares, so the API shrinks to the weakest backend.
- Determinism is a property of one implementation. Two physics engines behind one interface give two different games.

So the contract of a subsystem is **its public types and what they guarantee**, written down and checked by tests.
An implementation is an assembly that passes those tests.

## 2. The engine today

| Project | Lines | Depends on | Used by a game's |
| --- | --- | --- | --- |
| `CodexECS` | 10,000 | nothing | simulation and client |
| `CodexNetworking` | 12,700 | `CodexECS` | simulation |
| `Runtime` (prefabs, physics, navigation, streaming, math) | 14,100 | `CodexECS`, Jolt (BRUTAL) | simulation |
| `Framework` (XNA-shaped API over Vulkan, SDL3, OpenAL) | 68,700 | BRUTAL bindings | client |
| `Rendering` | 5,800 | `Runtime`, `Framework` | client |
| `Devices` (input frames from the devices, the ECS side of sound) | 380 | `Runtime`, `Framework` | client |
| `Ui` (Gum) | 800 | `Runtime`, `Framework`, Gum | client |
| `Import` | 2,700 | `Runtime`, `Framework`, `Rendering` | nothing (tools and the editor use it; it loads a game's importers) |
| `Editor` | 3,300 | `Runtime`, `Framework`, `Rendering`, `Import` | nothing (it loads a game's assemblies) |

References go one way and there are no cycles. A game's simulation project references `Runtime` and
`CodexNetworking` only, so it cannot name a rendering or framework type; GTA-Like's `Game/` has no file that does.

## 3. The seams

"Leak" means a backend's type in a public signature, or a consumer that knows a backend's layout.

| Subsystem | Contract today | Leaks today | Replace by | Size |
| --- | --- | --- | --- | --- |
| ECS storage | `CodexECS` public types plus the guarantees of section 4 | networking reads page layout (`LivePayload<T>(id, page)`, `LiveAliveWords`, `LiveMembershipWords`, `LiveVersions`); the editor reads filters out of compiled systems by name | another assembly under the same names (section 4) | large |
| Physics backend | `CollisionWorld`, `RigidBody`, `Collider`, `CollisionNode`, `CharacterMotor`, `ShapeProbe`, `PreparedShape` (about 150 public members) | none (`PhysicsSurfaceTests` looks at every public member of `Runtime`) | another implementation of `Runtime/Physics` (9 files, 1,800 lines; Jolt is named in 7) | medium |
| GPU backend | the XNA-shaped API | none known | another `Framework/Vulkan` (10 files) and a shader compiler target | medium |
| Frame structure | none: a game composes the frame from `Rendering`'s parts | the parts take `GraphicsDevice`, `Effect`, `Texture2D` (about 60 public members across 12 files) | the game (section 5) | - |
| Audio backend | `SoundEffect`, `SoundEffectInstance` | none known | another `Framework/Audio/AudioDevice.cs` | small |
| UI | `UiHost`, `UiScreen` | Gum's runtime types reach presenters (`Visual<T>`, `Control<T>`) | another `Ui` project plus the game's presenters | medium |
| Pathfinding | `IPathfinder`, the navigation grids | none known | a service | small |
| Network transport | `IUdpSocket`, `SimulatedNetwork` | none known | a socket class | small |
| Replication | `ReplicationRegistry`, `StateSyncServer` / `Client`, generated serializers | tied to ECS state capture by design | not planned | - |
| Simulation behaviour | pipeline assets | none | an entry in the asset | none |

## 4. Swapping the ECS

The engine is ECS-first, so the question is not "ECS or something else" but "which ECS core". The candidates on hand
are the author's own (the sparse core, the inverted paged core the engine ships, `SegmentedEcs`) and outside ones
such as StaticEcs (`EcsCoreBenchmarks` compares them).

### 4.1 What a game depends on

GTA-Like's `Game/`, files naming each type: `EcsWorld` 312, `EcsFilter` 196, `ComponentsPool<T>` 151, `EcsSystem`
128, `Entity` 111, `IComponent` 92, `EntityCommandBuffer` 21, `EcsBatchSystem` 21, services 118.

The names are the small part. The playbook (`Docs/EcsFirstPlaybook.md`) relies on guarantees that are properties of
the storage, and game code is written against them:

| # | Guarantee | Where it is relied on |
| --- | --- | --- |
| G1 | An entity id is an `int` slot; `Entity` is a versioned handle to it | every component holding an `Entity`; client view tables indexed by id (playbook 12.3) |
| G2 | A `ref` into a pool stays valid while entities and components are added (storage never moves) | playbook 6.5; every system that holds a `ref` across an `Add` |
| G3 | Filters, rows and batches iterate in slot order | determinism (playbook 8.8), command buffer sort keys |
| G4 | `CreateConsecutive` gives neighbouring slots, and slot order is memory order in every pool | prefabs, tree walks (`Docs/Editor.md`), page loops |
| G5 | A page is 64 slots: `filter.Chunks()`, `pool.Page(c)`, `ChunkMath` kernels | page loops (GTA-Like 2 files; MassFrontier's `PageMath`) |
| G6 | A system whose constructor-built filters are all empty is not ticked | playbook 5.7: idle features cost nothing |
| G7 | Iterating a filter defers `Delete` to the loop's end | playbook 5.6 |
| G8 | Sync points, declared access, batch groups, detached groups and job systems (playbook 8.1); command buffers play back by sort key whatever the thread count; read-only access (`ComponentsReader<T>`) and, in the checked build, the trap's hooks in the pools, the world and the scheduler (`AccessCheck`) | playbook 8, the `threads` gate |
| G9 | Conventions found by reflection: a static `Default`, a static `Cleanup(ref T)` | prefabs, handles in components |
| G10 | `Hierarchy`: `SetParent`, `ChildrenOf`, `DescendantsOf`; deleting deletes what is below | prefabs, the editor, scenes |
| G11 | State capture: `CaptureState` (whole or scoped), `RestoreState`, `RestoreValues`, a hash equal bit for bit to a capture's | `CodexNetworking/History`, the `rollback` and `loopback` gates |
| G12 | Several worlds in one process, made at run time | loopback (server and client worlds), `PrefabLibrary.World`, view worlds, editor documents |

### 4.2 Which cores can meet it

| Core | Fits | Does not fit |
| --- | --- | --- |
| Paged, stable-slot cores (the shipped one, `SegmentedEcs`) | G1 to G5 are how they store things | `SegmentedEcs` has another API (`World`, `Query<A, B>(in include, in exclude)`, a 64-bit `Entity` with a world id): it needs the facade of 4.3 |
| Sparse-set cores (the earlier CodexECS) | G1, G2 if dense arrays never compact, G12 | G3 to G5: dense order is insertion order, not slot order; a page loop has no meaning |
| Archetype cores (entities move between tables on add and remove) | G12 | G2, G3, G4, G5: a structural change moves the entity's data, so `ref`s die and order changes. The playbook's `ref` and determinism rules would have to be rewritten and every game re-verified |
| Static-world cores (a world is a generic static type; StaticEcs is one, by its public API) | fast access | G12 as written: worlds are made at run time here. Check before ruling it out: a type tag per world may cover the fixed set (server, client, prefabs, view) but not editor documents |

So a swap among stable-slot cores is realistic. A swap to an archetype core is a different engine: do it only if a
measurement on a real game (not a micro-benchmark) shows a gain that pays for rewriting G2 to G5.

### 4.3 How: split the core from the shell

`CodexECS` is four things today (lines at `8aa4c13`):

| Part | Files | Lines |
| --- | --- | --- |
| **Core**: entities, pools, masks, filters, rows | `EcsWorld.cs`, `EcsWorld.Storage.cs`, `Entity.cs`, `ComponentMeta.cs`, `ComponentMapping.cs`, `Collections/*`, `Structures/EcsFilter.cs`, `FilterRows.cs`, `FilterChunks.cs`, the match and group graphs | 5,500 |
| **Shell**: systems, pipeline, jobs, command buffers, hierarchy, services, pipeline assets | `EcsSystem.cs`, `EcsBatchSystem.cs`, `EcsPipeline.cs`, `Jobs/*`, `Pipeline/*`, `EcsWorld.Hierarchy.cs`, `EcsWorld.Jobs.cs` | 2,600 |
| **State**: capture, restore, the pooled snapshots and their byte format | `EcsWorld.State.cs`, `WorldState*.cs`, `WorldStatePool.cs` | 1,100 |
| Page kernels | `Structures/ChunkMath*.cs` | 400 |

The shell is the same whatever stores the components. The plan:

1. **Write the contract** (`Docs/EcsContract.md`): the public types a game names and G1 to G12, each with the test
   that proves it.
2. **A conformance suite** in `Tests/`: one test per guarantee, plus a randomized model test (apply the same
   100,000 operations to the core and to a plain dictionary model, compare). `EcsCoreBenchmarks` already runs such
   stress tests through adapters; move them here.
3. **Hide the layout from consumers.** Move the live-world hash into the ECS (`world.Hash(componentIds)`), so
   `CodexNetworking` stops reading `LivePayload<T>(id, page)` and the three `Live*Words` members; they become
   internal. After this, networking knows `WorldState` and nothing about pages.
4. **Draw the line inside `CodexECS`**: the shell and the state code reach the core through one internal surface
   (allocate a slot or a run, has/add/remove by component id, a pool's storage for a slot range, the membership
   words of a component, iterate a mask in slot order). Keep it in one file so it can be read as a list.
5. **A second core is a second folder** that implements that surface, chosen by an MSBuild property
   (`<CodexEcsCore>Paged</CodexEcsCore>` in `Directory.Build.props`). Same namespace, same public names: no game
   file changes. `SegmentedEcs` is the first candidate.
6. **Proof for a core**: the conformance suite, then each game's four gates (`alloc`, `threads`, `rollback`,
   `loopback`) with hashes equal to the shipped core's. Equal hashes are possible because G3 fixes the order.

G5 (pages of 64) is the one guarantee a good core might not want. Keep it in the contract as an optional capability
(`Layout.PagedIteration`); game code that uses page loops keeps a row-loop fallback behind it.

### 4.4 What this does not give

- A core cannot be changed per game at run time, and two games on different cores are two engine builds to test.
- The editor reads a system's filters from its compiled code by API name (`Editor/PipelineCatalog.cs`). That keeps
  working only because the public names stay; a core with other filter-building calls needs that reader changed.

## 5. Rendering

"Renderer object" in the first survey meant one engine-owned class that takes a world and a camera and draws the
frame: it would own the pass order, the targets, culling and sorting. The engine has none. `Rendering` is parts
(`DirectionalShadowMap`, `ClusteredLights`, `ScreenSpaceAmbientOcclusion`, `TemporalAntialiasing`, `PostProcessing`,
`StaticMeshRenderer`, `SkinnedMeshRenderer`, `VisibilityGrid`) and each game calls them in its own order with its
own effects.

That is the more flexible design and it stays: a game's frame is the game's code, and replacing "the renderer" means
writing another client frame. What it costs today:

- Every game re-implements the order (shadows, opaque, occlusion, transparent, temporal resolve, post) and the
  rules between the parts: which sampler slots are reserved, which target must keep its contents, what the scene's
  alpha means (`README.md` lists them part by part).
- The editor could not draw a world the way a game does (since step 6 of Handoff 1 its prefab view is the stock frame).
- A new game starts from another game's frame code, copied.

The answer is a **stock frame, not a mandatory renderer**, and the frame is a list: the pass order is a pipeline
asset, the collection the engine already uses for systems.

- **A pass is a system.** Each part gets a thin `EcsSystem` in `Rendering` (`SunShadowPass`, `OpaquePass`,
  `OcclusionPass`, `TransparentPass`, `TemporalResolvePass`, `PostPass`, in `Rendering/Frame/FramePasses.cs`) that calls the part as the
  README describes. The parts themselves do not change and can still be called by hand.
- **A category, `Draw`**, ticked once a frame by the client after `LateUpdate`.
  Presentation systems in `Update` / `LateUpdate` gather draw lists (playbook 12.1); `Draw` systems draw them.
- **The default order is one method**: `StockFrame.Default()` returns a `PipelineAsset` with the passes in
  the documented order. Being a public static method that returns a `PipelineAsset`, it shows in the editor's
  `PIPELINES` view with no further work.
- **A game changes it as it changes any pipeline.** `asset[ESystemCategory.Draw]` is a `List<PipelineEntry>`:
  insert a game's own pass, remove one, replace one, reorder. Or build another list from nothing, or load one from
  a `*.pipeline.json`. `PipelineHost.Switch<TPass>(ESystemCategory.Draw, on)` turns a pass off at run time, which
  is what a quality tier needs.
- **What passes share** (the scene target, the depth surface, the frame's camera, the draw lists) lives in one
  `FrameContext` service (`Rendering/Frame/`) of the view world, so a game's pass reads and writes the same things the stock
  ones do.
- **More than one view** (shadow cascades, a reflection probe's faces, a mirror) stays a loop inside its pass, as
  the parts do it today. A list of views each with its own pass list is not planned.

The editor uses the default list; a new game starts on it; a game with its own frame ignores it.

### 5.1 Checking a pass list

A list in the wrong order should fail when it is built, with a message naming the two passes, not show as a wrong
picture. Four checks, each for a kind of rule the README states in prose today:

| Rule kind | Example from the README | Check | When |
| --- | --- | --- | --- |
| Order: one pass needs what another made | `LocalShadowAtlas.Select` after `ClusteredLights.Build`; `TemporalAntialiasing.Resolve` takes the depth `ScreenSpaceAmbientOcclusion` wrote; lit surfaces after `BindReceiver` | **declared needs** (below) | once, when the list is built; shown in the editor |
| A property of a target | the scene is not multisampled under temporal smoothing; the target of `BeginOpaque` keeps its contents | each pass's `Check(problems)`, all of them by `StockFrame.Check(host)` | when the game calls it, once the parts are made, and then when targets are made again (resize, quality tier) |
| A sampler slot two things want | pixel sampler 1 the sun's shadows; the probes' and the local shadows' are the effect's choice (`PROBE_SAMPLER`, `LOCAL_SHADOW_SAMPLER`), the clusters are buffers | the compiled effect's reflection (`EffectParameter.TextureSlot`): the sun's on 1, and nothing else of the effect on a part's | every bind, in checked builds |
| A part called out of turn by hand | `Bind` before this frame's `Build` | **call order** (below) | every call, in checked builds |

**Declared needs.** A pass says in its constructor what it needs to have happened and what it makes, as a system
says what components it reads and writes:

```csharp
public OcclusionPass(EcsWorld world)
{
    Order().Needs<OpaqueDrawn>().Makes<SurfaceDepthReady>();
}
```

The names are empty marker types (`Rendering/Frame/FrameMarks.cs`: `OpaqueDrawn`, `SurfaceDepthReady`,
`SunShadowsDrawn`, `ClustersBuilt`, `SceneResolved` and others), so a game adds its own by declaring a struct. `Order()` is a method of
`EcsSystem` beside `Declare()`, so this is not a rendering feature: 5.2 applies it to every category. Once the
pipeline has constructed its systems it walks the `Draw` list in order and reports:

- a pass that needs something no earlier active pass makes, or that an earlier pass ended;
- two passes that make the same thing with nothing between them that needs it (the first one's work is lost);
- something made that no later pass needs (a warning: the pass can be switched off).

It checks the order it is given. It does not sort the list: the order stays the list's, as for every other
category (playbook 5.4). A pass switched off at run time (`PipelineHost.Switch`) runs the check again.
The editor's `PIPELINES` view reads the declarations from the compiled passes as it reads a system's filters, and
marks an unmet need in red.

**Call order.** Each part keeps which of its steps were taken, and a step that starts the part anew forgets the later
ones (`Rendering/Frame/FrameChecks.cs`). A step that needs an earlier one throws when that was not taken, naming both.
No frame number is needed, and a game may still build one view after another from one `Begin`. No allocation, compiled
only under `CODEX_FRAME_CHECKS`, which the Debug configuration defines. This is the check that also covers a game calling the parts
by hand with no list at all.

What none of these sees: conventions inside a shader. That the scene's alpha is 1 for sky, or that
`SunVisibility` is called before a pixel shader's first branch, can be checked only by a picture: a capture of the
default list on a test scene, compared in the engine's tests.

### 5.2 The same check for every category

The declared needs of 5.1 live in `CodexECS` and work for simulation and presentation systems as they do for
passes. The pipeline's list stays the one place that says the order (playbook 5.4, 5.9); a declaration is an
assertion about that list, checked when the pipeline is made, and costs nothing in a tick.

What a system can state, all from its constructor through `Order()`:

| Call | Meaning | Typical use |
| --- | --- | --- |
| `Makes<T>()` | after this system, `T` is current for this tick | the system that fills the neighbour grid, steps physics, writes world transforms |
| `Needs<T>()` | some earlier active system of this tick made `T`, and none ended it | every reader of that grid; `BodySampleSystem` needs the physics step |
| `Ends<T>()` | `T` is no longer valid after this system | a system that moves bodies by hand after the grid was built |
| `After<TSystem>()`, `Before<TSystem>()` | a direct rule between two systems, checked only when both are in the list | decide, resolve, apply (playbook 9) |
| `Needs<T>(optional: true)` | checked only when something in the list makes `T` | a system that also runs in the client's predicted subset |

`T` is an empty marker struct, or a component type where that reads better.

What it does **not** do, and why:

- **It does not infer order from the components systems read and write.** A frame's targets are made anew every
  frame, so reading one before it is written is always a bug. Components persist: a system that reads `Position`
  before the system that writes it reads last tick's value, which is legal and often meant. Inferred rules would
  flag most of a real pipeline. Order is stated, not guessed.
- **It does not sort.** Sorting from constraints makes the order implicit and leaves ties to the sorter, which is
  the wrong place for a deterministic simulation's order to come from.
- **It sees only what is declared.** A dependency nobody wrote down is still invisible. The declarations are
  opt-in: add them where order has already cost time, and for the two cases below.

Two rules the engine can check with no declaration from the game:

1. **Event components** (playbook 10): an event is removed at the start of the next tick, so a system that
   filters on event `E` and stands before every system that adds `E` never sees one. The components are known
   (`ReplicationFlags.Event`); who adds and who filters comes from what the editor's pipeline reader already takes
   from compiled systems. That reader does not follow calls into helpers, so this is a warning in the editor and in
   a lint run, not an error at start.
2. **Categories** (playbook 5.8): a system offered for `FixedUpdate` that stands in `Update`, or a simulation and
   a presentation system in one category list. An error.

What it buys beyond a wrong order caught early:

- **Subsets are checked too.** A client's prediction pipeline is `asset.Where(marked)`. A predicted system that
  needs something only a server-only system makes fails the check on the subset, which is playbook rule 11.5
  ("whatever those systems read must be predicted too or tolerant of being old") turned from prose into a check.
- **Switching a system off** (`PipelineHost.Switch`, an entry's `Active`) runs the check again and names what now
  lacks its need.
- The editor's `PIPELINES` view can show, for a selected system, what it needs and which system gives it.

Categories that tick as one sequence share their marks: `FixedUpdate` then `LateFixedUpdate`; `Update`,
`LateUpdate`, then `Draw`. A mark does not carry into the next tick.

The GPU backend under the XNA-shaped API is a separate question and already answered by the Vulkan port.

## 6. The other subsystems

- **Physics.** No game file imports Jolt; 92 of GTA-Like's 535 simulation files use the wrapper. No public
  member names a backend type: `CollisionNode.AddMesh` and `PreparedShape.Mesh` take flat `float` positions and `int`
  indices, and their forms over `float3` and `IndexedTriangle` are internal. Griefborn calls the typed `AddMesh` in four
  places (`Game/Level.cs`, `Tools/Encounters/Navigation/SceneCollision.cs`), to change when it takes this engine.
  GTA-Like's `Game/Services/CityWorld.cs` still imports `Brutal.Numerics` and does not need it. A second backend is then
  a second `Runtime/Physics` folder. The cost
  is not the API: handling numbers, verification baselines and client prediction all assume Jolt's results, and
  bodies sit outside state capture (playbook 17), so a backend with its own snapshot support would change the
  networking rules too.
- **Scene graph.** There is no separate module to swap. The tree is the `Hierarchy` component in the ECS; transforms
  are two components and one function. `Docs/Scenes-and-level-editor.md` plans the rest.
- **Audio, pathfinding, transport.** Already behind small surfaces. No work planned.
- **UI.** Gum is reached through `UiHost`; presenters name Gum's control types. Replaceable by rewriting the
  presenters (GTA-Like: 19 files). No work planned.

## 7. Work packages

Each is independent unless "needs" says otherwise. Sizes are relative (S, M, L), judged from the file counts above.

| Id | Package | Done when | Size | Needs |
| --- | --- | --- | --- | --- |
| M1 (built) | Physics: no Jolt type in a public member | no public member of `Runtime/Physics` names a `Brutal.*` type; games build with no `using Brutal.*` (GTA-Like: one file to change) | S | - |
| M2 | ECS contract written | `Docs/EcsContract.md` lists the public types and G1 to G12, each naming its test | S | - |
| M3 | ECS conformance suite | `Tests/` has a test per guarantee and the randomized model test; the shipped core passes | M | M2 |
| M4 | Layout hidden from networking | `CodexNetworking` names no page or word of the live world; the `rollback` and `loopback` gates of one game give the same hashes as before | S | - |
| M5 | Core and shell split | the shell and state code reach the core through one internal file; the suite and one game's gates pass with no number changed | L | M3, M4 |
| M6 | A second core | `SegmentedEcs` behind the surface, chosen by `CodexEcsCore`; the suite passes; one game's four gates pass with equal hashes; a before and after timing of that game's busy scene is recorded | L | M5 |
| M7 | Stock frame as a pass list | the `Draw` category, the pass systems, `FrameContext` and `StockFrame.Default()` exist; the editor's view is drawn by that list and shows it under `PIPELINES`; a test inserts a pass of its own between two stock ones and removes another | M | - |
| M10 | Order rules in `CodexECS` (5.2) | `EcsSystem.Order()` with `Needs`, `Makes`, `Ends`, `After`, `Before`; a pipeline with a need unmet fails when made, naming both systems; a `Where` subset is checked by itself; the category rule is an error; `PhysicsStepSystem`, `BodySampleSystem` and `LightFlashSystem` declare theirs | M | - |
| M9 | Pass list checks (5.1) | needs M10's `Order()`; every stock pass declares its needs; building a list with two stock passes swapped fails naming both; a multisampled scene with the temporal pass fails `Check`; a part called before its frame's earlier step throws under `CODEX_FRAME_CHECKS`; the editor marks an unmet need | M | M7, M10 |
| M8 | A second GPU or physics backend | only when a platform or a measured problem asks for one | L | M1 for physics |

Order: M1, M2 and M4 are cheap and useful by themselves. M7 is needed by the level editor. M3 before any core work.
M5 and M6 only if a second core is really wanted in the engine, not only in the benchmark project.

## 8. What not to do

- Do not add `IWorld`, `IPhysics`, `IRenderer`. See section 1.
- Do not abstract the XNA-shaped API. It is the client's language (99 of GTA-Like's 151 client files use it) and
  Gum is written against it.
- Do not make replication independent of the ECS. It replicates components; that is its design.
- Do not start M5 before M3: a split with no suite has nothing to prove it changed nothing.

## 9. Open decisions

| Question | Default taken here |
| --- | --- |
| Is page iteration (G5) part of the contract or an optional capability? | optional capability with a row-loop fallback |
| Does a second core have to give hashes equal to the first? | yes: it is the cheapest complete proof, and G3 makes it possible |
| Where do alternative cores live: in `CodexECS` as folders, or as their own repositories under the same assembly name? | folders, so the shell is one copy |
| Is the stock frame a class the game calls, or passes listed in a pipeline asset? | decided 2026-12-19: a pass list in a pipeline asset, with `StockFrame.Default()` as the predefined order (section 5) |
| Do passes declare what they need and make, so a list can be checked? | yes, as package M9 after M7 (section 5.1). The frame stamps are useful without the list and can be built first |
