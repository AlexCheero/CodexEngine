# The full engine: packages, state, decisions, leftovers

The work order "turn CodexEngine into a full-featured engine for 3D, C#, ECS-first games", started 2026-12-23 from engine
commit `8046216`. A later session resumes from this file: each package has its state, the defaults taken instead of
asking, and what is left. **Nothing here has been run**: the packages are built (they compile, shaders included), their
tests are written but not run, unless a row says otherwise.

States: *not started*, *in work* (on branch `full-engine`), *built* (compiles, unverified), *partly built* (the leftovers
are named), *left out* (with the reason).

## Packages

| # | Package | State | How to use it |
| --- | --- | --- | --- |
| 1 | General code moved out of the games | in work | section 1 |
| 2 | Animation | in work | `Docs/Animation.md` |
| 3 | Asset import | in work | `Docs/AssetImport.md` |
| 4 | Materials | not started | |
| 5 | Input, physics, audio | in work | `Docs/InputPhysicsAudio.md` |
| 6 | Rendering leftovers | in work | `Docs/Rendering.md` |
| 7 | Play in editor | not started | |
| 8 | Parallel systems | in work | `Docs/Handoff-2-parallel-systems.md`, `Docs/EcsFirstPlaybook.md` section 8 |
| 9 | Game services | in work | `Docs/GameServices.md` |
| 10 | Export and developer side | not started | |
| 11 | Shader graph | not started | |

Out of scope by the order: other platforms, visual AI tools, 2D, VR, lobbies and matchmaking, upscaling.

## Decisions that hold for all packages

- New code follows `Docs/Modularity.md` section 1: a behaviour is a system in a pipeline asset, a shared object is a
  service set by the game, a backend stays behind the engine's own public types.
- New parts are opt-in: a game that sets nothing up pays nothing and draws the same picture.
- Tests go in `Tests/CodexEngine.Tests`, one file a feature.
