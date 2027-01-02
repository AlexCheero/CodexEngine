using CodexEngine.Launcher;
using CodexEngine.Tools;

namespace CodexEngine.Tests;

/// <summary>CodexLauncher without its window (Docs/Editor.md, "The launcher"): its list, and which engine opens a project.</summary>
static class LauncherTests
{
    sealed class Yard : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("codex launcher #").FullName;
        public string At(string path) => Path.Combine(Root, path);
        public string Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(At(path))); File.WriteAllText(At(path), text); return At(path); }
        public string Game(string folder, string name) { Write(folder + "/codex.project.json", $$"""{ "Name": "{{name}}" }"""); return At(folder); }
        public string Engine(string folder) { Write(folder + "/CodexEngine.sln", ""); Write(folder + "/Tools/EditProject.ps1", ""); return At(folder); }
        public void Dispose() => Directory.Delete(Root, true);
    }

    static string Fails(Action action)
    {
        try { action(); return null; }
        catch (InvalidDataException e) { return e.Message; }
    }

    [Test]
    public static void ProjectsAreListedTheLastOpenedFirst()
    {
        using var yard = new Yard();
        string engine = yard.Engine("CodexEngine"), kite = yard.Game("Kite", "Kite"), moth = yard.Game("Moth", "Moth"), wasp = yard.Game("Wasp", "Wasp");
        var list = new ProjectList(yard.At("settings/projects.json"), engine);
        Check.That(list.All().Length == 0, "nothing at first");
        Directory.CreateDirectory(yard.At("Kite/Content/Scenes"));
        Check.That(list.Add(yard.At("Kite/Content/Scenes")) == kite && list.Add(kite + Path.DirectorySeparatorChar) == kite && list.All().Length == 1, "a folder inside a project is that project, once");
        Check.That(Fails(() => list.Add(yard.Root)).Contains("codex.project.json"), "another folder is not taken, and it says why");

        var workspace = Workspace.Beside(engine);
        workspace.Add(kite); workspace.Add(moth); workspace.Add(wasp);
        Check.That(list.All().Select(p => (p.Root, p.Own)).SequenceEqual([(kite, true), (moth, false), (wasp, false)]), "the games of codex games are there too, none twice");
        list.Opened(moth);
        var all = new ProjectList(yard.At("settings/projects.json"), engine).All();
        Check.That(all[0].Root == moth && all[0].Opened != null && all[1].Root == kite, "the one opened last comes first, for the next start too");
        list.Remove(kite); list.Remove(moth);
        Check.That(list.All().All(p => !p.Own) && Directory.Exists(kite) && Workspace.Find(engine).Games.Count == 3, "taken off: files and the other list stay");
        Check.That(new ProjectList(yard.At("none.json"), null).All().Length == 0, "it works outside an engine");

        yard.Write("settings/projects.json", "{ cut");
        Check.That(Fails(() => list.Add(kite)) != null && File.ReadAllText(yard.At("settings/projects.json")) == "{ cut", "a list that cannot be read is not written over");
    }

    /// <summary>Launchers of other versions call this engine: a failure here means that they no longer can.</summary>
    [Test]
    public static void ThisEngineKeepsWhatLaunchersCall()
    {
        string engine = Workspace.EngineAbove(AppContext.BaseDirectory), script = File.ReadAllText(Path.Combine(engine, "Tools", "EditProject.ps1"));
        Check.That(script.Contains("[Parameter(Mandatory)][string]$Project") && script.Contains("[switch]$NoOpen") && script.Contains("if ($NoOpen) { exit 0 }"), "-Project and -NoOpen");
        Check.That(script.Contains("\".codex/$name/\"") && script.Contains("'Editor/CodexEngine.Editor.csproj') 'editor'"), "the editor goes to .codex/editor");
        Check.That(File.ReadAllText(Path.Combine(engine, "Editor", "CodexEngine.Editor.csproj")).Contains("<AssemblyName>CodexEditor</AssemblyName>"), "its name");
        Check.That(File.ReadAllText(Path.Combine(engine, "Editor", "Program.cs")).Contains("new EditorProject(Arg(\"--project\")"), "its option --project");
    }

    [Test]
    public static void AProjectIsOpenedWithItsOwnEngine()
    {
        using var yard = new Yard();
        string own = yard.Engine("Launcher engine"), shared = yard.Engine("Shared #1"), kite = yard.Game("Kite", "Kite");
        string Of() => ProjectEditor.EngineOf(GameFolder.Load(kite), own);
        Check.That(Of() == own, "none named: the launcher's");
        Check.That(Fails(() => ProjectEditor.EngineOf(GameFolder.Load(kite), null)) != null, "none at all is said");
        Directory.CreateDirectory(yard.At("Kite/Engine"));
        Check.That(Fails(() => Of()).Contains("submodule"), "a submodule that was not fetched is said, not passed over");
        string pinned = yard.Engine("Kite/Engine");
        Check.That(Of() == pinned, "its submodule");
        string Props(string root) => $"<Project><PropertyGroup><CodexEngineRoot Condition=\"'$(CodexEngineRoot)' == ''\">{root}</CodexEngineRoot></PropertyGroup></Project>";
        yard.Write("Kite/Directory.Build.props", Props("$(MSBuildThisFileDirectory)../Shared %231/"));
        Check.That(Of() == shared, "the one its props name");
        yard.Write("Kite/Directory.Build.props", Props("$(Elsewhere)/"));
        Check.That(Of() == pinned, "props that cannot be read here are left out");
        GameFolder.Load(kite).Link(own);
        Check.That(Of() == own, "the one it is linked to, before all");

        GameFolder.Load(kite).Unlink();
        Directory.Delete(yard.At("Kite/Engine"), true); File.Delete(yard.At("Kite/Directory.Build.props"));
        string Fetch() => ProjectEditor.FetchLine(GameFolder.Load(kite), own);
        Check.That(Fetch() == null, "no submodule, nothing to get");
        yard.Write("Kite/.gitmodules", "[submodule \"Engine\"]\n\tpath = Engine\n\turl = https://example.org/engine.git\n");
        Check.That(Fetch().Contains($"GetEngine.ps1\" -Project \"{kite}\"") && ProjectEditor.FetchLine(GameFolder.Load(kite), null) == null, "a clone without its engine gets it");
        yard.Write("Kite/Directory.Build.props", Props("$(MSBuildThisFileDirectory)Engine/"));
        Check.That(Fetch() != null, "also when its props name that place");
        yard.Write("Kite/Directory.Build.props", Props("$(MSBuildThisFileDirectory)../Shared %231/"));
        Check.That(Fetch() == null, "not when it is built with another");
        yard.Engine("Kite/Engine"); File.Delete(yard.At("Kite/Directory.Build.props"));
        Check.That(Fetch() == null, "nor when it is there");

        string line = ProjectEditor.BuildLine(GameFolder.Load(kite), shared);
        Check.That(line.Contains($"-File \"{Path.Combine(shared, "Tools", "EditProject.ps1")}\" -Project \"{kite}\" -NoOpen"), "that engine's script builds it");
        Check.That(!ProjectEditor.IsBuilt(kite) && !ProjectEditor.IsOpen(kite), "not built yet");
        yard.Write("Kite/.codex/editor/CodexEditor.exe", "");
        Check.That(ProjectEditor.IsBuilt(kite) && !ProjectEditor.IsOpen(kite), "built, and nobody has it open");
    }
}
