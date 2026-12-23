# Game services

What many games need beside the world itself: timelines, behaviour trees, films, text of any language, subtitles and the settings that make a game
playable for more people. Each is there when a game sets it up, and costs nothing otherwise. The save system, the console and debug drawing have
their own documents.

## Timelines (`Runtime/Timeline`)

A cutscene, a door that opens in steps, a camera that moves round a menu: values over time, in `<name>.timeline.json` anywhere under `Content`, edited in the
editor (`Docs/Editor.md`, "The timelines").

```json
{"Length": 6, "Tracks": [
  {"Kind": "Transform", "Target": "Gate/Leaf", "Rotation": [[0, [0, 0, 0, 1], "Smooth"], [2, [0, 0.7071, 0, 0.7071]]]},
  {"Kind": "Shots", "Clips": [{"At": 0, "Name": "Cameras/Wide"}, {"At": 3, "Name": "Cameras/Close", "BlendIn": 1}]},
  {"Kind": "Field", "Target": "Lamp", "Field": "LocalLight.Range", "Keys": [[0, 0], [1, 5, [0.4, 0, 0.2, 1]]]},
  {"Kind": "Subtitle", "Clips": [{"At": 1, "Length": 2, "Name": "gate.opens", "Speaker": "guard"}]},
  {"Kind": "Signal", "Clips": [{"At": 2, "Name": "GateOpen"}]}]}
```

A key is `[time, value]` with, third, how it goes on to the next: `Linear` (left out), `Step`, `Smooth`, `In`, `Out`, `Spline`, or a curve's two handles.

| Kind | Its clips or keys | What the game does |
| --- | --- | --- |
| `Transform` | `Position`, `Rotation` (a quaternion), `Scale`, `FieldOfView` (radians), against the parent | nothing |
| `Shots` | cameras by name, cut or blended with `BlendIn`; no name: the game's own camera | lists `TimelineCameraSystem` |
| `Field` | any number, vector, turn, colour, bool, enum or name of a component | nothing |
| `Active` | a component is there during the clips (`Absent`: is not) | nothing |
| `Subtitle` | makes a `Subtitle` | shows them (below) |
| `Signal` | an entity with `TimelineSignal` for a tick | reads it |
| `Sound` | an entity with `TimelineSound` for as long as the clip is on | plays `Cue` there from `Time` |
| `Animation` | `TimelineAnimation` on the target: two clips and how they mix | gives the target an `Animator`: `AnimatorSystem`, listed after `TimelineSystem`, lays the clips of its set over the machine's pose |
| `Parameter` | a number by name | `timelines.Parameter = animators.SetParameter;` with the `AnimatorLibrary`, or a function of its own |

To play one:

1. At setup: `world.SetService(new TimelineLibrary(contentFolder, components))` and `world.SetService(new TimelineClock())`.
2. List `TimelineSystem` before `TransformSystem`, in Update or, for what the simulation stands on, in FixedUpdate; `TimelineCameraSystem` in LateUpdate before `CameraSystem`.
3. Set `TimelineClock.Step` to the tick's seconds before the world ticks, 0 while the game is paused.
4. `Timeline.Play(world, player, "Timelines/gate.timeline.json")`, or put a `TimelinePlayer` on an entity in the scene. A name in the file is a path from the player down
   (`Gate/Leaf`), or else from the first entity of the world that has the first name; `Timeline.Bind(world, player, "Hero", entity)` names one that is only known in play.

At its end it stops, holds or loops; `Pause`, `Resume`, `Seek`, `Stop` and a speed, also backwards, are there. Stopped, everything it drove is put back to what it was,
unless `KeepValues` is set. Only the player's component is state; what targets held before is kept in the system (its summary says what that means for a rollback).

Left out: timelines inside timelines, and recording a performance into keys. A track plays clips without their events and root motion: move the target with a `Transform` track.

## Behaviour trees (`Runtime/AI/BehaviorTree*.cs`)

Decisions as a tree of nodes, run each tick or every so many seconds. The tree is data, in code (`BtSpec`) or in `<name>.tree.json`; all that a running tree keeps is
in two unmanaged components of its entity (`BehaviorTree`, and `BtBoard` with 16 values), so it is captured, rolled back and hashed with the rest.

```json
{"Kind": "Selector", "Children": [
  {"Kind": "Condition", "Name": "Has", "Key": "enemy", "Abort": "Both", "Child":
    {"Kind": "Sequence", "Children": [{"Kind": "Action", "Name": "WalkTo", "Key": "enemy", "A": 2}, {"Kind": "Action", "Name": "Hit"}]}},
  {"Kind": "Sequence", "Children": [{"Kind": "Action", "Name": "Wander"}, {"Kind": "Wait", "A": 1, "B": 3}]}]}
```

Kinds: `Sequence`, `Selector`, `Parallel`, `Condition`, `Chance`, `Action`, `Wait`, `Invert`, `Succeed`, `Fail`, `Repeat`, `Cooldown`, `Timeout`, `Tree` (another one in its
place). `Abort` lets a condition whose answer changes give up what it guards (`Self`) or what runs below it in the list (`Lower`). A tree remembers at most 40 numbers.

1. `var library = new BtLibrary();` then the game's functions, static: `library.Condition("CanSee", ...)`, `library.Action("WalkTo", walk, giveUp)`. `Has`, `IsAbove`, `IsBelow`, `Forget` and `Put` are there.
2. `library.Load("Content/Trees")` or `library.Add("guard", spec)`; `world.SetService(library)`; set `library.Step` before each tick.
3. List `BehaviorTreeSystem`. Give an entity a `BehaviorTreeRef` with the tree's name, or call `library.Start`.

It is a batch system: conditions and actions write their own entity only and leave the rest to `leaf.Commands`. `library[tree].Running(...)` says in words what an entity is at.
Left out: an editor for trees and a view of them running (not wanted), and trees that change while they run. For a choice by scores there is
the utility AI (`Docs/Pathfinding-and-utility-ai.md`); an action may well ask it.

## Films (`Runtime/Video`, `Rendering/VideoPlayer.cs`)

`VideoPlayer` plays MPEG-1 video with MP2 sound, decoded in managed code on a thread of its own: no native library, no patent fees, one format. It is a port of pl_mpeg
(`ThirdParty/PlMpeg`; its MIT notice goes with a game in `Content/Licenses`).

```
ffmpeg -i in.mp4 -c:v mpeg1video -q:v 4 -g 15 -vf "scale=1280:720:out_color_matrix=bt601,format=yuv420p" -r 30 -c:a mp2 -b:a 192k -ar 48000 -f mpeg out.mpg
```

`-q:v` is the quality (2 best, 8 poor), `-g` how many pictures at most lie between two that a seek can go to. `-r` has to be a rate MPEG-1 has: 23.976, 24, 25, 29.97, 30, 50, 59.94, 60.

```csharp
film = new VideoPlayer(gpu, "Content/Films/intro.mpg") { Volume = bus.Gain };
film.Play();
film.Update(dt);                                              // each frame, before anything else is drawn
batch.Draw(film.Texture, film.Fit(screen), Color.White);      // or on a material: a television in the world
if (film.Ended) ...
```

- `Play`, `Pause`, `Stop`, `Seek(seconds)` to the exact picture, `Loop` without a gap, `Position`, `Duration`, `Volume`. `Ready` is true once there is a picture; a film that is not playing shows its first.
- The pictures follow the sound that was heard. Without sound, or without a device for it, they follow `dt`: give 0 or `Pause` it while the game is paused.
- Opening reads a little from the file's start and end, on the calling thread. Open it before it is needed.
- `MpegFile` decodes without a screen, `VideoReader` ahead of time without one, `SampleStream` (`Audio/`) plays any samples made while they are heard.

Left out: other formats (MPEG-4, AV1 and VP9 need a native decoder), the file's subtitles (use a timeline's), transparency, several sound tracks, and leaving pictures out in a
decoder that lags behind: a machine too slow for the size sees them late.

## Text of any language (`Runtime/Typography`, `Rendering/TextFont.cs`, `Ui/UiFonts.cs`)

Right-to-left and mixed lines are ordered after Unicode's rules (UAX 9), lines broken after them (UAX 14, Chinese and Japanese too), Arabic and Persian letters joined, and glyphs painted from
TrueType files as they are needed, with fonts to fall back on.

- In the interface: `new UiFonts(gpu).Add("Main", "Content/Fonts/Main.ttf").Fallback("Content/Fonts/Arabic.ttf").Install()` after the `UiHost`. Gum's texts then need no baked fonts for these families.
- Turned round as a whole: `host.Mirrored = true; host.Rebuild();` and `fonts.Direction`.
- Without Gum: `TextFont.Draw(batch, text, at, color, width, align)`, which allocates nothing once the characters were seen.

Left out: scripts that need a font's own substitution tables (Devanagari and the other Indian scripts, Khmer, Burmese, Arabic in Nastaliq), OpenType fonts with PostScript outlines (`.otf`), hinting,
kerning from `GPOS`, Thai line breaks inside a run of words, colour emoji. In Gum: characters above 65535, texts with markup and what is typed in a text box keep their order as
written, and rows and grids are not mirrored.

## Accessibility (`Runtime/Accessibility`)

`AccessibilitySettings` is one object, saved as JSON beside the game's other settings and set as a service. After a change call `Touch()`.

| Setting | Who follows it |
| --- | --- |
| `TextScale`, `HighContrast` | the interface, after `UiHost.Follow(settings)`: larger, and elements with a state category `HighContrast` take its state `On` or `Off` |
| `Subtitles`, `Captions`, `SpeakerNames`, `SubtitleSize`, `SubtitleBackground` | `SubtitleSystem` and `UiSubtitles` |
| `ColorVision`, `ColorStrength` | `ColorAssist` (`Rendering`), the frame's last pass; `Simulate` shows the game's maker what such a player sees |
| `Narration` | `UiHost.Narrated` tells the focused control's text; the game gives it to a voice |
| `ReduceMotion`, `CameraShake`, `Flashes`, `Toggled` | the game: multiply its shake and flashes; `HoldOrToggle.Read` for a button that is held or pressed twice |

Subtitles, whoever says them: `Subtitles.Say(world, "guard.halt", "guard")`, a `Subtitle` component for one that lasts as long as something else, or a timeline's track. List `SubtitleSystem`
(LateUpdate) with a `SubtitleBoard` as a service; `UiSubtitles` shows the board, or a view of the game's own does.

Left out: a screen reader or voice of the system's (there is no such binding here), and finding dangerous flashes in the picture: `Flashes` only tells what the player wants.
