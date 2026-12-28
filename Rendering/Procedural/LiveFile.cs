using System.Text.Json;

namespace CodexEngine.Rendering.Procedural;

/// <summary>
/// A file of numbers that a running program follows: read at the start, and again when somebody saves it (<see cref="Watch"/>,
/// <see cref="Poll"/>). A file that cannot be read leaves what was there and says so.
/// </summary>
/// <param name="name">What the lines said begin with.</param>
/// <param name="read">Reads the file at a path.</param>
/// <param name="take">Puts what was read in use.</param>
public sealed class LiveFile<T>(string name, Func<string, T> read, Action<T> take) where T : class
{
    FileSystemWatcher watcher;
    string watched;
    volatile bool dirty;

    /// <summary>Where the lines go that say a file was read again, or was not.</summary>
    public Action<string> Say = Console.WriteLine;

    static bool Wrong(Exception e) => e is JsonException or InvalidOperationException or KeyNotFoundException;

    /// <summary>Takes the file, if there is one.</summary>
    public void Load(string path)
    {
        if (!File.Exists(path)) return;
        try { take(read(path)); }
        catch (Exception e) when (e is IOException || Wrong(e)) { Say($"{name}: {path} not read ({e.Message}); the defaults kept"); }
    }

    /// <summary>From now on a save of the file is taken at the next <see cref="Poll"/>. A path named before is let go.</summary>
    public void Watch(string path)
    {
        watcher?.Dispose();
        watcher = null; dirty = false;
        watched = path;
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!Directory.Exists(folder)) return;
        watcher = new FileSystemWatcher(folder, Path.GetFileName(path)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
        watcher.Changed += (_, _) => dirty = true;
        watcher.Created += (_, _) => dirty = true;
        watcher.Renamed += (_, _) => dirty = true;
        watcher.EnableRaisingEvents = true;
    }

    /// <summary>Once a frame: true when the file was saved and taken. One still being written is tried again the next time.</summary>
    public bool Poll()
    {
        if (!dirty) return false;
        // (cleared first: a save during the read is taken the next time)
        dirty = false;
        try
        {
            var value = read(watched);
            take(value);
            Say($"{name}: {watched} read again");
            return true;
        }
        catch (IOException) { dirty = true; return false; }
        catch (Exception e) when (Wrong(e))
        {
            Say($"{name}: {watched} not read ({e.Message}); the numbers before kept");
            return false;
        }
    }
}
