# Vulkan port (branch `vulkan-port`)

The engine drops FNA's native stack (FNA3D, MojoShader effects, SDL bindings, FAudio, Theora/AV1) and renders with
modern Vulkan through BRUTAL's bindings. The managed XNA-shaped API (`Game`, `GraphicsDevice`, `SpriteBatch`, the math
types, `Effect`) stays: it is now the engine's own framework, `CodexEngine.Framework`, so Gum, the HUD and game code
keep compiling. What sits under it is new.

## Layout

| Folder | What |
| --- | --- |
| `Framework/Xna` | The managed API forked from FNA 26.11 (MS-PL, `Framework/Notices`). Namespaces stay `Microsoft.Xna.Framework.*`. |
| `Framework/Vulkan` | The GPU backend: `Gpu` (the old FNA3D entry points, now managed), device, swapchain, frames, resources, pipelines. `BlockDecoder` unpacks BC textures for a GPU without them. |
| `Framework/Platform` | Window, events, input, display modes and title storage on SDL3: FNA's `SDL3_FNAPlatform` over the SDL3-CS P/Invoke binding (`SDL3.Legacy.cs`), against the SDL3 library `Brutal.Sdl` ships; `SdlVulkan.cs` adds the Vulkan surface calls. |
| `Framework/Audio` | `SoundEffect` / `SoundEffectInstance` on OpenAL Soft (`Brutal.OpenAl`). |
| `Tools/ShaderCompiler` | Build-time Slang compiler (`Brutal.Slang`): `.slang` effect → `.cfx` (SPIR-V + reflection). `CompileShaders.targets` runs it for a project's `ShaderSource` items. |
| `Framework/Shaders` | The stock effects (`SpriteEffect`, `BasicEffect`) and `Legacy.inc.slang` (`tex2D`, `tex2Dlod`, `texCUBElod`… for code ported from FX). |

## Vulkan backend

- Vulkan 1.3: dynamic rendering, synchronization2, extended dynamic state (cull, depth test/write/compare, stencil,
  topology are dynamic; blend, formats, vertex layout and shaders key the pipeline cache).
- Pipelines are built before they are drawn with, and kept across runs (`VulkanDevice.PipelineCache.cs`): a `VkPipelineCache`
  saved per GPU, and a recipe file of every pipeline drawn with (effect fingerprint, entry points, vertex layout, blend, target
  formats, samples, topology class, fill). When an effect loads, its recipes are built at once (during the loading screen), and
  its compute pipelines too, so a match's first frames do not stall on first draws. Recipes name an effect by its techniques and
  entry points, so they outlive shader edits. Files in `%LOCALAPPDATA%\CodexEngine\<game>\PipelineCache`, or the folder
  `CODEX_PIPELINE_CACHE` names (`0`: none); saved at dispose and after 600 frames without a new pipeline.
- Memory through VMA. Static buffers and textures are device-local and uploaded through a per-frame staging ring;
  dynamic buffers (`DynamicVertexBuffer`, `SetDataOptions.Discard`/`NoOverwrite`) are renamed into the frame's
  host-visible ring, so a write never stalls on the GPU.
- Two frames in flight. Uniforms come from the frame's ring; textures and samplers are pushed per draw with
  `VK_KHR_push_descriptor`. One set: binding 0 the uniforms, 1–15 storage buffers, 16+N pixel texture slot N
  (N < 32, `GraphicsDevice.Textures`), 48+N vertex texture slot N (`GraphicsDevice.VertexTextures`). A storage
  binding a program declares but nothing bound reads a zero buffer. A driver without the extension, such as the one of Android's emulator, is given
  an ordinary set for each draw that changes something, from pools of the frame; `CODEX_PUSH_DESCRIPTORS=0` does that anywhere. It costs more
  of the processor.
- The swapchain is rebuilt inside the present that finds it out of date (resize, minimize, restore), before that frame's submit: only the frames before it
  count as finished then (`MarkSubmittedComplete`). Acquiring an image waits a second at most; past it the frame is not shown and the swapchain is rebuilt.
  Where the driver has `VK_EXT_full_screen_exclusive`, exclusive full screen is disallowed: full screen is a window the size of the desktop,
  and a driver that took the display for it could take the desktop down with a hung game.
- Every wait for the GPU goes through `VulkanDevice.Waits.cs` (`WaitFence`, `WaitIdle`), never straight to Vulkan: in slices of 100 ms, with the
  window's messages let through between them (the waiting thread is the window's, and a driver may need its answer), and a `TimeoutException`
  after 30 s. After that the device is given up: nothing waits for it again, and `Dispose` leaves its objects to the end of the process.
  Vulkan calls with no limit of their own that block inside the driver (`vkQueuePresentKHR`, `vkCreateSwapchainKHR`) are not covered.
- Layouts are tracked per image; render target switches end and begin dynamic rendering and insert the barriers.
- Depth is reversed nowhere: XNA conventions hold (0 near, 1 far, `LessEqual`), and the clip-space Y flip and the
  0..1 depth range are handled by a negative-height viewport, so shaders keep D3D conventions.

## Effects

An effect is one `.slang` file. Directives at its top name techniques and passes:

```
//! technique Surface
//!   pass Main vertex=SurfaceVS fragment=SurfacePS
//! sampler Albedo filter=Anisotropic address=Wrap   (optional: overrides the device sampler for that slot)
```

- Uniforms live in one `cbuffer Parameters` (`[[vk::binding(0,0)]]`) or, as in FX files, at global scope (Slang
  gathers them into one buffer at binding 0). Column-major, so `EffectParameter` storage (16-byte registers, XNA
  matrices stored by columns) copies straight into it. A global's initializer (`float ProbeScale = 1;`, in the effect
  or a file it includes) is its default: the compiler records it and `Effect` starts with it.
- Textures are combined samplers `[[vk::binding(16+N,0)]] Sampler2D Name`; setting the parameter binds slot N,
  exactly like an FNA sampler register. A `//! sampler` directive may sit in an include beside its sampler.
- Each entry point is compiled in a request of its own (asking one linked program for several crashes Slang on
  some effects).
- Vertex inputs keep their HLSL semantics; the compiler records semantic → location, and the pipeline matches them to
  the bound vertex declarations by usage and index.
- `Tools/ShaderCompiler` runs before the build and writes `Content/*.cfx` (the engine's in `CodexEngine.Rendering`,
  the game's `World.cfx` in its own project); `LightCulling.cfx` is embedded in `CodexEngine.Rendering.dll`.
- Compute passes: `//!   pass Name compute=Entry`, run with `EffectPass.Dispatch(x, y, z)`; storage buffers are
  `StorageBuffer` objects bound with `GraphicsDevice.SetStorageBuffer(binding, buffer)`.
  A vertex buffer binds as a storage buffer too (`SetStorageBuffer(binding, VertexBuffer)`): every vertex buffer is
  made with storage use, so a compute pass reads instances the CPU wrote or writes instances draws take as a stream.
- Indirect draws: `GraphicsDevice.DrawIndexedInstancedIndirect(type, arguments, byteOffset, drawCount, stride)` reads
  `VkDrawIndexedIndirectCommand`s (20 bytes) from a `StorageBuffer` made with `indirect: true`, which a compute pass may
  write (`Dispatch` ends with a full barrier, which covers the indirect read). Several draws per call use multiDrawIndirect
  when the device has it (else one call each); `DrawIndexedInstancedIndirectCount` reads the draw count from a buffer
  (drawIndirectCount, `GraphicsExtensions.SupportsIndirectCount`).

### Ported from FX

Every engine effect (`Rendering/Shaders`) and the game's `World`/`Terrain` were converted mechanically: texture +
`sampler_state` pairs became combined samplers named after the texture (the old sampler name is a `#define`),
techniques became directives, `POSITION`/`COLORn` outputs became `SV_Position`/`SV_TargetN`. Where one FX effect
reused a sampler register across passes (World's pose atlas, corpse stage, corpse and water maps), the second
texture moved to a slot of its own (16–21) or to the vertex slots.

## Forward+

- `ClusteredLights` gathers the frame's lights on the CPU as before, keeps the ones the view sees (nearest for their
  range first) and writes their table (binding 2) and view-space bounds (binding 4). `Build` then dispatches
  `Rendering/Shaders/LightCulling.slang`: one thread per cluster (16×9 tiles × 24 depth slices) tests every light's
  bound and writes the cluster's list (binding 3) with the rules the CPU sort had (unbaked lights first, baked as
  negative numbers, at most 16, the deepest-inside kept). `Crowded` went with the CPU sort.
- `LocalLights.inc.slang` reads the lists and the table from the storage buffers instead of a float texture.
- The game's `SceneRenderer` draws the opaque world into a depth prepass (the depth techniques, no colour) and then
  the lit pass with `LessEqual` and no depth write (`SceneRenderer.DepthPrepass`, on by default).

## GPU instance culling

- `Rendering/GpuInstanceCulling.cs` + `Rendering/Shaders/InstanceCulling.slang` (embedded): the CPU uploads every instance
  once and describes groups (a model-space sphere and a run of instances), up to 8 views (view-projections: the camera,
  shadow cascades) and per group and view one indirect draw per surface. `Cull` dispatches Reset (the draws back to the
  CPU's template, no instances) and Cull (one thread per instance: sphere against each view's six planes, survivors copied
  into the view's run of the group in `Output` and counted into the group's draws with atomics). Draws bind `Output` at
  `OutputOffset(group, view)` and draw indirectly at `ArgumentOffset(draw)`. An instance may carry a world sphere of its
  own (`SetInstanceBounds`; infinite: never culled). Storage bindings 5 to 11, unbound after the dispatches. The order of
  survivors within a draw follows the GPU threads. Up to `MaxInstances` (4,194,240) per cull.
- Occlusion (`SetOcclusion`, groups added with `occluded`): in view 0 an instance's sphere is also tested against a
  `Rendering/DepthPyramid` (+ `Shaders/DepthPyramid.slang`, embedded): a Hi-Z pyramid of an earlier picture's eye depth (a texture
  with the depth along the view axis in alpha, as `ScreenSpaceAmbientOcclusion.Surfaces`; depth is not reversed, so each texel keeps
  the farthest), half size down to 1x1 in one storage buffer, one dispatch per level, built before the frame's first render pass.
  The sphere's eye-space box is projected with the pyramid's view and projection; the level whose texels are as wide as that
  rectangle gives at most 2x2 texels, and the instance is hidden when its nearest eye depth lies beyond their farthest (with a
  margin for half-float depth). Spheres reaching to the eye's plane or past the picture's edges, and infinite ones, are kept.
  With last frame's pyramid what comes out from behind a moving occluder shows one frame late. Storage binding 12 (and texture
  slot 0 while building), unbound after.

- Runs, for one call over many draws: `AddDraw(..., run)` puts a draw in a run, `Run(run)` is where its draws lie in `Arguments`,
  `PlaceOf(draw)` where one does. With `AbsoluteInstances` each draw names its first instance and `Output` is bound from its start.
  `SetHolding` / `SetHeldBy` leave out of a view what an earlier one holds whole (`DirectionalShadowMap.HoldingPlanes`), and the
  constructor's `columns` takes instances that start with a 3x4 matrix's columns.

## Texture table

- `VulkanDevice.TextureTable.cs`: one descriptor set of up to 4,096 2D textures, always bound as set 1, for draws whose textures
  differ within one indirect call. `GraphicsDevice.SupportsTextureTable()` says whether the device can (descriptor indexing,
  shaderDrawParameters, multiDrawIndirect, drawIndirectFirstInstance); `TextureTablePlace(texture, sampler)` gives a texture its place,
  kept until it is disposed.
- A shader declares `[[vk::binding(0, 1)]] Sampler2D Table[];`, reads `Table[NonUniformResourceIndex(place)]` and finds its draw's
  data by `SV_DrawIndex`, which starts at 0 in every call. The shader compiler marks the loaded texture non-uniform, which Slang leaves out.
- After changing the shader compiler, a build with `OutDir` set still uses `Tools/ShaderCompiler/bin/<Configuration>` when it exists:
  build `CodexEngine.ShaderCompiler.csproj` by itself first.

## Left out or changed

- `Song`/`MediaPlayer`, `Video`, `Microphone`, `DynamicSoundEffectInstance` and the content readers for
  `SkinnedEffect`, `EnvironmentMapEffect`, `AlphaTestEffect` and `DualTextureEffect` are gone; nothing used them.
- `BasicEffect` always lights per pixel.
- Occlusion queries use Vulkan occlusion query pools (precise where the GPU supports it). Begin and End close the current
  render pass, so a query may span several passes; one still open at a submit (`Flush`, a frame end) carries on in the
  next slot of its pool and the result sums them. A result is ready once that frame's fence has signalled: ask `IsComplete`
  first, as `PixelCount` throws before that.
- `BlendState.MultiSampleMask` applies to multisampled targets. `RasterizerState.MultiSampleAntiAlias` has no effect: Vulkan has no way
  to draw unsmoothed into a multisampled target, so draw such things into a target of one sample.
- A texture that is a render target reads as black in the passes that draw to it, whatever slot it was left in.
- `VertexBufferBinding.InstanceFrequency` above 1 needs `VK_KHR_vertex_attribute_divisor` (every desktop driver has it); without it the
  draw throws.
- `ClusteredLights.Build` dispatches the light culling: build the frame's lights before its first render pass, or the
  dispatch ends that pass and the next draw starts a new one.
- `SoundEffectInstance.Apply3D` pans (OpenAL); one-shot and loop banks keep their APIs on OpenAL sources.

## Status

Everything builds (engine, Gum, UI, tests, the game and its checks). Nothing has run yet: the first run should use
`CODEX_VULKAN_VALIDATION=1` to turn on the validation layers.
