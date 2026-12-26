# Motion, decals, water and particles in the frame

What the stock frame can do beyond its default list, and the shader functions beside it. Everything is off until asked for; a frame without extras has the same
passes as before. Particle files and playing them: [Particles.md](Particles.md).

```csharp
var frame = new FrameContext(gpu, contentEffects, textures);
world.SetService(frame);
StockFrame.Extend(frame, FrameExtras.All, content, cache);            // makes the parts; one the game made itself is kept
var host = new PipelineHost(world, StockFrame.Default(FrameExtras.All));
StockFrame.Apply(host, RenderQuality.High);
StockFrame.Check(host);
```

| Extra | Passes | Part of `FrameContext` | Tier (`RenderQuality`) |
| --- | --- | --- | --- |
| `Motion` | `MotionPass` | `Motion` | `MovingObjects` |
| `Decals` | `DecalGatherSystem`, `DecalPass` | `Decals`, `DecalSurface`, `DecalPools` | `DecalBudget` |
| `Water` | `WaterPass`, `UnderwaterPass` | `Water` | `WaterReflections`, `WaterDetail` |
| `Particles` | `ParticleStepPass`, `ParticlePass` | `Particles`, `ParticleSurface` | `SortedParticles` |

Order in the scene: sky, terrain, opaque, occlusion, decals, water, what is seen through, particles, the view under water. A view without perspective has no
decals and no water, and its particles are not soft.

A game with a frame of its own uses the parts without the passes: `DecalRenderer`, `WaterRenderer`, `ParticleSystem` and `ObjectMotion` take the matrices and targets as
arguments, and an effect that includes `StockLight.inc.slang` gets the frame's light from `FrameContext.BindLight(effect)`.

## Motion of limbs and moving parts

Smoothing over time and motion blur follow a pixel by the number of the piece it belongs to. The stock pass follows entities with meshes. A game follows the
pieces of what it draws itself, between `ObjectsTracked` and `SceneDrawn`:

```csharp
readonly PieceMovers limbs = new();                      // kept by the object, one for each
frame.Motion.Track(limbs, skinning, world);              // once a frame: a number for the whole and one for each bone that moved in it
skinned.Follow(limbs);                                   // SkinnedMeshRenderer draws with CharacterLit.cfx's AnimatedLitMoving
```

- A crowd in one instanced call: `TrackRow` gives numbers in a row, so an instance needs only the first. 0: follow it as a whole.
- A game's skinned shader includes `SkinnedMotion.inc.slang` and writes `BoneNumber(indices, weights)` to `SV_Target2`.
- While `frame.NumbersObjects` is true, opaque passes of the game's write a number there or leave that target out of their blend state.
- Limits: skin between two bones goes with the one that weighs most; 2047 numbers a frame, so track the nearest first; none on a multisampled scene.

## Fades by dots

`DitheredFade` on an entity with a `MeshRef` draws only a share of its pixels (`Shown`, 0 to 1), by a 4x4 pattern. It stays solid: it writes depth, takes
decals, needs no sorting and shades no pixel twice, which `MeshRef.Opacity` does. Take the component off when the fade is over.

```csharp
world.Add(id, new DitheredFade { Shown = .4f });
// a level of detail that takes over from another: together they fill the place
world.Add(near, new DitheredFade { Shown = 1 - t });
world.Add(far, new DitheredFade { Shown = t, Complement = true });
```

- Where the tier smooths over time (`RenderQuality.TemporalSmoothing`), the pattern moves every frame and the frames are blended into a smooth fade. That is
  `RenderQuality.SmoothDither`, on by default; `quality with { SmoothDither = false }` keeps the pattern still. On `Low`, which does not smooth over time, the dots are seen.
- Its cost: nothing in the passes that draw; the temporal pass reads 16 pixels in place of 9 while something fades, and then holds moving things a little less tightly.
- The shadow does not fade: it goes when less than half is shown.
- A game's own shader: include `DitheredFade.inc.slang`, call `DitheredFade(fade, v.clip.xy)`, and give it `DitherShift` from `FrameContext.DitherShift`. What it draws
  outside `MeshRef` it announces with `FrameContext.HasFades = true` before `FrameBeginPass`. Outside the stock frame: `DitherPattern.Shift(frame)` and `TemporalAntialiasing.Fades`.
- Not covered: baked scenery and skinned meshes of the stock materials.

## Decals

A decal is a box that lays its picture on whatever opaque surface is in it. Looks are in `<content>/Decals/*.decals.json`, pictures beside the file:

```json
{ "Hole/Stone": { "Albedo": "stone.png", "Normal": "stone_n.png", "Detail": "stone_d.png", "Depth": 0.02, "Columns": 2, "Rows": 2, "Variants": 3 } }
```

`Albedo` has coverage in alpha; `Normal` is green up, or `Relief` a map packed by `MaterialMaps`; `Detail` has metalness in red and height in alpha, which with `Depth`
(metres) gives parallax: a bullet hole looks deep. Also `Rect`, `Roughness`, `Metalness`, `NormalStrength`, `AngleFade`.

```csharp
world.Add(id, new Decal { Look = "Sign/Stop", HalfSize = new(.4f, .4f, .1f), Tint = Vector3.One, Opacity = 1 });   // a placed one: an entity

var pool = world.SetService(new DecalPool(1024));                                       // thousands of short-lived ones: the pool, oldest out first
var mark = DecalMark.At("Hole/Stone", point, normal, size: .06f, spin, now);
pool.Add(mark);                                                                         // or Stick(mark, world, door): it goes with the door
pool.Sweep(now, world);                                                                 // once a tick: drops the finished and those whose parent is gone
```

- `DecalLife` beside a `Decal` ends it by the `DecalClock`; list `DecalLifeSystem`. `DecalRefusal` keeps layers off a mesh entity.
- `Priority` orders overlaps and says which stay when `DecalBudget` is full.
- A game's own light: a technique over `Decals.inc.slang` in `frame.DecalSurface`.
- Limits: opaque surfaces only, not glass or water; one light result a pixel, laid over the lit scene; a decal without an albedo is not possible.

## Water

```csharp
world.Add(id, new WaterSurface { SwellHeight = 1.2f, SwellLength = 40, Spread = .6f, Choppiness = .5f, Wind = 8, Seed = 1 });   // endless, at the entity's height
world.Add(id, WaterLook.Sea);                                                                                     // optional: colours, foam, refraction
world.SetService(new WaterField());                       // the simulation's: WaterSystem fills it, the game sets Seconds
```

- `Size` other than 0 bounds it to a rectangle turned with the entity: a pool, a harbour basin.
- `WaterField.TryHeight(x, z, ...)`, `Depth(point)` and `Above(entity, x, z)` give the surface the picture shows. `Above` is the height over the still level,
  as a buoyancy volume wants it. The picture is drawn at `frame.Seconds`: keep that the time of `WaterField.Seconds` (between two ticks, the time in between).
- Two scales: the swell (eight waves, `WaterSwell.cs` and `WaterSwell.inc.slang`, change both) moves the mesh and what floats; the wind's waves (`WaterWaves`) only lean the light.
- It mirrors the scene on screen, then `Water.Surroundings` (a `LocalReflections` cube) if given, then the sky: `Water.Sky.Scattered` if set, else the frame's
  `Sky` picture, else `Backdrop`. `Water.Rain` puts rings on it. It takes the sun's shadows, the local lights' highlights, foam on crests and along shores.
- It is written into the scene's depth and `Occlusion.Surfaces`, so what comes later takes it as a surface.
- Limits: level surfaces, no rivers that slope; no wakes (a game lays foam decals or particles, or draws its own); shore foam and depth know only what is seen through
  the water; several surfaces that overlap in the picture do not show through each other; the eye is under one surface at a time; what is seen
  through glass that stands in the water is tinted by the depth behind the glass; its waves give the motion of the camera only.

## Large worlds: a render origin

Floats are 1 mm apart from 8 km and 2 mm from 16 km, and matrices of such numbers round worse: things shake. A game with a large world can draw round a point near the eye.
Default zero: nothing changes.

1. Pick a whole-metre origin on a coarse grid, with hysteresis. Keep World matrices, vertices, lights, particles and culling in the world.
2. Set the effect's `RenderOrigin` (`SurfaceInterface.inc.slang`; the stock vertex stages use it, a game's own call `FromOrigin`).
3. Set `RenderOrigin` before the frame on what you use: `DirectionalShadowMap`, `LocalShadowAtlas`, `LocalReflections`, `ClusteredLights`, `SkinnedMeshRenderer`, `ParticleSystem`,
   `VolumetricClouds`, `WaterWaves`, `ObjectMotion`, `TemporalAntialiasing`, `BouncedLight`, `PostProcessing`. The last four take their last frame's view along.
4. Give them views and eyes counted from the origin, and draw shadow and reflection passes with `DrawViewProjection`.

`SkinnedMeshRenderer.Wear` materials and the engine's own scene renderer know no origin but zero.

## Shader functions for a game's own effects

| Function | File | Does |
| --- | --- | --- |
| `SunThroughCloudsInAir` | `VolumetricClouds.inc.slang` | cloud shadow for `ILitAir.LightAt`, one read a step |
| `CloudsMirrored` | `VolumetricClouds.inc.slang` | the clouds in a reflected ray, or in the sky of the reflection cube |
| `BouncedOrAround` | `BouncedLight.inc.slang`, after `LocalReflections.inc.slang` | bounced light, from the reflection cube where the last frame did not show the place |
| `RainDropsBlown` | `RainSurface.inc.slang` | drops pushed over a windscreen or a window by the wind of driving; the game adds up the metres |
| `WiperSince`, `RainWiped` | `RainSurface.inc.slang` | a wiper's cleared fan, and the drops coming back |
| `FromEye`, `FacingAt` | `ViewRays.inc.slang` (`ViewRays.Bind`) | place and normal of a pixel from the depth |
| `StockShade`, `StockSky` | `StockLight.inc.slang` | the stock light for a surface of any kind |

`BouncedAt`, `SunThroughClouds`, `RainDrops` and the others keep their results.

## Not built

- Real displacement of the ground by feet and wheels (mud, snow): it needs a mesh or height field that keeps the tracks, which is the terrain's affair.
- Lamps' own pools of light, vehicles and people in the reflection cube: `LocalReflections` leaves what is drawn into it to the game.
- Reflections of rooms: they need a cube for each room and a choice between them, not one round the eye.
- Light through grass, highlights of window panes, a dry strip under awnings: in the games' own ground and window shaders.

Ideas for later: an entity component that streams a particle effect, river surfaces along a curve, wakes kept in a height map, decals on glass.
