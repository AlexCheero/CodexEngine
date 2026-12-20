using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Terrains;
using CodexEngine.Streaming;

namespace CodexEngine.Runtime.Scenes;

// (the engine has its own by this name)
using Vector3 = System.Numerics.Vector3;

/// <summary>A mesh that stands still in a baked scene and is only looked at.</summary>
public struct SceneryItem
{
    public Symbol Mesh;
    public WorldTransform At;
    public Vector3 Tint;
    public float Opacity;
    /// <summary>A ball round it, in the world.</summary>
    public Vector3 Center;
    public float Radius;
    /// <summary>The scene's entity it was (<see cref="SceneSource.StableIdOf"/>).</summary>
    public int StableId;
}

/// <summary>So many pieces of a far cell's scenery, one after the other, have their home in one of the nearest cells: they are drawn while no nearer cell that covers it is in the world.</summary>
public readonly record struct SceneryHome(int X, int Z, int Count);

/// <summary>
/// The list of a baked scene's files with what is in each as a number (a hash): scene.baked.json, written last. Whoever
/// compares it with what is loaded knows what changed.
/// </summary>
sealed class BakedScene
{
    public const string File = "scene.baked.json", CellEnding = ".cell", Cells = "cells", Terrain = "terrain", Shapes = "shapes", RootFile = "root" + CellEnding, FarCells = "far";
    public const int CurrentVersion = 3;

    public int Version { get; set; } = CurrentVersion;
    public string Scene { get; set; }
    /// <summary>0: all in one cell.</summary>
    public float CellSize { get; set; }
    /// <summary>Where cell 0, 0 begins.</summary>
    public float OriginX { get; set; }
    public float OriginZ { get; set; }
    /// <summary>How many cells of one level a cell of the next is wide.</summary>
    public int FarFactor { get; set; } = 1;
    /// <summary>The cells to see from far away, level after level, as <see cref="CellFiles"/> for the nearest.</summary>
    public List<SortedDictionary<string, string>> Far { get; set; } = new();
    /// <summary>What the root has for the game, or null: nothing.</summary>
    public string Root { get; set; }
    /// <summary>The terrain's settings, or null: there is none.</summary>
    public string Ground { get; set; }
    public SortedDictionary<string, string> CellFiles { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, string> Tiles { get; set; } = new(StringComparer.Ordinal);

    static readonly JsonSerializerOptions Format = new() { WriteIndented = true };

    public string ToText() => JsonSerializer.Serialize(this, Format);

    public static BakedScene Read(string folder)
    {
        string path = Path.Combine(folder, File);
        try
        {
            var read = JsonSerializer.Deserialize<BakedScene>(ReadAll(path));
            return read?.Version == CurrentVersion ? read : throw new InvalidDataException($"version {read?.Version}, this reads {CurrentVersion}: bake the scene again");
        }
        catch (Exception e) when (e is JsonException or InvalidDataException) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    /// <summary>The files of a level's cells.</summary>
    public SortedDictionary<string, string> Level(int level) => level == 0 ? CellFiles : level > 0 && level <= Far.Count ? Far[level - 1] : null;
    /// <summary>What is in a cell's file, or null: there is no such cell.</summary>
    public string HashFor(CellKey key) => Level(key.Level)?.GetValueOrDefault(Key(key.X, key.Z));
    public static string FileOf(CellKey key) => $"{(key.Level == 0 ? Cells : FarCells + key.Level.ToString(CultureInfo.InvariantCulture))}/{Key(key.X, key.Z)}{CellEnding}";
    /// <summary>The side of a level's cells.</summary>
    public float SizeOf(int level) => CellSize * Wide(level);
    /// <summary>How many of the nearest cells a level's are wide.</summary>
    public int Wide(int level) { int wide = 1; for (; level > 0; level--) wide *= FarFactor; return wide; }
    /// <summary>The coarser grounds, one for each far level.</summary>
    public TerrainSettings[] FarGrounds(TerrainSettings ground) => Enumerable.Range(1, Far.Count).Select(level => FarGround.Settings(ground, Wide(level))).ToArray();

    public static string Key(int x, int z) => string.Create(CultureInfo.InvariantCulture, $"{x}_{z}");
    public static string CellPath(string folder, string key) => Path.Combine(folder, Cells, key + CellEnding);
    public static string HashOf(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes).AsSpan(0, 8));

    /// <summary>A file's bytes; whoever writes it anew meanwhile can.</summary>
    public static byte[] ReadAll(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Writes a file, the whole of it or nothing, unless it is so already. True: it was written.</summary>
    public static bool Write(string path, byte[] bytes)
    {
        if (System.IO.File.Exists(path) && new FileInfo(path).Length == bytes.Length && ReadAll(path).AsSpan().SequenceEqual(bytes)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + ".tmp";
        System.IO.File.WriteAllBytes(temporary, bytes);
        for (int left = 20; ; left--)
            try { System.IO.File.Move(temporary, path, true); return true; }
            // (something is looking at the old one just now)
            catch (Exception e) when (left > 0 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
    }
}

/// <summary>One thing a baked cell spawns: a prefab, where, and which of the scene's entities its parts are.</summary>
struct BakedSpawn
{
    /// <summary>A prefab of the library, or with <see cref="Made"/> one of the cell's own (<see cref="BakedCell.Prefabs"/>).</summary>
    public string Prefab;
    public bool Made;
    public WorldTransform At;
    /// <summary>The scene's id of the prefab's root; for a made one those of its nodes, in their order.</summary>
    public int[] Ids;

    /// <summary>What an entity of the spawned tree is in the scene, by its path in the prefab.</summary>
    public readonly int StableId(string path, bool root)
    {
        // (a library prefab stands under one id: its root is that, the others are inside it)
        if (!Made) return root ? Ids[0] : SceneSource.StableId(Ids[0], path);
        int cut = path.IndexOf('/');
        int own = Ids[int.Parse(cut < 0 ? path : path.AsSpan(0, cut), NumberStyles.None, CultureInfo.InvariantCulture) - 1];
        return cut < 0 ? own : SceneSource.StableId(own, path.AsSpan(cut + 1));
    }
}

/// <summary>What a piece of scenery is, apart from where: the same for all that are alike.</summary>
readonly record struct SceneryKind(string Mesh, Vector3 Tint, float Opacity, Vector3 Center, float Radius, string Shape);

/// <summary>
/// A baked cell's file: its scenery, what of it things collide with, what it spawns, the terrain tiles it lies on and the
/// game's own blocks. Scenery that is alike is described once; a shape is a file of its own (<see cref="BakedShape"/>).
/// </summary>
sealed class BakedCell
{
    const int Signature = 0x4C454343, Version = 3;

    public SceneryItem[] Scenery = [];
    /// <summary>The shape of each piece of scenery by its place in <see cref="Shapes"/>, or -1: nothing collides with it.</summary>
    public int[] ShapeOf = [];
    /// <summary>The names of the shapes it has, each once.</summary>
    public string[] Shapes = [];
    /// <summary>What its body's parts are placed from.</summary>
    public Vector3 Corner;
    /// <summary>Prefabs of the scene's own, by key: things made in the scene, or placed with changes. Each a prefab file's text.</summary>
    public SortedDictionary<string, string> Prefabs = new(StringComparer.Ordinal);
    public BakedSpawn[] Spawns = [];
    public (int X, int Z)[] Tiles = [];
    /// <summary>A far cell's: which of the scenery is whose, in its order, and the coarser ground.</summary>
    public SceneryHome[] Homes = [];
    public TerrainTile[] Ground = [];
    /// <summary>What the game had put there by its name (<see cref="SceneBlocks"/>).</summary>
    public SortedDictionary<string, byte[]> Blocks = new(StringComparer.Ordinal);

    /// <param name="kinds">What each piece of scenery is, in their order.</param>
    /// <param name="far">The settings of <see cref="Ground"/>, if it has any.</param>
    public byte[] ToBytes(IReadOnlyList<SceneryKind> kinds, TerrainSettings far = null) => Packed.Deflate(w =>
    {
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        int Name(string name) { if (!names.TryGetValue(name, out int at)) names[name] = at = names.Count; return at; }
        var known = new Dictionary<SceneryKind, int>();
        var kindOf = new int[kinds.Count];
        for (int i = 0; i < kindOf.Length; i++) { if (!known.TryGetValue(kinds[i], out int at)) { known[kinds[i]] = at = known.Count; Name(kinds[i].Mesh); if (kinds[i].Shape != null) Name(kinds[i].Shape); } kindOf[i] = at; }
        foreach (var spawn in Spawns) Name(spawn.Prefab);
        foreach (string key in Prefabs.Keys) Name(key);

        w.Write(Signature); w.Write(Version);
        w.Write(names.Count);
        foreach (string name in names.Keys) w.Write(name);
        Write(w, Corner);
        w.Write(known.Count);
        foreach (var kind in known.Keys)
        {
            w.Write(Name(kind.Mesh)); Write(w, kind.Tint); w.Write(kind.Opacity); Write(w, kind.Center); w.Write(kind.Radius);
            w.Write(kind.Shape == null ? -1 : Name(kind.Shape));
        }
        w.Write(Scenery.Length);
        Packed.Write<int>(w, kindOf);
        Packed.Write(w, Array.ConvertAll(Scenery, s => s.At));
        Packed.WriteSteps(w, Array.ConvertAll(Scenery, s => s.StableId));
        w.Write(Prefabs.Count);
        foreach (var (key, text) in Prefabs) { w.Write(Name(key)); w.Write(text); }
        w.Write(Spawns.Length);
        Packed.Write<int>(w, Array.ConvertAll(Spawns, s => Name(s.Prefab) * 2 + (s.Made ? 1 : 0)));
        Packed.Write(w, Array.ConvertAll(Spawns, s => s.At));
        Packed.Write<int>(w, Array.ConvertAll(Spawns, s => s.Ids.Length));
        var ids = Spawns.SelectMany(s => s.Ids).ToArray();
        Packed.WriteSteps(w, ids);
        w.Write(Tiles.Length);
        foreach (var (x, z) in Tiles) { w.Write(x); w.Write(z); }
        w.Write(Blocks.Count);
        foreach (var (name, bytes) in Blocks) { w.Write(name); w.Write(bytes.Length); w.Write(bytes); }
        w.Write(Homes.Length);
        foreach (var home in Homes) { w.Write(home.X); w.Write(home.Z); w.Write(home.Count); }
        w.Write(Ground.Length);
        foreach (var tile in Ground) { w.Write(tile.X); w.Write(tile.Z); BakedTile.Write(w, far, tile); }
    });

    public static BakedCell Parse(byte[] bytes, string path, TerrainSettings far = null) => Packed.Inflate(bytes, path, r =>
    {
        if (r.ReadInt32() != Signature || r.ReadInt32() != Version) throw new InvalidDataException("not a cell this reads: bake the scene again");
        var names = new string[r.ReadInt32()];
        for (int i = 0; i < names.Length; i++) names[i] = r.ReadString();
        var cell = new BakedCell { Corner = Point(r) };
        var shapes = new List<string>();
        var kinds = new SceneryItem[r.ReadInt32()];
        var shapeOf = new int[kinds.Length];
        for (int i = 0; i < kinds.Length; i++)
        {
            kinds[i] = new() { Mesh = names[r.ReadInt32()], Tint = Point(r), Opacity = r.ReadSingle(), Center = Point(r), Radius = r.ReadSingle() };
            shapeOf[i] = r.ReadInt32();
            if (shapeOf[i] < 0) continue;
            string shape = names[shapeOf[i]];
            if ((shapeOf[i] = shapes.IndexOf(shape)) < 0) { shapeOf[i] = shapes.Count; shapes.Add(shape); }
        }
        cell.Shapes = shapes.ToArray();
        int count = r.ReadInt32();
        var kindOf = Packed.Read<int>(r, count);
        var places = Packed.ReadPlaces(r, count);
        var stable = Packed.ReadSteps(r, count);
        cell.Scenery = new SceneryItem[count];
        cell.ShapeOf = new int[count];
        for (int i = 0; i < count; i++)
        {
            var item = kinds[kindOf[i]];
            item.At = places[i];
            item.Center = On(in item.At, item.Center);
            item.Radius *= MathF.Abs(item.At.Scale);
            item.StableId = stable[i];
            cell.Scenery[i] = item;
            cell.ShapeOf[i] = shapeOf[kindOf[i]];
        }
        for (int left = r.ReadInt32(); left > 0; left--) { string key = names[r.ReadInt32()]; cell.Prefabs[key] = r.ReadString(); }
        count = r.ReadInt32();
        var prefabs = Packed.Read<int>(r, count);
        places = Packed.ReadPlaces(r, count);
        var lengths = Packed.Read<int>(r, count);
        var ids = Packed.ReadSteps(r, lengths.Sum());
        cell.Spawns = new BakedSpawn[count];
        for (int i = 0, at = 0; i < count; at += lengths[i++]) cell.Spawns[i] = new() { Prefab = names[prefabs[i] >> 1], Made = (prefabs[i] & 1) != 0, At = places[i], Ids = ids[at..(at + lengths[i])] };
        cell.Tiles = new (int, int)[r.ReadInt32()];
        foreach (ref var tile in cell.Tiles.AsSpan()) tile = (r.ReadInt32(), r.ReadInt32());
        for (int left = r.ReadInt32(); left > 0; left--) { string name = r.ReadString(); cell.Blocks[name] = Packed.Read<byte>(r, r.ReadInt32()); }
        cell.Homes = new SceneryHome[r.ReadInt32()];
        foreach (ref var home in cell.Homes.AsSpan()) home = new(r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
        cell.Ground = new TerrainTile[r.ReadInt32()];
        if (cell.Ground.Length > 0 && far == null) throw new InvalidDataException("it has ground, and the scene has none: bake the scene again");
        for (int i = 0; i < cell.Ground.Length; i++) { int x = r.ReadInt32(), z = r.ReadInt32(); cell.Ground[i] = BakedTile.Read(r, far, x, z); }
        return cell;
    });

    /// <summary>Where a point of a thing is in the world.</summary>
    public static Vector3 On(in WorldTransform at, Vector3 p) => at.Position + Vector3.Transform(p * at.Scale, at.Rotation);

    static void Write(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    static Vector3 Point(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
}
