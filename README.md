# CodexEngine

CodexEngine is the reusable C# runtime and native authoring layer shared by eight games (`Docs/FullEngine.md` lists them). A game checks out this repository as its `Engine` submodule. Open `CodexEngine.sln` to work on runtime code independently, or open the consuming game's Godot C# solution to debug engine and game code together.

| Directory | Responsibility |
| --- | --- |
| `CodexECS` | Entity storage, filters, systems and the pipeline, plus jobs, command buffers and pipeline assets |
| `CodexNetworking` | Transport, serialization, snapshots and ECS synchronization |
| `Runtime` | Pure entity presets, prefabs (trees of entities in JSON files), math, Jolt simulation primitives, terrain heights and layers, and the shared scene and mesh formats |
| `Framework` | The XNA-shaped framework (forked from FNA) over Vulkan, SDL3 and OpenAL: see `Docs/Vulkan-port.md` |
| `Rendering` | Static and skinned mesh rendering, Forward+ clustered lights, the state a frame's systems share (`Frame/`), GPU assets, Slang shader sources |
| `Export` | Packs a game for players on Windows: `codex-export`, or EXPORT in the editor (`Docs/Export.md`) |
| `EditorApi` | What a game's own editor extensions are written against (`Docs/Editor.md`, "Extensions") |
| `Samples`, `Templates` | A small complete game, and what `Tools/NewGame` makes a new one from (`Docs/GettingStarted.md`) |
| `Import` | Importers that turn glTF, OBJ, FBX and `.blend` files (the last two through Blender), textures and sounds into the engine's own formats (`Docs/AssetImport.md`) |
| `Devices` | The keyboard, mouse and gamepads that feed `Runtime`'s input actions, and the system that plays sound components (`Docs/InputPhysicsAudio.md`) |
| `Editor` | `CodexEditor.exe`, the native prefab editor: entity trees and every component of a game, an editor of particle effects (`Docs/Particles.md`) and an editor of its ECS pipelines, with no game code in it (`Docs/Editor.md`) |
| `Godot` | Editor-authored presets and components, content baking and integration with the consuming Godot project |
| `ThirdParty` | Gum sources, plus BRUTAL notices and attribution |
| `Ui` | Screens authored in the Gum tool, drawn by Gum's FNA runtime on `CodexEngine.Framework`: host, screen lookups, a standalone preview |
| `Tools` | Installation and configuration of the pinned Godot .NET and .NET SDK toolchain, and of the pinned Gum tool |

## What the engine gives a game

Every part is opt-in: a system listed in a pipeline asset, or a service the game sets on its world. `Docs/FullEngine.md` says what state each part is in and what was left out.

- **Saves and developer tools.** Versioned save files with migrations, seeded random numbers, clocks, a console, debug drawing (`Docs/Saves.md`, `Docs/DeveloperTools.md`; what came from which game: `Docs/GamesToEngine.md`).
- **Animation.** Clips with events and root motion, layered state machines and blend spaces in `*.animator.json`, IK, retargeting and active ragdolls, edited in the editor's animation mode (`Docs/Animation.md`).
- **Materials.** A surface's look is a `.material.json`: metalness and roughness with all the usual maps, skin, hair, glass and foliage, clearcoat, parallax and finer detail. A material can be made from a parent, or name an effect of its own with values. `frame.Materials = new MaterialLibrary(frame, content)` makes the stock frame draw with them, `MaterialOverride` and `MaterialTweak` change them for an entity, and the editor (I) edits them live (`Docs/Materials.md`).
- **New games, export, packages.** `Tools/NewGame.ps1 -Name Kite` makes a game that runs, with the engine as its submodule (`Docs/GettingStarted.md`); `Samples/Pond` is a small complete one. `codex-export` packs any project for players on Windows (`Docs/Export.md`). A game can add panels, inspectors, gizmos and commands to the editor. The version rule, NuGet packages and API docs are in `Docs/Packages.md`, the changes in `CHANGELOG.md`.
- **Cells of a game's own.** A game whose cells need its rules while they load fills `WorldStreamer` with its own `ICellSource<T>` and takes the rest from the engine: `CellChanges`, `CellStorage`, `CellGround`, `CellGroundView` and `CellBounds` (`Docs/Streaming-and-flowfields.md`).
- **Importing assets.** Name source folders under `Sources` in `codex.project.json`, then use the editor's asset view or `dotnet run --project Tools/AssetImport -c Release -- --project <game>` (`Docs/AssetImport.md`).
- **Input, physics and audio.** Input maps, joints, vehicles, soft bodies, buoyancy, a mixer with reverb zones and streamed music. The game references `Devices` for input (`Docs/InputPhysicsAudio.md`).
- **Motion, decals, water and particles.** `StockFrame.Default(FrameExtras.Water | FrameExtras.Decals)` adds the passes; without extras the frame stays as it was (`Docs/Rendering.md`, `Docs/Particles.md`).
- **Game services.** Timelines for cutscenes with an editor, behaviour trees as data, films (MPEG-1, decoded in managed code), text in right-to-left, Arabic and East Asian scripts, subtitles and accessibility settings, and editing of Gum screens in the editor (`Docs/GameServices.md`).
- **Playing from the editor.** The editor starts the game as its own process and talks to it over a local, token-protected pipe: play, pause, step, look into and change the running world, keep a value in the scene or prefab, start again with new code where it stood, and profile systems, GPU passes and allocations. A game adds `DevLinkServer.FromEditor` and one `Pump()` a frame; exported builds do not contain the link (`Docs/PlayInEditor.md`).
- **Systems beside each other.** A system declares what it touches and `pipeline.Describe(Console.Out)` shows what may run together; `-c Checked` traps an access that was not declared (`Docs/EcsFirstPlaybook.md` 8.1 and 8.2).

The runtime consumes the Ahwoo BRUTAL Jolt package pinned in `Runtime/CodexEngine.Runtime.csproj`. The ECS and networking directories track their upstream repositories, [Codex ECS](https://github.com/AlexCheero/ECS) and [CodexNetworking](https://github.com/AlexCheero/CodexNetworking).

`TextTable` (`Runtime/Localization`, namespace `CodexEngine.Localization`) holds a game's text in every language it ships. `Get(key)` and `Format(key, args)` return a row in the current language, falling back to the source language and then to the key. `Translate(text)` takes text written in the source language, as UI code drawing English literals passes it, and finds the row whose source text it is, ignoring case and keeping a leading indent; a row with positional fields (`Level {0}`) also matches text already formatted in English, and the values it reads back go into the translation. `Read` loads `{"Languages": [...], "Strings": {key: {code: text}}}`, and `Merge` adds a language from a flat `{key: text}` object, so translations can live apart from a table a tool rewrites. `Missing(code)` lists the rows a language lacks, and `Characters(code)` lists the characters its texts use, for baking and checking font glyphs. The pseudo locale `qps` accents and brackets the source text, so a capture shows any text that bypasses the table. Fonts and layout stay with the game's own UI.

Cameras are entities. A `Camera` component (`Runtime/Cameras`, namespace `CodexEngine.Cameras`) is a view from the entity's `WorldTransform` along its -Z, so a camera can be the child of a car, part of a prefab, or moved by a controller with `Transforms.Set`. Tag the ones to consider with `ActiveCamera`, give the world a `CameraTarget` service (the window keeps its size in it) and list `CameraSystem` in `LateUpdate` after `TransformSystem`: it works out each one's `CameraView` (view and projection, right-handed, depth 0 to 1, not jittered) and puts `MainCamera` on the one with the highest `Priority`, the lowest id among equals. What draws reads `CameraView` on the `MainCamera` entity and nothing else, and states `Needs<CamerasComposed>()`. That is the seam: a game whose view is made another way, such as one that mirrors X, lists a system of its own in place of `CameraSystem` that writes the same components and makes the same mark. These components are for the picture only: never simulation state, never replicated.

`FrameContext` (`Rendering/Frame`, namespace `CodexEngine.Rendering.Frame`) is the service the systems that draw a frame share: the view, the sun, the targets, the clock, the quality tier, the lists of what to draw and the rendering parts described below. `new FrameContext(gpu, effects, textures)` takes the folder of the engine's compiled effects (`Content` beside the program, where a build puts them) and the folder of the `.btex` textures, and makes the parts that need nothing more; then the game sets `Quality` and calls `MakeShadows(radius, casterDepth)` for the shadow maps that tier wants, and sets `Library` to a `MeshLibrary` over its content folder and `Sky` to its sky. A part a game does not want stays null. `MeshGatherSystem`, in `LateUpdate` after the cameras, clears the lists and fills them from `MeshRef` and `WorldTransform`: `Opaque` and `Blended` with what the camera sees, `Casters` with what reaches the sun's shadow map, in view or not; of those `SunShadowPass` draws the ones whose shadow can fall into view. `SmallestDrawn` leaves out meshes fewer pixels across than that (0, the default: none). A mesh with glass in it is in both `Opaque` and `Blended`. One with `Opacity` below 1 casts no shadow. The sun is the entity with the lowest id that has a `SunLight` (`Runtime/Lighting`), shining along its -Z; without one it stays as the game set it. The stock passes draw with `Surface.slang`'s `StaticLit` and `StaticGlass`, which light a Lambert surface in linear light by the sun, the sky's colour and the local lights, and take `MeshRef.Tint` and `Opacity`; a game's own material can take them from the `DrawItem`.

`StockFrame.Default()` is the engine's frame as a pipeline asset: `CameraSystem`, `MeshGatherSystem` and `SceneryGatherSystem` in `LateUpdate`, and in `Draw` the group `Frame`, with one pass (`FramePass`, a system) for each rendering part, in the order the parts need. Use it as it is:

```csharp
world.SetService(frame);                        // the FrameContext above
world.SetService(new CameraTarget { Width = width, Height = height });
var host = new PipelineHost(world, StockFrame.Default());
StockFrame.Apply(host, quality);                // switches off the passes the tier does not use, and the terrain's without one
StockFrame.Check(host);                         // throws, listing every part that is missing or made wrongly
// each frame:
host.Tick(ESystemCategory.LateUpdate);
host.Tick(ESystemCategory.Draw);
```

Change it as any pipeline: here a pass of the game's own, between the opaque meshes and the occlusion.

```csharp
var asset = StockFrame.Default();
asset.Find(ESystemCategory.Draw, "Frame/Scene").Children.Insert(3, new PipelineEntry { Name = typeof(MyDecalPass).FullName });

[System(ESystemCategory.Draw)]
public sealed class MyDecalPass : FramePass
{
    public MyDecalPass(EcsWorld world) : base(world) => Order().Needs<OpaqueDrawn>().Before<OcclusionPass>();
    public override void Tick(EcsWorld world) { /* draw on Frame.Scene, which is bound */ }
}
```

Or leave it: list the passes wanted in a pipeline of the game's own, in a `*.pipeline.json` too, or call the parts by hand as the next paragraphs say. The marks a pass can need are in `Rendering/Frame/FrameMarks.cs`; a list in a wrong order fails when it is made and names both passes. `OcclusionPass` stays on in every tier, as it finishes the depth that later passes read, and asks the tier itself whether to darken. A view without perspective gets neither occlusion nor temporal smoothing. Without a `Sky` the frame shows `Backdrop`. With `Area` set the picture fills that part of `Output`, which must then keep its contents.

In the Debug configuration (symbol `CODEX_FRAME_CHECKS`) the parts also throw when called out of turn, by a pass or by hand: a `Bind` with no `Build` since `Begin`, a shadow map drawn before `Position`, a `Resolve` with no `Jitter`. They also check that the sun's `ShadowTexture` is on sampler 1 and that no other texture of the effect shares a sampler with the parts'.

`DirectionalShadowMap` takes a direction toward the sun, a texture resolution, a coverage radius and a light-space depth on either side of the centre, in world units. It can hold up to four nested cascades in one atlas, each a third as wide as the next, and filters with 4, 9 or 16 comparisons. Call `Position(eye, forward)` before collecting casters. On culling workers, use `Reaches` to find what can cast at all, independently of camera visibility. Call `Begin`, then for each cascade call `BeginCascade`, draw the casters that pass `Intersects` and render from `ViewProjection` using the stock `StaticShadow` and `AnimatedShadow` techniques or your own depth-writing material. `Intersects` leaves out a caster that a smaller cascade holds whole, so most casters are drawn once. Switch to the scene target and call `BindReceiver(material, true)` before drawing lit surfaces. Custom effects can include `Rendering/Shaders/DirectionalShadows.hlsl` and multiply direct sunlight by `SunVisibility(worldPosition, worldNormal)`. The include reserves pixel sampler 1. It takes screen-space derivatives, so call it before the first branch of a pixel shader: with a branch ahead of it, flat ground shadowed itself.

Set `Softness` (metres of soft edge per metre to the caster, about 0.008) and an edge is as soft as its caster is far: a pole's foot stays sharp, a tower's top blurs. A pixel shader calls `SunScatter(pixel, frame)` before its lighting so that the scattered reads differ evenly from pixel to pixel; `TemporalAntialiasing` smooths what is left. `ContactShadows.inc.slang` adds the small shadows a shadow map is too coarse for, traced through the last frame's depth: give it `ScreenSpaceAmbientOcclusion`'s `Surfaces` and `Ids` of that frame.

`LocalReflections` keeps the eye's surroundings in a cube drawn during play, one face a frame, for smooth surfaces to mirror. Each frame, outside a pass: when `Next(eye)` is true call `BeginFace`, draw the big still things in `Frustum` with `ViewProjection`, writing `SurroundingsTexel(radiance, distance)` from `LocalReflections.inc.slang`, and call `EndFace`; then `Bind` each effect that mirrors. The effect calls `SurroundingsAt(position, reflection, roughness)`, which runs the ray to where it meets what the cube saw, and fades it out by `ReflectionShare(position)`. A cube's view is a mirror image, so draw both sides or cull the opposite ones. `EnvironmentCube.Capture` filters better but waits for the GPU: use it when a level starts.

`TracedReflections.inc.slang` finds what a smooth surface mirrors. `TraceReflection` steps the reflected ray through the last frame's picture and depth. `ReflectedLight` puts everything together: that trace, the cube of `LocalReflections` behind it, and behind both the game's own sky and distant buildings, which the effect passes in as a struct that implements `IReflectedWorld`.

`VolumetricLight` adds the light the air scatters: sun shafts and the glow round lamps. The effect holds two passes built on `VolumetricLight.inc.slang` (`GatherAir` with a struct that implements `ILitAir`, then `WidenAir`), because only the game knows its lights and haze; `SunInAir` in `DirectionalShadows.inc.slang` gives the sun's shadow at a point in the air. Call `Draw(scene, surfaces, forward)` after the opaque pass.

`VolumetricClouds` is a cloud deck to look up at, fly through and look down on, with its shadow on the ground. Each frame call `Bind(weather, eye)`, `BindShadow(effect, weather, dark)` for the lit effects (they call `SunThroughClouds`), and `Draw()` after the opaque world. The effect holds the passes `CloudsSky` and `CloudsNear`, which call `CloudMarch` with its light and a struct that implements `ICloudySky`. `CloudSettings` holds the numbers.

`ScatteredSky` gives a clear sky's colours for any height of the sun, twilight included. Call `Update(sun)` outside a pass (it draws only when the sun has moved) and `Bind(effect, share)`; the effect defines `SCATTERED_SKY_SAMPLER`, includes `ScatteredSky.inc.slang` and calls `ScatteredSkyAt(direction)`. Clouds, stars and discs are the game's.

`WaterWaves` makes wind waves for a sea or lake. Call `Update(seconds)` outside a pass each frame and `Bind(effect, WaterWaves.SlopeFor(wind))`; the water shader defines `WATER_WAVES_SAMPLER`, includes `WaterSurface.inc.slang` and calls `WaterAt(place)` for the slope and the roughness of the waves too small to see, then `WaterRoughness` and `WaterFresnel` to light it.

`BouncedLight` finds the light that surfaces on screen throw on each other. After the opaque pass and the smoothing call `Gather(picture, depth, view, projection)` with the frame's own projection and `ScreenSpaceAmbientOcclusion.Surfaces`; `Bind` it to the lit effects of the next frame, which add `albedo * BouncedAt(position, lastViewProjection)` from `BouncedLight.inc.slang`. Call `Reset` on a cut.

`RainSurface.inc.slang` holds what rain does to surfaces: `RainRipples` (rings on standing water) and `RainDrops` (beads and running drops on paint and glass), both as a lean of the normal along two axes of the surface, with no textures. The caller gives the place in metres, the time, how hard it rains, and the pixel's size.

`Person.inc.slang` holds the light on skin (`SoftDiffuse` with `SkinSoftness`) and hair (`HairHighlight`), with no textures or tangents of its own.

A `[branch]` whose condition reads only uniforms is never taken on the SDL_GPU backend: FXC compiles it to a static branch on a bool register, and the code inside silently does not run. Wrap such a condition in `PER_PIXEL(condition, varying)` from `Rendering/Shaders/Branching.hlsl`, which ANDs in a per-pixel term and keeps the branch dynamic.

`Rendering/Shaders/LitSurface.hlsl` is the lit surface games share. `GatherLight` collects what reaches a surface (lightmap or light probes, the sun with its shadows, the frame's local lights from `ClusteredLights`) and `ShadeSurface` turns it into radiance (Lambert, or a metallic and smoothness BRDF with sky reflections) under the level's fog. A game's effect supplies the vertex stage, the surface's colour and normal, and whatever light of its own it adds between the two calls. `GatherLight` also takes an occlusion factor for the ambient part and, in its longer form, the metalness at the texel, for an effect that reads occlusion and metallic maps. The header of the file lists the samplers it reserves and the C# class that binds each input.

Local lights are entities. A `LocalLight` component (`Runtime/Lighting`) (namespace `CodexEngine.Lighting`) is a point or spot light with a position, range, colour, the size of its source (`Radius`, inside which nothing is lit more brightly, so a weapon does not burn out in its own muzzle flash) and traits: `Baked` for a light already in the level's lightmaps and probes, `CastsShadows` for one that may take a shadow map. Add a `LightFlash` beside it for a light that lasts a set time (a muzzle flash, an explosion); `LightFlashSystem` deletes it when it ends, by the world's `LightClock`. `world.Spawn(light)` and `world.SpawnFlash(light, now, duration, fade)` make them; `fade` is the power the time left is raised to (0 whole, 1 even, 2 fast). Lights that belong to the picture and not to the simulation, such as a level's lamps, can live in a world of the renderer's own.

`ClusteredLights` turns the frame's lights into something a pixel can look up. Each frame call `Begin`, then `Collect(world, now)` for every world that holds lights (or `Add` for a light that is no entity), then `Build(view, projection, jobs)` for the view about to be drawn and `Bind(effect)` for each effect that draws in it. `Build` cuts the view frustum into 16 by 9 by 24 clusters and lists in each the lights that reach it, at most 16, on the job threads it is given. A second view of the same frame, a mirror or a reflection probe's face, calls `Build` again before its own draws. An effect includes `Rendering/Shaders/LocalLights.hlsl` and loops with `LOCAL_LIGHTS_BEGIN(worldPosition, unbakedOnly)` ... `LOCAL_LIGHTS_END`, or calls `LocalDiffuse(position, normal)`: a pixel finds its cluster from its world position alone and pays for the lights that reach it, however many the level holds. The clusters take one pixel sampler (4, or `LIGHT_SAMPLER`). `Near` and `Far` set where the depth slices begin and end, `Crowded` tells when a cluster had to leave a light out, and `BuildEmpty` leaves a view unlit.

`LocalShadowAtlas` gives the few local lights that matter most to the view a shadow map: six tiles around a point light, one along a spot's axis. After `Build` for the main view call `Select(lights, eye, frustum)`, then `Begin` and, while `NextFace` returns true, draw the casters that pass `Intersects` from `ViewProjection` with the same depth technique the sun's map takes. Call `Apply(lights)` after every `Build` of the frame and `BindReceiver(effect)` before drawing lit surfaces. A frame redraws at most `FacesPerFrame` tiles, the longest undrawn first and never one the view cannot see, and shadows end `MaxRange` from their light, so the cost stays bounded wherever the lights are. An effect that defines `LOCAL_SHADOWS` before including `LitSurface.hlsl` receives them (pixel sampler 5); any other effect can include `Rendering/Shaders/LocalShadows.hlsl` and multiply a light by `LocalShadow(light, normal)`.

`RenderQuality` holds what a quality tier costs the renderer: temporal smoothing, scene multisampling, edge smoothing, anisotropy, the largest surface map, ambient occlusion, the sun shadow settings and how many local lights hold shadows, with switches for occlusion culling and levels of detail. A tier takes one way of smoothing edges. The stock tiers take temporal smoothing: measured at 1920×1080 it costs 0.2 to 0.3 ms where 4× multisampling costs 0.2 to 3.2 ms for an edge of about the same quality, and it also reaches alpha cutouts and dithered fades. The edge smoothing pass costs a textured wall about a tenth of its local contrast.

`VisibilityGrid` holds a level's still scenery as plain items (a bounding sphere, a furthest distance, traits and level-of-detail thresholds) sorted into square cells over the ground. `Cull(view, jobs)` fills, per cell and on the job threads, the list of what a view sees and the list of what may cast shadows into it (`SeenIn`, `CastersIn`): by frustum, distance, size on screen (`MinPixels`) and, when the view carries one, an `OcclusionBuffer`. A seen item also gets its level of detail from its size on screen (`LevelsIn`, `CasterLevelsIn`). `Hide` removes an item that was destroyed.

`SphereTests` (`Runtime/Math`) tests a whole `SphereSet`, bounding spheres kept a field to an array, with the processor's vectors: against planes, against a sphere, and for distance from a point. Each test is the arithmetic of the one-sphere test it stands for, in the same order, so it answers the same to the last bit with vectors and without; `ForceScalar` runs the plain loops, to check one against the other. A cull test ORs -1 into the entry of every sphere it rules out, so several tests fill one span. `SphereCulling` gives it the framework's frustums and spheres. The grid keeps each cell's spheres as a set (`SpheresIn`) and tests a cell at a time; name the casters' reach as `VisibilityView.CasterVolume` in place of the `Casts` delegate and the caster test runs the same way. A shadow pass that tests the items again has `DirectionalShadowMap.CullCasters` and `LocalShadowAtlas.CullCasters`, and reads a caster's answer at its slot (`CasterSlotsIn`). A frustum test costs about 1.2 ns a sphere this way against 33 ns for `BoundingFrustum.Intersects`, and on Griefborn's levels the grid's cull took between a half and a quarter of the time it did. `OcclusionBuffer.Hidden` reads its image a vector at a time; drawing the image with vectors was tried and was slower, because a triangle's rows there are a few pixels long.

`OcclusionBuffer` is a small depth image of the view's largest solid things, drawn on the job threads, that answers `Hidden(bounds)` from any thread. `Build` takes the frame's `Occluder` candidates (a mesh of positions and indices, a transform and bounds), keeps those that cover most of the screen for their triangles up to `TriangleBudget` and draws them. It errs toward showing: a scripted run with it on matched the same run without it frame for frame. It hid up to a quarter of a level's scenery, and on levels whose scenery is cheap to draw the image cost more than that saved (see `RenderQuality.OcclusionCulling`).

`MeshSimplifier.Simplify` (`Runtime/Content`) returns a coarser index list over a mesh's own vertices, so a level of detail needs no vertex data of its own and keeps texture and lightmap coordinates exactly. Edges collapse cheapest first by how far the surface moves, never across a texture chart's border or a hard edge, and it stops at the error it is given. A game appends the lists to its index buffer and draws the level the grid picked; with the switch set where a level's error is under half a pixel the change cannot be seen. A mesh whose faces share no vertices does not simplify.

`TemporalAntialiasing` is that smoothing. Call `Jitter(projection, width, height)` at the start of a frame and draw everything that goes into the scene with the projection it returns; when the scene is finished, `Resolve(scene, depth, view, projection)` with the frame's own projection returns the texture to post-process in the scene's place. `depth` is the surface target of `ScreenSpaceAmbientOcclusion`, and the scene must not be multisampled. It follows surfaces by the camera's movement, and what moves on its own by an `ObjectMotion`, when given one: `Begin` it each frame, `Track` each object drawn and write the number it returns to `SV_Target2` (`ScreenSpaceAmbientOcclusion.ObjectIds` adds that target), `Finish` it, then hand it and `Ids` to `Resolve` and to `PostProcessing.Objects` / `ObjectIds` for the motion blur. An object is followed as one rigid piece. What has no number is held to the colours around it instead, and a pixel several times brighter than its history (`Burst`) takes the new frame, so a glow that moves keeps its light. `ScreenFixedAlpha` names the alpha of surfaces fixed to the screen, such as a held weapon. `RenderQuality.Tier(index)` returns the four stock tiers and `SurfaceSampler` the tier's wrapping sampler. Bind that sampler from code and name no filter in the effect: an effect's `//! sampler` directive overrides the slot's filter on every pass.

`PostProcessing` applies a `PostStack` to the HDR scene: exposure, colour grading, tonemapping (neutral, ACES or AgX), bloom, lens flares, vignette and chromatic aberration, in the units an artist sets them in (EV, percent, display-space colours). `EdgeSmoothing` adds an FXAA pass over the graded frame, and `Dither` (on by default) adds one display step of noise so dark gradients show no bands in the 8-bit output. A stack can also ask for adaptive exposure (`ExposureRange`, `ExposureKey`, `ExposureSpeed`), depth of field (`DepthOfField`) and motion blur from the camera's movement (`MotionBlur`); all three are off unless the stack sets them. Depth of field and motion blur read the scene's depth: set `Depth` to the surface target each frame and call `Camera(view, projection)`, and set `FrameSeconds` for the exposure. `OutsideAlpha` names the alpha of surfaces that stand outside the stack, for what a game draws after post-processing (a held weapon): the frame shows them as lit, with no bloom, vignette, exposure or grade, and they cast no bloom. `Shafts`, set per frame, adds light shafts from the sun: the sky around it streaks past whatever stands in front. They read the scene's alpha to tell sky from surface, so the scene must keep 1 there for sky and less for anything drawn over it.

Depth kept in a colour target for later passes must put the sky at the far end of its range, as the scene's alpha and `ScreenSpaceAmbientOcclusion.SkyDepth` do. Marked with zero instead, the sky drags every silhouette toward the eye once filtering or a multisample resolve averages it with a real depth, and soft particles behind the silhouette fade out in a halo.

`TexturePreparation.Prepare` turns a PNG or JPEG into a `PreparedTexture` on an asset worker: it builds the smaller levels in linear light (decoded first for RGBM lightmaps) and stores power-of-two colour maps as BC7. It reads PNGs itself and keeps the colour they hold under zero alpha, which FNA's decoder blacks out: filtering blends that colour into every cutout's rim. With a cache directory it keeps the compressed result between runs, named by the source's name, size and write time. Call `Create` on the game thread to upload, with a size limit to leave a large map's finest levels out.

`EnvironmentCube.FromCross` builds the reflection cubemap from a horizontal-cross sky image: linear radiance in half floats, each smaller level convolved for a rougher surface. Sample it with `texCUBElod(cube, float4(reflection, ReflectionMip(brdf)))`. For a reflection probe, `EnvironmentCube.Capture` draws the scene around a point through a callback and returns its six faces; `Convolve` turns them into the cube's levels on any thread and `Create` uploads them, so a game can capture on a level's first frame and take the cube up a few frames later. The lit shader reads one cube per draw (`EnvironmentCube`): bind the probe's for draws inside its box and the sky's for the rest.

`Atmosphere` holds per-level fog settings for effects that include `Rendering/Shaders/Atmosphere.hlsl`: thinning with height, a share of the colour taken from the sky and a glow toward the sun, plus the strength of the light shafts. With no entry a level's fog stays as authored and it has no shafts. `Bind` takes the sky's colour along the six axes (`EnvironmentCube.Axes`) for that share; the fog does not read the reflection cube, which may be a probe's.

On Windows x64, run `Build.cmd` to build the engine. It needs nothing installed beforehand, only an internet connection for the first build: without a .NET 10 SDK on PATH it downloads the pinned one into `.tools`, and it installs the Visual C++ runtime if Windows has none. With a .NET 10 SDK and that runtime, `dotnet build CodexEngine.sln -c Release` does the same. Running a game or the editor needs a graphics driver with Vulkan. The game’s `Edit.cmd` sets up the bundled tools, exposes the engine add-on directly to Godot and opens the editor. The asset files and gameplay components in a game determine what gets rendered or simulated.

`ScreenSpaceAmbientOcclusion` loads `AmbientOcclusion.fxb`. After drawing the sky, call `BeginOpaque(scene)` with a colour and depth target created with `PreserveContents`. A frame whose sky covers the whole target can instead call `BeginScene(scene)` first and draw the sky with the `SceneOnly` blend state: both targets then clear in one render pass, which matters on a multisampled scene because every target switch resolves all its samples. Stock lit materials write ambient RGB and axial view depth to the second colour attachment. Custom materials can use `WriteSurface` in `Rendering/Shaders/AmbientSurface.hlsl` for the same layout. After opaque geometry, call `Apply(projection, radius, strength)` with the active perspective projection and a radius in world units, or `EndOpaque()` on a frame without occlusion. Either restores the scene target for subsequent transparent draws, and from then on `Surfaces` is the frame's shared depth: what soft particles and decals read for the distance behind a pixel, in world units along the view axis, with `SkyDepth` where nothing was drawn. Reading it saves those passes a copy of the scene.

`IndirectLightBake.Write` bakes visible skylight and one diffuse bounce from textured static scene geometry. Supply the same sun direction and colours as the player, and the horizontal bounds where moving objects need probes. The resulting `.brgi` contains a world-space colour mesh and six directional irradiance values per probe. Load it with `BakedSceneLight.Read`. Use `StaticMeshRenderer.CreateBatch(light)` to draw the refined surface with vertex irradiance in `COLOR1`, and keep the original scene mesh for shadow casters. For moving objects, create `IrradianceProbes`, call `Bind(material)` and sample `ProbeIrradiance(worldPosition, unitNormal)` from `Rendering/Shaders/IrradianceProbes.hlsl`. It reserves pixel sampler 2 unless the effect defines `PROBE_SAMPLER` before the include. `IrradianceProbes.Read` loads light probes baked at arbitrary points from a `.lightprobes` file and resamples them onto a grid.


## UI

`Ui/CodexEngine.Ui.csproj` (namespace `CodexEngine.Ui`) wraps Gum's FNA runtime, built from the source in `ThirdParty/Gum/src` (a pinned release with the engine's changes, listed in `ThirdParty/Gum/ORIGIN.md`). A game adds a project reference to it from its presentation project only, keeps its Gum project (`.gumx` and the tool's files, fonts baked into `FontCache/`) in its content, and lays screens out in the Gum tool: `Tools/EditUi.ps1 -Project <file.gumx> -ToolDirectory <dir>` fetches the pinned release into the tool folder (checked by SHA256) and opens the project. Gum's `gumcli` in that folder needs a .NET 10 runtime (`DOTNET_ROOT`). Licences of Gum and what it brings in are in `ThirdParty/Gum/Notices` and ship to `Content/Licenses`.

`UiHost` owns Gum for the process (one per process; a second Gum `Initialize` throws). It loads the project, keeps the canvas `DesignHeight` units high (1080 by default; `Zoom` is backbuffer pixels per unit, clamped to `MinZoom`..`MaxZoom`, so a wide screen gets a wider canvas and screens anchor to edges), and with `HotReload` watches the project and shows every screen again after a change (`Reloaded`, and each `UiScreen.Rebound`, tell presenters to fetch their references again). `Show(name, modal)` shows a screen; a modal one takes all input and focuses its first control. `InputEnabled = false` makes the UI react to no mouse, key or pad (set it from the window's focus; Gum itself ignores input while the window is not active). `PointerOverUi`, `HasModal` and `KeyboardCaptured` tell the game what the UI is using. `SimulateMouse`, `SimulateKeys` and `SimulatePad` stand in for the devices, for previews and checks.

A frame: draw the scene and post-processing, then on the backbuffer what sits under the UI (a minimap into its `UiRegion`), `UiHost.Draw()`, then what sits over it (a crosshair). `Update` runs once a frame after the game read its own input. `Draw` puts back the blend, depth-stencil and rasterizer states, sampler 0 and the scissor rectangle that Gum changes.

`UiScreen.Visual<T>(path)` and `Control<T>(path)` find an element by dotted path (into components) and cache it; `Region(path)` gives a placeholder's pixel rectangle for content the game draws itself.

`UiPreview.Run(UiPreview.Parse(args, options, demo))` is a window with only the UI, for checking a screen without the game: `--ui Screen [--size WxH] [--background r,g,b | picture.png] [--set Path.Property=value] [--demo name] [--modal] [--project file] [--markers] [--capture out.png --capture-at N [--watch]] [--frames N --alloc] [--input script]`. A game's `UiDemo` fills a screen with canned values (`--demo`) and draws its code-drawn parts. `--alloc` prints the bytes a frame allocates in the demo and in Gum and Gum's Update and Draw time; `--input "40:key:Tab;80:pad:A;120:click:Element;150:deaf"` scripts input and prints focus and pointer changes. No audio device is opened.

On FNA Gum draws containers, sprites, nine-slices, text and filled or stroked rectangles; rounded corners, gradients, drop shadows, circles and polygons are not drawn, so plates are nine-slice textures. Fonts are bitmap fonts baked before the game runs (`gumcli fonts`). Setting a `RectangleRuntime.FillColor` allocates; a sprite's or text's `Color` does not, so colours that change every frame go there. With those changes Gum allocates nothing a frame, with or without a focused control; the released package allocated about 330 bytes a frame in its input pass.

## Pipelines and jobs

A pipeline asset is a JSON file with one ordered list of systems per category (`Init`, `Update`, `LateUpdate`, `FixedUpdate`, `LateFixedUpdate`, `OnEnable`, `OnDisable`, `Reactive`, `Draw`). `Draw` is the picture: a game's window ticks it once a frame after `LateUpdate`. Each entry holds the system's full type name and its `Active` and `NonPausable` flags. `PipelineAsset.Load(path).Build(world)` creates every system through its constructor taking one `EcsWorld`, and `PipelineHost` ticks the categories. Systems reach shared objects with `world.Service<T>()`. Mark a system with `[System(ESystemCategory.FixedUpdate)]` to offer it in the editor.

An entry can also be a group: a name with entries of its own, to any depth, or with another asset's entries of the same category (`Include`, a key that is the file `<key>.pipeline.json` beside the one that names it, or whatever the resolver given to `Build` returns).

```json
{"LateUpdate":[
  {"Name":"Game.CameraSystem"},
  {"Group":"Frame","Children":[
    {"Group":"Shadows","Active":false,"Children":[{"Name":"Game.SunShadowSystem"}]},
    {"Group":"Weather","Include":"Passes/Weather"}
  ]}
]}
```

In code: `asset.Group(category, "Frame").Add<T>().Group("Shadows").Add<U>()`, and `asset.Include(category, "Weather", other)`, which copies the other's entries at that moment. A tree ticks exactly as the flat list of its systems read from top to bottom: sync points, gating and batch groups take no notice of a group's border. What a group adds is a name, a switch and a pause rule over all that is below it (`host.Switch(category, "Frame/Shadows", on)`; a system runs when it and every group above it are active, and ticks while paused when it or a group above it is `NonPausable`), and a handle to tick that run alone: keep `host.Node(category, "Frame")` and call `host.Tick(category, node)`, which ends with a sync point of its own. A pipeline filled by hand does the same with `BeginGroup`, `Register`, `EndGroup`. A system still stands once in a category, whatever group it is in. `asset.Where(keep)` keeps the groups and drops those it empties; `asset.Flatten(category, list)` gives the systems in tick order with the flags they end up with.

A system can state what its place in the tick must be, from its constructor: `Order().Needs<GridBuilt>().Makes<PathsFound>()`. A mark is any type, usually an empty struct beside the system that makes it. `Needs<T>()` asks for an earlier active system that makes `T` with none that `Ends<T>()` in between; `Needs<T>(optional: true)` asks only when some active system makes `T` at all, for one that also runs in a part of the pipeline; `After<TSystem>()` and `Before<TSystem>()` hold when both are listed. The list alone sets the order and nothing is sorted: the statements are checked when the pipeline is made (`PipelineAsset.Build`, so a subset made with `Where` too) and at each `PipelineHost.Switch`, which puts the switch back when it would break one. An unmet need throws a `PipelineOrderException` that names both systems; a thing made twice, made for nobody or ended for nothing, and a system in a category its `[System]` does not name, only go to `pipeline.OrderWarnings`. `FixedUpdate` and `LateFixedUpdate` are one sequence, `Update`, `LateUpdate` and `Draw` another; marks do not carry into the next tick. A pipeline filled by hand calls `pipeline.CheckOrder(problems, category => category, groups)` after its last `Register`. A tick does nothing for any of it. `CodexEditor.exe --check-pipelines` prints the same problems for every pipeline of a project without making a system, and exits with 1 on an error.

`JobScheduler` runs single and batched jobs in dependency order. Give one to `EcsWorld.Jobs`; `RangeWorkers` exposes the scheduler it dispatches on. `filter.ScheduleParallel(body)` hands a body batches of pages to iterate. Jobs cannot change structure: they record into `world.CreateCommandBuffer()`, which plays back at the next sync point in an order that does not depend on thread assignment.

A system that declares nothing is a sync point: the pipeline finishes every job on component data and plays back every command buffer before it ticks. A system that calls `Declare().Read<T>().Write<T>()` in its constructor ticks beside jobs on other data. It schedules with its `Dependency`, stores the handle of what it scheduled back into it, and calls `CompleteDependency()` before touching declared components itself. Every group ends at a sync point. A job that touches no component data can be scheduled on the scheduler directly and completed by its owner.

An `EcsBatchSystem` works through its entities a batch at a time on the job threads: `Begin` on the owning thread, `Run(batch, commands)` for every batch, then the commands, then `End` on the owning thread for what must happen in a fixed order. Batch systems that stand next to each other in a pipeline run as one parallel group: the entities are cut into batches once and a thread takes each batch through every system of the group, in their order, so a system finds what the ones before it wrote for the same entities and the group starts and waits for its threads once. A batch touches only its own entities' components; what reaches further goes to `End` or the command buffer, and then results do not depend on the thread count. `JoinsGroup => false` starts a new group. `BodySampleSystem` is one, so a game's batch systems placed beside it share its batches; the editor marks batch systems with `||`.

Work that one entity does to another in a fixed order cannot move into batches, but what it computes about itself first often can. A batch can read a body and work a result out into storage of its own, and the ordered pass takes the result when its turn comes, if it still stands. `RigidBody.Revision` counts what has been done to a body by hand since (an impulse, a velocity or pose set, its removal) and `CollisionWorld.Revision(layerMask)` what has been added, removed, moved or reshaped by hand in those layers; the solver's own motion counts for neither. Equal counts mean a pose, velocity, sleep state or query answer read earlier in the step still holds. Hand the result over by swapping array references, not by copying: the arrays a job thread wrote are in that processor's cache, and reading them all back on the owning thread costs most of what the threads saved.

`PhysicsStepSystem` and `BodySampleSystem` are the collision world as pipeline systems. A game adds a `PhysicsStepRequest` to an entity, lists both systems, the step first (the sampler needs `PhysicsStepped`), and reads each entity's `BodySample` afterwards. They need the world's `CollisionWorld` service.

Making and removing moving bodies allocates nothing once warm: the collision world reuses a removed body's collider and node, a removed joint and a disposed `BodyCollisionGroup` (once its last body has gone) for later ones, after the next solver step, so anything still holding them within the step sees them as they were. A `RigidBody` copy kept past its body's removal is stale: its `Collider` reads null and what it does goes nowhere. Drop references to colliders, joints and groups you have disposed; they may stand for something else later. Query probe shapes are cached per thread by kind and size (128 sets of 4), so a few hundred sizes stay made.

## Prefabs and the native editor

Entities form trees with one API (`SetParent`, `ChildrenOf`, `DescendantsOf`), whether the children came with a prefab or were attached in play. Prefabs are JSON files of such trees, edited with `Tools/EditProject.ps1 -Project <game>`. `Transforms.Set` moves an entity and `TransformSystem`, listed in the pipeline, brings the `WorldTransform`s below it up to date; nothing moved, nothing runs. See `Docs/Editor.md`.

## Scenes

A scene (`Runtime/Scenes`) is a prefab-shaped level in a folder, cut into files: `scene.json` (the root, its settings and what has no other place), `cells/<x>_<z>.scene.json` and `layers/<name>.scene.json` (or, for a layer a tool cut into cells, `layers/<name>/<x>_<z>.scene.json`), each in the prefab file's format. `SceneSource` reads and writes them with no window; it is for tools and for a game's bake, not for the running game.

```csharp
var scene = SceneSource.Open("Content/Scenes/harbour", prefabs);   // a PrefabLibrary; loads scene.json only
scene.LoadAll();                                                    // or LoadCell(x, z), LoadLayer(name), Unload(x, z)
foreach (int id in scene.World.DescendantsOf(scene.Root)) Look(scene.StableIdOf(id), scene.NodeOf(id).Prefab, scene.World.Get<WorldTransform>(id));
int crate = scene.Add(new PrefabNode { Prefab = "Props/crate" }, scene.Root);
Transforms.Set(scene.World, crate, in place);
scene.Save();                                                       // writes only the files something changed in
```

- `SceneGrid` on the root gives the cell size, 0 for none. Right under the root, an entity with a `SceneLayer` is kept in that layer's file, any other in the cell it stands in; what is below it goes along. `Save` moves it to another file when that changed, with its id, and deletes a cell's file with nothing left in it.
- Ids are unique in the whole scene, and `NextId` in `scene.json` is the next one given. `StableIdOf` is the id, the same on every run; for an entity inside a nested prefab it is a negative hash of the instance's id and the path inside. A game puts it on what it spawns as `FromScene`.
- A file that is wrong (an id twice or not below `NextId`, a prefab that is not there, a parent in another file) fails naming the file and the entity, and leaves what is loaded as it was. Two cells that were never loaded together are not compared.
- Components no given assembly has are kept as they are.
- A layer's file with `"Generated": true` at its top is a tool's: `Save` refuses changes to it. `Override(layer)` makes `scene.json` nest it and keep the changes; its entities then hang under the one that nests it (`OverrideOf`), with the same stable ids. `DropOverrides` goes back, `WithLost` names those with changes to entities that are gone. See `Docs/Editor.md`, "Generated layers".
- Such a layer may be cut into the scene's cells: `layers/<name>/<x>_<z>.scene.json` (`SceneSource.FileOfLayer(name, x, z)`), each with the `Generated`. Its parts come and go with their cell (`LayersInCells`, `FilesIn(x, z)`), and each is overridden by itself: `Override("name/3_4")`. Entities have the `SceneLayer` of the whole. Only a tool's layer can be cut so.
- `SymmetryOf` is the editor's: it says whose mirrored image an entity is. A game has no use for it.
- `IsScenery(id, copied)` says what is only looked at: a mesh, when neither it nor anything above it has a component the game copies. Names and what says where a thing stands do not count.
- For tools: `Create` makes a scene in an empty folder, `Keys` finds those under one, `ReadFile` reads and resolves one of its files on any thread and `Take` makes its entities on the one that owns the scene, `Texts` and `Restore` take and put back files' contents (an entity that is the same stays the same entity), `ChangedOutside` names files that changed on disk. The editor's `SCENES` is made with them (`Docs/Editor.md`, "The scenes").

### The bake and the run-time cells

`SceneBake.Bake(source, folder, options)` makes a scene into what a game loads, with no device: for each run-time cell the scenery as a flat list, what of it things collide with, what to spawn, the terrain tiles the cell lies on, and the game's own data. `CodexEditor.exe --bake <scene>` runs it from the command line. A game that wants something else writes its own over `SceneSource`.

```csharp
var report = SceneBake.Bake(SceneSource.Open("Content/Scenes/harbour", prefabs), "Content/Baked/Scenes/harbour",
    new() { Content = "Content", CellSize = 64, Copied = copied });  // CellSize 0: one cell, for a scene loaded whole
if (!report.Done) foreach (string error in report.Errors) Console.Error.WriteLine(error);

var cells = new SceneCells("Content/Baked/Scenes/harbour", world, prefabs, collision, layer);
var streamer = new WorldStreamer<SceneCell>(cells, cells.Streaming(load: 300, unload: 360));
streamer.Update(player, velocity);      // each frame, between ticks
streamer.Dispose(); cells.Dispose();    // in this order
```

- `copied` is the predicate the game's `PrefabLibrary` was made with; give both the same. A tree with a copied component in it is spawned, through the library, and gets a `FromScene` on each of its entities: tell them apart by its `StableId`, as the order cells come in differs. Meshes that are no part of something that lives are scenery. With none given a tree is scenery when it has meshes and nothing but names and places besides, else it is spawned whole.
- A thing placed as its prefab is spawns that prefab. One with changes, or made in the scene, spawns a prefab of the scene's own, made in the library when its cell comes and kept; equal ones share it.
- The root's own components (besides `SceneGrid` and `TerrainRef`) are an entity that is there from the start: `cells.Root`.
- Nothing is written when something is wrong, and all of it is said, naming the entity: an id twice, a prefab or mesh that is not there, a change to an entity its prefab no longer has, a `GroundSnap` entity off the ground (`GroundSlack`), anything outside the terrain. The same scene gives the same bytes; files that are as they should be are not touched.
- The size is about that of what differs: a mesh's collision is one file however often it stands (`shapes/`), a cell lists kinds of things and places, a terrain tile is its packed heights. A cell's bodies share the shapes, in memory too.
- Data of the game's own goes along in blocks: `SceneBakeOptions.Blocks = b => b.Put(x, z, "walk", bytes)` for a cell, `b.Put("names", bytes)` for the whole scene, `b.Error(...)` to refuse it. `b.Source` is the loaded scene, `b.Ground` its terrain. `cell.Block("walk")` and `cells.Block("names")` give the bytes back, empty when there are none.
- A bake of an older engine is not read: bake the scene again.
- `Load` reads a cell, puts its collision together, reads its prefabs and tiles and makes the tiles' collision on the streamer's threads; `Activate` adds and spawns, and costs about the entities spawned against `ActivationBudget`.
- A terrain tile is added to the world's `Terrain` service (made if there is none) with the first cell on it and taken out with the last.
- The scenery is drawn by `SceneryGatherSystem`, in the stock frame after `MeshGatherSystem`: it finds the scenes in the `SceneSet` service, where each `SceneCells` puts itself. A mesh has no coarser versions in it: far cells (below) leave out what is small. A game with its own renderer reads `cells.Active` and each cell's `Scenery`.
- Far away: `Far = new() { Factor = 4, Smallest = [8, 30] }` in the options (`--far 8,30`) adds levels of cells, each 4 times as wide as those before, with the scenery of at least 8 and 30 m in radius and a ground of as many times fewer samples. `cells.Streaming(load, unload)` streams them too, as much farther as they are wider (`far:` gives other distances, `[]` none). A piece or a ground tile is drawn from a far cell only while no nearer cell has it. Nothing in them collides or is spawned, and what the game spawns is not seen from them. `Shown` lets a game choose what is in them.
- A game that makes something of its own of the cells reads them with `SceneReader`, and a tool with its own world writes the same files with `SceneWriter`, neither with a scene or a world: cells, blocks, tiles, far cells, and an `origin` the cells are counted from.
- `cells.Watch()` looks for another bake from then on and `cells.Update()`, once a frame between ticks, puts the changed cells and tiles in place of the old. Their entities are deleted and spawned anew, with what the game did to them. For working on a scene, not for play. A prefab changed on disk, another cell size or other terrain settings need a new start.

- A world may have several baked scenes: make a `SceneCells` and a `WorldStreamer` for each, and dispose of a pair when that scene goes. `world.Service<SceneSet>()` lists them (`All`, `Find(name)`). A `StableId` is one of its own scene: `FromScene.Scene` says which (`FromScene.NumberOf(name)`). Their terrains are one ground, so they need the same settings and no tile in common; that, and the same scene twice, is refused as the scene is opened. The world's `SceneCells` service is the first one. All share the `layer` of the first for the ground.

## Terrain

`Terrain` (`Runtime/Terrain`) answers what the ground is at a point: its height, its normal, and the value of any layer the game declared. It is a service over square tiles that are added and removed as they stream. A scene says which terrain it stands on with a `TerrainRef` on one of its entities.

```csharp
var files = new TerrainFiles("Content/Scenes/harbour/terrain");    // reads terrain.json and which tiles there are
var terrain = new Terrain(files.Settings);
foreach (var (x, z) in files.Tiles) terrain.Add(files.Load(x, z));  // Load on any thread, Add on the one that owns the terrain
world.SetService(terrain);

terrain.TryHeight(x, z, out float metres);                          // false where no tile is loaded
terrain.TryHeightSteps(xMillimetres, zMillimetres, out long steps); // integers only: the same on every machine
byte cover = terrain.Layer("Cover").At(x, z);                       // keep the layer, it stays the same object
```

- A height is `Base + sample * Step` metres, the sample a 16-bit integer. A cell is two triangles, cut from sample (i, j) to (i + 1, j + 1) unless the ground says otherwise (below), in both queries; what draws the ground or collides with it must cut it the same way. A simulation that must be bit-exact uses the integer query.
- Tile (x, z) begins at x and z times the tile's size from the world's origin and has `TileSamples` (2^n + 1) samples a side, those on an edge shared with the neighbour. `Add` refuses a tile that does not meet its loaded neighbours and names the sample. A point on the far edge of the last tile is still on the terrain.
- `SetSample` changes a sample in every loaded tile that has it. `Revision(x, z)` is another number after each change to a tile's heights and after it is added anew: make what came from the tile again then. A layer has revisions of its own.
- `SetSamples`, `SetMaterials`, `SetWeights` and `ClearWeights` change rectangles and whole lists. `Changes` is another number after each change of anything.
- `TryRaycast` finds where a ray first meets the surface, without a physics world. `GroundSeat.TrySeat` is where an entity with a `GroundSnap` stands, in the editor as in a game.
- Queries allocate nothing and may come from any thread while no tile is added, removed or changed.

The surface can differ from cell to cell (`terrain.json`; painted in the editor, or written by a bake as any layer):

- `"Turned": true` cuts all cells along the other diagonal; a layer with `"Shape": "Diagonals"` does so with those that are not 0. `GroundDetail.FitDiagonals` chooses them by the heights.
- A layer with `"Shape": "Holes"` takes triangles away: bits 1 and 2 leave a cell's first and second undrawn but solid, bits 4 and 8 take them out: `TryHeight` is false there, rays and bodies fall through, `Covers` is still true. The first is the triangle with sample (i + 1, j), in a turned cell the one with (i, j). Both layers have the terrain's `Spacing` as their `Cell`.
- `"Detail": 2`, `4` or `8` lets blocks of 8 x 8 cells be that much finer. `AddDetail(blockX, blockZ)` makes one so, `SetOffset(fineX, fineZ, steps)` lifts a fine sample from the coarse surface, `RemoveDetail` undoes it. On an edge beside ground that is not finer the offset stays 0, so there is no crack. All queries know them.
- `CellAt` tells what a cell is (`GroundCell`).

It collides as one static body for each tile: a height field (`CollisionNode.AddHeightField`) when all its cells are cut one way and none is open or finer, else a mesh (`GroundDetail.Shape`, on any thread). `TerrainBodies` keeps them:

```csharp
var bodies = new TerrainBodies(collisionWorld, terrain, layer);
bodies.Update();        // after tiles came, went or changed: makes those tiles' bodies again, else it costs nothing
```

The body is within 2 mm of the samples, so a ray cast down and `TryHeight` agree to a centimetre. A simulation that must be bit-exact asks the terrain, not the body.

`TerrainRenderer` (`Rendering`) draws it: patches of 32 x 32 cells at four levels of detail, with skirts that close the gaps between levels, the tile's four materials blended, under the sun, shadows, local lights and fog of every surface (`LitSurface.inc.slang`). In the stock frame it is one field:

```csharp
frame.Terrain = new TerrainRenderer(gpu, frame.Effect("Terrain"), terrain, content, cache);   // pictures by the paths terrain.json names
StockFrame.Apply(host, quality);                                                             // TerrainPass is on while there is one
```

It follows the terrain by itself and uploads only the patches that changed. A patch with hidden or open triangles is drawn at full detail at any distance; finer blocks are drawn with the finest level. `CoarserBelow` is how small a patch is on the screen, in pixels, when its next level is drawn. `ShowLayer` lays a layer over the ground in colours. A material without a picture is drawn in one colour. Without the stock frame: `Update`, `Cull`, `DrawCasters` in each shadow map, the light's bindings on `Material`, `Draw`; `TerrainPass` shows how.

`TerrainImage` gives and takes the heights of all loaded tiles as one 16-bit grey PNG.

The folder: `terrain.json` (`Spacing` and each layer's `Cell` in whole millimetres, given in metres), and for each tile `h_<x>_<z>.r16` (raw, low byte first), `w_<x>_<z>.png` (RGBA weights of up to four materials, which `tiles.json` names) `<layer>_<x>_<z>.png` (8-bit grey), and `detail_<x>_<z>.fine` for a tile with finer blocks. A layer with `"Derived": true` is the game's bake's to write, with `TerrainFiles.SaveLayer`; `Save` leaves it alone and `SetCell` refuses it. Keys of `terrain.json` the engine does not know are kept.

`PngImage` reads and writes 8- and 16-bit PNGs with no device. It is what the layers and the texture preparation go through.

## Codex Editor (Godot)

Run `Edit.cmd` on Windows to open the standalone Godot .NET authoring project. The launcher installs the pinned upstream Godot .NET distribution and builds the editor scripts. The Codex editor customization lives under `Godot/addons/codex_engine` and includes the Entity Presets dock, the component inspector, and the content baking tools.

Projects that embed the workbench enable `res://addons/codex_engine/plugin.cfg` in their Godot project and store their entity presets in `res://Entities`. A project can set `codex/editor/entity_palette` to its own C# script derived from `EntityWorkbenchPalette` to expose game-specific components.

The Pipeline dock, beside the Inspector, edits flat pipeline assets; one with groups or includes is only shown there and is edited in `CodexEditor` (`Docs/Editor.md`, "The pipelines"). Pick a `*.pipeline.json`, then add, remove, reorder (arrows or drag), activate and deactivate systems per category. The pause toggle on a row keeps that system ticking while the pipeline is paused, and a name in the warning colour is a system the game no longer exports. It looks for the files in the folder named by the `codex/editor/pipeline_directory` project setting, then `res://Pipelines`, then `Content/Pipelines` of the game the standalone editor sits in. The systems on offer come from `systems.json` in that folder, which the game writes from `SystemCatalog.ExportJson()`.
