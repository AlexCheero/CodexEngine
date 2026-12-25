// Written by codex-export (Export/Shell/IOS.cs of CodexEngine): starts the game in an app of iOS.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Foundation;

namespace CodexShell;

static unsafe class Program
{
    const string Sdl = "@rpath/SDL3.framework/SDL3";

    [DllImport(Sdl)]
    static extern int SDL_RunApp(int count, byte** words, delegate* unmanaged[Cdecl]<int, byte**, int> main, nint reserved);

    [DllImport("libc")]
    static extern int setenv(string name, string value, int overwrite);

    static int Main()
    {
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += Find;
        // (a hint in the environment wins over what the engine sets)
        setenv("SDL_ORIENTATIONS", "@Orientations", 1);
        string folder = NSBundle.MainBundle.BundlePath;
        // The folder of the program, where a game looks for its content.
        AppDomain.CurrentDomain.SetData("APP_CONTEXT_BASE_DIRECTORY", folder + "/");
        Directory.SetCurrentDirectory(folder);
        // SDL starts the app's own loop, and calls back when it runs.
        return SDL_RunApp(0, null, &Start, 0);
    }

    /// <summary>SDL is a framework of the app; all others are linked into its program.</summary>
    static nint Find(Assembly asking, string name) => name.Contains("SDL3") ? NativeLibrary.Load(Sdl) : NativeLibrary.GetMainProgramHandle();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int Start(int count, byte** words)
    {
        // (nothing may be thrown through SDL)
        try
        {
            var main = Assembly.Load(new AssemblyName("@Assembly")).EntryPoint;
            main.Invoke(null, BindingFlags.DoNotWrapExceptions, null, main.GetParameters().Length == 0 ? null : [Array.Empty<string>()], null);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }
}
