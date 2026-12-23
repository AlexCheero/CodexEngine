using System.Text.Json;
using System.Text.Json.Nodes;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Editor;

/// <summary>An open material: what is edited, whole with what its parents give, and the steps back and forward (each the file's text).</summary>
public sealed class MaterialDocument
{
    /// <summary>The file, from the content folder.</summary>
    public readonly string Name;
    public readonly string Path;
    /// <summary>With its parents' values; <see cref="Touch"/> after a change.</summary>
    public MaterialFile File { get; private set; }
    /// <summary>The parent, whole; null without one.</summary>
    public MaterialFile Parent { get; private set; }

    readonly Func<string, string> read;
    readonly List<string> undo = new(), redo = new();
    string now, saved;
    HashSet<string> changed;
    bool touched;

    /// <param name="read">The text of another material as the editor has it, by its file from the content folder.</param>
    /// <param name="text">What it holds in place of its file's contents (changes left unsaved, a copy); null: the file's, or a new material with no file.</param>
    public MaterialDocument(string content, string name, Func<string, string> read, string text = null)
    {
        Name = name; this.read = read;
        Path = System.IO.Path.Combine(content, name);
        if (System.IO.File.Exists(Path)) { Take(System.IO.File.ReadAllText(Path)); saved = now; }
        if (text != null || saved == null) Take(text ?? new MaterialFile { Name = System.IO.Path.GetFileName(name)[..^MaterialFile.Extension.Length], Roughness = .6f }.ToText());
    }

    void Take(string text)
    {
        var whole = MaterialFile.Whole(Name, text, read);
        Parent = whole.Parent.Length > 0 ? MaterialFile.Whole(whole.Parent, read) : null;
        File = whole;
        now = whole.ToText(Parent);
        touched = false; changed = null;
    }

    public bool Dirty => touched || now != saved;
    public bool CanUndo => undo.Count > 0 || touched;
    public bool CanRedo => redo.Count > 0;

    /// <summary>The fields that differ from the parent's, or from a new material's without one.</summary>
    public HashSet<string> Changed => changed ??= File.Changed(Parent);

    /// <summary>Something in <see cref="File"/> was changed.</summary>
    public void Touch() { touched = true; changed = null; }

    /// <summary>Ends a change: what was touched since the last time is one step back.</summary>
    public void Settle()
    {
        if (!touched) return;
        touched = false;
        Step(File.ToText(Parent));
    }

    void Step(string text)
    {
        if (text == now) return;
        undo.Add(now);
        redo.Clear();
        now = text;
    }

    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);

    void Step(List<string> from, List<string> to)
    {
        Settle();
        if (from.Count == 0) return;
        string text = from[^1], was = now;
        Take(text);
        from.RemoveAt(from.Count - 1);
        to.Add(was);
    }

    /// <summary>Changes the text itself, as a step of its own; one that cannot be read throws and changes nothing.</summary>
    void Edit(Action<JsonObject> what)
    {
        Settle();
        string was = now;
        var fields = JsonNode.Parse(now).AsObject();
        what(fields);
        Take(ComponentJson.Text(fields));
        if (now == was) return;
        undo.Add(was);
        redo.Clear();
    }

    /// <summary>A field as the parent has it, or as in a new material.</summary>
    public void Reset(string field) => Edit(fields => fields.Remove(field));

    /// <summary>One value of the material's own effect likewise.</summary>
    public void ResetParameter(string name) => Edit(fields => (fields[nameof(MaterialFile.Parameters)] as JsonObject)?.Remove(name));

    /// <summary>Makes it from another material, or from none (empty). What differs from the old parent stays, the rest is the new one's.</summary>
    public void SetParent(string name) => Edit(fields => { if (name.Length == 0) fields.Remove(nameof(MaterialFile.Parent)); else fields[nameof(MaterialFile.Parent)] = name; });

    /// <summary>A parent changed: what comes from it is taken anew.</summary>
    public void Refresh() { Settle(); Take(now); }

    public void Save()
    {
        Settle();
        PrefabFile.SaveText(Path, now);
        saved = now;
    }

    /// <summary>The file's contents again; undo brings back what was there.</summary>
    public void Reload()
    {
        if (!System.IO.File.Exists(Path)) throw new FileNotFoundException($"{Name} was never saved");
        Settle();
        string was = now;
        Take(System.IO.File.ReadAllText(Path));
        if (now != was) { undo.Add(was); redo.Clear(); }
        saved = now;
    }

    /// <summary>The material as text when it differs from its file, else null.</summary>
    public string Pending() { Settle(); return now != saved ? now : null; }
    /// <summary>The text as it is at this moment, a change not ended yet with it.</summary>
    public string Text => touched ? File.ToText(Parent) : now;
}

/// <summary>What names a material: found by its file's name in the texts of the content folder and the scenes.</summary>
public static class MaterialUsers
{
    /// <summary>The files that name it, from the project's folder.</summary>
    public static List<string> Of(EditorProject project, string name)
    {
        string quoted = JsonSerializer.Serialize(name, AssetJson.Options), own = Path.GetFullPath(Path.Combine(project.Content, name));
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] endings = [MaterialFile.Extension, ModelFile.Extension, MeshMaterials.Extension, PrefabFile.Extension];
        void Look(string folder, Func<string, bool> wanted)
        {
            if (!Directory.Exists(folder)) return;
            foreach (string file in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories))
            {
                if (!wanted(file) || Path.GetFullPath(file).Equals(own, StringComparison.OrdinalIgnoreCase)) continue;
                try { if (File.ReadAllText(file).Contains(quoted, StringComparison.OrdinalIgnoreCase)) found.Add(Path.GetRelativePath(project.Root, file).Replace('\\', '/')); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("editor: " + e.Message); }
            }
        }
        Look(project.Content, file => Array.Exists(endings, e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase)));
        Look(project.Prefabs.Folder, _ => true);
        Look(project.Scenes, _ => true);
        return found.ToList();
    }
}
