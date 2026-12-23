using System.Text.Json;
using System.Text.Json.Serialization;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>How a decal looks: an entry of a <c>.decals.json</c> file. Picture files are named from that file's folder.</summary>
public sealed class DecalLook
{
    /// <summary>The colour, display-encoded, with coverage in alpha.</summary>
    public string Albedo { get; init; }
    /// <summary>A tangent-space normal map with green up. Its roughness is <see cref="Roughness"/> all over.</summary>
    public string Normal { get; init; }
    /// <summary>In place of <see cref="Normal"/>, a relief map as <see cref="MaterialMaps"/> packs one: normal, roughness, occlusion.</summary>
    public string Relief { get; init; }
    /// <summary>Metalness in red, height in alpha (1 the surface, 0 <see cref="Depth"/> below it).</summary>
    public string Detail { get; init; }
    /// <summary>Several pictures in one file: where the first cell begins and how wide and high all of them are together (0 to 1), and how they are cut.</summary>
    public float[] Rect { get; init; } = [0, 0, 1, 1];
    public int Columns { get; init; } = 1;
    public int Rows { get; init; } = 1;
    /// <summary>How many of the cells are pictures of this look; 0: all.</summary>
    public int Variants { get; init; }
    /// <summary>Multiplies the relief map's.</summary>
    public float Roughness { get; init; } = 1;
    /// <summary>Multiplies the detail map's; without one it holds for the whole picture, and is 0 when left out.</summary>
    public float? Metalness { get; init; }
    public float NormalStrength { get; init; } = 1;
    /// <summary>Metres a hole is deep: the picture shifts with the look into it (parallax), after the detail map's height.</summary>
    public float Depth { get; init; }
    /// <summary>Degrees between the surface and the decal's own plane at which it begins to go, and at which it is gone.</summary>
    public float[] AngleFade { get; init; } = [60, 80];

    internal void Check()
    {
        if (string.IsNullOrEmpty(Albedo)) throw new InvalidDataException("no Albedo");
        if (Normal != null && Relief != null) throw new InvalidDataException("both Normal and Relief");
        if (Depth != 0 && Detail == null) throw new InvalidDataException("Depth without a Detail map to take heights from");
        if (Rect is not { Length: 4 }) throw new InvalidDataException("Rect is not [u, v, width, height]");
        if (Columns < 1 || Rows < 1 || Variants < 0 || Variants > Columns * Rows) throw new InvalidDataException("Columns, Rows and Variants do not fit");
        if (AngleFade is not { Length: 2 } || AngleFade[1] <= AngleFade[0] || AngleFade[1] > 90) throw new InvalidDataException("AngleFade is not [begins, gone] in degrees up to 90");
    }

    /// <summary>The place in its texture of one of its pictures: u, v, width, height.</summary>
    internal Vector4 Cell(int variant)
    {
        int cell = variant % (Variants > 0 ? Variants : Columns * Rows);
        float w = Rect[2] / Columns, h = Rect[3] / Rows;
        return new(Rect[0] + cell % Columns * w, Rect[1] + cell / Columns * h, w, h);
    }
}

/// <summary>
/// The looks of the <c>*.decals.json</c> files of a folder, by name, with their textures. A file is one object:
/// <c>{ "Hole/Stone": { "Albedo": "stone.png", ... }, ... }</c>. A field it does not know is an error. Everything is read when it is made.
/// </summary>
public sealed class DecalLibrary : IDisposable
{
    internal sealed class Entry
    {
        public DecalLook Look;
        public Texture2D Albedo, Relief, Detail;
        /// <summary>Their places in the device's texture table, when it has one.</summary>
        public Vector4 Places;
        public float FadeAt, FadeScale;
        /// <summary>Its number among <see cref="sets"/>: the same for all looks that draw from the same three textures.</summary>
        public int Textures;
    }

    public const string Extension = ".decals.json";
    static readonly JsonSerializerOptions Format = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    static readonly SamplerState Sampler = new()
    {
        Name = "CodexEngine.Decals", Filter = TextureFilter.Anisotropic, MaxAnisotropy = 8,
        AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp,
    };

    readonly List<Entry> entries = new();
    readonly List<(Texture2D Albedo, Texture2D Relief, Texture2D Detail)> sets = new();
    readonly Dictionary<Symbol, int> numbers = new();
    readonly Dictionary<(string, char), Texture2D> textures = new();
    readonly GraphicsDevice gpu;
    readonly string cache;

    public int Count => entries.Count;
    internal Entry this[int look] => entries[look];
    internal (Texture2D Albedo, Texture2D Relief, Texture2D Detail) Set(int textures) => sets[textures];

    /// <param name="cache">Where compressed colour maps are kept between runs (<see cref="TexturePreparation"/>), or null.</param>
    public DecalLibrary(GraphicsDevice gpu, string folder = null, string cache = null)
    {
        this.gpu = gpu; this.cache = cache;
        if (folder == null || !Directory.Exists(folder)) return;
        try
        {
            var files = Directory.GetFiles(folder, "*" + Extension, SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.Ordinal);
            foreach (var file in files)
                foreach (var (name, look) in Parse(File.ReadAllText(file), Path.GetFileName(file))) Add(name, look, Path.GetDirectoryName(file));
        }
        catch { Dispose(); throw; }
    }

    /// <summary>The looks a file's text holds.</summary>
    public static Dictionary<string, DecalLook> Parse(string text, string name = "decals")
    {
        try
        {
            var looks = JsonSerializer.Deserialize<Dictionary<string, DecalLook>>(text, Format) ?? throw new InvalidDataException("it is empty");
            foreach (var (key, look) in looks)
                try { (look ?? throw new InvalidDataException("no look")).Check(); }
                catch (InvalidDataException e) { throw new InvalidDataException($"{key}: {e.Message}", e); }
            return looks;
        }
        catch (Exception e) when (e is JsonException or InvalidDataException) { throw new InvalidDataException($"{name}: {e.Message}", e); }
    }

    /// <summary>Adds a look or puts another in place of the one of that name; its pictures are named from <paramref name="folder"/>.</summary>
    public int Add(string name, DecalLook look, string folder)
    {
        look.Check();
        return Add(name, look, Load(folder, look.Albedo, 'c'), look.Relief != null ? Load(folder, look.Relief, 'r') : look.Normal != null ? Load(folder, look.Normal, 'n') : null,
            look.Detail != null ? Load(folder, look.Detail, 'd') : null);
    }

    /// <summary>The same with textures of the game's own, which stay the game's to dispose; <paramref name="relief"/> and <paramref name="detail"/> may be null.</summary>
    public int Add(string name, DecalLook look, Texture2D albedo, Texture2D relief, Texture2D detail)
    {
        var entry = new Entry { Look = look, Albedo = albedo, Relief = relief ?? Plain('n', new Color(128, 255, 255, 128)), Detail = detail ?? Plain('d', Color.White) };
        float begins = MathF.Cos(MathHelper.ToRadians(look.AngleFade[0]));
        entry.FadeAt = MathF.Cos(MathHelper.ToRadians(look.AngleFade[1]));
        entry.FadeScale = 1 / MathF.Max(begins - entry.FadeAt, 1e-3f);
        if (gpu.SupportsTextureTable())
            entry.Places = new(gpu.TextureTablePlace(entry.Albedo, Sampler), gpu.TextureTablePlace(entry.Relief, Sampler), gpu.TextureTablePlace(entry.Detail, Sampler), 0);
        entry.Textures = sets.IndexOf((entry.Albedo, entry.Relief, entry.Detail));
        if (entry.Textures < 0) { entry.Textures = sets.Count; sets.Add((entry.Albedo, entry.Relief, entry.Detail)); }
        if (numbers.TryGetValue(name, out int n)) { entries[n] = entry; return n; }
        numbers[name] = entries.Count;
        entries.Add(entry);
        return entries.Count - 1;
    }

    public bool TryFind(Symbol name, out int look) => numbers.TryGetValue(name, out look);

    Texture2D Plain(char use, Color texel)
    {
        if (textures.TryGetValue(("", use), out var known)) return known;
        var texture = new Texture2D(gpu, 1, 1);
        textures[("", use)] = texture;
        texture.SetData(new[] { texel });
        return texture;
    }

    Texture2D Load(string folder, string file, char use)
    {
        string path = Path.GetFullPath(Path.Combine(folder, file));
        if (textures.TryGetValue((path, use), out var known)) return known;
        return textures[(path, use)] = use switch
        {
            'c' => TexturePreparation.Load(gpu, path, TextureUse.Colour, cache),
            'r' => MaterialMaps.PrepareRelief(path).Create(gpu),
            'n' => Relief(path).Create(gpu),
            _ => MaterialMaps.PrepareDetail(path).Create(gpu),
        };
    }

    /// <summary>A plain normal map as a relief map: fully rough and open, green turned to run down the picture as v does.</summary>
    static PreparedTexture Relief(string path)
    {
        var source = TexturePreparation.Prepare(path, TextureUse.Data);
        var texels = source.Levels[0];
        for (int i = 0; i < texels.Length; i += 4)
            (texels[i], texels[i + 1], texels[i + 2], texels[i + 3]) = ((byte)(255 - texels[i + 1]), 255, 255, texels[i]);
        return MaterialMaps.PrepareRelief(texels, source.Width, source.Height);
    }

    public void Dispose() { foreach (var texture in textures.Values) texture.Dispose(); textures.Clear(); }
}
