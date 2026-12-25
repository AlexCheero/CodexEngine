# The standard layout, and one engine for all games

Every game is laid out like `Templates/CodexGame`. The tools know this layout only; a game that differs is changed to it, not the other way round.

Each game still pins the engine commit it was tested with (its submodule `Engine`), so it can be built years later. On a developer's PC it can be
**linked** to one shared checkout instead: a change in the engine is then in every linked game at its next build, with nothing copied and nothing committed.

| Command | What it does |
| --- | --- |
| `codex games add <folder ...>` | puts games on this PC's list. `codex games` shows it: branch, engine, how far behind |
| `codex link` / `codex unlink` | builds with the shared checkout / with the pinned one again. On this PC only |
| `codex layout` | says where a game differs from the layout. Exit code 1 when it does |
| `codex check [--content]` | builds games with the shared engine **as it is now**, uncommitted changes too. `--content` imports and bakes as well |
| `codex update [--push]` | moves the pin to the shared checkout's commit, builds the game with it, and commits only when it built |
| `codex publish`, `codex hub` | what artists get (`Docs/Artists.md`) |

`codex` is `Codex.cmd` in the engine's folder (`Tools/Codex.sh` on Linux). A command takes names of games, `--all`, or neither for the game it is called in.

## To set up a PC

1. One folder with the engine and the games beside each other: `Games/CodexEngine`, `Games/Kite`, `Games/Moth`.
2. `CodexEngine/Codex.cmd games add Kite Moth`. This writes `codex.workspace.json` above the engine. It belongs to this PC and to no repository.
3. `CodexEngine/Codex.cmd link --all`.
4. In an IDE, open `<game>/<folder>.local.slnx`: the game's projects and the engine's together. F5 builds both, and breakpoints work in both.

## A day's work

1. Working on a game, something is missing in the engine: change it in `CodexEngine`, build the game, try it. Nothing to commit in between.
2. `codex check --all`: does it still build every game?
3. Commit and push the engine.
4. `codex update --all --push`: each game that builds gets the new pin as a commit of its own. One that does not keeps its old engine, and the error is
   shown. Repair it when you work on that game next; the others do not wait.

`update` takes a pushed commit only, since nobody could check out another. It commits the pin alone: what you have in progress in the game stays as it is.
It does build the game's folder as it is, so finish what does not compile first. **It builds; it does not run the game or its tests.**

## The layout

| Path | What |
| --- | --- |
| `Game/<Name>.Game.csproj` | the simulation. References `Runtime` and `CodexNetworking`, no window, picture or sound |
| `Client/<Name>.csproj` | the program: window, input, picture |
| `Art/` | source art, as artists save it (`"Sources": ["Art"]`). The engine imports it (`Docs/AssetImport.md`) |
| `Content/Pipelines`, `Prefabs`, `Scenes`, `Particles`, `Input` | what the editor edits |
| `Directory.Build.props` | says where the engine is, once: `CodexEngineRoot`. Nothing else goes in there, since the engine's projects read it too |
| `Engine.ps1` | gives scripts the same folder |
| `codex.project.json` | `Build`, `Sources`, `Play`, `Rebuild`, `Export`. No `Bake`: scenes are baked by the engine |
| `.gitattributes` | keeps binary source art in Git LFS |

A project writes `$(CodexEngineRoot)Rendering/CodexEngine.Rendering.csproj`, never `../Engine/Rendering/...`; a shader writes
`#include "LitSurface.inc.slang"`, for the engine's shader folders are searched. One path left over and the build has the engine
twice, so `link`, `check` and `update` refuse a game with such a path.

`Play` is started without a scene too (PLAY in an artist's window, which leaves out options with `{scene}` or `{at}`): the program then takes its first scene.

## To bring an older game to it

`codex layout <folder>` lists what differs, the things that prevent linking first. Work the list off; its last line is "is as it should be".

## Good to know

- `codex link` writes `codex.local.props` and `<folder>.local.slnx`, both ignored by git. `-p:CodexEngineRoot=<folder>/` or the environment variable
  `CodexEngineRoot` wins over them, for one build.
- The shared engine has one `bin` and `obj`. Build one game at a time with it; `check` does so by itself. For two people or agents at once, give each
  a `git worktree` of the engine and `--engine <folder>`.
- `Export.ps1` warns when the game is linked. For a release: `codex unlink`, `codex update`, then export.
- The `Engine` folder of a linked game is not used and not touched. Do not work in it: `update` refuses to move it while it has changes.
- The tool is `Tools/Codex`. It builds with MSBuild properties alone, so a build server needs none of it.
