using CodexEngine.Rendering;

namespace CodexEngine.Import;

/// <summary>Images to .btex, made for what the model that names them uses them for, else for what their settings or their names say.</summary>
[AssetImporter(".png", ".jpg", ".jpeg", ".tga", ".bmp", Version = 1)]
public sealed class TextureImporter : AssetImporter
{
    public override string[] Sections => ["Texture"];

    public override void Import(ImportContext context)
    {
        var kind = context.Use != TextureKind.Auto ? context.Use : KindOf(Path.GetFileNameWithoutExtension(context.Source));
        byte[] pixels;
        int width, height;
        try { pixels = TexturePreparation.Decode(context.ReadSource(), out width, out height); }
        catch (Exception e) when (e is not (OutOfMemoryException or IOException)) { throw new InvalidDataException("the image cannot be read: " + e.Message, e); }
        context.Write(context.Asset + ".btex", TexturePreparation.Build(pixels, width, height, context.Settings.Texture.Options(kind)).Write);
    }

    static readonly (TextureKind Kind, string[] Endings)[] Named =
    [
        (TextureKind.Normal, ["n", "nrm", "nor", "norm", "normal", "normals", "normalmap", "normalgl", "normalogl"]),
        (TextureKind.Mask, ["orm", "arm", "rma", "mra", "mask", "masks", "metallicroughness", "roughnessmetallic", "metallicsmoothness", "rough", "roughness", "metal", "metallic", "metalness",
            "ao", "occlusion", "ambientocclusion", "height", "disp", "displacement"]),
    ];

    /// <summary>By the last word of a name, after an underscore, a dash, a dot or a blank: <c>brick_normal</c>.</summary>
    public static TextureKind KindOf(string name)
    {
        int cut = name.LastIndexOfAny(['_', '-', '.', ' ']);
        if (cut < 0) return TextureKind.Colour;
        string last = name[(cut + 1)..].ToLowerInvariant();
        foreach (var (kind, endings) in Named) if (endings.Contains(last)) return kind;
        return TextureKind.Colour;
    }
}

/// <summary>Sounds are taken over as they are, once their first bytes say that they are what their name does.</summary>
[AssetImporter(".wav", ".ogg", Version = 1)]
public sealed class AudioImporter : AssetImporter
{
    public override void Import(ImportContext context)
    {
        byte[] bytes = context.ReadSource();
        string ending = Path.GetExtension(context.Source).ToLowerInvariant();
        bool right = ending == ".ogg" ? bytes.AsSpan().StartsWith("OggS"u8) : bytes.Length > 12 && bytes.AsSpan().StartsWith("RIFF"u8) && bytes.AsSpan(8).StartsWith("WAVE"u8);
        if (!right) throw new InvalidDataException($"not a {ending} file, whatever its name");
        context.Write(context.Asset + ending, bytes);
    }
}
