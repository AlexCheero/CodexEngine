# Changes

By version, the newest first. The rule for the number is in `Docs/Packages.md`. **Breaks** says what a game must change.

## 0.1.0, not released yet

The first version with a number. Before it, games pinned a commit; this entry is what came after `8046216`. All of it builds; what has been
tried and what not is in `Docs/FullEngine.md`.

- Moved out of the games: saves, console, debug drawing, free camera and others (`Docs/GamesToEngine.md`, `Docs/Saves.md`, `Docs/DeveloperTools.md`).
- Animation: layered state machines, root motion, IK, ragdolls (`Docs/Animation.md`).
- Asset import from glTF, OBJ, FBX and `.blend` with settings beside the source, `codex-import` (`Docs/AssetImport.md`).
- Materials as files with effects of a game's own (`Docs/Materials.md`).
- Input actions with rebinding, joints, vehicles, cloth and ropes, audio buses with effects (`Docs/InputPhysicsAudio.md`).
- Rendering: motion of moving parts, decals, water, particles in the stock frame, shader functions for a game's own effects (`Docs/Rendering.md`, `Docs/Particles.md`).
- Play, live editing, reloading and a profiler from the editor (`Docs/PlayInEditor.md`).
- Systems of a pipeline side by side (`Docs/Handoff-2-parallel-systems.md`).
- Timelines, behaviour trees, films, text of any language, subtitles (`Docs/GameServices.md`).
- `codex-export` and EXPORT in the editor pack a game for players (`Docs/Export.md`).
- Extensions of the editor by a game's own assemblies (`Docs/Editor.md`, "Extensions").
- A template for new games with `Tools/NewGame.ps1` and `.sh`, the sample `Samples/Pond`, content made with a game's build
  (`Tools/GameContent.targets`), `codex-bake` (`Docs/GettingStarted.md`).
- One version, NuGet packages, XML documentation, API docs as Markdown (`Docs/Packages.md`), a build on GitHub.
- ECS: `filter.ForEach` and `batch.ForEach` with struct jobs, cheaper `Get`, `Add`, `Remove` and command buffers, the core runs under Native AOT;
  the loops for several component types come from `Tools/EcsCodeGen` (`Docs/CodeGeneration.md`).
- Tests: `--shard i/n`, tests that draw with `--gpu`, and tests for the framework, networking, rendering and tools. `Docs/AgentGuide.md` for agents.
- Faster: network bit streams and the default serializer, matrix multiplication, flow field integration (`Docs/CodeGeneration.md`).
- About 50 faults found by the new tests and repaired. What a game may notice: nearest points of two capsules (crowds push apart differently), the place of a
  wheel under a part of a vehicle, saturating utility curves with odd powers, simplified meshes keep the borders of their surfaces, adaptive exposure
  reaches its target, negative values in `NormalizedByte4` and `NormalizedShort4`, `Matrix.Decompose` of mirrored matrices, Ogg music that loops
  or seeks, handles after `RestoreState`, reconnecting and long input replays, one more run of the asset import for sources with several references.
- Networking, repaired: a link that connects again gets a new session under its old peer index; a player may rejoin a replayed game more than once (up to `MaxIntervalsPerPeer`);
  events beyond the reliable window wait (`ReliableChannelConfig.Backlog`) and lost ones are counted (`StateSyncServer.EventsDropped`); a slow reader of a
  reliable channel no longer stops it; ghosts are despawned though the transport gave up the packet that brought them; inputs too large to repeat in one
  packet are sent; "server full" is said again when it was lost; replayed packets keep no session alive; damaged packets allocate nothing large.

**Breaks**

- Network ids stay under `NetworkId.DefaultLimit` (1,048,576): clients refuse higher ones and `GhostTable.Register` throws. Only a server that never set
  `GhostTable.Gate`, so that no id comes back, can reach it: set the gate, or raise `GhostTable.IdLimit` and `StateSyncConfig.NetworkIdLimit` together.
- `InputSyncClientLink` calls its session factory again after a reconnect: it has to return a session with a new initial world each time.
- The engine's assemblies are version 0.1.0; they were 1.0.0. Only what names their version notices, such as a binary built against the old ones.
- `ComponentMeta<T>` can be read but not written from outside the ECS. The games were not searched for it.
- `SimulationRegistry` refuses a `[SimulationState]` component that holds references; it took it silently.
- `SetData` and `GetData` of textures refuse an array too small for the region; they read or wrote past it.
- Serializers made by `NetSerializerGenerator` have other local names when made again; the bits they send are the same.
