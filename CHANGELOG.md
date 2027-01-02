# Changes

By version, the newest first. The rule for the number is in `Docs/Packages.md`. **Breaks** says what a game must change.

## 0.1.0, not released yet

The first version with a number. Before it, games pinned a commit; this entry is what came after `8046216`. All of it builds; what has been
tried and what not is in `Docs/FullEngine.md`.

- Moved out of the games: saves, console, debug drawing, free camera and others (`Docs/GamesToEngine.md`, `Docs/Saves.md`, `Docs/DeveloperTools.md`).
- The sound follows the system's default output while the game runs, such as Bluetooth headphones connected or taken off (`Docs/InputPhysicsAudio.md`); it stayed where it began.
- The editor builds the game: `BUILD`, and `PLAY` the first time it is pressed (`Docs/PlayInEditor.md`). What is missing on a PC is got by itself: the .NET SDK, now once for a
  user in `%LOCALAPPDATA%/CodexEngine/tools`, the engine of a game cloned without it, and Git for `CodexHub`, whose first button sets all up (`Docs/Editor.md`, `Docs/Artists.md`).
  A game made earlier gets the double click by copying `Edit.cmd` and `Engine.ps1` from `Templates/CodexGame`, with the engine's folder in place of `@ENGINE@`.
- The console takes the mouse: the wheel scrolls, a double click runs a command from `help`. `help` and `clear` are in every `ConsoleCommands`, a line
  for each form of a command. **Breaks**: a game's own `help` is no longer needed (its extra lines go in `Notes`); `ConsoleView.Update` takes the
  mouse's state, and the game shows its pointer while the console is open and reads the mouse through `ForGame` (`Docs/DeveloperTools.md`).
- Animation: layered state machines, root motion, IK, ragdolls (`Docs/Animation.md`).
- Bodies posed by rules (`CodexEngine.Rendering.Procedural`): gait, planted feet, limbs within the joints' ranges, seats, holds. With it stand-in clips for
  any two-legged skeleton and a state machine over them: `codex-placeholders`, PLACEHOLDERS in the editor (`Docs/ProceduralAnimation.md`).
- A clips' file with a clip in which nothing moves can be read again; it was refused.
- Asset import from glTF, OBJ, FBX and `.blend` with settings beside the source, `codex-import` (`Docs/AssetImport.md`).
- Materials as files with effects of a game's own (`Docs/Materials.md`).
- Input actions with rebinding, joints, vehicles, cloth and ropes, audio buses with effects (`Docs/InputPhysicsAudio.md`).
- Physics that can be measured and tuned: contact forces, joint loads, motors with a torque for each direction, overlap depth, solver passes and
  tolerances, speed limits, mass and inertia by hand, solving on the calling thread, saving and restoring a world (`Docs/InputPhysicsAudio.md`, "Measuring", "Precision").
- Rendering: motion of moving parts, decals, water, particles in the stock frame, a render origin for large worlds, shader functions for a game's own effects (`Docs/Rendering.md`, `Docs/Particles.md`).
- Distant bodies as cards, one for each rigid piece, in any pose, with pictures taken while loading or baked (`Docs/Impostors.md`); `EffectParameter.CopyFrom`. Nothing changes for a game that does not use them.
- Play, live editing, reloading and a profiler from the editor (`Docs/PlayInEditor.md`).
- Systems of a pipeline side by side (`Docs/Handoff-2-parallel-systems.md`).
- `WorldStreamer`'s and `JitWarmup`'s threads run at the usual priority instead of below it: with another program on every processor one of them kept a
  garbage collection, and the game with it, waiting for 0.3 to 5 s. A game that relied on it raises its main thread's priority.
- Random numbers for endless generated worlds without a seed or coordinates, `LatticeState` (`Docs/EndlessGrids.md`).
- Sticks, drag zones and buttons on a touch screen, `TouchControls` (`Docs/InputPhysicsAudio.md`, "Touch").
- `codex-bake` without scenes says so and succeeds; it failed, and with it the build of a game that makes its world while it is played.
- Timelines, behaviour trees, films, text of any language, subtitles (`Docs/GameServices.md`).
- `codex-export` and EXPORT in the editor pack a game for players (`Docs/Export.md`).
- Export for Linux, macOS, Android and iOS: `--platform`, several at once. Linux runs; macOS is made and not tried on a Mac; an app for
  Android builds, and `Samples/Pond` runs in Google's emulator, not yet tried on a phone; one for iOS is written as a project and needs a Mac (`Docs/Export.md`, "Phones"). `Tools/Native` builds the three
  native libraries no package has for phones: `vma`, `stb` and `jolt`, the last with a C interface of our own for the functions the engine calls.
- An export takes the content that is there after the publish: a bake in the game's build that replaced files, or made the first ones of a fresh checkout, made it fail.
- Framework, for phones and MoltenVK: no drawing in the background, a new surface when the old one is lost, the whole screen, compressed textures unpacked on a GPU without
  them, no `VK_KHR_portability_enumeration` where it is not known, and drivers without `VK_KHR_push_descriptor`, such as the emulator's (`Docs/Vulkan-port.md`).
- Framework, minimize and restore: a rebuilt swapchain no longer counts the frame under way as finished (the next one could write over buffers the GPU
  was reading), a present waits a second at most for a window image, a Windows driver is told not to take the display for itself, and a paint
  that arrives inside a frame draws none of its own (`Docs/Vulkan-port.md`).
- Framework, waiting for the GPU: no wait is without end. Each lets the window's messages through while it waits, as a driver that restores a window
  may need an answer from the very thread that waits for it, and after 30 s without progress the game ends with a `TimeoutException` instead
  of hanging (`Docs/Vulkan-port.md`).
- Extensions of the editor by a game's own assemblies (`Docs/Editor.md`, "Extensions").
- `CodexLauncher.exe` (`Launcher.cmd`): a window with the games of a PC, to add one by its folder and open it in the editor (`Docs/Editor.md`, "The launcher").
  `FolderDialog`: the system's dialog for a folder.
- A template for new games with `Tools/NewGame.ps1` and `.sh`, the sample `Samples/Pond`, content made with a game's build
  (`Tools/GameContent.targets`), `codex-bake` (`Docs/GettingStarted.md`).
- One version, NuGet packages, XML documentation, API docs as Markdown (`Docs/Packages.md`), a build on GitHub.
- ECS: `filter.ForEach` and `batch.ForEach` with struct jobs, cheaper `Get`, `Add`, `Remove` and command buffers, the core runs under Native AOT;
  the loops for several component types come from `Tools/EcsCodeGen` (`Docs/CodeGeneration.md`).
- An export has the program alone on top and the rest in `Game/` (`Folder`); `Tools/ProgramAbove.targets` does it for a game's own publish. `Sign` signs what
  has no signature. A game built as `Exe` closes the console Windows opened for it alone (`Docs/Export.md`).
- `DitheredFade`: a fade that is drawn solid, by dots, and blended smooth by temporal smoothing (`RenderQuality.SmoothDither`, on by default; `Docs/Rendering.md`).
- Tests: `--shard i/n`, tests that draw with `--gpu`, and tests for the framework, networking, rendering and tools. `Docs/AgentGuide.md` for agents.
- Faster: network bit streams, the default and the generated serializers, snapshots, matrix multiplication, `GridPathfinder`, flow fields and their sampling,
  `Effect.Apply` (`Docs/CodeGeneration.md`). Routes and the bits on the wire are the same; serializers a game has committed read differently when generated again.
- `codex` (`Codex.cmd`, `Tools/Codex`): one engine checkout for all games of a PC (`link`), `check` and `update` for all of them, `layout` for the standard layout
  (`Docs/GameLayout.md`). `codex publish` and `CodexHub` give artists a game, its editor and a way to send their work without a compiler (`Docs/Artists.md`).
  A game's shader includes the engine's by their names alone: `Rendering/Shaders` is searched like `Framework/Shaders`.
  The template says where the engine is in one place and keeps source art in Git LFS. Games as they are build as before; to be linked they follow the layout.
- `codex-netgen` (`Tools/NetSerializerGen`) writes the serializers of a game's `[Replicated]` components, and checks with `--check` that they are current.
- About 50 faults found by the new tests and repaired. What a game may notice: nearest points of two capsules (crowds push apart differently), the place of a
  wheel under a part of a vehicle, saturating utility curves with odd powers, simplified meshes keep the borders of their surfaces, adaptive exposure
  reaches its target, negative values in `NormalizedByte4` and `NormalizedShort4`, `Matrix.Decompose` of mirrored matrices, Ogg music that loops
  or seeks, handles after `RestoreState`, reconnecting and long input replays, one more run of the asset import for sources with several references.
- Networking, repaired: a link that connects again gets a new session under its old peer index; a player may rejoin a replayed game more than once (up to `MaxIntervalsPerPeer`);
  events beyond the reliable window wait (`ReliableChannelConfig.Backlog`) and lost ones are counted (`StateSyncServer.EventsDropped`); a slow reader of a
  reliable channel no longer stops it; ghosts are despawned though the transport gave up the packet that brought them; inputs too large to repeat in one
  packet are sent; "server full" is said again when it was lost; replayed packets keep no session alive; damaged packets allocate nothing large;
  an event that comes after its ghost has gone makes no empty ghost and is counted (`StateSyncClient.EventsDropped`), as is one too large for its channel;
  a `BitWriter` that has no room for a number writes no part of it.
- AI, physics and tools, repaired: `GoapPlanner` finds the cheapest plan also when an action gives many facts; of several enablers a `UtilitySelector` takes the
  best; equal boxes stacked flush support each other (`SupportLayers`); a `JointRange` holds every twist it grew from; a stopped flow field stays
  empty, and a flee field no longer differs from run to run; `ConsoleSession.RunScripted` is heard by the listener; a timeline's key is not dragged onto another; a new export drops the old one's symbols.
- Framework, repaired: sources of sounds nobody holds are freed; `MusicPlayer.Playing` names what is heard, not what is read ahead; a WAV's loop has its last
  frame; the D-pad in a `GamePadState` made by hand; packed `.xnb` files with x86 code, and damaged ones refused; infinite halves; gesture times.
- Drawing: `BlendState.MultiSampleMask` and an instance frequency above 1 work (`Docs/Vulkan-port.md`); entries of a material library may leave things out;
  the validation layer has nothing to say about the engine's own tests.

**Breaks**

- `GameExport.Runtime` (the constant `win-x64`) is gone: the platform is `ExportSettings.Platform`, its name in .NET `ExportPlatforms.Runtime`.
- Exports for Windows and Linux: libraries, `Content` and `Licenses` are in `Game/`; scripts that look for them, and `Remove` patterns, are from there. `"Folder": ""` keeps the old layout.
  A game that looks for its files beside `Environment.ProcessPath` has to use `AppContext.BaseDirectory`.
- A game built as `Exe` and started by a double click loses its console; `CodexEngine.KeepConsole` keeps it.
- `StateSyncClient`: connecting again empties its world of the last session's ghosts; they stayed for ever if they died in between.
- `EventWriter` takes one more argument, `Action<uint> queued`. Only code that registers its own instead of `[EventComponent]` notices.
- `Fix64.Asin`, `Acos` (near ±1) and `Sqrt` (above about 2^31) give other, exact values: peers and replays need the same build.
- `NetSerializerGenerator` refuses `[NetBits(1)]` on a signed integer, which could only hold 0 and -1: use an unsigned one.
- A texture reads as black in the passes that draw to it; what it read before was undefined.
- The loop of a `SoundEffect` read from a WAV is one frame longer: the file names its last frame, not the one after.
- Network ids stay under `NetworkId.DefaultLimit` (1,048,576): clients refuse higher ones and `GhostTable.Register` throws. Only a server that never set
  `GhostTable.Gate`, so that no id comes back, can reach it: set the gate, or raise `GhostTable.IdLimit` and `StateSyncConfig.NetworkIdLimit` together.
- `InputSyncClientLink` calls its session factory again after a reconnect: it has to return a session with a new initial world each time.
- The engine's assemblies are version 0.1.0; they were 1.0.0. Only what names their version notices, such as a binary built against the old ones.
- `ComponentMeta<T>` can be read but not written from outside the ECS. The games were not searched for it.
- `SimulationRegistry` refuses a `[SimulationState]` component that holds references; it took it silently.
- `SetData` and `GetData` of textures refuse an array too small for the region; they read or wrote past it.
- Serializers made by `NetSerializerGenerator` have other local names when made again; the bits they send are the same.
