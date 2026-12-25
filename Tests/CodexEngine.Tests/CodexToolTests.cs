using System.IO.Compression;
using System.Text.Json;
using CodexEngine.Tools;

namespace CodexEngine.Tests;

/// <summary>The tool codex (Docs/GameLayout.md, Docs/Artists.md): the standard layout, links, the pin, and an artist's copy. With real repositories in a temporary folder; nothing is compiled.</summary>
static class CodexToolTests
{
    sealed class Yard : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("codex tool #").FullName;
        public readonly List<string> Log = [];
        public void Say(string line) { lock (Log) Log.Add(line); }
        public string At(string path) => Path.Combine(Root, path);
        public void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(At(path))); File.WriteAllText(At(path), text); }
        public string Text(string path) => File.Exists(At(path)) ? File.ReadAllText(At(path)) : null;
        public string Git(string folder, params string[] arguments) => Shell.Git(At(folder), ["-c", "protocol.file.allow=always", .. arguments]);

        public void Repository(string folder)
        {
            Directory.CreateDirectory(At(folder));
            Git(folder, "init", "--quiet", "-b", "main");
            Git(folder, "config", "user.name", "Dev"); Git(folder, "config", "user.email", "dev@example.invalid"); Git(folder, "config", "core.autocrlf", "false");
        }
        public string Commit(string folder, string message) { Git(folder, "add", "-A"); Git(folder, "commit", "--quiet", "-m", message); return Git(folder, "rev-parse", "HEAD"); }

        /// <summary>A repository others can take from, and the folder's work sent to it.</summary>
        public void Origin(string folder)
        {
            Git("", "init", "--quiet", "--bare", "-b", "main", folder + ".git");
            Git(folder, "remote", "add", "origin", At(folder + ".git")); Git(folder, "push", "--quiet", "-u", "origin", "main");
        }

        /// <summary>A game out of the template.</summary>
        public GameFolder Game(string name)
        {
            string from = Path.Combine(EngineRoot(), "Templates", "CodexGame");
            foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                string path = Path.GetRelativePath(from, file);
                if (path.StartsWith(".template.config") || path.Split('/', '\\').Any(p => p is "bin" or "obj")) continue;
                Write(Path.Combine(name, path.Replace("CodexGame", name)), File.ReadAllText(file).Replace("CodexGame", name).Replace("@ENGINE@", "Engine/"));
            }
            Repository(name);
            return GameFolder.Load(At(name));
        }

        public string Fails(Action action)
        {
            try { action(); return null; }
            catch (InvalidDataException e) { return e.Message; }
        }

        public void Dispose()
        {
            foreach (string file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) if (new FileInfo(file) is { LinkTarget: null, IsReadOnly: true } locked) locked.IsReadOnly = false;
            Directory.Delete(Root, true);
        }
    }

    static string EngineRoot()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "CodexEngine.sln"))) root = Path.GetDirectoryName(root);
        return root;
    }

    // ---------------------------------------------------------------- the layout
    [Test]
    public static void TheTemplateHasTheStandardLayout()
    {
        using var yard = new Yard();
        var found = GameLayout.Check(yard.Game("Kite"));
        Check.That(found.Count == 0, "the template differs from the layout: " + string.Join("; ", found));
    }

    [Test]
    public static void WhatDiffersFromTheLayoutIsNamed()
    {
        using var yard = new Yard();
        yard.Game("Kite");
        void Changes(string file, string from, string to, string named, bool blocks)
        {
            string before = yard.Text(file);
            Check.That(before.Contains(from), $"{file} has {from}");
            yard.Write(file, before.Replace(from, to));
            var found = GameLayout.Check(GameFolder.Load(yard.At("Kite")));
            Check.That(found.Any(f => f.What.Contains(named) && f.Blocks == blocks), $"{named} is not among: {string.Join("; ", found)}");
            yard.Write(file, before);
        }
        const string project = "Kite/codex.project.json";
        Changes("Kite/Client/Kite.csproj", "$(CodexEngineRoot)Devices", "../Engine/Devices", "Client/Kite.csproj names the folder Engine", true);
        Changes("Kite/Client/Kite.csproj", "</Project>", "<Import Project=\"$(MSBuildThisFileDirectory)..\\Engine\\Tools\\x.targets\" /></Project>", "names the folder Engine", true);
        Changes("Kite/Directory.Build.props", "codex.local.props", "other.props", "does not say where the engine is", true);
        Changes("Kite/Edit.ps1", "(Join-Path $engine 'Tools/", "(Join-Path $PSScriptRoot 'Engine/Tools/", "Edit.ps1 names the folder Engine", false);
        Changes("Kite/Game/Kite.Game.csproj", "Runtime/CodexEngine.Runtime.csproj", "Rendering/CodexEngine.Rendering.csproj", "the simulation references CodexEngine.Rendering.csproj", false);
        Changes(project, "\"Sources\": [\"Art\"],", "", "no \"Sources\"", false);
        Changes(project, "\"Sources\"", "\"Bake\": \"own {scene}\", \"Sources\"", "a \"Bake\" of its own", false);
        Changes(project, "\"Rebuild\"", "\"Watch2\"", "no \"Rebuild\"", false);
        Changes(project, "\"Project\": \"Client/Kite.csproj\",", "", "no \"Export\" with a \"Project\"", false);
        Changes("Kite/.gitignore", "codex.local.props", "", "lets codex.local.props through", false);
        yard.Write("Kite/Client/Shaders/Sky.slang", "// see Engine/Rendering\n#include \"LitSurface.inc.slang\"\n");
        Changes("Kite/Client/Shaders/Sky.slang", "\"Lit", "\"../../Engine/Rendering/Shaders/Lit", "Sky.slang includes shaders out of the folder Engine", true);
        // A comment may say the name, and so may a folder that only ends in it.
        yard.Write("Kite/Client/Kite.csproj", yard.Text("Kite/Client/Kite.csproj").Replace("</Project>", "<!-- see Engine/Docs --><ItemGroup><None Include=\"Parts/MyEngine/x\" /></ItemGroup></Project>"));
        Check.That(GameLayout.Check(GameFolder.Load(yard.At("Kite"))).Count == 0, "a comment and another folder are left alone");
    }

    // ---------------------------------------------------------------- the list and the link
    [Test]
    public static void ALinkedGameNamesTheSharedEngine()
    {
        using var yard = new Yard();
        var game = yard.Game("Kite");
        yard.Write("Shared 100%/CodexEngine.sln", "");
        foreach (string p in new[] { "Runtime/CodexEngine.Runtime", "Rendering/CodexEngine.Rendering", "Devices/CodexEngine.Devices" }) yard.Write($"Shared 100%/{p}.csproj", "<Project><ItemGroup><ProjectReference Include=\"../CodexECS/CodexECS.csproj\" /></ItemGroup></Project>");
        yard.Write("Shared 100%/CodexECS/CodexECS.csproj", "<Project />");
        Check.That(game.Linked == null, "a new game is not linked");
        game.Link(yard.At("Shared 100%"));
        Check.That(game.Linked == yard.At("Shared 100%"), $"it is linked to {game.Linked}");
        Check.That(yard.Text("Kite/codex.local.props").Contains("Shared 100%25/"), "what means something to MSBuild is escaped");
        string solution = yard.Text("Kite/Kite.local.slnx");
        foreach (string p in new[] { "Game/Kite.Game.csproj", "Client/Kite.csproj", "../Shared 100%/Runtime/CodexEngine.Runtime.csproj", "../Shared 100%/CodexECS/CodexECS.csproj" }) Check.That(solution.Contains($"\"{p}\""), $"the solution has {p}: {solution}");
        yard.Commit("Kite", "all");
        Check.That(!yard.Git("Kite", "ls-files").Contains("local"), "neither file is committed");
        game.Unlink();
        Check.That(game.Linked == null && yard.Text("Kite/Kite.local.slnx") == null, "it is as before");
    }

    [Test]
    public static void TheListIsKeptAboveTheEngine()
    {
        using var yard = new Yard();
        yard.Game("Kite"); yard.Write("CodexEngine/CodexEngine.sln", "");
        var list = Workspace.Beside(yard.At("CodexEngine"));
        list.Add(yard.At("Kite")); list.Add(yard.At("Kite/"));
        Check.That(yard.Fails(() => list.Add(yard.At("CodexEngine"))) != null, "only a game goes on it");
        var again = Workspace.Find(yard.At("CodexEngine"));
        Check.That(again.Games.Count == 1 && again.Games[0] == yard.At("Kite") && again.Engine == yard.At("CodexEngine"), "it is read again, each game once");
        Check.That(again.Named("kite") == yard.At("Kite") && again.Named("Moth") == null, "a game is found by its name");
        Check.That(again.Remove(yard.At("Kite")) && Workspace.Find(yard.Root).Games.Count == 0 && yard.Text("Kite/codex.project.json") != null, "taken off, its files stay");
    }

    // ---------------------------------------------------------------- the pin
    [Test]
    public static void AGameTakesAnEngineItBuildsWith()
    {
        // (the stand-in for dotnet is a shell script)
        if (OperatingSystem.IsWindows()) return;
        using var yard = new Yard();
        yard.Repository("Shared"); yard.Write("Shared/CodexEngine.sln", ""); string first = yard.Commit("Shared", "first"); yard.Origin("Shared");
        var game = yard.Game("Kite");
        yard.Git("Kite", "submodule", "--quiet", "add", yard.At("Shared.git"), "Engine"); yard.Commit("Kite", "start");
        Check.That(game.Pin == first, "it pins the first commit");
        // It builds unless the engine it is told to use holds a file "broken".
        yard.Write("dotnet", "#!/bin/sh\nfor a in \"$@\"; do case \"$a\" in -p:CodexEngineRoot=*) e=${a#*=};; esac; done\necho \"$e\" >> \"" + yard.At("built") + "\"\nif [ -f \"$e/broken\" ]; then echo 'x.cs(1,1): error CS1: broken'; exit 1; fi\n");
        File.SetUnixFileMode(yard.At("dotnet"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var build = new GameBuild(yard.Say, yard.At("dotnet"));
        string shared = yard.At("Shared");
        bool Update() => build.Update(game, shared, GameBuild.Published(shared), push: false);

        yard.Write("Shared/new", "1");
        Check.That(yard.Fails(() => Update()).Contains("not committed"), "only a commit can be pinned");
        string second = yard.Commit("Shared", "second");
        Check.That(yard.Fails(() => Update()).Contains("not pushed"), "and only one others can get");
        yard.Git("Shared", "push", "--quiet");
        yard.Write("Kite/Game/mine.cs", "// not finished"); yard.Git("Kite", "add", "Game/mine.cs");
        Check.That(Update() && game.Pin == second, "it moved: " + string.Join('\n', yard.Log));
        Check.That(yard.Text("built").TrimEnd().EndsWith("Kite/Engine/"), "it was built with its own checkout");
        Check.That(yard.Git("Kite", "show", "--name-only", "--format=%s", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries) is [var title, "Engine"] && title.StartsWith("Engine "), "the commit holds the pin alone");
        Check.That(yard.Git("Kite", "diff", "--cached", "--name-only") == "Game/mine.cs", "what was being worked on is as it was");
        Check.That(Update(), "asked again it has it already");

        yard.Write("Shared/broken", ""); yard.Commit("Shared", "third"); yard.Git("Shared", "push", "--quiet"); yard.Log.Clear();
        Check.That(!Update() && game.Pin == second && yard.Git("Kite/Engine", "rev-parse", "HEAD") == second, "an engine it does not build with is not taken");
        Check.That(yard.Log.Any(l => l.Contains("error CS1")), "the reason is said");
        yard.Write("Kite/Engine/mine", "");
        Check.That(!Update() && yard.Text("Kite/Engine/mine") != null, "work in the game's engine folder is not carried away");
        // The check builds with the shared one, and only what would really use it.
        Check.That(!build.Check(game, shared, false) && yard.Text("built").TrimEnd().EndsWith("Shared/"), "the check builds with the shared checkout");
        yard.Write("Kite/Client/Kite.csproj", yard.Text("Kite/Client/Kite.csproj").Replace("$(CodexEngineRoot)", "../Engine/")); int builds = yard.Text("built").Length;
        Check.That(!build.Check(game, shared, false) && yard.Text("built").Length == builds, "a game that takes its own engine is not built, for it would say nothing");
    }

    // ---------------------------------------------------------------- artists
    /// <summary>Puts a bundle of the team's newest commit into the shared folder.</summary>
    static BundleInfo Bundle(Yard yard, string name, params (string Path, string Text)[] files)
    {
        Directory.CreateDirectory(yard.At("shared/Kite"));
        string zip = yard.At($"shared/Kite/{name}.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (var (path, text) in files) { using var to = new StreamWriter(archive.CreateEntry(path).Open()); to.Write(text); }
        yard.Write("shared/Kite/bundle.json", JsonSerializer.Serialize(new BundleInfo { Name = "Kite", Url = yard.At("Kite.git"), Branch = "main", Commit = yard.Git("Kite", "rev-parse", "HEAD"), File = name + ".zip", Sha256 = GameBundle.Hash(zip) }));
        return BundleInfo.All(yard.At("shared")).Single();
    }

    static ArtistGame Artist(Yard yard, BundleInfo bundle) => new(bundle, yard.At("shared"), yard.At("home"), yard.Say);

    static string Record(params string[] outputs) => JsonSerializer.Serialize(new { Version = 1, Assets = new Dictionary<string, object> { ["Art/x"] = new { Outputs = outputs } } });

    [Test]
    public static void AnArtistGetsChangesAndSends()
    {
        using var yard = new Yard();
        yard.Game("Kite"); yard.Commit("Kite", "start"); yard.Origin("Kite");
        const string mesh = "Art/Meshes/crate.obj", record = ".codex/import/manifest.json";
        var artist = Artist(yard, Bundle(yard, "one", (".codex/editor/CodexEditor.exe", "1"), (".codex/game/Old.dll", "1"), ("Content/Meshes/crate.brm", "1"), (record, Record("Meshes/crate.brm"))));
        artist.Latest();
        Check.That(artist.IsNewest && yard.Text("home/Kite/.codex/editor/CodexEditor.exe") == "1" && yard.Text("home/Kite/" + mesh) != null, "the repository and the bundle are there");
        Check.That(artist.Status() is { Changed.Length: 0, Unsent: 0 }, "nothing of a bundle counts as the artist's change");
        string branch = yard.Git("home/Kite", "rev-parse", "--abbrev-ref", "HEAD");
        Check.That(branch.StartsWith("art/"), $"the work is on {branch}");

        yard.Write("home/Kite/" + mesh, "v1"); yard.Write("home/Kite/Art/new.obj", "n"); yard.Write("home/Kite/Game/Player.cs", "// by mistake");
        Check.That(artist.Status().Changed.SequenceEqual([mesh, "Art/new.obj"]), "only art counts: " + string.Join(", ", artist.Status().Changed));
        Check.That(yard.Fails(() => artist.Submit(" ")) != null, "words are asked for");
        artist.Submit("A crate");
        Check.That(yard.Git("Kite.git", "show", $"{branch}:{mesh}") == "v1" && yard.Git("Kite.git", "diff", "--name-only", "main", branch) == mesh + "\nArt/new.obj", "the art went, the code did not");
        Check.That(artist.Status() is { Changed.Length: 0, Unsent: 0 }, "all is sent");
        yard.Git("home/Kite", "checkout", "--quiet", "--", "Game/Player.cs");

        // The team takes it as one commit of its own while the artist goes on with the same file; then come art, code, and art again.
        yard.Git("Kite", "fetch", "--quiet"); yard.Git("Kite", "merge", "--quiet", "--squash", "origin/" + branch); yard.Commit("Kite", "Art");
        yard.Write("Kite/Art/a.obj", "a"); yard.Commit("Kite", "art"); yard.Write("Kite/Game/Player.cs", "// newer"); yard.Commit("Kite", "code"); yard.Write("Kite/Art/b.obj", "b"); yard.Commit("Kite", "art again"); yard.Git("Kite", "push", "--quiet");
        yard.Write("home/Kite/" + mesh, "v2");
        artist.Latest();
        Check.That(yard.Text("home/Kite/" + mesh) == "v2", "the artist's newer version stays");
        Check.That(yard.Text("home/Kite/Art/a.obj") == "a" && yard.Text("home/Kite/Art/b.obj") == null && yard.Text("home/Kite/Game/Player.cs") != "// newer", "the team's art comes up to the code the bundle does not have");

        // A new bundle: what this PC imported is not in its record, so it goes, to be imported again.
        yard.Write("home/Kite/Content/Meshes/new.brm", "local"); yard.Write("home/Kite/" + record, Record("Meshes/crate.brm", "Meshes/new.brm"));
        artist = Artist(yard, Bundle(yard, "two", (".codex/editor/CodexEditor.exe", "2"), ("Content/Meshes/crate.brm", "2"), (record, Record("Meshes/crate.brm"))));
        Check.That(!artist.IsNewest, "it is seen to be newer");
        artist.Latest();
        Check.That(artist.IsNewest && yard.Text("home/Kite/Content/Meshes/crate.brm") == "2" && yard.Text("home/Kite/.codex/editor/CodexEditor.exe") == "2", "it was put in");
        Check.That(yard.Text("home/Kite/.codex/game/Old.dll") == null && yard.Text("home/Kite/Content/Meshes/new.brm") == null, "what is no longer anybody's is gone");
        Check.That(yard.Text("home/Kite/Game/Player.cs") == "// newer" && yard.Text("home/Kite/Art/b.obj") == "b" && yard.Text("home/Kite/" + mesh) == "v2", "code and art are the newest, the artist's work with them");

        // Both changed one file: nothing is lost and nothing half done.
        yard.Write("Kite/Art/a.obj", "team"); yard.Commit("Kite", "other"); yard.Git("Kite", "push", "--quiet"); yard.Write("home/Kite/Art/a.obj", "artist");
        Check.That(yard.Fails(artist.Latest).Contains("both changed Art/a.obj"), "the file is named");
        Check.That(yard.Text("home/Kite/Art/a.obj") == "artist" && yard.Git("home/Kite", "status", "--porcelain") == "" && artist.Status().Unsent > 0, "the work is as it was, and kept");
    }

    [Test]
    public static void ABadBundleChangesNothing()
    {
        using var yard = new Yard();
        yard.Game("Kite"); yard.Commit("Kite", "start"); yard.Origin("Kite");
        Artist(yard, Bundle(yard, "one", (".codex/game/a.dll", "1"))).Latest();
        string Refused(string name, string path) => yard.Fails(Artist(yard, Bundle(yard, name, (".codex/game/a.dll", "2"), (path, "bad"))).Latest);
        Check.That(Refused("out", "../../outside.txt").Contains("not in the game's folder") && yard.Text("home/outside.txt") == null, "a path out of the folder");
        Check.That(Refused("git", ".git/hooks/post-checkout").Contains("not in the game's folder"), "a path into git's own");
        Check.That(Refused("own", "Game/Player.cs").Contains("in the repository too"), "a file of the repository");
        var cut = Bundle(yard, "cut", (".codex/game/a.dll", "3")); File.AppendAllText(yard.At("shared/Kite/cut.zip"), "x");
        Check.That(yard.Fails(Artist(yard, cut).Latest).Contains("did not come whole"), "one still being copied");
        Check.That(yard.Text("home/Kite/.codex/game/a.dll") == "1", "the last good one stays");
        yard.Write("shared/Kite/bundle.json", yard.Text("shared/Kite/bundle.json").Replace("\"Name\":\"Kite\"", "\"Name\":\"../Kite\""));
        Check.That(yard.Fails(() => BundleInfo.All(yard.At("shared"))) != null, "a name that is a path");
    }

    [Test]
    public static void SmallThings()
    {
        Check.That(ArtistGame.PlayWords("Client/bin/Dev/Kite.exe --scene \"{scene}\" --at {at}") is ["Client/bin/Dev/Kite.exe"], "what an open scene fills in is left out with its option");
        Check.That(ArtistGame.PlayWords("\"a b/K.exe\" --windowed --map \"{scene}\" --level 3") is ["a b/K.exe", "--windowed", "--level", "3"], "the rest stays");
        Check.That(GameBundle.Https("git@github.com:Some/Game.git") == "https://github.com/Some/Game.git" && GameBundle.Https("ssh://git@host.org/a/b") == "https://host.org/a/b" && GameBundle.Https("https://x/y") == "https://x/y", "artists sign in in the browser");
        var said = new List<string>();
        Check.That(CodexCommand.Run(["fly"], said.Add) == 2 && CodexCommand.Run(["--nothing"], said.Add) == 2 && CodexCommand.Run(["--help"], said.Add) == 0, "the exit codes of a wrong and a right call");
    }
}
