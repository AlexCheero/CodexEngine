using System.Globalization;

namespace CodexEngine.Editor;

/// <summary>CodexEditor.exe: opens the editor on a project (Docs/Editor.md).</summary>
public static class Program
{
    const string Usage = """
        CodexEditor.exe --project <folder or codex.project.json> [--open Folder/prefab] [--select name] [--size 1600x900]
                        [--capture f.png]   one picture of the window, then out (saves nothing)
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (args.Contains("--help")) { Console.WriteLine(Usage); return 0; }
        EditorProject project;
        try { project = new EditorProject(Arg("--project") ?? Directory.GetCurrentDirectory()); }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(Usage);
            return 1;
        }
        var size = (Arg("--size") ?? "1600x900").Split('x').Select(int.Parse).ToArray();
        using var app = new EditorApp(project, new EditorOptions(size[0], size[1], Arg("--open"), Arg("--select"), Arg("--capture")));
        app.Run();
        return 0;
    }
}
