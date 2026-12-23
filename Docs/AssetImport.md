# Importing assets

Turns source art into the files the engine reads: `Import/` (the library), `Tools/AssetImport/` (the command `codex-import`) and `ASSETS` in the editor (`Docs/Editor.md`).
A project that names no `Sources` imports nothing, and a game references none of this.

| Source | Read by | Becomes |
| --- | --- | --- |
| `.gltf`, `.glb` | the engine's own reader (`Import/GltfReader.cs`) | `.brm` or `.skin` and `.cxanim`, `.material.json`, `.btex`, `.modelinfo.json`, a prefab when split |
| `.obj` with `.mtl` | `Import/ObjReader.cs` | the same, without bones |
| `.fbx`, `.blend`, `.dae` | Blender without a window, which writes a `.glb` | the same |
| `.png`, `.jpg`, `.tga`, `.bmp` | `Import/TextureImporter.cs` | `.btex` |
| `.wav`, `.ogg` | copied, once their first bytes are right | the same file |

## To set a project up

1. Put the source art into a folder of its own outside the content folder, and name it in `codex.project.json`:

   ```json
   {"Name": "Yard", "Content": "Content", "Sources": ["Art"]}
   ```
2. Put `.codex/` into `.gitignore`.
3. Run `dotnet run --project Engine/Tools/AssetImport -c Release -- --project .`, or open the editor.

`Art/Props/crate.glb` becomes `Content/Props/crate.brm`. Images that models use go to one folder, `Content/Textures`, whatever theirs is: a mesh names its textures without a folder. Two images of one name there are refused; give one another `Name`.

| Key of `codex.project.json` | Meaning |
| --- | --- |
| `Content`, `Prefabs` | as for the editor |
| `Sources` | the folders of source art |
| `ImportTextures` | where in the content the textures of models go (`Textures`) |
| `Importers` | built assemblies with importers of the game's own, besides those in `Assemblies` |
| `ImportManifest` | the record of what was made from what (`.codex/import/manifest.json`). Commit it when the imported content is committed: then nobody imports again what has not changed |
| `Blender` | Blender's program. The variable `CODEX_BLENDER` comes before it, `PATH` after it |

## The command

`codex-import [paths] [options]`: `--project P`, `--watch`, `--force`, `--check`, `--clean`, `--list`, `--importers`, `--jobs N`, `--quiet`. Without paths it does every source; a path is a file or folder below the sources (the images of a model among them come along).

- It exits with 0 when all is imported, 1 when something failed or, with `--check`, is out of date or left over, 2 when the call or the project is wrong.
- A source is imported again when its bytes, the settings its importer reads, the importer's version or another file it read (`.bin`, `.mtl`, an image) changed, or a file it made is missing. Times of writing only save the reading.
- What a source becomes is written when all of it is made, and only where it differs. A source that fails leaves its last good files, and is tried again with the next run.
- A file that no import made is not written over without `--force`. Files a source no longer makes are deleted. Those of a source that is gone stay until `--clean`.
- One run at a time: a second waits, so the command and the editor can both watch.

From a game's build, in its `.csproj` (failures become errors of the build):

```xml
<Target Name="ImportAssets" BeforeTargets="Build">
  <Exec Command="dotnet run --project &quot;$(MSBuildProjectDirectory)/Engine/Tools/AssetImport&quot; -c Release -- --project &quot;$(MSBuildProjectDirectory)&quot; --quiet" />
</Target>
```

On a build server run it with `--check` when the content is committed, without when it is not.

## Settings

`crate.glb.import.json` holds the settings of `crate.glb`. An `import.json` holds those of everything in and below its folder, with `Files` for some by their name. The nearest one says, field by field:

```json
{
  "Texture": {"MaxSize": 1024},
  "Files": {
    "*_foliage.png": {"Texture": {"KeepCoverage": 0.5}},
    "raw_*": {"Skip": true}
  }
}
```

| Field | Meaning |
| --- | --- |
| `Skip` | not imported |
| `Name` | the asset's name in place of the file's (in the file's own settings) |
| `Folder` | its folder in the content in place of the source's |

An unknown field is an error, so a misspelt one does not pass unseen.

`Texture`, also for the textures inside models:

| Field | Default | Meaning |
| --- | --- | --- |
| `Use` | `Auto` | `Colour` (sRGB), `Data`, `Mask`, `Normal`, `Single` (one channel), `Radiance` (RGBM). `Auto`: what the model uses it for, else by the last word of its name (`_normal`, `_n`, `_orm`, `_roughness`, `_ao`, ...), else colour |
| `MaxSize` | 0 | the longest side; it is halved until it fits |
| `Mips` | true | smaller levels: colour averaged in linear light, normals as directions |
| `Compress` | true | BC7, with sides resized to powers of two. Off: RGBA8 |
| `Channel` | 1 | which one `Single` keeps, 1 to 4 |
| `FlipGreen` | false | for normal maps with green down (DirectX) |
| `KeepCoverage` | 0 | the alpha a cutout is tested against: smaller levels keep the share that passes |

`Model`:

| Field | Default | Meaning |
| --- | --- | --- |
| `Kind` | `Auto` | `Static`, `Skinned`, `Animation` (skeleton and clips alone). `Auto`: skinned when it has a skin or clips |
| `Scale`, `Up`, `Front` | 1, `Y`, `PlusZ` | the file's unit in metres, its up, and the way it looks once it stands upright. The engine's models look toward -Z and glTF's toward +Z, so by default it is turned half round; `MinusZ` leaves one alone that was modelled for the engine |
| `Split` | false | a `.brm` for each node, and a prefab with all of them in their places |
| `Materials` | true | writes materials and textures. Off: the mesh only names its textures |
| `PackMaps` | false | also makes the relief and detail maps `MaterialMaps` reads |
| `BakeUvTransform` | true | puts `KHR_texture_transform` into the uvs where all maps of a material have the same |
| `Clips`, `ClipRate`, `Loops` | true, 30, none | clips are sampled this often; which of them go round, by name with `*` |
| `RootMotion`, `RootBone` | `None` | what of the hips' motion goes to the clip's root track: `Ground`, `Turn`, `GroundAndTurn`, `Height` (`Docs/Animation.md`) |

## What it writes

- `crate.brm`: all of a model at rest, a surface for each material. The base colour factor and the vertex colours are in the mesh's colours; only the base texture and the cutoff are named in it.
- `guard.skin` (`Rendering/SkinnedModelFile.cs`): the bones' names, then parts of at most 64 bones. `SkinnedModelFile.Read` gives what `SkinnedMeshRenderer` uploads. The skeleton with its clips is `guard.cxanim`; its bones are in the same order.
- `crate_wood.material.json` (`MaterialFile`): factors in linear light, a texture for each map, alpha mode, both sides, unlit. The frame's `MaterialLibrary` draws it (`Docs/Materials.md`), or the game in its own way. A new import writes it anew: change a child of it.

  ```json
  {"Version": 2, "Name": "wood", "BaseColorMap": {"Texture": "Textures/crate_planks.btex"}, "Roughness": 0.8, "NormalMap": {"Texture": "Textures/planks_n.btex"}}
  ```
- `crate.modelinfo.json` (`ModelFile`): the meshes with the material of each surface and their bounds, the animation file and its clips.
- `Prefabs/<folder>/<name>.prefab.json` for a split model. It is made anew with each import: nest it in a prefab of your own to add to it.

```csharp
var model = ModelFile.Load(Path.Combine(content, "Props/crate.modelinfo.json"));
var wood = MaterialFile.Load(content, model.Meshes[0].Materials[0]);
```

## While the game runs

The watch tells a file once it has been left alone for 0.3 s. In development a game shows what an import wrote like this:

```csharp
var watch = new AssetWatch(contentFolder);
watch.AssetChanged += path => AssetReload.Apply(frame, path);   // .brm, .btex and what materials are made of; other files are the game's to read again
world.SetService(watch);                                        // and AssetWatchSystem in the pipeline
```

It is not for a released game: make no `AssetWatch` there. `AssetReload` renews what the frame's `MeshLibrary` and mesh renderer hold. What its `MaterialLibrary` holds is read again too. The terrain's textures, `MaterialMaps` and skinned models stay as they were loaded.

## An importer of the game's own

A public or internal class in an assembly the project names. It comes before the engine's for the same ending:

```csharp
[AssetImporter(".dialogue", Version = 1)]
sealed class DialogueImporter : AssetImporter
{
    public sealed class Options { public string Language { get; set; } = "en"; }
    public override string[] Sections => ["Dialogue"];
    public override void Import(ImportContext context)
    {
        var options = context.Settings.Section<Options>("Dialogue");
        context.Write(context.Asset + ".lines.json", Convert(context.ReadSource(), options));
    }
}
```

- Raise `Version` when it writes something else for the same source.
- Read other files with `context.Read`: then a change in them imports the source again. Fail with an `InvalidDataException` that says what to do.
- One instance serves several threads at once: keep nothing in its fields.

## Limits

- glTF: morph targets, points, lines, cameras and lights are left out with a warning. Draco, meshopt, KTX2 and WebP are refused with the way round them. A vertex follows its four strongest bones. Of a material's extensions only emissive strength, unlit and texture transform are read.
- A mesh has one set of uvs: that of the material's first map. A `.skin` has no vertex colours and no tangents.
- OBJ: groups, polygons as fans (so concave ones come out wrong), colour, emission and normal maps.
- Single channel textures are stored as BC7 too: the engine's Vulkan layer has no BC4.
- FBX needs Blender on the machine that imports. No maintained, freely licensed managed reader exists (the ones on NuGet are abandoned, bind the native Assimp, or are not free), and the format has no public description to write one from. Blender reads `.blend` as well, and only the machine that changes such a file needs it when the manifest is committed.
- The game's own readers of `.btex` must know format 0 (RGBA8) before `Compress: false` is used for a texture they read. `PreparedTexture.Read` does.
