using System.Xml;

namespace CodexEngine.Tools;

/// <summary>The command line <c>codex</c>.</summary>
public static class CodexCommand
{
    public const string Help = """
        codex <command> [game ...] [options]
          A game is named by its folder, or by its name when it is on the list. Without one: the game this folder is in. --all: every game on the list.

          games                    the list: branch, engine, how far behind
          games add <folder ...>   puts games on the list (codex.workspace.json, above the engine's folder)
          games remove <folder>    takes one off; its files stay

          link                     builds the game with the shared engine checkout from now on, on this PC only
          unlink                   builds it with the engine it pins
          layout                   says where a game differs from the standard layout; 1 when it does anywhere
          check [--content]        builds games with the shared engine as it is now, and says what fails; --content: imports and bakes too
          update [--push]          moves the engine commit a game pins to the shared checkout's, builds, and commits when it built

          publish [--to <folder>] [--note <words>]   makes what artists get of a game, in a folder they see (Docs/Artists.md)
          hub --to <folder>                          puts the artists' program CodexHub into such a folder
          artist latest|status|submit <game> --to <folder> [--home <folder>] [--note <words>]   what CodexHub does, without its window

          --engine <folder>        another engine checkout than the list's
        """;

    /// <returns>0 when all went well, 1 when something did not, 2 when the call is wrong.</returns>
    public static int Run(string[] args, Action<string> say = null)
    {
        say ??= Console.WriteLine;
        try { return new Call(args, say).Run(); }
        catch (UsageException e) { say("codex: " + e.Message); say(Help); return 2; }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or XmlException) { say("codex: " + e.Message); return 1; }
    }

    sealed class UsageException(string message) : Exception(message);

    sealed class Call
    {
        readonly List<string> words = [];
        readonly Action<string> say;
        readonly string engine, to, home, note;
        readonly bool all, push, content, help;
        readonly Workspace workspace;

        public Call(string[] args, Action<string> say)
        {
            this.say = say;
            for (int i = 0; i < args.Length; i++)
            {
                string Value() => i + 1 < args.Length ? args[++i] : throw new UsageException($"{args[i]} takes a value");
                switch (args[i])
                {
                    case "--all": all = true; break;
                    case "--push": push = true; break;
                    case "--content": content = true; break;
                    case "--engine": engine = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Value())); break;
                    case "--to": to = Path.GetFullPath(Value()); break;
                    case "--home": home = Path.GetFullPath(Value()); break;
                    case "--note": note = Value(); break;
                    case "--help" or "-h": help = true; break;
                    case var word when word.StartsWith('-'): throw new UsageException($"{word} is not known");
                    default: words.Add(args[i]); break;
                }
            }
            workspace = Workspace.Find([Directory.GetCurrentDirectory(), .. Own is { } own ? new[] { own } : []]);
        }

        /// <summary>The checkout this program was built in, or null.</summary>
        static string Own
        {
            get
            {
                for (var at = new DirectoryInfo(AppContext.BaseDirectory); at != null; at = at.Parent) if (IsEngine(at.FullName)) return at.FullName;
                return null;
            }
        }

        static bool IsEngine(string folder) => File.Exists(Path.Combine(folder, "CodexEngine.sln"));

        /// <summary>The checkout games are linked to and checked with.</summary>
        string Shared()
        {
            string folder = engine ?? workspace?.Engine ?? Own ?? throw new UsageException("name the engine's checkout with --engine");
            return IsEngine(folder) ? folder : throw new InvalidDataException($"{folder} is no engine checkout");
        }

        public int Run()
        {
            if (help || words.Count == 0) { say(Help); return help ? 0 : 2; }
            string command = words[0];
            words.RemoveAt(0);
            switch (command)
            {
                case "games": return Games();
                case "link":
                {
                    string shared = Shared();
                    return Each(game =>
                    {
                        var blocks = GameLayout.Check(game).Where(f => f.Blocks).ToArray();
                        foreach (var finding in blocks) say("  " + finding);
                        if (blocks.Length > 0) { say("  not linked: it would still take its own engine (Docs/GameLayout.md)"); return false; }
                        game.Link(shared);
                        say($"  builds with {shared}");
                        return true;
                    });
                }
                case "unlink": return Each(game => { game.Unlink(); say($"  builds with the engine it pins{(game.Pin is { } pin ? ", " + Shell.Short(pin) : "")}"); return true; });
                case "layout": return Each(game => { var found = GameLayout.Check(game); foreach (var finding in found) say("  " + finding); if (found.Count == 0) say("  is as it should be"); return found.Count == 0; });
                case "check": { string shared = Shared(); return Each(game => new GameBuild(say).Check(game, shared, content)); }
                case "update":
                {
                    string shared = Shared(), commit = GameBuild.Published(shared);
                    return Each(game => new GameBuild(say).Update(game, shared, commit, push));
                }
                case "publish": { string folder = Bundles(); return Each(game => { GameBundle.Publish(game, folder, note, line => say("  " + line)); return true; }); }
                case "hub": return Hub(Bundles());
                case "artist": return Artist();
                default: throw new UsageException($"{command} is not known");
            }
        }

        string Bundles() => to ?? workspace?.Bundles ?? throw new UsageException($"name the folder artists see with --to, or as \"Bundles\" in {Workspace.FileName}");

        /// <summary>Does it for each game that was named. One that fails does not keep the others from it.</summary>
        int Each(Func<GameFolder, bool> what)
        {
            List<string> folders = [];
            if (all) folders.AddRange((workspace ?? throw new UsageException("there is no list yet: codex games add <folder>")).Games);
            foreach (string word in words) folders.Add(Named(word));
            if (!all && words.Count == 0) folders.Add(GameFolder.Above(Directory.GetCurrentDirectory()) ?? throw new UsageException("this folder is in no game: name one, or --all"));
            var failed = new List<string>();
            foreach (string folder in folders.Distinct())
            {
                say(Path.GetFileName(folder));
                bool good = false;
                try { good = what(GameFolder.Load(folder)); }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or XmlException) { foreach (string line in e.Message.Split('\n')) say("  " + line.TrimEnd()); }
                if (!good) failed.Add(Path.GetFileName(folder));
            }
            if (folders.Count > 1) say(failed.Count == 0 ? $"All {folders.Count} are fine" : $"{failed.Count} of {folders.Count} are not: {string.Join(", ", failed)}");
            return failed.Count == 0 ? 0 : 1;
        }

        string Named(string word) => workspace?.Named(word) ?? (Directory.Exists(word) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(word)) : throw new UsageException($"{word} is no folder and no game on the list"));

        int Games()
        {
            if (words.Count > 0)
            {
                string what = words[0];
                words.RemoveAt(0);
                if (what is not ("add" or "remove") || words.Count == 0) throw new UsageException("games [add|remove <folder ...>]");
                var list = workspace;
                if (list == null)
                {
                    string shared = Shared();
                    // (a game's submodule is one game's: the list needs a checkout all of them can share)
                    if (Shell.TryGit(shared, "rev-parse", "--show-superproject-working-tree").Output.Trim() is { Length: > 0 } super) throw new InvalidDataException($"{shared} is the submodule of {super}: clone the engine into a folder of its own, beside the games");
                    list = Workspace.Beside(shared);
                }
                foreach (string word in words)
                    if (what == "add") { list.Add(word); say($"{Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(word)))} is on the list"); }
                    else say(list.Remove(list.Named(word) ?? word) ? $"{word} is off the list" : $"{word} was not on it");
                return 0;
            }
            if (workspace == null) { say("No list yet: codex games add <folder>"); return 0; }
            say($"Engine  {workspace.Engine}  {Shell.Short(Shell.TryGit(workspace.Engine, "rev-parse", "HEAD").Output.Trim())}");
            foreach (string folder in workspace.Games)
            {
                string name = Path.GetFileName(folder);
                if (!File.Exists(Path.Combine(folder, GameFolder.FileName))) { say($"{name}  is not in {folder}"); continue; }
                var game = GameFolder.Load(folder);
                string pin = game.Pin, branch = Shell.TryGit(folder, "rev-parse", "--abbrev-ref", "HEAD").Output.Trim();
                string behind = pin != null && Shell.TryGit(workspace.Engine, "rev-list", "--count", $"{pin}..HEAD") is { Good: true } count ? count.Output.Trim() is "0" ? ", newest" : $", {count.Output.Trim()} behind" : "";
                string changed = Shell.TryGit(folder, "status", "--porcelain").Output.Length > 0 ? ", has changes" : "";
                say($"{name}  {branch}, pins {(pin == null ? "no engine" : Shell.Short(pin))}{behind}{(game.Linked is { } linked ? $", linked to {linked}" : "")}{changed}");
            }
            return 0;
        }

        int Hub(string folder)
        {
            string shared = Shared(), place = Path.Combine(folder, "CodexHub"), project = Path.Combine(shared, "Tools", "Hub", "CodexEngine.Hub.csproj");
            if (!Directory.Exists(folder)) throw new InvalidDataException($"no folder {folder}");
            var made = Shell.Run(Shell.DotNet, ["publish", project, "-c", "Release", "-o", place, "-p:NuGetAudit=false", "--nologo", "-v", "q", "-clp:ErrorsOnly;NoSummary"], shared);
            say(made.Good ? $"{Path.Combine(place, "CodexHub.exe")}: artists start this" : made.Output.Trim());
            return made.Good ? 0 : 1;
        }

        int Artist()
        {
            if (words.Count != 2) throw new UsageException("artist latest|status|submit <game>");
            string folder = Bundles();
            var bundle = BundleInfo.All(folder).FirstOrDefault(b => b.Name.Equals(words[1], StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException($"{folder} has no game {words[1]}");
            var game = new ArtistGame(bundle, folder, home ?? DefaultHome, say);
            switch (words[0])
            {
                case "latest": game.Latest(); return 0;
                case "submit": if (game.Submit(note) is { } page) say(page); return 0;
                case "status":
                    var status = game.Status();
                    say(!game.IsThere ? "not on this PC yet" : game.IsNewest ? "has the newest bundle" : "a newer bundle is there");
                    foreach (string file in status.Changed) say($"  changed {file}{(status.Taken.FirstOrDefault(t => t.File == file) is { Owner: { } owner } ? $", locked by {owner}" : "")}");
                    if (status.Unsent > 0) say($"  {status.Unsent} commits not sent");
                    if (status.Note != null) say("  " + status.Note);
                    return 0;
                default: throw new UsageException($"artist {words[0]} is not known");
            }
        }
    }

    /// <summary>Where an artist's games are unless said otherwise.</summary>
    public static string DefaultHome => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "CodexGames");
}
