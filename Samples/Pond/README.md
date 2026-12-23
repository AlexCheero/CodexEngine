# Pond

A small game made with the engine alone: walk round a pond, open the shed's door, throw balls, change the keys, save. Its meshes, pictures and sounds
come out of one script (`Art/make_art.py`), so nothing in it has a licence of its own.

| | |
| --- | --- |
| `Game/` | the simulation: components, systems, `PondSession`. It references `Runtime` only |
| `Client/` | the window: input, the stock frame, sound, HUD, console, the link to the editor |
| `Editor/` | extensions of the editor: a panel, an inspector, a gizmo, a command (`Docs/Editor.md`, "Extensions") |
| `Art/` | sources, imported into `Content/Meshes`, `Textures` and `Sounds` by the build |
| `Content/` | prefabs, the scene, the pipeline, input, mixer, decals, particles. What the build makes is not committed |

To build and play (Windows):

1. `dotnet build Samples/Pond/Client/Pond.csproj -c Release`. The build of `Game/` also imports `Art/` and bakes the scene (`Tools/GameContent.targets`).
2. `Samples/Pond/Client/bin/Release/net10.0/win-x64/Pond.exe [--scene pond] [--at x,y,z,yaw] [--tier 0..3]`
3. In the editor: `Tools/EditProject.ps1 -Project Samples/Pond`. For a folder to give to players: `Docs/Export.md`.

W A S D and the mouse, Space, E at the door, left button throws, F5 and F9 save and load, Tab the keys and volumes, F10 or ` the console (`help`).
The player's files are in `%LOCALAPPDATA%/CodexPond`.

What is where, for reading:

| Feature | Data | Code |
| --- | --- | --- |
| Order of the systems | `Content/Pipelines/pond.pipeline.json` | `Game/PondSession.cs` |
| Walking | `Prefabs/Walker` | `WalkSystem` over the engine's `CharacterMotor` |
| Door | `Prefabs/Door`: `PhysicsBody`, `HingeJoint` with a motor, `Door` | `UseSystem`, `DoorSystem` |
| Lamps that swing | `Prefabs/Lamp`: `BallJoint`, `LocalLight`, `Lantern` | `LanternSystem` |
| Pond | `Prefabs/Pond`: `WaterSurface` (seen), `WaterVolume` (felt) with the same waves | `WaterHeights` in `PondSession` |
| Things that float, splashes | `Floating`, `Splashes`; `Content/Particles` | `BuoyancySystem`, `SplashSystem`, `CueSystem` |
| Marks of balls, the sign's arrow | `Content/Decals`; `Decal` in `Prefabs/Sign` | `KnockSystem`, `CueSystem` with a `DecalPool` |
| Keys, and changing them | `Content/Input/actions.json` | `KeysMenu` |
| Sound buses, the menu's snapshot | `Content/Audio/mixer.json` | `CueSystem`, `KeysMenu` |
| Save slot | components marked `[Saved]` | `PondSession.Save`, `Load` |

Kept simple on purpose: things are drawn where the last tick left them (only the walker's view is smoothed between ticks), the scene is one cell, and a mark
is laid on scenery only, not on what moves.

It is built with the engine and in CI. **It has not been played yet**: nothing here was tuned by hand.
