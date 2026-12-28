# Procedural animation and placeholder clips

A person posed by rules in place of clips, on any skeleton with two arms and two legs. Two uses:

- **Stand-ins for clips nobody has drawn yet**: a tool plays the figure on your skeleton and writes `idle`, `walk`, `run`, `jump`, `sit`, `punch_left` and others as a clips' file (`*.cxanim`), with a state machine over them.
- **Animation support in a running game**: the figure poses a body each frame (feet that stay planted on uneven ground, hands on holds, limbs within what joints allow), alone or with poses of the game's over it.

| Piece | Where (`Rendering/Procedural`) |
| --- | --- |
| The figure: gait, feet, arms, seats, boards, holds, swimming | `ProceduralFigure.cs`, `.Feet.cs`, `.Poses.cs` |
| What drives it for a frame; what a body keeps between frames | `FigureInput.cs`, `BodyGait.cs` |
| A skeleton made ready for it; its pose back in the skeleton's terms | `FigureRig.cs`, `BodyRig.cs` |
| The clips there are, and making them | `PlaceholderClips.cs` |
| The gait's numbers, with presets in a file | `GaitTuning.cs` |
| Two-bone limbs kept to what a body can do | `CharacterIkRig.cs` |
| Ranges of the joints, checks against them | `JointTable.cs`, `Anatomy.cs` |
| What a body can do without its parts meeting: colliders fitted to its skin, limits measured from them | `BodyColliders.cs`, `BodyLimits.cs` |
| The same body in other proportions | `BodyShape.cs` |
| A weapon in both hands: by hold poses, or by IK learnt from one | `BodyRig.cs` (`HoldPose`), `IkHold.cs` |
| A file of numbers followed while the program runs | `LiveFile.cs` |
| The command | `Tools/Placeholders` (`codex-placeholders`) |

## Placeholder clips with the command

1. Have a `.cxanim` with the skeleton: importing a skinned model writes one, with or without clips (`Docs/AssetImport.md`).
2. Make them:

```
dotnet run --project Tools/Placeholders -c Release -- Content/People/walker.cxanim --out Content/People/walker_placeholder.cxanim --machine --content Content
```

3. Play the machine it wrote (`walker_placeholder.animator.json`) as any other (`Docs/Animation.md`, "Playing a machine on an entity"). It has `Speed` (units of the skeleton a second), `Crouched`, `Airborne` and the trigger `Jump`.
4. When a real clip is drawn, give it the placeholder's name in the set the machine plays. The command never overwrites a clip that is there: run on a set with some real clips, it adds only those it lacks.

| Option | Does |
| --- | --- |
| `--list` | names the clips |
| `--clips walk,run` | makes these only |
| `--out F`, `--replace` | where to; makes the clips that are there by these names anew (after a change of the tuning) |
| `--machine`, `--content P` | a state machine too, unless there is one; the folder it names the set from |
| `--bones`, `--bone LeftHand=grabber` | shows which bone was taken for what; says it for one the names do not tell |
| `--write-tuning F`, `--tuning F[:preset]` | writes the gait's numbers to change; makes clips with them |
| `--rate N`, `--root-motion` | frames a second (30); the clips move the body |

Do not write into a set an import makes: the next import writes it anew without them.

In the editor: `ANIMATION`, choose a set, type a name, `PLACEHOLDERS`. It writes the new set at once; the machine is written with SAVE.

What the clips are: loops that go somewhere are one stride (`stagger`: three) and begin on the same foot, so that walking and running blend in step. They have a `step` event with `left` or `right` as its text where a foot comes down. Their root motion is in them and not used unless asked for: the game moves the body. `jump` rises to its height and hands over to `fall`; the body's height is not in the clips.

## Clips of your own from code

```csharp
var rig = new FigureRig(AnimationSet.Load("Content/People/walker.cxanim").Skeleton);
var wave = new PlaceholderClip("wave", "waves with the right hand")
{
    Loop = true, Length = 1,
    Does = (ref FigureInput p, float t, FigureRig _) => { p.HandAt1 = new(.4f + .1f * MathF.Sin(t * MathF.Tau), 1.9f, -.1f); p.HandHold = new(0, 1); },
};
var set = PlaceholderClips.Make(rig, PlaceholderClips.All.Append(wave), new() { Rate = 30 });
set.Save("Content/People/walker_placeholder.cxanim");
```

`FigureInput` is in the figure's space whatever the skeleton's is: metres, facing -Z, x to the right, the feet at y 0.

## A body posed as the game runs

```csharp
var rig = new FigureRig(skeleton);                       // once for a skeleton
var figure = new ProceduralFigure { Probe = Ground };    // one for any number of bodies; Probe is the game's ray down
BodyGait gait = default;                                 // one for each body

var input = new FigureInput { Feet = position, Yaw = yaw, Grounded = grounded, Life = 1, Punch = -1 };
figure.Observe(ref gait, input, time);
figure.Pose(rig.Rig, ref gait, input, (float)time);
rig.Apply(figure.Bones.AsSpan(0, skeleton.Count), pose); // a Pose, to blend with clips; or draw figure.Bones as they are
```

- `Yaw` and `Pitch` are in degrees. `Punch` below 0 is none. A new `Life` starts the springs afresh: change it when the body is put elsewhere.
- Poses of the game's: derive from `ProceduralFigure` and change `final` in `OnArms`, `OnHeld`, `OnPose` or `OnCarried`, which come between its steps; or change `Bones` after `Pose`.
- `Tuning` is `GaitTuning.Default` unless set. A game with numbers of its own in the same file derives from `GaitTuning`. `LiveFile<GaitTuning>` reads the file again when it is saved.
- `BodyLimits.Measure(BodyColliders.Fit(rig, skin))` measures a body with its clothes, at setup; give the result to `FigureRig`. Without it the outline of an adult is used.
- `JointTable.Current` holds the joints' ranges for every body; `CharacterIkRig.Joints` gives one body others.

`Observe`, `Pose` and `Apply` allocate nothing once warm.

## Limits

- Two arms and two legs, standing. No quadrupeds, tails or wings; bones beside the limbs go with the one they hang under.
- Bones are told by their names (Mixamo, Unity, Unreal, Blender, 3ds Max and the like); others are named by hand. The skeleton stands in its rest pose along the axes, as a T or A pose or with hanging arms.
- The numbers are a grown adult's. Legs far from an adult's length are scaled to one, so a child or a giant moves as a grown body of its size, not as a child.
- The clips are stand-ins: no weight shift of a real start or stop, no turns on the spot, no faces, no weapons, no hits or deaths.
- `freefall` is upright: the game lays the body down.
- It is in `Rendering` for its matrix type and needs no graphics device; a simulation without `Rendering` cannot use it, only the clips it made.
- Not replaceable by a system: a game calls it, or plays its clips through the `Animator`, which is.
