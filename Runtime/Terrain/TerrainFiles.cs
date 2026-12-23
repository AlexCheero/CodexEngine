using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CodexEngine.Runtime.Terrains;

/// <summary>
/// A terrain's folder: terrain.json; for each tile h_x_z.r16 (its heights, 16 bits each, low byte first), w_x_z.png (the weights
/// of its materials, which tiles.json names), layer_x_z.png for each layer (8-bit grey) and detail_x_z.fine where the ground is finer
/// (the blocks' numbers and offsets). What is wrong with a file is said with its path.
/// <para>
/// With a hand layer (TerrainHand.cs) these files are the ground a generator made, and what is changed by hand is beside them under hand/:
/// <see cref="Load"/> gives both together, <see cref="Save"/> writes what differs from the generated ground there.
/// </para>
/// </summary>
public sealed partial class TerrainFiles
{
    public const string SettingsFile = "terrain.json", TilesFile = "tiles.json";
    const string Heights = ".r16", Image = ".png", Finer = ".fine";
    const int FineSignature = 0x314E4946; // "FIN1"
    static readonly JsonSerializerOptions Format = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly SortedDictionary<string, string[]> materials = new(StringComparer.Ordinal);
    readonly List<(int X, int Z)> tiles = new();

    public TerrainFiles(string folder)
    {
        Folder = folder;
        Settings = Read(SettingsFile, TerrainSettings.Parse);
        if (File.Exists(PathOf(TilesFile)))
            foreach (var (tile, names) in Read(TilesFile, json => JsonSerializer.Deserialize<Dictionary<string, string[]>>(json, Format)) ?? []) materials[tile] = names ?? [];
        foreach (string file in Directory.GetFiles(folder, "h_*" + Heights)) tiles.Add(TileIn(Path.GetFileName(file)));
        tiles.Sort();
        FindHand();
    }

    /// <summary>Makes the folder of a terrain with no tiles yet. Refused where there is one.</summary>
    public static TerrainFiles Create(string folder, TerrainSettings settings)
    {
        if (File.Exists(Path.Combine(folder, SettingsFile))) throw new InvalidOperationException($"{folder} has a terrain already");
        string json = settings.ToJson();
        Directory.CreateDirectory(folder);
        Replace(Path.Combine(folder, SettingsFile), Encoding.UTF8.GetBytes(json));
        return new TerrainFiles(folder);
    }

    public string Folder { get; }
    public TerrainSettings Settings { get; }

    /// <summary>The tiles that have a file, sorted.</summary>
    public IReadOnlyList<(int X, int Z)> Tiles => tiles;

    /// <summary>Reads a tile as it is played: the generated ground with what the hand layer, if there is one, changes in it. Any thread may, while none saves.</summary>
    /// <param name="buffers">Where its grids are taken from, for one who loads and lets go of many; null: they are new.</param>
    public TerrainTile Load(int tileX, int tileZ, TerrainBuffers buffers = null)
    {
        var tile = LoadGenerated(tileX, tileZ, buffers);
        if (HandOf(tileX, tileZ) is { } hand) hand.Lay(Settings, tile);
        return tile;
    }

    /// <summary>Reads a tile without the hand layer.</summary>
    public TerrainTile LoadGenerated(int tileX, int tileZ, TerrainBuffers buffers = null)
    {
        int n = Settings.TileSamples;
        var tile = new TerrainTile { X = tileX, Z = tileZ, Materials = materials.GetValueOrDefault(Key(tileX, tileZ)) ?? [], Layers = new byte[Settings.Layers.Length][] };
        string path = PathOf(HeightFile(tileX, tileZ));
        tile.Heights = buffers?.Heights(n * n) ?? new ushort[n * n];
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
        {
            if (file.Length != n * n * 2) throw new InvalidDataException($"{path}: it has {file.Length} bytes, not {n} x {n} samples of two");
            file.ReadExactly(MemoryMarshal.AsBytes(tile.Heights.AsSpan()));
        }
        if (!BitConverter.IsLittleEndian) BinaryPrimitives.ReverseEndianness(tile.Heights, tile.Heights);
        tile.Weights = Grid(WeightFile(tileX, tileZ), n, 4, buffers);
        for (int i = 0; i < tile.Layers.Length; i++) tile.Layers[i] = Grid(LayerFile(i, tileX, tileZ), Settings.LayerSide(i), 1, buffers);
        tile.Detail = LoadDetail(PathOf(DetailFile(tileX, tileZ)));
        try { Terrain.CheckSizes(Settings, tile); }
        catch (InvalidDataException e) { throw new InvalidDataException($"{Folder}: {e.Message}", e); }
        return tile;
    }

    /// <summary>
    /// Writes a tile: its heights, weights and painted layers; with a hand layer, what of them is another than when it was read goes there and
    /// the generated ground stays. The derived layers are the bake's: <see cref="SaveLayer"/>.
    /// </summary>
    public void Save(TerrainTile tile)
    {
        Terrain.CheckSizes(Settings, tile);
        if (HasHand && Has(tile.X, tile.Z)) SaveByHand(tile); else WriteGround(tile, false);
    }

    /// <param name="derived">The layers a bake writes too, those the tile has.</param>
    void WriteGround(TerrainTile tile, bool derived)
    {
        Write(WeightFile(tile.X, tile.Z), tile.Weights, Settings.TileSamples, 4);
        SaveDetail(PathOf(DetailFile(tile.X, tile.Z)), tile.Detail);
        for (int i = 0; i < Settings.Layers.Length; i++)
            if (!Settings.Layers[i].Derived || derived && tile.Layers?[i] != null) Write(LayerFile(i, tile.X, tile.Z), tile.Layers?[i], Settings.LayerSide(i), 1);
        string key = Key(tile.X, tile.Z);
        if (!(materials.GetValueOrDefault(key) ?? []).AsSpan().SequenceEqual(tile.Materials))
        {
            if (tile.Materials.Length == 0) materials.Remove(key); else materials[key] = tile.Materials;
            WriteMaterials();
        }
        // (last: a tile is there once its heights are)
        var raw = new byte[tile.Heights.Length * 2];
        for (int i = 0; i < tile.Heights.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(i * 2), tile.Heights[i]);
        Replace(PathOf(HeightFile(tile.X, tile.Z)), raw);
        int at = tiles.BinarySearch((tile.X, tile.Z));
        if (at < 0) tiles.Insert(~at, (tile.X, tile.Z));
    }

    void WriteMaterials()
    {
        var lines = materials.Select(m => $"  {JsonSerializer.Serialize(m.Key, Format)}: {JsonSerializer.Serialize(m.Value, Format)}");
        Replace(PathOf(TilesFile), Encoding.UTF8.GetBytes("{\n" + string.Join(",\n", lines) + "\n}\n"));
    }

    /// <summary>The tile has files.</summary>
    public bool Has(int tileX, int tileZ) => tiles.BinarySearch((tileX, tileZ)) >= 0;

    /// <summary>Writes terrain.json as <see cref="Settings"/> are now.</summary>
    public void SaveSettings() => Replace(PathOf(SettingsFile), Encoding.UTF8.GetBytes(Settings.ToJson()));

    /// <summary>Writes one layer of a tile, derived or not: how a game's bake hands its layers over. It goes to the generated ground: one that is painted keeps what the hand layer has of it.</summary>
    public void SaveLayer(string layer, int tileX, int tileZ, byte[] values)
    {
        int i = Settings.LayerIndex(layer);
        if (i < 0) throw new ArgumentException($"the terrain has no layer {layer}");
        int side = Settings.LayerSide(i);
        if (values.Length != side * side) throw new ArgumentException($"{values.Length} values, not {side} x {side}");
        Write(LayerFile(i, tileX, tileZ), values, side, 1);
    }

    /// <summary>Reads one layer of a tile, with what the hand layer changes in it; null: it is all 0.</summary>
    public byte[] LoadLayer(string layer, int tileX, int tileZ)
    {
        int i = Settings.LayerIndex(layer);
        if (i < 0) throw new ArgumentException($"the terrain has no layer {layer}");
        var grid = Grid(LayerFile(i, tileX, tileZ), Settings.LayerSide(i), 1);
        return Settings.Layers[i].Derived || HandOf(tileX, tileZ) is not { } hand ? grid : hand.LayLayer(Settings, i, grid);
    }

    static string Key(int x, int z) => string.Create(CultureInfo.InvariantCulture, $"{x}_{z}");
    static string HeightFile(int x, int z) => "h_" + Key(x, z) + Heights;
    static string WeightFile(int x, int z) => "w_" + Key(x, z) + Image;
    static string DetailFile(int x, int z) => "detail_" + Key(x, z) + Finer;
    string LayerFile(int layer, int x, int z) => Settings.Layers[layer].Name + "_" + Key(x, z) + Image;
    string PathOf(string file) => Path.Combine(Folder, file);

    (int X, int Z) TileIn(string file)
    {
        var numbers = file["h_".Length..^Heights.Length].Split('_');
        return numbers.Length == 2 && int.TryParse(numbers[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(numbers[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int z) && HeightFile(x, z) == file
            ? (x, z) : throw new InvalidDataException($"{PathOf(file)}: a tile's heights are called h_<x>_<z>{Heights}");
    }

    // The split, how many blocks, then for each its number in the tile and its offsets: 16-bit numbers, low byte first, but for the first three.
    short[][] LoadDetail(string path)
    {
        if (!File.Exists(path)) return null;
        using var r = new BinaryReader(new MemoryStream(File.ReadAllBytes(path)));
        try
        {
            if (r.ReadInt32() != FineSignature) throw new InvalidDataException("it is no file of finer ground");
            int split = r.ReadInt32(), count = r.ReadInt32(), samples = Settings.BlockSamples * Settings.BlockSamples;
            if (split != Settings.Detail) throw new InvalidDataException($"its cells are split {split} times, {SettingsFile} says {Settings.Detail}");
            var blocks = new short[Settings.BlocksAcross * Settings.BlocksAcross][];
            for (; count > 0; count--)
            {
                int block = r.ReadUInt16();
                if (block >= blocks.Length) throw new InvalidDataException($"it has a block {block}, of {blocks.Length}");
                var offsets = blocks[block] = new short[samples];
                for (int i = 0; i < samples; i++) offsets[i] = r.ReadInt16();
            }
            return blocks;
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    void SaveDetail(string path, short[][] blocks)
    {
        int count = blocks?.Count(b => b != null) ?? 0;
        if (count == 0) { File.Delete(path); return; }
        var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(FineSignature); w.Write(Settings.Detail); w.Write(count);
        for (int i = 0; i < blocks.Length; i++)
        {
            if (blocks[i] == null) continue;
            w.Write((ushort)i);
            foreach (short offset in blocks[i]) w.Write(offset);
        }
        w.Flush();
        Replace(path, stream.ToArray());
    }

    /// <summary>An image's bytes, or null without a file.</summary>
    byte[] Grid(string file, int side, int channels, TerrainBuffers buffers = null)
    {
        string path = PathOf(file);
        if (!File.Exists(path)) return null;
        var image = PngImage.Load(path, buffers?.Bytes(side * side * channels));
        return image.Width == side && image.Height == side && image.Channels == channels && image.BitDepth == 8 ? image.Data
            : throw new InvalidDataException($"{path}: it is {image.Width} x {image.Height} with {image.Channels} channels of {image.BitDepth} bits, not {side} x {side} with {channels} of 8");
    }

    /// <summary>Writes a grid; one that is null has no file.</summary>
    void Write(string file, byte[] values, int side, int channels)
    {
        if (values == null) File.Delete(PathOf(file));
        else Replace(PathOf(file), new PngImage { Width = side, Height = side, Channels = channels, Data = values }.Encode());
    }

    /// <summary>The file is the old one or the new one, never half of it.</summary>
    static void Replace(string path, byte[] bytes)
    {
        string temporary = path + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
    }

    T Read<T>(string file, Func<string, T> parse)
    {
        try { return parse(File.ReadAllText(PathOf(file))); }
        catch (Exception e) when (e is JsonException or InvalidDataException) { throw new InvalidDataException($"{PathOf(file)}: {e.Message}", e); }
    }
}
