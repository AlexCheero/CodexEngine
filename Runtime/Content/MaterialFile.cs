using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Content;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

public enum MaterialAlpha
{
    /// <summary>Alpha is not looked at.</summary>
    Opaque,
    /// <summary>Cut out where alpha is below <see cref="MaterialFile.AlphaCutoff"/>.</summary>
    Mask,
    /// <summary>Drawn over what is behind it by its alpha.</summary>
    Blend
}

/// <summary>How a surface answers light. An effect of the material's own (<see cref="MaterialFile.Shader"/>) is told it and may do as it likes.</summary>
public enum MaterialShading
{
    /// <summary>By metalness and roughness.</summary>
    Lit,
    /// <summary>Shown in its base colour, with its glow, whatever the light.</summary>
    Unlit,
    /// <summary>Light creeps under the surface: its edge is soft, and red before it is dark (<see cref="MaterialFile.Scatter"/>).</summary>
    Skin,
    /// <summary>Lit, with the two bands of light across strands that hang down.</summary>
    Hair,
    /// <summary>Seen through by its alpha while its highlights and reflections keep their strength; drawn as <see cref="MaterialAlpha.Blend"/> whatever <see cref="MaterialFile.Alpha"/> says.</summary>
    Glass,
    /// <summary>Lit from behind as well (<see cref="MaterialFile.Scatter"/>), and as if it faced up a little: leaves and grass.</summary>
    Foliage
}

/// <summary>A material's use of a texture.</summary>
public sealed class MaterialTexture
{
    /// <summary>The texture's file, from the content folder: <c>Textures/crate_wood.btex</c>.</summary>
    public string Texture { get; set; } = "";
    /// <summary>uv = turned(uv * Scale) + Offset, turned by <see cref="Rotation"/> radians from u toward -v (as KHR_texture_transform has it).</summary>
    public Vector2 Scale { get; set; } = Vector2.One;
    public Vector2 Offset { get; set; }
    public float Rotation { get; set; }

    [JsonIgnore] public bool Moved => Scale != Vector2.One || Offset != Vector2.Zero || Rotation != 0;

    public Vector2 Apply(Vector2 uv)
    {
        uv *= Scale;
        if (Rotation != 0) { var (sin, cos) = MathF.SinCos(Rotation); uv = new(cos * uv.X + sin * uv.Y, cos * uv.Y - sin * uv.X); }
        return uv + Offset;
    }
}

/// <summary>
/// One value of a material's own effect (<see cref="MaterialFile.Parameters"/>). In the file: a number, 2 to 4 numbers in brackets,
/// true or false (1 or 0), or a texture's file.
/// </summary>
[JsonConverter(typeof(Json))]
public readonly record struct MaterialValue(Vector4 Numbers, int Count, string Texture)
{
    public static MaterialValue Of(float x) => new(new(x, 0, 0, 0), 1, null);
    public static MaterialValue Of(Vector2 v) => new(new(v, 0, 0), 2, null);
    public static MaterialValue Of(Vector3 v) => new(new(v, 0), 3, null);
    public static MaterialValue Of(Vector4 v) => new(v, 4, null);
    public static MaterialValue Of(string texture) => new(default, 0, texture ?? "");
    public bool IsTexture => Texture != null;

    internal sealed class Json : JsonConverter<MaterialValue>
    {
        public override MaterialValue Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o)
        {
            switch (r.TokenType)
            {
                case JsonTokenType.Number: return Of(r.GetSingle());
                case JsonTokenType.True: return Of(1);
                case JsonTokenType.False: return Of(0);
                case JsonTokenType.String: return Of(r.GetString());
                case JsonTokenType.StartArray:
                    var v = Vector4.Zero;
                    int n = 0;
                    while (r.Read() && r.TokenType == JsonTokenType.Number) { if (n == 4) throw new JsonException("a parameter has 4 numbers at most"); v[n++] = r.GetSingle(); }
                    if (r.TokenType != JsonTokenType.EndArray || n < 2) throw new JsonException("2 to 4 numbers in brackets expected");
                    return new(v, n, null);
            }
            throw new JsonException("a parameter is a number, 2 to 4 numbers in brackets, true, false or a texture's file");
        }

        public override void Write(Utf8JsonWriter w, MaterialValue v, JsonSerializerOptions o)
        {
            if (v.IsTexture) { w.WriteStringValue(v.Texture); return; }
            if (v.Count <= 1) { w.WriteNumberValue(float.IsFinite(v.Numbers.X) ? v.Numbers.X : 0); return; }
            w.WriteStartArray();
            for (int i = 0; i < v.Count; i++) w.WriteNumberValue(float.IsFinite(v.Numbers[i]) ? v.Numbers[i] : 0);
            w.WriteEndArray();
        }
    }
}

/// <summary>
/// A surface's material (<c>name.material.json</c>), as the importers and the editor write it, in the terms of metalness and roughness:
/// factors in linear light, each multiplied by its texture where it has one. The engine's <c>MaterialLibrary</c> draws it; another
/// renderer may read it its own way.
/// <para>A material with a <see cref="Parent"/> holds in its file only what it has otherwise. <see cref="Load(string, string)"/> gives it whole,
/// <see cref="ToText(MaterialFile)"/> writes it so again.</para>
/// </summary>
public sealed class MaterialFile
{
    public const string Extension = ".material.json";
    public const int CurrentVersion = 2;
    /// <summary>The deepest relief of a <see cref="HeightMap"/> that is drawn, in metres.</summary>
    public const float MostDepth = .1f;

    public int Version { get; set; } = CurrentVersion;
    public string Name { get; set; } = "";
    /// <summary>The material this one is made from, from the content folder; empty for none.</summary>
    public string Parent { get; set; } = "";

    public MaterialShading Shading { get; set; }
    /// <summary>Linear, with alpha.</summary>
    public Vector4 BaseColor { get; set; } = Vector4.One;
    /// <summary>Display-encoded colour, alpha as it is.</summary>
    public MaterialTexture BaseColorMap { get; set; }
    /// <summary>Multiplies the colour as it is displayed, like an entity's own tint: for a child in another colour.</summary>
    public Vector3 Tint { get; set; } = Vector3.One;
    /// <summary>Whether the mesh's vertex colours multiply the base colour. (An imported mesh always holds colours: its materials' base colour, for a renderer that reads no material.)</summary>
    public bool MeshColors { get; set; }
    /// <summary>The base colour that is in the mesh's vertex colours already, linear, and is divided out of them again.</summary>
    public Vector4 MeshColorBase { get; set; } = Vector4.One;

    public float Metallic { get; set; }
    public float Roughness { get; set; } = 1;
    /// <summary>Roughness in green, metalness in blue.</summary>
    public MaterialTexture MetallicRoughnessMap { get; set; }
    /// <summary>Tangent space, x along +u in red, y against +v (up in the picture) in green, z in blue.</summary>
    public MaterialTexture NormalMap { get; set; }
    public float NormalScale { get; set; } = 1;
    /// <summary>In red.</summary>
    public MaterialTexture OcclusionMap { get; set; }
    /// <summary>0: the occlusion map does nothing, 1: all of it.</summary>
    public float OcclusionStrength { get; set; } = 1;
    /// <summary>Linear, above 1 for what is brighter than white.</summary>
    public Vector3 Emissive { get; set; }
    /// <summary>Display-encoded colour.</summary>
    public MaterialTexture EmissiveMap { get; set; }

    /// <summary>In red: 1 the surface, 0 its full <see cref="HeightDepth"/> below, seen by parallax.</summary>
    public MaterialTexture HeightMap { get; set; }
    /// <summary>Metres; 0: the height map does nothing.</summary>
    public float HeightDepth { get; set; }

    /// <summary>A second, finer pattern over the first, usually with a <see cref="MaterialTexture.Scale"/> of several times: a colour that multiplies by twice itself (middle grey changes nothing).</summary>
    public MaterialTexture FineColorMap { get; set; }
    /// <summary>Its bumps, as <see cref="NormalMap"/> has them.</summary>
    public MaterialTexture FineNormalMap { get; set; }
    /// <summary>How much of both there is.</summary>
    public float FineStrength { get; set; } = 1;

    /// <summary>A clear layer of lacquer on top, 0 to 1, with a roughness of its own.</summary>
    public float Clearcoat { get; set; }
    public float ClearcoatRoughness { get; set; } = .1f;
    /// <summary>How far light goes through <see cref="MaterialShading.Skin"/> and <see cref="MaterialShading.Foliage"/>, 0 to 1.</summary>
    public float Scatter { get; set; } = .5f;

    /// <summary>
    /// The same maps as the engine's <c>MaterialMaps</c> reads them, where the import was told to pack them: relief (normal along +v,
    /// roughness, occlusion, normal along +u) and detail (metalness in rgb, height in alpha; no height: 1). Their factors are in them
    /// already. A material that has them is drawn with them and not with the maps and factors they were packed from.
    /// </summary>
    public MaterialTexture ReliefMap { get; set; }
    public MaterialTexture DetailMap { get; set; }

    public MaterialAlpha Alpha { get; set; }
    public float AlphaCutoff { get; set; } = .5f;
    /// <summary>Drawn from behind as well.</summary>
    public bool DoubleSided { get; set; }
    public bool ReceivesDecals { get; set; } = true;
    public bool CastsShadows { get; set; } = true;

    /// <summary>
    /// An effect of its own in the place of the stock one: a compiled one from the content folder (<c>Shaders/lava.cfx</c>), with the
    /// techniques of the engine's Shaders/MaterialPasses.inc.slang. Empty: the stock one.
    /// </summary>
    public string Shader { get; set; } = "";
    /// <summary>Values for that effect, by the names of its parameters. One the effect has not is left out, and said once.</summary>
    public SortedDictionary<string, MaterialValue> Parameters { get; set; }

    [JsonIgnore] public bool Unlit { get => Shading == MaterialShading.Unlit; set => Shading = value ? MaterialShading.Unlit : Shading == MaterialShading.Unlit ? MaterialShading.Lit : Shading; }
    /// <summary>It is drawn after what is solid, over what is behind it.</summary>
    [JsonIgnore] public bool SeenThrough => Alpha == MaterialAlpha.Blend || Shading == MaterialShading.Glass;

    /// <summary>Its textures, those it has. (Not those among its <see cref="Parameters"/>.)</summary>
    [JsonIgnore]
    public IEnumerable<MaterialTexture> Maps
    {
        get
        {
            foreach (var map in new[] { BaseColorMap, MetallicRoughnessMap, NormalMap, OcclusionMap, EmissiveMap, HeightMap, FineColorMap, FineNormalMap, ReliefMap, DetailMap })
                if (map != null) yield return map;
        }
    }

    // ---------------------------------------------------------------- reading
    /// <summary>A material by its text alone: what comes from a parent is not in it.</summary>
    public static MaterialFile Parse(string text) => Made(Fields(text));

    /// <summary>The same from a file.</summary>
    public static MaterialFile Load(string path)
    {
        try { return Parse(File.ReadAllText(path)); }
        catch (InvalidDataException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    /// <summary>A material with all it has from its parents.</summary>
    /// <param name="content">The content folder.</param>
    /// <param name="name">The file, from that folder.</param>
    public static MaterialFile Load(string content, string name) => Whole(name, file => File.ReadAllText(Path.Combine(content, file)));

    /// <summary>The same with the texts from elsewhere than files, by their names from the content folder.</summary>
    public static MaterialFile Whole(string name, Func<string, string> read) => Whole(name, read(name), read);

    /// <summary>The same for a text that is not in its file yet.</summary>
    public static MaterialFile Whole(string name, string text, Func<string, string> read)
    {
        var chain = new List<JsonObject>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (string at = name; ;)
        {
            if (!names.Add(Plain(at))) throw new InvalidDataException($"{name}: {at} is among its own parents");
            try
            {
                var fields = Fields(at == name ? text : read(at));
                Made(fields);       // (a mistake is told of the file it is in)
                chain.Add(fields);
            }
            catch (InvalidDataException e) { throw new InvalidDataException($"{at}: {e.Message}", e); }
            string parent = chain[^1]["Parent"]?.GetValue<string>() ?? "";
            if (parent.Length == 0) break;
            at = parent;
        }
        var whole = chain[^1];
        for (int i = chain.Count - 2; i >= 0; i--) whole = Over(whole, chain[i]);
        return Made(whole);

        static string Plain(string path) => path.Replace('\\', '/');
    }

    /// <summary>A file's fields, those of an older version put as this one has them.</summary>
    static JsonObject Fields(string text)
    {
        JsonObject fields;
        try { fields = JsonNode.Parse(text, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject; }
        catch (JsonException e) { throw new InvalidDataException(e.Message, e); }
        if (fields == null) throw new InvalidDataException("a material is an object in braces");
        int version;
        try { version = fields["Version"]?.GetValue<int>() ?? CurrentVersion; }
        catch (Exception e) when (e is FormatException or InvalidOperationException) { throw new InvalidDataException("Version is not a whole number", e); }
        if (version is < 1 or > CurrentVersion) throw new InvalidDataException($"a material of version {version}; this reads up to {CurrentVersion}");
        if (version == 1) Upgrade(fields);
        fields["Version"] = CurrentVersion;
        return fields;
    }

    /// <summary>Version 1 had an <c>Unlit</c> in the shading's place, and the base colour was always in the mesh's colours as well.</summary>
    static void Upgrade(JsonObject fields)
    {
        if (fields.Remove("Unlit", out var unlit) && unlit is JsonValue v && v.TryGetValue(out bool on) && on) fields["Shading"] = nameof(MaterialShading.Unlit);
        fields["MeshColors"] = true;
        if (fields["BaseColor"] is not JsonArray { Count: 4 } color) return;
        var held = (JsonArray)color.DeepClone();
        if ((fields["Alpha"] as JsonValue)?.ToString() is null or nameof(MaterialAlpha.Opaque)) held[3] = 1;
        fields["MeshColorBase"] = held;
    }

    static MaterialFile Made(JsonObject fields)
    {
        // (a field cleared here is as if it had never been given: null says so only to a parent)
        var given = new JsonObject();
        foreach (var (name, value) in fields)
            if (value == null) { if (!Defaults.ContainsKey(name)) throw new InvalidDataException($"a material has no field {name}"); }
            else given[name] = name == nameof(Parameters) && value is JsonObject own ? Held(own) : value.DeepClone();
        MaterialFile file;
        try { file = given.Deserialize<MaterialFile>(AssetJson.Options); }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException) { throw new InvalidDataException(e.Message, e); }
        if (file.Parameters is { Count: 0 }) file.Parameters = null;
        return file;

        static JsonObject Held(JsonObject own)
        {
            var held = new JsonObject();
            foreach (var (name, value) in own) if (value != null) held[name] = value.DeepClone();
            return held;
        }
    }

    /// <summary>What a child gives in the place of what its parent has; null takes away. Its parameters are taken one by one.</summary>
    static JsonObject Over(JsonObject parent, JsonObject child)
    {
        var whole = (JsonObject)parent.DeepClone();
        whole.Remove(nameof(Parent)); whole.Remove(nameof(Name));
        foreach (var (name, value) in child)
        {
            if (name == nameof(Parameters) && value is JsonObject own && whole[name] is JsonObject before)
                foreach (var (key, one) in own) before[key] = one?.DeepClone();
            else whole[name] = value?.DeepClone();
        }
        return whole;
    }

    // ---------------------------------------------------------------- writing
    static readonly JsonSerializerOptions All = new(AssetJson.Options) { DefaultIgnoreCondition = JsonIgnoreCondition.Never };
    static readonly JsonObject Defaults = (JsonObject)JsonSerializer.SerializeToNode(new MaterialFile(), All);

    /// <summary>The text of a material with no parent, or with one that is not at hand: then every field is in it, and none comes from the parent.</summary>
    public string ToText() => Parent.Length == 0 ? ToText(null) : ComponentJson.Text(JsonSerializer.SerializeToNode(this, All));

    /// <summary>The text with only what differs from the parent, whole as <see cref="Load(string, string)"/> gives it; null: from a material nothing was set in.</summary>
    public string ToText(MaterialFile parent)
    {
        var mine = (JsonObject)JsonSerializer.SerializeToNode(this, All);
        var theirs = parent == null ? Defaults : (JsonObject)JsonSerializer.SerializeToNode(parent, All);
        var fields = new JsonObject { ["Version"] = CurrentVersion, ["Name"] = Name };
        if (Parent.Length > 0) fields["Parent"] = Parent;
        foreach (var (name, value) in mine)
        {
            if (name is nameof(Version) or nameof(Name) or nameof(Parent) || JsonNode.DeepEquals(value, theirs[name])) continue;
            if (name == nameof(Parameters) && theirs[name] is JsonObject before)
            {
                var own = new JsonObject();
                if (value is JsonObject now) foreach (var (key, one) in now) if (!JsonNode.DeepEquals(one, before[key])) own[key] = one.DeepClone();
                foreach (var (key, _) in before) if (value?[key] == null) own[key] = null;
                fields[name] = own;
            }
            else fields[name] = value?.DeepClone();
        }
        return ComponentJson.Text(fields);
    }

    /// <summary>The names of the fields this has otherwise than a parent, whole, or than a new material.</summary>
    public HashSet<string> Changed(MaterialFile parent)
    {
        var mine = (JsonObject)JsonSerializer.SerializeToNode(this, All);
        var theirs = parent == null ? Defaults : (JsonObject)JsonSerializer.SerializeToNode(parent, All);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, value) in mine) if (name is not (nameof(Version) or nameof(Name) or nameof(Parent)) && !JsonNode.DeepEquals(value, theirs[name])) found.Add(name);
        return found;
    }

    public void Save(string path) => PrefabFile.SaveText(path, ToText());
}
