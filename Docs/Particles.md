# Particles

Effects are files, `<Folder>/<name>.particles.json`. The same file is edited in CodexEditor.exe, written as text, and played by a game.

| Piece | Where |
| --- | --- |
| An effect, its emitters, every field with its help | `Rendering/Particles/ParticleEffect.cs` |
| Reading and writing the files | `ParticleJson.cs` |
| A folder of effects, by name and by number | `ParticleLibrary.cs` |
| Playing and drawing, the GPU/CPU switch | `ParticleSystem.cs`, `Rendering/Shaders/Particles.slang` |
| The same motion on the CPU, with no GPU in it | `ParticleSimulation.cs` |
| How a particle is put on the screen, for a game's own effect | `Rendering/Shaders/ParticleCard.inc.slang` |
| The editor's particle mode and its command line | `Editor/ParticleView.cs`, `ParticleDocument.cs`, `ParticleTools.cs` |

## The file

```json
{
  "Note": "What it is and what the game gives it",
  "Emitters": [
    {
      "Name": "sparks",
      "Count": [14, 22],
      "Speed": [3.5, 8.4],
      "Spread": 0.55,
      "Life": [0.25, 0.6],
      "Size": [0.004, 0.008],
      "Gravity": 9.81,
      "Look": "Streak",
      "Blend": "Additive",
      "Color": "#ffaa46",
      "Color2": "#ffe682",
      "ColorOverLife": [[0, "#ffffff"], [1, "#ffffff00"]],
      "Brightness": 3.5
    }
  ],
  "Preview": { "Direction": [0, 0, 1] }
}
```

- Metres, seconds, radians. A range is a number or `[min, max]`; each particle draws its own value.
- Fields at their default are left out. A field that does not exist is an error, so a typing mistake is told.
- `Count` is thrown when the effect is played, `Rate` is a second's worth while it is streamed. An emitter may have both.
- `Preview` is what the editor plays it with (place, direction, tint, size, ...). Games do not read it.
- `CodexEditor.exe --particle-fields` prints every field with its type, default and help.

## In a game

```csharp
var library = new ParticleLibrary(folder);
var particles = new ParticleSystem(gpu, library);
int sparks = library.Find("Impact/metal");      // once; playing by number allocates nothing

var at = ParticleSpawn.At(point);               // then Direction, Velocity, Extent, Yaw, Ground, Tint, Size, Life, Speed, Count
at.Direction = normal;
particles.Play(sparks, at);                     // its Counts
particles.Stream(smoke, at, dt);                // its Rates; every frame it goes on

particles.Update(dt);                           // once a frame, before the first render pass
particles.Draw(material, viewProjection, height, ParticleBlend.Alpha);
particles.Draw(material, viewProjection, height, ParticleBlend.Additive);
```

`particles.DrawPlain` draws unlit. For a game's own light and fog, include `ParticleCard.inc.slang` in its effect, add two pixel stages
(`ParticleCover` for the alpha ones, `ParticleGlow` for the additive ones) and name the two techniques in a `ParticleMaterial`.

`library.Reload()` reads the files again; numbers stay. A file that does not read throws and changes nothing.

## GPU or CPU

The GPU is the default: the CPU uploads only what was played this frame, compute passes make and move the particles and write the
cards the draws take. The CPU simulation does the same steps and draws the same way. Use it when:

- the game must know where particles land (blood that leaves marks): `"Cpu": true` in the effect's file, or `always on the CPU` in the
  editor. Then read `particles.Landings` after `Update`. For effects of few particles;
- there is no GPU: checks and tools use `ParticleSimulation` by itself;
- something looks wrong and you want to know which side it is on: `particles.Mode = ParticleMode.Cpu` moves everything there, the
  editor has `ON CPU` and `--particles-on-cpu`.

A change to the motion is made in both `Particles.slang` and `ParticleSimulation.cs`.

## The editor

`PARTICLES` (O) shows the effects in place of the prefabs; `--particles [Folder/effect]` starts there.

- Left: the effects with a search box, and the open one's emitters. Middle: the effect playing. Right: the selected emitter's fields, then
  the preview's. Hover a field for its help. A change shows at once, on the particles already flying too.
- Space pauses, R restarts, F frames it, Up and Down pick an emitter, Ctrl+D copies it, Del deletes it, Ctrl+S saves, Ctrl+Z and Ctrl+Y undo
  and redo.
- `x 1/4` and `x 1/16` slow it down, `ALONE` plays only the selected emitter, `GROUND` gives it ground to fall on, `MOVE` plays it from
  something moving.
- `COPY FIELDS` and `PASTE AS NEW` take an emitter to another effect.

## The command line

| Command | Does |
| --- | --- |
| `--particle-fields` | every field; no window |
| `--check-particles [name begins]` | reads each effect, plays it on the CPU and prints how many live at most, how long, how far it reaches, how many land; exit code 1 when one is bad or shows nothing; no window |
| `--particles <key> --capture f.png --at .1,.5,1` | pictures at those seconds after it starts (`f_1.png`, `f_2.png`, ...), the same moments each run |

To change an effect as text: edit the file, `--check-particles <key>`, then `--capture` and look.

## Limits

- No textures: puffs, streaks, cards and wings are drawn by the shader.
- Alpha particles are not sorted by depth: the puffs are drawn first, then the solid ones (cards, streaks, wings), each oldest first.
- The count alive on the GPU is the places held there, some of whose particles may be dead already.
- Ground is one level height for each play. Nothing else is hit.
- 65,536 at once on the GPU unless told otherwise; past that the oldest go. A frame's run is let go when its longest life is over, so one
  long-lived emitter keeps the places of the short ones thrown with it.
