# A new game

Needs Windows with git; a missing .NET 10 SDK is downloaded (`Docs/Editor.md`, "What is got by itself"). The game builds on Linux too, and runs on Windows.

1. Get the engine once: `git clone https://github.com/AlexCheero/CodexEngine.git`
2. `CodexEngine/Tools/NewGame.ps1 -Name Kite -Path C:\Games\Kite` (Linux: `CodexEngine/Tools/NewGame.sh Kite ~/Kite`). It makes the game from
   `Templates/CodexGame`, a git repository, and the engine as its submodule `Engine`. Nothing is installed.
   `-Engine <folder>` uses a checkout that is there already instead, for trying things out.
3. In the game's folder, `./Run.ps1`: builds, imports `Art/`, bakes the scenes, starts it.
4. `./Edit.ps1`, or a double click on `Edit.cmd`, opens the editor (`Docs/Editor.md`); so does `Launcher.cmd` of the engine, for any game, from a window. PLAY there runs the game (`Docs/PlayInEditor.md`).
5. `git add -A; git commit`.
6. `./Export.ps1 -Version 0.1.0` makes a folder and a zip for players (`Docs/Export.md`).

To change the engine while you work on the game, and to take a new one: `codex link` and `codex update` (`Docs/GameLayout.md`). For artists: `Docs/Artists.md`.

The template can also be used by itself: `dotnet new install <engine>/Templates/CodexGame`, then `dotnet new codex-game -n Kite`.

## What is in it

| | |
| --- | --- |
| `Game/` | the simulation: `GameSession` (world, services, scene, pipeline), a walking player. References `Runtime` only |
| `Client/` | the window: input actions, the stock frame, the console, the link to the editor |
| `Content/Pipelines/game.pipeline.json` | which systems run, in what order |
| `Content/Scenes/start`, `Content/Prefabs` | the scene and its prefabs |
| `Content/Input/actions.json` | keys, mouse, gamepad |
| `Directory.Build.props`, `Engine.ps1` | where the engine is, for projects and for scripts |

`Samples/Pond` shows more in the same shape: joints, water, decals, particles, sound, rebinding, saves, extensions of the editor.

## To add a behaviour

1. A component: a public struct with `IComponent` in `Game/`. The editor offers it after `Edit.ps1` is run again.
2. A system: a class with `EcsSystem` and `[System(ESystemCategory.FixedUpdate)]`; what it needs shared it takes with `world.Service<T>()`.
3. List it in `Content/Pipelines/game.pipeline.json`.
4. Put the component on a prefab or an entity in the editor.

The rules: `Docs/EcsFirstPlaybook.md`.

## Content made with the build

`Tools/GameContent.targets`, imported at the end of the simulation's `.csproj`, does after each build of it:

1. copies its assembly to `.codex/game/`, where `Assemblies` in `codex.project.json` names it;
2. imports the project's `Sources` (`codex-import`, `Docs/AssetImport.md`);
3. bakes the scenes (`codex-bake`, the editor's stock bake without the editor).

What is up to date is not made again. `-p:CodexGameContent=false` leaves it out; a game with a bake of its own should not import the file, or its scenes are baked both ways.
