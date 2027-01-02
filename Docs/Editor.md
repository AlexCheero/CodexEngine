# Entity trees, prefabs and the editor

## The tree (CodexECS, `EcsWorld.Hierarchy.cs`)

There is one kind of child. `world.SetParent(child, parent)` makes one, `world.Detach(child)` undoes it, `world.ChildrenOf(id)` walks them in order,
`world.DescendantsOf(id)` walks everything below (parents first), and `ParentOf`, `RootOf`, `ChildCount` and `IsWithin` answer the rest. Deleting an
entity deletes what is below it. Walking allocates nothing.

The links are a component, `Hierarchy`: the parent, the first and last child, the neighbours. It is unmanaged, so a game may capture
it, roll it back and hash it like any other (`[SimulationState]` on an engine component: register it with `SimulationRegistry.Register<Hierarchy>()`).

Where children lie decides how fast they are to walk. Component arrays are indexed by the entity's slot, so children with consecutive slots
are read from consecutive memory. `CreateConsecutive` makes such entities, and a prefab's children are made with it. A child attached later is
a link to wherever its slot is; nothing else about it differs.

A component that holds a list object (`MultipleComponents<T>`) cannot be simulation state: a capture copies the component's bytes, so the snapshot and the live world
would share one list, and rolling back would give back the changed list. Links between entities keep the data in the components.

## Prefabs (`Runtime/Entities`)

A prefab is a tree of entities with components, in `<key>.prefab.json`:

```json
{
  "Version": 1,
  "Nodes": [
    {"Id": 1, "Components": {"Name": {"Value": "cart"}, "LocalTransform": {}, "MeshRef": {"Mesh": "Props/cart.brm"}}},
    {"Id": 2, "Parent": "1", "Prefab": "Props/lantern", "Components": {"LocalTransform": {"Position": [0, 1.2, 0]}}, "Inside": {"3": {"Components": {"Glow": {"Radius": 4}}}}}
  ]
}
```

- Everything about an entity is in its components, name and transform too. `Parent` is the place in the tree. Fields left out have the component's default.
- `Prefab` nests another one. `Components` then holds only the fields changed on its root, `Removed` the components taken off it, `Inside` the same for entities further in, by path. `"Removed": ["*"]` in `Inside` leaves that entity out, with all below it.
- A change in `Inside` for an entity the nested prefab no longer has does nothing. The editor keeps it in the file and lists it (in a scene under `LOST OVERRIDES`).
- Which components there are: every public unmanaged `IComponent` struct in the assemblies given to `ComponentCatalog`, by type name. Nothing is registered by hand.
  `[NotAuthored]` leaves one out. `Entity` fields are not saved.
- `PrefabLibrary.Get(key)` keeps each prefab as live entities in `library.World`, read with the same `Get` and `ChildrenOf` as any. `Spawn(world, key)` copies it into a game's world;
  each copy has `FromPrefab`, the entity it came from. An entity with `PrefabOnly`, and what is below it, is not copied: for data every copy shares.
  A game can also say which component types are copied at all (`PrefabLibrary`'s `copied`: its live state, say); then an entity with none of them is not made. `Prefab.Give` adds a component
  every copy starts with, worked out when the game loads the prefab; `Prefab.Spawn(world, root)` makes the copy on an entity that is there already, `Prefab.Complete(world, id)` gives one only the components it lacks.
- `Transforms` (`Runtime/Entities/Transforms.cs`) keeps `WorldTransform`s current. `Transforms.Set(world, id, local)` moves an entity in its parent's space and tags it with `TransformMoved`;
  `TransformSystem`, listed in `LateFixedUpdate` (and `LateUpdate` when a frame moves things too), works out the tree below each tagged one and takes the tags off. With nothing tagged it is not ticked. It makes the order mark `TransformsCurrent`: a system that reads places states `Order().Needs<TransformsCurrent>()`.
  - A driven root has no `LocalTransform`: the game writes its `WorldTransform` from its own pose components and calls `Transforms.Touch(world, id)`; its children follow.
  - A `WorldTransform` is worked out, not simulation state. After a rollback the game writes its driven roots' places and calls `Transforms.TouchAll(world)`.
  - `SetParent` leaves the transforms as they are, so the entity moves with its new parent: call `Touch` after it. `Transforms.SetParentKeepingPlace(world, child, parent)` leaves it where it stands.
  - A spawned copy has its prefab's `WorldTransform`s: give its root a place with `Set` (or write it and `Touch`).
  - `Transforms.Update(world, root)` and `UpdateBelow(world, root)` do a tree at once, where waiting for the system will not do.

Fields are refined with `[Tooltip]`, `[Range]`, `[Degrees]` (kept in radians), `[AssetPath(".brm")]` (on a `Symbol`; an empty ending for a folder) and, drawn in the view with grips to drag on the selected entity, `[Sphere]` (a radius) and `[Box]` (a `Vector3` of half extents). `[Path]` on a component makes the entity's children the points of a line, in their order: each is moved as any entity, Shift+click in the view adds one at the end. They come from the attribute alone, in prefabs and scenes. Ctrl on a grip: steps of 10 cm.

## The editor (`Editor/`, CodexEditor.exe)

It references the engine only. What it knows of a game is the game's `codex.project.json`:

| Key | Meaning |
| --- | --- |
| `Name` | the window's title |
| `Assemblies` | built assemblies with the game's components, systems and pipelines |
| `Build` | the project that makes them, built by the launcher into `.codex/game` |
| `Content`, `Prefabs`, `Particles`, `Scenes` | the folders (default `Content`, `Content/Prefabs`, `Content/Particles`, `Content/Scenes`) |
| `Ui` | the Gum project (`UI/Game.gumx`) the layouts are edited in; without it the first `.gumx` under `Content` |
| `Textures` | texture folders besides the `Textures` folder next to a mesh's own |
| `Sources`, `ImportTextures`, `Importers`, `ImportManifest`, `Blender` | what is imported and how (`Docs/AssetImport.md`) |
| `Bake` | the command `BAKE` runs, in the project's folder: `"dotnet run --project Tools/Bake -- {scene}"`. None: the stock bake |
| `Far` | the far levels the stock bake makes when its command line has no `--far`: `[8, 30]`, the smallest radius in each, in metres. None: no far cells |
| `Play` | the command `PLAY` and `PLAY HERE` start the game with: `"bin/Game.exe --map \"{scene}\" --at {at}"` |
| `Rebuild`, `Watch` | the commands that build it for a restart with its state kept, and that run it under `dotnet watch` (`Docs/PlayInEditor.md`) |
| `EditorAssemblies`, `BuildEditor` | assemblies with extensions of the editor, and the project that makes them ("Extensions" below) |
| `Export` | how the game is packed for players (`Docs/Export.md`) |

### The launcher

`CodexLauncher.exe` opens any project from a window. `Launcher.cmd` in the engine's folder builds it into `Launcher/` and starts it; after that start
`Launcher/CodexLauncher.exe` itself, or a shortcut to it. It has to stay in the engine's folder. Run `Launcher.cmd` again when the launcher changed.

- `ADD A PROJECT` asks for a game's folder, the one with `codex.project.json`. The list is this user's (`%LOCALAPPDATA%/CodexEngine/projects.json`); the
  games of `codex games` (`Docs/GameLayout.md`) are on it by themselves.
- `OPEN IN THE EDITOR` gets the game's engine when it was cloned without its submodule, and then does what `Tools/EditProject.ps1` does: builds the game's components and the editor, then opens it. What the build says is below.
- `OPEN WITHOUT BUILDING` opens the editor as it was last built.
- A game is opened with its own engine: the checkout it is linked to, else the one its `Directory.Build.props` names, else its `Engine` folder. A game that names none gets the
  launcher's.
- The editors go on when the launcher is closed; a build is stopped.
- One launcher opens games of any engine version from this one on. For that, every engine keeps: `Tools/EditProject.ps1 -Project <root> -NoOpen`, which exits with
  0 only when all was built; the editor at `<root>/.codex/editor/CodexEditor.exe`; and its option `--project <root>`. New options may be added.

Artists use `CodexHub` instead, which needs no engine and builds nothing (`Docs/Artists.md`).

### What is got by itself

Nothing has to be installed beforehand. What is missing is got when it is first needed, once for a PC; Windows asks for permission for the two that are installed.

| | When | Where |
| --- | --- | --- |
| .NET 10 SDK, a pinned version | the scripts, `PLAY`, `BUILD`, `WATCH`, a `Bake` with `dotnet`, `EXPORT` | `%LOCALAPPDATA%/CodexEngine/tools`, for all engines and games of this user; delete the folder to be rid of it |
| Microsoft's Visual C++ runtime | the scripts, `CodexHub` | installed |
| Git with Git LFS | `CodexHub`, the launcher when it gets an engine | installed |

An SDK that is there is used instead: the one `DOTNET_ROOT` names, on PATH, in Program Files, or in an engine's `.tools`. `Tools/FindDotNet.ps1` does it for scripts,
`CodexEngine.Export.DotNetSdk` for programs. On Linux nothing is downloaded.

### To set a game up


1. Write `codex.project.json` in its root, with `Assemblies` naming `.codex/game/<assembly>.dll`.
2. Put `.codex/` into its `.gitignore`.
3. Add it in the launcher, or run `Tools/EditProject.ps1 -Project <root>` (`-DotNet <dotnet.exe>` for a particular SDK; with none on PATH it downloads one). It builds both and opens the editor.
   `-Publish Editor` makes a self-contained editor in `<root>/Editor` instead, opened by its `CodexEditor.exe`: it takes the project in the folders above it. Put that folder into `.gitignore` too.
   It does not follow later changes: publish it again when the engine or the game's components changed.

The editor runs the game's assembly on its own copy of the engine. When that copy lacks types the assembly uses, because one of the two is of another version,
the editor does not open: it says which type is missing and the command that builds both again (`Editor/EngineCheck.cs`), in a message box when it was started by a double click.

On the left are the prefabs, and under them the open one's entities; in the middle the 3D view; on the right every component of the selected entity.

The view is drawn by the engine's stock frame (`README.md`, `StockFrame`) over a world of the view's own (`Editor/EntityPicture.cs`): every `MeshRef` with its tint and opacity, a fixed sun with shadows (a scene's own `SunLight` instead, when it has one), and occlusion (not in `FLAT`). Nothing of it is added to the prefab. A game's own materials and lights are not in it.

- Add a component with ADD COMPONENT, take one off with its x. A change on an entity of a nested prefab is kept in the open file only and shows in amber; right click the component's title to go back.
- The `c` in a component's title copies its values; on any entity, of any open prefab, `v` then pastes them over the same component, or `PASTE <component>` adds it.
- `+ ENTITY`, `+ PREFAB` (then click one in the list), `COPY` (Ctrl+D), `DELETE` (Del). Drag an entity in the tree onto another to hang it there; it stays where it is in the view.
- Left click picks. Handles: `MOVE` (W) arrows and squares, `TURN` (E) a ring round each axis, `SIZE` (R) one handle, as a transform has one scale.
  Ctrl while dragging: whole centimetres, steps of 5 degrees, tenths of the size.
  `LOCAL` (X) lays the arrows and rings along the entity's own axes instead of the prefab's (the last one picked, with several); Ctrl then steps the way moved, not the place. Arrow keys, Page Up and Page Down nudge by 5 mm (Shift 1 mm, Ctrl 5 cm).
  Alt+click puts the entity on the surface under the mouse.
- Ctrl+click, in the tree or the view, picks several or lets one go. Moving, turning (about the last one picked), size, `COPY`, `DELETE` and pasting a component then go for all of them;
  the inspector shows and changes the last one picked. An entity below another picked one goes along with it once.
  Dragging one of them in the tree hangs all of them under the new parent, each staying where it is in the view; not under one of themselves or what is below it.
- Right drag turns the view, the middle button slides it, F frames what is selected, Shift+F all. 1 to 4 look from the front, the side, the top and the back, 5 is `FLAT`, 7 the plan: straight down, flat.
- `MAKE IT A PREFAB`: the selected entity and all below it become a prefab file by the name in the box under the search, nested here in their place. Place and turn stay here, its root is at its own origin.
  The file is written at once and undo leaves it. When other prefabs change entities below the one selected, they are listed and it asks for a second click: those changes would be lost.
- Ctrl+S saves, Ctrl+Z and Ctrl+Y undo and redo. Changes not saved when the window closes are taken up at the next start (`.codex/unsaved`).

The prefab files, with the box under the search for the name (`Folder/name`; with the box empty, the button fills in a first guess to change). Undo does not cover these:

- `NEW`: an empty prefab, written with SAVE. `COPY`: a file like the open prefab, unsaved changes included, written at once.
- `RENAME`: the open prefab gets the name, in every prefab and scene that nests it or is made from it too, open ones and their undo steps included. Only the key changes in those files. The `Name` component stays.
- `DELETE`: refused while other prefabs or scenes use it; they are listed above the others, to open. Otherwise a second click deletes it; the file goes to `.codex/deleted`.
- The editor knows prefab and scene files only. A game's data, tools and code may name prefab keys too: search the project for the old key after renaming, and before deleting.

- The entities that came with a nested prefab are moved or deleted in that prefab, not here.

The picture is the engine's stock frame. It shows the meshes' materials and the `LocalLight`s; of those that ask for shadows (`CastsShadows`) the eight that matter most in the view have them. `LIGHTS` and `MATERIAL` over the view leave them out, in prefabs and scenes. `FLAT` is the view without perspective.

Under a `MeshRef`, `MATERIALS OF ITS SURFACES` lists what each surface of the mesh has. Open one and choose another: `HERE` for this entity (its `MaterialOverride`, with undo), `THE MESH` for the mesh wherever it is, written at once into `<mesh>.meshmaterials.json` and not undone by Ctrl+Z. `EDIT IT` opens the material.

`--open <key>`, `--select <name>` and `--capture f.png` open a prefab, pick an entity and take a picture of the window.
Meshes are `.brm`, textures `.btex` or `.png`. The editor does not run a game's systems.

### The scenes

`SCENES` (N) shows the project's scenes (`README.md`, "Scenes") in place of the prefabs; N again goes back. `--scene [name]` starts there (`--scene a,b`: a open with b beside it), `--at x,y,z[,yaw,pitch]` (degrees) says where the view stands, and
`--select` and `--capture` work as for prefabs. What is said above of entities, handles, the inspector, copying, picking several, undo and `MAKE IT A PREFAB` holds here too. Different is:

- Left: the scenes, with `NEW` (by the name in the box; `Folder/name` too), then the open one's entities under the file each is kept in: `scene`, `cells/x_z`, `layers/name`. A file with unsaved changes is amber. Nested prefabs start folded.
- Which file an entity is in follows from its place and its `SceneLayer`; moving it across a cell's border moves it to the other file, with its id. `SceneGrid` on the root gives the cells their size; their borders are drawn: blue loaded, grey not loaded, amber with changes not saved, red when the file could not be read.
- `scene.json` and the layers are always loaded. Without a cell size so is everything; with one, only the cells near the view are ("Cells, layers and looking for things").
- `+ PREFAB` opens the palette ("Placing"). `+ ENTITY` puts the new one beside the selected one, at the point the middle of the view looks at.
- A click takes the whole prefab; clicking it again goes to the entity inside it. Arrow keys, Page Up and Page Down nudge by 10 cm (Shift 1 cm, Ctrl 1 m).
- The right button held: the mouse looks round and W A S D, Q and E fly; the wheel then changes the speed (0.5 to 128 m/s) and Shift makes it four times that. With the button up those keys are the handles' again. The wheel alone goes nearer, the middle button slides.
- A `Camera` is drawn as the outline of what it sees, a `SunLight` as an arrow the way it shines. `THROUGH` shows the selected camera's view until Esc.
- SAVE writes the files that changed, and only those. When one of them changed on disk since it was read, none is written and it is named; SAVE again overwrites it, `RELOAD` reads it anew.
- Changes not saved when the window closes are taken up at the next start (`.codex/unsaved-scenes/<scene>`).
- `T` or `TERRAIN`: the brushes for the ground ("The terrain").
- There is no button to rename or delete a scene: it is a folder, do it there.

#### Several scenes together

Each scene stays a scene of its own, with its files, layers, terrain, undo steps and bake; together they are only shown. (A large world is one scene cut into cells, not a scene for each cell.)

1. Ctrl+click on a scene in the list shows it beside the open one, where its own places say; Ctrl+click again, or `PUT AWAY`, takes it out of the view. What is not saved of it stays, marked in the list. A plain click on a scene that is not shown opens it in place of all that are.
2. `TOGETHER`, over the list, names the scenes shown. The lit one is open: the keys, undo, the panels, the brushes, `SAVE`, `BAKE` and `PLAY HERE` are its. A click on another's name, or in the view on a mesh of it, opens that one; the view stays where it is.
3. `MOVE HERE` beside another scene moves what is selected there, to stand where it stood. It gets ids of that scene. It is a step to undo in each of the two.
4. `SAVE ALL` (Ctrl+Shift+S) saves every scene with changes. One that changed on disk is named and left for a `SAVE` of its own.

Cells of all shown scenes load near the view; the borders of those beside are darker. What is placed stands on meshes and terrain of any of them, but a `GroundSnap` and the brushes know the open scene's terrain only. The markers of entities without a mesh are the open scene's. The sun is the open scene's, or else the first one's that has one. Two scenes that name the same terrain show it once; change it in one of them only.

#### Cells, layers and looking for things

- Cells within `REACH` metres (300) of the view or of what it looks at are read on other threads and appear one a frame. Those farther away go again, but not one with changes not saved or with something selected. `LOAD ALL` takes them all at once. Their sections in the list are folded until opened or until something in them is clicked in the view.
- **Far view.** Beyond the loaded cells the editor shows the far cells of the scene's stock bake: only to look at, nothing in them can be clicked. To have them:
  1. Name the levels in `codex.project.json` (`"Far": [8, 30]`), or bake with `CodexEditor.exe --bake <scene> --far 8,30`. A project with a `Bake` of its own needs that command beside it: the editor looks into `Baked/Scenes/<scene>` under the content folder.
  2. Open the scene. A bake made while it is open is taken up within two seconds.
  3. `FAR VIEW` beside `REACH` switches it off and on. It is kept with `REACH`.

  A piece disappears from the far view as soon as the file it was baked from is loaded, hidden with its layer, or gone; a tile of the far ground as soon as the scene's own is loaded. Far cells that were made from other files than there are now, or over something not saved, are amber, with an amber border, and counted in the corner: `BAKE`. The files are compared every five seconds on another thread (the scene's files, the prefabs nested in them, the ground's tiles), what is not saved at once. A bake made before this was recorded, or by a game's own tool, is shown as of unknown age.
- Undo loads the cells its step was in. A new `CellSize` loads all of them, and everything stays loaded until it is saved.
- `LAYERS` lists each layer with `SHOWN`/`HIDDEN` and `FREE`/`LOCKED`. A locked one is seen but not clicked on, and nothing changes it. Both, and `REACH`, are how the editor shows the scene: they are kept in `.codex/view/scenes/`, not in the scene.
- A click on a layer's name, or a name typed in the box, makes it the one new entities go to. `MOVE TO LAYER` puts the selected ones there, whole with the prefab they are part of; with an empty box it takes them out of their layer.
- `FIND` looks through all the scene's files, loaded or not, with what is not saved: by name, prefab or id, by a component (the start of its name will do), or both. What a nested prefab brings with it counts. A click on one found loads its cell and goes there; `SELECT THEM` selects all and loads their cells.

#### Generated layers

A layer that a tool writes, not a hand:

1. The tool writes `layers/<name>.scene.json` with `"Generated": true` beside `"Version"`. Each entity has the scene's root as its `Parent`, or another one of the file, and the same `Id` for the same thing on every run. The ids are the scene's: give the tool a range of its own (from 1000000 on, say). They may be above `NextId`.
2. In the editor the layer is seen and selected, and nothing changes it or is put in it; `SAVE` never writes the file. After another run of the tool, `RELOAD`.
3. `OVERRIDE HERE`, beside the layer's name or over a selected entity's components, lets it be changed. `scene.json` then nests the layer's file as a prefab (an entity with `"Prefab": "layers/<name>.scene.json"`) and keeps what is changed in `Inside` and what is deleted in `Removed`. The file is still the tool's, and entities nobody changed follow it. Stable ids stay as they were.
4. `DELETED` lists the layer's entities deleted here, to put back. `AS GENERATED` gives up all changes to the layer. Right click on an amber component gives up one.
5. When a run leaves out an entity that was changed here, the change is listed under `LOST OVERRIDES`. It stays in `scene.json`, and works again when the entity is back, until `LET GO`. Until then a bake calls it an error.

A large layer can be cut into the scene's cells, so that only the part near the view is loaded: the tool writes `layers/<name>/<x>_<z>.scene.json` for each cell, every one with `"Generated": true`, and no `layers/<name>.scene.json`. `LAYERS` shows it once, and hides and locks it whole. It is overridden a cell at a time: select a thing of it, then `OVERRIDE HERE`. That part is then always loaded, and has its own `DELETED` and `AS GENERATED`. An entity the tool moves to another cell loses its changes (`LOST OVERRIDES`).

Not possible in an overridden layer: copying its entities, hanging others under them, moving the layer as a whole. `GroundSnap` entities of a layer that is not overridden do not follow the terrain brushes: the tool puts them on the new ground.

#### Placing

1. `+ PREFAB`: the palette. Click a prefab to take it into the hand. `NAMES` is a tree of the folders with the ten used last on top; `PICTURES` has the folders, and a picture of each prefab in the one clicked (clicked again: all; at first those used last). The search takes several words in any order, and shows how many are left.
2. Click in the view: one stands on the ground or mesh under the mouse (with neither, at height 0), with a `GroundSnap`. Drag: a row, one every `GAP` metres, all one step to undo.
3. Ctrl held: on the crossings of a grid `GRID` metres wide (1). `TURN`, or [ and ] (15 degrees, with Shift 1), turns it; `RANDOM` turns each another way.
4. Esc puts it out of the hand, Esc again closes the palette.

`SYM` in the top bar is the brushes' symmetry ("The terrain"), and holds for entities too: mirrored in X, in Z, in both, or turned about the origin. What is placed, moved, turned, sized, copied, deleted or given another transform in the inspector is so at its images as well, also in cells not loaded.
An image has a `SymmetryOf` that names the first of its group. It is turned as a mirror shows it, not itself mirrored. One moved away by itself (with symmetry off) no longer follows; moved back to within 5 cm, it does. Heights are not mirrored: each stands on its own ground. `+ ENTITY` makes images too; other components changed in the inspector are not copied to them.

#### Baking and playing

- `BAKE`, beside `NEW`, runs the project's `Bake` with `{scene}` (the scene's name) and `{at}` (where the view stands, as `--at` takes it: x,y,z,yaw,pitch) filled in, on the files as they are saved. Its output shows over the foot of the view, `x` stops it and then closes the panel. It went well when it ends with 0; the terrain's layers marked `"Derived": true` are then read again.
- A project without a `Bake` gets the stock one, `--bake`: cells for the engine's `SceneCells` in `Baked/Scenes/<scene>` under the content folder, as large as the scene's source cells. What is wrong with the scene is listed by entity, and then nothing is written. `Far` in `codex.project.json`, or `--far 8,30` on the command line, adds coarser cells for far away (`README.md`, "The bake and the run-time cells"); a bake with neither takes them away again.
- `BAKED CELLS` beside `LOAD ALL` draws the borders of the cells the stock bake made, in violet.
- `PLAY HERE` saves, bakes and, when that went well, starts `Play`. A game that is running is ended first. It runs on when the editor closes.
- The game started, its buttons at the foot of the window (`PLAY`, `PAUSE`, `STEP`, `STOP`), its entities (`LIVE`, F7) and what its frames take (`PROFILER`, F8): `Docs/PlayInEditor.md`.
- To see a change in a game that is already running, the game calls `SceneCells.Watch()` (`README.md`, "The bake and the run-time cells"); then `SAVE` and `BAKE` are enough.

The editor knows nothing of what a bake writes. The command is run by `Editor/ProjectCommand.cs`.

The work is in `Editor/SceneLoading.cs` (cells, layers, generated ones), `FarView.cs` (the far cells), `SceneFinder.cs` and `ScenePlacing.cs` (placing, images), none of which needs a window; `ScenePanels.cs`, `PlacingTools.cs` and `FieldShapes.cs` are the mouse and the panels.

### The terrain

`TERRAIN` (T) gives the mouse in a scene's view to a brush, and the panel on the right to the terrain the scene names with a `TerrainRef`; T again goes back to the entities. The ground is drawn, stood on and clicked in both modes, and `ALL` frames it.

In a scene cut into cells the tiles come and go with the view as the cells do, within `REACH`, read on other threads. A tile with changes not saved stays. Everything works on tiles that are not loaded, too: a brush over their border, its symmetric images, undo and redo, `GroundSnap` and placing load what they touch first; `EXPORT`, `IMPORT` and `FIT DIAGONALS` go over the whole terrain. A tile that cannot be read refuses the stroke or the step, and says why: nothing is done in part. A click beyond the loaded tiles is on the far view's ground, and loads the tile. In a scene without cells all tiles are loaded.

To make a map's ground from nothing:

1. `NEW` scene, T. Give the size (the whole's side in metres), the spacing (metres from height to height) and the cells of a tile's side, then `NEW TERRAIN`: flat ground at height 0 with its middle at the origin, with the layers `Hole` and `Diagonal` and finer ground allowed (below). It is named on the scene's root and written with `SAVE` into the scene's `terrain` folder. Heights reach from -200 m to 455 m in steps of a centimetre.
2. Under `LEVELS` add the heights plateaus lie on. They are `"Levels"` in `terrain.json`.
3. Choose the symmetry with `SYM` in the top bar: off, mirrored in X, in Z, in both, or turned about the origin (how often: `TURNS` beside it). Every brush then works at all images at once, to the same numbers.
4. Shape it with the brushes, `SAVE`.

The brushes; `SIZE`, `PUSH` (strength) and `SOFT` (the share of the size over which it fades out) are in the top bar, `[` and `]` change the size:

| Brush | What a drag does |
| --- | --- |
| `RAISE`, `LOWER` | lifts or digs; the strength is in metres a second |
| `SMOOTH` | evens out |
| `FLATTEN`, `HEIGHT` | brings the ground to the height under the first click, or to the one given |
| `NOISE` | hills and hollows as long as it is held; how far apart is given on the right, `OTHER HILLS` takes another pattern |
| `STAMP` | one click lays a picture down, white as high as the strength in metres. Load it under `PICTURE` with `AS STAMP` |
| `PLATEAU` | snaps to the level chosen, or to the nearest |
| `RAMP` | two clicks, an even slope between them, twice the size wide. Begin and end on the ground it is to join: the heights are those under the clicks |
| `CLIFF` | steepens what lies between two levels |
| `MATERIAL` | paints the material chosen. A tile takes four; a fifth is refused with a message until one of them is painted away |
| `LAYER` | paints a value of the layer chosen, with the layer shown as colours. A layer with `"Derived": true` is shown, not painted |
| `PLAIN` | takes finer ground away again, down to the coarse samples under it |

- Materials: `+ MATERIAL` adds one by its name and its picture's path under the content. Its normal map (`"Normal"`) and the metres one repeat covers (`"Scale"`, 4) are set in `terrain.json`, as layers are; `RELOAD` reads them.
- `PICTURE`: `EXPORT` writes the whole terrain as one 16-bit grey PNG, `IMPORT` gives it the heights of one of the same size in samples.
- **Finer ground.** `FINE` lets every brush that shapes the ground work on samples 2, 4 or 8 times as close together. Only the blocks of 8 x 8 cells it changes get them (about four times as many triangles for a split of 2, 16 for 4, 64 for 8). The coarse brushes (`FINE` off) carry the fine ground along. The brush reaches 160 fine samples at most. Needs `"Detail": 2`, `4` or `8` in `terrain.json`, which has to divide the spacing into whole millimetres.
- **Holes.** With `LAYER`, paint the layer with `"Shape": "Holes"`: `Covered` (3) leaves the ground undrawn where a mesh of your own lies on it, a road, and it is still there to stand on; `Open` (12) takes it out altogether: a cellar, a tunnel's mouth. 1 and 2, 4 and 8 are the two triangles of a cell alone. Brushes work over holes too, to close them again.
- **Diagonals.** A square of the ground is two triangles, and on a ridge or in a ditch it matters along which diagonal they meet. `FIT DIAGONALS`, under `LAYERS`, chooses for every square; by hand, paint the layer with `"Shape": "Diagonals"` (1: the other way than the terrain's own). Fit again after larger changes to the heights.
- To give a terrain made earlier these, add to its `terrain.json`: `"Detail": 4`, and under `"Layers"` `{"Name": "Hole", "Cell": <Spacing>, "Shape": "Holes", "Values": {"Covered": 3, "Open": 12}}` and `{"Name": "Diagonal", "Cell": <Spacing>, "Shape": "Diagonals", "Values": {"Other": 1}}`; then `RELOAD`.
- A stroke is one step of undo, among those of the entities. It keeps the rectangles that changed.
- Entities with a `GroundSnap` where the ground changed are put back on it when the stroke ends, in the same step.
- `SAVE` writes the tiles that changed. A file of the folder that changed outside is named first, as with a scene's. `RELOAD` reads the folder again, and undo brings back what was here. Tiles not saved when the window closes wait with the scene.

#### Hand edits over generated ground

For ground that a tool makes and that is changed by hand as well. The edits are kept apart, in `hand/` in the terrain's folder, and the tool can write new ground under them (`Docs/Scenes-and-level-editor.md`, 5.5).

1. `HAND EDITS`, `KEEP THEM APART` (or `--hand <scene> --answer start`). The ground as it is in its files counts as generated from then on. Do this before the first edit; the tool can begin the layer itself and tell earlier edits from its own ground.
2. Use the brushes as before. `SAVE` writes only what differs from the generated ground.
3. Run the tool, `RELOAD`. Edits over ground that is another now are listed under `HAND EDITS`, by tile. They stand as they were made until you say; a click goes there.
4. For the chosen tile or for all: `KEEP` (as made by hand), `CARRY` (heights go up and down with the ground below them) or `DROP` (as generated). It is written at once. Undo brings the old ground back as a change to save.
5. `FOLD INTO THE GROUND`, when the ground is generated no more: the edits become the ground itself. Not undone.

On the command line, with no window: `--hand <scene>` lists them, `--answer keep|carry|drop [--tiles 3_-2,3_-1]` answers, `--answer drop --all` takes every edit in the tiles, `--answer fold` folds. It ends with 2 while some wait.

#### Large scenes: limits, and what was never measured

- `IMPORT`, `FIT DIAGONALS` and `EXPORT` read the whole terrain and stop the editor while they run. A large brush, or its image far away, waits for the tiles it needs.
- An undo past a `RELOAD` reads tiles that were not loaded then as their files are now. Where edges no longer meet, the tile is named; `RELOAD` again.
- After `KEEP`, `CARRY` or `DROP`, entities with a `GroundSnap` are not put back on the ground; the bake names those that float.
- Not verified: whether the editor stays fluent with a whole city open (39 x 26 cells of 192 m, about 158,000 props). To check: bake it with `--far 8,30`, open it with `REACH` 300, 600 and 1000, fly across it, stroke over a tile's border, undo far away. Watch the frame's time, the memory, and the hitch when a cell comes; then once with `FAR VIEW` off, to see what it costs. `LOAD ALL` is not meant for a scene of that size.

The work is in `Editor/TerrainStroke.cs` (brushes), `TerrainStep.cs` (undo), `TerrainDocument.cs` and `TerrainLoading.cs` (files, tiles by view, the hand layer) and `Symmetry.cs`, none of which needs a window; `TerrainTools.cs` is the mouse and the panel.

### The particle effects

`PARTICLES` (O) shows the game's particle effects in place of the prefabs, to edit as they play; O again goes back. `--particles [Folder/effect]`
starts there. `Docs/Particles.md` has the rest: the files, the fields, checking and picturing effects from the command line.

### The materials

`MATERIALS` (I) shows the project's materials in place of the prefabs; I again goes back. `--material [Folder/name]` starts there, with `--capture f.png` for a picture. What the fields mean is in `Docs/Materials.md`.

- Left: the search, `NEW`, `COPY`, `CHILD` (a material made from the open one, which holds only what is changed in it) and `DELETE` by the name in the box, from the content folder; then the files. `DELETE` refuses while a file names the material, and moves its file into `.codex/deleted`.
- Middle: the material on a sphere, a cube, a plane or any mesh of the project (chosen at the lower left), in the stock frame. The left button turns the sun, `LAMP` (K) adds a white lamp with a shadow by the camera. A mesh that has the material on some surface is shown with its others as they are.
- Right: every field. Amber: other than the parent, or than a new material. A right click puts one back. A map opens to its file, scale, shift and turn, and small pictures of the content folder's `.btex` textures. `AN EFFECT OF ITS OWN` lists the compiled effects of the content folder and the parameters of the one chosen.
- `USED BY` looks through the materials, meshes, prefabs and scenes on disk. A click opens a material or prefab, or shows the material on that mesh. Names in the game's code are not seen.
- A change shows at once. `SAVE` (Ctrl+S) writes the file, and the prefabs and scenes shown take it over. What is not saved when the window closes is taken up at the next start (`.codex/unsaved-materials`).
- A material an import made says so: change a `CHILD` of it, the next import writes the file anew.

### The shader graphs

`GRAPHS` (G) shows the project's shader graphs in place of the prefabs; G again goes back. `--graph [Folder/name]` starts there, with `--capture f.png` for a picture. The nodes, the file and the build are in `Docs/ShaderGraph.md`.

- Left: the search, `NEW`, `SUBGRAPH`, `COPY` and `DELETE` by the name in the box, the files; under them the open graph's parameters (`+` adds one). `DELETE` refuses while a graph or material uses it.
- Middle: the nodes. `A`, or a link dropped on an empty place, opens the menu: type, Enter takes the first. Drag from pin to pin for a link; a link dropped on a node's title takes the first input that fits. Dragging a linked input takes the link off, a right click cuts it. Numbers are dragged and typed in the node.
- The right or middle button moves the canvas, the wheel too (Shift: sideways). Ctrl+wheel or Z: half the size, titles only. F: all of it, or the one selected.
- Drag over the ground to select, Ctrl or Shift for more. Ctrl+C, X, V, D, A, Del; what is copied can be pasted into another graph, its parameters come along. C puts a titled comment round what is selected; moved by its title it takes along what stands in it.
- Right: the material on a shape (left button: the sun, K: a lamp), under it the fields of what is selected. A right click on an input's name puts it back.
- The picture follows a moment after the last change: the effect is compiled by the editor started once more in the background. Until then it shows the last one that compiled. What is wrong, here or for the compiler, is listed under the nodes; a click shows the node. `SLANG` shows the source, a click on a line its node.
- `SAVE` (Ctrl+S) writes the file and builds its effect; for a subgraph, those of the graphs that use it. `BUILD ALL` builds what is out of date (`--build-graphs` without a window). `MATERIAL` writes a material with the effect and its parameters by the name in the box and opens it; there the parameters have the graph's ranges and tooltips.
- What is not saved when the window closes is taken up at the next start (`.codex/unsaved-graphs`). Deleted files go to `.codex/deleted/Graphs`.

### The assets

`ASSETS` (B) shows the project's files in place of the prefabs; B again goes back. `--assets` starts there. How sources become content, and every setting, is in `Docs/AssetImport.md`.

- On the left: the search, the kinds, the folders with what is below them counted, and what failed or was warned of in the imports (click it for the whole message). `SOURCES` shows the source art, in its own folders.
- In the middle: a picture of each texture and mesh. A mesh's is drawn once, from its front, and kept in `.codex/pictures`. Models with bones, materials and sounds have a word in place of one.
- Click a file for its facts on the right. Click it twice, or `OPEN`, for a prefab, an effect, a material or a shader graph in its own editor. `PLACE`, or two clicks on a mesh, puts it into the prefab or scene edited last: under the selected entity, or in a scene where the middle of the view looks.
- `IMPORTED FROM` has the settings of the file's source, those its own file sets in amber. Change them and `APPLY`: it writes `<source>.import.json` and imports again. A right click on one takes it out of the file, so that the folder's holds. `IMPORT ANEW` does it without a change.
- Where the project names `Sources`, the editor imports what is out of date when it starts and then each source that changes, whichever view is shown. Meshes and textures it shows are renewed; an open prefab the import wrote is read again unless it has unsaved changes. The terrain's textures stay until the editor is opened again.

### The animation

`ANIMATION` (M) shows the game's sets of clips (`*.cxanim`) and state machines (`*.animator.json`) in place of the prefabs; M again goes back. `--animation [Folder/file]` starts there, `--capture f.png` takes a picture, and `ASSETS` opens either with a double click. `Docs/Animation.md` has the files and how a game plays them.

The body moves in the middle. `MOVE` lets it go where its root motion takes it, `BONES`, `NAMES` and `MESH` say what is drawn. The mesh is the `.skin` beside the set by the same name, or the one chosen under `MESH TO SHOW IT ON` (kept in `.codex/view`); its bones must be in the skeleton by name. Without one the skeleton is drawn.

A set of clips:

1. Choose the clip in the list at the left (up, down). Space plays and holds it; drag in the timeline or press left and right for a frame.
2. `ADD EVENT` (E) puts an event at the moment shown. Drag it along the timeline; its name, time, value and text are at the right. Del takes it out.
3. At the right are the clip's loop flag and whether its root motion is used. `AS ITS FILE HAS IT` forgets what was said about the clip.
4. SAVE writes `<name>.clips.json` beside the set, with what differs from the set's own file and nothing else. An import may write the set anew: the notes stay.

A state machine:

1. `NEW MACHINE` makes one by the name in the box, over the set shown. `PLACEHOLDERS` makes a set of stand-in clips for the skeleton of the set shown, written at once, and a machine over them (`Docs/ProceduralAnimation.md`).
2. The states are under the picture: `ADD STATE`; drag a state to move it, drag the ground to slide all. The amber frame is where the layer starts, the green bar how far the state is that is playing.
3. A transition: right click a state (or `ANY STATE`), then click the one it goes to. It starts with an exit time of 1; click the head at the line's middle for its conditions, blend time and what may cut it short.
4. A state's `WHAT IT PLAYS`: a clip, or a blend of children by one parameter, by two, or each by its own. Drag in a blend's picture to set its parameters, drag a child's dot to move it.
5. Left: the parameters with the values the preview has now, layers, masks, limbs and the bones that look. `+` adds one, a click shows it at the right. A name is given with Enter, and what names the thing follows.
6. What keeps the machine from running is said in red at the right; until it is put right nothing plays.

Limb goals and looking are the game's to give, so the preview does not show them. Changes not saved when the window closes are taken up at the next start (`.codex/unsaved-animations`).

### The timelines

`TIMELINES` (L) shows the game's cutscenes (`*.timeline.json` anywhere under `Content`; `Docs/GameServices.md`) in place of the prefabs, in the scene that is open, from where the view stands there; L again goes back. `--timeline [Folder/name]` starts there, with `--scene` for the scene.

- Left: the timelines, with `NEW` by the name in the box, which entity of the scene plays the open one (a `TimelinePlayer` that names its file; without one, names are looked for from the scene's root), and what is wrong with it.
- Middle: the scene as it is at the playhead, through the timeline's own cameras (`SHOTS` off: through the view's), and under it the tracks. The scene is put back after every picture: nothing of it is changed or written. A track in red has a target the open scene lacks; the game may name it when it plays.
- Right: the length and the note; the selected track (whose it is and which field it drives, both chosen from the scene), then the selected key or clip: its time, value, and how it goes on to the next, with the curve drawn.

| | |
|---|---|
| `PLAY` (Space), `START` (Home), End, the arrows, dragging in the ruler | the time; the box `x` plays it slower or faster here |
| `ADD A TRACK` | asks for the kind; its target is the entity last picked in the scene |
| `KEY` (K) | a key at the playhead with the value there is then, the first with the value the scene has; on a track of clips a clip of a second |
| `FROM SCENE`, `FROM VIEW` | keys of where the target stands in the scene, or, for a camera, of where the view stands and looks |
| dragging a key, a clip or a clip's end | steps of .05 s, Shift: freely |
| `COPY HERE` (Ctrl+D), `DELETE` (Del), Ctrl+Z, Ctrl+Y, Ctrl+S | copy to the playhead, delete, undo, redo, save |
| the wheel over the ruler, or with Ctrl | nearer and further; `ALL` shows the whole length |

A thing is not dragged about in the picture here: put it there in the scenes (N), take the key with `FROM SCENE`, and undo the move there. Sounds, signals, subtitles and animations are shown as clips and not played, and one key or clip is selected at a time. What is not saved when the editor closes waits in `.codex/unsaved-timelines`.

### The layouts

`LAYOUTS` (U) shows the screens and components of the game's Gum project in place of the prefabs, drawn by Gum itself as the game draws them; U again goes back. `--ui [Name]` starts there. The files stay the Gum tool's own: only what was changed is written, everything else in them stays as it was, and a file changed elsewhere since it was read is not written over unasked.

- Left: the screens and components, then what is in the open one. Click to select, in the picture too.
- Middle: the layout, with grips to move and size the selected element, in the units it is laid out in.
- Right: its values, those it has from its base or the project's standards dimmed until they are set here; the states of the layout, each edited by itself; adding, deleting and ordering elements.

Not here, and still done in the Gum tool: making, renaming or deleting screens, components and states, renaming an element, lists and references among the values (their number is shown and they are kept; a reference wins over a value set here), several elements at once, projects in the newer `.gumj` files, and baking fonts (it says when a size has none). What a game draws in classes of its own shows as what it is made from in the project. Unsaved changes wait in `.codex/unsaved-ui`.

### The pipelines

`PIPELINES` (P) shows the game's pipelines in place of the prefabs; P again goes back. `--pipeline [name]` starts there, `--select` then names a system or a group's path (`Frame/Shadows`), and `--capture f.png` takes a picture. Those kept in a `*.pipeline.json` are edited here; one built in code is read-only, and the line over its systems says so (`built in code: Pipeline.Build`).

Which there are is found, not listed (`Editor/PipelineCatalog.cs`):

- every public static method of `Assemblies` that returns a `PipelineAsset` and needs no argument (optional ones keep their defaults);
- one that needs only a `PipelineAsset` (the part a client predicts, say): it is given the first pipeline its class makes;
- the same of the engine's own rendering: `StockFrame.Default`, the stock frame;
- every `*.pipeline.json` under `Content`.

A pipeline put together anywhere else (inside a method of the game's window, or in an assembly not listed) is not shown. Nor is one that is filled by hand as an `EcsPipeline` (`Register` calls, as MassFrontier's `MatchPipeline.Build` does): there is no `PipelineAsset` to find.

- Left: the pipelines, and every component their systems name with how many do. Click a component to mark its systems; the others go dim, or away with `ONLY ITS SYSTEMS`. The end of a system's row then says what it does with it.
- Middle: the systems by category, in the order they tick, with their groups (`README.md`, "Pipelines and jobs") as a tree: `-` and `+` fold a group, and its row says how many systems are below it. An included file's group starts folded, its rows dimmed: they are changed in their own file (`OPEN` on the right). A coloured bar joins batch systems that run as one parallel group (the two colours only tell neighbours apart). The kind word: `exclusive`, `in turn` (it declares its access and may run beside jobs), `batch`, `detached` or `job` (`Docs/EcsFirstPlaybook.md`, 8.1). In a category with a detached or job system a line stands at every sync point with its reason; in the others every system runs by itself and the lines are left out. `off`, `ticks paused`: the entry's flags. A row that is dim is off, itself or by a group above it. Red: an error, the pipeline cannot be built (an order statement that does not hold, or a system no loaded assembly has). Amber: a warning. A folded group takes the colour of what is in it.
- Right: the selected system: its summary and source line (click to open the file), what it states about its order (`ORDER`: what is wrong, what it needs and from which system, what it makes and for which), how it runs, what gates it, its parallel group, filters, components and services. For a group: its systems and the marks they make and need taken together, those from outside apart. With nothing selected (`n ERRORS, n WARNINGS`): everything that is wrong.

Editing a file:

| | |
|---|---|
| `+ SYSTEM` | a list to search, those whose `[System]` names the category first. The one clicked goes after the selected entry, or to the end of the selected group; a category's `+` adds at its end |
| `+ GROUP` | an empty group there, by the name typed in the box over the systems |
| `+ INCLUDE` | a group there whose entries are another file's |
| `GROUP`, `UNGROUP`, `RENAME` | the selected entries (Ctrl+click, Shift+click; next to each other) become a group by the name in the box; a group gives its place to its entries, which keep what its flags did to them; a group takes the name in the box |
| `UP`, `DOWN` (Alt+Up, Alt+Down), dragging | the selected entries move; from the end of a group, out of it. Drag them between rows, onto a group (to its end) or onto a category |
| `active`, `ticks paused` on the right | the flags, of all that is selected |
| `DELETE` (Del), `UNDO` (Ctrl+Z), `REDO` (Ctrl+Y) | 300 steps back |
| `SAVE` (Ctrl+S), `RELOAD` | refused when the file changed on disk since it was read; `SAVE` again overwrites it |
| `NEW` | an empty `Pipelines/<name>.pipeline.json` in the content |

What would leave a file that cannot be read or built (a system twice in a category, two groups of one name side by side, a ring of includes) is refused and said. An order error is not: it shows in red until the list is put right. Only `SyncPointSystem` may stand in a category more than once. What is not saved when the editor closes waits in `.codex/unsaved-pipelines` and is taken up at the next start.

In a category with stages the selected system's panel has `WAITS FOR` (the systems of its stage that finish first, and the component, service or mark that causes it) and `RUNS BESIDE` (those it can overlap with). A selected group has the switch `sequential` (`"Sequential": true` in the file): its detached and job systems run on the calling thread.

An amber warning says when a declaring system's compiled code sets a component it declares no write of, or adds or removes one in the world itself. It is read from the system's own methods, so it misses what a helper does and can point at a local copy; the `Checked` build knows.

`--pipeline name --profile times.json` shows what `EcsPipeline.ExportProfile` wrote (switch `pipeline.Profile` on, let the game tick, call it): each system's microseconds a tick, the critical path marked, and at the head of each category its time in order and the least it could take with unlimited threads.

`CodexEditor.exe --check-pipelines [name begins] [--project ...]` opens no window: it prints every problem of every pipeline found and exits with 1 when one has an error.

The Godot dock edits flat files only: one with groups or includes is shown there and cannot be saved from it.

A system is read from its compiled code, never constructed, so this is what its own methods name:

- `Order()` statements are read there too, a subclass's and its base's; what a helper states for it is not. `PipelineAsset.Build` has the last word.
- An event (a component with `[Replicated(ReplicationFlags.Event)]`) that a system filters for before the first system that adds one is a warning: it is gone by the next tick. A system that itself removes the event is not warned about, and one that adds it through a helper is not seen, so this can be wrong.
- What the functions it calls do with components is not followed.
- `sets` means a field of the component is assigned there (`=`, `+=`), or the whole of it. A `ref` handed to a function, or a change to a vector's X inside it, shows as `uses`.
- A filter passed through a helper shows the helper's name (`+ Own()`), not what it adds. `may gate`: whether it gates is worked out when the system is made.
- Filters made wholly by a shared helper are missing, so "it ticks every time" may be wrong for such a system.
- Summaries and lines come from the source files as they are now; the rest is from the build. Start the editor again through `Tools/EditProject.ps1` after changing systems.

### Tools and export

`TOOLS` (`J`, or start with `--tools`) shows `EXPORT` (`Docs/Export.md`; without a window: `--export`), the commands and pages that extensions bring, and which extensions have failed.

`codex-bake [scene ...] --project <root>` (`Tools/SceneBake`) is the stock bake as a small program that also runs on Linux; a game's build can call it (`Docs/GettingStarted.md`).

## Extensions

A game, or a tool, can add to the editor with an assembly of its own. It references `EditorApi` and the game's component assembly; the game never references it, and it is not exported.
`Samples/Pond/Editor` has one of each kind.

| Kind | Derive from | What it does |
| --- | --- | --- |
| Panel | `EditorPanel` | a page under `TOOLS`, or with `Beside` a panel beside the open prefab or scene |
| Inspector | `ComponentInspector<T>` | controls over a component's fields, or in place of them (`ShowsFields`) |
| Field drawer | `FieldDrawer<T>` | the control for every field of type `T`, or with the attribute `T` |
| Gizmo | `ViewGizmo<T>` | lines and words in the view for entities with `T` |
| Command | a public static `void` method with `[EditorCommand("name")]`, taking an `IEditor` or nothing | a button under `TOOLS` |
| Importer | `[AssetImporter]` | an asset source; found in `Assemblies` and `Importers` (`Docs/AssetImport.md`) |

To add one:

1. Make `Editor/<Game>Editor.csproj`, a class library that references `<engine>/EditorApi/CodexEngine.EditorApi.csproj` and the project named under `Build`.
2. In `codex.project.json`: `"BuildEditor": "Editor/<Game>Editor.csproj"` and `"EditorAssemblies": [".codex/extensions/<Game>Editor.dll"]`.
3. Write a public class with a constructor without parameters, mark it `[EditorExtension(Name = "...", Help = "...")]`.
4. Run `Tools/EditProject.ps1` again: it builds it, and the editor finds it as it starts.

What an extension is given is `IEditor` (project, prefabs, the open document, a line to say, settings kept in `.codex`) and `IEditorControls`.
Changes go through `IEditorDocument` (`Set`, `Remove`, `Add`), so that they can be undone and are saved; the world itself is for reading.

- One that throws is stopped, alone: the editor says so at the bottom of its window, and `TOOLS` has a `TRY AGAIN` for it. One that cannot be loaded or made is a line under `TOOLS`.
- They run in the editor's process and on its thread: an endless loop or a stack overflow still stops the editor, and an extension can do whatever the person who runs the editor can. Name only assemblies you trust.
- A component has one inspector and a field type one drawer; a second is reported.
- They draw with the editor's controls and with lines, not with the graphics device. A change of the code needs the editor started again.
