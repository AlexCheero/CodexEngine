# Animation

Skeletons, clips, state machines, IK, retargeting and limp bodies, for a simulation or a picture. All of it is in `Runtime/Animation`: plain data and code without a GPU. `Rendering/SkinnedPose.cs` turns a pose into what the skinned renderer draws.

| Piece | Where (`Runtime/Animation`) |
| --- | --- |
| A bone's turn, place and size; the body's own motion | `BoneTransform.cs` |
| Skeleton, pose, masks, pose arithmetic | `Skeleton.cs`, `Pose.cs` |
| Clips: packed samples, events, root motion; making one | `AnimationClip.cs` |
| The file of a skeleton and its clips; what a hand says about the clips | `AnimationFile.cs`, `ClipNotes.cs` |
| State machines and blend trees: the file, its compiled form, running it | `AnimatorFile.cs`, `AnimatorProgram.cs`, `AnimatorRun.cs`, `BlendWeights.cs` |
| Playing them on entities | `AnimatorComponents.cs`, `AnimatorSystem.cs`, `AnimatorLibrary.cs` |
| Two-bone, aim and chain IK, feet on the ground, swing and twist limits | `Ik.cs` |
| How far a joint goes: a hinge, or a plume of its own shape round a centre | `JointRange.cs` |
| One skeleton's pose or clip on another | `Retarget.cs` |
| Limp bodies: from a profile, or part by part | `Ragdoll.cs`, `RagdollProfile.cs`, `JointedParts.cs` |
| Clips baked to rows of an animation atlas | `KeyedPoses.cs` |
| Clips of a few bones layered by weight; followers | `LayeredPose.cs` |
| Skinning matrices, palettes, a body's bones of the frame before | `Rendering/SkinnedPose.cs` |
| A person posed by rules, and stand-in clips made with it | `Rendering/Procedural` (`Docs/ProceduralAnimation.md`) |
| The editor's mode | `Editor/AnimationView.cs`, `AnimationMachine.cs`, `AnimationDocument.cs` (`Docs/Editor.md`, "The animation") |

Matrices are for row vectors: a bone's model matrix is `local * parent`. Turns compose the other way: `world = parent * local`.

## Playing a machine on an entity

1. Get a `.cxanim`: import a model with clips, make one with `AnimationClipBuilder` and `AnimationSet.Save`, or, while there are no clips, make stand-ins (`Docs/ProceduralAnimation.md`).
2. Make a machine over it in the editor (`ANIMATION`, `NEW MACHINE`), or write the file by hand.
3. Give the world its services and the pipeline the system:

```csharp
var library = new AnimatorLibrary(contentFolder);
world.SetService(library);
world.SetService(new AnimatedPoses());
world.SetService(new AnimationClock());
// AnimatorSystem goes after what sets the parameters. What reads poses, events or root motion: Order().Needs<PosesCurrent>()
```

4. Put `Animator` on the entity, and `AnimatorEvents`, `RootMotion` or `AnimatorIk` where they are wanted:

```csharp
ref var a = ref world.Add<Animator>(id);
a.Controller = "People/walker";                    // or the file, People/walker.animator.json, as the inspector writes it
int program = library.Find("People/walker");       // reads the files: do it while loading
int speed = library[program].FindParameter("Speed"), jump = library[program].FindParameter("Jump");
```

5. Each tick set `clock.Delta`, the parameters (`a[speed] = 1.4f; a.Fire(jump);`), and run the pipeline. Then `poses.Of(entity)` has the pose: `Model`, and `Previous` of the tick before.
6. Draw it. `SkinnedBody.Take(pose, world, part)` keeps this frame's bones and the last frame's; pass its `Bones` to `SkinnedMeshRenderer.Draw`. Call `Reset` when the body is put elsewhere or was out of sight.

`Posed = false` runs the states, events and root motion without making a pose: a server, or a body no one sees.

Without entities: `AnimatorRun.Start`, `Advance` and `Evaluate` on state the caller holds.

## The machine's file

`*.animator.json`. What has its default is left out; a name the reader does not know is an error.

```json
{
  "Set": "People/walker",
  "Parameters": [ { "Name": "Speed" }, { "Name": "Jump", "Kind": "Trigger" }, { "Name": "Armed" } ],
  "Masks": [ { "Name": "Arms", "Branches": [ { "Bone": "Spine2" }, { "Bone": "Head", "Weight": 0 } ] } ],
  "Layers": [
    {
      "Name": "Body",
      "States": [
        { "Name": "Move", "Motion": { "Kind": "Blend1D", "X": "Speed", "Children": [
          { "At": [0, 0], "Motion": { "Clip": "idle" } },
          { "At": [1.5, 0], "Motion": { "Clip": "walk" } },
          { "At": [5, 0], "Motion": { "Clip": "run" } } ] } },
        { "Name": "Jump", "Motion": { "Clip": "jump" }, "At": [260, 0] }
      ],
      "Transitions": [
        { "From": "*", "To": "Jump", "Duration": 0.1, "When": [ { "Parameter": "Jump" } ] },
        { "From": "Jump", "To": "Move", "ExitTime": 0.9 }
      ]
    },
    { "Name": "Gun", "Mask": "Arms", "WeightParameter": "Armed", "States": [ { "Name": "Hold", "Motion": { "Clip": "hold" } } ] }
  ],
  "Limbs": [ { "Name": "LeftArm", "Upper": "LeftArm", "Lower": "LeftForeArm", "End": "LeftHand" } ],
  "Look": { "Bones": [ { "Bone": "Neck", "Share": 0.4 }, { "Bone": "Head" } ], "Limit": 70 }
}
```

- `Kind` of a parameter: `Float` (default), `Int`, `Bool`, `Trigger`. A trigger stays set until a transition uses it.
- `Kind` of a motion: `Clip`, `Blend1D` (between two neighbours), `Blend2D` (by place), `Directional2D` (by direction and length, about a standing still in the middle), `Direct` (each child by its own `Parameter`). Children play in step: each is stretched to their common length.
- A `Clip` with no name plays nothing: the layer lets what is under it show.
- `Is` of a condition: `True` (default), `False`, `Greater`, `Less`, `Equal`, `NotEqual`. All of `When` must hold. A transition without conditions needs an `ExitTime`.
- `ExitTime` is a share of the state: a looping one passes it on every round.
- `Interrupt`: whose transitions may cut this one short (`None`, `Source`, `Destination`, `Either`). What showed then is kept and blended from.
- `Blend` of a layer: `Override` or `Additive`; the clips of an additive layer must be additive (`AnimationClipBuilder.MakeAdditive`).
- `At` of a state is where the editor draws it.

At most 32 parameters, 4 layers, 4 limbs and 32 clips a state.

## The clips' file

`*.cxanim`, little-endian. `AnimationSet.Load` reads it, then the notes beside it.

| Part | Holds |
| --- | --- |
| Head | `uint` "CXAN", `ushort` version (1), `ushort` 0. All after it is one deflate stream |
| Skeleton | `int` bones; for each its name and `int` parent (parents first, -1: a root); then for each its rest transform, 10 floats: turn xyzw, place, size |
| Clips | `int` count, then each clip: |
| Clip | name; flags byte (1 loop, 2 additive, 4 has a root track, 8 root motion used); `float` frames a second; `int` frames; `int` words a frame |
| Channels | turns, places, sizes, each `int` count, then for each: `ushort` bone, `int` place in the frame's words (-1: it does not change), its base (4 floats for a turn, else 3), and for a changing place or size the span (3 floats) |
| Samples | frames x words `ushort`. A turn is 3 words, its largest part left out and the others 15 bits each; a place or size is base + word x span |
| Root track | where the clip has one: a turn and a place (7 floats) for each frame |
| Events | `int` count; for each name, `float` seconds, `float` value, text |

A looping clip's last frame is its first again.

`<name>.clips.json` beside it is what a person says about the clips, written by the editor:

```json
{ "Clips": [ { "Name": "walk", "Loop": true, "Events": [ { "Name": "step", "Time": 0.31, "Value": 1, "Text": "left" } ] } ] }
```

`Loop`, `UseRootMotion` and `Events` each take the place of the set's own when they are there; an empty `Events` takes all of them away. Making the `.cxanim` anew does not touch this file. A note for a clip that is no longer there is passed over; the editor names it.

## Limp bodies

`*.ragdoll.json` names the parts: `RagdollProfile.Guess(skeleton, bones, mass)` makes a first one to set right by hand.

```csharp
var limp = new Ragdoll(physics, RagdollProfile.Load(path), skeleton, layer);
limp.Start(pose.Model, bodyWorld, velocity);          // each part gets the speed its bone had, with the pose before given
limp.Hit(limp.Nearest(point), impulse, point);
limp.Update(dt);                                      // after the physics step; stops the bodies once they lie still
limp.BlendInto(bodyWorld, model, weight, mask);       // or ToModel for all of it
limp.Drive(pose.Model, strength);                     // the joints pull toward a pose: a hit that is shaken off
```

`Lying` says how the body came to rest, to choose the clip that gets up; `PoseHandover` blends from the limp pose into it. A game with rules of its own for the parts uses `JointedParts`: bodies, joints, which parts touch, reading back.

## IK and retargeting

- `TwoBoneIk.Solve` moves an arm or leg on a model-space pose, `Bend` and `Place` are its geometry alone, `SharedReach` moves a body so that both hands get to their holds. `AimIk` turns a chain of bones to a point, `ChainIk` reaches with any number (FABRIK).
- `FootPlacement` takes the ground under each foot from the game (a ray), eases the hips down and lays the feet on it.
- `new PoseRetarget(source, target, BoneMap.ByName(source, target, renamed))` carries poses (`Apply`) and clips (`Convert`) between bodies of other sizes and rest poses. `PoseCopy` is for two skeletons of one make: matrices as they are.

## Limits

- A layer takes one transition a tick.
- Events come from the clip of a state that shows most, not from each of a blend. Eight are kept a tick for an entity (`Missed` counts the others). A clip played backwards gives none.
- Root motion comes from the first layer.
- IK changes `AnimatedPose.Model` only; `Local` stays what the clips gave.
- A parameter set to 0 before an entity's first tick counts as not set: it gets the file's `Value`.
- Additive clips cannot be retargeted.
- A `Ragdoll` is an object the game holds and calls on the thread that owns the physics; there is no component for it.
- `Ragdoll` profiles hold a joint in a cone; the freer plume of a `JointRange` is for a game that joins the parts itself.
- A part of a skinned mesh follows at most 64 bones. Blend shapes are not there.

## What came out of the games, and what stayed

| Mechanism | Now | Why |
| --- | --- | --- |
| Joint ranges (hinge or plume, comfort, twist) | moved: `JointRange` | The same formulas in the same order. Its game says which joints lie on a sphere or fold, in place of asking by name |
| Two-bone bend | moved: `TwoBoneIk.Bend` | The same expressions |
| Ragdoll bodies, joint group, joints, reading back | moved: `JointedParts` | Made and joined in the same order with the same values: a pile of bodies does not forgive a last bit |
| Copying a pose onto a skeleton of the same make | moved: `BoneMap.ByPlace`, `PoseCopy` | Matched bones bit for bit; the bones without a match equal up to rounding (drawing only) |
| Walk phase following the simulation's | moved: `PhaseLock` | The same expressions; the rate is the game's |
| Blending two bone matrices | moved: `SkinnedPose.Blend`, `BlendPlace` | Four copies of two forms |
| Baked clips: keys, clock, atlas frames | moved: `KeyedPoses`, `SkinnedPose.AtlasFrame` | The same expressions; the game keeps its file and its place in the atlas |
| Motion clips layered by weight, eased turns | moved: `LayeredPose`, `SparseClip`, `TurnEase` | The same expressions; part visibility and tread scrolling stay |
| Pose blend of an aim over a move | moved: `BoneTransform.Blend` | The same expressions |
| A person posed by rules: gait, planted feet, limbs, joints' ranges, body limits, seats, holds | moved: `Rendering/Procedural` (`Docs/ProceduralAnimation.md`) | The same expressions in the same order: every pose is the same to the bit. In the framework's matrices, as the game had it |
| Moving a body so that both arms reach | copied; the procedural figure keeps its own | Its normalising differs from System.Numerics in the last bit, and the result feeds poses that are checked by number |
| Ragdoll parts, muscles, balance, getting up | stayed | Tuned to eleven parts and to that game's falls |
| Strikes, dives, flinches, authored moves and loops | stayed | Content: a figure derived from the engine's adds them |
| Machine and building wrecks: hull parts, steering, ground patches | stayed | Convex hulls cut from the model and rules for how that kind of thing falls; its bodies are not joined as a person's are |
