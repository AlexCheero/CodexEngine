namespace CodexEngine.Tools;

/// <summary>Builds games with an engine checkout, to see that both fit, and moves the commit a game pins.</summary>
/// <param name="log">What is done, a line at a time.</param>
/// <param name="dotnet">Another dotnet than the one found.</param>
public sealed class GameBuild(Action<string> log, string dotnet = null)
{
    /// <summary>Compiles the game's program, and its extensions of the editor, with that engine. The builds in the game's bin folders stay as they are.</summary>
    /// <param name="content">Also imports its art and bakes its scenes.</param>
    /// <returns>Null when it built, else what was wrong.</returns>
    public string Compile(GameFolder game, string engine, bool content = false)
    {
        foreach (var (project, folder) in new[] { (game.Program, "check"), (game.BuildEditor, "check-extensions") })
        {
            if (project == null) continue;
            string to = Path.Combine(game.Root, ".codex", folder).Replace('\\', '/') + "/";
            var result = Shell.Run(dotnet ?? Shell.DotNet, ["build", Path.Combine(game.Root, project), "-c", "Release", "-p:NuGetAudit=false", Root(engine), $"-p:CodexGameContent={(content ? "true" : "false")}", "-p:OutDir=" + to,
                "--nologo", "-v", "q", "-clp:ErrorsOnly;NoSummary"], game.Root);
            if (result.Good) continue;
            var lines = result.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Distinct().ToArray();
            return string.Join('\n', (lines.Where(l => l.Contains("error")) is var errors && errors.Any() ? errors : lines).Take(20).DefaultIfEmpty(result.Said));
        }
        return null;
    }

    public static string Root(string engine) => $"-p:CodexEngineRoot={engine.Replace('\\', '/').TrimEnd('/')}/";

    /// <summary>Builds the game with the shared checkout as it is now. False: it did not, or its layout does not allow it.</summary>
    public bool Check(GameFolder game, string engine, bool content)
    {
        var findings = GameLayout.Check(game);
        foreach (var finding in findings) log($"  {(finding.Blocks ? "layout, in the way" : "layout")}: {finding}");
        if (findings.Any(f => f.Blocks)) { log("  not built: it would take its own engine"); return false; }
        if (Compile(game, engine, content) is { } wrong) { foreach (string line in wrong.Split('\n')) log("  " + line); return false; }
        log("  builds");
        return true;
    }

    /// <summary>The commit of a checkout that games can be moved to: what is there, committed and pushed.</summary>
    public static string Published(string engine)
    {
        if (Shell.Git(engine, "status", "--porcelain").Length > 0) throw new InvalidDataException($"{engine} has changes that are not committed: a game can only pin a commit");
        string commit = Shell.Git(engine, "rev-parse", "HEAD");
        Shell.Git(engine, "fetch", "--quiet", "origin");
        if (Shell.Git(engine, "branch", "-r", "--contains", commit).Length == 0) throw new InvalidDataException($"the engine's commit {Shell.Short(commit)} is not pushed: nobody else could get a game that pins it");
        return commit;
    }

    /// <summary>
    /// Moves the game's pin to a commit of the shared checkout, builds the game with it, and commits the move when that went well. Else the
    /// game stays as it was.
    /// </summary>
    /// <param name="push">Also pushes the game's branch.</param>
    /// <returns>False when the game did not take it.</returns>
    public bool Update(GameFolder game, string engine, string commit, bool push)
    {
        string own = game.OwnEngine, pin = game.Pin;
        if (pin == null) { log($"  pins no engine: {GameFolder.EngineName} is no submodule of it"); return false; }
        if (Path.GetFullPath(engine).Equals(Path.GetFullPath(own), StringComparison.OrdinalIgnoreCase)) { log("  the checkout to take the commit from is the game's own"); return false; }
        if (pin == commit) { log($"  has it already ({Shell.Short(commit)})"); return true; }
        if (!Shell.TryGit(game.Root, "symbolic-ref", "-q", "HEAD").Good) { log("  is on no branch: check one out first"); return false; }
        if (!Path.Exists(Path.Combine(own, ".git"))) Shell.Git(game.Root, "submodule", "update", "--init", GameFolder.EngineName);
        // (work in the submodule is somebody's: it is not carried away)
        if (Shell.Git(own, "rev-parse", "HEAD") != pin || Shell.Git(game.Root, "diff", "--cached", "--name-only", "--", GameFolder.EngineName).Length > 0) { log($"  its {GameFolder.EngineName} folder is not at the commit the game pins: commit or undo that first"); return false; }
        if (Shell.Git(own, "status", "--porcelain").Length > 0) { log($"  its {GameFolder.EngineName} folder has changes of its own: bring them to the engine's repository first"); return false; }

        Shell.Git(own, "fetch", "--quiet", engine, commit);
        if (!Shell.TryGit(own, "merge-base", "--is-ancestor", pin, commit).Good) log($"  note: {Shell.Short(commit)} does not contain {Shell.Short(pin)}, which it had");
        bool kept = false;
        try
        {
            Shell.Git(own, "checkout", "--quiet", "--detach", commit);
            if (Compile(game, own) is { } wrong)
            {
                foreach (string line in wrong.Split('\n')) log("  " + line);
                log($"  does not build with {Shell.Short(commit)}: it keeps {Shell.Short(pin)}");
                return false;
            }
            string what = Shell.TryGit(own, "log", "--format=- %s", "-n", "20", $"{pin}..{commit}").Output.TrimEnd();
            Shell.Git(game.Root, "commit", "--quiet", "-m", $"Engine {Shell.Short(pin)} to {Shell.Short(commit)}", "-m", what.Length > 0 ? what : "An earlier or another line of the engine.", "--", GameFolder.EngineName);
            kept = true;
        }
        finally { if (!kept) Shell.Git(own, "checkout", "--quiet", "--detach", pin); }
        log($"  {Shell.Short(pin)} to {Shell.Short(commit)}: builds, committed");
        if (!push) return true;
        var pushed = Shell.TryGit(game.Root, "push", "--quiet");
        log(pushed.Good ? "  pushed" : "  not pushed: " + pushed.Said);
        return pushed.Good;
    }
}
