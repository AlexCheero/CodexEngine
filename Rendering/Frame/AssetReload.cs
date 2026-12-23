using CodexEngine.Runtime.Entities;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// Shows changed content in a running game's stock frame. In development:
/// <code>
/// var watch = new AssetWatch(contentFolder);
/// watch.AssetChanged += path => AssetReload.Apply(frame, path);
/// world.SetService(watch);      // and AssetWatchSystem in the pipeline
/// </code>
/// </summary>
public static class AssetReload
{
    /// <summary>Lets the frame draw a changed .brm or .btex anew, and with <see cref="FrameContext.Materials"/> a material, its effect and what names it; false for another kind of file, which is the game's to read again. On the thread that draws, between frames.</summary>
    /// <param name="path">From the content folder; empty: everything may have changed.</param>
    public static bool Apply(FrameContext frame, string path)
    {
        bool materials = frame.Materials?.Reload(path) == true;
        if (path.Length == 0) { frame.Library?.Clear(); return true; }
        if (path.EndsWith(".brm", StringComparison.OrdinalIgnoreCase)) { frame.Library?.Forget(Symbol.Of(path)); return true; }
        if (!path.EndsWith(".btex", StringComparison.OrdinalIgnoreCase)) return materials;
        try { if (frame.Meshes.RefreshTexture(path)) return true; }
        catch (Exception e) when (e is IOException or InvalidDataException) { Console.WriteLine($"assets: {path}: {e.Message}"); return true; }
        // (of another shape than before: the meshes hold the old one)
        frame.Library?.Clear();
        frame.Meshes.ForgetTexture(path);
        return true;
    }
}
