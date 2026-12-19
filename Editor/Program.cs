using System.Globalization;

namespace CodexEngine.Editor;

/// <summary>CodexEditor.exe: opens the editor on a project (Docs/Editor.md).</summary>
public static class Program
{
    const string Usage = """
        CodexEditor.exe [--project <folder or codex.project.json>] [--open Folder/prefab] [--select name] [--size 1600x900]
                        [--pipeline [name]] the game's pipelines in place of the prefabs, at the one named (Pipeline.Build)
                        [--particles [Folder/effect]] the game's particle effects in place of the prefabs, at the one named
                        [--capture f.png]   one picture of the window, then out (saves nothing)
                        [--at .1,.5,1]      with --particles and --capture: pictures at these seconds (f_1.png, f_2.png, ...; one: f.png)
                        [--particles-on-cpu] the particles moved on the CPU, not the GPU
        CodexEditor.exe --particle-fields                          every field of an effect's file, its default and what it does (no window)
        CodexEditor.exe --check-particles [name begins] [--project ...]  reads and plays the effects, prints what each does; 1 when one is bad (no window)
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
        EditorProject project;
        try { project = new EditorProject(Arg("--project") ?? Above(Directory.GetCurrentDirectory()) ?? Above(AppContext.BaseDirectory) ?? Directory.GetCurrentDirectory()); }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(Usage);
            return 1;
        }
        if (args.Contains("--check-particles")) return ParticleTools.Check(project.Particles, Value("--check-particles"));
        var size = (Arg("--size") ?? "1600x900").Split('x').Select(int.Parse).ToArray();
        string pipeline = Arg("--pipeline") is { } name && !name.StartsWith("--") ? name : null;
        float[] moments = Value("--at")?.Split(',').Select(float.Parse).Order().ToArray();
        if (args.Contains("--particles") && Arg("--capture") != null) moments ??= [.5f];
        using var app = new EditorApp(project, new EditorOptions(size[0], size[1], Arg("--open"), Arg("--select"), Arg("--capture"), args.Contains("--pipeline"), pipeline, args.Contains("--particles"), Value("--particles"), moments, args.Contains("--particles-on-cpu")));
        app.Run();
        return 0;
    }

    static string Above(string folder)
    {
        for (var at = new DirectoryInfo(folder); at != null; at = at.Parent)
            if (File.Exists(Path.Combine(at.FullName, EditorProject.FileName))) return at.FullName;
        return null;
    }
}
