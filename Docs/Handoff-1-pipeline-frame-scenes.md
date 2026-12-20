# Handoff 1: pipeline tree, order rules, camera, default frame, scene graph, scene editor

A work order for an implementing agent. It is self-contained: read section 0, then do the packages in the order of
section 9. Each package says what to build, in which files, with which signatures, and how to tell it is done.
`Docs/Handoff-2-parallel-systems.md` builds on this one; do not start it before part A here is finished.

Written 2026-12-19 against engine commit `8aa4c13` (branch `main`). Line numbers and names were read at that commit:
check a name still exists before relying on it.

Contents: 0 ground rules, 1 the code you start from, 2 part A: pipeline tree and order rules, 3 part B: camera and
default frame, 4 part C: scene graph, 5 part D: scenes and the scene editor, 6 part E: terrain, 7 part F: bake and
play, 8 facts to verify first, 9 order and dependencies, 10 what to report.

## 0. Ground rules

### 0.1 Where you work

- The engine repository: `C:\C# projects\GTA-Like\Engine` (remote `AlexCheero/CodexEngine`, branch `main`). It is a
  submodule of three games. **All work of this handoff is in the engine repository.** Do not edit a game repository
  (`C:\C# projects\GTA-Like` outside `Engine\`, `C:\C# projects\MassFrontier`, `C:\C# projects\Griefborn`) except
  where a package says so in words.
- Do not commit, push or move a game's submodule pointer unless the user asks.
- GTA-Like is the game to try the editor on: `C:\C# projects\GTA-Like\codex.project.json` exists.

### 0.2 Read before writing code

| File | Why |
| --- | --- |
| `AGENTS.md` | components by `ref` / `in`; the modularity rule |
| `Docs/Modularity.md` | sections 1, 5, 5.1, 5.2: what "modular" means and the design of the frame and order rules |
| `Docs/Scenes-and-level-editor.md` | the design of parts C to F; this handoff turns it into packages and overrides it where they differ |
| `Docs/EcsFirstPlaybook.md` | sections 5 (systems), 7 (no garbage), 8 (determinism), 12 (presentation) |
| `Docs/Editor.md` | what the editor does today |
| `README.md` | the rendering parts, one paragraph each: the rules between them are stated there and nowhere else |

### 0.3 Build, test, run

- .NET 10. The SDK on this machine: `C:\C# projects\SeriousSurvivors\.tools\sdk\dotnet.exe`; set
  `NUGET_PACKAGES=C:\C# projects\SeriousSurvivors\.tools\packages` first. Add `-p:NuGetAudit=false`.
- Build: `dotnet build CodexEngine.sln -c Release`.
- Tests: in `Tests/CodexEngine.Tests`, `dotnet run -c Release -- <filter>`. A test is a `public static void` method
  with `[Test]` and no parameters; `Check.That(bool, string)` and `Check.Near(...)` assert; the filter is a substring
  of `Type.Method`. Add a file per package (`PipelineTreeTests.cs`, ...). Tests run with no window and no GPU device.
- Editor: `Tools/EditProject.ps1 -Project "C:\C# projects\GTA-Like" -DotNet <dotnet.exe>` builds the game's assembly
  into `.codex/game`, the editor into `.codex/editor`, and opens it. Add editor arguments after it
  (`--open`, `--pipeline`, `--capture f.png`, which shoots at frame 5 and exits). `-NoOpen` builds only.
- Anything that opens a window and can play sound runs muted.
- Delete what you made only for testing (output folders, captures the user has no use for) and say what you kept.

### 0.4 Rules every package follows

1. **Modular** (`AGENTS.md`): behaviour is a system in a pipeline asset; shared objects are services; a feature's
   contract is its components and public types. No interface in front of a subsystem. No backend type (Jolt, Vulkan,
   BRUTAL, Gum) in a public signature outside the project that wraps it. The editor gets no game code.
2. **ECS-first**: state in components, behaviour in systems, constructors cache every filter, pool, service and
   delegate (playbook 15).
3. **No garbage on a tick or a frame** once warm: no LINQ, lambdas that capture, `new` collections, boxing, string
   building. Allocation at load, on a rare event and in tools is fine. Memory that grows and is kept is fine.
4. **Additive where a game calls it.** Three games pin this engine. A public member they use keeps its name and
   meaning. Where a package must break one it says so; list every break in your report.
5. **Old data loads.** A `*.pipeline.json` or `*.prefab.json` written before this work reads as it did.
6. **Docs in the same change.** `README.md` for a new engine part, `Docs/Editor.md` for what the editor gained, and
   remove the *(new)* mark in `Docs/Scenes-and-level-editor.md` for what now exists.
7. **A fact in section 8 that turns out false stops the package**: report it and what you would do instead, and go
   on with packages that do not depend on it.

## 1. The code you start from

### 1.1 Pipelines (`CodexECS`)

- `EcsPipeline<TGroup>` (`EcsPipeline.cs`): per group a flat `List<Registration>`. `Register(group, factory, active,
  nonPausable)` constructs the system at once (the factory runs inside `Register`) and captures the filters it builds
  (`World.FilterResolved`) for gating. `Tick(group, force)` walks the list in order:
  - skips a registration that is not `Active`, or that is pausable while paused;
  - a run of neighbouring `EcsBatchSystem`s is one batch group (`TickBatchGroup`), ended by a member with
    `JoinsGroup == false`;
  - a system with no `Access` is a sync point (`world.Sync()` first when `world.NeedsSync`);
  - gating: `SystemGraph.ShouldRun(i)` is true when the system captured no filter or one of them is not empty;
  - a group ends with a sync point.
  - `Profile` accumulates `ProfiledTicks`, `ProfiledRuns`, `ProfiledSyncTicks` per registration.
  - One system type may be registered once per group (`RegistrationsByType`), which is what `GetRegistration<T>`
    relies on. **Keep this limit.**
- `PipelineAsset` (`Pipeline/PipelineAsset.cs`): `Dictionary<ESystemCategory, List<PipelineEntry>>`; an entry is
  `Name`, `Active`, `NonPausable`. `this[category]` gives the list. `Add`, `Add<T>`, `Where(keep)`, `Parse`, `Load`,
  `ToJson`, `Save`, `Build(world)`. JSON: `{"FixedUpdate":[{"Name":"Game.MoveSystem","Active":true,"NonPausable":false}]}`.
- `PipelineHost`: `Start()` ticks `Init` then calls `Initialize` on every category; `Tick(category, force)`;
  `Pause`, `Unpause`; `Switch<TSystem>(category, on)`.
- `ESystemCategory` (`Pipeline/SystemCatalog.cs`): `[Flags]` `Init`, `Update`, `LateUpdate`, `FixedUpdate`,
  `LateFixedUpdate`, `OnEnable`, `OnDisable`, `Reactive` (1 << 0 to 1 << 7). `SystemCatalog.Categories` is every
  value of the enum. `[System(categories)]` says where an editor offers a system.
- `EcsSystem` (`EcsSystem.cs`): `Init`, `Tick`, `Declare()` returning a `ComponentAccess`, `Dependency`,
  `CompleteDependency()`. It has no constructor of its own: a system's constructor takes one `EcsWorld`.
- Not every game uses `PipelineAsset`: MassFrontier builds an `EcsPipeline<ESystemCategory>` by hand with
  `pipeline.Register(category, w => new XSystem(w))`. **Everything in part A must work on `EcsPipeline` directly**,
  with `PipelineAsset` as one way to fill it.

### 1.2 The editor (`Editor/`, and `Editor/Shell/` for the UI and the view)

- `EditorApp : Game` (`EditorApp.cs`). No `Update`: everything is in `Draw`. Modes are two bools, `showPipelines`
  and `showParticles`; prefabs is both false. `DrawPrefabs`, `DrawParticles`, `DrawPipelines`.
- UI: `EditorUi` (`Shell/EditorUi.cs`), an immediate-mode set over `SpriteBatch` and a bitmap font: `BeginPanel` /
  `EndPanel`, `Section`, `Fold`, `Branch(text, depth, hasChildren, open, selected, ink, target)`, `Button`, `Item`,
  `Entry`, `Toggle`, `Text`, `Number`, `Label`, `Paragraph`.
- View: `EditorView` (`Shell/EditorView.cs`): an orbit camera (`Target`, `Yaw`, `Pitch`, `Distance`,
  `Orthographic`), `Matrix.CreateLookAt` and `CreatePerspectiveFieldOfView` (40 degrees, far 300), `Ray`, `Project`,
  line and shape drawing, a 1 m grid of at most 30 m. No fly camera.
- Meshes: `MeshCache` / `EditorMesh` (`MeshCache.cs`) read `.brm` with `Foundry.Content.Geometry.Read` and draw with
  the framework's `BasicEffect`, one draw per entity per surface. No `CodexEngine.Rendering` class draws meshes in
  the editor. Picking casts a ray against every triangle of every mesh. No culling, no instancing.
- Handles: `EditorGizmo` (`Shell/EditorGizmo.cs`), modes move, turn, size.
- `PrefabDocument` (`PrefabDocument.cs`): its own `EcsWorld` per document; each entity has `Hierarchy` and an
  `EditorNode` (`Path`, `Prefab`, `Inside`, `Base`, `Unknown`). Undo is `List<(string[] Selection, string Text)>`,
  at most 300 steps, each the whole file's text; `Settle()` commits a step when `Revision` changed and the text
  differs. `Save(force)` refuses when the file changed on disk. Unsaved text goes to `.codex/unsaved` on exit.
- `PipelineCatalog` (`PipelineCatalog.cs`) finds pipelines (public static methods of the game's assemblies that
  return a `PipelineAsset`, and `*.pipeline.json` under the content folder) and reads each system's compiled code as
  raw IL: `FilterBuilder.With/Without/Build`, `ComponentAccess.Read/Write`, `Declare`, `Service`, component adds,
  removes and sets. It makes `SystemFacts` (`Type`, `Batch`, `JoinsGroup`, `Declares`, `Filters`, `Components`,
  `Services`, source file and line). It never constructs a system.
- `PipelineView` (`PipelineView.cs`) draws them and edits nothing: pipelines and components on the left, systems by
  category in the middle (one `ui.Entry` a row, a colour bar for a batch group), the selected system on the right.
- `ParticleView` + `ParticleDocument` are the pattern for a second kind of document: follow them, and what
  `EditorApp` had to gain for them (a field, a switch method, a key, a `Draw...` method, a top bar button, `Settle`,
  `KeepUnsaved`, `Dispose`, options in `Program.cs`).
- `EditorProject` reads `codex.project.json`: `Name`, `Assemblies`, `Build`, `Prefabs`, `Content`, `Particles`,
  `Textures`.
- The Godot dock `Godot/addons/codex_engine/pipeline_dock.gd` (380 lines) edits flat `*.pipeline.json` files and has
  the category names in its own list.

### 1.3 Rendering

- No camera type exists in the engine. Each game keeps its own matrices. The parts take the framework's `Matrix`.
- The parts and their order rules are in `README.md`: `DirectionalShadowMap`, `ClusteredLights`, `LocalShadowAtlas`,
  `ScreenSpaceAmbientOcclusion`, `TemporalAntialiasing`, `PostProcessing` (+ `PostStack`), `StaticMeshRenderer`,
  `SkinnedMeshRenderer`, `CrossCubeSkybox`, `VisibilityGrid`, `RenderQuality`. Shader sources: `Rendering/Shaders/*.slang`.
- A real frame to read for the order (do not copy its game-specific parts): `..\Client\CityGame.cs` and
  `..\Client\View\CityRenderer.cs` of GTA-Like. Its view is `Matrix.CreateLookAt(eye, eye + forward, Vector3.Up)`,
  the same right-handed convention the editor uses. Griefborn mirrors its view matrix; see B1.

### 1.4 Entities and prefabs

`Docs/Editor.md` describes them. `Runtime/Entities/Authoring.cs` has `Name`, `LocalTransform`, `WorldTransform`,
`MeshRef`, `PrefabOnly`, `FromPrefab`, the field attributes and `Transforms` (`Compose`, `Relative`,
`Update(world, root)`). Nothing calls `Transforms.Update` by itself.

## 2. Part A: pipeline tree and order rules

A pipeline becomes a tree. An entry of a category's list is a system, as today, or a **group**: a named
subpipeline with its own ordered entries, each again a system or a group, to any depth.

**The invariant everything rests on: a tree ticks exactly as the flat list of its systems read depth-first.** A
group adds a name, an on/off switch and a pause rule over a run of systems, and a handle to tick that run alone.
It adds no scheduling rule. So the running pipeline keeps its flat list, and the tick loop does not change.

### A1. The tree in the asset

File: `CodexECS/Pipeline/PipelineAsset.cs`.

```csharp
public sealed class PipelineEntry
{
    public string Name { get; set; }                    // a system: its full type name. Null for a group.
    public string Group { get; set; }                   // a group: its name. Null for a system.
    public List<PipelineEntry> Children { get; set; }   // a group's entries in order. Null for a system.
    public string Include { get; set; }                 // a group whose entries are another asset's, by key (A1.3)
    public bool Active { get; set; } = true;
    public bool NonPausable { get; set; }
}
```

1. An entry is exactly one kind: `Name` set (a system), or `Group` set with `Children` or `Include` (a group).
   Anything else fails when parsed or built, with the entry's path in the message.
2. A group's name is not empty, has no `/`, and is unique among its siblings. A **path** is group names joined by
   `/` from the category's list down (`Frame/Shadows`).
3. `Include` is a key of another pipeline asset. The group's entries are that asset's entries **of the same
   category**. Resolved when built or flattened: `Build(EcsWorld world, Func<string, PipelineAsset> include = null)`.
   `Load(path)` remembers the file's folder and resolves a key as `<folder>/<key>.pipeline.json` when no resolver is
   given. A cycle fails with the chain of keys. An asset built in code includes another with `Include(...)` below,
   which copies the entries at that moment, so it needs no resolver.
4. JSON: write with `DefaultIgnoreCondition = WhenWritingNull`. **A flat asset must save to the bytes it saves to
   today** (test: load each `*.pipeline.json` you can find in the three games read-only, `ToJson()`, compare with
   the old `ToJson()` output for the same asset).

```json
{"Draw":[
  {"Group":"Frame","Children":[
    {"Name":"CodexEngine.Rendering.FrameBeginPass"},
    {"Group":"Shadows","Active":true,"Children":[{"Name":"CodexEngine.Rendering.SunShadowPass"}]},
    {"Group":"Game","Include":"Passes/Weather"}
  ]}
]}
```

Building in code:

```csharp
public sealed class PipelineGroup                      // a handle on one group entry of an asset
{
    public PipelineEntry Entry { get; }
    public PipelineGroup Add<TSystem>(bool active = true, bool nonPausable = false) where TSystem : EcsSystem;
    public PipelineGroup Add(Type system, bool active = true, bool nonPausable = false);
    public PipelineGroup Group(string name, bool active = true, bool nonPausable = false);   // adds and returns the inner one
    public PipelineGroup Include(string name, PipelineAsset other, ESystemCategory category); // copies other[category] in as a group
}

// PipelineAsset
public PipelineGroup Group(ESystemCategory category, string name, bool active = true, bool nonPausable = false);
public PipelineAsset Include(ESystemCategory category, string name, PipelineAsset other);   // other[category] as a group here
public PipelineEntry Find(ESystemCategory category, string path);                            // a group by path; null when absent
public void Flatten(ESystemCategory category, List<PipelineLeaf> into, Func<string, PipelineAsset> include = null);
public readonly record struct PipelineLeaf(PipelineEntry Entry, string Path, bool Active, bool NonPausable); // effective flags
```

5. `Where(keep)` keeps the tree's shape, keeps a system whose type passes, and drops a group left with nothing in
   it. It resolves includes first (same optional resolver parameter).
6. `this[category]` stays a `List<PipelineEntry>`: a game inserts, removes and reorders entries with list calls.
7. Effective flags: a leaf is active when it and every group above it are; a leaf is non-pausable when it or any
   group above it is.

### A2. The tree in the running pipeline

File: `CodexECS/EcsPipeline.cs`.

```csharp
public sealed class Node                               // nested in EcsPipeline<TGroup>
{
    public string Name { get; }                        // "" for a group's root
    public string Path { get; }
    public Node Parent { get; }
    public IReadOnlyList<Node> Children { get; }
    public int First { get; }                          // index of its first registration in the group's flat list
    public int End { get; }                            // one past its last
    public bool Active { get; set; }                   // setting it recomputes the flags of what is below
    public bool NonPausable { get; }
    public long ProfiledTicks { get; }                 // sum over [First, End), computed when read
}

public Node BeginGroup(TGroup group, string name, bool active = true, bool nonPausable = false);
public void EndGroup(TGroup group);
public Node Root(TGroup group);
public Node Find(TGroup group, string path);                              // null when absent
public void Tick(TGroup group, Node node, bool force = false);            // only that node's systems
```

1. `Register` between `BeginGroup` and `EndGroup` puts the system into that node. Unbalanced calls throw.
2. The flat `Registrations` list per group stays, in depth-first order. `Registration` gains `Node Parent` and two
   cached bools: `Runs` (it and every node above are active) and `RunsPaused` (it or a node above is non-pausable).
   `Registration.Active` keeps its meaning (the system's own switch); its setter, and `Node.Active`'s, recompute the
   cached bools of the affected range. `Tick` tests the cached bools where it tests `Active` and `NonPausable`
   today. **`Tick` gains no work per system.**
3. Batch groups form across node borders: two neighbouring batch systems in different nodes are one batch group,
   as they would be in the flat list.
4. `Tick(group, node)` runs the same loop over `[node.First, node.End)` and ends with the same sync point. A batch
   group is cut at the node's border in this call (only the node's members run).
5. `Initialize`, `Pause`, `Unpause`, `Profile`, `ResetProfile`, `Dispose`: unchanged in meaning.
6. `PipelineAsset.Build` walks the asset's tree and calls `BeginGroup` / `Register` / `EndGroup`.
7. `PipelineHost` gains `Node(ESystemCategory category, string path)` (throws when absent),
   `Switch(ESystemCategory category, string path, bool on)` and `Tick(ESystemCategory category, EcsPipeline<ESystemCategory>.Node node, bool force = false)`.
   A caller that ticks a node every frame keeps the `Node`; it does not look a path up every frame.

Tests (`PipelineTreeTests.cs`), each with systems that append their name to a shared list:

- a random tree of 40 systems ticks in the order of its flattened list, for 20 seeds;
- a group switched off skips everything below it and nothing else; switched on again it runs;
- non-pausable on a group keeps its leaves ticking while paused;
- `Tick(group, node)` runs only the node's systems, in order;
- two batch systems in neighbouring nodes run as one batch group (record `Begin`, `Run`, `End` order and compare
  with the flat pipeline's);
- `Where` drops emptied groups; `Include` in code and by key; a cycle fails; a system type twice in a category fails
  as it does today;
- JSON: a tree round-trips; a flat asset's text is unchanged;
- 10,000 ticks of a 200-system tree allocate nothing (`GC.GetAllocatedBytesForCurrentThread`) and take the time of
  the flat pipeline within noise (print both).

### A3. Order rules

Design: `Docs/Modularity.md` 5.1 and 5.2. A system states, in its constructor, what must have happened before it in
the tick. The list stays the only place that sets the order; a statement is an assertion about the list, checked
when the pipeline is made. Nothing is checked or computed in a tick.

Files: `CodexECS/EcsSystem.cs`, new `CodexECS/Pipeline/SystemOrder.cs`, new `CodexECS/Pipeline/PipelineOrder.cs`.

```csharp
public sealed class SystemOrder                        // what one system states; made on first use
{
    public SystemOrder Needs<T>(bool optional = false); // some earlier system of this tick made T, and none ended it since
    public SystemOrder Makes<T>();                      // after this system T is current for this tick
    public SystemOrder Ends<T>();                       // T is not valid after this system
    public SystemOrder After<TSystem>() where TSystem : EcsSystem;   // checked only when TSystem is in the same sequence
    public SystemOrder Before<TSystem>() where TSystem : EcsSystem;
}

// EcsSystem
internal SystemOrder Ordering;
protected SystemOrder Order() => Ordering ??= new SystemOrder();
```

`T` is any type: an empty marker struct (`struct NeighbourGridBuilt { }`) or a component type. It is a key
(`typeof(T)`), nothing is registered.

The check is a pure function over facts, so the editor can run it on systems it never constructs:

```csharp
public sealed class OrderFacts                         // one system of a sequence, in tick order
{
    public Type System; public string Path; public ESystemCategory Category; public bool Active;
    public List<(Type Mark, bool Optional)> Needs; public List<Type> Makes, Ends, After, Before;
}
public readonly record struct OrderProblem(bool Error, string Text, Type System, Type Other, Type Mark);

public static class PipelineOrder
{
    public static readonly ESystemCategory[][] Sequences;       // { FixedUpdate, LateFixedUpdate }, { Update, LateUpdate, Draw }; every other category alone; Reactive never
    public static void Check(IReadOnlyList<OrderFacts> sequence, List<OrderProblem> problems);
    public static OrderFacts FactsOf(EcsSystem system, string path, ESystemCategory category, bool active);
}
public sealed class PipelineOrderException : Exception   // Problems; the message lists every error, one a line
```

Rules of `Check`, walking the active entries in order with a table of marks (made by, ended by, used since made):

| Case | Result |
| --- | --- |
| `Needs<T>`, `T` not made yet, or ended since it was made | error, naming the system, `T`, and the system that makes or ended it later or earlier |
| `Needs<T>(optional: true)` and no active system of the sequence makes `T` at all | nothing |
| `Makes<T>` while `T` is made and no system needed it since | warning: made twice |
| `Ends<T>` while `T` is not made | warning |
| end of the sequence, `T` made and never needed | warning: the system can be switched off |
| `After<S>` / `Before<S>` with `S` active in the sequence on the wrong side | error |
| a system with `[System(categories)]` standing in a category not among them | warning |

Marks do not carry from one tick to the next, and not across sequences.

Where it runs:

1. `EcsPipeline<TGroup>.CheckOrder(List<OrderProblem> problems, Func<TGroup, ESystemCategory> category, params TGroup[] sequence)`
   builds the facts of the given groups in order and calls `PipelineOrder.Check`. `category` is used only for the
   last row of the table; null skips that row (a pipeline whose groups are not categories).
2. `PipelineAsset.Build` ends by checking every sequence of `PipelineOrder.Sequences`. Errors throw
   `PipelineOrderException`; warnings stay in `pipeline.OrderWarnings`. `PipelineAsset.CheckOrder` (bool, default
   true) turns it off.
3. `PipelineHost.Switch` (both forms) checks again after the change; on an error it puts the switch back and throws.
   Setting `Registration.Active` or `Node.Active` directly does not check: say so in their comments.
4. A pipeline built by hand (MassFrontier) calls `CheckOrder` itself after its last `Register`.
5. A subset (`asset.Where(...)`) is another asset, so `Build` checks it by itself: this is what makes a client's
   prediction pipeline fail when a predicted system needs what only a server system makes (playbook 11.5).

Declare for the engine's own systems: `PhysicsStepSystem` `Makes<PhysicsStepped>`, `BodySampleSystem`
`Needs<PhysicsStepped>` (`Runtime/Physics/PhysicsSystems.cs`). Marker structs live next to the system that makes
them. Check first that this matches how those two are meant to be listed; if a game lists `BodySampleSystem`
without the step on purpose, make the need optional.

Tests (`PipelineOrderTests.cs`): one per row of the table; a need met across the two categories of a sequence; a
need not met across sequences; a `Where` subset with an optional need passes and with a plain need fails; `Switch`
off of a maker throws and leaves it on; a pipeline with no statement at all builds as today.

### A4. The `Draw` category

`ESystemCategory.Draw = 1 << 8`, after `Reactive`. A game's window ticks it once a frame after `LateUpdate`. Add
`"Draw"` to the category list in `pipeline_dock.gd`. Check every `switch` or table over the enum in the engine
(`grep ESystemCategory`).

### A5. The pipeline view becomes a tree, and edits

Files: `Editor/PipelineView.cs`, `Editor/PipelineCatalog.cs`, new `Editor/PipelineDocument.cs`, `Editor/EditorApp.cs`,
`Editor/Program.cs`, `Godot/addons/codex_engine/pipeline_dock.gd`.

1. **Rows.** A row gets a depth and is a system or a group. Draw groups with `ui.Branch` (fold, unfold), systems
   under them indented. A group's row shows its name, how many systems are below, `off` and `ticks paused` when set.
   The batch-group colour bar is worked out on the flattened order, so it runs through group borders.
2. **A group's panel** (right): its path, flags, the systems below, and the marks it makes and needs taken together:
   what is made and needed inside, and what it needs from outside.
3. **Order facts from compiled code.** `PipelineCatalog` learns the calls on `SystemOrder` (`Needs`, `Makes`,
   `Ends`, `After`, `Before`; the generic argument is the mark; `optional` is the `ldc.i4` before the call, unknown
   reads as false) and fills an `OrderFacts` per system. The view runs `PipelineOrder.Check` per sequence and marks
   an error row with `EditorUi.Red` and a warning with `EditorUi.Amber`; the problem's text is the row's help and is
   listed in the selected system's panel under `ORDER`, with what it needs and which system gives it.
4. **An event nobody can see** (warning only, from compiled code): a component whose type carries an attribute
   named `ReplicatedAttribute` with a flags value that includes `Event` (read it by name through
   `GetCustomAttributesData`; the editor does not reference `CodexNetworking`). A system that has it in a filter
   (`ComponentUse.With`) and stands before every system that `Adds` it gets "it never sees one: the event is removed
   at the start of the next tick". The IL reader does not follow helpers, so this stays a warning.
5. **Editing**, for pipelines that come from a `*.pipeline.json` file. `PipelineDocument` holds the asset, its path,
   the text on disk, and undo as text steps (the pattern of `PrefabDocument`: a step is the selection and the
   file's text, at most 300):
   - `+ SYSTEM`: a search list of `SystemCatalog.Types`, those whose `[System]` names the row's category first;
     inserted after the selected row, inside its group;
   - `+ GROUP` (a name box), `GROUP` (the selected rows become a group), `UNGROUP`, rename;
   - `+ INCLUDE`: a group whose entries are another asset's; shown folded, its rows read-only and dimmed;
   - `DELETE` (Del), move up and down (Alt+Up, Alt+Down), drag a row onto a group or between rows;
   - toggles for `Active` and `NonPausable` on a system and on a group;
   - Ctrl+S saves (refuse when the file changed on disk, as prefabs do), Ctrl+Z and Ctrl+Y; unsaved text goes to
     `.codex/unsaved-pipelines` on exit and is taken up at the next start;
   - `NEW` makes an empty `Content/Pipelines/<name>.pipeline.json`.
   A pipeline built in code stays read-only; say so in its header row ("built in code: <Type.Method>").
6. **Command line:** `--check-pipelines` (no window): prints every order problem of every pipeline found and exits
   with 1 when there is an error. Pattern: `--check-particles` in `Program.cs`.
7. **The Godot dock:** it keeps editing flat files. When a file has an entry with `Group` or `Include`, show the
   rows read-only with the line "This pipeline has groups: edit it in CodexEditor (PIPELINES)" and disable `Save`.
   It must never write such a file.
8. A hand-built `EcsPipeline` (MassFrontier's `MatchPipeline.Build`) is not found by the catalog today. Do not
   change that here; note it in `Docs/Editor.md`.

Done when: GTA-Like's pipelines show as before (they are flat); a test `*.pipeline.json` with two levels of groups
shows, folds, edits, saves and reloads; captures of both (`--pipeline <name> --capture`) are in your report;
`--check-pipelines` prints a made-up order error.

## 3. Part B: camera and default frame

### B1. Camera components

New `Runtime/Cameras/Camera.cs`, namespace `CodexEngine.Cameras`. `System.Numerics` types only: `Runtime` does not
reference the framework.

```csharp
/// <summary>A view of the world from the entity's WorldTransform, looking along its -Z, +Y up.</summary>
public struct Camera : IComponent
{
    [Degrees, Range(0.02f, 3f)] public float FieldOfView;   // vertical, radians; unused when OrthographicHeight > 0
    public float Near, Far;
    [Tooltip("Above 0 the view is orthographic and this many metres high")] public float OrthographicHeight;
    [Tooltip("Among active cameras the highest draws")] public int Priority;
    static Camera Default => new() { FieldOfView = MathF.PI / 3, Near = 0.1f, Far = 1000 };
}
public struct ActiveCamera : IComponent { }             // tag: considered for drawing
[NotAuthored] public struct MainCamera : IComponent { } // tag: the one that draws; moved by CameraSystem when the winner changes
[NotAuthored] public struct CameraView : IComponent      // what everything downstream reads
{
    public Matrix4x4 View, Projection;                  // not jittered
    public Vector3 Position, Forward, Up;
    public float Aspect;
}
public sealed class CameraTarget { public int Width, Height; }   // service: the size the main camera draws to; the window sets it

public static class Cameras
{
    public static void Compose(in Camera camera, in WorldTransform at, float aspect, out CameraView view);
}

[System(ESystemCategory.LateUpdate)]
public sealed class CameraSystem : EcsSystem            // for every ActiveCamera with a WorldTransform: CameraView; then MainCamera
```

1. `Compose`: `Matrix4x4.CreateLookAt(position, position + forward, up)` and `CreatePerspectiveFieldOfView` or
   `CreateOrthographic`: the right-handed convention GTA-Like and the editor use.
2. The main camera is the active one with the highest `Priority`, the lowest entity id on a tie. The tag moves only
   when the winner changes (no structural change on an ordinary frame).
3. `CameraSystem` `Order().Needs<TransformsCurrent>(optional: true).Makes<CamerasComposed>()` (C1 makes the first).
4. These are presentation components: never simulation state, never replicated.
5. **This is the modular seam for conventions.** The contract is `CameraView`. A game whose view is built another
   way (Griefborn mirrors X) lists its own system in place of `CameraSystem`; nothing downstream names
   `CameraSystem`. Say this in the README paragraph you add.
6. A camera is an entity like any other: it can be a child of a car, be authored in a prefab or a scene, and be
   moved by a game's own controller system writing its `LocalTransform`.

Tests: `Compose` against hand-made matrices (perspective and orthographic); the main camera by priority and by id;
no `ActiveCamera` means `CameraSystem` is not ticked.

### B2. The frame's shared state

New folder `Rendering/Frame/`.

```csharp
public sealed class FrameContext : IDisposable          // a service of the world whose Draw category is ticked
{
    public FrameContext(GraphicsDevice gpu, string effects, string textures);   // folders of compiled effects and of textures

    public readonly GraphicsDevice Gpu;
    public RenderQuality Quality;                       // the game sets it; passes read it
    public float Seconds, Delta;                        // the picture's clock; the game sets them before ticking Draw
    public RenderTarget2D Output;                       // null: the back buffer
    public Rectangle Area;                              // where in Output; empty: all of it

    // this frame's camera, filled by FrameBeginPass from the MainCamera's CameraView
    public Matrix View, Projection, Jittered; public Vector3 Eye, Forward;
    public readonly BoundingFrustum Frustum;            // one object, set each frame

    // the sun: FrameBeginPass takes them from the first SunLight entity when there is one, else they are as the game left them
    public Vector3 SunDirection, SunColor, SkyColor;

    public RenderTarget2D Scene;                        // HDR scene; made and remade by FrameBeginPass
    public Texture2D Shown;                             // the picture so far: what the next full-screen pass reads

    // the parts; one a game does not want stays null and its pass must be off
    public DirectionalShadowMap SunShadows; public ClusteredLights Lights; public LocalShadowAtlas LocalShadows;
    public ScreenSpaceAmbientOcclusion Occlusion; public TemporalAntialiasing Temporal;
    public PostProcessing Post; public PostStack Stack; public CrossCubeSkybox Sky;
    public StaticMeshRenderer Meshes; public MeshLibrary Library;

    public readonly DrawList Opaque = new(), Blended = new(), Casters = new();
    public readonly List<EcsWorld> LightWorlds = new(); // worlds whose LocalLights the clusters collect
}

public struct DrawItem { public StaticMeshRenderer.Batch Mesh; public Matrix World; public Vector3 Tint; public float Opacity; public BoundingSphere Bounds; public int Entity; }
public sealed class DrawList { public int Count; public DrawItem[] Items; public void Clear(); public ref DrawItem Add(); }  // grows by doubling and keeps the larger array

public sealed class MeshLibrary                         // Symbol of a .brm file -> an uploaded batch and its bounds, loaded on first use
{
    public MeshLibrary(StaticMeshRenderer meshes, string content);
    public bool TryGet(Symbol mesh, out StaticMeshRenderer.Batch batch, out BoundingSphere bounds);
}
```

New in `Runtime/Lighting`: `public struct SunLight : IComponent { public Vector3 Color; public float Intensity; }`
with a `Default`; its direction is the entity's `WorldTransform` forward (-Z). Authorable, so a scene can hold its
sun.

`MeshGatherSystem` (`[System(LateUpdate)]`, in `Rendering/Frame/`): over `MeshRef` + `WorldTransform`, finds the
batch in the library, tests the bounds against `FrameContext.Frustum`, and adds a `DrawItem` to `Opaque`, or to
`Blended` when `MeshRef.Opacity < 1`; an item the sun's map `Reaches` also goes to `Casters`. It
`Needs<CamerasComposed>` and `Makes<DrawListsFilled>`. The lists are cleared by `FrameBeginPass` of the frame
before, so gather runs after the previous frame's draw and before this one's: put the clearing where that holds and
state it in a comment.

Conversion between `System.Numerics.Matrix4x4` and the framework's `Matrix`: look for an existing helper in
`Rendering` first; if there is none add one static class there.

### B3. The passes and the default order

A pass is a thin system that calls a part exactly as `README.md` says. The parts do not change (B4 adds checks to
them) and can still be called by hand.

```csharp
public abstract class FramePass : EcsSystem
{
    protected readonly FrameContext Frame;
    protected FramePass(EcsWorld world) { Frame = world.Service<FrameContext>(); }
    /// <summary>Called when the list is made and when the targets were made again: add a line for each thing that is wrong.</summary>
    public virtual void Check(List<string> problems) { }
}
```

Marker structs in `Rendering/Frame/FrameMarks.cs`: `FrameOpen`, `ClustersBuilt`, `SunShadowsDrawn`,
`LocalShadowsDrawn`, `SceneOpen`, `OpaqueDrawn`, `SurfaceDepthReady`, `SceneDrawn`, `SceneResolved`, `FrameShown`.

| # | Pass | Does (in the README's words for the part) | Needs | Makes |
| --- | --- | --- | --- | --- |
| 1 | `FrameBeginPass` | takes the main camera; makes or remakes `Scene` for `Area` and `Quality`; `Temporal.Jitter` into `Jittered` when the tier smooths in time, else `Jittered = Projection`; sets `Frustum`; clears the lists of the last frame after they were drawn | `CamerasComposed`, `DrawListsFilled` (optional) | `FrameOpen` |
| 2 | `LightClusterPass` | `Lights.Begin`, `Collect(world, Seconds)` for each of `LightWorlds`, `Build(View, Jittered, world.Jobs)` | `FrameOpen` | `ClustersBuilt` |
| 3 | `SunShadowPass` | `Aim`, `Position(Eye, Forward)`, `Begin`, for each cascade `BeginCascade` and the `Casters` that pass `Intersects` | `FrameOpen` | `SunShadowsDrawn` |
| 4 | `LocalShadowPass` | `Select(Lights, Eye, Frustum)`, `Begin`, while `NextFace` the casters that pass `Intersects`, `Apply(Lights)` | `ClustersBuilt` | `LocalShadowsDrawn` |
| 5 | `SkyPass` | `Occlusion.BeginScene(Scene)` and the sky with the `SceneOnly` blend, or the sky then `BeginOpaque` (README, `ScreenSpaceAmbientOcclusion`) | `FrameOpen` | `SceneOpen` |
| 6 | `OpaquePass` | binds the receivers (`SunShadows.BindReceiver`, `Lights.Bind`, `LocalShadows.BindReceiver`), `Meshes.Camera`, draws `Opaque` | `SceneOpen`, `ClustersBuilt`, `SunShadowsDrawn` (optional), `LocalShadowsDrawn` (optional) | `OpaqueDrawn` |
| 7 | `OcclusionPass` | `Occlusion.Apply(Jittered, radius, strength)` from `Quality`, or `EndOpaque` when the tier has none | `OpaqueDrawn` | `SurfaceDepthReady` |
| 8 | `TransparentPass` | draws `Blended` back to front | `SurfaceDepthReady` | `SceneDrawn` |
| 9 | `TemporalResolvePass` | `Shown = Temporal.Resolve(Scene, Occlusion.Surfaces, View, Projection)` | `SceneDrawn`, `SurfaceDepthReady` | `SceneResolved` |
| 10 | `PostPass` | `Post.Depth`, `Post.Camera(View, Projection)`, `Post.FrameSeconds`, `Post.Render(Shown ?? Scene, Stack, Output)` | `SceneDrawn`, `SceneResolved` (optional), `After<TemporalResolvePass>` | `FrameShown` |

```csharp
public static class StockFrame
{
    /// <summary>The default order: LateUpdate has CameraSystem and MeshGatherSystem; Draw has the group "Frame".</summary>
    public static PipelineAsset Default();
    /// <summary>Switches off the passes a tier does not use (temporal smoothing, occlusion, local shadows).</summary>
    public static void Apply(PipelineHost host, RenderQuality quality);
    /// <summary>Runs every FramePass.Check of the host's Draw category; throws listing what is wrong.</summary>
    public static void Check(PipelineHost host);
}
```

`Default()`'s `Draw` list is one group so a game can include it whole or take it apart:

```
Frame
  FrameBeginPass
  LightClusterPass
  Shadows      SunShadowPass, LocalShadowPass
  Scene        SkyPass, OpaquePass, OcclusionPass, TransparentPass
  Finish       TemporalResolvePass, PostPass
```

How a game uses or replaces it (write these three as the README's examples):

- as it is: `new PipelineHost(world, StockFrame.Default())`, tick `LateUpdate` then `Draw`;
- changed: `var frame = StockFrame.Default(); frame.Find(ESystemCategory.Draw, "Frame/Scene").Children.Insert(2, new PipelineEntry { Name = typeof(MyDecalPass).FullName });`
  with `MyDecalPass` stating `Needs<OpaqueDrawn>()`;
- its own: a list of its own passes over the same `FrameContext`, or no list at all and the parts called by hand.

Rules:

1. A pass draws with the stock effects only (`Rendering/Shaders`: `Surface.slang`, `CrossCubeSky.slang`,
   `AmbientOcclusion.slang`, `Temporal.slang`, `Post.slang`, `ShadowTiles.slang`). A game's own effects mean a game's
   own pass.
2. A pass whose part is null and which is on is a `Check` problem, not a null reference in the middle of a frame.
3. No pass allocates once warm. A pass that sorts (`TransparentPass`) sorts an array it keeps.
4. `StockFrame.Default` is a public static method returning a `PipelineAsset`, so the editor's `PIPELINES` view
   lists it when `Rendering` is among the assemblies it scans; make it so (the catalog scans `project.Assemblies`:
   add the engine's own `CodexEngine.Rendering` assembly to what it scans).

### B4. Frame checks

1. **Out of turn** (compiled only under the symbol `CODEX_FRAME_CHECKS`, which the Debug configuration defines):
   each part keeps a small state of its own and throws `InvalidOperationException` naming both calls.
   - `ClusteredLights`: `Begin` -> `Add` / `Collect` any number -> `Build` -> `Bind` any number. `Build` with no
     `Begin` since the last `Build`, `Bind` with no `Build` since the last `Begin`.
   - `DirectionalShadowMap`: `Position` -> `Begin` -> `BeginCascade` -> `BindReceiver(…, true)`.
   - `LocalShadowAtlas`: `Select` -> `Begin` -> `NextFace` until false -> `Apply` -> `BindReceiver`.
   - `ScreenSpaceAmbientOcclusion`: (`BeginScene`) -> `BeginOpaque` -> `Apply` or `EndOpaque`.
   - `TemporalAntialiasing`: `Jitter` -> `Resolve`, once each a frame.
   Use `[Conditional("CODEX_FRAME_CHECKS")]` methods and keep the state fields under `#if`, so a Release build has
   neither. These guard a game that calls the parts by hand, which is every game today.
2. **Targets** (`FramePass.Check`): `TemporalResolvePass`: the scene is not multisampled. `OcclusionPass` /
   `SkyPass`: the scene was made with `RenderTargetUsage.PreserveContents` when `BeginOpaque` is used. Any pass:
   its part is not null. `FrameBeginPass` calls `StockFrame.Check` after it made or remade the targets.
3. **Sampler slots** (section 8, fact 4): if a compiled effect's reflection lists its sampler bindings, then under
   `CODEX_FRAME_CHECKS` `BindReceiver` and `Bind` verify the effect declares the part's sampler at its reserved slot
   (1 sun shadows, 2 probes, 4 clusters, 5 local shadows) and throw otherwise. If it does not, skip this item and
   say so.

Done when (B as a whole): the editor's prefab view is drawn through `StockFrame.Default()` with a camera entity
whose `CameraView` the editor's `EditorView` writes (the editor's own camera system), lit by a default sun, with sun
shadows; a capture before and after is in your report; the `PIPELINES` view lists the stock frame with its groups; a
test builds the stock asset on a world with a null device where that is possible (order check only) and shows that
swapping two passes fails naming both and that inserting a pass with `Needs<OpaqueDrawn>` between `OpaquePass` and
`OcclusionPass` builds.

## 4. Part C: scene graph

Design: `Docs/Scenes-and-level-editor.md` section 3. One package.

### C1. Transforms that keep themselves current

File: `Runtime/Entities/Authoring.cs` (or a new `Runtime/Entities/Transforms.cs` beside it).

```csharp
[NotAuthored] public struct TransformMoved : IComponent { }        // tag on the root of a tree whose WorldTransforms are stale
public struct TransformsCurrent { }                                 // order mark

public static partial class Transforms
{
    public static void Set(EcsWorld world, int id, in LocalTransform local);   // writes it and tags id
    public static void Touch(EcsWorld world, int id);                           // tags id: its WorldTransform was written by hand
    public static void TouchAll(EcsWorld world);                                // tags every entity that has children and no parent (after a restore)
}

[System(ESystemCategory.LateFixedUpdate | ESystemCategory.LateUpdate)]
public sealed class TransformSystem : EcsSystem
```

1. `TransformSystem`: for each entity with `TransformMoved`: if an ancestor is tagged too, only remove the tag (the
   ancestor covers it); else `Transforms.Update(world, id)` and remove the tag. Removing the tag is a structural
   change: it is a plain system, a sync point. `Order().Makes<TransformsCurrent>()`. With no tagged entity its
   filter is empty and it is not ticked.
2. A root with no parent takes its `WorldTransform` from its `LocalTransform`, as `Transforms.Update` does today.
   A **driven root** is one whose `WorldTransform` a game writes from its own pose components and then `Touch`es:
   for it `Transforms.Update` must not overwrite the root's `WorldTransform`. Give `Update` a form that starts below
   the root (`UpdateBelow(world, root)`), and have the system use it for a tagged entity that has no
   `LocalTransform`.
3. `WorldTransform` is derived: not simulation state. After a rollback a game calls `TouchAll`. Do not register it
   anywhere as state.
4. One scale per transform stays. Nothing is inherited but the transform.
5. `SetParent` leaves transforms as they are (it says so). Add `Transforms.SetParentKeepingPlace(world, child,
   parent)`: reparents and writes the child's `LocalTransform` so its `WorldTransform` does not change
   (`Transforms.Relative`); the editor's tree drag already does this somewhere: reuse, do not duplicate.

Tests: move a root, tick, read a grandchild; a tagged child under a tagged root is updated once; a driven root keeps
the `WorldTransform` it was given and its children follow; nothing tagged means the system is not ticked (count
ticks); 10,000 moves and ticks of a 3-level tree allocate nothing.

## 5. Part D: scenes and the scene editor

Design: `Docs/Scenes-and-level-editor.md` sections 2, 4 and 7. A scene is a prefab-shaped file; the editor edits it
with the prefab document's tools.

### D1. Scene files and `SceneSource`

New `Runtime/Scenes/`. No device, no window: tests cover it.

```
Content/Scenes/<name>/scene.json                  root, settings, what has no place, the id counter
Content/Scenes/<name>/cells/<x>_<z>.scene.json    the root-level entities standing in that source cell
Content/Scenes/<name>/layers/<layer>.scene.json   a layer kept apart
Content/Scenes/<name>/terrain/                    part E
```

1. Every `*.scene.json` is a `PrefabFile` (`Version`, `Nodes`): read and written by `PrefabFile` itself. `scene.json`
   carries one more top-level number, `"NextId"`: extend `PrefabFile` to keep unknown top-level members and expose
   this one, without changing what a prefab file writes.
2. Node ids are unique in the whole scene. A new entity takes `NextId`. The id is the entity's **stable id**
   (playbook 8.7). An entity inside a nested prefab is named by the instance's id and the inner path.
3. Components (new, `Runtime/Scenes/SceneComponents.cs`, all authorable):
   `SceneGrid { float CellSize }` on the root (0: no cells); `SceneLayer { Symbol Name }` on an entity kept in a
   named layer; `GroundSnap { float Offset; bool Lean }`; `[NotAuthored] FromScene { int StableId }` on what a scene
   spawned.
4. `SceneSource`:

```csharp
public sealed class SceneSource
{
    public static SceneSource Open(string folder, PrefabLibrary prefabs);   // reads scene.json, lists cells and layers, loads none
    public string Name { get; }
    public float CellSize { get; }
    public IReadOnlyList<(int X, int Z)> Cells { get; }
    public IReadOnlyList<string> Layers { get; }
    public EcsWorld World { get; }                       // the scene's entities as live entities, as PrefabLibrary.World holds prefabs
    public int Root { get; }
    public void LoadCell(int x, int z); public void LoadLayer(string name); public void LoadAll();
    public void Unload(int x, int z);
    public int StableIdOf(int id);                       // the scene node id; for an inner entity of a nested prefab, a hash of the instance id and the path
    public bool IsScenery(int id, Func<Type, bool> copied);   // has MeshRef and no copied component
}
```

   Loading resolves nested prefabs with `PrefabLibrary.Resolve`, makes the entities with `CreateConsecutive` as
   prefabs are made, and runs `Transforms.Update` on what it loaded.
5. Which file an entity is saved to: its layer's file when it has `SceneLayer`; else the cell its root's world
   position falls in when `CellSize > 0`; else `scene.json`. Children go with their root.

Tests: a scene of three nested prefabs across two cells loads, reports stable ids equal on two runs, and saves back
to the same bytes; an entity moved across the border changes file and keeps its id; a missing prefab key is an error
naming the node.

### D2. The scene document in the editor

Files: new `Editor/SceneDocument.cs`, new `Editor/SceneView.cs`, `Editor/EditorApp.cs`, `Editor/EditorProject.cs`
(key `Scenes`, default `Content/Scenes`), `Editor/Program.cs` (`--scene <name>`; the existing `--at x,y,z` places
the view in a scene too).

1. `SCENES` (key N) is a fourth mode beside prefabs, `PARTICLES` and `PIPELINES`. Follow how particles were added
   (section 1.2). Replace the two mode bools with one enum while you are there; keep keys O and P.
2. **Do not copy `PrefabDocument`.** Pull what both documents need into a shared base (entity tree in an `EcsWorld`,
   `EditorNode`, selection, `Set` / `Remove` / `Revert`, `Grab` / `Carry`, `Reparent`, `AddChild`, `Delete`,
   `Duplicate`, `MakePrefab`). The prefab document keeps one file; the scene document has many **parts** (a part is
   one file: `scene.json`, a loaded cell, a layer) over one world.
3. Undo in a scene: a step is the selection and, for each part the change touched, that part's text before. Undoing
   rebuilds only those parts. Whole-scene text per step is not acceptable for a scene of thousands of nodes.
4. Save writes every changed part, moves an entity to another part when rule D1.5 says so, and refuses a part whose
   file changed on disk (as prefabs do), naming it. Unsaved parts go to `.codex/unsaved-scenes/<scene>/`.
5. Left: the scene list, then the tree of what is loaded, grouped by part. Right: the inspector, unchanged.
6. The view is drawn through the stock frame (B3). Entities with `Camera` draw a frustum outline; `LOOK THROUGH`
   shows the view of the selected camera until Esc. Entities with `SunLight` draw an arrow.
7. Picking must not test every triangle of every mesh: test the ray against each mesh's bounding sphere first, then
   triangles of those hit, nearest first.
8. A fly camera for scenes: right mouse held, WASD and QE, wheel changes speed in steps, Shift is faster. W, E, R,
   S and D have other meanings in the editor today (handle modes, save, duplicate): they fly only while the right
   button is held. The orbit camera stays for prefabs. `F` frames the selection in both. A top-down orthographic view on key 7.
9. Grid: the scene's `SceneGrid` cells as lines when it has a cell size; the 1 m grid fades out with distance and is
   no longer capped at 30 m in this mode.

Done when: a one-file scene of nested prefabs from GTA-Like's `Content/Prefabs` can be made, edited (move, turn,
size, reparent, copy, delete, component edits, undo, redo), saved, closed and reopened with the same picture
(captures in the report).

### D3. Cells and layers

1. A scene with `SceneGrid.CellSize > 0` loads only the cells near the view, through `WorldStreamer<T>`
   (`Runtime/Streaming/WorldStreamer.cs`) with an editor cell source: `Load` parses the file on a worker, `Activate`
   makes the entities. A cell with unsaved changes is never unloaded.
2. Layers panel: every layer with show, hide and lock; `MOVE TO LAYER` for the selection. Hidden and locked are
   editor state kept in `.codex/`, not in the scene.
3. Search and `SELECT BY COMPONENT` run over files (parse, do not load), then load the cells of what was found.
4. Overlays: source cell borders, which cells are loaded, which have unsaved changes.

Done when: a made-up scene of 20,000 placed prefabs over 100 cells opens in under five seconds to a movable view,
holds 30 frames a second while flying (print the frame time), and an edit in one cell saves only that cell's file.

### D4. Placing tools

1. A prefab palette (the prefab list, with the ten last used on top). Click places on the surface under the mouse
   (terrain or mesh); the new entity gets `GroundSnap`. Drag paints with a spacing and a random turn about Y; Ctrl
   snaps to the grid step (a number in the top bar, default 1 m).
2. `[Box]` on a `Vector3` of half extents and `[Path]` on an entity whose children are its points: new attributes
   beside `[Sphere]` in `Runtime/Entities/Authoring.cs`, drawn and dragged in the view from the attribute alone
   (find where `SphereAttribute` is read in `EditorApp.cs` and generalize it).
3. Symmetry: off, mirror X, mirror Z, both, or N turns about the scene's centre. With it on, placing, moving,
   turning, deleting and duplicating act on the mirrored partners too. A partner is found by a `SymmetryOf { int
   StableId; byte Index }` component the editor writes when it makes one (authorable, so it is saved).

### D5. Generated layers

A layer file written by a tool, marked `"Generated": true` at its top level, opens read-only. Changing one of its
entities in the editor is refused with the offer `OVERRIDE HERE`: the scene then nests that file as a prefab (a
node with `Prefab` naming the layer file) and keeps the change in `Inside` and a deletion in `Removed`, as any
nested prefab does. An override whose target id is gone after a regeneration is listed in a `LOST OVERRIDES` panel,
never dropped silently. Depends on D3.

## 6. Part E: terrain

Design: `Docs/Scenes-and-level-editor.md` section 5. It must serve an integer lockstep game (MassFrontier: a height
grid of 257 × 257 samples 2 m apart, heights in whole centimetres, byte grids for cover, passability and ground
material) and a streamed float one.

### E1. Data and query

New `Runtime/Terrain/`.

```csharp
public struct TerrainRef : IComponent                   // on a scene entity; a scene without one has no terrain
{
    [AssetPath("")] public Symbol Folder;               // Scenes/<name>/terrain
}

public sealed class TerrainSettings                      // terrain.json
{
    public float Spacing, Step, Base; public int TileSamples;      // TileSamples = 2^n + 1; height = Base + sample * Step
    public TerrainMaterial[] Materials; public TerrainLayerSettings[] Layers;
}
public sealed class TerrainLayerSettings { public string Name; public float Cell; public Dictionary<string, byte> Values; public bool Derived; }

public sealed class Terrain                              // a service; tiles are added and removed as they stream
{
    public Terrain(TerrainSettings settings);
    public void Add(int tileX, int tileZ, ushort[] heights); public void Remove(int tileX, int tileZ);
    public bool TryHeight(float x, float z, out float height);     // the surface's two-triangle cell, diagonal (i, j) to (i + 1, j + 1)
    public bool TrySample(int sampleX, int sampleZ, out ushort sample);
    public bool TryHeightSteps(long xMillimetres, long zMillimetres, out long steps);   // integer arithmetic only; the same triangle
    public bool TryNormal(float x, float z, out Vector3 normal);
    public TerrainLayer Layer(string name);              // byte grid: At(x, z), tiles added with the terrain's
    public int Revision(int tileX, int tileZ);           // raised by an edit; renderers and bodies rebuild on change
}
```

1. Files: `terrain.json`; per tile `h_<x>_<z>.r16` (raw little-endian 16-bit, `TileSamples` squared, edges shared
   with the neighbours), `w_<x>_<z>.png` (RGBA weights of up to four materials; the tile's four are listed in
   `tiles.json`), `<layer>_<x>_<z>.png` (8-bit) for each declared layer.
2. **One definition of the surface.** Port the arithmetic of `MapData.Height` in
   `C:\C# projects\MassFrontier\Game\Map\MapData.cs` (read-only reference) for `TryHeightSteps`; `TryHeight` uses the
   same triangle in floats. The drawn mesh and the collision body must use the same diagonal.
3. A layer's cell size may differ from the height spacing. `Derived` layers are files a game's bake writes; the
   engine only reads and shows them.

Tests: the integer and float queries agree to within `Step` on 100,000 random points; a tile's edge equals its
neighbour's; a made-up 257² grid written and read back is equal; the integer query equals the ported formula on the
same grid.

### E2. Picture and collision

1. `TerrainRenderer` (`Rendering/TerrainRenderer.cs`): a tile is square patches of 32 × 32 cells; four index
   buffers for four levels of detail with skirts; a patch is a `VisibilityItem`; material blend of the tile's four
   through `LitSurface.inc.slang` (`GatherLight`, `ShadeSurface`), so terrain takes sun shadows, local lights and
   fog like any surface. New shader `Rendering/Shaders/Terrain.slang`. A `TerrainPass` (`Needs<SceneOpen>`,
   `After<SkyPass>`, `Before<OcclusionPass>`) draws it; `StockFrame.Default()` lists it in `Scene`, switched off
   when the context has no terrain.
2. Collision: `CollisionNode.AddHeightField(ReadOnlySpan<float> heights, int side, float spacing)` in
   `Runtime/Physics` (section 8, fact 5). **No backend type in its signature.** One body per tile, rebuilt when the
   tile's `Revision` changes.
3. Before this package, do `Docs/Modularity.md` M1: the two public members that name `float3` and
   `IndexedTriangle` (`CollisionNode.AddMesh`, `PreparedShape.Mesh`) become internal, with the flat `float` / `int`
   forms public. GTA-Like's `Game/Services/CityWorld.cs` uses one of them: list it in your report as a break the
   game must follow; do not edit the game.

Done when: a 4-tile terrain draws lit and shadowed in the editor with levels of detail switching without cracks, a
ray cast down and `TryHeight` agree to a centimetre at 1,000 points.

### E3. Brushes

Terrain mode (key T) in the scene view. Brushes work on the height and layer arrays on the CPU, raise the tile's
`Revision`, and re-upload only the touched patches.

1. Shape: raise, lower, smooth, flatten to the height under the first click, set a height, noise, stamp a 16-bit
   image. Size, strength and falloff in the top bar; `[` and `]` change the size.
2. Paint: a material (the tile's list of four gains it; a fifth is refused with a message), or a value of a
   declared layer shown as a coloured overlay from the layer's `Values`.
3. `PLATEAU`: heights snap to named levels listed in `terrain.json` (`"Levels": [0, 6, 12]`). `RAMP`: two clicks
   and a width make an even slope between them. `CLIFF`: steepens the border between two levels.
4. Symmetry (D4.3) applies to every brush.
5. Entities with `GroundSnap` under an edited area are re-seated when the stroke ends.
6. Undo: a step keeps the changed rectangle's samples before and after, per tile, not tiles.
7. Import and export the whole terrain as one 16-bit image (section 8, fact 6), and `NEW TERRAIN` (size, spacing,
   tile size) on a scene that has none.

Done when: a map shaped like MassFrontier's (256 m playable inside 512 m, two start plateaus, three ramps, mirrored)
can be made from nothing in the editor; captures in the report.

## 7. Part F: bake and play

1. `SceneBake` (`Runtime/Scenes/SceneBake.cs`, no device): `Bake(SceneSource source, string output, SceneBakeOptions
   options)` writes per run-time cell: the scenery as draw items (mesh, world matrix, bounds), one prepared static
   collision mesh, the spawn list (prefab key, world transform, changed fields, stable id), the terrain tiles.
   `options.Copied` is the game's predicate (`PrefabLibrary`'s `copied`); `options.CellSize` the run-time cell size
   (0: one cell).
2. `SceneCells : ICellSource<SceneCell>` (`Runtime/Scenes/`, with the upload half in `Rendering`): `Load` on the
   streamer's workers reads a baked cell and prepares its collision shape; `Activate` adds the bodies, adds the
   terrain tiles to the `Terrain` service and spawns the list through `PrefabLibrary` with `FromScene`;
   `Deactivate` undoes it. The scenery goes to a `VisibilityGrid` and a `SceneryGatherSystem` feeds the draw lists.
3. Checks the bake makes, each an error naming the node: an id used twice, a prefab key that does not exist, an
   override whose target is gone, a `GroundSnap` entity more than its offset from the ground, an entity outside the
   terrain.
4. `codex.project.json` keys `Bake` and `Play`: command lines the editor runs with `{scene}` and `{at}` filled in.
   `BAKE` runs the first and shows its output in a panel; `PLAY HERE` saves, bakes and runs the second. A game's own
   bake is an ordinary program that uses `SceneSource`: the editor knows nothing of what it writes. A layer marked
   `Derived` is re-read after `BAKE`.
5. Live link: `SceneCells.Watch()` re-reads a baked cell whose file changed and replaces it in the world; off unless
   called.
6. `--bake <scene>` on the editor's command line runs the stock bake with no window.

Done when: the D3 test scene bakes, streams into a test world through `WorldStreamer<SceneCell>` with stable ids
equal on two runs, and a change saved in the editor and baked shows in a second process that called `Watch()`.

## 8. Facts to verify first

I did not confirm these. Check each before the package that leans on it (rule 0.4.7).

| # | Fact assumed | Package | If false |
| --- | --- | --- | --- |
| 1 | `System.Numerics.Matrix4x4.CreateLookAt` / `CreatePerspectiveFieldOfView` give the same numbers as the framework's `Matrix` forms (depth 0 to 1) | B1 | build the projection by hand to the framework's layout |
| 2 | `Draw(Batch, Matrix, technique, everySurface)` and `DrawBlended` take no tint or opacity today; the stock `Surface` effect may have a parameter that can carry `MeshRef.Tint` and `Opacity` | B2 | ignore tint in the stock frame and report it as a gap |
| 3 | The engine's compiled effects reach an application's output folder so a `FrameContext` can load them by folder (the particle view already loads one: see how) | B2 | add the copy step to `Rendering`'s project and say so |
| 4 | A compiled effect's reflection lists sampler bindings by slot (`Framework/Vulkan/EffectProgram.cs`); the four reserved slots themselves are stated in `README.md` | B4.3 | skip B4.3 |
| 5 | The Jolt binding has a height field shape | E2 | build a triangle mesh per tile with `PreparedShape.Mesh(float, int)` |
| 6 | 16-bit greyscale PNG can be read and written with what the engine has | E3 | import and export `.r16` only |
| 7 | `PhysicsStepSystem` and `BodySampleSystem` are always listed together, step first | A3 | make the need optional |
| 8 | The names of the stock shadow techniques (`StaticShadow`, `AnimatedShadow`) and how casters are drawn with them | B3 | read `StaticMeshRenderer` and GTA-Like's `CityRenderer` |
| 9 | Nothing in the three games switches on `ESystemCategory` exhaustively or stores its numeric values | A4 | report where |

## 9. Order and dependencies

| Step | Packages | Needs | Size |
| --- | --- | --- | --- |
| 1 | A1, A2 | - | M |
| 2 | A3, A4 | A2 | M |
| 3 | A5 | A1 to A4 | M |
| 4 | C1 | A3 (for the mark) | S |
| 5 | B1, B2 | C1 | M |
| 6 | B3, B4 | B2, A3, A4 | L |
| 7 | D1 | C1 | M |
| 8 | D2 | D1, B3 | L |
| 9 | M1 (physics signatures), E1 | - | M |
| 10 | E2, E3 | E1, B3, D2 | L |
| 11 | D3, D4 | D2 | L |
| 12 | F | D3, E1 | L |
| 13 | D5 | D3 | M |

Steps 1 to 3 are what `Docs/Handoff-2-parallel-systems.md` waits for. Stop after each step and report; do not run
several steps into one change.

## 10. What to report after each step

- What was built, by package, with the files.
- The tests added and their result (the runner's output), and for editor work the captures.
- Every public member of the engine whose signature or meaning changed, and which game uses it (search the three
  game folders read-only).
- Each section 8 fact you checked and what you found.
- What you left out or could not do, and why.
- What you deleted and what you kept.
