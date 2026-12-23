using CodexECS;

namespace CodexEngine.Editor;

/// <summary>Where something dragged is let go at an entry.</summary>
public enum PipelineDrop { Before, Into, After }

/// <summary>
/// An open *.pipeline.json: its entries, what is selected, its file, and the steps back and forward (each the selection and
/// the whole file's text). A change that would leave a pipeline that cannot be read or built is refused: the methods that
/// change it return why, or null when it is done.
/// </summary>
public sealed class PipelineDocument
{
    public const string Ending = ".pipeline.json";
    const int MostSteps = 300;

    readonly List<PipelineEntry> selection = new();
    readonly List<(string[] Selection, string Text)> undo = new(), redo = new();
    string current, saved, onDisk;
    int settled;

    public readonly string Key, FilePath;
    public PipelineAsset Asset { get; private set; }
    /// <summary>Counts every change. The entries may be other objects after one.</summary>
    public int Revision { get; private set; }
    /// <summary>The selected entries in the order they were picked.</summary>
    public IReadOnlyList<PipelineEntry> Selection => selection;
    /// <summary>The one picked last, or null.</summary>
    public PipelineEntry Selected => selection.Count > 0 ? selection[^1] : null;

    public static string PathOf(string folder, string key) => Path.Combine(folder, key.Replace('/', Path.DirectorySeparatorChar) + Ending);

    /// <param name="unsaved">What it holds in place of its file's contents (changes left unsaved), or null.</param>
    public PipelineDocument(string folder, string key, string unsaved = null)
    {
        Key = key;
        FilePath = Path.GetFullPath(PathOf(folder, key));
        onDisk = Disk();
        Asset = PipelineAsset.Parse(onDisk ?? "{}", FilePath);
        current = Asset.ToJson();
        // (a new pipeline has no file yet: there is something to save)
        saved = onDisk == null ? null : current;
        if (unsaved == null) return;
        Asset = PipelineAsset.Parse(unsaved, FilePath);
        Revision++;
        Settle();
    }

    string Disk() => File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;

    // ---------------------------------------------------------------- places and the selection
    /// <summary>Where an entry stands: its list, its index there and the group that has the list (null: the category).</summary>
    public readonly record struct Spot(ESystemCategory Category, List<PipelineEntry> List, int Index, PipelineEntry Parent);

    /// <summary>Null when the entry is not in this file (one of an included pipeline, say).</summary>
    public Spot? Find(PipelineEntry entry)
    {
        Spot? In(ESystemCategory category, List<PipelineEntry> list, PipelineEntry parent)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], entry)) return new Spot(category, list, i, parent);
                if (list[i].Children != null && In(category, list[i].Children, list[i]) is { } below) return below;
            }
            return null;
        }
        foreach (var category in SystemCatalog.Categories) if (In(category, Asset[category], null) is { } found) return found;
        return null;
    }

    static bool Holds(PipelineEntry entry, PipelineEntry wanted) =>
        ReferenceEquals(entry, wanted) || entry.Children != null && entry.Children.Exists(child => Holds(child, wanted));

    public bool Has(PipelineEntry entry) => selection.Contains(entry);

    /// <summary>It alone; null: nothing.</summary>
    public void Select(PipelineEntry entry)
    {
        selection.Clear();
        if (entry != null) selection.Add(entry);
    }

    /// <summary>One more, or one less.</summary>
    public void Pick(PipelineEntry entry)
    {
        if (!selection.Remove(entry)) selection.Add(entry);
    }

    /// <summary>The selected entries that are not below another selected one, from top to bottom.</summary>
    public List<PipelineEntry> Tops()
    {
        var tops = new List<PipelineEntry>();
        void In(List<PipelineEntry> list)
        {
            foreach (var entry in list)
                if (selection.Contains(entry)) tops.Add(entry);
                else if (entry.Children != null) In(entry.Children);
        }
        foreach (var category in SystemCatalog.Categories) In(Asset[category]);
        return tops;
    }

    /// <summary>The selection as places, which outlive the entries: "FixedUpdate/2/0".</summary>
    string[] Places() => selection.Select(entry =>
    {
        var place = "";
        for (var at = Find(entry); at != null; at = at.Value.Parent == null ? null : Find(at.Value.Parent))
        {
            place = "/" + at.Value.Index + place;
            if (at.Value.Parent == null) place = at.Value.Category + place;
        }
        return place;
    }).ToArray();

    void SelectPlaces(string[] places)
    {
        selection.Clear();
        foreach (var place in places)
        {
            var steps = place.Split('/');
            if (!Enum.TryParse<ESystemCategory>(steps[0], out var category)) continue;
            var list = Asset[category];
            PipelineEntry found = null;
            foreach (var step in steps[1..])
            {
                found = int.Parse(step) is var i && list != null && i < list.Count ? list[i] : null;
                list = found?.Children;
            }
            if (found != null) selection.Add(found);
        }
    }

    // ---------------------------------------------------------------- changes
    /// <summary>Makes a change and takes it back when it returns a reason or leaves something that cannot be read or built.</summary>
    string Change(Func<string> change)
    {
        var (text, places, was) = (Asset.ToJson(), Places(), Wrong());
        var why = change();
        if (why == null)
        {
            try { PipelineAsset.Parse(Asset.ToJson()); }
            catch (InvalidDataException e) { why = e.Message; }
            // (one that could not be built before, its included file gone say, can still be worked on)
            if (was == null) why ??= Wrong();
        }
        Revision++;
        if (why == null) return null;
        Asset = PipelineAsset.Parse(text, FilePath);
        SelectPlaces(places);
        return why;
    }

    /// <summary>Why it could not be built as far as its lists go, or null: an included file, a system twice in a category.</summary>
    string Wrong()
    {
        var leaves = new List<PipelineLeaf>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var category in SystemCatalog.Categories)
        {
            leaves.Clear(); seen.Clear();
            try { Asset.Flatten(category, leaves); }
            catch (InvalidOperationException e) { return e.Message; }
            foreach (var leaf in leaves) if (!seen.Add(leaf.Entry.Name) && leaf.Entry.Name != typeof(SyncPointSystem).FullName) return $"{leaf.Entry.Name} would stand twice in {category}";
        }
        return null;
    }

    /// <summary>Where something new goes in a category: after the selected entry, at the end of a selected group; else at the category's end.</summary>
    (List<PipelineEntry> List, int Index) PointIn(ESystemCategory category)
    {
        if (Selected is not { } entry || Find(entry) is not { } at || at.Category != category) return (Asset[category], Asset[category].Count);
        return entry.Children != null ? (entry.Children, entry.Children.Count) : (at.List, at.Index + 1);
    }

    string Insert(ESystemCategory category, PipelineEntry entry) => Change(() =>
    {
        var (list, index) = PointIn(category);
        list.Insert(index, entry);
        Select(entry);
        return null;
    });

    public string AddSystem(ESystemCategory category, string name) => Insert(category, new PipelineEntry { Name = name });
    public string AddGroup(ESystemCategory category, string name) => Insert(category, new PipelineEntry { Group = name, Children = new() });
    /// <summary>A group whose entries are another file's: its key as seen from this file's folder.</summary>
    public string AddInclude(ESystemCategory category, string name, string include) => Insert(category, new PipelineEntry { Group = name, Include = include });

    /// <summary>The selected entries when they stand next to each other in one list; null when they do not.</summary>
    (List<PipelineEntry> Entries, Spot At)? Run()
    {
        var tops = Tops();
        if (tops.Count == 0 || Find(tops[0]) is not { } first) return null;
        for (int i = 1; i < tops.Count; i++)
            if (first.Index + i >= first.List.Count || !ReferenceEquals(first.List[first.Index + i], tops[i])) return null;
        return (tops, first);
    }

    const string NotARun = "select entries that stand next to each other in one list";

    /// <summary>The selected entries become a group in their place.</summary>
    public string GroupSelected(string name) => Change(() =>
    {
        if (Run() is not var (entries, at)) return NotARun;
        var group = new PipelineEntry { Group = name, Children = entries };
        at.List.RemoveRange(at.Index, entries.Count);
        at.List.Insert(at.Index, group);
        Select(group);
        return null;
    });

    /// <summary>The selected groups are replaced by what is in them. What a group's flags did to its entries they say themselves then.</summary>
    public string Ungroup() => Change(() =>
    {
        var groups = Tops();
        if (groups.Count == 0 || groups.Exists(g => g.Group == null)) return "select a group";
        if (groups.Exists(g => g.Include != null)) return "its entries are another file's: take the group out, or open that file";
        selection.Clear();
        foreach (var group in groups)
        {
            var at = Find(group).Value;
            foreach (var child in group.Children)
            {
                child.Active &= group.Active;
                child.NonPausable |= group.NonPausable;
            }
            at.List.RemoveAt(at.Index);
            at.List.InsertRange(at.Index, group.Children);
            selection.AddRange(group.Children);
        }
        return null;
    });

    public string Rename(string name) => Change(() =>
    {
        if (selection.Count != 1 || Selected.Group == null) return "select one group";
        Selected.Group = name;
        return null;
    });

    public string Delete() => Change(() =>
    {
        var tops = Tops();
        if (tops.Count == 0) return "nothing is selected";
        var last = Find(tops[^1]).Value;
        int next = last.Index - tops.Count(t => Find(t).Value.List == last.List) + 1;
        foreach (var entry in tops) { var at = Find(entry).Value; at.List.RemoveAt(at.Index); }
        // Then the one that took its place is selected, or the one before, or the group it was in.
        Select(last.List.Count > 0 ? last.List[Math.Min(next, last.List.Count - 1)] : last.Parent);
        return null;
    });

    /// <summary>The selected entries one place up (-1) or down (1) their list; from its end, out of the group they are in.</summary>
    public string Move(int by) => Change(() =>
    {
        if (Run() is not var (entries, at)) return selection.Count == 0 ? "nothing is selected" : NotARun;
        int beside = by < 0 ? at.Index - 1 : at.Index + entries.Count;
        if (beside >= 0 && beside < at.List.Count)
        {
            var other = at.List[beside];
            at.List.RemoveAt(beside);
            at.List.Insert(by < 0 ? at.Index - 1 + entries.Count : at.Index, other);
            return null;
        }
        if (at.Parent == null) return by < 0 ? "it ticks first already" : "it ticks last already";
        at.List.RemoveRange(at.Index, entries.Count);
        var up = Find(at.Parent).Value;
        up.List.InsertRange(by < 0 ? up.Index : up.Index + 1, entries);
        return null;
    });

    /// <summary>The selected entries go beside an entry of this file, or to the end of a group of it.</summary>
    public string MoveTo(PipelineEntry target, PipelineDrop where) => Change(() =>
    {
        var tops = Tops();
        if (tops.Count == 0) return "nothing is selected";
        if (Find(target) == null) return "that is another file's: open it to change it";
        if (tops.Exists(top => Holds(top, target))) return "nothing can stand inside or beside itself";
        if (where == PipelineDrop.Into && target.Children == null) return target.Include != null ? "its entries are another file's" : "only a group has entries";
        foreach (var entry in tops) { var at = Find(entry).Value; at.List.RemoveAt(at.Index); }
        var to = Find(target).Value;
        if (where == PipelineDrop.Into) target.Children.AddRange(tops);
        else to.List.InsertRange(where == PipelineDrop.Before ? to.Index : to.Index + 1, tops);
        return null;
    });

    /// <summary>The selected entries go to the end of a category.</summary>
    public string MoveTo(ESystemCategory category) => Change(() =>
    {
        var tops = Tops();
        if (tops.Count == 0) return "nothing is selected";
        foreach (var entry in tops) { var at = Find(entry).Value; at.List.RemoveAt(at.Index); }
        Asset[category].AddRange(tops);
        return null;
    });

    public string SetActive(bool on) => Change(() => { foreach (var entry in selection) entry.Active = on; return null; });
    /// <summary>Of the selected groups: what could run on other threads runs on the calling one (PipelineEntry.Sequential).</summary>
    public string SetSequential(bool on) => Change(() => { foreach (var entry in selection) if (entry.Group != null) entry.Sequential = on; return null; });
    public string SetNonPausable(bool on) => Change(() => { foreach (var entry in selection) entry.NonPausable = on; return null; });

    // ---------------------------------------------------------------- undo and the file
    public bool Dirty => current != saved || Revision != settled && Asset.ToJson() != saved;
    public bool CanUndo => undo.Count > 0 || Revision != settled;
    public bool CanRedo => redo.Count > 0;

    // The selection a step back returns to: the one there was before the change.
    string[] before = [];

    /// <summary>Ends a change: what was done since the last time is one step back.</summary>
    public void Settle()
    {
        if (Revision == settled) { before = Places(); return; }
        settled = Revision;
        var now = Asset.ToJson();
        if (now != current)
        {
            undo.Add((before, current));
            if (undo.Count > MostSteps) undo.RemoveAt(0);
            redo.Clear();
            current = now;
        }
        before = Places();
    }

    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);

    void Step(List<(string[] Selection, string Text)> from, List<(string[] Selection, string Text)> to)
    {
        Settle();
        if (from.Count == 0) return;
        var (places, text) = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add((Places(), current));
        Take(text, places);
    }

    void Take(string text, string[] places)
    {
        Asset = PipelineAsset.Parse(text, FilePath);
        current = Asset.ToJson();
        SelectPlaces(places);
        settled = ++Revision;
        before = Places();
    }

    /// <summary>Writes the file. Refused when it changed outside the editor since it was read, unless forced.</summary>
    public (bool Done, string Say) Save(bool force)
    {
        Settle();
        if (!force && Disk() != onDisk) return (false, $"{Key} was changed outside the editor: SAVE again to overwrite it, or RELOAD");
        // (its line ends stay as they were, so it diffs cleanly)
        var text = current;
        if (onDisk != null)
        {
            text = text.ReplaceLineEndings(onDisk.Contains("\r\n") ? "\r\n" : "\n");
            if (onDisk.EndsWith('\n')) text += onDisk.EndsWith("\r\n") ? "\r\n" : "\n";
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, text);
            File.Move(temporary, FilePath, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (false, "not saved: " + e.Message); }
        saved = current;
        onDisk = text;
        return (true, "saved " + FilePath);
    }

    /// <summary>Reads the file again; what was here can be had back with undo.</summary>
    public string Reload()
    {
        Settle();
        if (Disk() is not { } text) return "no file yet";
        var now = PipelineAsset.Parse(text, FilePath).ToJson();
        if (now != current) { undo.Add((Places(), current)); redo.Clear(); }
        Take(now, Places());
        saved = current;
        onDisk = text;
        return "read " + FilePath;
    }

    /// <summary>The text when it differs from the file, else null.</summary>
    public string Pending() { Settle(); return current != saved ? current : null; }
}
