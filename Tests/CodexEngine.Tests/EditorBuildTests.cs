using CodexEngine.Editor;
using CodexEngine.Export;

namespace CodexEngine.Tests;

/// <summary>Building a game from the editor: the SDK that is found, commands in two steps, and PLAY that builds first. Nothing is compiled; shell commands stand in.</summary>
static class EditorBuildTests
{
    sealed class Yard : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("codex-build").FullName;
        public readonly List<(string Line, bool Bad)> Said = [];
        public string At(string path) => Path.Combine(Root, path);
        public string Log => File.Exists(At("log")) ? File.ReadAllText(At("log")).Replace("\n", " ").Trim() : "";
        public string Script(string name, string text) { File.WriteAllText(At(name), text); return "/bin/sh " + name; }
        public void Dispose() => Directory.Delete(Root, true);
    }

    static void Until(Func<bool> what, string name, Action meanwhile = null)
    {
        long end = Environment.TickCount64 + 20000;
        while (!what()) { meanwhile?.Invoke(); Check.That(Environment.TickCount64 < end, "in time: " + name); Thread.Sleep(5); }
    }

    [Test]
    public static void OnlyAnSdkThatIsNewEnoughCounts()
    {
        using var yard = new Yard();
        string name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        Check.That(DotNetSdk.In(null) == null && DotNetSdk.In(yard.Root) == null, "no dotnet");
        File.WriteAllText(yard.At(name), "");
        Check.That(DotNetSdk.In(yard.Root) == null, "a runtime alone");
        Directory.CreateDirectory(yard.At("sdk/9.0.310"));
        Check.That(DotNetSdk.In(yard.Root) == null, "an older one");
        Directory.CreateDirectory(yard.At("sdk/10.0.404"));
        Check.That(DotNetSdk.In(yard.Root) == yard.At(name), "this one");
    }

    /// <summary>The editor carries the scripts that download it, and C# and PowerShell agree where it goes.</summary>
    [Test]
    public static void TheDownloadGoesWhereItIsLookedFor()
    {
        string engine = Tools.Workspace.EngineAbove(AppContext.BaseDirectory);
        string Text(string path) => File.ReadAllText(Path.Combine(engine, path));
        Check.That(Text("Tools/FindDotNet.ps1").Contains("'CodexEngine/tools'") && Text("Tools/InitializeToolchain.ps1").Contains("'sdk/dotnet.exe'"), "the script's place");
        Check.That(Text("Export/DotNetSdk.cs").Contains("\"CodexEngine\", \"tools\", \"sdk\""), "the same here");
        foreach (string script in new[] { "FindDotNet", "InitializeToolchain", "EnsureVcRuntime" }) Check.That(Text("Editor/CodexEngine.Editor.csproj").Contains($"../Tools/{script}.ps1"), script + " goes with the editor");
    }

    [Test]
    public static void ACommandWaitsForTheOneBeforeIt()
    {
        if (OperatingSystem.IsWindows()) return;
        using var yard = new Yard();
        string first = yard.Script("first", "echo one; echo first >> log"), second = yard.Script("second", "echo two; echo second >> log; exit 3"), bad = yard.Script("bad", "echo no; exit 4"), slow = yard.Script("slow", "sleep 30");
        int between = 0;
        var run = ProjectCommand.Start(second, yard.Root, true, null, (first, () => between = yard.Log == "first" ? 1 : 2));
        Until(() => !run.Running, "both");
        Check.That(between == 1 && yard.Log == "first second" && run.ExitCode == 3 && !run.Succeeded && run.Lines.SequenceEqual(["one", "two"]), "in order, in one output, with the second's end");
        File.Delete(yard.At("log"));

        run = ProjectCommand.Start(second, yard.Root, true, null, (bad, null));
        Until(() => !run.Running, "the first failed");
        Check.That(run.ExitCode == 4 && yard.Log == "" && !run.Preparing, "the second is not started");
        run = ProjectCommand.Start(second, yard.Root, true, null, (first, () => throw new InvalidOperationException("nothing there")));
        Until(() => !run.Running, "refused between");
        Check.That(!run.Succeeded && run.Lines[^1] == "nothing there" && yard.Log == "first", "why is said");
        run = ProjectCommand.Start(second, yard.Root, true, null, (slow, null));
        Check.That(run.Running && run.Preparing, "at work on the first");
        run.Stop();
        Until(() => !run.Running, "stopped");
        Check.That(!run.Succeeded && yard.Log == "first", "stopped in the first: no second");
    }

    [Test]
    public static void PlayBuildsTheFirstTime()
    {
        if (OperatingSystem.IsWindows()) return;
        using var yard = new Yard();
        string build = yard.Script("build", "echo build >> log; test ! -e broken"), game = yard.Script("game", "echo game >> log");
        using var session = new PlaySession(yard.Root, yard.At("state"), (line, bad) => yard.Said.Add((line, bad)));
        void Ends(string name) => Until(() => session.Phase == PlayPhase.Stopped, name, session.Update);

        File.WriteAllText(yard.At("broken"), "");
        session.Play(game, build);
        Check.That(session.Phase == PlayPhase.Building, "it builds");
        Ends("a build that fails");
        Check.That(yard.Log == "build" && yard.Said[^1].Bad, "a game that did not build is not started: " + yard.Log);
        File.Delete(yard.At("broken"));
        session.Play(game, build); Ends("built and played");
        session.Play(game, build); Ends("played again");
        Check.That(yard.Log == "build build game game", "built until it went well, then only started: " + yard.Log);
        session.Build(build); Ends("built alone");
        Check.That(yard.Log == "build build game game build" && yard.Said[^1] == ("the game is built", false), "BUILD starts nothing: " + yard.Log);
        session.Build(build); session.Play(game, build); Ends("PLAY during BUILD");
        Check.That(yard.Log == "build build game game build build game", "it starts when that is done: " + yard.Log);

        File.Delete(yard.At("log"));
        using var artist = new PlaySession(yard.Root, yard.At("state"), (_, _) => { });
        artist.Play(game, null); Until(() => artist.Phase == PlayPhase.Stopped, "no build", artist.Update);
        Check.That(yard.Log == "game", "without a command to build it is only started");
    }
}
