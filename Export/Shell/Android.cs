// Written by codex-export (Export/Shell/Android.cs of CodexEngine): starts the game in an Android app.
using System.Formats.Tar;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Org.Libsdl.App;

namespace CodexShell;

[Activity(Label = "@Title", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleInstance, ScreenOrientation = ScreenOrientation.Unspecified, Theme = "@android:style/Theme.NoTitleBar.Fullscreen",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode | ConfigChanges.Density)]
public class GameActivity : SDLActivity
{
    protected override string[] GetLibraries() => ["SDL3"];

    protected override void OnCreate(Bundle state)
    {
        // (a hint in the environment wins over what the engine sets)
        Android.Systems.Os.Setenv("SDL_ORIENTATIONS", "@Orientations", true);
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += Find;
        base.OnCreate(state);
    }

    /// <summary>The bindings know the libraries by their names on Linux; Android has them without a number.</summary>
    static nint Find(Assembly asking, string name) =>
        name is "libopenal.so.1" ? NativeLibrary.Load("libopenal.so") : name is "libvulkan.so.1" or "vulkan" ? NativeLibrary.Load("libvulkan.so") : 0;

    /// <summary>SDL calls it on the thread of the game.</summary>
    protected override void Main()
    {
        string folder = Path.Combine(FilesDir.AbsolutePath, "game");
        Unpack(folder);
        // The folder of the program, where a game looks for its content.
        AppDomain.CurrentDomain.SetData("APP_CONTEXT_BASE_DIRECTORY", folder + "/");
        Directory.SetCurrentDirectory(folder);
        var main = Assembly.Load(new AssemblyName("@Assembly")).EntryPoint;
        main.Invoke(null, BindingFlags.DoNotWrapExceptions, null, main.GetParameters().Length == 0 ? null : [System.Array.Empty<string>()], null);
        // Android would keep the process and start the game in it again, where it finds what the last one left in memory.
        Process.KillProcess(Process.MyPid());
    }

    /// <summary>Writes the game's files out of the app once for each version of them: the engine reads files, and those in an app are none.</summary>
    void Unpack(string folder)
    {
        string mark = folder + ".stamp", stamp;
        using (var read = new StreamReader(Assets.Open("game.stamp"))) stamp = read.ReadToEnd();
        if (File.Exists(mark) && File.ReadAllText(mark) == stamp) return;
        File.Delete(mark);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        using (var packed = Assets.Open("game.tar", Android.Content.Res.Access.Streaming)) TarFile.ExtractToDirectory(packed, folder, overwriteFiles: true);
        // (last: unpacking that was cut short begins again)
        File.WriteAllText(mark, stamp);
    }
}
