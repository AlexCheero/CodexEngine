using System.Numerics;
using System.Text;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Terrains;
using CodexEngine.Streaming;

namespace CodexEngine.Runtime.Scenes;

// (the engine has its own by these names)
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

/// <summary>A mesh standing somewhere, for <see cref="SceneWriter"/>.</summary>
/// <param name="Center">The middle of a ball round the mesh, in its own space, and <paramref name="Radius"/> that of the ball.</param>
/// <param name="StableId">The number the game knows it by.</param>
public readonly record struct SceneryPlace(string Mesh, WorldTransform At, Vector3 Center, float Radius, int StableId)
{
    public Vector3 Tint { get; init; } = Vector3.One;
    public float Opacity { get; init; } = 1;
}

/// <summary>
/// Writes the files of a baked scene. <see cref="SceneBake"/> does it with this, and so can a tool that makes its world by other means than
/// a scene's files: what it writes is loaded by <see cref="SceneCells"/> and read by <see cref="SceneReader"/> like any other.
/// First the ground's settings, then tiles and cells in any order, then <see cref="Finish"/>. Not for several threads at once.
/// </summary>
public sealed class SceneWriter
{
    readonly string output;
    readonly BakedScene scene;
    readonly HashSet<string> there = new(StringComparer.OrdinalIgnoreCase) { BakedScene.File };
    readonly bool again;
    TerrainSettings ground;
    TerrainSettings[] farGrounds = [];

    /// <param name="output">A folder of its own: files of an earlier bake that are no more go.</param>
    /// <param name="cellSize">The side of a cell, in metres; 0: all is one cell.</param>
    /// <param name="origin">Where cell 0, 0 begins. (The ground's tiles are counted from the world's origin.)</param>
    /// <param name="farLevels">How many coarser levels there are, each of cells <paramref name="farFactor"/> times as wide as the one before.</param>
    public SceneWriter(string output, string name, float cellSize, Vector2 origin = default, int farLevels = 0, int farFactor = 4)
    {
        if (farLevels < 0 || farLevels > 8 || farLevels > 0 && (cellSize <= 0 || farFactor is not (2 or 4 or 8))) throw new ArgumentException($"{farLevels} far levels, each {farFactor} cells wide: cells with a size, 2, 4 or 8");
        this.output = output;
        scene = new() { Scene = name, CellSize = cellSize, OriginX = origin.X, OriginZ = origin.Y, FarFactor = farLevels > 0 ? farFactor : 1 };
        for (int i = 0; i < farLevels; i++) scene.Far.Add(new(StringComparer.Ordinal));
        again = File.Exists(Path.Combine(output, BakedScene.File));
    }

    /// <summary>What all the files take.</summary>
    public long Bytes { get; private set; }
    /// <summary>Files that were not as they are now.</summary>
    public int Written { get; private set; }
    public int Deleted { get; private set; }

    string Put(string name, byte[] bytes)
    {
        there.Add(name);
        Bytes += bytes.Length;
        if (BakedScene.Write(Path.Combine(output, name.Replace('/', Path.DirectorySeparatorChar)), bytes)) Written++;
        return BakedScene.HashOf(bytes);
    }

    public void Ground(TerrainSettings settings)
    {
        ground = settings;
        farGrounds = scene.FarGrounds(settings);
        scene.Ground = Put($"{BakedScene.Terrain}/{TerrainFiles.SettingsFile}", Encoding.UTF8.GetBytes(settings.ToJson()));
    }

    /// <summary>The settings a far level's tiles are to have, from 1 on (<see cref="FarGround"/>).</summary>
    public TerrainSettings FarGroundSettings(int level) => farGrounds[level - 1];

    public void Tile(TerrainTile tile)
    {
        Terrain.CheckSizes(ground, tile);
        string key = BakedScene.Key(tile.X, tile.Z);
        scene.Tiles[key] = Put($"{BakedScene.Terrain}/{key}{BakedTile.Ending}", BakedTile.ToBytes(ground, tile));
    }

    /// <summary>The tiles of the ground that a cell reaches into.</summary>
    public IEnumerable<(int X, int Z)> TilesUnder(CellKey key)
    {
        double side = scene.SizeOf(key.Level), tile = ground.TileSize, x = scene.OriginX + key.X * side, z = scene.OriginZ + key.Z * side;
        // (an origin in metres need not be one to the last bit)
        for (int i = (int)Math.Floor(x / tile + 1e-4); i < (int)Math.Ceiling((x + side) / tile - 1e-4); i++)
            for (int j = (int)Math.Floor(z / tile + 1e-4); j < (int)Math.Ceiling((z + side) / tile - 1e-4); j++) yield return (i, j);
    }

    /// <summary>A cell of things to look at, the tiles it lies on and the game's own data.</summary>
    public void Cell(CellKey key, IReadOnlyList<SceneryPlace> scenery, IEnumerable<(int X, int Z)> tiles = null, IReadOnlyDictionary<string, byte[]> blocks = null)
    {
        if (key.Level != 0) throw new ArgumentException($"{key} is a far cell ({nameof(FarCell)})");
        Put(key, scenery, new BakedCell { Tiles = tiles?.ToArray() ?? [] }, blocks);
    }

    /// <summary>A cell to see from far away. Each piece says the nearest cell it stands in: it is drawn while that one is not there, nor any level's between.</summary>
    /// <param name="tiles">The coarser ground (<see cref="FarGroundSettings"/>).</param>
    public void FarCell(CellKey key, IReadOnlyList<(SceneryPlace Place, int HomeX, int HomeZ)> scenery, IEnumerable<TerrainTile> tiles = null, IReadOnlyDictionary<string, byte[]> blocks = null)
    {
        if (key.Level < 1 || key.Level > scene.Far.Count) throw new ArgumentException($"{key}: there are {scene.Far.Count} far levels");
        var sorted = scenery.OrderBy(s => (s.HomeZ, s.HomeX)).ToArray();
        Put(key, Array.ConvertAll(sorted, s => s.Place), new BakedCell { Homes = Homes(sorted.Select(s => (s.HomeX, s.HomeZ))), Ground = tiles?.ToArray() ?? [] }, blocks);
    }

    void Put(CellKey key, IReadOnlyList<SceneryPlace> scenery, BakedCell cell, IReadOnlyDictionary<string, byte[]> blocks)
    {
        cell.Scenery = scenery.Select(s => new SceneryItem { At = s.At, StableId = s.StableId }).ToArray();
        foreach (var (name, bytes) in blocks ?? new Dictionary<string, byte[]>()) cell.Blocks[name] = bytes;
        Cell(key, cell, scenery.Select(s => new SceneryKind(s.Mesh, s.Tint, s.Opacity, s.Center, s.Radius, null)).ToArray());
    }

    /// <summary>The homes of scenery sorted by them.</summary>
    internal static SceneryHome[] Homes(IEnumerable<(int X, int Z)> sorted)
    {
        var homes = new List<SceneryHome>();
        foreach (var (x, z) in sorted)
            if (homes.Count > 0 && homes[^1] is var last && last.X == x && last.Z == z) homes[^1] = last with { Count = last.Count + 1 };
            else homes.Add(new(x, z, 1));
        return homes.ToArray();
    }

    /// <param name="kinds">What each piece of its scenery is.</param>
    internal void Cell(CellKey key, BakedCell cell, IReadOnlyList<SceneryKind> kinds)
    {
        float side = scene.SizeOf(key.Level);
        cell.Corner = new(scene.OriginX + key.X * side, 0, scene.OriginZ + key.Z * side);
        scene.Level(key.Level)[BakedScene.Key(key.X, key.Z)] = Put(BakedScene.FileOf(key), cell.ToBytes(kinds, key.Level > 0 && ground != null ? farGrounds[key.Level - 1] : null));
    }

    internal void Root(BakedCell root) => scene.Root = Put(BakedScene.RootFile, root.ToBytes([]));
    internal void Shape(string name, byte[] file) => Put($"{BakedScene.Shapes}/{name}{BakedShape.Ending}", file);

    /// <summary>Writes the list, which says that the others are all there, and takes away what is no more.</summary>
    public void Finish()
    {
        Put(BakedScene.File, Encoding.UTF8.GetBytes(scene.ToText()));
        if (!again) return;
        foreach (string sub in new[] { "", BakedScene.Cells, BakedScene.Terrain, BakedScene.Shapes }.Concat(Enumerable.Range(1, 8).Select(level => BakedScene.FarCells + level)))
            if (Directory.Exists(Path.Combine(output, sub)))
                foreach (string path in Directory.GetFiles(Path.Combine(output, sub)))
                    if (!there.Contains((sub == "" ? "" : sub + "/") + Path.GetFileName(path)) && (sub is BakedScene.Terrain or BakedScene.Shapes || path.EndsWith(BakedScene.CellEnding, StringComparison.OrdinalIgnoreCase)))
                    { File.Delete(path); Deleted++; }
    }
}

/// <summary>
/// Reads a baked scene's cells and ground with no world to put them into, from any number of threads: for tools, and for a game that makes
/// something of its own of them. <see cref="SceneCells"/> is what puts them into a world.
/// </summary>
public sealed class SceneReader
{
    readonly string folder;
    readonly BakedScene scene;
    readonly TerrainSettings[] farGrounds = [];
    /// <summary>The tiles read last, as long as someone has them or memory is not wanted: cells side by side share them.</summary>
    readonly Dictionary<(int X, int Z), WeakReference<TerrainTile>> tiles = new();

    public SceneReader(string folder)
    {
        this.folder = folder;
        scene = BakedScene.Read(folder);
        if (scene.Ground == null) return;
        Ground = TerrainSettings.Parse(File.ReadAllText(Path.Combine(folder, BakedScene.Terrain, TerrainFiles.SettingsFile)));
        farGrounds = scene.FarGrounds(Ground);
    }

    /// <summary>Whether a folder has a baked scene.</summary>
    public static bool IsThere(string folder) => File.Exists(Path.Combine(folder, BakedScene.File));

    public string Scene => scene.Scene;
    public float CellSize => scene.CellSize;
    public Vector2 Origin => new(scene.OriginX, scene.OriginZ);
    public int FarLevels => scene.Far.Count;
    public int FarFactor => scene.FarFactor;
    /// <summary>The ground's settings, or null: there is none.</summary>
    public TerrainSettings Ground { get; }
    public TerrainSettings FarGroundSettings(int level) => farGrounds[level - 1];

    public bool Exists(CellKey key) => scene.HashFor(key) != null;

    /// <summary>What is in a cell: its scenery, its blocks, a far one's homes and ground. It spawns nothing and collides with nothing.</summary>
    public SceneCell Read(CellKey key)
    {
        string path = Path.Combine(folder, BakedScene.FileOf(key));
        return new SceneCell(key) { Now = new CellContents(BakedCell.Parse(BakedScene.ReadAll(path), path, key.Level > 0 && Ground != null ? farGrounds[key.Level - 1] : null)) };
    }

    /// <summary>A tile of the ground, which is not to be changed; null: there is none.</summary>
    public TerrainTile Tile(int x, int z)
    {
        string key = BakedScene.Key(x, z);
        if (!scene.Tiles.ContainsKey(key)) return null;
        lock (tiles) if (tiles.TryGetValue((x, z), out var known) && known.TryGetTarget(out var there)) return there;
        string path = Path.Combine(folder, BakedScene.Terrain, key + BakedTile.Ending);
        var tile = BakedTile.Parse(Ground, x, z, BakedScene.ReadAll(path), path);
        lock (tiles) tiles[(x, z)] = new(tile);
        return tile;
    }
}
