using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexEngine.Tools;

/// <summary>What an artist's copy of a game has that the team's does not.</summary>
/// <param name="Changed">Files not yet kept in a commit, from the game's folder.</param>
/// <param name="Unsent">Commits that were not sent.</param>
/// <param name="Taken">Changed files somebody else has locked, with who.</param>
/// <param name="Note">Something to know about the locks, or null.</param>
public sealed record ArtistStatus(string[] Changed, int Unsent, (string File, string Owner)[] Taken, string Note);

/// <summary>
/// A game on an artist's PC: a clone of its repository without the engine, with the newest bundle laid into it. The artist works on a branch
/// <c>art/&lt;name&gt;</c>, and only content and source art are ever sent. Nothing of the artist's is thrown away: work is committed before anything
/// is merged into it, and a merge that does not work out is undone.
/// </summary>
/// <param name="shared">The folder with the bundles.</param>
/// <param name="home">The folder the games are in on this PC.</param>
public sealed class ArtistGame(BundleInfo bundle, string shared, string home, Action<string> log)
{
    // GitHub refuses a larger file that is not in LFS.
    const long LargestFile = 95L << 20;

    public BundleInfo Bundle => bundle;
    public string Root { get; } = Path.Combine(home, bundle.Name);
    string Marker => Path.Combine(Root, ".codex", "bundle.installed.json");

    sealed class Installed { public string File { get; set; } public string Commit { get; set; } public List<string> Files { get; set; } = []; }

    Installed Now => File.Exists(Marker) ? JsonSerializer.Deserialize<Installed>(File.ReadAllText(Marker)) : null;
    public bool IsThere => Directory.Exists(Path.Combine(Root, ".git"));
    /// <summary>The bundle in the shared folder is the one that is here.</summary>
    public bool IsNewest => IsThere && Now?.File == bundle.File;

    /// <summary>The artist's branch, by the name git knows them by or the one they sign in to Windows with.</summary>
    string Branch
    {
        get
        {
            string name = Shell.TryGit(IsThere ? Root : home, "config", "user.name").Output.Trim();
            string plain = Regex.Replace((name.Length > 0 ? name : Environment.UserName).ToLowerInvariant(), @"[^\p{L}\p{Nd}]+", "-").Trim('-');
            return "art/" + (plain.Length > 0 ? plain : "artist");
        }
    }

    string[] Folders => GameFolder.Load(Root).ArtFolders;

    /// <summary>Gets the team's newest work and the newest bundle. The first time it makes the copy.</summary>
    public void Latest()
    {
        if (!Shell.TryGit(Environment.CurrentDirectory, "--version").Good) throw new InvalidDataException("git is not installed: get it from https://git-scm.com/download/win");
        Directory.CreateDirectory(home);
        if (!IsThere) Clone();
        else Free();
        log("Getting the newest from the repository");
        Shell.Git(Root, "fetch", "--quiet", "--prune", "origin");
        Keep("Work in progress");
        string branch = Branch, target = Fitting();
        if (!Shell.TryGit(Root, "rev-parse", "--verify", "--quiet", "HEAD").Good || Shell.Git(Root, "rev-parse", "--abbrev-ref", "HEAD") != branch)
        {
            bool here = Shell.TryGit(Root, "rev-parse", "--verify", "--quiet", "refs/heads/" + branch).Good, there = Shell.TryGit(Root, "rev-parse", "--verify", "--quiet", "refs/remotes/origin/" + branch).Good;
            Shell.Git(Root, here ? ["checkout", "--quiet", branch] : ["checkout", "--quiet", "--no-track", "-b", branch, there ? "origin/" + branch : target]);
        }
        // (the same artist's work from another PC)
        if (Shell.TryGit(Root, "rev-parse", "--verify", "--quiet", "refs/remotes/origin/" + branch).Good) Merge("origin/" + branch);
        Merge(target);
        if (!IsNewest) Install();
        Unlock(target);
        log("All is up to date");
    }

    void Clone()
    {
        if (Directory.Exists(Root) && Directory.EnumerateFileSystemEntries(Root).Any()) throw new InvalidDataException($"{Root} is there and is no copy of the game: move it away first");
        log($"Copying {bundle.Name} to this PC. The first time takes a while");
        // (into a folder of its own until it is whole; the history's old files come only when something asks for them)
        string part = Root + ".part";
        if (Directory.Exists(part)) Delete(part);
        Shell.Git(home, "clone", "--quiet", "--no-checkout", "--filter=blob:none", "--branch", bundle.Branch, "--", bundle.Url, part);
        if (Shell.TryGit(part, "lfs", "install", "--local").Good) { }
        else if (Shell.TryGit(part, "show", "HEAD:.gitattributes").Output.Contains("filter=lfs")) throw new InvalidDataException("Git LFS is not installed: get it from https://git-lfs.com");
        if (Directory.Exists(Root)) Directory.Delete(Root);
        Directory.Move(part, Root);
    }

    static void Delete(string folder)
    {
        // (git writes its objects read-only, which Windows does not delete)
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, true);
    }

    /// <summary>The newest commit of the team's branch that the bundle's programs fit: up to the first one after it that changed more than art.</summary>
    string Fitting()
    {
        string newest = "origin/" + bundle.Branch;
        // (what is art, as the bundle's own commit has it)
        var art = FoldersOf(bundle.Commit);
        string first = Shell.Git(Root, ["rev-list", "--first-parent", "--reverse", $"{bundle.Commit}..{newest}", "--", ".", .. art.Select(f => ":(exclude)" + f)]).Split('\n')[0].Trim();
        if (first.Length == 0) return Shell.Git(Root, "rev-parse", newest);
        log("The team has newer code than this bundle: the art up to then is taken. Ask for a new bundle to get the rest");
        return Shell.Git(Root, "rev-parse", first + "^1");
    }

    string[] FoldersOf(string commit)
    {
        string scratch = Directory.CreateTempSubdirectory("codex-project").FullName;
        try
        {
            File.WriteAllText(Path.Combine(scratch, GameFolder.FileName), Shell.Git(Root, "show", $"{commit}:{GameFolder.FileName}"));
            return GameFolder.Load(scratch).ArtFolders;
        }
        finally { Directory.Delete(scratch, true); }
    }

    /// <summary>Commits what the artist changed, so that no step after it can lose it. Changes elsewhere than in the art are left alone.</summary>
    bool Keep(string message)
    {
        if (!Shell.TryGit(Root, "rev-parse", "--verify", "--quiet", "HEAD").Good || !File.Exists(Path.Combine(Root, GameFolder.FileName))) return false;
        var folders = Folders.Where(f => Directory.Exists(Path.Combine(Root, f)) || Shell.Git(Root, "ls-files", "--", f).Length > 0).ToArray();
        if (folders.Length == 0) return false;
        Shell.Git(Root, ["add", "-A", "--", .. folders]);
        if (Shell.TryGit(Root, ["diff", "--cached", "--quiet", "--", .. folders]).Good) return false;
        Commit(["commit", "--quiet", "-m", message, "--", .. folders]);
        return true;
    }

    void Commit(string[] arguments)
    {
        // (a PC where git was never told who works at it)
        string[] who = Shell.TryGit(Root, "config", "user.email").Output.Trim().Length > 0 && Shell.TryGit(Root, "config", "user.name").Output.Trim().Length > 0 ? []
            : ["-c", "user.name=" + Environment.UserName, "-c", "user.email=" + Branch["art/".Length..] + "@artist.invalid"];
        Shell.Git(Root, [.. who, .. arguments]);
    }

    void Merge(string from)
    {
        if (Shell.TryGit(Root, "merge-base", "--is-ancestor", from, "HEAD").Good) return;
        try { Commit(["merge", "--quiet", "--no-edit", from]); }
        catch (InvalidDataException e)
        {
            var both = Shell.GitNames(Root, "diff", "-z", "--name-only", "--diff-filter=U");
            // (merged by the team as one new commit, the artist's own earlier work looks like somebody else's)
            if (both.Length > 0 && both.All(f => MadeHere(f, from)))
            {
                foreach (string file in both)
                    if (Shell.TryGit(Root, "rev-parse", "--verify", "--quiet", "HEAD:" + file).Good) { Shell.Git(Root, "checkout", "--ours", "--", file); Shell.Git(Root, "add", "--", file); }
                    else Shell.Git(Root, "rm", "--quiet", "--", file);
                Commit(["commit", "--quiet", "--no-edit"]);
                return;
            }
            Shell.TryGit(Root, "merge", "--abort");
            throw new InvalidDataException(both.Length == 0 ? e.Message : $"You and somebody else both changed {string.Join(", ", both)}. Your work is as it was. Ask a programmer to bring the two together", e);
        }
    }

    /// <summary>The file as it is there is one of the versions this branch went through, so the one here is newer.</summary>
    bool MadeHere(string file, string there)
    {
        if (Shell.TryGit(Root, "rev-parse", "--verify", "--quiet", $"{there}:{file}") is not { Good: true } blob) return false;
        return Shell.Git(Root, "log", "--format=%H", there + "..HEAD", "--", file).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Any(c => Shell.TryGit(Root, "rev-parse", "--verify", "--quiet", $"{c}:{file}").Output == blob.Output);
    }

    // ---------------------------------------------------------------- the bundle
    /// <summary>The programs of the last bundle are not running, or Windows would not let them be replaced half way through.</summary>
    void Free()
    {
        if (IsNewest || !OperatingSystem.IsWindows()) return;
        foreach (string file in Now?.Files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) ?? [])
        {
            string path = Path.Combine(Root, file);
            if (!File.Exists(path)) continue;
            try { using var _ = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidDataException($"{Path.GetFileName(file)} is running: close it first", e); }
        }
    }

    void Install()
    {
        string from = Path.Combine(shared, bundle.Name, bundle.File), zip = Path.Combine(Root, ".codex", "bundle.zip");
        if (!File.Exists(from)) throw new InvalidDataException($"{from} is not there: the shared folder may not be synchronised yet");
        log($"Getting the editor and the game ({bundle.Size >> 20} MB)");
        Directory.CreateDirectory(Path.GetDirectoryName(zip));
        File.Copy(from, zip, overwrite: true);
        try
        {
            if (GameBundle.Hash(zip) != bundle.Sha256) throw new InvalidDataException($"{bundle.File} did not come whole: the shared folder may not be synchronised yet");
            using var archive = ZipFile.OpenRead(zip);
            var files = archive.Entries.Select(e => e.FullName).ToList();
            foreach (string file in files) Inside(file);
            // Files the repository has are the artist's and the team's; a bundle never writes over one.
            if (Shell.GitNames(Root, "ls-files", "-z").ToHashSet(StringComparer.OrdinalIgnoreCase) is var tracked && files.FirstOrDefault(tracked.Contains) is { } both) throw new InvalidDataException($"the bundle holds {both}, which is in the repository too: it was made wrongly");
            string manifest = GameFolder.Load(Root).ImportManifest.Replace('\\', '/');
            var gone = (Now?.Files ?? []).Concat(files.Contains(manifest) ? Imported(manifest) : []).Except(files).Where(f => !tracked.Contains(f)).ToList();
            // (without it the next try begins anew)
            File.Delete(Marker);
            // What the last bundle had and this one has not, and what this PC imported itself: the new record does not know it, so the editor makes it again.
            foreach (string file in gone) File.Delete(Inside(file));
            foreach (var entry in archive.Entries)
            {
                string path = Inside(entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                entry.ExtractToFile(path, overwrite: true);
            }
            Shell.Write(Marker, JsonSerializer.Serialize(new Installed { File = bundle.File, Commit = bundle.Commit, Files = files }));
        }
        finally { File.Delete(zip); }
    }

    /// <summary>What the imports of this PC made, from the game's folder.</summary>
    IEnumerable<string> Imported(string manifest)
    {
        string path = Path.Combine(Root, manifest), content = GameFolder.Load(Root).Content.Replace('\\', '/').Trim('/');
        if (!File.Exists(path)) return [];
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.TryGetProperty("Assets"u8, out var assets)
            ? [.. assets.EnumerateObject().Where(a => a.Value.TryGetProperty("Outputs"u8, out _)).SelectMany(a => a.Value.GetProperty("Outputs"u8).EnumerateArray()).Select(o => content + "/" + o.GetString())] : [];
    }

    /// <summary>The full path of a file named in a bundle; one that leads out of the game's folder is refused.</summary>
    string Inside(string file)
    {
        string path = Path.GetFullPath(Path.Combine(Root, file));
        return path.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.GetRelativePath(Root, path).Replace('\\', '/').StartsWith(".git/", StringComparison.OrdinalIgnoreCase)
            ? path : throw new InvalidDataException($"the bundle names {file}, which is not in the game's folder");
    }

    // ---------------------------------------------------------------- sending
    /// <summary>What was changed. Changed files that are kept in LFS get locked for this artist, so that nobody else works on them meanwhile.</summary>
    public ArtistStatus Status()
    {
        if (!IsThere) return new([], 0, [], null);
        var folders = Folders;
        var changed = Shell.GitNames(Root, ["diff", "-z", "--name-only", "--no-renames", "HEAD", "--", .. folders]).Concat(Shell.GitNames(Root, ["ls-files", "-z", "-o", "--exclude-standard", "--", .. folders])).Distinct().Order(StringComparer.Ordinal).ToArray();
        string sent = Shell.TryGit(Root, "rev-parse", "--verify", "--quiet", "refs/remotes/origin/" + Branch).Good ? "origin/" + Branch : null;
        int unsent = int.Parse(Shell.Git(Root, ["rev-list", "--count", "--no-merges", "HEAD", "--not", "origin/" + bundle.Branch, .. sent != null ? new[] { sent } : []]));
        var (taken, note) = Lock(changed);
        return new(changed, unsent, taken, note);
    }

    /// <summary>Sends the artist's work: a commit on their branch, for the team to look at and merge.</summary>
    /// <returns>The page to ask for the merge on, or null.</returns>
    public string Submit(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new InvalidDataException("Say in a few words what you changed");
        var status = Status();
        if (status.Taken.Length > 0) throw new InvalidDataException("Not sent. Somebody else is working on " + string.Join(", ", status.Taken.Select(t => $"{t.File} ({t.Owner})")));
        var there = status.Changed.Where(f => File.Exists(Path.Combine(Root, f))).ToArray();
        var stored = Stored(there);
        foreach (string file in there) if (new FileInfo(Path.Combine(Root, file)).Length > LargestFile && !stored.Contains(file)) throw new InvalidDataException($"{file} is larger than the repository takes ({LargestFile >> 20} MB): ask a programmer to keep its kind in Git LFS");
        Keep(message.Trim());
        if (Status().Unsent == 0) { log("There is nothing to send"); return null; }
        string branch = Branch;
        log("Sending");
        var push = Shell.TryGit(Root, "push", "--quiet", "origin", $"HEAD:refs/heads/{branch}");
        if (!push.Good) throw new InvalidDataException(push.Said.Contains("rejected") || push.Said.Contains("fetch first") ? "Not sent: your work from another PC is newer. Get the latest, then send again" : "Not sent: " + push.Said);
        Shell.Git(Root, "fetch", "--quiet", "origin");
        log($"Sent as {branch}");
        return Regex.Match(GameBundle.Https(bundle.Url), @"^https://github\.com/([^/]+/[^/]+?)(?:\.git)?/?$") is { Success: true } m ? $"https://github.com/{m.Groups[1].Value}/compare/{bundle.Branch}...{branch}?expand=1" : null;
    }

    // ---------------------------------------------------------------- locks (Git LFS, on the server)
    sealed class LocksJson
    {
        public sealed class One { public string Path { get; set; } public OwnerJson Owner { get; set; } }
        public sealed class OwnerJson { public string Name { get; set; } }
        public One[] Ours { get; set; } = [];
        public One[] Theirs { get; set; } = [];
    }

    /// <summary>Those of the files that Git LFS keeps.</summary>
    HashSet<string> Stored(string[] files)
    {
        if (files.Length == 0) return [];
        var parts = Shell.GitWithInput(Root, string.Join('\0', files) + "\0", "check-attr", "-z", "--stdin", "filter").Parts;
        return [.. Enumerable.Range(0, parts.Length / 3).Where(i => parts[i * 3 + 2] == "lfs").Select(i => parts[i * 3])];
    }

    LocksJson Locks(out string wrong)
    {
        var said = Shell.TryGit(Root, "lfs", "locks", "--verify", "--json");
        wrong = said.Good ? null : said.Said;
        if (!said.Good) return null;
        try { return JsonSerializer.Deserialize<LocksJson>(said.Output, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); }
        catch (JsonException e) { wrong = e.Message; return null; }
    }

    ((string, string)[] Taken, string Note) Lock(string[] changed)
    {
        // (a new file is nobody else's; a lock is only for one the team has)
        var team = changed.Length == 0 ? [] : Shell.GitNames(Root, "ls-tree", "-r", "-z", "--name-only", "origin/" + bundle.Branch).ToHashSet();
        var stored = Stored([.. changed.Where(team.Contains)]);
        if (stored.Count == 0) return ([], null);
        if (Locks(out string wrong) is not { } locks) return ([], "Files could not be locked, so somebody else may change the same ones: " + wrong.Split('\n')[0]);
        var ours = (locks.Ours ?? []).Select(l => l.Path).ToHashSet();
        var taken = (locks.Theirs ?? []).Where(l => stored.Contains(l.Path)).Select(l => (l.Path, l.Owner?.Name ?? "somebody")).ToArray();
        string note = null;
        foreach (string file in stored.Except(ours).Except(taken.Select(t => t.Item1)))
            if (Shell.TryGit(Root, "lfs", "lock", file) is { Good: false } bad) note = $"{file} could not be locked: {bad.Said.Split('\n')[0]}";
        return (taken, note);
    }

    /// <summary>Lets go of files that are now as the team has them.</summary>
    void Unlock(string target)
    {
        if (!Shell.TryGit(Root, "grep", "-q", "filter=lfs", "HEAD", "--", "*.gitattributes").Good || Locks(out _) is not { Ours: { Length: > 0 } ours }) return;
        var open = Shell.GitNames(Root, "diff", "-z", "--name-only", target).ToHashSet();
        foreach (var one in ours) if (!open.Contains(one.Path)) Shell.TryGit(Root, "lfs", "unlock", one.Path);
    }

    // ---------------------------------------------------------------- starting
    public void OpenEditor() => Start(Path.Combine(Root, ".codex", "editor", "CodexEditor.exe"), ["--project", Root]);

    /// <summary>Starts the game as "Play" says, in its own first scene.</summary>
    public void PlayGame()
    {
        var parts = PlayWords(GameFolder.Load(Root).Play);
        Start(Path.GetFullPath(Path.Combine(Root, parts[0])), parts.Skip(1));
    }

    /// <summary>The program and the arguments of a "Play" line, without the options whose value only an open scene gives.</summary>
    public static List<string> PlayWords(string line)
    {
        var words = new List<string>();
        foreach (Match m in Regex.Matches(line, "\"([^\"]*)\"|(\\S+)"))
        {
            string word = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (!word.Contains("{scene}") && !word.Contains("{at}")) words.Add(word);
            else if (words.Count > 1 && words[^1].StartsWith("--") && !word.StartsWith("--")) words.RemoveAt(words.Count - 1);
        }
        return words;
    }

    void Start(string program, IEnumerable<string> arguments)
    {
        if (!File.Exists(program)) throw new InvalidDataException($"{Path.GetFileName(program)} is not there: get the latest first");
        try { using var _ = Process.Start(new ProcessStartInfo(program, arguments) { WorkingDirectory = Root, UseShellExecute = false }); }
        catch (System.ComponentModel.Win32Exception e) { throw new InvalidDataException($"{program}: {e.Message}", e); }
    }
}
