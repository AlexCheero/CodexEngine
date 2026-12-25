using System.Globalization;
using System.Runtime.CompilerServices;
using CodexEngine.Tools;

namespace CodexEngine.Hub;

/// <summary>CodexHub.exe [--bundles folder] [--home folder] [--size 960x640] [--capture f.png]</summary>
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        // It lies in the shared folder itself (<shared>/CodexHub), so it needs no settings.
        string shared = Arg("--bundles") ?? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        // (a new Windows lacks what the window's, the editor's and the games' native libraries need; this asks Windows for permission)
        if (OperatingSystem.IsWindows())
        {
            var runtime = Shell.Run("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "EnsureVcRuntime.ps1")], AppContext.BaseDirectory);
            if (!runtime.Good) { File.WriteAllText(Path.Combine(Path.GetTempPath(), "CodexHub.log"), runtime.Said); return 1; }
        }
        var size = (Arg("--size") ?? "1000x680").Split('x').Select(int.Parse).ToArray();
        Open(shared, Arg("--home") ?? CodexCommand.DefaultHome, size[0], size[1], Arg("--capture"));
        return 0;
    }

    // (apart, so that nothing native is loaded before the runtime is there)
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Open(string shared, string home, int width, int height, string capture) { using var app = new HubApp(shared, home, width, height, capture); app.Run(); }
}
