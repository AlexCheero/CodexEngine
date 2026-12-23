using System;

namespace CodexEngine.Platform;

/// <summary>Hides a game's window (<c>Game.Window.Handle</c>) once its loop has shown it: a run nobody watches (a check, a capture) that still needs a device.</summary>
public static class WindowVisibility
{
    public static void Hide(IntPtr window)
    {
        try { SDL3.SDL.SDL_HideWindow(window); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }
}
