using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Terrains;

/// <summary>On a scene's entity: the terrain the scene stands on. A scene without one has no terrain.</summary>
public struct TerrainRef : IComponent
{
    [AssetPath(""), Tooltip("The folder with terrain.json, under the content folder")] public Symbol Folder;
}

/// <summary>A ground material: textures, and how many metres one repeat covers.</summary>
public sealed class TerrainMaterial
{
    public string Name, Albedo, Normal;
    public float Scale = 1;
    /// <summary>What else the file says of it, kept as it is.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement> Other;
}

/// <summary>A named grid of bytes over the ground, which a game declares and reads (cover, passability).</summary>
public sealed class TerrainLayerSettings
{
    public string Name;
    /// <summary>The side of a cell in metres. A tile is a whole number of cells.</summary>
    public float Cell;
    /// <summary>What the values are called.</summary>
    public Dictionary<string, byte> Values;
    /// <summary>A game's bake writes it: it is read and shown, not painted.</summary>
    public bool Derived;
    [JsonExtensionData] public Dictionary<string, JsonElement> Other;
}

/// <summary>terrain.json: how the numbers in a terrain's tiles are to be read. Not to be changed once a <see cref="Terrain"/> has it.</summary>
public sealed class TerrainSettings
{
    /// <summary>Metres between two samples, whole millimetres.</summary>
    public float Spacing = 1;
    /// <summary>A sample's height is Base + sample * Step, in metres.</summary>
    public float Step = .01f, Base;
    /// <summary>Samples along a tile's side, 2^n + 1: neighbours share those on the edge between them.</summary>
    public int TileSamples = 129;
    public TerrainMaterial[] Materials = [];
    public TerrainLayerSettings[] Layers = [];
    /// <summary>Heights in metres that the editor's PLATEAU and CLIFF brushes bring the ground to.</summary>
    public float[] Levels = [];
    [JsonExtensionData] public Dictionary<string, JsonElement> Other;

    [JsonIgnore] public long SpacingMillimetres => Millimetres(Spacing);
    /// <summary>The side of a tile in metres.</summary>
    [JsonIgnore] public float TileSize => (TileSamples - 1) * SpacingMillimetres / 1000f;
    /// <summary>The height in metres a sample stands for.</summary>
    public float HeightOf(ushort sample) => (float)(Base + sample * (double)Step);
    /// <summary>The sample nearest to a height in metres, the lowest or highest one beyond what samples reach.</summary>
    public ushort SampleOf(float height) => (ushort)Math.Clamp(Math.Round((height - (double)Base) / Step), 0, ushort.MaxValue);
    /// <summary>The place of a layer in <see cref="Layers"/>, or -1.</summary>
    public int LayerIndex(string name)
    {
        for (int i = 0; i < Layers.Length; i++) if (Layers[i].Name == name) return i;
        return -1;
    }
    /// <summary>The cells of a layer along a tile's side.</summary>
    public int LayerSide(int layer) => (int)((TileSamples - 1) * SpacingMillimetres / Millimetres(Layers[layer].Cell));

    internal static long Millimetres(float metres) => (long)Math.Round(metres * 1000.0);

    static readonly JsonSerializerOptions Format = new()
    {
        IncludeFields = true, WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };

    public static TerrainSettings Parse(string json)
    {
        TerrainSettings settings;
        try { settings = JsonSerializer.Deserialize<TerrainSettings>(json, Format) ?? throw new InvalidDataException("it is empty"); }
        catch (JsonException e) { throw new InvalidDataException(e.Message, e); }
        settings.Materials ??= []; settings.Layers ??= []; settings.Levels ??= [];
        settings.Check();
        return settings;
    }

    public string ToJson() { Check(); return JsonSerializer.Serialize(this, Format) + "\n"; }

    /// <summary>Throws an <see cref="InvalidDataException"/> that says what cannot be.</summary>
    public void Check()
    {
        Whole(Spacing, "Spacing");
        Need(float.IsFinite(Step) && Step > 0, $"Step is {Step}, not above 0");
        Need(float.IsFinite(Base), $"Base is {Base}");
        Need(TileSamples is >= 3 and <= 4097 && int.IsPow2(TileSamples - 1), $"TileSamples is {TileSamples}, not a power of two and one (129)");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in Materials) Need(m != null && !string.IsNullOrWhiteSpace(m.Name) && names.Add(m.Name), $"a material has no name, or one another has: '{m?.Name}'");
        foreach (float level in Levels) Need(float.IsFinite(level), $"a level is {level}");
        // (a layer's name is the beginning of its files' names, where w_ stands for the weights)
        names.Clear(); names.Add("w");
        foreach (var l in Layers)
        {
            Need(l != null && !string.IsNullOrWhiteSpace(l.Name) && names.Add(l.Name) && l.Name.IndexOfAny(BadInNames) < 0, $"a layer cannot be called '{l?.Name}', or another is");
            Whole(l.Cell, $"the Cell of layer {l.Name}");
            Need((TileSamples - 1) * SpacingMillimetres % Millimetres(l.Cell) == 0, $"a tile of {TileSize} m is no whole number of cells of {l.Cell} m (layer {l.Name})");
        }

        static void Whole(float metres, string what) =>
            Need(float.IsFinite(metres) && Millimetres(metres) is > 0 and <= 1_000_000 && Math.Abs(metres * 1000.0 - Millimetres(metres)) < .01, $"{what} is {metres}, not whole millimetres up to a kilometre");
        static void Need(bool right, string otherwise) { if (!right) throw new InvalidDataException(otherwise); }
    }

    static readonly char[] BadInNames = [.. "<>:\"/\\|?*", .. Enumerable.Range(0, 32).Select(c => (char)c)];
}
