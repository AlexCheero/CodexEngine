using CodexECS;

namespace CodexEngine.Runtime.Content;

/// <summary>
/// Files that changed under some folders, each told once it has been left alone for a moment, so that one being written, or written
/// twice, is told once and whole. The system's notices come in on its threads; <see cref="Poll"/> hands them over on the caller's.
/// </summary>
public sealed class FolderWatch : IDisposable
{
    readonly List<FileSystemWatcher> watchers = new();
    readonly Dictionary<string, long> waiting = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> ready = new();
    readonly int quiet;
    volatile bool any;

    /// <param name="quiet">Milliseconds without a further change before a file is told.</param>
    public FolderWatch(IEnumerable<string> folders, int quiet = 300)
    {
        this.quiet = quiet;
        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            string root = Path.GetFullPath(folder);
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true, InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Changed += (_, e) => Note(e.FullPath);
            watcher.Created += (_, e) => Note(e.FullPath);
            watcher.Deleted += (_, e) => Note(e.FullPath);
            watcher.Renamed += (_, e) => { Note(e.OldFullPath); Note(e.FullPath); };
            // (too many at once for its buffer: which ones is lost, so the folder itself is told)
            watcher.Error += (_, _) => Note(root);
            watcher.EnableRaisingEvents = true;
            watchers.Add(watcher);
        }
    }

    void Note(string path)
    {
        lock (waiting) { waiting[path] = Environment.TickCount64; any = true; }
    }

    /// <summary>
    /// Adds the paths that changed and are quiet now to <paramref name="changed"/>: files, folders, and a watched folder itself when
    /// anything under it may have. False when there are none; asking then costs nothing.
    /// </summary>
    public bool Poll(List<string> changed)
    {
        if (!any) return false;
        lock (waiting)
        {
            long now = Environment.TickCount64;
            ready.Clear();
            foreach (var (path, at) in waiting) if (now - at >= quiet) ready.Add(path);
            foreach (string path in ready) waiting.Remove(path);
            any = waiting.Count > 0;
            changed.AddRange(ready);
            return ready.Count > 0;
        }
    }

    public void Dispose() { foreach (var watcher in watchers) watcher.Dispose(); }
}

/// <summary>
/// Tells a game in development that files of its content changed, an import having written them anew: a service with an event, asked
/// by <see cref="AssetWatchSystem"/> or by the game's own loop. A released game makes none.
/// </summary>
public sealed class AssetWatch : IDisposable
{
    readonly FolderWatch watch;
    readonly string root;
    readonly List<string> changed = new();

    /// <summary>A file's path from the content folder, with slashes, as components name it; empty text: any of them may have. On the thread that polls.</summary>
    public event Action<string> AssetChanged;

    public AssetWatch(string content) => watch = new FolderWatch([root = Path.GetFullPath(content)]);

    /// <summary>Raises the event for what changed since the last time.</summary>
    public void Poll()
    {
        if (!watch.Poll(changed)) return;
        foreach (string path in changed)
        {
            string name = Path.GetRelativePath(root, path).Replace('\\', '/');
            AssetChanged?.Invoke(name == "." ? "" : name);
        }
        changed.Clear();
    }

    public void Dispose() => watch.Dispose();
}

/// <summary>Asks the world's <see cref="AssetWatch"/> each frame, where there is one.</summary>
[System(ESystemCategory.Update)]
public sealed class AssetWatchSystem : EcsSystem
{
    readonly AssetWatch watch;
    public AssetWatchSystem(EcsWorld world) => world.TryService(out watch);
    public override void Tick(EcsWorld world) => watch?.Poll();
}
