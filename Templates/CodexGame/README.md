# CodexGame

A game on [CodexEngine](@ENGINE@README.md).

| | |
| --- | --- |
| `Game/` | the simulation: components, systems, `GameSession`. No window, no graphics |
| `Client/` | the window: input, picture, console |
| `Art/` | sources; the build imports them into `Content/Meshes` and `Content/Textures` |
| `Content/` | prefabs, scenes, the pipeline, input |
| `codex.project.json` | what the engine's tools know of the game |
| `Directory.Build.props`, `Engine.ps1` | where the engine is, for projects and for scripts |

On Windows, in PowerShell:

- `./Build.ps1` builds, imports `Art/` and bakes the scenes. `./Run.ps1` builds and starts the game.
- `./Edit.ps1`, or a double click on `Edit.cmd`, gets what is missing and opens the editor. PLAY there builds and starts the game.
- `./Export.ps1 -Version 0.1.0` makes a folder and a zip for players in `Export/`.

To work on the engine too, with one checkout for all games: `codex link` (`@ENGINE@Docs/GameLayout.md`). For artists: `@ENGINE@Docs/Artists.md`.

After cloning: double-click `Edit.cmd`. It gets the engine and .NET, which takes some minutes the first time.

W A S D and the mouse, Space to jump, Esc to quit, F10 or ` for the console.
