using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace CodexEngine.Export;

/// <summary>
/// Puts the licences of what a published game holds beside it: those of the NuGet packages and of .NET itself, out of the packages the publish
/// used, those the engine's projects bring (<c>Content/Licenses</c>), the game's own, and an index over them. It gathers what the packages say of
/// themselves; whether that is all a game owes is for the people who give it away or sell it.
/// </summary>
static class NoticeGathering
{
    public const string Folder = "Licenses", Index = "THIRD-PARTY.txt";
    static readonly FilePatterns Names = new("license*", "licence*", "notice*", "copying*", "*third*party*", "*-license*", "*_license*");
    static readonly string[] Texts = ["", ".txt", ".md", ".rst", ".html"];

    /// <param name="game">The published folder.</param>
    /// <param name="packages">The folders of NuGet's packages.</param>
    /// <param name="own">Full paths of the game's own licence files.</param>
    /// <param name="more">Packages the game's own list does not name.</param>
    /// <returns>Lines to tell: packages that say nothing of a licence.</returns>
    public static List<string> Gather(string game, IReadOnlyList<string> packages, IEnumerable<string> own, string product, IEnumerable<(string Id, string Version)> more = null)
    {
        var tell = new List<string>();
        // (what the engine's projects put there themselves stays where it is)
        var brought = Directory.EnumerateFiles(game, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(game, f).Replace('\\', '/')).Where(f => Texts.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Where(f => f.Contains("/Licenses/", StringComparison.OrdinalIgnoreCase) || Names.Match(f)).Order(StringComparer.Ordinal).ToArray();
        string folder = Path.Combine(game, Folder);
        Directory.CreateDirectory(folder);
        var index = new StringBuilder($"{product} contains software and other works by third parties. What each is and its terms:\r\n");
        // The same text comes with many packages: it is kept once.
        var known = new Dictionary<string, string>();
        foreach (string file in brought) known.TryAdd(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(game, file)))), file);
        string Keep(string name, byte[] text)
        {
            string hash = Convert.ToHexString(SHA256.HashData(text));
            if (known.TryGetValue(hash, out var there)) return there;
            // (another text may have the name: a package can bring a LICENSE.txt for each thing in it)
            string ending = Path.GetExtension(name), stem = name[..^ending.Length];
            for (int i = 2; File.Exists(Path.Combine(folder, name)); i++) name = $"{stem}-{i}{ending}";
            string path = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, text);
            return known[hash] = $"{Folder}/{name}";
        }

        foreach (string file in own.Order(StringComparer.OrdinalIgnoreCase)) index.Append($"\r\n{Path.GetFileNameWithoutExtension(file)}\r\n    {Keep("Game/" + Path.GetFileName(file), File.ReadAllBytes(file))}\r\n");
        if (brought.Length > 0) index.Append($"\r\nParts of CodexEngine by others\r\n{string.Concat(brought.Select(f => $"    {f}\r\n"))}");
        if (Directory.EnumerateFiles(game, "CodexEngine.Rendering.dll", SearchOption.AllDirectories).Any())
        {
            using var font = typeof(NoticeGathering).Assembly.GetManifestResourceStream("DejaVu-LICENSE.txt");
            var text = new byte[font.Length];
            font.ReadExactly(text);
            index.Append($"\r\nDejaVu Sans Mono (the engine's console and debug text)\r\n    {Keep("DejaVu-LICENSE.txt", text)}\r\n");
        }
        foreach (var (id, version) in Packages(game).Union(more ?? []))
        {
            string at = packages.Select(p => Path.Combine(p, id.ToLowerInvariant(), version.ToLowerInvariant())).FirstOrDefault(Directory.Exists);
            index.Append($"\r\n{id} {version}\r\n");
            if (at == null) { tell.Add($"{id} {version}: not among NuGet's packages, so its licence is not here"); index.Append("    (no notice found)\r\n"); continue; }
            var (terms, copyright, home) = Says(at, id);
            if (terms != null) index.Append($"    {terms}\r\n");
            if (copyright != null) index.Append($"    {copyright}\r\n");
            if (home != null) index.Append($"    {home}\r\n");
            var files = Directory.EnumerateFiles(at).Where(f => Names.Match(Path.GetFileName(f)))
                .Concat(Directory.EnumerateDirectories(at).Where(d => Path.GetFileName(d).ToUpperInvariant() is "LICENSES" or "LICENCES" or "NOTICES").SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)))
                .Where(f => Texts.Contains(Path.GetExtension(f).ToLowerInvariant())).Order(StringComparer.Ordinal).ToArray();
            foreach (string file in files) index.Append($"    {Keep($"{id}/{Path.GetFileName(file)}", File.ReadAllBytes(file))}\r\n");
            if (files.Length == 0 && terms == null) tell.Add($"{id} {version} says nothing of its licence");
        }
        File.WriteAllText(Path.Combine(folder, Index), index.ToString());
        return tell;
    }

    /// <summary>The packages whose files are in the game, as its deps.json lists them, with .NET's own.</summary>
    static List<(string Id, string Version)> Packages(string game)
    {
        var found = new SortedSet<(string, string)>();
        foreach (string file in Directory.EnumerateFiles(game, "*.deps.json", SearchOption.AllDirectories))
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            if (!document.RootElement.TryGetProperty("libraries", out var libraries)) continue;
            foreach (var library in libraries.EnumerateObject())
            {
                string type = library.Value.GetProperty("type").GetString();
                int slash = library.Name.IndexOf('/');
                if (type is not ("package" or "runtimepack") || slash < 0) continue;
                string id = library.Name[..slash];
                // ("runtimepack.Microsoft.NETCore.App.Runtime.win-x64" is the package without its first word)
                if (type == "runtimepack" && id.StartsWith("runtimepack.")) id = id["runtimepack.".Length..];
                found.Add((id, library.Name[(slash + 1)..]));
            }
        }
        return found.ToList();
    }

    static (string Terms, string Copyright, string Home) Says(string package, string id)
    {
        string file = Path.Combine(package, id.ToLowerInvariant() + ".nuspec");
        if (!File.Exists(file)) return default;
        var data = XDocument.Load(file).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
        string Of(string name) => data?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } v ? v : null;
        bool words = data?.Elements().FirstOrDefault(e => e.Name.LocalName == "license")?.Attribute("type")?.Value == "expression";
        string url = Of("licenseUrl");
        // (what NuGet writes when the licence is a file)
        if (url?.Contains("deprecateLicenseUrl") == true) url = null;
        return (words ? "licence: " + Of("license") : url != null ? "licence: " + url : null, Of("copyright"), Of("projectUrl"));
    }
}
