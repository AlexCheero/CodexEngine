# Input, physics and audio

| Piece | Where |
| --- | --- |
| Bodies as components | `Runtime/Physics/Bodies.cs` |
| Joints: classes, components | `Runtime/Physics/Joints.cs`, `JointComponents.cs` |
| Vehicles: class, components | `Runtime/Physics/Vehicles.cs`, `VehicleComponents.cs` |
| Soft bodies, cloth, wind | `Runtime/Physics/SoftBodies.cs`, `ClothComponents.cs` |
| Water that things float in | `Runtime/Physics/Buoyancy.cs` |
| Actions, bindings, rebinding, recordings (no device) | `Runtime/Input/` |
| Mixer, rooms, streamed music, banks and budgets | `Audio/` (built into `Framework`) |
| Sound components, distances (no device) | `Runtime/Audio/SoundComponents.cs` |
| The keyboard, mouse and gamepads; the system that plays sound components | `Devices/` |

All of it is opt-in. A game's client references `Devices/CodexEngine.Devices.csproj`; its simulation needs `Runtime` only.
Components are in the namespaces `CodexEngine.Dynamics` and `CodexEngine.Sound`, input in `CodexEngine.InputActions`.
**None of this has been run yet**: it compiles, and its tests (`JointTests`, `VehicleTests`, `SoftBodyTests`, `BuoyancyTests`,
`InputActionTests`, `AudioBusTests`) are written.

## Physics

The systems, in the order a fixed-tick pipeline lists them (leave out what is not used):

1. `PhysicsBodySystem` makes the bodies of `PhysicsBody` components and moves the kinematic ones with their entities
2. `JointSystem`, `DriveSystem`, `ClothSystem`, `BuoyancySystem`
3. `PhysicsStepSystem`
4. `BodyPlaceSystem` puts entities where their bodies are; `DriveReadSystem` moves the wheels
5. `TransformSystem`

They need the service `CollisionWorld`; `Wind`, `SoftMeshes` and `WaterHeights` are services too, set before the systems are
made and only if used. A game that makes its bodies itself adds `BodyRef { Body = body, Borrowed = true }` to its entity, and
joints, vehicles and water work on it.

### Joints

`FixedJoint`, `BallJoint`, `HingeJoint`, `SliderJoint`, `DistanceJoint`, `ConeJoint`, `SixAxisJoint`. One to an entity. Its first
body is the nearest at or above its entity, so a body with several joints has a child entity for each. The second body:

| `Ends` | the other body |
| --- | --- |
| `Other` | an entity, set in code; not kept in files |
| `OtherPath` | a path of names from the joint's entity: `Hatch` a child, `../Frame` a sibling, `/Hull/Turret` from the top of the tree |
| neither | the next body up the tree, or the world |
| `ToWorld` | the world |

```json
"HingeJoint": {
  "Ends": { "OtherPath": "../Frame", "Anchor": [-0.5, 0, 0], "BreakTorque": 4000 },
  "Axis": [0, 1, 0], "Min": -110, "Max": 0, "Friction": 2,
  "Motor": { "Drive": "Position", "Target": 0, "MaxForce": 40, "Frequency": 1, "Damping": 1 }
}
```

- Angles are degrees, places and angles count from where the bodies stand when the joint is made.
- Limits, friction, springs, motors and breaking follow the component as it changes. Other ends or axes need the joint made
  again: remove `JointHandle`.
- A hinge motor's `Frequency` is the pace of the bodies as they hang on the hinge, with their masses when the motor was last set or changed.
- Bodies wake when their joint goes.
- A joint that waits for a body is made when the body comes. It goes with its component, its entity or either body.
- Breaking puts `JointBroken` (force, torque) on the entity; removing that mends it. Forces are those of one solver step, without the motor's.
- Unless `Collide` is set the two bodies stop colliding. Bodies in a `BodyCollisionGroup` of the game's own keep that group's rules.

In code: `world.CreateHingeJoint(a, b, point, axis, -110, 0)` and its siblings return a `PhysicsConstraint`; `default` for a body
is the world. `SetMotor`, `SetLimits`, `SetFriction`, `SetBreaking`, `Position`, `Separate` are on it or on the world.

A six-axis joint's turns and a hinge can be driven as muscles are: `DriveTurns(new TurnDrive { Stiffness, Damping, Most, Back })` takes springs in N·m per
radian and a greatest torque for each axis **and each direction**, `DriveTo` the target; the torques may change every step. `JointAxis.MaxForceBack` is
the same for one axis of `SetAxes`. The x axis is the twist; an axis lies on the second body.

### Measuring

- `PhysicsConstraint.ReadLoad()`: what the joint held (`Hold`), what its limits (`Limit`) and motors (`Motor`) gave in the last step, as impulses on the second body.
- `CollisionWorld.ReadContactForces(list)`: every contact of the last step, new or old, with its push, its friction, its depth and the point. Bodies asleep tell nothing.
  It reads the solver's own record of its state, which costs a copy of all contacts: for tools, tests and measuring. Its layout is Jolt's; the test
  `ContactsTellTheirForces` weighs a stack with it, so a Jolt that writes it differently shows there.
- `RigidBody.Penetration(other, out point, out normal, reach)`: how deep two bodies overlap, or the gap within reach.
- Divide impulses by the seconds of one solver step: `Step(dt, 4)` solves four of `dt / 4`, and what is read is the last.

### Precision

- `world.Tuning = SolverTuning.Default with { VelocitySteps = 30, PositionSteps = 8, PenetrationSlop = .002f }`: passes, slop, Baumgarte factor, speculative distance, sleep.
  `PhysicsConstraint.SetSolverSteps` asks for more passes for one heap of bodies only.
- `RigidBody.SetSpeedLimits(linear, angular)` for what turns faster than 47.1 rad/s; `SetMass(mass, inertia)` for a body that is not as its shape says; `Collider.SetFriction` for the static world.
- `CollisionLimits.SolverThreads = CollisionWorld.OnCallingThread`: no threads of its own, for many small worlds side by side. `CollisionWorld.KeepSolverLoaded()` keeps the library
  between worlds.
- `SaveState(state)` and `RestoreState(state)` go back to an earlier moment and on from there bit for bit, for as long as no body or joint is made or removed.
- Not there: contacts that give as a spring does (Jolt's are rigid), and joint limits of a turn that do.

### Vehicles

`Drivetrain` on the entity with the body, `RoadWheel` on child entities where the wheels are. Kinds: `Wheeled`, `Motorcycle`,
`Tracked`. Whoever drives writes `DriverInput`; `VehicleMotion` (speed, rpm, gear) and `WheelMotion` (contact, slip, spin) are read
for sound, marks and dust.

```csharp
world.Get<DriverInput>(car) = new() { Throttle = 1, Steer = -.3f };
```

- Wheels of the same `Axle` number are a pair: a differential, an anti-roll bar. `Drive` is the axle's share of the torque.
- `Gears` are ratios until the first 0. `ManualGears` takes the gear from the input.
- A tracked vehicle needs wheels on both sides; steering slows the inner track, and turns it on the spot without throttle.
- Numbers are read when the vehicle is made: remove `VehicleHandle` to use changed ones.
- The same input gives the same drive on the same machine and build; across processors nothing is promised.

### Cloth

`Cloth` is a sheet with some vertices pinned to its entity, or a mesh registered with `SoftMeshes`. `SoftMesh` + `CollisionWorld.CreateSoftBody`
are the same in code, for any mesh (seams are joined by position; `Pressure` blows a closed one up).
`ClothRef.Body.CopyVertices(positions, normals)` writes the vertices in the world into the caller's memory without allocating;
`Indices` are the triangles. **The engine does not draw cloth yet**: the client uploads them to a dynamic vertex buffer.
Cloth meets rigid bodies and the scene, not itself or other cloth. `Wind` gives the same wind for the same time and place.

### Water

`WaterVolume` (a box; its top is the surface) and `Floating` on what floats. With `Buoyancy` 0 a body floats by its mass and
volume, so 250 kg in a cubic metre lie a quarter deep. `Submersion` tells how deep, for splashes and swimming.
Waves: register a height function and name it in `Surface`; it must give the same for the same tick, so take its time from the
simulation, and use the same function for the swell that is drawn (`WaterWaves` only leans the light).

```csharp
heights.Set("sea", (x, z) => .4f * MathF.Sin(x * .3f + simulationTime));
```

Every floating body looks at every volume: a few large volumes, not hundreds. `RigidBody.Float` is the same for one body and a plane.

## Input

An action file says what a player does and what does it:

```json
{
  "maps": {
    "Play": { "actions": {
      "Jump": ["Space", "PadA"],
      "Save": ["LeftControl+S"],
      "Crouch": { "steady": true, "bindings": ["C", "PadB"] },
      "Use": [{ "control": "E", "gesture": "Hold", "time": 0.5 }],
      "Move": { "kind": "Stick", "bindings": [
        { "up": "W", "down": "S", "left": "A", "right": "D" },
        { "control": "PadLeftStick", "deadZone": 0.2, "maxZone": 0.95, "curve": 1.5 } ] },
      "Look": { "kind": "Stick", "bindings": [
        { "control": "MouseMove", "scale": 0.1 },
        { "control": "PadRightStick", "scale": 180, "deadZone": 0.15, "rate": true } ] },
      "Throttle": { "kind": "Axis", "bindings": [{ "plus": "W", "minus": "S" }, "PadRightTrigger"] }
    } },
    "Menu": { "on": false, "covers": true, "order": 10, "actions": { "Back": ["Escape", "PadB"] } }
  }
}
```

- Kinds: `Button` (the default), `Axis`, `Stick`. Gestures: `Press`, `Hold`, `Tap`, `DoubleTap`. Controls: the enum `InputControl`.
- `invert`, `invertY`, `scaleY` too. `rate`: a speed, times the frame's seconds. `steady`: must be held, so a wheel's click cannot be bound to it.
- `A+B`: A held, then B; up to two held. While it is held, what is on B alone does nothing.
- A map is switched on and off; one that `covers` silences those with a lower `order`. A button held as its map comes on waits for its next press.
- A name that is wrong is an error that says where.

```csharp
var actions = InputActionSet.Load("Content/Input/actions.json");
actions.LoadChanges(userFile);                       // the player's own bindings, if there are any
var player = new InputPlayer(actions);               // Pad = 0..7, -1 any, -2 none; KeyboardAndMouse
int jump = actions.Id("Play/Jump"), move = actions.Id("Play/Move");
// every frame
devices.Read(frame);                                 // DeviceInput; or track.Play(frame), or frame.Set in a test
player.Update(frame, seconds);
if (player.Pressed(jump)) ...                        // in a fixed tick: player.Take(jump), so that no press is lost or counted twice
var way = player.Stick(move);
```

- Keys go by their place on a US keyboard, so WASD is under the same fingers on every layout. `DeviceInput.Names()` gives what
  is printed there, and the signs of the player's gamepad.
- `SaveChanges` writes only what differs from the defaults: `{ "Play/Jump": { "0": "J" } }`. `LoadChanges` returns what it had to leave out.
- Rebinding: `new InputRebind(actions, action, slot, part)`, `Update(frame)` until `IsOver`. It cancels with Escape, refuses what does not fit, and on a
  control that is taken asks, swaps, takes it over or shares it (`WhenUsed`, `Conflicts`, `Resolve`). `InputActionSet.ResetAll` goes back to the defaults.
- More players: one `InputPlayer` each with its `Pad`; `frame.PadThatPressed(PadStart)` is who wants to join. The device side reads four gamepads. Players with different bindings have a set each.
- `InputTrack` is a script or a recording, saved in a file.
- Holding the pointer (`Mouse.IsRelativeMouseModeEXT`) empties its motion at each read: a game that also reads the mouse hands its state to `Read(frame, mouse)`.

### Touch

`Devices/TouchControls` makes sticks, drag zones and buttons of a touch screen. Several fingers work at once, and each belongs to what it came down on until
it is lifted. Places and sizes are shares of the screen's height from a corner or edge, so they suit every shape of screen.

```csharp
int walk = touch.AddStick(0, 0, .45f, 1), look = touch.AddDrag(.45f, 0, 1, 1);
int fire = touch.AddButton(new(1, 1), new(-.2f, -.25f), .09f, drags: look);   // the finger that fires aims as well
touch.Update(width, height);                                                   // once a frame
Vector2 move = touch.Stick(walk), turn = touch.Drag(look); bool firing = touch.Held(fire);
```

It draws nothing: a game's picture of it reads `Parts`. `Switch` turns a part off, `MouseIsFinger` lets the mouse stand for a finger on a desktop, `Used` says
whether a finger has been on the screen. Its values go beside those of the input actions; it is no binding of theirs.

## Audio

### Mixer

```json
{
  "buses": { "Master": { "buses": {
    "Music": { "volume": 0.8, "reverb": false },
    "World": { "buses": { "Guns": {}, "Steps": { "volume": 0.6 } } },
    "Voices": {}, "Menu": { "reverb": false }
  } } },
  "ducks": [{ "bus": "Music", "by": "Voices", "to": 0.3, "threshold": 0.02, "attack": 0.15, "hold": 0.3, "release": 0.8 }],
  "snapshots": { "Paused": { "World": { "volume": 0.2, "lowPass": 800 }, "Music": 0.5 } }
}
```

`AudioMixer.Load`, then `Update(dt)` every frame (`SoundSystem` does it). `UserVolume` and `UserMute` are the player's sliders (`SaveUser`,
`LoadUser`); `Mute`, `Solo`, `LowPass`, `Paused` are the game's. `FadeTo("Paused", .5f)`, `FadeTo(null, .5f)`. What plays on a bus:

- `SoundBudget`: a `SoundCategory` with `Bus` set. Its running voices follow the bus. `Start`, `Move` and `Stop` carry one voice along.
- `LoopBudget`: the caller multiplies by `bus.Gain`; `Pause` and `Shape` take the bus's pause and low-pass.
- `MusicPlayer(bus)`.

`AudioOutput.Paused` holds the whole device, every sound where it is.

The sound follows the system's default output while the game runs: headphones connected or taken off, or another output chosen in the settings
(`Framework/Audio/AudioFollower.cs`). What plays goes on there. A game has nothing to do for it. A PC that has no output at all when the first sound is
made stays silent until the game is started again.

### Sound components

Make a `SoundLibrary(folder, mixer)` a service and list `SoundSystem` after the transforms in the frame's pipeline. `SoundSource`
(clip, bus, volume, near, far, loop, Doppler), `SoundListener` on the camera, `ReverbZone` (box or ball, preset, blend). `SoundOnce` on a
new entity plays once where it says. Clips are WAV. Set `SoundSource.Playing` to start and stop.

Sounds are placed by pan and distance, not by HRTF. The low-pass and the rooms need OpenAL's EFX; without it they do nothing.

### Music

`MusicPlayer.Play(path, fade)`, `Play(new MusicPlaylist(files, seed), crossfade)`, `Update(dt)` after the mixer. A crossfade of 0 plays a list
without gaps. `MusicStream` is one stream, for layers that sound together: `Volume`, `Pan`, `Playing`, `Seek`, `Position`, `Next`.
Ogg Vorbis (NVorbis, MIT) and WAV, mono or stereo, any rate; files of different rates follow each other with a short gap. A loop is the
WAV's `smpl` chunk or the Ogg's `LOOPSTART` with `LOOPLENGTH` or `LOOPEND`, in samples.

## Left out

- Drawing cloth: it belongs to the renderer; `CopyVertices` is what it reads.
- Joints between a soft and a rigid body: pins follow an entity instead.
- Several listeners (split screen) and a reverb of its own for each source: one listener, one room.
- Occlusion of sounds by walls: a game may lower `Volume` by a ray of its own.
- More than four gamepads: `PlayerIndex` ends there; `InputFrame` has room for eight.
