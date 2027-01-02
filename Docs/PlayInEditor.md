# Playing from the editor

The editor starts the game as a process of its own and talks to it over a local pipe: play, pause and step it, look into its worlds and change them, use its console, see what its frames take, and start it again with new code where it stood. Game code never runs in the editor, so a game that hangs or dies leaves the editor as it is.

| Where | What |
| --- | --- |
| `Runtime/DevLink/` | the game's end: `DevLinkServer`, `PlayControl`, `WorldCarry`, `HotReload`; the wire both use: `DevLinkWire`, `DevLinkChannel` |
| `Runtime/Diagnostics/FrameProfiler.cs` | measuring, reports, recordings; works without the link too |
| `Rendering/GpuPassTimes.cs`, `Framework/Vulkan/GpuTimer.cs` | GPU time by timestamps |
| `Rendering/DevLinkPicture.cs` | a picture of the window for the editor |
| `Editor/Live/` | the editor's end: `PlaySession` (process and link), `LiveView`, `ProfilerView`, `PlayTools` (buttons and keys) |

## What a game adds

1. In `codex.project.json` (`Docs/Editor.md`), commands run in the project's folder; `{scene}` and `{at}` are filled in from the scene that is open:

   ```json
   "Play": "bin/Dev/Game.exe --map \"{scene}\" --at {at}",
   "Rebuild": "dotnet build Game.csproj -c Release -p:CodexDevLink=true -p:OutDir=bin/Dev/",
   "Watch": "dotnet watch --non-interactive --project Game.csproj run -c Debug"
   ```

   `Play` must stay for as long as the game runs: the game itself, or a program that waits for it. `Rebuild` builds what `Play` starts; one that begins with `dotnet` gets the SDK it needs by itself (`Docs/Editor.md`, "What is got by itself"). Both `Rebuild` and `Watch` may be left out.
2. Build the game with the link in it: `-p:CodexDevLink=true`, or `-c Debug`, where it is on by itself.
3. As the game starts, before it starts other programs:

   ```csharp
   link = DevLinkServer.FromEditor("My game");      // null when no editor started it, or the build has no link
   if (link != null)
   {
       link.Add("game", world, components, prefabs); // ComponentCatalog; PrefabLibrary or null
       link.Console = console;                       // ConsoleSession, or none
       link.Profiler.Add("game", pipeline);          // each EcsPipeline that ticks
       link.Profiler.Add("frame", clock);            // a SectionClock, if there is one
       link.Profiler.Add(gpu = new GpuPassTimes(GraphicsDevice));
       gpu.Watch(framePipeline);                     // the one with the FramePasses
       var carry = new WorldCarry(world, components, prefabs);
       link.SaveState = to => carry.Save(to);
       link.LoadState = from => carry.Load(from);
       link.Picked = (w, entity, focus) => { };      // mark it, or move the camera to it
       link.TakeUpState();                           // last: everything a new game has is there
   }
   ```
4. Once a frame, before the ticks, on the thread that ticks and draws. `play` is a `PlayControl` of the game's, given to `FromEditor("My game", play)`, so the loop is the same without an editor:

   ```csharp
   link?.Pump();
   if (play.Quit) Exit();
   for (int n = play.Due(seconds, TickLength); n > 0; n--) host.Tick();
   ```

   Not from inside a system, and also while the game is paused: the pump is what takes it out of the pause.
5. At the end of `Draw`: `link?.AnswerPicture(GraphicsDevice);`. As the game ends: `link?.Dispose();`.

A second world (a client's beside a server's) is another `link.Add`. After a level change that makes a new world, `Add` it by the same name and give the profiler its pipelines again (`Profiler.Clear`). `link.Show(world, entity)` selects in the editor what was clicked in the game.

A loop with a clock of its own asks `play.Time(seconds)` for the frame's length and, paused, `play.TakeStep()`. In a networked game a pause holds only this process: the other end goes on, so pause a loopback session with both ends in it, or not at all.

## In the editor

| | |
| --- | --- |
| `PLAY` (F5) | runs `Play`; goes on when paused. The first time since the editor was opened it runs `Rebuild` before; after a change to code use `BUILD` or `RELOAD`. `PLAY HERE` among the scenes saves and bakes first |
| `BUILD` | runs `Rebuild` and starts nothing; what it says is in `LIVE` |
| `PAUSE` (F6), `STEP` (F10, with Shift ten) | whole ticks: a stepped run gives what a free one does |
| `STOP` (Shift+F5) | asks the game to end; after 5 s, or at a second click, ends its process |
| `LIVE` (F7) | entities on the left, output and console in the middle, the selected entity on the right |
| `PROFILER` (F8) | below |
| `RELOAD` in `LIVE` (Ctrl+F5) | keeps the state, ends the game, runs `Rebuild`, starts it again there |
| `WATCH` in `LIVE` | runs `Watch` |

The game runs on when the editor closes; it is then unpaused and at normal speed.

**Entities.** The tree is fetched 200 rows at a time and refreshed in turn; a search looks through all of them by name, by id or by component. A changed field is sent alone and set between two ticks, so what the game made of the other fields stays. A `LocalTransform` moves its tree at once; a physics body follows only if the game takes a transform over from the component. Components with references are named, not shown. Links to other entities are followed by a click. `SPAWN`, `NEW`, `DELETE` and components added or removed act on the running world only.

**Keeping a value.** The signs on a component put its present values, all of them, into the source, as one step to undo and unsaved until `SAVE`: `s` on the entity of the scene it came from (the scene has to be open), `p` on the entity of its prefab, `c` on the entity selected in the scene or prefab edited last.

## New code

Three ways, the dependable one first:

1. **`RELOAD`.** Works for any change. `WorldCarry` writes the components a prefab can hold and those marked `[Saved]`, field by field with their names, the tree, links, `Symbol`s and prefab origins; the new build reads what it still has, gives new fields their defaults, and says in the log what it left out. If the build fails, the state stays: mend it and `RELOAD` again.
   - Not carried: components marked `[NotAuthored]` without `[Saved]` (handles, bodies, caches), and whatever is kept outside of components. A service that implements `ISaved` is, when given to `WorldCarry`. Systems have to build their part again from the components, as they do for something spawned.
   - The entities the new run makes at its start and that hold a carried component are deleted for those carried over: a game that keeps a handle to its player looks it up after `TakeUpState`.
   - Entities of a scene take their values back when their part of the scene is loaded by then; those of parts not loaded are counted in the log and start afresh. One destroyed before the reload is there again.
   - A game with a full save game may give that as `SaveState` and `LoadState` instead.
2. **`WATCH`.** `dotnet watch` puts changed method bodies, new methods and new types into the running game without a restart. .NET decides what it can: a changed field of a struct, and so of a component, is a change it refuses, and it then starts the game anew, without its state. The engine forgets what it had read from the types (`HotReload`) and `DevLinkServer.CodeChanged` is raised between ticks. A changed constructor or field initialiser acts on new objects only: a game that wants it makes its pipelines again there. No more is promised.
3. A debugger attached to the game (its own process) has the same means as 2.

The editor itself reads the game's components when it opens: after a component was added or got other fields, open the editor again to have it in the inspectors. Until then `LIVE` shows it as plain text.

## The profiler

The game measures only while the view is open. Off, the cost is one test a frame and one a pass; on, frames allocate nothing and a report is made twice a second, whose own cost and allocations are left out of the frames.

- Left: frame time, bytes a frame allocated by the ticking thread and by all, garbage collections and how long they held the program, heap and memory; clocks' sections; the GPU's passes.
- Middle: the history, a click looks at that report; every group of every pipeline with its systems: time, wait at the sync point before it, bytes. An amber bar: on the critical path (`Docs/EcsFirstPlaybook.md`, 8). The group's tip says what it takes one system after another and at the least.
- Right: the clicked system's stage, share and history.
- `HOLD` stops measuring, `SAVE` writes `.codex/profiles/<time>.json`, opened again from `RECORDINGS`. A game can write the same file: `FrameProfiler.Take` and `ProfileRecording.Save`.

Batch and job systems run on several threads: their bytes are not counted ("not counted"), only those of the whole program. A pass's GPU time runs from its first to its last command, read back up to a few frames later without waiting. A device without timestamps has no `GPU` section. The profiler resets the pipelines' profiles, so an `UpdateClock` on the same pipeline shows less while it is on.

What is drawn outside of `FramePass`es: `gpu.Begin("hud"); ...; gpu.End();`. One time by itself: `GpuTimer`.

## Security

The link gives whoever holds it the run of the game, so it is closed in three ways.

- **Not in the build.** Everything that reads the environment or opens a pipe is compiled only with the symbol `CODEX_DEVLINK`, which `Runtime/CodexEngine.Runtime.csproj` defines when the MSBuild property `CodexDevLink` is `true`. By itself it is so in Debug builds that are not published. `Tools/EditProject.ps1` passes it for the editor's build of the game. **An exporter passes `-p:CodexDevLink=false`**; `DevLinkServer.Compiled` tells which build it is, and without it `FromEditor` returns null whoever starts the game.
- **Not without the editor.** The game listens only when it asks (`FromEditor`) and was started with a pipe name (128 random bits) and a token (256), made for each run. They come in the environment, which other users cannot read, not on the command line, and are taken out of it at once, so programs the game starts do not get them.
- **Local, one, bounded.** A named pipe for the current user only (`PipeOptions.CurrentUserOnly`), one connection at a time; no socket, no network. The first message must be the hello with the token, within 5 s and 4 KB, compared in constant time; after five refusals the game stops listening. Later messages to the game are at most 1 MB, and 32 levels deep; queues are bounded; a pump works on them for 8 ms at most, then the frame goes on (a single command is not cut short). Component names are looked up among components only, numbers have to be finite, handles have to be alive, paths have to lie in the content folder. The state is written only to the file named at the start.

Another program of the same user can read that user's processes in any case: the link does not protect against it.

## The protocol, version 1

A message is its length (u32, little-endian) and that many bytes of UTF-8 JSON, one object. `DevLinkWire.Version` is raised when a meaning changes; both ends must have the same. The editor opens with `{type: "hello", version, token}` and gets `{type: "welcome", version, game, process}` or `{type: "refused", why}`. Then it asks with `{id, do, ...}` and gets `{type: "reply", re: id, ...}`, with `error` in it when it could not be done.

| `do` | Takes | Gives |
| --- | --- | --- |
| `play`, `pause`, `quit`, `ping` | | |
| `step`, `scale` | `ticks`; `scale` (0 to 20) | |
| `about` | | `worlds` [{`name`, `prefabs`}], `console`, `state`, `pick` |
| `entities` | `world`, `parent` (0: the top), `text`, `component`, `skip`, `take` (to 500) | `rows` [{`e`, `title`, `children`, `prefab`}], `total`, `alive` |
| `entity` | `world`, `e` | `title`, `parent`, `prefab`, `path`, `stable`, `scene`, `components` {full type name: {`value`, `links`}}, `hidden` |
| `set`, `remove` | `world`, `e`, `component`, and to set `value`: the fields to change; added when missing | |
| `create`, `spawn`, `delete` | `world`; `parent`; `prefab`, `at` [x, y, z]; `e` | `e` |
| `select` | `world`, `e`, `focus` | |
| `watch` | `world`, `e` (0: none), `rate` (to 30 a second) | later `entity` messages, when it is another than before, or `gone` |
| `console`, `complete` | `line` | `lines` for the second; what the console says comes as `log` |
| `profile` | `on`, `every` (seconds) | later `profile` messages with a `report` |
| `picture` | | `png` (base64), after the next frame drawn |
| `asset` | `path` in the content folder | |
| `state` | | `said`; the state is in the file |

Without being asked the game sends `play` (paused, scale, steps, ticks), `log`, `selected`, `code` (hot reload), `bye`. An entity `e` is its whole handle, so one that has died is told from the next in its slot.

## Limits

- One editor to a game, one game to an editor.
- The game's window is its own: it is not drawn inside the editor's.
- `Play` has to be a program that stays; one started through a launcher that ends at once is taken as ended.
- `LIVE` asks for one list at a time: with many entities unfolded a row may be some seconds old.

Checks: `Tests/CodexEngine.Tests`, `DevLinkTests`.
