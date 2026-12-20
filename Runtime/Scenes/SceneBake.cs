using System.Globalization;
using System.Text;
using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Terrains;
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
}

/// <summary>What a bake did, or with <see cref="Errors"/> what is wrong with the scene: then nothing was written.</summary>
public sealed class SceneBakeReport
{
    public readonly List<string> Errors = new();
    /// <summary>In the scene: what is spawned, entities below others not counted; meshes of the scenery; triangles things collide with.</summary>
    public int Cells, Spawns, Scenery, Triangles, Tiles;
    /// <summary>Files that were not as they are now: written, and deleted.</summary>
    public int Written, Deleted;
    public bool Done => Errors.Count == 0;
    public override string ToString() => Done
        ? $"{Cells} cells, {Spawns} spawns, {Scenery} meshes of scenery, {Triangles} triangles to collide with, {Tiles} terrain tiles; {Written} files written, {Deleted} deleted"
        : $"{Errors.Count} errors, nothing written";
}

/// <summary>
/// The stock bake: a scene's files made into run-time cells <see cref="SceneCells"/> loads. For each cell its scenery as a flat
/// list, one mesh to collide with, what to spawn, and the terrain tiles it lies on. The same scene gives the same bytes, and
/// only files that differ are written. No device, no window. A game that wants something else writes a bake of its own over
/// <see cref="SceneSource"/>.
/// </summary>
public static class SceneBake
{
    /// <summary>Loads the whole scene and writes it into the folder <paramref name="output"/>, which is the bake's alone: cells and tiles of an earlier bake that are no more go.</summary>
    public static SceneBakeReport Bake(SceneSource source, string output, SceneBakeOptions options)
    {
        if (options.Content == null) throw new ArgumentException($"no {nameof(SceneBakeOptions.Content)} folder");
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

    /// <summary>A mesh's corners, each once, and a ball round it.</summary>
    sealed record Solid(Vector3[] Corners, int[] Indices, Vector3 Center, float Radius);

    /// <summary>A cell being filled.</summary>
    sealed class Filling
    {
        public readonly List<SceneryItem> Scenery = new();
        public readonly List<float> Positions = new();
        public readonly List<int> Indices = new();
        public readonly List<BakedSpawn> Spawns = new();
        public readonly SortedDictionary<string, string> Prefabs = new(StringComparer.Ordinal);
        public readonly List<(int X, int Z)> Tiles = new();
    }

    sealed class Baking(SceneSource source, string output, SceneBakeOptions options)
    {
        readonly SceneBakeReport report = new();
        readonly SortedDictionary<(int X, int Z), Filling> cells = new();
        readonly Dictionary<int, Solid> meshes = new();
        readonly EcsWorld world = source.World;
        /// <summary>The components that make an entity more than scenery.</summary>
        readonly Func<Type, bool> live = options.Copied ?? (type => type != typeof(MeshRef));
        TerrainFiles groundFiles;
        Terrain ground;

        public SceneBakeReport Run()
        {
            foreach (var (x, z) in source.Cells.ToArray()) Load(SceneSource.FileOfCell(x, z), () => source.LoadCell(x, z));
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
            if (report.Errors.Count == 0) Write(root);
            return report;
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
            if (!GroundSeat.TrySeat(ground, snaps ? world.Get<GroundSnap>(id) : default, ref seat)) Error(id, string.Create(CultureInfo.InvariantCulture, $"it stands at {at.Position.X:0.##}, {at.Position.Z:0.##}, outside the terrain"));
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
        Filling CellAt(Vector3 at)
        {
            var key = options.CellSize > 0 ? ((int)MathF.Floor(at.X / options.CellSize), (int)MathF.Floor(at.Z / options.CellSize)) : (0, 0);
            return CellAt(key);
        }

        Filling CellAt((int, int) key) => cells.TryGetValue(key, out var cell) ? cell : cells[key] = new Filling();

        Vector3 Corner((int X, int Z) key) => new(key.X * options.CellSize, 0, key.Z * options.CellSize);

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
            if (options.Solid?.Invoke(world, id) == false) return;
            var corner = options.CellSize > 0 ? Corner(((int)MathF.Floor(center.X / options.CellSize), (int)MathF.Floor(center.Z / options.CellSize))) : default;
            int first = cell.Positions.Count / 3;
            foreach (var p in solid.Corners)
            {
                var q = On(in at, p) - corner;
                cell.Positions.Add(q.X); cell.Positions.Add(q.Y); cell.Positions.Add(q.Z);
            }
            // (turned inside out, its triangles face the other way)
            bool mirrored = at.Scale < 0;
            for (int i = 0; i + 2 < solid.Indices.Length; i += 3)
            {
                cell.Indices.Add(first + solid.Indices[i]);
                cell.Indices.Add(first + solid.Indices[i + (mirrored ? 2 : 1)]);
                cell.Indices.Add(first + solid.Indices[i + (mirrored ? 1 : 2)]);
            }
            report.Triangles += solid.Indices.Length / 3;
        }

        static Vector3 On(in WorldTransform at, Vector3 p) => at.Position + Vector3.Transform(p * at.Scale, at.Rotation);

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
            return meshes[mesh.Id] = corners.Count == 0 ? null : new(corners.ToArray(), Array.ConvertAll(read.Indices, i => to[i]), (min + max) / 2, Vector3.Distance(min, max) / 2);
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
            var scene = new BakedScene { Scene = source.Name, CellSize = options.CellSize };
            var there = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { BakedScene.File };
            bool again = File.Exists(Path.Combine(output, BakedScene.File));
            // (the list last: it says that the others are all there)
            if (groundFiles != null) Ground(scene, there);
            if (root != null) scene.Root = Put(BakedScene.RootFile, root.ToBytes());
            foreach (var (at, cell) in cells)
            {
                var baked = new BakedCell
                {
                    Corner = Corner(at), Scenery = cell.Scenery.ToArray(), Positions = cell.Positions.ToArray(), Indices = cell.Indices.ToArray(),
                    Prefabs = cell.Prefabs, Spawns = cell.Spawns.ToArray(), Tiles = cell.Tiles.ToArray(),
                };
                string key = BakedScene.Key(at.X, at.Z);
                scene.CellFiles[key] = Put($"{BakedScene.Cells}/{key}{BakedScene.CellEnding}", baked.ToBytes());
            }
            report.Cells = cells.Count;
            Put(BakedScene.File, Encoding.UTF8.GetBytes(scene.ToText()));
            foreach (string sub in new[] { "", BakedScene.Cells, BakedScene.Terrain })
                if (again && Directory.Exists(Path.Combine(output, sub)))
                    foreach (string path in Directory.GetFiles(Path.Combine(output, sub)))
                        if (!there.Contains((sub == "" ? "" : sub + "/") + Path.GetFileName(path)) && (sub == BakedScene.Terrain || path.EndsWith(BakedScene.CellEnding, StringComparison.OrdinalIgnoreCase)))
                        { File.Delete(path); report.Deleted++; }

            string Put(string name, byte[] bytes)
            {
                there.Add(name);
                if (BakedScene.Write(Path.Combine(output, name.Replace('/', Path.DirectorySeparatorChar)), bytes)) report.Written++;
                return BakedScene.HashOf(bytes);
            }

            void Ground(BakedScene scene, HashSet<string> there)
            {
                // The terrain's folder as it is. A tile is known by its files, and by its materials, which are in the list of all.
                var files = Directory.GetFiles(groundFiles.Folder).Where(f => !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal);
                var tiles = new SortedDictionary<string, StringBuilder>(StringComparer.Ordinal);
                foreach (var tile in ground.Tiles) tiles[BakedScene.Key(tile.X, tile.Z)] = new StringBuilder(string.Join('|', tile.Materials));
                foreach (string path in files)
                {
                    string name = Path.GetFileName(path), stem = Path.GetFileNameWithoutExtension(name);
                    string hash = Put($"{BakedScene.Terrain}/{name}", BakedScene.ReadAll(path));
                    if (name == TerrainFiles.SettingsFile) scene.Ground = hash;
                    else if (stem.Split('_') is { Length: > 2 } words && tiles.TryGetValue($"{words[^2]}_{words[^1]}", out var of)) of.Append('|').Append(name).Append(hash);
                }
                foreach (var (key, text) in tiles) scene.Tiles[key] = BakedScene.HashOf(Encoding.UTF8.GetBytes(text.ToString()));
            }
        }
    }
}
