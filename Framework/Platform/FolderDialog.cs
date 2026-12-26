using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CodexEngine.Platform;

/// <summary>The system's own dialog for choosing a folder. The window stays alive behind it.</summary>
public static class FolderDialog
{
    // (native code holds on to a callback until the dialog is closed)
    static readonly HashSet<SDL3.SDL.SDL_DialogFileCallback> open = [];

    /// <summary>Opens it and returns at once. Call it on the thread of the game's loop, which has to go on running.</summary>
    /// <param name="window">The window it belongs to (<c>Game.Window.Handle</c>).</param>
    /// <param name="chosen">Gets the folder's full path, or null when nothing was chosen. From any thread; it must not throw.</param>
    /// <param name="failed">Gets why there is no dialog. From any thread; it must not throw.</param>
    public static void Show(IntPtr window, Action<string> chosen, Action<string> failed)
    {
        SDL3.SDL.SDL_DialogFileCallback callback = null;
        callback = (_, files, _) =>
        {
            // (a list of UTF-8 texts that ends with a null; no list at all: it failed)
            string error = files == IntPtr.Zero ? SDL3.SDL.SDL_GetError() : null;
            string folder = files == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(files));
            lock (open) open.Remove(callback);
            if (error != null) failed(error); else chosen(folder);
        };
        lock (open) open.Add(callback);
        SDL3.SDL.SDL_ShowOpenFolderDialog(callback, IntPtr.Zero, window, null, false);
    }
}
