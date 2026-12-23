using System.Numerics;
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
/// A surface's material as the importers write it (<c>name.material.json</c>), in the terms of metalness and roughness and of no
/// renderer: factors in linear light, each multiplied by its texture where it has one. What draws it decides how.
/// </summary>
public sealed class MaterialFile
{
    public const string Extension = ".material.json";
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public string Name { get; set; } = "";

    /// <summary>Linear, with alpha. The mesh's vertex colours already hold it, for a renderer that reads no material.</summary>
    public Vector4 BaseColor { get; set; } = Vector4.One;
    /// <summary>Display-encoded colour, alpha as it is.</summary>
    public MaterialTexture BaseColorMap { get; set; }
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

    /// <summary>
    /// The same maps as the engine's <c>MaterialMaps</c> reads them, where the import was told to pack them: relief (normal along +v,
    /// roughness, occlusion, normal along +u) and detail (metalness in rgb, height in alpha; no height: 1). Their factors are in them
    /// already.
    /// </summary>
    public MaterialTexture ReliefMap { get; set; }
    public MaterialTexture DetailMap { get; set; }

    public MaterialAlpha Alpha { get; set; }
    public float AlphaCutoff { get; set; } = .5f;
    public bool DoubleSided { get; set; }
    /// <summary>Shown in its base colour whatever the light.</summary>
    public bool Unlit { get; set; }

    /// <summary>Its textures, those it has.</summary>
    [JsonIgnore]
    public IEnumerable<MaterialTexture> Maps
    {
        get
        {
            foreach (var map in new[] { BaseColorMap, MetallicRoughnessMap, NormalMap, OcclusionMap, EmissiveMap, ReliefMap, DetailMap })
                if (map != null) yield return map;
        }
    }

    public static MaterialFile Parse(string text)
    {
        var file = AssetJson.Parse<MaterialFile>(text);
        return file.Version is >= 1 and <= CurrentVersion ? file : throw new InvalidDataException($"a material of version {file.Version}; this reads up to {CurrentVersion}");
    }

    public static MaterialFile Load(string path)
    {
        try { return Parse(File.ReadAllText(path)); }
        catch (InvalidDataException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    public string ToText() => AssetJson.Write(this);
    public void Save(string path) => PrefabFile.SaveText(path, ToText());
}
