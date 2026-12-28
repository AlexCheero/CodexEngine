# Console, clocks and debug drawing

What a game uses to look into itself while it runs. All opt-in; none of it allocates per frame once warm.

## Console

`ConsoleCommands` (Runtime, `CodexEngine.Commands`) runs, completes and lists commands without a screen, so checks and a server run
the same lines. `ConsoleSession` holds the output, the line, the history and the completions. `ConsoleView` (Rendering) is the panel.

```csharp
var commands = new ConsoleCommands();
commands.Add("tp", "tp <x> <z>", "teleport", (words, lines) => lines.Add(Teleport(words)), "goto");
commands.Add("race", "race | race start [laps] | race bet <n>", "the race", Race);   // forms, a bar between them
commands.Notes.Add("keys: F1 a car ahead");                                          // under help's list
console = new ConsoleView(GraphicsDevice, new ConsoleSession(commands));
console.Readouts.Add(new(() => showPlace, () => Place(), Color.Khaki));        // a line at the top while its switch is on

var mouse = Mouse.GetState();
bool typing = console.Update(keys, lastKeys, mouse); // true: the keys and the mouse are the console's
mouse = console.ForGame(mouse);                    // what the game may see of the mouse
Mouse.IsRelativeMouseModeEXT = !console.Open;      // the pointer, while it is open
IsMouseVisible = console.Open;
console.Session.AfterTick();                       // after every tick
console.Draw((float)seconds);                      // over the HUD
```

` or F10 opens it; Enter, Up/Down, Tab, PgUp/PgDn or the wheel, Esc. Every game has `help [word]`, which lists the commands there are (a line
for each form, or only those with the word in their names), and `clear`; adding a command of the same name replaces it. A double click on a line
of help or of Tab's list runs its command as far as its words are given: `[laps]` may be left out, but a form with `<n>` or `on|off` in it is only
begun in the line being typed. A command's answer can hold such lines too: `lines.Add(commands.Offer("  the blue car", "spawn blue"))`.
An interface that reads the keys itself (`UiHost`) must not have them while `Update` returns true: set its `InputEnabled` to false, or Enter also
presses the focused button.

A command whose work a tick does (it makes a request entity) is counted by an
overridden `Pending` and answered by `Collect`; the session asks after each tick, and says so when the game is paused.
Override `Options` for what Tab offers after a command's word. `RunScripted` runs lines for a run nobody types in and echoes them.
Text is ASCII: the built-in `GridFont` (DejaVu Sans Mono) or one of the game's.

## Debug drawing

```csharp
world.SetService(new DebugShapes());                                           // once
world.Service<DebugShapes>().AddSphere(at, 2, DebugColor.Red, seconds: 1);     // in any system, on any thread
debugDraw = new DebugDraw(GraphicsDevice);
debugDraw.Draw(shapes, view, projection, frameSeconds);                        // once a frame, where the scene's depth is bound
```

Lines, arrows, crosses, axes, boxes, circles, spheres, capsules (`Runtime/Diagnostics/DebugShapes.cs`) and words, for one drawn frame or
some seconds, hidden by the scene or on top. A fixed-tick system gives at least the tick's length, or its shapes miss the frames between
ticks. A server without a view should leave `DebugShapes` out or `On = false`: shapes are let go only as frames are drawn. Colours are
written as they are: draw with `tested: false` over the finished picture for true ones, or into a linear scene for the depth test.
At most 131,072 lines and 4,096 words are held; what goes over is counted in `Dropped`.

## Clocks

A profiler with history, stages, allocations and GPU passes, in the editor or as a file: `Docs/PlayInEditor.md`, "The profiler".

- `SectionClock`: a stretch of the frame split into named sections, `Start` and a `Lap(n)` at the end of each.
- `UpdateClock`: an update's sections and the pipeline's systems over a run of frames, printed as medians (lines begin `UPDATETIME`).
- `GpuClock` (Rendering): the frame's GPU time with the draw's sections (lines begin `GPUTIME`). It waits for the GPU twice a frame, so the
  frame rate of the run means nothing.
- `PacingProbe`: how evenly frames come and what the camera's motion looked like; `PacingProbe.Parse("1500,out.csv,240")`.
- `FrameClock`: frame times snapped to the display's whole refresh periods, for a game's step.
- `PoolGrowth.Since(before)`: counts a pool that grew, so an allocation check can allow it by name and size.
- `JitWarmup.Start(JitWarmup.WithReferences(assembly, "MyGame", "Codex"), done)`: compiles the code in the background after a load.
