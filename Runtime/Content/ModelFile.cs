using System.Numerics;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Content;

using Vector3 = System.Numerics.Vector3;

/// <summary>
/// What an imported model consists of (<c>name.model.json</c>), which the mesh formats do not say: which material each surface has,
/// which clips came with it. Files are named from the content folder.
/// </summary>
public sealed class ModelFile
{
    public const string Extension = ".model.json";
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    /// <summary>The meshes: one, or one for each node when the import was told to split it.</summary>
    public ModelMesh[] Meshes { get; set; } = [];
    /// <summary>The skeleton's file, or null for a model that does not move.</summary>
    public string Skeleton { get; set; }
    public ModelClip[] Clips { get; set; } = [];

    public static ModelFile Load(string path)
    {
        var file = AssetJson.Load<ModelFile>(path);
        return file.Version is >= 1 and <= CurrentVersion ? file : throw new InvalidDataException($"{path}: a model of version {file.Version}; this reads up to {CurrentVersion}");
    }

    public string ToText() => AssetJson.Write(this);
    public void Save(string path) => PrefabFile.SaveText(path, ToText());
}

public sealed class ModelMesh
{
    /// <summary>A .brm, or a .skin with bones.</summary>
    public string Mesh { get; set; } = "";
    /// <summary>The material of each surface of a .brm or part of a .skin, in their order; empty text for one without.</summary>
    public string[] Materials { get; set; } = [];
    public Vector3 Min { get; set; }
    public Vector3 Max { get; set; }
}

public sealed class ModelClip
{
    public string Name { get; set; } = "";
    public string Clip { get; set; } = "";
    public float Duration { get; set; }
}
