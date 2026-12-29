using System.Globalization;

namespace CodexEngine.Editor;

/// <summary>CodexEditor.exe: opens the editor on a project (Docs/Editor.md).</summary>
public static class Program
{
    const string Usage = """
        CodexEditor.exe [--project <folder or codex.project.json>] [--open Folder/prefab] [--select name] [--size 1600x900]
                        [--pipeline [name]] the game's pipelines in place of the prefabs, at the one named (Pipeline.Build);
                                            --select then names a system or a group's path (Frame/Shadows)
                        [--profile f.json]  with --pipeline: what its systems took (EcsPipeline.ExportProfile), shown on the rows
                        [--scene [name,..]] the game's scenes in place of the prefabs, at the one named; --select then names an
                                            entity or gives its id
                        [--at x,y,z[,yaw,pitch]] with --scene: where the view stands, and how it is turned (degrees; pitch down)
                        [--particles [Folder/effect]] the game's particle effects in place of the prefabs, at the one named
                        [--animation [Folder/file]] the game's sets of clips and state machines in place of the prefabs, at the one named
                        [--material [Folder/name]] the project's materials in place of the prefabs, at the one named (from the content folder)
                        [--graph [Folder/name]] the project's shader graphs in place of the prefabs, at the one named (from the content folder)
                        [--assets] the project's files and their imports in place of the prefabs (a picture is of what is there: nothing is imported)
                        [--timeline [Folder/name]] the game's timelines in place of the prefabs, at the one named, in the scene --scene names
                        [--ui [Name]]       the game's interface (its Gum project) in place of the prefabs, at the screen or component named
                        [--capture f.png]   one picture of the window, then out (saves nothing)
                        [--at .1,.5,1]      with --particles and --capture: pictures at these seconds (f_1.png, f_2.png, ...; one: f.png)
                        [--particles-on-cpu] the particles moved on the CPU, not the GPU
        CodexEditor.exe --particle-fields                          every field of an effect's file, its default and what it does (no window)
        CodexEditor.exe --check-particles [name begins] [--project ...]  reads and plays the effects, prints what each does; 1 when one is bad (no window)
        CodexEditor.exe --check-pipelines [name begins] [--project ...]  prints what is wrong with the order of the pipelines' systems; 1 when one could not be built (no window)
        CodexEditor.exe --bake [scene] [--out folder] [--cell metres] [--far metres,...] [--project ...]  the stock bake of one scene, or of all: cells for SceneCells,
                        written under Baked/Scenes in the content folder; the cells are the scene's own unless --cell says;
                        --far 8,30 adds two levels of coarser cells with what is at least 8 and 30 m in radius; without it as the project's Far says
                        how large (0: one); 1 when something is wrong with a scene (no window)
                        [--tools] exporting and what extensions bring, in place of the prefabs
        CodexEditor.exe --export [--project ...] [--out folder] [--version x.y.z] [--zip] ...  packs the game for players, as codex-export does (Docs/Export.md; no window)
        CodexEditor.exe --hand <scene> [--answer start|keep|drop|carry|fold] [--tiles x_z,...] [--all] [--project ...]  the hand edits of a scene's ground: lists
                        those over ground that was generated anew, after the answer; --all: drop takes every edit in the tiles;
                        2 when some still wait for an answer, 1 when something is wrong (no window)
        Without --project: the first codex.project.json in the current folder or above it, then in the editor's own or above that.
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string Value(string name) => Arg(name) is { } v && !v.StartsWith("--") ? v : null;
        string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (args.Contains("--help")) { Console.WriteLine(Usage); return 0; }
        if (args.Contains("--particle-fields")) return ParticleTools.Fields();
        // (before the project is opened: its assemblies need not be built for it)
        if (args.Contains("--export")) return CodexEngine.Export.ExportCommand.Run(Arg("--project") != null || Above(Directory.GetCurrentDirectory()) != null || Above(AppContext.BaseDirectory) is not { } own ? args : [.. args, "--project", own]);
        // (one source to one effect, for the editor itself: a process of its own, no project)
        if (args.Contains("--compile-effect")) return CodexEngine.Tools.GraphBuilder.Compile(Value("--compile-effect"), Value("--out"), ShaderFolders);
        EditorProject project;
        try { project = new EditorProject(Arg("--project") ?? Above(Directory.GetCurrentDirectory()) ?? Above(AppContext.BaseDirectory) ?? Directory.GetCurrentDirectory()); }
        catch (EngineMismatchException e)
        {
            Console.Error.WriteLine(e.Message);
            // (never where a script waits for the exit code)
            if (!Windowless.Any(args.Contains)) EngineCheck.ShowIfUnseen(e.Message);
            return 1;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(Usage);
            return 1;
        }
        if (args.Contains("--check-particles")) return ParticleTools.Check(project.Particles, Value("--check-particles"));
        if (args.Contains("--build-graphs")) return CodexEngine.Tools.GraphBuilder.Build(project.Content, Value("--build-graphs") is { } graph ? [graph] : [], project.GraphSources, ShaderFolders, args.Contains("--anew")) == 0 ? 0 : 1;
        if (args.Contains("--check-pipelines")) return PipelineTools.Check(new PipelineCatalog(project), Value("--check-pipelines"));
        if (args.Contains("--hand")) return HandTools.Run(project, Value("--hand"), Value("--answer"), Value("--tiles"), args.Contains("--all"));
        if (args.Contains("--bake")) return BakeTools.Bake(project, Value("--bake"), Value("--out"), Value("--cell") is { } metres ? float.Parse(metres) : null, Value("--far")?.Split(',').Select(float.Parse).ToArray());
        var size = (Arg("--size") ?? "1600x900").Split('x').Select(int.Parse).ToArray();
        string pipeline = Arg("--pipeline") is { } name && !name.StartsWith("--") ? name : null;
        bool scenes = args.Contains("--scene");
        float[] place = scenes ? Arg("--at")?.Split(',').Select(float.Parse).ToArray() : null;
        float[] moments = scenes ? null : Value("--at")?.Split(',').Select(float.Parse).Order().ToArray();
        if (args.Contains("--particles") && Arg("--capture") != null) moments ??= [.5f];
        using var app = new EditorApp(project, new EditorOptions(size[0], size[1], Arg("--open"), Arg("--select"), Arg("--capture"), args.Contains("--pipeline"), pipeline, args.Contains("--particles"), Value("--particles"), moments, args.Contains("--particles-on-cpu"), scenes, Value("--scene"), place, Assets: args.Contains("--assets"), Profile: Value("--profile"), Animations: args.Contains("--animation"), Animation: Value("--animation"), Layouts: args.Contains("--ui"), Layout: Value("--ui"), Timelines: args.Contains("--timeline"), Timeline: Value("--timeline"), Materials: args.Contains("--material"), Material: Value("--material"), Tools: args.Contains("--tools"), Graphs: args.Contains("--graph"), Graph: Value("--graph")));
        app.Run();
        return 0;
    }

    /// <summary>The options that open no window to work in.</summary>
    static readonly string[] Windowless = ["--capture", "--check-particles", "--check-pipelines", "--build-graphs", "--hand", "--bake"];

    /// <summary>The engine's shaders a material's effect includes, beside the program.</summary>
    static List<string> ShaderFolders => [Path.Combine(AppContext.BaseDirectory, "Shaders", "Rendering"), Path.Combine(AppContext.BaseDirectory, "Shaders", "Framework")];

    static string Above(string folder)
    {
        for (var at = new DirectoryInfo(folder); at != null; at = at.Parent)
            if (File.Exists(Path.Combine(at.FullName, EditorProject.FileName))) return at.FullName;
        return null;
    }
}
