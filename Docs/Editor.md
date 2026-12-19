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
- `Prefab` nests another one. `Components` then holds only the fields changed on its root, `Removed` the components taken off it, `Inside` the same for entities further in, by path.
- Which components there are: every public unmanaged `IComponent` struct in the assemblies given to `ComponentCatalog`, by type name. Nothing is registered by hand.
  `[NotAuthored]` leaves one out. `Entity` fields are not saved.
- `PrefabLibrary.Get(key)` keeps each prefab as live entities in `library.World`, read with the same `Get` and `ChildrenOf` as any. `Spawn(world, key)` copies it into a game's world;
  each copy has `FromPrefab`, the entity it came from. An entity with `PrefabOnly`, and what is below it, is not copied: for data every copy shares.
  A game can also say which component types are copied at all (`PrefabLibrary`'s `copied`: its live state, say); then an entity with none of them is not made. `Prefab.Give` adds a component
  every copy starts with, worked out when the game loads the prefab; `Prefab.Spawn(world, root)` makes the copy on an entity that is there already, `Prefab.Complete(world, id)` gives one only the components it lacks.
- `Transforms.Update(world, root)` writes the `WorldTransform`s of a tree from its `LocalTransform`s. It is called where a tree has moved; no system runs it by itself.

Fields are refined with `[Tooltip]`, `[Range]`, `[Degrees]` (kept in radians), `[AssetPath(".brm")]` (on a `Symbol`) and `[Sphere]` (a radius drawn in the view).

## The editor (`Editor/`, CodexEditor.exe)

It references the engine only. What it knows of a game is the game's `codex.project.json`:

| Key | Meaning |
| --- | --- |
| `Name` | the window's title |
| `Assemblies` | built assemblies with the game's components, systems and pipelines |
| `Build` | the project that makes them, built by the launcher into `.codex/game` |
| `Content`, `Prefabs`, `Particles` | the folders (default `Content`, `Content/Prefabs`, `Content/Particles`) |
| `Textures` | texture folders besides the `Textures` folder next to a mesh's own |

To set a game up:

1. Write `codex.project.json` in its root, with `Assemblies` naming `.codex/game/<assembly>.dll`.
2. Put `.codex/` into its `.gitignore`.
3. Run `Tools/EditProject.ps1 -Project <root>` (`-DotNet <dotnet.exe>` for a particular SDK). It builds both and opens the editor.
   `-Publish Editor` makes a self-contained editor in `<root>/Editor` instead, opened by its `CodexEditor.exe`: it takes the project in the folders above it. Put that folder into `.gitignore` too.

On the left are the prefabs, and under them the open one's entities; in the middle the 3D view; on the right every component of the selected entity.

- Add a component with ADD COMPONENT, take one off with its x. A change on an entity of a nested prefab is kept in the open file only and shows in amber; right click the component's title to go back.
- The `c` in a component's title copies its values; on any entity, of any open prefab, `v` then pastes them over the same component, or `PASTE <component>` adds it.
- `+ ENTITY`, `+ PREFAB` (then click one in the list), `COPY` (Ctrl+D), `DELETE` (Del). Drag an entity in the tree onto another to hang it there; it stays where it is in the view.
- Left click picks. Handles: `MOVE` (W) arrows and squares, `TURN` (E) a ring round each axis, `SIZE` (R) one handle, as a transform has one scale.
  Ctrl while dragging: whole centimetres, steps of 5 degrees, tenths of the size.
  `OWN AXES` (X) lays the arrows and rings along the entity's own axes instead of the prefab's (the last one picked, with several); Ctrl then steps the way moved, not the place. Arrow keys, Page Up and Page Down nudge by 5 mm (Shift 1 mm, Ctrl 5 cm).
  Alt+click puts the entity on the surface under the mouse.
- Ctrl+click, in the tree or the view, picks several or lets one go. Moving, turning (about the last one picked), size, `COPY`, `DELETE` and pasting a component then go for all of them;
  the inspector shows and changes the last one picked. An entity below another picked one goes along with it once.
  Dragging one of them in the tree hangs all of them under the new parent, each staying where it is in the view; not under one of themselves or what is below it.
- Right drag turns the view, the middle button slides it, F frames all, Shift+F the entity.
- `MAKE IT A PREFAB`: the selected entity and all below it become a prefab file by the name in the box under the search, nested here in their place. Place and turn stay here, its root is at its own origin.
  The file is written at once and undo leaves it. When other prefabs change entities below the one selected, they are listed and it asks for a second click: those changes would be lost.
- Ctrl+S saves, Ctrl+Z and Ctrl+Y undo and redo. Changes not saved when the window closes are taken up at the next start (`.codex/unsaved`).

The prefab files, with the box under the search for the name (`Folder/name`; with the box empty, the button fills in a first guess to change). Undo does not cover these:

- `NEW`: an empty prefab, written with SAVE. `COPY`: a file like the open prefab, unsaved changes included, written at once.
- `RENAME`: the open prefab gets the name, in every prefab that nests it or is made from it too, open ones and their undo steps included. Only the key changes in those files. The `Name` component stays.
- `DELETE`: refused while other prefabs use it; they are listed above the others, to open. Otherwise a second click deletes it; the file goes to `.codex/deleted`.
- The editor knows prefab files only. A game's data, tools and code may name prefab keys too: search the project for the old key after renaming, and before deleting.

- The entities that came with a nested prefab are moved or deleted in that prefab, not here.

`--open <key>`, `--select <name>` and `--capture f.png` open a prefab, pick an entity and take a picture of the window.
Meshes are `.brm`, textures `.btex` or `.png`. The editor edits prefabs; it does not run a game's systems.

### The particle effects

`PARTICLES` (O) shows the game's particle effects in place of the prefabs, to edit as they play; O again goes back. `--particles [Folder/effect]`
starts there. `Docs/Particles.md` has the rest: the files, the fields, checking and picturing effects from the command line.

### The pipelines

`PIPELINES` (P) shows the game's pipelines in place of the prefabs, to look at only; P again goes back. `--pipeline [name]` starts there, with `--capture f.png` for a picture.

Which there are is found, not listed (`Editor/PipelineCatalog.cs`):

- every public static method of `Assemblies` that returns a `PipelineAsset` and needs no argument (optional ones keep their defaults);
- one that needs only a `PipelineAsset` (the part a client predicts, say): it is given the first pipeline its class makes;
- every `*.pipeline.json` under `Content`.

A pipeline put together anywhere else (inside a method of the game's window, or in an assembly not listed) is not shown.

- Left: the pipelines, and every component their systems name with how many do. Click a component to mark its systems; the others go dim, or away with `ONLY ITS SYSTEMS`. The end of a system's row then says what it does with it.
- Middle: the systems by category, in the order they tick. A coloured bar joins batch systems that run as one parallel group (the two colours only tell neighbours apart). `jobs`: it declares its access and may run beside jobs. `off`, `ticks paused`: the entry's flags. Red: no loaded assembly has that system.
- Right: the selected system: its summary and source line (click to open the file), how it runs, what gates it, its group, filters, components and services.

A system is read from its compiled code, never constructed, so this is what its own methods name:

- What the functions it calls do with components is not followed.
- `sets` means a field of the component is assigned there (`=`, `+=`), or the whole of it. A `ref` handed to a function, or a change to a vector's X inside it, shows as `uses`.
- A filter passed through a helper shows the helper's name (`+ Own()`), not what it adds. `may gate`: whether it gates is worked out when the system is made.
- Filters made wholly by a shared helper are missing, so "it ticks every time" may be wrong for such a system.
- Summaries and lines come from the source files as they are now; the rest is from the build. Start the editor again through `Tools/EditProject.ps1` after changing systems.
