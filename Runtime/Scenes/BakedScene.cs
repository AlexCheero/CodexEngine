using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexEngine.Runtime.Entities;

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

/// <summary>
/// The list of a baked scene's files with what is in each as a number (a hash): scene.baked.json, written last. Whoever
/// compares it with what is loaded knows what changed.
/// </summary>
sealed class BakedScene
{
    public const string File = "scene.baked.json", CellEnding = ".cell", Cells = "cells", Terrain = "terrain", RootFile = "root" + CellEnding;
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public string Scene { get; set; }
    /// <summary>0: all in one cell.</summary>
    public float CellSize { get; set; }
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

/// <summary>A baked cell's file: its scenery, the triangles things collide with, what it spawns and the terrain tiles it lies on.</summary>
sealed class BakedCell
{
    const int Signature = 0x4C454343, Version = 1;

    public SceneryItem[] Scenery = [];
    /// <summary>In metres from the cell's corner (<see cref="Corner"/>): flat positions, three indices a triangle.</summary>
    public float[] Positions = [];
    public int[] Indices = [];
    public Vector3 Corner;
    /// <summary>Prefabs of the scene's own, by key: things made in the scene, or placed with changes. Each a prefab file's text.</summary>
    public SortedDictionary<string, string> Prefabs = new(StringComparer.Ordinal);
    public BakedSpawn[] Spawns = [];
    public (int X, int Z)[] Tiles = [];

    public byte[] ToBytes()
    {
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        int Name(string name) { if (!names.TryGetValue(name, out int at)) names[name] = at = names.Count; return at; }
        foreach (var item in Scenery) Name(item.Mesh.ToString());
        foreach (var spawn in Spawns) Name(spawn.Prefab);
        foreach (string key in Prefabs.Keys) Name(key);

        var stream = new MemoryStream();
        using var w = new BinaryWriter(stream, Encoding.UTF8);
        w.Write(Signature); w.Write(Version);
        w.Write(names.Count);
        foreach (string name in names.Keys) w.Write(name);
        Write(w, Corner);
        w.Write(Scenery.Length);
        foreach (ref readonly var item in Scenery.AsSpan())
        {
            w.Write(Name(item.Mesh.ToString())); Write(w, in item.At); Write(w, item.Tint); w.Write(item.Opacity);
            Write(w, item.Center); w.Write(item.Radius); w.Write(item.StableId);
        }
        w.Write(Positions.Length); w.Write(MemoryMarshal.AsBytes(Positions.AsSpan()));
        w.Write(Indices.Length); w.Write(MemoryMarshal.AsBytes(Indices.AsSpan()));
        w.Write(Prefabs.Count);
        foreach (var (key, text) in Prefabs) { w.Write(Name(key)); w.Write(text); }
        w.Write(Spawns.Length);
        foreach (ref readonly var spawn in Spawns.AsSpan())
        {
            w.Write(Name(spawn.Prefab)); w.Write(spawn.Made); Write(w, in spawn.At);
            w.Write(spawn.Ids.Length);
            foreach (int id in spawn.Ids) w.Write(id);
        }
        w.Write(Tiles.Length);
        foreach (var (x, z) in Tiles) { w.Write(x); w.Write(z); }
        w.Flush();
        return stream.ToArray();
    }

    public static BakedCell Parse(byte[] bytes, string path)
    {
        using var r = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
        try
        {
            if (r.ReadInt32() != Signature || r.ReadInt32() != Version) throw new InvalidDataException("not a cell this reads: bake the scene again");
            var names = new string[r.ReadInt32()];
            for (int i = 0; i < names.Length; i++) names[i] = r.ReadString();
            var cell = new BakedCell { Corner = Point(r) };
            cell.Scenery = new SceneryItem[r.ReadInt32()];
            foreach (ref var item in cell.Scenery.AsSpan())
                item = new() { Mesh = names[r.ReadInt32()], At = Place(r), Tint = Point(r), Opacity = r.ReadSingle(), Center = Point(r), Radius = r.ReadSingle(), StableId = r.ReadInt32() };
            cell.Positions = new float[r.ReadInt32()];
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(cell.Positions.AsSpan()));
            cell.Indices = new int[r.ReadInt32()];
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(cell.Indices.AsSpan()));
            for (int left = r.ReadInt32(); left > 0; left--) { string key = names[r.ReadInt32()]; cell.Prefabs[key] = r.ReadString(); }
            cell.Spawns = new BakedSpawn[r.ReadInt32()];
            foreach (ref var spawn in cell.Spawns.AsSpan())
            {
                spawn = new() { Prefab = names[r.ReadInt32()], Made = r.ReadBoolean(), At = Place(r), Ids = new int[r.ReadInt32()] };
                foreach (ref int id in spawn.Ids.AsSpan()) id = r.ReadInt32();
            }
            cell.Tiles = new (int, int)[r.ReadInt32()];
            foreach (ref var tile in cell.Tiles.AsSpan()) tile = (r.ReadInt32(), r.ReadInt32());
            return cell;
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or IndexOutOfRangeException or OverflowException) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    static void Write(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    static Vector3 Point(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    static void Write(BinaryWriter w, in WorldTransform at)
    {
        Write(w, at.Position);
        w.Write(at.Rotation.X); w.Write(at.Rotation.Y); w.Write(at.Rotation.Z); w.Write(at.Rotation.W);
        w.Write(at.Scale);
    }
    static WorldTransform Place(BinaryReader r) => new() { Position = Point(r), Rotation = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), Scale = r.ReadSingle() };
}
