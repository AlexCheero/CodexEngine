# Materials

A material is a file, `name.material.json`, that says how a surface looks. The importers write one for each material of a model (`Docs/AssetImport.md`), the editor makes and changes them, and the stock frame draws with them where a game asks for it. A game that does not ask keeps its picture and its cost.

## Drawing with them

```csharp
var frame = new FrameContext(gpu, effectsFolder, meshFolder) { ... };
frame.Materials = new MaterialLibrary(frame, contentFolder);    // before the first mesh is loaded
frame.Materials.LoadNow();                                      // optional: all textures asked for so far, on a loading screen
```

From then on the stock passes (`Docs/Rendering.md`) draw each surface of a `MeshRef` that has a material with the engine's `Material.cfx`: base colour, metalness and roughness, normals, occlusion, glow, cut out or blended, both sides, in the sun with its shadows and in the local lights with theirs. A surface without a material is drawn as before, in the same frame.

What it mirrors is what the game gives; without any of these it is the frame's own sky (`frame.Sky`) or its plain sky light:

```csharp
frame.Materials.Surroundings = reflections;     // LocalReflections: near probes
frame.Materials.Sky = scattered;                // ScatteredSky, times SkyShare
frame.Materials.Environment = cube;             // of an EnvironmentCube, times EnvironmentGain
```

Textures are read on another thread and uploaded a little each frame (`Budget`; `MostTexture` leaves out larger levels). Until one is there its surface shows the factors alone. A material that is missing or does not read is a magenta check, a missing base colour texture too; the console says which, once. Another map that is missing is left out.

Surfaces of one mesh that share an effect are one instanced draw, whichever stock materials they have: the materials are rows of one buffer and their textures lie in the device's texture table. A material with an effect of its own is a draw of its own. Nothing is allocated per frame once the lists have grown.

### Which material a surface has

The first of these that names one:

1. the entity's `MaterialOverride`: `Slots[i]` for surface `i` (8 of them), then `Material` for all the others;
2. `crate.meshmaterials.json` beside `crate.brm`: chosen by hand, kept through new imports;
3. `crate.modelinfo.json`, as the import found it;
4. none: the texture the mesh itself names.

```json
{"Version": 1, "Materials": ["", "Materials/red_paint.material.json"]}
```

`MaterialTweak` changes an entity's materials without a file: `Color` (over the colour as displayed), `Emissive`, `Roughness` (they multiply), and `Custom`, four numbers for an effect of the material's own. Entities with different tweaks still share a draw. `MeshRef`'s `Tint` and `Opacity` hold too.

### Meshes with bones

The stock frame gathers no skinned meshes: the game's own pass draws them. It gives the renderer the materials before a draw:

```csharp
var materials = frame.Materials.For(Symbol.Of("People/guard.skin"));    // a part of the .skin is a surface
skinned.Wear(frame, materials, MaterialPass.Opaque, frame.View * frame.Jittered, tint, 1, in tweak);
skinned.Draw(...);          // as before; parts without a material by the effect given here
skinned.Wear(frame, materials, MaterialPass.Glass, ...);  skinned.DrawBlended(...);
skinned.Wear(frame, null, default, ...);                  // back to none
```

`MaterialPass.Shadow` goes before the draws into a shadow map.

## The file

Only what differs from a new material is written. Colours are linear; a texture is `{"Texture": "Textures/brick.btex", "Scale": [2, 2], "Offset": [0, 0], "Rotation": 0}`, from the content folder.

```json
{
  "Version": 2,
  "Name": "wet brick",
  "Parent": "Materials/brick.material.json",
  "Roughness": 0.35,
  "Clearcoat": 0.6,
  "NormalMap": null
}
```

| Field | Default | |
| --- | --- | --- |
| `Parent` | | the material it is made from. The file then holds only what is changed; `null` takes a field of the parent away; `Parameters` are taken one by one. Parents may have parents, not in a circle |
| `Shading` | `Lit` | `Lit`, `Unlit`, `Skin` (soft, reddish edge of the light), `Hair` (two bands across the strands), `Glass` (blended, its highlights keep their strength), `Foliage` (lit from behind too) |
| `BaseColor`, `BaseColorMap` | white | the map is display-encoded |
| `Tint` | white | multiplies the displayed colour: for a child in another colour |
| `MeshColors`, `MeshColorBase` | false, white | the mesh's vertex colours multiply the base colour; `MeshColorBase` is what of it they hold already (the import writes both) |
| `Metallic`, `Roughness`, `MetallicRoughnessMap` | 0, 1 | roughness in green, metalness in blue |
| `NormalMap`, `NormalScale` | 1 | green up |
| `OcclusionMap`, `OcclusionStrength` | 1 | red |
| `Emissive`, `EmissiveMap` | 0 | above 1: brighter than white |
| `HeightMap`, `HeightDepth` | 0 m | red, 1 the surface; seen by parallax, 0.1 m at most |
| `FineColorMap`, `FineNormalMap`, `FineStrength` | 1 | a finer pattern over the first; the colour multiplies by twice itself |
| `Clearcoat`, `ClearcoatRoughness` | 0, 0.1 | a layer of lacquer |
| `Scatter` | 0.5 | how far light goes through `Skin` and `Foliage` |
| `ReliefMap`, `DetailMap` | | maps the import packed (`PackMaps`): used in the place of the separate ones and their factors |
| `Alpha`, `AlphaCutoff` | `Opaque`, 0.5 | `Opaque`, `Mask`, `Blend` |
| `DoubleSided` | false | |
| `ReceivesDecals` | true | |
| `CastsShadows` | true | |
| `Shader`, `Parameters` | | an effect of its own, below |

Files of version 1 are read as they looked. `MaterialFile.Load(content, name)` gives a material whole with its parents, `Load(path)` what its file says, `ToText(parent)` the text to write.

## An effect of its own

`Shader` names a compiled effect in the content folder, `Parameters` its values. Put it together of nodes (`Docs/ShaderGraph.md`), or write a `.slang` of this form, compiled to the `.cfx`:

```hlsl
#define MATERIAL_SURFACE LavaSurface
#include "MaterialSurface.inc.slang"
float Speed = 1;                                 // a number or float2 to float4
//! sampler Flow filter=Linear address=Wrap
[[vk::binding(24, 0)]] Sampler2D Flow;           // a texture: bindings 24 to 31 are the effect's

MaterialSurface LavaSurface(MaterialPoint p)
{
    MaterialSurface s = StockMaterial(p);        // the file's own fields; or fill it all in
    s.glow += Flow.Sample(p.uv).rgb * Speed * p.custom.x;
    return s;
}
#include "MaterialPasses.inc.slang"              // the four techniques, light, shadow, fog
```

```json
{"Version": 2, "Name": "lava", "Shader": "Shaders/lava.cfx", "Parameters": {"Speed": 2.5, "Flow": "Textures/flow.btex"}}
```

- The function answers with a `MaterialSurface` (`Rendering/Shaders/MaterialSurface.inc.slang`: colour, alpha, cut, normal, metalness, roughness, occlusion, glow, coat, scatter, shading); the engine lights it. `MaterialPoint` has the place (in the world and in the mesh), the normal, the way to the eye, uv, the mesh's colour, the entity's tweak and place.
- `MATERIAL_CUT` (a function of the point, below 0 where there is nothing) gives the shadow its holes. `MATERIAL_OFFSET` moves vertices in the world, in the picture and the shadow alike; `MATERIAL_MOVE` does too and is told the place in the mesh. The top of `MaterialPasses.inc.slang` has their forms and how to get `Seconds`.
- For meshes with bones the same source compiled with `#define MATERIAL_SKINNED` as `lava.skinned.cfx` beside it. Without it they are drawn by the stock effect.
- Parameters: every number and texture of the effect that the stock effect has not. `library.ParametersOf("Shaders/lava.cfx")` lists them with their defaults. In the file: a number, 2 to 4 numbers in brackets, `true`/`false`, or a texture's file.
- It is compiled like any other effect of the game, with the engine's `Rendering/Shaders` and `Framework/Shaders` as include folders (`ShaderSource` items, `CompileShaders.targets`), into the content folder.

## While it runs

`AssetReload.Apply(frame, path)` (`Docs/AssetImport.md`, "While the game runs") takes in changed materials and those made from them, textures, `.cfx` files and which materials a mesh has. `library.Set(name, text)` shows a text that is not saved, `Set(name, null)` the file again.

## The editor

`MATERIALS` (I): `Docs/Editor.md`, "The materials". `GRAPHS` (G) makes effects of nodes: `Docs/ShaderGraph.md`.

## A game with a lit effect of its own

Nothing here changes one: its passes and effects draw as they did, and `frame.Materials` stays null. To take material files later, in steps that can each be shipped:

1. **The values from the files.** Read `MeshMaterials.Of(content, mesh)` and `MaterialFile.Load(content, name)` where the game now looks its constants up, and hand its effect the same numbers. GTA-Like keeps metalness, depth and which maps for each colour texture in `Content/Materials/materials.json`: a script can write a `.material.json` for each entry, with the relief and detail textures as `ReliefMap` and `DetailMap`, which are the packing `MaterialMaps` has. MassFrontier has classes found by a pattern in the texture's name: a parent material for each class, a child for each texture with its `BaseColorMap`, its smoothness as `Roughness` = 1 - smoothness.
2. **A `.meshmaterials.json`** for each mesh, by the texture its surfaces name. From here the editor shows and edits the same looks.
3. **The effect.** Either the stock one, or the game's special surface (dents, wetness, team colours) as an effect of the material's own by the contract above, with per-entity numbers in `MaterialTweak.Custom`. Where the game draws in passes of its own, a `new MaterialDraws()` does what the stock passes do: `Begin(frame, pass, viewProjection)`, `Add(item)` for each `DrawItem`, `End()`.

A game that has a class named `MaterialLibrary` keeps it: inside its own namespace that one is meant.

## Limits

- It needs the device's texture table. Without it `Supported` is false, that is said once, and meshes are drawn as without materials.
- What is seen through casts no shadow, receives no decals, and is sorted by entity, not by triangle.
- Which surface is which is kept for a mesh loaded as one geometry with its materials on (`KeepSurfaces`). Batches merged of several have no materials.
- Scenery of baked cells (`SceneCells`) has its meshes' own materials. The stock bake therefore leaves an entity with a `MaterialOverride` or `MaterialTweak` out of the scenery and spawns it. A game that gives the bake its own list of copied components has to put these two into it.
- Texture parameters of an effect are bound one by one: each such material is a draw of its own.
- `ReceivesDecals` matters only where the frame has decals (`FrameExtras.Decals`).
- There is no material layering, tessellation, refraction or anisotropy but `Hair`'s.
