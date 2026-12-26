using System.Globalization;
using CodexEngine.Tools;

namespace CodexEngine.Launcher;

/// <summary>CodexLauncher.exe [--list projects.json] [--size 1000x680] [--capture f.png]</summary>
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var size = (Arg("--size") ?? "1000x680").Split('x').Select(int.Parse).ToArray();
        string engine = Workspace.EngineAbove(AppContext.BaseDirectory);
        using var app = new LauncherApp(new ProjectList(Arg("--list") ?? ProjectList.DefaultFile, engine), engine, size[0], size[1], Arg("--capture"));
        app.Run();
        return 0;
    }
}
