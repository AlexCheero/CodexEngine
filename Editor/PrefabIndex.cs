namespace CodexEngine.Editor;

/// <summary>
/// A project's prefabs by folder, for the palette: the lines of the tree that show, and what a search and a chosen folder leave.
/// Worked out when one of these changes and kept, so a frame over thousands of prefabs only reads the few lines in sight.
/// </summary>
public sealed class PrefabIndex
{
    /// <summary>A line of the tree: a folder, or with <paramref name="Key"/> a prefab in it.</summary>
    /// <param name="Count">How many prefabs are left below the folder.</param>
    public readonly record struct Line(string Folder, string Key, string Name, int Depth, int Count, bool Branches, bool Open);

    sealed class Folder
    {
        public string Path = "", Name = "";
        public int Count;
        public readonly SortedDictionary<string, Folder> Inside = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Keys = new();
    }

    readonly string[] keys;
    readonly HashSet<string> all;
    readonly HashSet<string> open;
    readonly List<Line> lines = new();
    readonly List<string> found = new();
    string search = "", at = "";
    bool files = true, stale = true;

    /// <param name="open">The folders that are open at first.</param>
    public PrefabIndex(IEnumerable<string> keys, IEnumerable<string> open = null)
    {
        this.keys = keys.Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        all = new(this.keys, StringComparer.Ordinal);
        this.open = new(open ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public int Count => keys.Length;
    public bool Has(string key) => all.Contains(key);
    public IReadOnlyCollection<string> Opened => open;

    /// <summary>Words a key has to have all of, in any order. With some, every folder left shows open.</summary>
    public string Search { get => search; set { if (search != value) { search = value; stale = true; } } }
    /// <summary>The folder looked into: <see cref="Found"/> is what is below it. "": all.</summary>
    public string At { get => at; set { if (at != value) { at = value; stale = true; } } }
    /// <summary>The tree's lines have the prefabs too, not only the folders.</summary>
    public bool Files { get => files; set { if (files != value) { files = value; stale = true; } } }

    public void Toggle(string folder) { if (!open.Remove(folder)) open.Add(folder); stale = true; }

    public IReadOnlyList<Line> Lines { get { Refresh(); return lines; } }
    /// <summary>The prefabs below <see cref="At"/> that the search leaves.</summary>
    public IReadOnlyList<string> Found { get { Refresh(); return found; } }

    /// <summary>Whether a key has all the words.</summary>
    public static bool Fits(string key, string[] words)
    {
        foreach (string word in words) if (!key.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    void Refresh()
    {
        if (!stale) return;
        stale = false;
        lines.Clear(); found.Clear();
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string under = at + "/";
        var top = new Folder();
        foreach (string key in keys)
        {
            if (!Fits(key, words)) continue;
            if (at.Length == 0 || key.StartsWith(under, StringComparison.OrdinalIgnoreCase)) found.Add(key);
            var to = top;
            to.Count++;
            for (int cut = key.IndexOf('/'), from = 0; cut >= 0; from = cut + 1, cut = key.IndexOf('/', from))
            {
                string name = key[from..cut];
                if (!to.Inside.TryGetValue(name, out var next)) to.Inside[name] = next = new Folder { Path = key[..cut], Name = name };
                to = next;
                to.Count++;
            }
            to.Keys.Add(key);
        }
        foreach (var folder in top.Inside.Values) Add(folder, 0);
        if (files) foreach (string key in top.Keys) lines.Add(new("", key, key, 0, 0, false, false));

        void Add(Folder folder, int depth)
        {
            bool shown = words.Length > 0 || open.Contains(folder.Path);
            lines.Add(new(folder.Path, null, folder.Name, depth, folder.Count, folder.Inside.Count > 0 || files, shown));
            if (!shown) return;
            foreach (var inner in folder.Inside.Values) Add(inner, depth + 1);
            if (files) foreach (string key in folder.Keys) lines.Add(new(folder.Path, key, key[(key.LastIndexOf('/') + 1)..], depth + 1, 0, false, false));
        }
    }
}
