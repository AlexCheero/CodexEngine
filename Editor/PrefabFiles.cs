using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Editor;

/// <summary>The prefab files as a whole: who uses whom, and changing a file's key in all that name it.</summary>
public static class PrefabFiles
{
    static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A key as typed, put right, or null when it cannot be one.</summary>
    public static string KeyOf(string typed)
    {
        var key = typed.Trim().Replace('\\', '/').Trim('/');
        return key.Length == 0 || key.Split('/').Any(p => p.Trim().Length == 0 || p.StartsWith('.') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ? null : key;
    }

    /// <summary>The prefabs whose files nest this one or are made from it.</summary>
    public static List<string> UsersOf(PrefabLibrary library, string key) =>
        library.Keys().Where(k => PrefabFile.Load(library.PathOf(k)).Nodes.Exists(n => n.Prefab == key)).ToList();

    /// <summary>The files of all scenes under some folders, with a name for each to show.</summary>
    public static List<(string Name, string Path)> SceneFiles(params IEnumerable<string> folders) =>
        folders.SelectMany(folder => SceneSource.Keys(folder).SelectMany(key =>
        {
            var at = SceneDocument.FolderOf(folder, key);
            return SceneSource.FilesOf(at).Select(file => ($"{key}/{file}", Path.Combine(at, file)));
        })).ToList();

    /// <summary>Those of some files that nest a prefab.</summary>
    public static List<string> UsersOf(List<(string Name, string Path)> files, string key) =>
        files.Where(f => PrefabFile.Load(f.Path).Nodes.Exists(n => n.Prefab == key)).Select(f => f.Name).ToList();

    /// <summary>The prefabs that change some of a prefab's entities, or hang others on them, however deep it is nested in them. The names of the <paramref name="scenes"/>' files that do come after them.</summary>
    public static (List<string> Prefabs, List<string> Scenes) ChangersOf(PrefabLibrary library, string key, IReadOnlySet<string> entities, List<(string Name, string Path)> scenes)
    {
        var files = library.Keys().ToDictionary(k => k, k => PrefabFile.Load(library.PathOf(k)));
        bool Reaches(PrefabFile file, string path)
        {
            var ids = path.Split('/');
            for (int i = 0; i + 1 < ids.Length; i++)
            {
                if (file.Nodes.Find(n => n.Id.ToString() == ids[i])?.Prefab is not { } nested) return false;
                if (nested == key && entities.Contains(ids[i + 1])) return true;
                if (!files.TryGetValue(nested, out file)) return false;
            }
            return false;
        }
        bool Changes(PrefabFile file) => file.Nodes.Exists(n => Reaches(file, n.Parent) || n.Inside.Exists(c => Reaches(file, $"{n.Id}/{c.Node}")));
        return (files.Where(f => Changes(f.Value)).Select(f => f.Key).ToList(), scenes.Where(s => Changes(PrefabFile.Load(s.Path))).Select(s => s.Name).ToList());
    }

    /// <summary>A file's text with another key for a prefab it uses. The rest of the text stays as it was written.</summary>
    public static string Renamed(string text, string old, string now)
    {
        if (text == null) return null;
        var file = PrefabFile.Parse(text);
        bool any = false;
        foreach (var n in file.Nodes) if (n.Prefab == old) { n.Prefab = now; any = true; }
        if (!any) return text;
        string wanted = file.ToText(), quoted = JsonSerializer.Serialize(now, Plain);
        var edited = Regex.Replace(text, "(\"Prefab\"\\s*:\\s*)" + Regex.Escape(JsonSerializer.Serialize(old, Plain)), m => m.Groups[1].Value + quoted);
        // (a component may have a field of that name, or the key be written with escapes: then the file is written anew)
        return PrefabFile.Parse(edited).ToText() == wanted ? edited : wanted;
    }

    /// <summary>Gives a prefab's file another key, in the files that use it too, those of scenes among them; returns how many those were. When one cannot be written all are put back.</summary>
    public static int Rename(PrefabLibrary library, string old, string now, List<(string Name, string Path)> scenes)
    {
        string from = library.PathOf(old), to = library.PathOf(now);
        var changes = new List<(string Path, string Was, string Text)>();
        foreach (string path in library.Keys().Select(library.PathOf).Concat(scenes.Select(s => s.Path)))
        {
            string was = File.ReadAllText(path), text;
            try { text = Renamed(was, old, now); }
            catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or FormatException) { throw new InvalidDataException($"nothing renamed, {path}: {e.Message}", e); }
            if (text != was) changes.Add((path, was, text));
        }
        int written = 0;
        bool copied = false, done = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            File.Copy(from, to);
            copied = true;
            foreach (var (path, _, text) in changes) { Write(path, text); written++; }
            File.Delete(from);
            done = true;
        }
        finally
        {
            if (!done)
            {
                for (int i = 0; i < written; i++) Write(changes[i].Path, changes[i].Was);
                if (copied) File.Delete(to);
            }
        }
        return changes.Count;
    }

    static void Write(string path, string text)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, path, true);
    }
}
