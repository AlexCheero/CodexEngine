using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CodexEngine.Framework.Platform;

/// <summary>
/// The SDL calls the Vulkan device needs: the instance extensions SDL wants, a surface for the game window, and its
/// size in pixels. They take the raw window pointer the platform layer passes around. SDL itself is the native
/// library Brutal.Sdl ships.
/// </summary>
internal static unsafe partial class SdlVulkan
{
    const string Sdl = "SDL3";

    [LibraryImport(Sdl, EntryPoint = "SDL_Vulkan_GetInstanceExtensions")]
    private static partial byte** GetInstanceExtensions(uint* count);

    [LibraryImport(Sdl, EntryPoint = "SDL_Vulkan_CreateSurface")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool CreateSurface(IntPtr window, IntPtr instance, IntPtr allocator, ulong* surface);

    [LibraryImport(Sdl, EntryPoint = "SDL_GetWindowSizeInPixels")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool GetWindowSizeInPixels(IntPtr window, int* w, int* h);

    [LibraryImport(Sdl, EntryPoint = "SDL_GetError")]
    private static partial byte* GetError();

    public static List<string> InstanceExtensions()
    {
        uint count;
        var names = GetInstanceExtensions(&count);
        if (names == null) throw new InvalidOperationException("SDL_Vulkan_GetInstanceExtensions failed: " + Error());
        var result = new List<string>((int) count);
        for (int i = 0; i < count; i++) result.Add(Marshal.PtrToStringUTF8((IntPtr) names[i]));
        return result;
    }

    public static ulong CreateSurface(IntPtr window, IntPtr instance)
    {
        ulong surface;
        if (!CreateSurface(window, instance, IntPtr.Zero, &surface))
            throw new InvalidOperationException("SDL_Vulkan_CreateSurface failed: " + Error());
        return surface;
    }

    public static (int, int) DrawableSize(IntPtr window)
    {
        int w, h;
        GetWindowSizeInPixels(window, &w, &h);
        return (w, h);
    }

    public static void GetDrawableSize(IntPtr window, out int w, out int h) => (w, h) = DrawableSize(window);

    static string Error() => Marshal.PtrToStringUTF8((IntPtr) GetError());
}
