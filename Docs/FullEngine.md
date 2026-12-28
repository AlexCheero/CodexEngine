# The full engine: packages, state, decisions, leftovers

The work order "turn CodexEngine into a full-featured engine for 3D, C#, ECS-first games", started 2026-12-23 from engine
commit `8046216`. A later session resumes from this file: each package has its state, the defaults taken instead of
asking, and what is left. **Nothing here has been run**: the packages are built (they compile, shaders included), their
tests are written but not run, unless a row says otherwise.

States: *built* (compiles, unverified), *partly built* (the leftovers
are named), *left out* (with the reason).

## Packages

| # | Package | State | How to use it |
| --- | --- | --- | --- |
| 1 | General code moved out of the games | built | `Docs/GamesToEngine.md`, `Docs/Saves.md`, `Docs/DeveloperTools.md` |
| 2 | Animation | built | `Docs/Animation.md` |
| 3 | Asset import | built | `Docs/AssetImport.md` |
| 4 | Materials | built | `Docs/Materials.md` |
| 5 | Input, physics, audio | built | `Docs/InputPhysicsAudio.md` |
| 6 | Rendering leftovers | built | `Docs/Rendering.md` |
| 7 | Play in editor | built | `Docs/PlayInEditor.md` |
| 8 | Parallel systems | built (P0 to P6; measuring and converting a game, P7 to P9, open by the order) | `Docs/Handoff-2-parallel-systems.md`, `Docs/EcsFirstPlaybook.md` section 8 |
| 9 | Game services | built | `Docs/GameServices.md` |
| 10 | Export and developer side | built | `Docs/Export.md`, `Docs/GettingStarted.md` |
| 11 | Shader graph | built | `Docs/ShaderGraph.md` |
| 12 | Editing a huge level (added 2026-12-23) | built | below, `Docs/Editor.md`, `Docs/Scenes-and-level-editor.md` |

Package 12, for a level of a thousand cells and over a hundred thousand props:

- 12a. **Built.** The general streaming code (a cell's life cycle, coarse cells only where the fine ones are not active, ground and skirts) from GTA-Like to the engine.
- 12b. **Built.** The baked far cells in the editor beyond the loaded ones, read only, marked where they are out of date.
- 12c. **Built.** The editor's terrain loaded by view.
- 12d. **Built.** GTA-Like's walk costs, direction fields and navigation baked for a changed area.
- 12e. **Built.** Hand edits to the ground in a layer of their own, apart from generated ground.
- 12f. **Built.** Prefabs for all of the city's models, and a palette that stays usable with thousands.
- 12g. **Built.** The whole city exported as one scene cut into cells. `Content/City` stays what the game loads until the user decides otherwise.

The editor's speed with the whole city open has never been measured.

Out of scope by the order: other platforms, visual AI tools, 2D, VR, lobbies and matchmaking, upscaling.

## Decisions that hold for all packages

- New code follows `Docs/Modularity.md` section 1: a behaviour is a system in a pipeline asset, a shared object is a
  service set by the game, a backend stays behind the engine's own public types.
- New parts are opt-in: a game that sets nothing up pays nothing and draws the same picture.
- Tests go in `Tests/CodexEngine.Tests`, one file a feature.

## Leftovers of the built packages

- **1, moved code**: stay in the games on purpose: camera shake, the RTS camera. The cards of far crowds are the engine's now (`Docs/Impostors.md`); the games that had their own have not moved yet.
- **2, animation**: the editor's preview shows no IK or look; ragdoll profiles have no editor; one transition for a layer in a tick; no blend shapes.
- **3, import**: no morph targets, Draco, meshopt, KTX2, WebP or BC4; no dragging into the view; terrain, maps and skinned models are not reloaded while a program runs. FBX, `.blend` and `.dae` need Blender (`CODEX_BLENDER`).
- **4, materials**: need the device's texture table; see-through ones cast no shadow and take no decals; the stock frame has no gather system for skinned meshes (the game's pass calls `Wear`); baked scenery uses the mesh's own materials only; no thumbnails in the asset view; no layering, tessellation or refraction.
- **5, input, physics, audio**: cloth is simulated but nothing draws it. GTA-Like keeps its own vehicle model.
- **6, rendering**: the limits are listed in `Docs/Rendering.md`.
- **7, play in editor**: `[NotAuthored]` components without `[Saved]` and state outside components are not carried over a reload; allocations of batch and job systems are not counted by system; the game's window is not inside the editor's; new component types need the editor opened again. No game calls `DevLinkServer` yet.
- **8, parallel systems**: P7 to P9 and every measurement. In `-c Checked`, Griefborn's `Verification/JobVerification.cs` traps until it declares `Read<Counter>(world)`.
- **9, game services**: no nested timelines and no recording into keys; Indic scripts, `.otf` outlines and colour emoji are not drawn; no system voice; the layout editor changes screens but does not make new ones; films are MPEG-1 only. `Docs/GameServices.md` has the whole list.
- **10, export and developer side**: Windows, Linux and macOS (not tried on a Mac); apps for Android and iOS wait for a Jolt built for phones (`Docs/Export.md`, "Native libraries for phones"). Only macOS and phones are signed; no single file or trimming. **The engine has no licence file**: the owner has to choose one before a package is given away. OpenAL Soft is LGPL and stays a DLL of its own in exports. The games keep their own release scripts. The workflow runs for `main`, pull requests and by hand, and publishes nothing.
- **11, shader graph**: material surfaces only; no refraction (the stock frame has no copy of the picture for materials); `Offset` changes neither normals nor culling bounds; at most 8 textures; two zoom steps on the canvas.
- **12, huge levels**: importing, exporting and very large brushes pause the editor; after answering an overlap `GroundSnap` entities are not put back on the ground; folding hand edits in cannot be undone.

## The games on this engine

Eight, all under `AlexCheero/` on GitHub (2026-12-23). Each was adapted on a branch `full-engine` of its own, builds on this engine, and was
brought to the branches named here; the games' other branches are left alone. Builds only: no game has been run on it.

| Repository | Brought to | Engine pin before | What changed in it |
| --- | --- | --- | --- |
| `GTA-Like` | `main` | `8046216` | general code moved to the engine; bakes by area, prefabs of the city's models, the whole city as a scene |
| `Codex_RTS` (MassFrontier) | `main` | `e2922d8` | general code moved to the engine |
| `PMC_Sim` | `claude/jolly-mayer-n0lkdj` (`main` holds only a README) | `855e8c2` | the pin |
| `GB_Codex` (Griefborn) | `main` and `claude/festive-wozniak-ar7khn` | `e2922d8`, `54dce7d` | the pin |
| `Codex_mnb` | `claude/adoring-gates-cz0lak` (`main` holds only a README) | `c219ce4` | the pin; its own `GetId` is gone, the engine's is public |
| `CyberFPS_Codex` | `main` and `claude/affectionate-heisenberg-ywginz` | `e2922d8`, `a662cb1` | the pin and the lock file; `main` also got the port to Vulkan from the other branch, without which it did not build |
| `Tactical-prototype` | `claude/gracious-brown-i0erf4` (`master` is the Unity version: not touched) | `9491d9a` | the pin |
| `Battle-Soccer` | `main` | `f7acd5a` | the pin |

What of the games could still move or use an engine part: `Docs/GamesToEngine.md`, "Candidates left".

Building Griefborn by hand needs `-r win-x64 --self-contained`. Publishing Griefborn and CyberFPS needs Windows with the C++ tools and was not tried.
