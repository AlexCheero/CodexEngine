# From the games into the engine

What the games that use the engine had that is general, what was moved, and what stays and why. A mechanism moves; rules,
tuning and content stay. The survey is of 23 December 2026: GTA-Like and MassFrontier in full, the others (PMC Sim, MnB, Tactical, Battle
Soccer, Griefborn, CyberFPS) for their versions of the same things.

## Moved

| What | From | Now | Notes |
|---|---|---|---|
| Save codecs, file, slot | GTA-Like `Game/Core/SaveGame.cs` | `Runtime/Saves` ([Saves.md](Saves.md)) | The bytes are the same, so are old saves. The game keeps what is saved, its header, versions, validity rules and city hash |
| `Entity` id, version, null, `Live`, `DeleteRow` | both (`EntityIds`, `EntityHandles`), MnB, PMC Sim, Tactical and Soccer have copies | `CodexECS/Entity.cs`, `EntityExtension` public | Was internal |
| Stable hash and rolls | GTA-Like `Hashing` | `Runtime/Math/Hashing.cs` | The purposes are an enum of the game's |
| Reseedable `System.Random` | GTA-Like | `Runtime/Math/SeedRandom.cs` | |
| Inline buffers | GTA-Like `Buffers.cs` | `CodexNetworking/Serialization/InlineBuffers.cs` | Beside `[NetCount]`; 64 filled in |
| Id and key buffers, page range tests | MassFrontier `IdBuffer`, `KeyBuffer`, `PageMath` | `CodexECS` | |
| Per-entity view table | GTA-Like `EntityTable` | `Runtime/Entities/EntityTable.cs` | |
| Neighbour grid | GTA-Like `SpatialGrid.Layer` | `Runtime/Spatial/EntityGrid.cs` | The game keeps its snapshots |
| Pool growth count | GTA-Like `PoolGrowth` | `Runtime/Diagnostics` | |
| Frame, section, update and GPU clocks, pacing probe | GTA-Like | `Runtime/Diagnostics`, `Rendering/GpuClock.cs` ([DeveloperTools.md](DeveloperTools.md)) | Section names come from the game |
| Console | GTA-Like `DevCommands` | `Runtime/Commands`, `Rendering/ConsoleView.cs` | The commands stay |
| Fixed-width face | GTA-Like `type.png` and four copies of its drawing | `Rendering/GridFont.cs` | |
| Debug drawing | neither had one | `Runtime/Diagnostics/DebugShapes.cs`, `Rendering/DebugDraw.cs` | New |
| Inertial sight | GTA-Like | `Runtime/Cameras/InertialSight.cs` | Rate and radius are the game's |
| Background compiling | GTA-Like `Warmup` | `JitWarmup` (was there) | It gained a report and leaves interfaces and imports out |
| Draws merged by material | GTA-Like `MergedDraws` | `Rendering/MergedDraws.cs` | The sorting of the library's surfaces stays |
| Uploads within a frame's budget | MassFrontier `UploadBudget`, `TextureUpload` | `Rendering/TextureUploads.cs` | |
| Relief from colour images | MassFrontier `TerrainRelief` | `Rendering/ReliefTexture.cs` | |
| System cursor pictures | MassFrontier `HardwareCursor` | `Framework/Platform` | Hotspot table stays |
| All sound held | MassFrontier `AudioHold` | `Audio/AudioOutput.cs` (`AudioOutput.Paused`) | |
| Streaming: an update that waits for all cells, changes in key order, storage used again | GTA-Like `CityWorld`, `CellStreamSystem` | `WorldStreamer.UpdateUntilReady`, `AllReady`, `Distance`; `Runtime/Streaming/CellChanges.cs`, `CellStorage.cs` ([Streaming-and-flowfields.md](Streaming-and-flowfields.md)) | The cell's load stays: doors, party walls, building sites, navigation cuts, ramps, summary links |
| Ground carried by cells: triangles, skirts, collision under the neighbours | GTA-Like `CityView`, `CityWorld.Load` | `Runtime/Streaming/CellGround.cs`, `Rendering/CellGroundView.cs` | Radii, skirt depths and the collision's slope are the game's; so is the effect |
| Coarse cells drawn only where no finer one is in | GTA-Like `CityView`, `CityRenderer` | `Rendering/CellBounds.cs` | What a coarse cell holds and the margins of its box stay |
| Window hidden for a run nobody watches | GTA-Like `FrameGate.Hide` | `Framework/Platform/WindowVisibility.cs` | |
| Bodies posed by rules: gait, limbs, joints' ranges, body limits, seats, holds | GTA-Like `ProceduralBody`, `CharacterIkRig` and others of its `Client/Animation` | `Rendering/Procedural` ([ProceduralAnimation.md](ProceduralAnimation.md)) | The poses are the same to the bit. Strikes, dives, flinches and clips over them stay, in a class derived from it; so do the files' places. New: any skeleton, placeholder clips |

Animation (skeletons, clips, IK, ragdolls), asset import, input bindings and the audio mixer are packages of their own
([FullEngine.md](FullEngine.md)) and are not judged here.

## Kept in the games

| What | Why |
|---|---|
| MassFrontier `CameraShake` | One slot, last shake wins, displacement and sight rule of the original it ports, held by its checks. A general shake that sums sources is open: MnB, Soccer and Griefborn have small ones of their own |
| MassFrontier `RtsCamera`, Tactical `RtsCamera` | Different rules: Z up in centimetres, mirrored view, height table; against an orbit round a table in metres. Little is shared beyond a clamp |
| Crowd impostors (GTA-Like), living impostors (Griefborn), until they move | The engine has one system for both now (`Docs/Impostors.md`); the games take it with their next engine update. What stays theirs: garments and layers, bake tools, corpse pages, light |
| MassFrontier `StoneShards`, `CalmedPulse`, `FxGpuParticles` | Posed by its clips; a rule; particle behaviour of the original that the engine's does not have (its `Docs/EngineGaps.md` lists what) |
| MassFrontier `GameMath`, `SpatialIndex`, `CatalogBits` | Integer rules of a lockstep simulation held to reference values; the index reads pool pages in its own units |
| MassFrontier model streaming | Its model, motion and atlas formats. The budget and texture upload it stands on moved |
| GTA-Like city (its cells' load, over the engine's streaming parts), interiors, traffic, police, stories, vehicle damage, casings, parachute, route fields | Content and rules |
| Material libraries of both | Each game's files, keys and tables; the maps themselves are the engine's `MaterialMaps` |
| Registries, sessions, pipelines | Each a game's list over the engine's classes |
| `FrameGate`, `MassFrontierGame.Perf` | The parts named are the game's frame |
| Bake and stage tools in `Tools/` of both, `lint.py`, `verify_parallel.py` | They read one game's sources or rules |
| Tactical `Font`, Soccer `PixelFont` | Text of a HUD: the Ui project's work. Their debug text can use `GridFont` |

## Candidates left

| What | Where | What moving would take |
|---|---|---|
| Seeded stream as a component (xorshift64*) | Tactical `Dice`, PMC Sim `Dice`, MnB `Dice` | One struct; each has its own seeding and conversions, and changing those changes every outcome |
| Summed camera shake | MnB `FollowCamera`, Soccer `SoccerCamera`, GTA-Like chase camera | A new small class; numbers of each stay |
| Follow camera kept out of walls and ground | MnB `FollowCamera`, GTA-Like `ChaseCamera` | An obstacle query of the game's, two easing rules |
| Immediate layer over the UI library | MassFrontier `HudSurface` | Its base classes; belongs to Ui |
| Logo screen at start | GTA-Like `StartSplash`, MassFrontier `FrontEnd` | One class with the picture and times given |
| Film strip of a capture run | GTA-Like `FilmStrip` | The capture options are the game's |
| Garbage meter that forgives one-off growth | MassFrontier `Checks/Gates/GarbageMeter.cs` | A test helper; would need a home for test helpers |
| JSON settings written whole | Griefborn `Profile`, CyberFPS `MenuPreferences`, PMC Sim `Settings` | They can call `SaveSlot.Write(path, bytes, backup: false)` now |
| Inventory grid, map view with paint | Griefborn `InventoryGrid`, GTA-Like `CityMap` | Rules and drawing are mixed |
| Anim Lab's use of `type.png` | GTA-Like `Client/View/AnimLab.cs` | Waits for the animation package, then `GridFont` |

For what the later packages brought. Found by a brief search; nothing of these games was moved:

| Engine part | Could take over |
|---|---|
| Asset import | CyberFPS `Editor/ContentBake.cs` (333 glTF files, the best fit), MnB `Tools/Blender/`, Soccer `Tools/Blender/build_models.py`, MassFrontier `Tools/Models/Convert.ps1` and Tactical `Tools/stage_art.py`, PMC Sim `Tools/bake_content.py`, Griefborn `Tools/World/stage.py` and `Tools/Surfaces/stage.py`, GTA-Like's weapon and vehicle preparation in `Tools/Bake` |
| Animation | Griefborn `Client/Art.cs` and `ArticulatedSystem`, CyberFPS `CharacterIkRig` and `ArticulatedCorpse`, MnB `Model.cs`, Tactical `ModelArt.cs` |
| Input actions | Griefborn `Client/Controls.cs`, MnB `Client/IronhostGame.cs`, Soccer `Client/SoccerGame.cs` |
| Mixer and music | Griefborn `StreamVoice` in `Client/SceneAudio.cs`, MnB `Client/Audio/Sounds.cs`, CyberFPS `Client/View/MatchSounds.cs` |
| Behaviour trees | CyberFPS `Brains/BehaviorTreeBrain.cs` |
| Text and subtitles | MassFrontier `Client/Hud/UiFont.cs`, Soccer `PixelFont`, GTA-Like `Client/Ui/SpeechLabels.cs`, Griefborn `Client/Trial.cs` |
| Timelines | MassFrontier `Client/Fx/FxView.Timelines.cs` |
| Pausing and stepping (`PlayControl`) | CyberFPS `Client/Interface/FrontEnd.cs` |
| Shader graphs, material effects | CyberFPS `MatchSurface.slang`, Griefborn `Fire.slang` and `BlackHole.slang`, Soccer `Field.slang` |
| Flow field repair | MnB `Game/World/Field.cs` |
| Terrain's hand layer | MassFrontier `Game/Map/MapBake.cs` |
