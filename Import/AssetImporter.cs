using System.Reflection;

namespace CodexEngine.Import;

/// <summary>
/// Marks a class derived from <see cref="AssetImporter"/> and names the endings it takes. The engine's own and those in the project's
/// assemblies are found by it; a game's comes before the engine's for the same ending.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AssetImporterAttribute(params string[] extensions) : Attribute
{
    public string[] Extensions { get; } = extensions;
    /// <summary>Raised when the importer would write something else than before for the same source: its assets are then made again.</summary>
    public int Version { get; set; } = 1;
}

/// <summary>A file a source uses, and for an image what for.</summary>
public readonly record struct ImportReference(string Path, TextureKind Use);

/// <summary>
/// Turns one source file into content files. One instance serves all files of a run, from several threads at once: keep nothing in
/// fields. Failing is an exception, best an <see cref="InvalidDataException"/> that says what to do about it.
/// </summary>
public abstract class AssetImporter
{
    public abstract void Import(ImportContext context);

    /// <summary>The parts of the settings it reads (<see cref="ImportSettings.Section{T}"/>): a change in another leaves its assets as they are.</summary>
    public virtual string[] Sections => [];

    /// <summary>
    /// The images a source names in files of their own, before anything is imported: those among the project's sources are then imported
    /// for what the source uses them for, and it asks for their names with <see cref="ImportContext.TextureOf"/>.
    /// </summary>
    public virtual IEnumerable<ImportReference> References(string source) => [];
}

/// <summary>One importer with its endings.</summary>
public sealed record ImporterEntry(AssetImporter Importer, string Name, int Version);

/// <summary>The importers by the ending of the files they take.</summary>
public sealed class ImporterRegistry
{
    readonly Dictionary<string, ImporterEntry> byExtension = new(StringComparer.OrdinalIgnoreCase);

    public ImporterRegistry() => Register(typeof(ImporterRegistry).Assembly);

    /// <summary>Takes in an assembly's importers, before those already here.</summary>
    public void Register(Assembly assembly)
    {
        Type[] types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
        foreach (var type in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
            if (type.GetCustomAttribute<AssetImporterAttribute>() is { } mark)
            {
                if (type.IsAbstract || !typeof(AssetImporter).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null)
                    throw new InvalidOperationException($"{type.FullName} has [AssetImporter] and is no AssetImporter with a constructor without parameters");
                Register((AssetImporter)Activator.CreateInstance(type), mark.Version, mark.Extensions);
            }
    }

    public void Register(AssetImporter importer, int version, params string[] extensions)
    {
        var entry = new ImporterEntry(importer, importer.GetType().FullName, version);
        foreach (string extension in extensions) byExtension[extension.StartsWith('.') ? extension : "." + extension] = entry;
    }

    public ImporterEntry For(string path) => byExtension.GetValueOrDefault(Path.GetExtension(path));
    public IEnumerable<(string Extension, ImporterEntry Entry)> All => byExtension.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => (p.Key, p.Value));
    public IEnumerable<string> Sections => byExtension.Values.SelectMany(e => e.Importer.Sections).Append("Texture").Append("Model").Distinct();
}

/// <summary>One source being imported: what it is read through and written with. What it writes reaches the content folder only when all of it is done.</summary>
public sealed class ImportContext
{
    public ImportProject Project { get; init; }
    /// <summary>The source file.</summary>
    public string Source { get; init; }
    public ImportSettings Settings { get; init; }
    /// <summary>The asset's place without ending, from the content folder: <c>Props/crate</c>.</summary>
    public string Asset { get; init; }
    /// <summary>What a model uses this image for.</summary>
    public TextureKind Use { get; init; }
    public CancellationToken Cancel { get; init; }
    /// <summary>The asset an image among the sources becomes, or null.</summary>
    internal Func<string, string> Images = _ => null;
    internal readonly Dictionary<string, byte[]> Outputs = new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> Dependencies = new(StringComparer.OrdinalIgnoreCase);
    internal readonly List<string> Warnings = new();

    /// <summary>The asset's name alone.</summary>
    public string Name => Asset[(Asset.LastIndexOf('/') + 1)..];

    public byte[] ReadSource() => File.ReadAllBytes(Source);

    /// <summary>Another file the asset is made from: when it changes, the asset is made again.</summary>
    public byte[] Read(string path)
    {
        path = Path.GetFullPath(path);
        Dependencies.Add(path);
        return File.Exists(path) ? File.ReadAllBytes(path) : throw new FileNotFoundException($"it names {Project.KeyOf(path)}, which is not there");
    }

    /// <summary>Says something the person should know, with the asset made all the same.</summary>
    public void Warn(string line) { lock (Warnings) if (!Warnings.Contains(line)) Warnings.Add(line); }

    /// <param name="path">From the content folder.</param>
    public void Write(string path, byte[] data)
    {
        path = path.Replace('\\', '/');
        if (path.Split('/').Contains("..") || Path.IsPathRooted(path)) throw new InvalidDataException($"{path} is outside the content folder");
        if (!Outputs.TryAdd(path, data)) throw new InvalidDataException($"it writes {path} twice");
    }

    public void Write(string path, Action<Stream> write)
    {
        using var to = new MemoryStream();
        write(to);
        Write(path, to.ToArray());
    }

    public void Write(string path, string text) => Write(path, new System.Text.UTF8Encoding(false).GetBytes(text));

    public bool Writes(string path) => Outputs.ContainsKey(path);

    /// <summary>The texture an image file becomes by an import of its own, from the content folder, or null when it is not among the sources.</summary>
    public string TextureOf(string image) => Images(Path.GetFullPath(image));

    /// <summary>
    /// A file's or part's name as content may have it. A dot would be taken for an ending where textures are looked up, a bar for a
    /// game's mark, a leading # for a built-in.
    /// </summary>
    public static string SafeName(string name)
    {
        var letters = (name ?? "").Trim().ToCharArray();
        for (int i = 0; i < letters.Length; i++) if (letters[i] < 32 || "\\/:*?\"<>|.#".Contains(letters[i])) letters[i] = '_';
        return letters.Length == 0 ? "part" : new string(letters);
    }
}
