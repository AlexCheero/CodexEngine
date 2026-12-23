# Scene graph, levels and terrain: the plan

The plan the code was built from. It chooses how the engine holds a scene at run time, how a level and its
terrain are stored and edited, and how a game turns them into what it loads. Section 9 marks the packages that are built.
Read at engine commit `8aa4c13` (2026-12-19); what exists today is described in `Docs/Editor.md`.

Contents: 1 what it has to serve, 2 the choice, 3 the scene graph at run time, 4 scene files, 5 terrain,
6 the bake, 7 the editor, 8 the three games on it, 9 work packages, 10 open decisions, 11 the compact bake.

The work order written from this note is `Docs/Handoff-1-pipeline-frame-scenes.md`: its parts C to F are S1 to S12
with files, signatures and tests, and its part B adds the camera this note leaves out. Where they differ, the
handoff is the later word.

## 1. What it has to serve

Three games with different shapes of level. A design that fits one and not the others is wrong.

| Game | Level | Simulation | What its level data is today |
| --- | --- | --- | --- |
| Griefborn | levels built by hand in Godot | float | Godot scenes baked to `SceneFile` (`Runtime/Content/SceneFile.cs`: placed entities with a preset, a matrix, a model) |
| GTA-Like | one large city, streamed in cells (`WorldStreamer<T>`), generated and baked by tools | float, server-authoritative, client prediction | baked files under `Content/City` (`Cells`, `Ground`, `Nav`, tables in JSON) |
| MassFrontier (Codex_RTS) | one map loaded whole: 512 m of terrain around a playable square of 256 m; every peer must hold the same bytes | integer centimetres, lockstep, X and Y on the ground | `Content/Maps/<name>.json` (600 to 700 KB): a height grid (257 × 257 at 2 m, integer centimetres), passability, cover and ground material grids (`byte`), a water height, points, starts, obstacles, scenery; `<name>.look.json` for the picture; a 2048 × 2048 terrain image. Staged from the retired Unreal project |

What follows from the table:

- The run-time form of a level is the game's. An RTS wants grids and integer points; an open world wants cells; the
  engine cannot pick one. The engine owns the **source** format and the editor; a game owns its **bake**.
- Terrain is not optional: two of three games stand on a height field, and the RTS simulates on it.
- Painted grids over the ground (passable, cover, material) are level data like heights, and their meaning is the
  game's.
- A level may be far larger than memory wants in one file (the city), or small and hashed whole (the RTS map).

## 2. The choice

**A scene is a prefab.** The scene graph is the `Hierarchy` component with `LocalTransform` and `WorldTransform`,
which exist, plus one system that keeps world transforms current. A level is a file in the prefab format: a tree of
entities, most of them nested prefabs with changed fields. It is edited in the native editor with the prefab
document's code. Terrain is bulk data beside the scene, behind a service, named by a component on a scene entity.
At bake time the still parts are flattened to plain arrays and only what has behaviour becomes entities.

Why this and not the alternatives:

| Alternative | Why not |
| --- | --- |
| A tree of node objects (Godot, Unity style) | a second home for state next to the world: it cannot be captured, rolled back, hashed or replicated (playbook 1.1), and it brings back behaviour on data types |
| A transform store outside the ECS (flat arrays sorted by depth) | fastest to propagate, but state outside the world is not restored by rollback (playbook 3, last rule) and prefabs, the editor and networking cannot see it. `CreateConsecutive` already gives a prefab's children memory order inside the ECS |
| Keep authoring in Godot | two editors, a second component model (presets), and nothing for terrain layers or prefab overrides. The native editor already edits every component of a game with no game code in it |
| A scene format of its own | it would repeat nesting, overrides, ids, undo and the inspector. A scene that is a prefab gets them, and "make it a prefab" works on any part of a level |
| Every placed thing an entity at run time | a city has tens of thousands of still props. They need a bounding sphere and a mesh, not components (`VisibilityGrid` already holds them as plain items) |

## 3. The scene graph at run time

### 3.1 What exists

- `Hierarchy` (`CodexECS/EcsWorld.Hierarchy.cs`): parent, first and last child, neighbours. `SetParent`, `Detach`,
  `ChildrenOf`, `DescendantsOf`, `ParentOf`, `RootOf`, `IsWithin`. Deleting an entity deletes what is below it.
- `LocalTransform`, `WorldTransform` (`Runtime/Entities/Authoring.cs`, `Transforms.cs`): rotation, position, one scale.
  `Transforms.Compose`, `Transforms.Relative`, `Transforms.Update(world, root)`.
- `TransformSystem`, parts 1 to 3 below, keeps them current (`Docs/Editor.md`). In GTA-Like two simulation files name
  these components and none lists the system; its bodies use the game's own `Position` and `Facing`.
- Physics has a tree of its own (`CollisionNode.SetParent`), outside the ECS.

### 3.2 How it works, and what to add

1. **`TransformMoved`**: a tag on the root of a tree whose transforms are out of date. A presence component,
   so a world where nothing moved pays nothing (the system's filter is empty and it is not ticked).
2. **`Transforms.Set(world, id, in local)`**: writes a `LocalTransform` and tags the entity. The one way to
   move a child.
3. **`TransformSystem`** (`[System(ESystemCategory.LateFixedUpdate | ESystemCategory.LateUpdate)]`): for each tagged entity runs
   `Transforms.Update` on it and removes the tag. An entity tagged below another tagged one is skipped (its ancestor
   covers it). A plain system first; trees are independent of each other, so a job per tagged root is possible
   later. Measure before doing it: most games move few trees a tick.
4. **Driven roots.** A game's simulation entities keep their own pose components (integer centimetres in an RTS,
   `Position` and `Facing` in GTA-Like). A root that has children needing a place (a turret on a tank, a lamp on a
   car) gets its `WorldTransform` written from that pose by one game system, with the tag. The engine propagates
   below it. Neither transform component is ever required on a simulation entity.
5. **Derived, not simulation state.** `WorldTransform` is worked out from `LocalTransform` and the parent, so it
   is not `[SimulationState]` and is not captured. After a rollback or a jump (a tick that is not the previous one
   plus one) the step tags every root that has children. `LocalTransform` and `Hierarchy` are simulation state
   where a game's simulation changes them.
6. **The picture.** Between ticks a game writes a render pose per entity (playbook 12.4). Children take theirs with
   the same `Transforms.Compose` from the root's render pose, in a presentation system. One function, two callers.
7. **Still things are not in the graph.** The bake (section 6) writes their world transforms. The tree they had in
   the editor does not exist at run time.
8. **Limits kept on purpose.** One scale per transform: composing stays cheap and collision shapes stay valid. No
   visibility or "enabled" flag inherited down the tree: a mode is a component (playbook 4.4).
9. **Physics.** `CollisionNode` stays inside the physics wrapper. Colliders are authored as components on prefab
   entities and the body is built from the tree when it spawns. Folding the two trees into one is not planned.

## 4. Scene files

### 4.1 Layout

```
Content/Scenes/<name>/
  scene.json                 the root, the settings, what has no place; the id counter
  cells/<x>_<z>.scene.json   the entities standing in that source cell (only for a scene with a cell size)
  layers/<layer>.scene.json  a layer kept apart: generated content, a mission's set dressing
  layers/<layer>/<x>_<z>.scene.json  a generated layer its tool cut into the cells, loaded with them
  terrain/                   section 5
```

Each `*.scene.json` has the prefab file's schema (`Docs/Editor.md`): `Version`, `Nodes` with `Id`, `Parent`,
`Components`, and for a nested prefab `Prefab`, `Removed`, `Inside`. A small scene is `scene.json` alone.
`scene.json` also has `"NextId"` beside them. The topmost entities of a cell's or layer's file name the scene's root as
their `Parent`. Other members at a file's top are kept. `README.md` ("Scenes") says how the files are read and written.

### 4.2 Rules

- **Settings are components** on the scene's root: `SceneGrid` (source cell size, 0 for none), `TerrainRef`
  *(new, section 5)*, and whatever the game adds (sun, fog, match rules). Nothing about a scene lives outside
  components and terrain files.
- **Ids are unique in the scene**, not in the file: `scene.json` holds the next free id. An entity that moves to
  another cell changes file and keeps its id. The id is the entity's stable id (playbook 8.7): the seed of its
  random numbers, the key of a replicated override and of a save record. Inside a nested prefab the stable id is
  the instance's id and the inner node's path.
- **Cells are a property of the source, not of the game.** The editor puts a root-level entity into the cell its
  position falls in when it saves. Children stay with their root. The run-time cells of a streamed game are made by
  the bake and may have another size.
- **A layer is a file an entity belongs to**, shown, hidden and locked as one. A cell-split scene splits its
  default layer; a named layer is one file unless it sets a cell size.
- **Generated content** is a layer a tool writes and the editor opens read-only. A hand change to something
  generated is not written into that file: the scene nests the generated file as a prefab and keeps the change in
  `Inside`, the removal in `Removed` (`"*"`: the whole entity), as any nested prefab does. The stable ids stay those of the
  generated file, nested or not. The generator must give the same id to the same
  thing on every run, or the changes lose their targets; the editor lists such orphans instead of dropping them.
- **Markers are entities with the game's components**: a player start (`StartPosition { Player }`), a resource
  point, a spawn zone. Every public unmanaged `IComponent` of the game's assemblies is already authorable.
- **Volumes and paths**: new field attributes beside `[Sphere]`, drawn and dragged in the view with no game code:
  `[Box]` on a `Vector3` of half extents, `[Path]` on an entity whose children are the points.

### 4.3 What becomes an entity

`PrefabLibrary` takes a `copied` predicate: the component types a game copies when it spawns, and an entity with
none of them is not made. The same predicate decides it for a scene. An entity with a copied component is spawned
by the game, with all below it; a `MeshRef` that is no part of such a thing is scenery and is flattened; an entity with
neither is editor-only (a folder in the tree). What only names and places an entity (`Name`, `LocalTransform`, `GroundSnap`,
`SceneLayer`, `SymmetryOf`) makes it neither.

## 5. Terrain

### 5.1 Data

Terrain is read-only bulk data: a service, not components (playbook 3, first row). A scene entity holds a
`TerrainRef`: the terrain folder, whose `terrain.json` has the sample spacing, height step and base. A scene without one
has no terrain. Built: the data, the queries, the files, the bodies, the picture (`README.md`, "Terrain") and the brushes
(`Docs/Editor.md`, "The terrain"). Not yet: water.

- **Heights** are 16-bit integers on a square grid: `height = Base + sample * Step`. Integers in the file and in
  memory, so an integer simulation reads them exactly and a float one derives from the same numbers.
- **One definition of the surface.** A cell is two triangles with the diagonal from sample `(i, j)` to
  `(i + 1, j + 1)`, or the other one where the settings or a layer say so (section 11). The drawn mesh, the collision and the height query all use it. MassFrontier's
  `MapData.Height` is this query in integer arithmetic; in the engine it is `Terrain.TryHeightSteps`, with a
  float twin that gives the same triangle.
- **Tiles.** Heights are stored in square tiles of `2^n + 1` samples (edges shared), so a streamed game loads
  tiles with its cells and a small map is a few tiles loaded at once.
- **Material weights**: per tile, up to four ground materials as an RGBA weight image at the height grid's
  resolution; which four is the tile's list. The scene's material list (albedo, normal, scale) is in `terrain.json`.
- **Layers the game declares.** A layer is a named grid of bytes with its own cell size and a palette of named
  values with colours. It is declared in `terrain.json`, so the editor paints it with no game code:

```json
{
  "Spacing": 2.0, "Step": 0.01, "Base": 0.0, "TileSamples": 129,
  "Materials": [{"Name": "grass", "Albedo": "Ground/grass.png", "Scale": 4}],
  "Layers": [
    {"Name": "Cover", "Cell": 2.0, "Values": {"None": 0, "Light": 1, "Heavy": 2}},
    {"Name": "Passable", "Cell": 2.0, "Values": {"Blocked": 0, "Open": 1}, "Derived": true},
    {"Name": "Hole", "Cell": 2.0, "Shape": "Holes", "Values": {"Covered": 3, "Open": 12}}
  ]
}
```

- **Derived layers** (`"Derived": true`) are written by the game's bake from its own rules (slope, obstacles,
  water) and shown by the editor as an overlay. A painted layer of the same name with a `Force` palette is how a
  designer overrides the rule in a spot.
- **Water** is a component on a scene entity (a height, an area), not a terrain feature.

### 5.2 Files

```
terrain/terrain.json
terrain/h_<x>_<z>.r16         heights: raw little-endian 16-bit, TileSamples squared
terrain/w_<x>_<z>.png         material weights
terrain/<layer>_<x>_<z>.png   one 8-bit image per declared layer and tile
terrain/detail_<x>_<z>.fine   the finer blocks of a tile that has some (section 11)
terrain/hand/hand.json        there: the terrain has a hand layer (5.5)
terrain/hand/<x>_<z>.hand     what is changed by hand in a tile, over the files above
```

Raw 16-bit and PNG because grids do not belong in JSON (MassFrontier's maps show the cost) and every terrain tool
reads and writes them. The editor imports and exports a whole terrain as one 16-bit image.

### 5.3 Run time

| Need | Part | Where |
| --- | --- | --- |
| Query | `Terrain`: `TryHeight`, `TryHeightSteps` (integers), `TryNormal`, `Layer(name).At`, tiles added and removed as they stream | `Runtime/Terrain` |
| Collision | a height-field body per tile through the physics wrapper (`CollisionNode.AddHeightField`, `TerrainBodies`); no backend type in its signature (`Docs/Modularity.md` M1) | `Runtime/Physics` |
| Navigation | a tile's blocked cells from a layer into `NavigationRaster` | `Runtime/Navigation` |
| Picture | `TerrainRenderer`, drawn by `TerrainPass`: square patches with a few fixed levels of detail and skirts, placed in `VisibilityGrid` like any item; the four-material blend through `LitSurface.inc.slang`, so terrain is lit, shadowed and fogged like every other surface | `Rendering` |

A simulation that must be bit-exact (an RTS) uses the integer query and never the collision body.
A game may ignore `TerrainRenderer` and draw the heights its own way; it is a part like the others.

### 5.4 Editing

Brushes work on the height and layer arrays on the CPU and re-upload the touched patches; a large brush runs as
jobs over tiles.

- **Shape**: raise and lower, smooth, flatten to the height under the first click, set a height, noise, stamp an
  image.
- **For RTS maps**: `PLATEAU` snaps heights to named levels (a ground level and steps above it), `RAMP` draws an
  even slope between two clicked points with a width, `CLIFF` steepens the edge between two levels. These make maps
  whose passability the game's rule can derive cleanly.
- **Paint**: a material, or a value of a declared layer.
- **Symmetry**: mirror across X, across Z, both, or N turns about the centre. It applies to every brush and to
  placing, moving and deleting entities, so a two- or four-player map is made once.
- **Entities follow the ground**: `GroundSnap` (an offset, whether to lean with the slope) on an entity makes
  the editor re-seat it after a height edit (`GroundSeat`), and the bake checks it.
- **Undo** keeps the changed rectangle's values before and after, not tiles.

Not in the first version: erosion, roads that shape
the ground (a `[Path]` with a width that flattens under it: its own package), terrain that changes in play.

### 5.5 Generated ground and hand edits

A terrain can keep what is changed by hand apart from the ground a generator makes (`Runtime/Terrain/TerrainHand.cs`). The files
beside `terrain.json` are then the generated ground, those in `hand/` the edits; the ground is the two together.

- **An override, not a difference.** For each changed height, sample of materials, cell of a layer (holes and diagonals are layers)
  and finer block the file has the hand's value and the generated value it was made over. So the ground made by hand is exactly what
  was made, and a generated value that is another now is found by comparing, with no history kept.
- **Read as one.** `TerrainFiles.Load` and `LoadLayer` give the sum; the runtime, the bake and the editor need nothing else.
  `LoadGenerated` gives the generated ground alone. `Save` writes only what differs, once there is a hand layer.
- **Overlaps** (`HandOverlap`) are edits whose generated value has changed, and those that found no room: their tile is gone, has another
  layer or no place for a fifth material. The hand's value stands until there is an answer: `Keep`, `Carry` (a height goes along with the
  ground below it) or `Drop`. `Fold` writes all into the ground and ends the layer; it refuses while there are overlaps.
- A terrain without `hand/hand.json` is as before. `StartHand()` begins the layer; `StartHand(generated)` also finds what was edited
  earlier, by comparing with the ground the generator would have made then.

What a generator calls:

```csharp
var files = File.Exists(Path.Combine(folder, TerrainFiles.SettingsFile)) ? new TerrainFiles(folder) : TerrainFiles.Create(folder, settings);
if (!files.HasHand) files.StartHand();                      // or StartHand(tiles), when the ground was edited already
var report = files.WriteGenerated(tiles, whole: true);      // one tile at a time; only files that change are written
Console.WriteLine(report);
foreach (var overlap in report.Overlaps) Console.WriteLine(overlap);
```

Without a hand layer `WriteGenerated` refuses to write over ground that is there, unless told to (`over`).

## 6. The bake

The editor writes source. A game's own tool turns source into what the game loads.

1. **`SceneSource`** (`Runtime/Scenes`) reads a scene folder with no device and no window: every layer and
   cell, nested prefabs resolved through `PrefabLibrary`, world transforms worked out. The terrain its
   `TerrainRef` names is read with `TerrainFiles`. It hands out entities with their stable ids, components and world transforms, and says which are
   scenery (4.3).
2. **The stock bake** (`SceneBake`, built: `README.md`, "The bake and the run-time cells"), for a game that streams: per
   run-time cell it writes the scenery as draw items (mesh, transform, bounds) for `VisibilityGrid`, which
   shapes it collides with and where (section 11), the game's own blocks, the list of entities to spawn (prefab key, transform, changed fields,
   stable id), and the terrain tiles. `SceneCells` is the `ICellSource<T>` that loads them: `Load` on the
   streamer's workers, `Activate` adds bodies and spawns. A game loaded whole uses it with one cell. Level
   thresholds are to come with meshes that have coarser levels: a `.brm` has one.
3. **A game's own bake** uses `SceneSource` and writes what it wants. MassFrontier's writes its `MapData`:
   heights copied (already integers), layers copied, positions converted to its frame and rounded
   (`sim = (render.Z, render.X, render.Y) * 100`), obstacles from the entities that have its obstacle component,
   and the map's hash. Nothing about its frame, its integers or its rules is in the engine or the editor.
4. **`codex.project.json`** has `Scenes` (the folder, default `Content/Scenes`) and `Bake` (the command the
   editor's `BAKE` button runs with the scene's name; its output and errors show in the editor; without it the stock bake). Derived layers
   come back this way.
5. **Checks a bake makes**: an id used twice, a prefab key that no longer exists, an override whose target is gone,
   a `GroundSnap` entity off the ground, an entity outside the terrain.

## 7. The editor

The same `CodexEditor.exe`. It still holds no game code: it knows components from the game's assemblies, terrain
layers from `terrain.json` and the bake from the project file.

### 7.1 Documents

`SCENES` joins `PARTICLES` and `PIPELINES` as a mode beside the prefabs. A scene document is the prefab document
(tree, inspector, handles, several picked at once, copy and paste of components, undo, unsaved changes taken up at
the next start) with these additions, all built (`Docs/Editor.md`, "The scenes", "The terrain") but fog, which waits for the stock fog.

- **Cells**: only the cells near the view are loaded, through `WorldStreamer<T>` with an editor cell source. A
  changed cell stays loaded until saved. Search and "select by component" run over files, not over what is loaded.
- **Layers**: a list with show, hide and lock; an entity moves to a layer from the tree.
- **Placing**: a prefab palette with recent ones; click places on the surface under the mouse (terrain or mesh),
  drag paints several with spacing and random turn; snap to a grid of 1 m or another step; `GroundSnap` on by default for what the palette places.
- **View**: a fly camera with speed steps and a top-down one for maps; overlays for a terrain layer, the source
  grid, the run-time cells; frame the selection.
- **Terrain mode** (T): the brushes of 5.4 with size, strength and falloff; the material and layer palettes.
- **The picture** comes from the stock frame (`Docs/Modularity.md` M7): the scene's sun, shadows and fog on the
  stock lit surface. A game with its own shaders looks different there. The true look is the game itself, below.

### 7.2 Playing

The editor does not run a game's systems, and that stays in the first version. Instead:

- `PLAY HERE` saves, runs the project's `Bake`, and starts the game's `Play` command (a project key) with the
  scene and the view's position.
- **Live link**: a game started that way watches its baked cells (`SceneCells.Watch`) and reloads one when it changes, as `UiHost`
  reloads screens. Edit in the editor, see it in the running game.

Running a game's pipeline inside the editor (the editor already loads the assemblies and finds the pipelines) is a
later package. It needs the game's services built in the editor's process, which is where "no game code" would end.

### 7.3 From the command line

As for prefabs and particles: `--scene <name>`, `--at x,y,z`, `--select <id or name>`, `--capture f.png`, and
`--bake <name>` and `--hand <name>` (5.5) with no window, so an agent or a build script can check a level without the mouse.

## 8. The three games on it

| | Griefborn | GTA-Like | MassFrontier |
| --- | --- | --- | --- |
| Scene | one `scene.json` per level | cells of 256 m; generated layers nested, hand changes in `Inside` | one `scene.json`, no cells |
| Terrain | none or a few tiles | tiled, streamed with the cells; imported once from the heights its city bake uses | 4 tiles of 129 samples loaded at once; `PLATEAU`, `RAMP`, symmetry |
| Layers | none | the game's own (district, surface kind) if wanted | `Cover`, `GroundMaterial`, derived `Passable`, air blocking |
| Bake | stock, one cell | stock, into its streamer | its own, into `MapData` plus the map hash |
| Entities at run time | stock spawn list | stock spawn list; props flattened | its own spawning from starts and markers |
| Moves over from | Godot `SceneFile` | `Content/City` generators writing a layer | `Content/Maps/*.json` through a one-time importer |

Moving an existing game's levels is that game's decision and its own work. Nothing here requires it.

## 9. Work packages

Sizes are relative (S, M, L). Each ends with its docs: `Docs/Editor.md` for what the editor gained, this file's
"new" marks removed for what exists.

| Id | Package | Done when | Size | Needs |
| --- | --- | --- | --- | --- |
| S1 (built) | Transform system | `TransformMoved`, `Transforms.Set`, `TransformSystem`; a test moves a root and reads its grandchild's place; a world where nothing moved does not tick it | S | - |
| S2 (built) | Scene document | the editor opens, edits and saves a one-file scene with the prefab document's tools; ids come from the scene's counter | M | - |
| S3 (built) | `SceneSource` and the stock bake | a scene of nested prefabs bakes with `--bake`; `SceneCells` streams it into a test world; stable ids are the same on two runs | M | S2 |
| S4 (built) | Cells and layers | a scene with a cell size saves into cell files and loads by view; layers show, hide and lock; an entity dragged across a border keeps its id | M | S2 |
| S5 (built) | Terrain data and query | `terrain.json`, tiles, `Terrain.HeightAt` in both forms agreeing on a random sweep; MassFrontier's map imports and its integer heights come back equal | M | - |
| S6 (built) | Terrain picture and collision | `TerrainRenderer` draws tiles lit and shadowed with levels of detail; a height-field body per tile; a ray and the query agree | M | S5 |
| S7 (built) | Terrain brushes | shape and paint brushes with undo; declared layers painted and shown; import and export of a 16-bit image | M | S5, S6 |
| S8 (built) | RTS tools | `PLATEAU`, `RAMP`, `CLIFF`, symmetry for brushes and entities, the top-down view, grid snap | M | S7 |
| S9 (built) | Placing tools | palette, paint-place, `GroundSnap`, `[Box]` and `[Path]` handles | M | S2 |
| S10 (built) | Bake button and live link | `Bake` and `Play` project keys; derived layers shown; a running game reloads a changed cell | M | S3 |
| S11 (built) | Generated layers | a tool-written layer nested read-only, hand changes kept in `Inside`, orphans listed | M | S4 |
| S12 | The stock frame in the editor | the editor's view is `Docs/Modularity.md` M7 | - | M7 |
| S13 (built) | Several scenes together | the editor shows, picks in and saves several, `MOVE HERE` between them; `SceneSet`: several baked scenes in one world | M | S4, S5 |
| S14 (built) | Diagonal per cell | each cell of the ground is cut along either diagonal; queries, rays, bodies and the picture read the same bit | S | S5, S6 |
| S15 (built) | Holes | triangles left undrawn (a road's mesh stands in for them) or taken out altogether (a tunnel's mouth) | M | S14 |
| S16 (built) | The compact bake | section 11: a district of repeated props bakes to the size of its source, not to hundreds of times that | L | S3, S14, S15 |
| S17 (built) | Finer patches | blocks of cells with finer heights of their own, with no cracks round them | L | S16 |
| S18 (built) | Far cells | coarser levels of cells with the larger scenery and a ground of fewer samples; nothing is drawn twice | M | S16 |
| S19 (built) | Generated layers by cell | a tool's layer in one file per cell, loaded with the cell, overridden by cell | M | S11 |
| S20 (built) | Cells without a scene | `SceneWriter` and `SceneReader`: a game's own tool writes the format, its own loader reads it (GTA-Like's city) | S | S18 |
| S21 (built, never run) | A whole city in the editor | the terrain streams by view, far cells are shown beyond the loaded ones with their age, hand edits lie apart from generated ground | L | S18, S19 |

A first useful slice for an RTS map: S2, S5, S6, S7, S8, then a game-side bake. For a streamed city: S1 to S4, S9,
S10, S11. S1 serves any game with attached parts and needs none of the rest.

## 10. Open decisions

| Question | Default taken here |
| --- | --- |
| Does the Godot authoring layer (`Godot/`, `SceneFile`) stay once scenes exist? | it stays until Griefborn's levels have moved, then goes |
| Source cell size | set per scene in `SceneGrid`; 256 m suggested for a city, none for a map |
| Height grid: one resolution per scene, or per tile? | one per scene: tiles then share edges exactly and the query has no seams |
| More than four materials on a tile | no: four per tile, any four of the scene's list. A tile that needs a fifth is split by hand |
| Does `WorldTransform` become simulation state in a game that reads it in predicted systems? | no: recomputed after a restore (3.2, rule 5); revisit if the recompute shows in a profile |
| In-editor simulation | not in the first version (7.2) |
| Who converts frames and units for an integer simulation | the game's bake; the editor works in the render frame (metres, Y up) only |

## 11. The compact bake

Why: GTA-Like's district `petrograd` (5,356 things, 40 cells of 192 m) was 1 MB in the game's own cells and 483 MB in the first
stock bake, which wrote every prop's triangles anew at each place it stands. The stock format should cost about what a format
made for one game costs, and still hold anything a scene can.

1. **A thing that repeats is written once.** Scenery is a list of kinds (mesh, tint, opacity, bounds, solid or not) and, for
   each thing, its kind and place. A turn about the vertical, a size of 1 and no turn at all take less room than the full form.
   All of it comes back to the bit.
2. **A mesh things collide with is one file** (`shapes/`), called by what is in it. A cell names the shapes and where they stand;
   the solver's tree of a mesh is built once and shared by every cell that has it. A cell's body is a compound of them.
3. **Ground is stored as heights.** A tile is one packed file (heights as differences, weights, layers, finer patches). Its
   picture is made by the renderer and its body on the streamer's worker, as the tile is read.
4. **The game's own data goes along in named blocks.** `SceneBakeOptions.Blocks` is called with the sorted scene and puts bytes
   under a name into any cell, or into the scene as a whole; `SceneCell.Block(name)` gives them back. The engine does not
   know what they mean: walk costs, crowd directions, traffic spots.
5. **Files are deflated**, and written in columns, which deflate better.

Measured on `petrograd` (2026-12-20, one thread, the whole district loaded):

| | first stock bake | this one |
|---|---|---|
| On disk | 483 MB | 4.9 MB: 4.5 MB the shapes of 142 meshes, 0.15 MB cells, 0.18 MB ground; 0.3 MB more with the game's walk costs, crowd fields and parking as blocks |
| Loading all of it | 43-45 s | 1.0 s, the slowest cell 74 ms |
| Memory | 1.2 GB | 76 MB |

### Far cells (S18)

A level's cells are `Factor` times as wide as those of the level before and come as much farther out. A far cell has the scenery
that is large enough, each piece with the nearest cell it stands in (its home), and the ground at `Factor` times the spacing, on
the same tiles. A piece is drawn while neither its home nor any level's cell between is there; a ground tile while no nearer
ground has it. So cells may come in any order, and nothing is missing or drawn twice. Where a triangle of the ground is hidden
under a mesh, the far sample is the lowest near it, so a road still lies on top; deeper skirts hide the step between two levels.

A far cell also says what it was made from, in the block `codex.source` (`FarSources`): the scene's files and the ground's tiles under it,
each with a hash (a file's with all prefabs nested in it), and for each piece the file it is of. The editor's far view leaves out by it
what it has loaded itself, and marks what is out of date (`Docs/Editor.md`). Games do not read it. Bakes without the block load as ever;
their age is unknown, and pieces are left out by their stable ids and by the cell their middle is in. A game's own bake can write the
block too, with `SceneWriter.FarCell(..., blocks)` and `SourceStamps`.

Not in it: meshes with fewer triangles for far away, and anything the game spawns (it is not seen from a far cell).

### The ground's cells and patches (S14, S15, S17)

- A layer of `terrain.json` with `"Shape": "Diagonals"` says which cells are cut along the other diagonal than the terrain's
  own (`"Turned"`); one with `"Shape": "Holes"` takes triangles away: bit 1 and 2 leave the first and second undrawn, bit 4 and 8 take
  them out of the collision and the queries too. They are layers like others: painted, undone, saved, baked, or a bake's own.
- A cell's **first** triangle is the one with the corner (i, j) when the cell is turned, else the one along x; the second is the other.
- A body of ground with one diagonal all over is a height field; one with mixed diagonals, open holes or finer patches is a mesh.
- A patch of the picture with something undrawn is drawn in full detail at any distance: coarser triangles cannot follow a
  road's edge. Its ground costs at most 2,048 triangles.
- **Finer patches** are blocks of 8 x 8 cells, each cell split 2, 4 or 8 times (`"Detail"`). They hold offsets from the coarse surface, which is
  linear on each fine triangle, so shaping the coarse ground carries the fine along, and an offset of 0 on the edge of a
  block beside plain ground leaves no crack.
