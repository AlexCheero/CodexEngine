using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Platform;

/// <summary>
/// Pictures as the operating system's own cursor. The system draws it at the mouse position on every display refresh, whatever
/// the game's frame: a cursor drawn into the frame trails the mouse by the frame's time plus the frames queued for the display.
/// Each picture becomes a cursor once (<see cref="Prepare"/> at load, or at its first <see cref="Show"/>) and the cursor is
/// switched only when the picture changes. A captured picture does not show it: draw the cursor into the frame there.
/// </summary>
public sealed class HardwareCursor : IDisposable
{
    private readonly Dictionary<string, IntPtr> cursors = new();
    private string current;

    /// <summary>
    /// Shows <paramref name="texture"/> (picture <paramref name="name"/>) at <paramref name="scale"/> as the system cursor, with the
    /// picture's <paramref name="hotspot"/> (in its own pixels) on the mouse position.
    /// </summary>
    /// <returns>Whether the system cursor shows the picture (false when SDL refused to make it a cursor).</returns>
    public bool Show(string name, Texture2D texture, float scale, Point hotspot)
    {
        if (name == current) return true;
        if (!cursors.TryGetValue(name, out var cursor)) cursors.Add(name, cursor = Create(texture, scale, hotspot));
        if (cursor == IntPtr.Zero || !SDL3.SDL.SDL_SetCursor(cursor)) return false;
        current = name;
        return true;
    }

    /// <summary>
    /// Makes a picture's cursor from its image file ahead of its first use. Made when first shown, it read the texture back from the GPU in
    /// the middle of a frame, which waits for all the GPU has queued.
    /// </summary>
    public void Prepare(string name, string path, float scale, Point hotspot)
    {
        if (cursors.ContainsKey(name)) return;
        byte[] bytes;
        int width, height;
        using (var file = File.OpenRead(path)) Texture2D.TextureDataFromStreamEXT(file, out width, out height, out bytes);
        cursors.Add(name, Create(MemoryMarshal.Cast<byte, Color>(bytes).ToArray(), width, height, scale, hotspot));
    }

    private static IntPtr Create(Texture2D texture, float scale, Point hotspot)
    {
        var source = new Color[texture.Width * texture.Height];
        texture.GetData(source);
        return Create(source, texture.Width, texture.Height, scale, hotspot);
    }

    /// <summary>A color cursor from the picture's pixels (straight alpha, RGBA bytes), resampled to the scale; zero when SDL refuses it.</summary>
    private static IntPtr Create(Color[] source, int width, int height, float scale, Point hotspot)
    {
        int w = Math.Max(1, (int)(width * scale)), h = Math.Max(1, (int)(height * scale));
        var pixels = source;
        if (w != width || h != height)
        {
            // Nearest-neighbour resample (a one-time conversion per picture).
            pixels = new Color[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    pixels[y * w + x] = source[Math.Min(height - 1, y * height / h) * width + Math.Min(width - 1, x * width / w)];
        }
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            // Color is R, G, B, A bytes in memory: SDL's ABGR8888 (RGBA32) on a little-endian machine.
            var surface = SDL3.SDL.SDL_CreateSurfaceFrom(w, h, SDL3.SDL.SDL_PixelFormat.SDL_PIXELFORMAT_ABGR8888, pin.AddrOfPinnedObject(), w * 4);
            if (surface == IntPtr.Zero) return IntPtr.Zero;
            // The hotspot scales with the picture and stays inside it (SDL refuses one outside).
            int hx = Math.Clamp((int)(hotspot.X * scale), 0, w - 1), hy = Math.Clamp((int)(hotspot.Y * scale), 0, h - 1);
            var cursor = SDL3.SDL.SDL_CreateColorCursor(surface, hx, hy);   // SDL copies the pixels
            SDL3.SDL.SDL_DestroySurface(surface);
            return cursor;
        }
        finally { pin.Free(); }
    }

    public void Dispose()
    {
        SDL3.SDL.SDL_SetCursor(SDL3.SDL.SDL_GetDefaultCursor());
        foreach (var cursor in cursors.Values) if (cursor != IntPtr.Zero) SDL3.SDL.SDL_DestroyCursor(cursor);
        cursors.Clear();
        current = null;
    }
}
