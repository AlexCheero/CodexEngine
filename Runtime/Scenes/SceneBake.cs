using System.Globalization;
using System.Text;
using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Terrains;
using CodexEngine.Streaming;
using Foundry.Content;

namespace CodexEngine.Runtime.Scenes;

// (the engine has its own by this name)
using Vector3 = System.Numerics.Vector3;

public sealed class SceneBakeOptions
{
    /// <summary>The folder the paths in <see cref="MeshRef"/> and <see cref="TerrainRef"/> start from.</summary>
    public string Content;
    /// <summary>The side of a run-time cell, in metres; 0: all in one cell, for a scene loaded whole.</summary>
    public float CellSize;
    /// <summary>
    /// Which components the game copies when it spawns: what its <see cref="PrefabLibrary"/> was made with. An entity with one
    /// is spawned; a mesh that is no part of such an entity is scenery. Null: all are copied, and what has a mesh and nothing
    /// else but its name and place, itself and all below it, is scenery.
    /// </summary>
    public Func<Type, bool> Copied;
    /// <summary>Which scenery things collide with, by the entity in the scene's world. Null: all of it.</summary>
    public Func<EcsWorld, int, bool> Solid;
    /// <summary>How far an entity with a <see cref="GroundSnap"/> may be from its place on the ground, in metres.</summary>
    public float GroundSlack = .05f;
    /// <summary>
    /// Called once the scene is sorted into cells, when nothing is wrong with it: the game puts data of its own into them, which
    /// <see cref="SceneCell.Block"/> and <see cref="SceneCells.Block"/> give back. The same scene must give the same bytes.
    /// </summary>
    public Action<SceneBlocks> Blocks;
    /// <summary>What is seen from farther than the cells reach, or null: nothing.</summary>
    public SceneFar Far;
}

/// <summary>
/// The levels of coarser cells a bake makes besides the nearest: in each the scenery that is large enough to be seen from there and a
/// coarser ground. Nothing in them collides or is spawned. What the game spawns is not in them.
/// </summary>
public sealed class SceneFar
{
    /// <summary>How many cells of one level a cell of the next is wide: 2, 4 or 8.</summary>
    public int Factor = 4;
    /// <summary>One number for each level, the nearer first: the radius in metres from which on a piece of scenery is in it.</summary>
    public float[] Smallest = [8];
    /// <summary>The game's say in it, by the entity in the scene's world, the level from 1 on and the radius. Null: <see cref="Smallest"/> alone.</summary>
    public Func<EcsWorld, int, int, float, bool> Shown;
}

/// <summary>Where a game puts its own data into a scene being baked: bytes under a name, which the engine keeps and does not read.</summary>
public sealed class SceneBlocks
{
    internal SceneBlocks(SceneSource source, Terrain ground, float cellSize, Action<(int, int)?, string, byte[]> put, Action<string> error)
    {
        Source = source; Ground = ground; CellSize = cellSize; this.put = put; this.error = error;
    }

    readonly Action<(int, int)?, string, byte[]> put;
    readonly Action<string> error;

    /// <summary>The scene, all of it loaded, with its world and where everything in it stands.</summary>
    public SceneSource Source { get; }
    /// <summary>Its ground, every tile loaded, or null.</summary>
    public Terrain Ground { get; }
    /// <summary>The side of a cell in metres; 0: the scene is one cell, 0, 0.</summary>
    public float CellSize { get; }
    /// <summary>The cells that have something in them so far.</summary>
    public IReadOnlyList<(int X, int Z)> Cells { get; internal init; }

    /// <summary>Puts a block into a cell, which is made if there was nothing in it.</summary>
    public void Put(int cellX, int cellZ, string name, byte[] bytes) => put((cellX, cellZ), name, bytes);
    /// <summary>Puts a block into the scene as a whole.</summary>
    public void Put(string name, byte[] bytes) => put(null, name, bytes);
    /// <summary>Something is wrong with the scene: nothing is written then.</summary>
    public void Error(string what) => error(what);
}

/// <summary>What a bake did, or with <see cref="Errors"/> what is wrong with the scene: then nothing was written.</summary>
public sealed class SceneBakeReport
{
    public readonly List<string> Errors = new();
    /// <summary>In the scene: what is spawned, entities below others not counted; meshes of the scenery; triangles things collide with, and the shapes they are of.</summary>
    public int Cells, FarCells, Spawns, Scenery, Triangles, Shapes, Tiles;
    /// <summary>What all the files take.</summary>
    public long Bytes;
    /// <summary>Files that were not as they are now: written, and deleted.</summary>
    public int Written, Deleted;
    public bool Done => Errors.Count == 0;
    public override string ToString() => Done
        ? $"{Cells} cells, {(FarCells > 0 ? $"{FarCells} to see from far away, " : "")}{Spawns} spawns, {Scenery} meshes of scenery, {Triangles} triangles to collide with in {Shapes} shapes, {Tiles} terrain tiles, {Bytes / 1024:N0} kB; {Written} files written, {Deleted} deleted"
        : $"{Errors.Count} errors, nothing written";
}

/// <summary>
/// The stock bake: a scene's files made into run-time cells <see cref="SceneCells"/> loads. For each cell its scenery as a flat
/// list, the shapes things collide with and where they stand, what to spawn, the terrain tiles it lies on and the game's own blocks.
/// A mesh's shape is one file however often it stands. The same scene gives the same bytes, and only files that differ are
/// written. No device, no window. A game that wants something else writes a bake of its own over <see cref="SceneSource"/>.
/// </summary>
public static class SceneBake
{
    /// <summary>Loads the whole scene and writes it into the folder <paramref name="output"/>, which is the bake's alone: cells and tiles of an earlier bake that are no more go.</summary>
    public static SceneBakeReport Bake(SceneSource source, string output, SceneBakeOptions options)
    {
        if (options.Content == null) throw new ArgumentException($"no {nameof(SceneBakeOptions.Content)} folder");
        if (options.Far is { } far && (options.CellSize == 0 || far.Factor is not (2 or 4 or 8) || far.Smallest.Length is < 1 or > 8)) throw new ArgumentException("far levels: one to eight, each 2, 4 or 8 cells wide, in a scene with cells");
        if (!(options.CellSize >= 0)) throw new ArgumentException($"the cell size is {options.CellSize}");
        if (File.Exists(Path.Combine(output, SceneSource.MainFile))) throw new ArgumentException($"{output} is a scene's own folder: a bake goes into another");
        return new Baking(source, output, options).Run();
    }

    /// <summary>The cells an earlier bake left in a folder and their size, or null: there is none that this reads. For a tool that shows them.</summary>
    public static (float CellSize, IReadOnlyList<(int X, int Z)> Cells)? CellsIn(string folder)
    {
        if (!File.Exists(Path.Combine(folder, BakedScene.File))) return null;
        try
        {
            var scene = BakedScene.Read(folder);
            return (scene.CellSize, scene.CellFiles.Keys.Select(k => k.Split('_')).Select(k => (int.Parse(k[0], CultureInfo.InvariantCulture), int.Parse(k[1], CultureInfo.InvariantCulture))).ToArray());
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { return null; }
    }

    /// <summary>A mesh's shape as a file, what that is called, and a ball round it.</summary>
    sealed record Solid(byte[] File, string Name, int Triangles, Vector3 Center, float Radius);

    /// <summary>A cell being filled.</summary>
    sealed class Filling
    {
        public readonly List<SceneryItem> Scenery = new();
        public readonly List<SceneryKind> Kinds = new();
        public readonly SortedDictionary<string, byte[]> Blocks = new(StringComparer.Ordinal);
        public readonly List<BakedSpawn> Spawns = new();
        public readonly SortedDictionary<string, string> Prefabs = new(StringComparer.Ordinal);
        public readonly List<(int X, int Z)> Tiles = new();
    }

    /// <summary>A far cell being filled.</summary>
    sealed class Distant
    {
        public readonly List<(SceneryItem Item, SceneryKind Kind, (int X, int Z) Home, string File)> Scenery = new();
    }

    sealed class Baking(SceneSource source, string output, SceneBakeOptions options)
    {
        readonly SceneBakeReport report = new();
        readonly SortedDictionary<(int X, int Z), Filling> cells = new();
        readonly SortedDictionary<(int Level, int X, int Z), Distant> distant = new();
        readonly Dictionary<int, Solid> meshes = new();
        /// <summary>The shapes something stands for, by their names.</summary>
        readonly SortedDictionary<string, byte[]> shapes = new(StringComparer.Ordinal);
        readonly EcsWorld world = source.World;
        /// <summary>The components that make an entity more than scenery.</summary>
        readonly Func<Type, bool> live = options.Copied ?? (type => type != typeof(MeshRef));
        TerrainFiles groundFiles;
        Terrain ground;

        public SceneBakeReport Run()
        {
            foreach (var (x, z) in source.Cells.ToArray()) foreach (string file in source.FilesIn(x, z).ToArray()) Load(file, () => source.LoadFile(file));
            foreach (string layer in source.Layers.ToArray()) Load(SceneSource.FileOfLayer(layer), () => source.LoadLayer(layer));
            Transforms.Update(world, source.Root);
            OpenGround();

            // The root: what it has itself for the game, and as a nested prefab what that has.
            var inside = new List<int>();
            foreach (int top in world.ChildrenOf(source.Root))
                if (source.NodeOf(top).Inside) inside.Add(top);
                // (a generated layer with the scene's changes: as if they were made in its file)
                else if (source.NodeOf(top).Layer != null) foreach (var (id, nodes) in source.Overridden(top)) Take(id, nodes);
                else Take(top);
            var root = RootCell(inside);
            foreach (int top in inside) Flatten(top);
            if (source.IsScenery(source.Root, live)) Flat(source.Root);
            foreach (int id in Tree(source.Root)) Check(id);

            if (ground != null) foreach (var tile in ground.Tiles.OrderBy(t => (t.X, t.Z))) Lay(tile);
            if (report.Errors.Count == 0 && options.Blocks != null)
                options.Blocks(new SceneBlocks(source, ground, options.CellSize, Put, report.Errors.Add) { Cells = cells.Keys.ToArray() });
            if (report.Errors.Count == 0) Write(root);
            return report;

            void Put((int, int)? cell, string name, byte[] bytes)
            {
                if (string.IsNullOrEmpty(name) || bytes == null) throw new ArgumentException("a block has a name and bytes");
                if (options.CellSize == 0 && cell is { } at && at != (0, 0)) throw new ArgumentException($"the scene is one cell, 0, 0: there is no {at}");
                var blocks = cell is { } key ? CellAt(key).Blocks : (root ??= new BakedCell()).Blocks;
                if (!blocks.TryAdd(name, bytes)) throw new ArgumentException($"there is a block {name} in {(cell is { } there ? $"cell {there}" : "the scene")} already");
            }
        }

        void Load(string file, Action load)
        {
            try { load(); }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                var wrong = source.Wrong(file);
                if (wrong.Count > 0) report.Errors.AddRange(wrong); else report.Errors.Add(e.Message);
            }
        }

        void Error(int id, string what)
        {
            string name = world.Have<Name>(id) && !world.Get<Name>(id).Value.IsEmpty ? $" ({world.Get<Name>(id).Value})" : "";
            report.Errors.Add($"{source.Name}, {source.FileOf(id)}: entity {source.NodeOf(id).Path}{name}: {what}");
        }

        // ------------------------------------------------------------ the checks
        void Check(int id)
        {
            foreach (var change in source.NodeOf(id).Lost ?? [])
                Error(id, $"it changes {change.Node} inside the prefab {source.NodeOf(id).Prefab}, which has no such entity");
            if (ground == null || id == source.Root) return;
            var at = world.Get<WorldTransform>(id);
            bool own = world.ParentOf(id) is var up && (up == source.Root ? source.NodeOf(id).Layer == null : source.NodeOf(up) is { Layer: not null, Inside: false }), snaps = world.Have<GroundSnap>(id);
            if (!own && !snaps) return;
            var seat = at;
            if (!GroundSeat.TrySeat(ground, snaps ? world.Get<GroundSnap>(id) : default, ref seat) && ground.Covers(at.Position.X, at.Position.Z))
            {
                if (snaps) Error(id, string.Create(CultureInfo.InvariantCulture, $"it stands on the ground, which has a hole at {at.Position.X:0.##}, {at.Position.Z:0.##}"));
            }
            else if (!ground.Covers(at.Position.X, at.Position.Z)) Error(id, string.Create(CultureInfo.InvariantCulture, $"it stands at {at.Position.X:0.##}, {at.Position.Z:0.##}, outside the terrain"));
            else if (snaps && MathF.Abs(seat.Position.Y - at.Position.Y) > options.GroundSlack)
                Error(id, string.Create(CultureInfo.InvariantCulture, $"it stands on the ground, and is {MathF.Abs(seat.Position.Y - at.Position.Y):0.##} m {(at.Position.Y > seat.Position.Y ? "above" : "below")} its place there"));
        }

        void OpenGround()
        {
            foreach (int id in Tree(source.Root))
            {
                if (!world.Have<TerrainRef>(id) || world.Get<TerrainRef>(id).Folder is not { IsEmpty: false } folder) continue;
                try
                {
                    groundFiles = new TerrainFiles(Path.Combine(options.Content, folder.ToString()));
                    var all = new Terrain(groundFiles.Settings);
                    foreach (var (x, z) in groundFiles.Tiles) all.Add(groundFiles.Load(x, z));
                    ground = all;
                }
                catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException) { Error(id, "its terrain: " + e.Message); }
                return;
            }
        }

        // ------------------------------------------------------------ sorting what there is
        (int X, int Z) KeyAt(Vector3 at) => options.CellSize > 0 ? ((int)MathF.Floor(at.X / options.CellSize), (int)MathF.Floor(at.Z / options.CellSize)) : (0, 0);
        Filling CellAt(Vector3 at) => CellAt(KeyAt(at));

        /// <summary>The far cell over one of the nearest.</summary>
        Distant FarCellAt(int level, (int X, int Z) near)
        {
            var key = (level, X: near.X, Z: near.Z);
            for (int i = 0; i < level; i++) key = (level, (int)Math.Floor(key.X / (double)options.Far.Factor), (int)Math.Floor(key.Z / (double)options.Far.Factor));
            return distant.TryGetValue(key, out var cell) ? cell : distant[key] = new Distant();
        }

        Filling CellAt((int, int) key) => cells.TryGetValue(key, out var cell) ? cell : cells[key] = new Filling();

        /// <summary>One of the topmost entities with all below it.</summary>
        /// <param name="nodes">What it is in the files, if that is known.</param>
        void Take(int top, List<PrefabNode> nodes = null)
        {
            bool lives = false, mesh = false, named = false;
            foreach (int id in Tree(top))
            {
                lives |= source.Lives(id, live);
                mesh |= world.Have<MeshRef>(id);
                named |= world.Have<Name>(id) && (options.Copied?.Invoke(typeof(Name)) ?? true);
            }
            // (a name alone is a mark for the game to find, unless it is that of something to look at)
            bool spawned = lives || !mesh && named;
            if (spawned)
            {
                var place = world.Get<WorldTransform>(top);
                var cell = CellAt(place.Position);
                cell.Spawns.Add(SpawnOf(nodes ?? source.BranchOf(top), in place, cell.Prefabs));
                report.Spawns++;
            }
            // (without the game's word on what is copied, a tree that is spawned is spawned with all its meshes)
            if (!spawned || options.Copied != null) Flatten(top);
        }

        /// <summary>An entity and all below it.</summary>
        List<int> Tree(int top)
        {
            var all = new List<int> { top };
            foreach (int id in world.DescendantsOf(top)) all.Add(id);
            return all;
        }

        BakedCell RootCell(List<int> inside)
        {
            bool lives = source.Lives(source.Root, live);
            foreach (int top in inside) foreach (int id in Tree(top)) lives |= source.Lives(id, live);
            if (!lives) return null;
            var cell = new BakedCell();
            var branch = source.RootNodes();
            foreach (string own in new[] { nameof(SceneGrid), nameof(TerrainRef) }) branch[0].Components.Remove(own);
            cell.Spawns = [SpawnOf(branch, world.Get<WorldTransform>(source.Root), cell.Prefabs)];
            return cell;
        }

        /// <summary>
        /// A tree as a spawn: the library's prefab when it is one as it is; else a prefab of the scene's own, called by what is in
        /// it, so things that are the same share one.
        /// </summary>
        BakedSpawn SpawnOf(List<PrefabNode> branch, in WorldTransform place, SortedDictionary<string, string> prefabs)
        {
            var spawn = new BakedSpawn { At = place, Ids = branch.ConvertAll(n => n.Id).ToArray() };
            int free = 1;
            var nodes = PrefabFile.Copies(branch, ref free);
            var top = nodes[0];
            top.Parent = "";
            // Where it stands is the spawn's to say, and how the scene's files are kept is nothing to the game, unless it asks.
            if (top.Components.Remove(nameof(LocalTransform)) && top.Prefab == null) top.Components[nameof(LocalTransform)] = new();
            foreach (var type in new[] { typeof(SceneLayer), typeof(SymmetryOf) }) if (options.Copied?.Invoke(type) != true) top.Components.Remove(type.Name);
            if (top is { Prefab: not null, Components.Count: 0, Removed.Count: 0, Inside.Count: 0 } && nodes.Count == 1) return spawn with { Prefab = top.Prefab };
            string text = new PrefabFile { Nodes = nodes }.ToText();
            string key = $"{source.Name}#{BakedScene.HashOf(Encoding.UTF8.GetBytes(text))}";
            prefabs[key] = text;
            return spawn with { Prefab = key, Made = true };
        }

        // ------------------------------------------------------------ scenery
        void Flatten(int top) { foreach (int id in Tree(top)) if (source.IsScenery(id, live)) Flat(id); }

        void Flat(int id)
        {
            ref readonly var mesh = ref world.Get<MeshRef>(id);
            if (mesh.Mesh.IsEmpty || MeshOf(id, mesh.Mesh) is not { } solid) return;
            var at = world.Get<WorldTransform>(id);
            var center = On(in at, solid.Center);
            var cell = CellAt(center);
            cell.Scenery.Add(new SceneryItem
            {
                Mesh = mesh.Mesh, At = at, Tint = mesh.Tint, Opacity = mesh.Opacity, Center = center, Radius = solid.Radius * MathF.Abs(at.Scale), StableId = source.StableIdOf(id),
            });
            report.Scenery++;
            // (one of no size has nothing to run into)
            bool collides = solid.Triangles > 0 && at.Scale != 0 && options.Solid?.Invoke(world, id) != false;
            cell.Kinds.Add(new(mesh.Mesh.ToString(), mesh.Tint, mesh.Opacity, solid.Center, solid.Radius, collides ? solid.Name : null));
            if (options.Far is { } far)
            {
                float radius = solid.Radius * MathF.Abs(at.Scale);
                var home = KeyAt(center);
                for (int level = 1; level <= far.Smallest.Length; level++)
                    if (radius >= far.Smallest[level - 1] && far.Shown?.Invoke(world, id, level, radius) != false)
                        FarCellAt(level, home).Scenery.Add((cell.Scenery[^1], cell.Kinds[^1] with { Shape = null }, home, source.FileOf(id)));
            }
            if (!collides) return;
            shapes[solid.Name] = solid.File;
            report.Triangles += solid.Triangles;
        }

        static Vector3 On(in WorldTransform at, Vector3 p) => BakedCell.On(in at, p);

        /// <summary>A mesh's shape, or null: there is none to read, which is said of the first entity that has it.</summary>
        Solid MeshOf(int id, Symbol mesh)
        {
            if (meshes.TryGetValue(mesh.Id, out var known)) return known;
            Geometry read;
            try { read = Geometry.Read(Path.Combine(options.Content, mesh.ToString())); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Error(id, $"its mesh {mesh}: {e.Message}");
                return meshes[mesh.Id] = null;
            }
            // (a drawn mesh has a corner several times, for each way it faces)
            var corners = new List<Vector3>();
            var found = new Dictionary<Vector3, int>();
            var to = new int[read.Colors.Length];
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            for (int i = 0; i < to.Length; i++)
            {
                var p = new Vector3(read.Positions[3 * i], read.Positions[3 * i + 1], read.Positions[3 * i + 2]);
                min = Vector3.Min(min, p); max = Vector3.Max(max, p);
                if (!found.TryGetValue(p, out to[i])) { found[p] = to[i] = corners.Count; corners.Add(p); }
            }
            if (corners.Count == 0) return meshes[mesh.Id] = null;
            var file = new BakedShape { Corners = corners.ToArray(), Indices = Array.ConvertAll(read.Indices, i => to[i]) }.ToBytes();
            return meshes[mesh.Id] = new(file, BakedScene.HashOf(file), read.Indices.Length / 3, (min + max) / 2, Vector3.Distance(min, max) / 2);
        }

        // ------------------------------------------------------------ the terrain
        /// <summary>A tile belongs to every cell it reaches into.</summary>
        void Lay(TerrainTile tile)
        {
            report.Tiles++;
            if (options.CellSize == 0) { CellAt((0, 0)).Tiles.Add((tile.X, tile.Z)); return; }
            float size = ground.Settings.TileSize;
            int x0 = (int)MathF.Floor(tile.X * size / options.CellSize), x1 = (int)MathF.Ceiling((tile.X + 1) * size / options.CellSize);
            int z0 = (int)MathF.Floor(tile.Z * size / options.CellSize), z1 = (int)MathF.Ceiling((tile.Z + 1) * size / options.CellSize);
            for (int x = x0; x < x1; x++) for (int z = z0; z < z1; z++) CellAt((x, z)).Tiles.Add((tile.X, tile.Z));
        }

        // ------------------------------------------------------------ the files
        void Write(BakedCell root)
        {
            var writer = new SceneWriter(output, source.Name, options.CellSize, default, options.Far?.Smallest.Length ?? 0, options.Far?.Factor ?? 4);
            if (groundFiles != null)
            {
                writer.Ground(ground.Settings);
                foreach (var tile in ground.Tiles) writer.Tile(tile);
            }
            if (root != null) writer.Root(root);
            foreach (var (name, file) in shapes) writer.Shape(name, file);
            report.Shapes = shapes.Count;
            foreach (var (at, cell) in cells)
                writer.Cell(new(at.X, at.Z, 0), new()
                {
                    Scenery = cell.Scenery.ToArray(), Prefabs = cell.Prefabs, Spawns = cell.Spawns.ToArray(), Tiles = cell.Tiles.ToArray(), Blocks = cell.Blocks,
                }, cell.Kinds);
            report.Cells = cells.Count;
            // (a far cell for each with ground too)
            if (options.Far != null && ground != null)
                foreach (var (at, cell) in cells) if (cell.Tiles.Count > 0) for (int level = 1; level <= options.Far.Smallest.Length; level++) FarCellAt(level, at);
            var stamps = distant.Count > 0 ? new SourceStamps(source.Folder, source.Prefabs, groundFiles?.Folder) : null;
            stamps?.Refresh();
            foreach (var (at, cell) in distant)
            {
                var key = new CellKey(at.X, at.Z, at.Level);
                var sorted = cell.Scenery.OrderBy(s => (s.Home.Z, s.Home.X)).ToArray();
                double side = options.CellSize * Math.Pow(options.Far.Factor, at.Level);
                var from = stamps.Under(source.CellSizeOfFiles, (float)(at.X * side), (float)(at.Z * side), (float)((at.X + 1) * side), (float)((at.Z + 1) * side));
                // (and those of its things that are of no cell, or of one beside it)
                var places = new Dictionary<string, int>(StringComparer.Ordinal);
                var named = new List<(string, ulong)>(from.Files);
                for (int i = 0; i < named.Count; i++) places[named[i].Item1] = i;
                from.FileOf = Array.ConvertAll(sorted, s => { if (!places.TryGetValue(s.File, out int place)) { places[s.File] = place = named.Count; named.Add((s.File, 0)); } return place; });
                from.Files = named.ToArray();
                writer.Cell(key, new()
                {
                    Scenery = Array.ConvertAll(sorted, s => s.Item), Homes = SceneWriter.Homes(sorted.Select(s => s.Home)),
                    Ground = ground == null ? [] : writer.TilesUnder(key).Select(t => ground.Tile(t.X, t.Z)).Where(t => t != null).Select(t => FarGround.Tile(ground, writer.FarGroundSettings(at.Level), t)).ToArray(),
                    Blocks = { [FarSources.Block] = from.ToBytes() },
                }, Array.ConvertAll(sorted, s => s.Kind));
            }
            report.FarCells = distant.Count;
            writer.Finish();
            (report.Bytes, report.Written, report.Deleted) = (writer.Bytes, writer.Written, writer.Deleted);
        }
    }
}
