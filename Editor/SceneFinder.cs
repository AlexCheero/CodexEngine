using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Editor;

/// <summary>One of a scene's own entities that was looked for.</summary>
/// <param name="File">The file it is in, under the scene's folder.</param>
public sealed record SceneHit(string Path, string Title, string Prefab, string File);

/// <summary>
/// Looks for entities in a scene's files, which are read and not loaded: those far from the view are found too. What comes
/// with a nested prefab counts as the one that nests it.
/// </summary>
public sealed class SceneFinder
{
    readonly PrefabLibrary prefabs;
    /// <summary>What a prefab brings with it: its root's name, and the components on any of its entities, those inside marked by it.</summary>
    readonly Dictionary<string, (string Name, HashSet<string> OnRoot, HashSet<string> Inside)> known = new(StringComparer.Ordinal);

    public SceneFinder(PrefabLibrary prefabs) => this.prefabs = prefabs;

    /// <summary>The files as texts: what is loaded as it is now, with what is not saved, and the rest of the folder as a way to read them.</summary>
    /// <param name="words">In the name or the prefab's key, or the id; empty for any.</param>
    /// <param name="component">A component's name, or null for any.</param>
    public List<SceneHit> Find(IEnumerable<(string File, Func<string> Text)> files, string words, string component, CancellationToken cancel = default)
    {
        var found = new List<SceneHit>();
        foreach (var (name, read) in files)
        {
            cancel.ThrowIfCancellationRequested();
            if (read() is not { } text) continue;
            PrefabFile file;
            try { file = PrefabFile.Parse(text); }
            // (one that cannot be read says so when it is loaded)
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or InvalidOperationException or FormatException) { continue; }
            foreach (var node in file.Nodes)
            {
                var (its, onRoot, inside) = node.Prefab == null ? (null, null, null) : Of(node.Prefab);
                if (component != null && !(node.Components.ContainsKey(component) || onRoot?.Contains(component) == true && !node.Removed.Contains(component) || inside?.Contains(component) == true
                    || node.Inside.Exists(c => c.Components.ContainsKey(component)))) continue;
                string id = node.Id.ToString(), title = node.Components.GetValueOrDefault(nameof(Name))?["Value"]?.GetValue<string>() ?? its ?? "entity " + id;
                if (words.Length > 0 && id != words && !title.Contains(words, StringComparison.OrdinalIgnoreCase) && node.Prefab?.Contains(words, StringComparison.OrdinalIgnoreCase) != true) continue;
                found.Add(new(id, title, node.Prefab, name));
            }
        }
        return found;
    }

    (string, HashSet<string>, HashSet<string>) Of(string prefab)
    {
        if (known.TryGetValue(prefab, out var has)) return has;
        has = (null, new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        try
        {
            var parts = prefabs.Resolve(PrefabFile.Load(prefabs.PathOf(prefab)), prefab);
            has.Item1 = parts[0].Components.GetValueOrDefault(nameof(Name))?["Value"]?.GetValue<string>();
            for (int i = 0; i < parts.Count; i++) (i == 0 ? has.Item2 : has.Item3).UnionWith(parts[i].Components.Keys);
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { }
        return known[prefab] = has;
    }
}

public sealed partial class SceneDocument
{
    /// <summary>Looks through all the scene's files on another thread: the loaded ones as they are here.</summary>
    public Task<List<SceneHit>> Find(string words, string component, CancellationToken cancel = default)
    {
        Settle();
        var files = new List<(string, Func<string>)>();
        foreach (var (part, text) in current) files.Add((part, () => text));
        foreach (var (x, z) in source.Cells)
            foreach (string file in source.FilesIn(x, z))
            {
                string path = Path.Combine(folder, file);
                if (!current.ContainsKey(file)) files.Add((file, () => File.Exists(path) ? File.ReadAllText(path) : null));
            }
        var finder = new SceneFinder(project.Prefabs);
        return Task.Run(() => finder.Find(files, words, component, cancel), cancel);
    }

    /// <summary>Selects what was found, and loads the cells it is in.</summary>
    public void Select(IReadOnlyList<SceneHit> hits)
    {
        foreach (string file in hits.Select(h => h.File).Distinct().ToArray()) Load(file);
        Select(hits.Select(h => PathHere(h.Path)).ToArray());
    }
}
