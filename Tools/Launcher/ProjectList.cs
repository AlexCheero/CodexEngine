using System.Text.Json;
using CodexEngine.Tools;

namespace CodexEngine.Launcher;

/// <param name="Root">The project's folder.</param>
/// <param name="Opened">When it was last opened from here, or null.</param>
/// <param name="Own">It was added here; else it is there because "codex games" lists it.</param>
public sealed record ListedProject(string Root, DateTime? Opened, bool Own);

/// <summary>
/// The projects the launcher shows: those added in it, kept in a file of this user's, and the games of <see cref="Workspace"/>, which it only
/// reads. Every call reads the files, so two launchers do not undo each other's changes.
/// </summary>
/// <param name="path">The file of those added.</param>
/// <param name="engine">The engine checkout whose workspace is looked for, or null.</param>
public sealed class ProjectList(string path, string engine)
{
    sealed class FileJson
    {
        public sealed class One { public string Folder { get; set; } public DateTime? Opened { get; set; } }
        public List<One> Projects { get; set; } = [];
    }

    public static string DefaultFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexEngine", "projects.json");

    /// <summary>The one opened last first, then by name.</summary>
    public ListedProject[] All()
    {
        var own = Read().Projects.Select(p => new ListedProject(p.Folder, p.Opened, true)).ToList();
        foreach (string game in (engine == null ? null : Workspace.Find(engine))?.Games ?? [])
            if (!own.Any(p => Workspace.Same(p.Root, game))) own.Add(new(game, null, false));
        return [.. own.OrderByDescending(p => p.Opened ?? DateTime.MinValue).ThenBy(p => Path.GetFileName(p.Root), StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Puts the project a folder lies in on the list.</summary>
    /// <returns>The project's own folder.</returns>
    public string Add(string folder)
    {
        string root = GameFolder.Above(folder) ?? throw new InvalidDataException($"{folder} has no {GameFolder.FileName}, nor has a folder above it: choose the game's own folder, or write that file first (Docs/Editor.md, \"To set a game up\")");
        root = GameFolder.Load(root).Root;
        Change(root, _ => { });
        return root;
    }

    /// <summary>It is opened now: the first on the list from here on.</summary>
    public void Opened(string root) => Change(root, p => p.Opened = DateTime.UtcNow);

    /// <summary>Takes it off the list; its folder stays.</summary>
    public void Remove(string root)
    {
        var file = Read();
        if (file.Projects.RemoveAll(p => Workspace.Same(p.Folder, root)) > 0) Save(file);
    }

    void Change(string root, Action<FileJson.One> change)
    {
        var file = Read();
        var one = file.Projects.Find(p => Workspace.Same(p.Folder, root));
        if (one == null) file.Projects.Add(one = new() { Folder = root });
        change(one);
        Save(file);
    }

    FileJson Read()
    {
        if (!File.Exists(path)) return new();
        try
        {
            var file = JsonSerializer.Deserialize<FileJson>(File.ReadAllText(path)) ?? new();
            file.Projects ??= [];
            file.Projects.RemoveAll(p => string.IsNullOrEmpty(p?.Folder));
            return file;
        }
        // (not taken for an empty list: the next change would write over it)
        catch (JsonException e) { throw new InvalidDataException($"{path}: {e.Message} Repair or delete it", e); }
    }

    void Save(FileJson file) => Shell.Write(path, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }) + "\n");
}
