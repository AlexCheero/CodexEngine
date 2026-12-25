using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexEngine.Tools;

/// <summary>What is said of a bundle, in <c>bundle.json</c> beside it: enough for an artist's PC to get the game with nothing else known.</summary>
public sealed class BundleInfo
{
    public const string FileName = "bundle.json";

    public string Name { get; set; }
    /// <summary>The game's repository and the branch artists work from.</summary>
    public string Url { get; set; }
    public string Branch { get; set; }
    /// <summary>The commit the programs are built from.</summary>
    public string Commit { get; set; }
    public string Engine { get; set; }
    public DateTime Made { get; set; }
    /// <summary>What the one who made it wants to say.</summary>
    public string Note { get; set; }
    /// <summary>The zip beside this file.</summary>
    public string File { get; set; }
    public long Size { get; set; }
    public string Sha256 { get; set; }

    /// <summary>The bundle of a game in the shared folder, or null.</summary>
    public static BundleInfo Load(string folder)
    {
        string path = Path.Combine(folder, FileName);
        if (!System.IO.File.Exists(path)) return null;
        try
        {
            var info = JsonSerializer.Deserialize<BundleInfo>(System.IO.File.ReadAllText(path));
            // (the names become folders and files on the PC that reads them)
            return info?.Name != null && Plain(info.Name) && info.File != null && Plain(info.File) && info.Url != null && info.Branch != null && info.Commit != null && info.Sha256 != null ? info : throw new InvalidDataException($"{path} is not whole");
        }
        catch (JsonException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    /// <summary>It can be a folder's or a file's name.</summary>
    public static bool Plain(string name) => Regex.IsMatch(name, @"^[\w][\w .\-]*$") && !name.EndsWith('.') && !name.EndsWith(' ');

    /// <summary>The games in a shared folder, by name.</summary>
    public static List<BundleInfo> All(string shared) => [.. Directory.EnumerateDirectories(shared).Select(Load).Where(b => b != null).OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)];
}

/// <summary>
/// Makes what an artist needs of a game besides its repository: the editor, the game itself and the content made by the build. All of it is
/// files git ignores, zipped by their places in the game's folder, so on the artist's PC the game's folder is as after a build and nothing is
/// compiled there (Docs/Artists.md).
/// </summary>
public static class GameBundle
{
    const int Kept = 3;

    /// <param name="shared">The folder artists see: a network drive, or one that is synchronised.</param>
    public static BundleInfo Publish(GameFolder game, string shared, string note, Action<string> log)
    {
        if (!Directory.Exists(shared)) throw new InvalidDataException($"no folder {shared}");
        if (game.Play == null || game.Rebuild == null) throw new InvalidDataException($"{GameFolder.FileName} needs \"Play\" and \"Rebuild\": what they start and build goes to artists");
        if (!BundleInfo.Plain(game.Name)) throw new InvalidDataException($"\"{game.Name}\" cannot be a folder's name: change \"Name\" in {GameFolder.FileName}");
        string branch = Shell.TryGit(game.Root, "symbolic-ref", "--short", "-q", "HEAD") is { Good: true } on ? on.Output.Trim() : throw new InvalidDataException("the game is on no branch: check out the one artists work from");
        Clean("has changes that are not committed: artists get what is in the repository");
        string commit = Shell.Git(game.Root, "rev-parse", "HEAD"), url = Https(Shell.Git(game.Root, "remote", "get-url", "origin"));
        Shell.Git(game.Root, "fetch", "--quiet", "origin");
        if (!Shell.TryGit(game.Root, "merge-base", "--is-ancestor", commit, "origin/" + branch).Good) throw new InvalidDataException($"{Shell.Short(commit)} is not pushed to {branch}: push it first");
        // The pinned engine, whatever this PC is linked to: what artists get can be made again.
        string engine = game.OwnEngine;
        if (game.Pin is not { } pin || !Path.Exists(Path.Combine(engine, ".git")) || Shell.Git(engine, "rev-parse", "HEAD") != pin) throw new InvalidDataException($"{GameFolder.EngineName} is not at the commit the game pins: git submodule update --init");

        Build(game.Build, "game");
        if (game.BuildEditor != null) Build(game.BuildEditor, "extensions");
        log("the game");
        var made = Shell.Line(game.Rebuild, game.Root, null, new Dictionary<string, string> { ["CodexEngineRoot"] = engine.Replace('\\', '/') + "/" });
        if (!made.Good) throw new InvalidDataException($"\"Rebuild\" failed:\n{Tail(made)}");
        string program = ProgramOf(game);
        log("the editor");
        string editor = Path.Combine(game.Root, ".codex", "editor");
        if (Directory.Exists(editor)) Directory.Delete(editor, true);
        made = Shell.Run(Shell.DotNet, ["publish", Path.Combine(engine, "Editor", "CodexEngine.Editor.csproj"), "-c", "Release", "-o", editor, "-p:NuGetAudit=false", "--nologo", "-v", "q", "-clp:ErrorsOnly;NoSummary"], game.Root);
        if (!made.Good) throw new InvalidDataException($"the editor did not publish:\n{Tail(made)}");
        Clean("builds into files git does not ignore, and artists would send them back: add them to .gitignore");

        string to = Path.Combine(shared, game.Name), name = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Shell.Short(commit)}.zip", zip = Path.Combine(to, name);
        Directory.CreateDirectory(to);
        log("the zip");
        var files = Files(game, program);
        try
        {
            using (var archive = ZipFile.Open(zip + ".new", ZipArchiveMode.Create))
                foreach (string file in files) archive.CreateEntryFromFile(Path.Combine(game.Root, file), file, CompressionLevel.Fastest);
            File.Move(zip + ".new", zip);
        }
        finally { File.Delete(zip + ".new"); }
        var info = new BundleInfo { Name = game.Name, Url = url, Branch = branch, Commit = commit, Engine = pin, Made = DateTime.UtcNow, Note = note, File = name, Size = new FileInfo(zip).Length, Sha256 = Hash(zip) };
        // (last: until then artists go on with the one before)
        Shell.Write(Path.Combine(to, BundleInfo.FileName), JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        foreach (string old in Directory.GetFiles(to, "*.zip").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^\d{8}-\d{6}-[0-9a-f]{7}\.zip$")).Order(StringComparer.Ordinal).SkipLast(Kept)) File.Delete(old);
        log($"{zip}: {files.Count} files, {info.Size >> 20} MB");
        return info;

        void Clean(string but) { if (Shell.Git(game.Root, "status", "--porcelain", "--ignore-submodules=none") is { Length: > 0 } dirty) throw new InvalidDataException($"{game.Name} {but}\n{string.Join('\n', dirty.Split('\n').Take(10))}"); }

        void Build(string project, string folder)
        {
            log(project);
            var result = Shell.Run(Shell.DotNet, ["build", Path.Combine(game.Root, project), "-c", "Release", "-p:NuGetAudit=false", "-p:CodexDevLink=true", GameBuild.Root(engine), "-p:OutDir=" + Path.Combine(game.Root, ".codex", folder).Replace('\\', '/') + "/",
                "--nologo", "-v", "q", "-clp:ErrorsOnly;NoSummary"], game.Root);
            if (!result.Good) throw new InvalidDataException($"{project} did not build:\n{Tail(result)}");
        }
    }

    static string Tail(ShellResult result) => string.Join('\n', (result.Output + result.Errors).Split('\n').Where(l => l.Trim().Length > 0).Distinct().TakeLast(20));

    /// <summary>The program "Play" starts, from the game's folder.</summary>
    static string ProgramOf(GameFolder game)
    {
        string line = game.Play.Trim();
        int end = line.StartsWith('"') ? line.IndexOf('"', 1) : line.IndexOf(' ');
        string program = (end < 0 ? line.Trim('"') : line[..end].Trim('"')).Replace('\\', '/');
        return File.Exists(Path.Combine(game.Root, program)) && program.Contains('/') ? program : throw new InvalidDataException($"\"Play\" starts {program}, which \"Rebuild\" did not make in the game's folder");
    }

    static List<string> Files(GameFolder game, string program)
    {
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string folder in new[] { ".codex/game", ".codex/extensions", ".codex/editor", Path.GetDirectoryName(program).Replace('\\', '/') })
            if (Directory.Exists(Path.Combine(game.Root, folder)))
                foreach (string file in Directory.EnumerateFiles(Path.Combine(game.Root, folder), "*", SearchOption.AllDirectories)) files.Add(Path.GetRelativePath(game.Root, file).Replace('\\', '/'));
        // What the build made of the art and the scenes, and the record of it, so that an artist's editor imports only what changed.
        files.UnionWith(Shell.GitNames(game.Root, "ls-files", "-z", "-o", "-i", "--exclude-standard", "--", game.Content));
        string manifest = game.ImportManifest.Replace('\\', '/');
        if (File.Exists(Path.Combine(game.Root, manifest)) && Shell.TryGit(game.Root, "check-ignore", "-q", manifest).Good) files.Add(manifest);
        return [.. files];
    }

    public static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(stream)); }

    /// <summary>An address of GitHub and the like as artists use it: they sign in in the browser and have no SSH key.</summary>
    public static string Https(string url) => Regex.Match(url, @"^(?:ssh://)?git@([\w.\-]+)[:/](.+)$") is { Success: true } m ? $"https://{m.Groups[1].Value}/{m.Groups[2].Value}" : url;
}
