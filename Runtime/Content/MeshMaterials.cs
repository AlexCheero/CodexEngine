using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Content;

/// <summary>
/// Which material each surface of a mesh has: what the import found (<see cref="ModelFile"/>), and over it what a person chose, kept
/// beside the mesh (<c>crate.meshmaterials.json</c> for <c>crate.brm</c>), so a new import does not undo it.
/// </summary>
public sealed class MeshMaterials
{
    public const string Extension = ".meshmaterials.json";
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    /// <summary>A material's file for each surface of a .brm or part of a .skin, in their order; empty text leaves it as the import has it.</summary>
    public string[] Materials { get; set; } = [];

    public static MeshMaterials Load(string path)
    {
        var file = AssetJson.Load<MeshMaterials>(path);
        return file.Version is >= 1 and <= CurrentVersion ? file : throw new InvalidDataException($"{path}: mesh materials of version {file.Version}; this reads up to {CurrentVersion}");
    }

    public string ToText() => AssetJson.Write(this);
    public void Save(string path) => PrefabFile.SaveText(path, ToText());

    /// <summary>Where the choices for a mesh are kept.</summary>
    public static string FileOf(string mesh) => Path.ChangeExtension(mesh, null) + Extension;

    /// <summary>The material of each surface, as many as either file names; empty text for a surface without one.</summary>
    /// <param name="content">The content folder.</param>
    /// <param name="mesh">The mesh's file, from it.</param>
    public static string[] Of(string content, string mesh)
    {
        var found = Imported(content, mesh);
        string own = Path.Combine(content, FileOf(mesh));
        if (!File.Exists(own)) return found;
        var chosen = Load(own).Materials;
        var both = new string[Math.Max(found.Length, chosen.Length)];
        for (int i = 0; i < both.Length; i++)
            both[i] = i < chosen.Length && !string.IsNullOrEmpty(chosen[i]) ? chosen[i] : i < found.Length ? found[i] ?? "" : "";
        return both;
    }

    /// <summary>The same without a person's choices.</summary>
    public static string[] Imported(string content, string mesh)
    {
        mesh = mesh.Replace('\\', '/');
        // (a model split by its nodes has one info for all its meshes, whose names begin with the model's: crate_lid.brm, crate.modelinfo.json)
        for (string stem = Path.ChangeExtension(mesh, null); ;)
        {
            string info = Path.Combine(content, stem + ModelFile.Extension);
            if (File.Exists(info))
                foreach (var one in ModelFile.Load(info).Meshes)
                    if (one.Mesh.Equals(mesh, StringComparison.OrdinalIgnoreCase)) return one.Materials;
            int cut = stem.LastIndexOf('_');
            if (cut <= stem.LastIndexOf('/') + 1) return [];
            stem = stem[..cut];
        }
    }
}
