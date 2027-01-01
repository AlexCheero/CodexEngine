# CodexEngine for agents

Read this first when you work on the engine or on a game that uses it. It says where things are, how to build and prove a change,
and which calls to use. `AGENTS.md` holds the rules and wins over this file. The details are in the documents of section 9:
open the one that covers your task, not all of them. `AgentGuideTests` checks that the paths named here exist and that the example of section 4 runs.

Contents: 1 the engine in a minute, 2 where things are, 3 build, test, run, 4 a feature from end to end, 5 the ECS on one page,
6 recipes, 7 mistakes that cost time, 8 before you say it is done, 9 which document for what.

## 1. The engine in a minute

- C# on .NET 10. 3D, ECS-first, for Windows. The libraries, the tools and the tests also build and run on Linux.
- All state is in components of an `EcsWorld`. All behaviour is in systems, listed in order in a pipeline asset (`*.pipeline.json` or
  code). Shared objects are services of the world.
- A game is two projects: `Game/` (the simulation; references `Runtime`, perhaps `CodexNetworking`, never a window or a picture) and
  `Client/` (window, input, frame, sound). The engine is the game's submodule `Engine`.
- What another game could use goes into the engine; rules, tuning and content of one game stay in that game.
- Every part is opt-in: a system the game lists or a service it sets.

## 2. Where things are

References go down this list, never up, and there are no cycles.

| Folder | Holds | Main namespaces | May reference |
| --- | --- | --- | --- |
| `CodexECS` | worlds, pools, filters, systems, pipelines, jobs, command buffers, state capture | `CodexECS` | nothing |
| `CodexNetworking` | transport, serialization, rollback, state sync, input sync, fixed point | `CodexNetworking.*` | `CodexECS` |
| `Runtime` | everything of a simulation, and all file formats: physics, prefabs, scenes, terrain, navigation, streaming, animation, AI, saves, input actions, text, timelines, console | `CodexEngine.Runtime`, `CodexEngine.Navigation`, and one for each feature | `CodexECS`, Jolt |
| `Framework` | the XNA-shaped API over Vulkan, SDL3 and OpenAL | `Microsoft.Xna.Framework` | the BRUTAL bindings |
| `Rendering` | the frame, materials, meshes, lights, water, particles, decals; Slang sources in `Rendering/Shaders` | `CodexEngine.Rendering`, `CodexEngine.Rendering.Frame` | `Runtime`, `Framework` |
| `Devices` | keyboard, mouse, gamepad to input actions; sound components to sound | `CodexEngine.Devices` | `Runtime`, `Framework` |
| `Ui` | screens made with Gum | `CodexEngine.Ui` | `Runtime`, `Framework`, `ThirdParty/Gum` |
| `Import` | glTF, OBJ, FBX, textures, sounds to the engine's formats | `CodexEngine.Import` | `Runtime`, `Framework`, `Rendering` |
| `Export` | packs a game for players | `CodexEngine.Export` | `Runtime`, `Import` |
| `EditorApi` | the contract for a game's extensions of the editor | `CodexEngine.EditorApi` | `Runtime` |
| `Editor` | `CodexEditor`; no game code | `CodexEngine.Editor` | all of the above but the network |
| `Tools` | command line tools, build targets, generators; `Tools/Native` builds native libraries for phones | | |
| `Audio` | sound budgets, banks and music streams; compiled into `Framework` | `CodexEngine.Audio` | |
| `Godot` | the older Godot integration | | `Runtime` |
| `Samples/Pond`, `Templates/CodexGame` | a small complete game; what a new game is made from | | |
| `Tests/CodexEngine.Tests` | all tests, one file for each feature | `CodexEngine.Tests` | everything |

To find the code of a feature, look for its folder in `Runtime` first, then for the same name in `Rendering` (the picture of it) and
`Editor` (the view of it). A game in the same shape as yours to copy from: `Samples/Pond`.

**Where does new code go?**

| It is | Put it in |
| --- | --- |
| data, rules or a query without a picture | `Runtime/<Feature>` |
| a pass of the frame, a renderer, a shader | `Rendering` |
| something that reads devices or plays sound | `Devices` |
| a storage or scheduling matter of any ECS game | `CodexECS` |
| a file format | the reader and writer in `Runtime`, the importer in `Import` |
| a tool window or gizmo of one game | the game, through `EditorApi` |
| the rules, numbers or names of one game | the game |

## 3. Build, test, run

.NET SDK 10. On Linux, if `dotnet` is missing: `apt-get install dotnet-sdk-10.0`. `-p:NuGetAudit=false` saves a slow network check.

```bash
# everything: libraries, shaders, tools, editor, sample
dotnet build CodexEngine.sln -c Release -p:NuGetAudit=false --nologo -v minimal

# one library and what it needs
dotnet build Runtime -c Release -p:NuGetAudit=false --nologo -v q

# tests whose Class.Name holds the text; without a text, all of them
dotnet build Tests/CodexEngine.Tests -c Release -p:NuGetAudit=false --nologo -v q
dotnet Tests/CodexEngine.Tests/bin/Release/net10.0/CodexEngine.Tests.dll PrefabTests
```

The whole suite takes minutes. Build once, then run shards side by side; each prints `<n> passed, <m> failed` and exits with 1 on a failure:

```bash
T=Tests/CodexEngine.Tests/bin/Release/net10.0/CodexEngine.Tests.dll
for i in 1 2 3; do dotnet $T --shard $i/3 > /tmp/shard$i.txt & done; wait
tail -qn1 /tmp/shard?.txt; grep -h FAIL /tmp/shard?.txt
```

`RasterRefreshTests.RefreshCost` has a limit in milliseconds and needs four free threads: when it fails beside other shards, run it alone before you blame your change.

What can exist once in a process (Gum, so `UiHost` and `UiStage`) is tested in a process of its own: `UiRunTests` starts this program again with one part of itself. Add an interface test there, as another part.

Coverage, with the tools `dotnet-coverage` and `dotnet-reportgenerator-globaltool` (it follows those other processes):

```bash
dotnet-coverage collect -f cobertura -o /tmp/cov.xml "dotnet Tests/CodexEngine.Tests/bin/Release/net10.0/CodexEngine.Tests.dll --gpu"
reportgenerator -reports:/tmp/cov.xml -targetdir:/tmp/cov "-assemblyfilters:+Codex*;-CodexEngine.Tests"
```

| Option | Does |
| --- | --- |
| `<text>` | only tests whose `Class.Name` holds it |
| `--shard i/n` | every n-th test, from the i-th |
| `--gpu` | also the tests marked `[Test(Gpu = true)]`. They need Vulkan 1.3; without a graphics card, Mesa's software driver does: `apt-get install mesa-vulkan-drivers libvulkan1`. No window or display is needed. `CODEX_VULKAN_VALIDATION=1` with the package `vulkan-validationlayers` turns the validation layer on |
| `Bench...` | benchmarks run only when the text names them |

| Configuration | For |
| --- | --- |
| `Release` | the usual one; timing tests assume it |
| `Debug` | with the ECS's own assertions. Much slower: name the tests you want |
| `Checked` | Release with a trap for component access that a system did not declare. Run it after touching jobs or batch systems |

A test is a `public static void` method with `[Test]` in a static class of `Tests/CodexEngine.Tests`; it uses `Check.That` and `Check.Near` and needs
no registration. It runs in one process with the others, so it leaves no static state behind, writes only below a temporary folder of its own and
does not depend on wall-clock time.

| Tool | Command |
| --- | --- |
| a new game | `Tools/NewGame.sh Kite ~/Kite` (Windows: `Tools/NewGame.ps1 -Name Kite -Path C:\Games\Kite`) |
| the games of a PC: link, check, update | `Tools/Codex.sh --help` (Windows: `Codex.cmd`); `Docs/GameLayout.md` |
| import assets | `dotnet run --project Tools/AssetImport -c Release -- --project <game>` |
| stand-in clips for a skeleton | `dotnet run --project Tools/Placeholders -c Release -- --help` (`Docs/ProceduralAnimation.md`) |
| bake scenes | `dotnet run --project Tools/SceneBake -c Release -- --help` |
| pack for players | `dotnet run --project Tools/Export/CodexEngine.ExportTool.csproj -c Release -- --project <game> --platform windows,linux --out <folder>` (`Docs/Export.md`) |
| the editor | `Launcher.cmd` (a window to choose the game in), or `Tools/EditProject.ps1 -Project <game>`. `Edit.cmd` is the older Godot one |
| check pipelines without a window | `CodexEditor --check-pipelines` (`Docs/Editor.md`) |
| the public API as Markdown | `Tools/ApiDocs.ps1` writes `artifacts/api` |
| generated ECS loops | `dotnet run --project Tools/EcsCodeGen`, with `-- --check` to compare only |
| a game's network serializers | `dotnet run --project Tools/NetSerializerGen -c Release -- Game.dll Net.g.cs`, with `--check` to compare only |

GitHub builds every pull request but runs the tests only when the workflow is started by hand with `tests` ticked. **Nobody runs them for you.**

## 4. A feature from end to end

A component, a system, a pipeline and a tick. This is a whole test; in a game the pipeline is a file and the world is made in the session class.

```csharp
public struct Heat : IComponent { public float Value; }
public struct Cooling : IComponent { public float Rate; }
public sealed class Climate { public float Outside; }              // shared, read-only during the tick: a service

/// <summary>Brings what cools down towards the temperature outside.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class CoolingSystem : EcsSystem
{
    readonly EcsFilter cooling;
    readonly ComponentsPool<Heat> heats;
    readonly ComponentsPool<Cooling> rates;
    readonly Climate climate;

    public CoolingSystem(EcsWorld world)                           // everything is fetched once, here
    {
        cooling = world.Filter().With<Heat>().With<Cooling>().Build();
        heats = world.GetComponentsPool<Heat>();
        rates = world.GetComponentsPool<Cooling>();
        climate = world.Service<Climate>();
    }

    public override void Tick(EcsWorld world)                      // allocates nothing
    {
        foreach (int id in cooling)
        {
            ref var heat = ref heats[id];
            ref readonly var rate = ref rates[id];
            heat.Value += (climate.Outside - heat.Value) * rate.Rate;
        }
    }
}

var world = new EcsWorld();
world.SetService(new Climate { Outside = 10 });                    // services before systems
var host = new PipelineHost(world, new PipelineAsset().Add<CoolingSystem>(ESystemCategory.FixedUpdate));
host.Start();
int id = world.Create();
world.Add(id, new Heat { Value = 90 });
world.Add(id, new Cooling { Rate = .5f });
host.Tick(ESystemCategory.FixedUpdate);
Check.Near(world.Get<Heat>(id).Value, 50, 1e-4f, "half of the way");
```

In a game: put the component and the system in `Game/`, name the system in `Content/Pipelines/game.pipeline.json`
(`{"Name": "MyGame.CoolingSystem"}`), and put the component on a prefab. Nothing else registers it.

## 5. The ECS on one page

The full table of calls is section 2 of `Docs/EcsFirstPlaybook.md`.

| Want | Write |
| --- | --- |
| an entity | `int id = world.Create();` `world.Delete(id);` keep it across ticks as `Entity e = world.GetById(id)` and ask `world.IsEntityValid(e)` |
| components | `world.Add(id, value)`, `world.Remove<T>(id)`, `world.Have<T>(id)`, `ref var c = ref world.Get<T>(id)` |
| one of a kind | `ref var c = ref world.GetFirst<T>()`, `world.HasAny<T>()` |
| a set of entities | `world.Filter().With<A>().Without<B>().Build()` in the constructor |
| a shared object | `world.SetService<T>(o)` at setup, `world.Service<T>()` in the constructor |
| a tree | `SetParent`, `ChildrenOf`, `DescendantsOf`; places through `Transforms.Set` |

Loops, from the easiest to the fastest (numbers in `Docs/CodeGeneration.md`):

| Loop | Use it when |
| --- | --- |
| `foreach (int id in filter)` with pools kept in fields | the default |
| `foreach (var row in filter.Rows<A, B>())`, `ref row.Item1` | all types are includes of the filter |
| `filter.ForEach(pool, reader, ref job)` with a struct job | a short body over many entities |
| `filter.Chunks()` with `pool.Page(chunk)` | your own kernel over pages of 64 slots |

Kinds of systems:

| Derive from | Runs |
| --- | --- |
| `EcsSystem` | on the calling thread, after everything before it. The default, and the only one that may add, remove, create and delete directly |
| `EcsBatchSystem` | its entities in batches on all threads; structural changes go to the command buffer with the entity's id as the sort key |
| `EcsJobSystem` | as one job beside others; must declare what it reads and writes |

Categories: `FixedUpdate`, `LateFixedUpdate` for the simulation; `Update`, `LateUpdate`, `Draw` for the picture; `Init` once.

A component is a struct with public fields and no logic. Optional members the engine finds: a static `Default` property (the editor's starting
values) and static `Cleanup(ref T)` (frees a handle the component holds). Attributes: `[SimulationState]` for rollback, `[Replicated]` for the
network, `[Saved]` for save files, `[NotAuthored]` hides it in the editor.

## 6. Recipes

| Task | How | Read |
| --- | --- | --- |
| Add an engine feature | components and public types in `Runtime/<Feature>`, a system with `[System]`, a service if something is shared, a test file, a section in its document | `Docs/Modularity.md`, 1 |
| Order two systems | their place in the list decides; state it with `Order().Needs<Mark>()`, `Makes<Mark>()`, `After<T>()`, `Before<T>()` in the constructor, and a wrong list fails at start | `README.md`, "Pipelines and jobs" |
| Make a system parallel | `EcsBatchSystem`; take pools with `Read<T>(world)` and `Write<T>(world)`; run the tests in `Checked` | `Docs/EcsFirstPlaybook.md`, 8 |
| Physics | set a `CollisionWorld` service; add `PhysicsStepRequest`; list `PhysicsBodySystem`, `PhysicsStepSystem`, `BodyPlaceSystem` as Pond does | `Docs/InputPhysicsAudio.md` |
| Draw a frame | `FrameContext` and `CameraTarget` services, `StockFrame.Default()`, then `StockFrame.Check(host)` | `README.md`, `Docs/Rendering.md` |
| Add a pass | a system deriving from `FramePass`, inserted into the stock asset | `README.md` |
| Draw a far crowd cheaply | `ImpostorCapture.Take` while loading, `ImpostorRenderer` with an effect that includes `Impostors.inc.slang` | `Docs/Impostors.md` |
| Add a shader | `Name.slang` in `Rendering/Shaders` (`.inc.slang` for what is only included); the build makes `Name.cfx` | `Docs/Rendering.md`, `Docs/Materials.md` |
| Change a file format | keep reading old files or raise the format's number; an entry under **Breaks** in `CHANGELOG.md` | `Docs/Packages.md` |
| Random numbers | `SeedRandom` or `FixRandom` seeded from the world's seed; never `System.Random` in a simulation | `Docs/EcsFirstPlaybook.md`, 8 |
| Network a component | `[SimulationState]`, `[Replicated]`, `[Quantize]` and the like; register, then `Seal` | `Docs/EcsFirstPlaybook.md`, 11 |
| Port a game to ECS-first | follow the procedure and its gates | `Docs/EcsFirstPlaybook.md`, 13 and 14 |
| Test drawing | `[Test(Gpu = true)]`, draw into a render target without a window, read pixels back; `GpuLab` has the device and helpers | `Tests/CodexEngine.Tests/GpuLabTests.cs` |

## 7. Mistakes that cost time

**ECS**

- `var c = world.Get<T>(id)` is a copy: writes to it are lost. Take it with `ref`.
- A `ref` is dead after its entity or component is removed, after `world.Sync()` and after `RestoreState`. Take it again.
- Adding or removing a component the filter tests while iterating that filter. Collect ids and change them after the loop, or use a command buffer.
- A plain `int` id kept for later: slots are used again. Keep an `Entity`.
- Building filters, delegates or lists in `Tick`. They belong in the constructor.
- A system that never runs: all filters made in its constructor are empty. Use `Build(gateSystem: false)` for one that is only a lookup.
- A service set after the pipeline was built: the constructors have already asked for it.
- A struct without fields is a tag: it has no value to read, only `Have<T>`.

**Types with the same name**

- Three `Vector3`: `System.Numerics`, `CodexEngine.Runtime` (physics and engine math) and `Microsoft.Xna.Framework` (drawing). Alias what a file uses,
  and convert with `ToNumerics` and `FromNumerics`. The simulation never names an XNA type.
- Right-handed, Y up; a camera or a prefab looks along its -Z; depth goes from 0 to 1.

**Boundaries**

- No type of Jolt, Vulkan, SDL, OpenAL, Gum or BRUTAL in a public signature outside its wrapper. No interface in front of a subsystem.
- `ThirdParty` and `Framework/Xna` are forks: mark a change there with a `CodexEngine` comment and list it in the folder's `ORIGIN.md`.
- Files that begin with `<auto-generated>` are made by a tool. Change its template.

**Working here**

- Files have a BOM and CRLF in places. Keep what a file has, or the diff is the whole file.
- `bin` and `obj` of the tests hold engine DLLs. If a change seems to have no effect, build the project you run, not only the library.
- On Linux paths are case-sensitive, and scripts named `.cmd` or `.ps1` do not run; the tests must pass on both.
- Do not run two builds of the same configuration in one checkout at once. Use a git worktree.

## 8. Before you say it is done

1. It builds in `Release`, with no new warnings.
2. A test fails without the change and passes with it. For a bug, write the test first.
3. The whole suite passes in `Release`; with `--gpu` if `Framework` or `Rendering` changed; in `Checked` if systems or jobs changed.
4. Nothing on the tick or frame path allocates (`Docs/EcsFirstPlaybook.md`, 7).
5. The feature's document says what changed, `CHANGELOG.md` has a line, and **Breaks** says what a game must do.
6. The report says what was run and what was not. "Compiles" is not "works".

## 9. Which document for what

| Document | Open it for |
| --- | --- |
| `AGENTS.md` | the rules |
| `README.md` | the parts of the engine in prose; frame, cameras, pipelines, scenes, terrain |
| `Docs/EcsFirstPlaybook.md` | writing systems, components, jobs or network code |
| `Docs/Modularity.md` | designing a new feature or a seam |
| `Docs/CodeGeneration.md` | performance of loops, generated code, Native AOT |
| `Docs/GettingStarted.md` | a new game |
| `Docs/GameLayout.md` | the layout all games have, one engine checkout for all of them, taking a new engine |
| `Docs/Artists.md` | what an artist gets and sends: bundles, `CodexHub`, locks |
| `Docs/FullEngine.md` | what state each part is in, known limits, the games on the engine |
| `Docs/Rendering.md`, `Docs/Materials.md`, `Docs/ShaderGraph.md`, `Docs/Particles.md`, `Docs/Impostors.md` | the picture |
| `Docs/Vulkan-port.md` | the graphics backend and shader compiler |
| `Docs/Animation.md` | clips, state machines, IK, ragdolls |
| `Docs/ProceduralAnimation.md` | bodies posed by rules, placeholder clips |
| `Docs/InputPhysicsAudio.md` | input actions, touch controls, bodies, joints, vehicles, water, sound |
| `Docs/EndlessGrids.md` | random numbers of endless generated worlds |
| `Docs/AssetImport.md` | importers and their settings |
| `Docs/Scenes-and-level-editor.md`, `Docs/Streaming-and-flowfields.md` | scenes, cells, streaming |
| `Docs/Raster-navigation.md`, `Docs/Layered-navigation-chunks.md`, `Docs/Pathfinding-and-utility-ai.md` | finding ways, utility AI |
| `Docs/Saves.md`, `Docs/DeveloperTools.md`, `Docs/GameServices.md` | saves; console and debug drawing; timelines, behaviour trees, films, text |
| `Docs/Editor.md`, `Docs/PlayInEditor.md` | the editor, its extensions, play and live editing |
| `Docs/Export.md`, `Docs/Packages.md` | releasing a game, versions, packages |
| `Docs/GamesToEngine.md` | what came out of which game, and what could still |
| `Docs/Handoff-1-pipeline-frame-scenes.md`, `Docs/Handoff-2-parallel-systems.md` | the work orders behind pipelines, the frame and parallel systems |
