using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Runtime.Scenes;

/// <summary>
/// What a far cell of a baked scene was made from: the files of the scene under it and the tiles of its ground, each with a number for what was
/// in it. The stock bake puts it into every far cell as a block (<see cref="Block"/>); a tool that shows far cells beside the scene they are
/// of learns from it which of their pieces it has loaded itself, and whether the scene has changed since. A game does not read it.
/// </summary>
public sealed class FarSources
{
    /// <summary>The name of the block. A game's own bake may write it too (<see cref="SceneWriter.FarCell"/>), or leave it: the cell's age is not known then.</summary>
    public const string Block = "codex.source";
    const int Version = 1;

    /// <summary>The scene's files, by their names under its folder. 0: one that is not of a cell, and is not looked at for its age.</summary>
    public (string File, ulong Stamp)[] Files = [];
    /// <summary>For each piece of the cell's scenery, in the order it is written in (by its home's z, then x), the place of its file in <see cref="Files"/>.</summary>
    public int[] FileOf = [];
    public (int X, int Z, ulong Stamp)[] Tiles = [];
    /// <summary>The ground's settings, as far as it looks otherwise with others; 0: there is none.</summary>
    public ulong Ground;

    public byte[] ToBytes() => Packed.Deflate(w =>
    {
        w.Write(Version); w.Write(Ground);
        w.Write(Files.Length);
        foreach (var (file, stamp) in Files) { w.Write(file); w.Write(stamp); }
        w.Write(FileOf.Length); Packed.WriteSteps(w, FileOf);
        w.Write(Tiles.Length);
        foreach (var (x, z, stamp) in Tiles) { w.Write(x); w.Write(z); w.Write(stamp); }
    });

    /// <summary>What a far cell says of itself, or null: nothing that this reads.</summary>
    public static FarSources Of(SceneCell cell)
    {
        var bytes = cell.Block(Block);
        if (bytes.IsEmpty) return null;
        try
        {
            var read = Packed.Inflate(bytes.ToArray(), Block, r =>
            {
                if (r.ReadInt32() != Version) return null;
                var from = new FarSources { Ground = r.ReadUInt64(), Files = new (string, ulong)[r.ReadInt32()] };
                for (int i = 0; i < from.Files.Length; i++) from.Files[i] = (r.ReadString(), r.ReadUInt64());
                from.FileOf = Packed.ReadSteps(r, r.ReadInt32());
                from.Tiles = new (int, int, ulong)[r.ReadInt32()];
                for (int i = 0; i < from.Tiles.Length; i++) from.Tiles[i] = (r.ReadInt32(), r.ReadInt32(), r.ReadUInt64());
                return from;
            });
            return read == null || read.FileOf.Length != cell.Scenery.Length || Array.Exists(read.FileOf, f => f < 0 || f >= read.Files.Length) ? null : read;
        }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>The cell would be made from something else now.</summary>
    public bool IsOlderThan(FarSources now)
    {
        if (Ground != now.Ground || !Tiles.AsSpan().SequenceEqual(now.Tiles)) return true;
        int at = 0;
        foreach (var file in Files)
            if (file.Stamp != 0 && (at == now.Files.Length || now.Files[at++] != file)) return true;
        return at != now.Files.Length;
    }
}

/// <summary>
/// Numbers for what is in a scene's source files, to see whether something made from them is out of date. A file counts with all prefabs nested in
/// it. What was read once is read again only when its time or length is another. For one thread at a time, any.
/// </summary>
/// <param name="terrain">The folder of the scene's ground, or null.</param>
public sealed class SourceStamps(string scene, PrefabLibrary prefabs, string terrain = null)
{
    sealed class Known { public DateTime Time; public long Length; public byte[] Hash; public string[] Nested; }
    readonly Dictionary<string, Known> known = new(StringComparer.Ordinal);
    readonly Dictionary<string, ulong> whole = new(StringComparer.Ordinal);
    readonly Dictionary<(int X, int Z), List<string>> files = new();
    readonly Dictionary<(int X, int Z), (long Touched, ulong Stamp)> tiles = new();
    readonly SortedSet<string> found = new(StringComparer.Ordinal);
    TerrainFiles ground;
    ulong settings;

    /// <summary>Looks at the folders anew. Before the first question, and when files may have changed.</summary>
    public void Refresh()
    {
        whole.Clear(); files.Clear(); looked.Clear();
        foreach (string file in SceneSource.FilesOf(scene))
        {
            if (SceneSource.CellUnder(file) is not { } at) continue;
            if (!files.TryGetValue(at, out var list)) files[at] = list = new();
            list.Add(file);
        }
        ground = terrain != null && File.Exists(Path.Combine(terrain, TerrainFiles.SettingsFile)) ? new TerrainFiles(terrain) : null;
        settings = 0;
        if (ground == null) return;
        var s = ground.Settings;
        // (not its levels and layers: those are for the brushes and the game)
        settings = Number(SHA256.HashData(Encoding.UTF8.GetBytes(new TerrainSettings { Spacing = s.Spacing, Step = s.Step, Base = s.Base, TileSamples = s.TileSamples, Turned = s.Turned, Detail = s.Detail, Materials = s.Materials }.ToJson())));
    }

    static ulong Number(byte[] hash) => Math.Max(1, BitConverter.ToUInt64(hash));

    /// <summary>What a far cell over a rectangle of the world, in metres, is made from now: all but <see cref="FarSources.FileOf"/>.</summary>
    /// <param name="cellSize">The side of the scene's own cells (<see cref="SceneSource.CellSize"/>).</param>
    public FarSources Under(float cellSize, float x0, float z0, float x1, float z1)
    {
        var from = new FarSources { Ground = settings };
        if (cellSize > 0)
        {
            var under = new List<(string, ulong)>();
            foreach (var (x, z) in Range(cellSize)) if (files.TryGetValue((x, z), out var its)) foreach (string file in its) under.Add((file, Of(file)));
            under.Sort(static (a, b) => string.CompareOrdinal(a.Item1, b.Item1));
            from.Files = under.ToArray();
        }
        if (ground == null) return from;
        var lies = new List<(int, int, ulong)>();
        foreach (var (x, z) in Range(ground.Settings.TileSize)) if (ground.Has(x, z)) lies.Add((x, z, OfTile(x, z)));
        from.Tiles = lies.ToArray();
        return from;

        // (an origin in metres need not be one to the last bit)
        IEnumerable<(int, int)> Range(float size)
        {
            for (int x = (int)Math.Floor(x0 / (double)size + 1e-4); x < (int)Math.Ceiling(x1 / (double)size - 1e-4); x++)
                for (int z = (int)Math.Floor(z0 / (double)size + 1e-4); z < (int)Math.Ceiling(z1 / (double)size - 1e-4); z++) yield return (x, z);
        }
    }

    ulong OfTile(int x, int z)
    {
        long touched = ground.TouchedOf(x, z);
        if (!tiles.TryGetValue((x, z), out var was) || was.Touched != touched) tiles[(x, z)] = was = (touched, ground.StampOf(x, z));
        return was.Stamp;
    }

    /// <summary>One of the scene's files with the prefabs in it; 0: it is not there.</summary>
    public ulong Of(string file)
    {
        if (whole.TryGetValue(file, out ulong stamp)) return stamp;
        string path = Path.Combine(scene, file.Replace('/', Path.DirectorySeparatorChar));
        if (Look(path) is not { } own) return whole[file] = 0;
        found.Clear();
        Nested(own);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(own.Hash);
        foreach (string key in found) { hash.AppendData(Encoding.UTF8.GetBytes(key)); if (Look(prefabs.PathOf(key)) is { } its) hash.AppendData(its.Hash); }
        return whole[file] = Number(hash.GetHashAndReset());

        void Nested(Known of) { foreach (string key in of.Nested) if (found.Add(key) && Look(prefabs.PathOf(key)) is { } its) Nested(its); }
    }

    /// <summary>Those looked at since the last refresh: a prefab is in thousands of files.</summary>
    readonly Dictionary<string, Known> looked = new(StringComparer.Ordinal);

    Known Look(string path)
    {
        if (looked.TryGetValue(path, out var there)) return there;
        var info = new FileInfo(path);
        if (!info.Exists) return looked[path] = null;
        if (known.TryGetValue(path, out var was) && was.Time == info.LastWriteTimeUtc && was.Length == info.Length) return looked[path] = was;
        var bytes = BakedScene.ReadAll(path);
        return looked[path] = known[path] = new() { Time = info.LastWriteTimeUtc, Length = info.Length, Hash = SHA256.HashData(Plain(bytes)), Nested = NestedIn(bytes) };
    }

    /// <summary>Without what a checkout may change: how lines end.</summary>
    static ReadOnlySpan<byte> Plain(byte[] bytes)
    {
        int first = Array.IndexOf(bytes, (byte)'\r');
        if (first < 0) return bytes;
        var plain = bytes.AsSpan(0, first).ToArray().ToList();
        for (int i = first; i < bytes.Length; i++) if (bytes[i] != '\r') plain.Add(bytes[i]);
        return CollectionsMarshal.AsSpan(plain);
    }

    /// <summary>The prefabs a file names, found without taking it apart further: a city has a great many of them.</summary>
    static string[] NestedIn(byte[] bytes)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        ReadOnlySpan<byte> mark = [0xEF, 0xBB, 0xBF];
        var json = new Utf8JsonReader(bytes.AsSpan().StartsWith(mark) ? bytes.AsSpan(3) : bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        try
        {
            while (json.Read())
                if (json.TokenType == JsonTokenType.PropertyName && json.ValueTextEquals("Prefab"u8) && json.Read() && json.TokenType == JsonTokenType.String && json.GetString() is { Length: > 0 } key) names.Add(key);
        }
        // (one that cannot be read has its own bytes to tell it by)
        catch (JsonException) { }
        return names.ToArray();
    }
}
