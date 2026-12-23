using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexEngine.Runtime.Animation;
using CodexEngine.Runtime.Content;
using CodexEngine.Rendering;

namespace CodexEngine.Import;

/// <summary>What an image holds, which decides how it is averaged and stored.</summary>
public enum TextureKind
{
    /// <summary>As the model that uses it says, else by the end of its name (<c>_n</c>, <c>_normal</c>, <c>_orm</c>, ...), else colour.</summary>
    Auto,
    /// <summary>Display-encoded (sRGB) colour, with coverage in alpha.</summary>
    Colour,
    /// <summary>A number per channel, averaged as stored.</summary>
    Data,
    /// <summary>Metalness, roughness, occlusion and the like, a channel each: stored as <see cref="Data"/>.</summary>
    Mask,
    /// <summary>A tangent-space normal map.</summary>
    Normal,
    /// <summary>One channel, <see cref="TextureSettings.Channel"/>, in red, green and blue.</summary>
    Single,
    /// <summary>RGBM light, as baked lightmaps hold it.</summary>
    Radiance
}

public sealed class TextureSettings
{
    public TextureKind Use { get; set; }
    /// <summary>The longest side in texels; 0: as it is.</summary>
    public int MaxSize { get; set; }
    public bool Mips { get; set; } = true;
    /// <summary>BC7. The image is then resized to sides that are powers of two where they are not.</summary>
    public bool Compress { get; set; } = true;
    /// <summary>The channel a <see cref="TextureKind.Single"/> keeps, 1 to 4 (red to alpha).</summary>
    public int Channel { get; set; } = 1;
    /// <summary>For normal maps with green down the picture (DirectX, Unreal).</summary>
    public bool FlipGreen { get; set; }
    /// <summary>For cutouts: the alpha they are tested against, whose share the smaller levels keep. 0: none.</summary>
    public float KeepCoverage { get; set; }

    /// <param name="kind">What it is used for, when <see cref="Use"/> does not say.</param>
    /// <param name="known">It is used for that whatever <see cref="Use"/> says: a texture inside a model, which has them all.</param>
    public TextureOptions Options(TextureKind kind, bool known = false)
    {
        if (Use != TextureKind.Auto && !known) kind = Use;
        return new TextureOptions(kind switch { TextureKind.Colour or TextureKind.Auto => TextureUse.Colour, TextureKind.Normal => TextureUse.Normal, TextureKind.Radiance => TextureUse.Radiance, _ => TextureUse.Data })
        {
            MaxSize = MaxSize, Mips = Mips, Compress = Compress, KeepCoverage = KeepCoverage,
            Channel = kind == TextureKind.Single ? Channel : 0, FlipGreen = FlipGreen && kind == TextureKind.Normal,
        };
    }
}

public enum ModelKind
{
    /// <summary><see cref="Skinned"/> when it has a skin or clips, else <see cref="Static"/>.</summary>
    Auto,
    /// <summary>One .brm, as it stands at rest.</summary>
    Static,
    /// <summary>A .skin, and a .cxanim with its skeleton and clips.</summary>
    Skinned,
    /// <summary>The skeleton and the clips alone, for a file of animations.</summary>
    Animation
}

public enum ModelUp { Y, Z }

/// <summary>Which way a model looks in its file. The engine's look toward -Z.</summary>
public enum ModelFront { PlusZ, MinusZ, PlusX, MinusX }

public sealed class ModelSettings
{
    public ModelKind Kind { get; set; }
    /// <summary>The engine's unit is the metre, and so is glTF's: .01 for a file in centimetres.</summary>
    public float Scale { get; set; } = 1;
    public ModelUp Up { get; set; }
    /// <summary>glTF says +Z. <see cref="ModelFront.MinusZ"/> leaves a file alone that was made for the engine's axes.</summary>
    public ModelFront Front { get; set; }
    /// <summary>A mesh for each node that has one, and a prefab with all of them in their places, in place of one mesh.</summary>
    public bool Split { get; set; }
    /// <summary>Writes the .material.json files and textures. Off: surfaces only name their textures.</summary>
    public bool Materials { get; set; } = true;
    /// <summary>Also makes the relief and detail maps that the engine's MaterialMaps reads, out of the material's own.</summary>
    public bool PackMaps { get; set; }
    /// <summary>Puts the base colour map's offset, turn and scale into the uvs, where a renderer needs to know nothing of them.</summary>
    public bool BakeUvTransform { get; set; } = true;
    public bool Clips { get; set; } = true;
    /// <summary>Clips are sampled this many times a second.</summary>
    public float ClipRate { get; set; } = 30;
    /// <summary>The clips that go round, by name, with * and ?: <c>["idle", "walk*"]</c>.</summary>
    public string[] Loops { get; set; } = [];
    /// <summary>What of <see cref="RootBone"/>'s motion is taken out of the clips and into their root track.</summary>
    public RootMotionParts RootMotion { get; set; }
    /// <summary>The bone that carries the body, the hips; needed for <see cref="RootMotion"/>.</summary>
    public string RootBone { get; set; }
}

/// <summary>
/// What a source file is imported with: the settings of its folders, from the outermost in, then its own, laid over each other field
/// by field.
/// </summary>
public sealed class ImportSettings
{
    /// <summary>Not imported.</summary>
    public bool Skip { get; init; }
    /// <summary>The asset's name in place of the file's.</summary>
    public string Name { get; init; }
    /// <summary>The asset's folder, from the content folder, in place of the one that mirrors the source's.</summary>
    public string Folder { get; init; }
    /// <summary>All of it as the files say.</summary>
    public JsonObject Json { get; init; } = new();

    TextureSettings texture; ModelSettings model;
    public TextureSettings Texture => texture ??= Section<TextureSettings>("Texture");
    public ModelSettings Model => model ??= Section<ModelSettings>("Model");

    /// <summary>A part by its name, for an importer of the game's own; what no file sets has the type's defaults.</summary>
    public T Section<T>(string name) where T : new()
    {
        if (Json[name] is not { } node) return new T();
        try { return node.Deserialize<T>(AssetJson.Options) ?? new T(); }
        catch (JsonException e) { throw new InvalidDataException($"import settings, {name}: {e.Message}", e); }
    }
}

/// <summary>Finds and merges the settings files.</summary>
public sealed class ImportSettingsReader
{
    /// <summary>A folder's file, for all below it, and the ending of a single source's.</summary>
    public const string FolderFile = "import.json", FileEnding = ".import.json";
    static readonly string[] Plain = ["Skip", "Name", "Folder", "Files"];

    readonly HashSet<string> sections;
    readonly Dictionary<string, JsonObject> read = new(StringComparer.Ordinal);

    /// <param name="sections">The parts the importers know; another in a file is an error.</param>
    public ImportSettingsReader(IEnumerable<string> sections) => this.sections = new(sections, StringComparer.Ordinal);

    public static bool IsSettings(string path) => path.EndsWith(FileEnding, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).Equals(FolderFile, StringComparison.OrdinalIgnoreCase);

    /// <param name="root">The source folder the file is under: settings are looked for from there on.</param>
    public ImportSettings For(string source, string root) => For(source, root, Read(source + FileEnding));

    /// <summary>What it would be imported with were its own file this one (null: none), for an editor of settings.</summary>
    public ImportSettings For(string source, string root, JsonObject its)
    {
        var all = new JsonObject();
        string name = Path.GetFileName(source), folder = root;
        Folder(folder);
        string inside = Path.GetRelativePath(root, Path.GetDirectoryName(source));
        if (inside != ".") foreach (string part in inside.Split(Path.DirectorySeparatorChar)) Folder(folder = Path.Combine(folder, part));
        if (its != null) Over(all, its);
        try
        {
            var settings = new ImportSettings { Json = all, Skip = all["Skip"]?.GetValue<bool>() ?? false, Name = all["Name"]?.GetValue<string>(), Folder = all["Folder"]?.GetValue<string>() };
            // (read now, so that a wrong field is said for the file it is in the way of)
            _ = settings.Texture; _ = settings.Model;
            return settings;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException) { throw new InvalidDataException("import settings: " + e.Message, e); }

        void Folder(string at)
        {
            if (Read(Path.Combine(at, FolderFile)) is not { } folders) return;
            Over(all, folders);
            // (a name is one file's)
            all.Remove("Name");
            if (folders["Files"] is not JsonObject files) return;
            foreach (var (pattern, over) in files)
                if (over is JsonObject more && FileSystemName.MatchesSimpleExpression(pattern, name)) Over(all, more);
        }
    }

    static void Over(JsonObject to, JsonObject from)
    {
        foreach (var (key, value) in from)
        {
            if (key == "Files") continue;
            if (value is JsonObject inner && to[key] is JsonObject known) Over(known, inner);
            else to[key] = value?.DeepClone();
        }
    }

    JsonObject Read(string path)
    {
        if (read.TryGetValue(path, out var known)) return known;
        if (!File.Exists(path)) return read[path] = null;
        try
        {
            var all = JsonNode.Parse(File.ReadAllText(path), documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new InvalidDataException($"{path}: not an object");
            Known(all);
            if (all["Files"] is JsonObject files) foreach (var (pattern, its) in files) Known(its as JsonObject ?? throw new InvalidDataException($"{path}: Files, {pattern}: not an object"));
            return read[path] = all;

            void Known(JsonObject its)
            {
                foreach (var (key, _) in its)
                    if (!sections.Contains(key) && !Plain.Contains(key)) throw new InvalidDataException($"{path}: no setting {key}; there are {string.Join(", ", Plain.Concat(sections))}");
            }
        }
        catch (JsonException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }
}
