# CodexGame

A game on CodexEngine, which is in `@ENGINE@`.

- Read the engine's docs before you write something it may have: `@ENGINE@README.md` (what there is), `@ENGINE@Docs/EcsFirstPlaybook.md` (how a game is built with it), `@ENGINE@Docs/Modularity.md`.
- Behaviour is an `EcsSystem` in `Content/Pipelines/game.pipeline.json`; state is in components, small public structs; shared objects are services of the world.
- `Game/` is the simulation and references `Runtime` only: no window, graphics or sound in it. `Client/` shows it and feeds it input.
- Code that runs every tick or frame allocates nothing once warm.
- The layout is the engine's standard one (`@ENGINE@Docs/GameLayout.md`); `codex layout` checks it. Write `$(CodexEngineRoot)` in projects and ask `Engine.ps1` in scripts, never the folder's name.
- Change the engine in its own repository, and for all games: nothing in it may name this one.
- Build: `dotnet build Client/CodexGame.csproj -c Release -p:NuGetAudit=false`. It also imports `Art/` and bakes the scenes.
