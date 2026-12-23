using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Import;

/// <summary>What an asset was made from and by what, when it was last imported.</summary>
public sealed class ManifestEntry
{
    /// <summary>The importer and its version.</summary>
    public string Importer { get; set; } = "";
    /// <summary>The hash of the source's bytes.</summary>
    public string Source { get; set; } = "";
    /// <summary>The hash of the settings it read and of what else it was told.</summary>
    public string Settings { get; set; } = "";
    /// <summary>The other files it read, with their hashes.</summary>
    public SortedDictionary<string, string> Dependencies { get; set; } = new(StringComparer.Ordinal);
    /// <summary>The images it names, with what for.</summary>
    public SortedDictionary<string, TextureKind> References { get; set; } = new(StringComparer.Ordinal);
    /// <summary>The files it became, from the content folder.</summary>
    public List<string> Outputs { get; set; } = new();
    public List<string> Warnings { get; set; }
}

/// <summary>The record of a project's imports, by source. It holds no times and no places outside the project, so it can be committed.</summary>
public sealed class ImportManifest
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    public SortedDictionary<string, ManifestEntry> Assets { get; set; } = new(StringComparer.Ordinal);

    /// <summary>An empty one where there is none, or one of another version: then everything is imported again.</summary>
    public static ImportManifest Load(string path)
    {
        if (!File.Exists(path)) return new();
        var manifest = AssetJson.Load<ImportManifest>(path);
        return manifest.Version == CurrentVersion ? manifest : new();
    }

    /// <summary>Written only when it says something else, so a run that did nothing leaves the file alone.</summary>
    public void Save(string path)
    {
        string text = AssetJson.Write(this);
        if (!File.Exists(path) || File.ReadAllText(path) != text) PrefabFile.SaveText(path, text);
    }

    /// <summary>Why a source has to be imported, or null when what it became is still right.</summary>
    /// <param name="hashOf">The hash of a dependency as the entry names it, or null when it is gone.</param>
    /// <param name="exists">An output is in the content folder.</param>
    public static string Reason(ManifestEntry entry, string importer, string source, string settings, Func<string, string> hashOf, Func<string, bool> exists)
    {
        if (entry == null) return "new";
        if (entry.Source != source) return "changed";
        if (entry.Importer != importer) return "importer changed";
        if (entry.Settings != settings) return "settings changed";
        foreach (var (path, hash) in entry.Dependencies) if (hashOf(path) != hash) return $"{path} changed";
        foreach (string output in entry.Outputs) if (!exists(output)) return $"{output} is missing";
        return null;
    }

    public static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes).AsSpan(0, 16));

    /// <summary>A hash of the parts of the settings an importer reads, whatever the order their fields were written in, and of further words.</summary>
    public static string Hash(ImportSettings settings, IEnumerable<string> sections, params IEnumerable<string> more)
    {
        var text = new StringBuilder();
        foreach (string section in sections.Append("Name").Append("Folder").Order(StringComparer.Ordinal))
            if (settings.Json[section] is { } node) { text.Append(section).Append('='); Write(node); text.Append(';'); }
        foreach (string word in more) text.Append(word).Append('\n');
        return Hash(Encoding.UTF8.GetBytes(text.ToString()));

        void Write(JsonNode node)
        {
            if (node is not JsonObject fields) { text.Append(node?.ToJsonString() ?? "null"); return; }
            text.Append('{');
            foreach (var (name, value) in fields.OrderBy(f => f.Key, StringComparer.Ordinal)) { text.Append(name).Append(':'); Write(value); text.Append(','); }
            text.Append('}');
        }
    }
}

/// <summary>Hashes of files, kept by size and time of writing so that a file nobody touched is not read again. From any thread.</summary>
public sealed class FileHashes
{
    sealed record Stamp(long Size, long Written, string Hash);
    readonly Dictionary<string, Stamp> known;
    readonly string file;

    /// <param name="file">Where they are kept between runs. Losing it costs only the reading.</param>
    public FileHashes(string file)
    {
        this.file = file;
        try { known = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, Stamp>>(File.ReadAllText(file)) : new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { known = new(); }
        known ??= new();
    }

    /// <summary>The hash, or null when there is no such file.</summary>
    public string Of(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return null;
        long size = info.Length, written = info.LastWriteTimeUtc.Ticks;
        lock (known) if (known.TryGetValue(path, out var stamp) && stamp.Size == size && stamp.Written == written) return stamp.Hash;
        string hash;
        using (var stream = File.OpenRead(path)) hash = Convert.ToHexStringLower(SHA256.HashData(stream).AsSpan(0, 16));
        lock (known) known[path] = new(size, written, hash);
        return hash;
    }

    public void Save()
    {
        try { lock (known) PrefabFile.SaveText(file, JsonSerializer.Serialize(known)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
