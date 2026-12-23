using System.ComponentModel;
using System.Diagnostics;
using CodexECS;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Editor;

/// <summary>
/// The project's pipelines, in place of the prefabs: the pipelines and the components their systems name on the left, the
/// systems and their groups in the order they tick in the middle, what is selected on the right. Those of a *.pipeline.json
/// are edited (<see cref="PipelineDocument"/>); one built in code is shown. It runs no system.
/// </summary>
public sealed class PipelineView
{
    static readonly Color[] BatchInks = [new(98, 168, 226), new(126, 200, 120)];
    static readonly Color Faint = new(92, 95, 100);

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly Action<string, bool> say;
    readonly PipelineCatalog catalog;
    PipelineProfile profile;
    readonly Dictionary<string, PipelineDocument> open = new(StringComparer.OrdinalIgnoreCase);

    PipelineSource source;
    /// <summary>The open file's document; null for a pipeline built in code.</summary>
    PipelineDocument document;
    PipelineRows rows;
    int laidOut;
    /// <summary>The row the right side is about: the one picked last.</summary>
    PipelineRow selected;
    /// <summary>The components the open pipeline's systems name, and how many of them do.</summary>
    readonly List<(Type Type, int Systems)> components = new();
    /// <summary>The component whose systems are marked.</summary>
    Type picked;
    string search = "", componentSearch = "", offerSearch = "", freshKey = "", name = "";
    bool only, overwrite, confirmReload;
    /// <summary>Groups folded by hand, or for included ones, which start folded, unfolded.</summary>
    readonly HashSet<string> toggled = new(StringComparer.Ordinal);

    /// <summary>What the right side offers to add, in which category.</summary>
    enum Offer { None, System, Include }
    Offer offer;
    ESystemCategory offerTo = ESystemCategory.FixedUpdate;

    /// <summary>An entry pressed and where, and whether it is being dragged, with the others selected.</summary>
    PipelineEntry pressed;
    int pressedY;
    bool dragging, pressedOfMany;

    public string Title => (source?.Name ?? "no pipeline") + (document?.Dirty == true ? " *" : "");

    public PipelineView(EditorProject project, EditorUi ui, Action<string, bool> say, string first, string select = null, string times = null)
    {
        this.project = project; this.ui = ui; this.say = say;
        catalog = new PipelineCatalog(project);
        if (times != null) Try(() => profile = PipelineProfile.Load(times));
        var wanted = first == null ? null : catalog.Sources.Find(s => s.Name.Equals(first, StringComparison.OrdinalIgnoreCase));
        if (first != null && wanted == null) say($"no pipeline {first}", true);
        wanted ??= TakeUpUnsaved() ?? catalog.Sources.FirstOrDefault();
        if (wanted != null) Open(wanted);
        if (select != null && rows?.All.Find(r => r.IsGroup ? r.Path == select : r.Name == select || r.Entry.Name == select) is { } row) Pick(row, false, false);
    }

    /// <summary>Opens what was not saved last time; returns the last of it.</summary>
    PipelineSource TakeUpUnsaved()
    {
        if (!Directory.Exists(project.UnsavedPipelines)) return null;
        PipelineSource last = null;
        int taken = 0;
        foreach (var file in Directory.GetFiles(project.UnsavedPipelines, "*" + PipelineDocument.Ending, SearchOption.AllDirectories))
            Try(() =>
            {
                var key = Path.GetRelativePath(project.UnsavedPipelines, file).Replace('\\', '/')[..^PipelineDocument.Ending.Length];
                open[key] = new PipelineDocument(project.Content, key, File.ReadAllText(file));
                last = catalog.AddFile(key);
                taken++;
            });
        if (taken > 0) say($"took up {taken} pipelines left unsaved last time (marked): SAVE keeps the changes, RELOAD drops them", true);
        return last;
    }

    bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.Text.Json.JsonException)
        { say(e.Message, true); return false; }
    }

    void Open(PipelineSource wanted)
    {
        PipelineDocument d = null;
        PipelineAsset asset;
        // (a pipeline built in code is made by the game: whatever that throws is the message)
        try
        {
            if (wanted.File != null && !open.TryGetValue(wanted.Name, out d)) open[wanted.Name] = d = new PipelineDocument(project.Content, wanted.Name);
            asset = d?.Asset ?? wanted.Open();
        }
        catch (Exception e) { say($"{wanted.Name}: {e.Message}", true); return; }
        document?.Settle();
        source = wanted; document = d;
        overwrite = confirmReload = false;
        offer = Offer.None;
        pressed = null; dragging = false;
        LayOut(asset);
        int errors = rows.All.Sum(r => r.Problems.Count(p => p.Error));
        if (errors > 0) say($"{wanted.Name}: {errors} errors (red): it cannot be built as it is", true);
    }

    void LayOut(PipelineAsset asset)
    {
        var was = selected;
        rows = new PipelineRows(asset, catalog, profile);
        laidOut = document?.Revision ?? 0;
        components.Clear();
        components.AddRange(rows.Systems.Where(r => r.Facts != null).SelectMany(r => r.Facts.Components.Keys).GroupBy(t => t)
            .Select(g => (g.Key, g.Count())).OrderBy(c => c.Key.Name, StringComparer.OrdinalIgnoreCase));
        if (picked != null && !components.Exists(c => c.Type == picked)) picked = null;
        // (what the document has selected is right after a change; else the same place again)
        selected = document?.Selected is { } entry ? rows.All.Find(r => r.Entry == entry)
            : was == null ? null : rows.All.Find(r => r.Category == was.Category && r.Entry.Name == was.Entry.Name && r.Path == was.Path && (document == null || r.Included));
    }

    void Refresh()
    {
        if (document != null && document.Revision != laidOut) Try(() => LayOut(document.Asset));
    }

    /// <summary>Makes a change, or says why it was not made.</summary>
    bool Do(Func<string> change)
    {
        var why = change();
        if (why != null) say(why, true);
        overwrite = confirmReload = false;
        Refresh();
        return why == null;
    }

    // ---------------------------------------------------------------- commands
    public void Settle() => document?.Settle();

    public void Shortcuts(Func<Keys, bool> pressed, bool ctrl, bool shift, bool alt)
    {
        if (pressed(Keys.Escape)) offer = Offer.None;
        if (document == null || dragging) return;
        if (ctrl)
        {
            if (pressed(Keys.S)) Save();
            if (pressed(Keys.Z)) Step(shift ? document.Redo : document.Undo);
            if (pressed(Keys.Y)) Step(document.Redo);
        }
        else if (alt)
        {
            if (pressed(Keys.Up)) Do(() => document.Move(-1));
            if (pressed(Keys.Down)) Do(() => document.Move(1));
        }
        else if (pressed(Keys.Delete)) Do(document.Delete);
    }

    void Step(Action step) { Try(step); Refresh(); }

    void Save()
    {
        var (done, line) = document.Save(overwrite);
        overwrite = !done;
        confirmReload = false;
        say(line, !done);
        if (done) Try(() => Drop(document.Key));
    }

    void Reload()
    {
        if (document.Dirty && !confirmReload) { confirmReload = true; say("unsaved changes: RELOAD again to drop them (undo brings them back)", true); return; }
        confirmReload = overwrite = false;
        Try(() => say(document.Reload(), false));
        Refresh();
    }

    /// <summary>Deletes a pipeline's unsaved copy from the last time.</summary>
    void Drop(string key)
    {
        var path = PipelineDocument.PathOf(project.UnsavedPipelines, key);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Writes what is not saved where the next start takes it up.</summary>
    public void KeepUnsaved()
    {
        foreach (var d in open.Values)
            Try(() =>
            {
                if (d.Pending() is not { } text) { Drop(d.Key); return; }
                var path = PipelineDocument.PathOf(project.UnsavedPipelines, d.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, text);
            });
    }

    void New()
    {
        if (PrefabFiles.KeyOf(freshKey) is not { } typed) { say("type its name first", true); return; }
        var key = "Pipelines/" + typed;
        if (File.Exists(PipelineDocument.PathOf(project.Content, key)) || open.ContainsKey(key)) { say($"{key} is there already", true); return; }
        Try(() =>
        {
            var d = new PipelineDocument(project.Content, key);
            var (done, line) = d.Save(false);
            say(line, !done);
            if (!done) return;
            open[key] = d;
            freshKey = "";
            Open(catalog.AddFile(key));
        });
    }

    /// <summary>The name typed for a group, or null with that said.</summary>
    string TypedName()
    {
        if (name.Trim().Length > 0) return name.Trim();
        say("type the group's name in the box over the systems first", true);
        return null;
    }

    void Named(Func<string, string> change) { if (TypedName() is { } typed && Do(() => change(typed))) name = ""; }

    /// <summary>Where something new goes when nothing else is said: where the selected entry is.</summary>
    ESystemCategory Here => document?.Selected is { } entry && document.Find(entry) is { } at ? at.Category : offerTo;

    void Show(Offer what)
    {
        offerTo = Here;
        offer = offer == what ? Offer.None : what;
    }

    public void TopBar(Rectangle at)
    {
        ui.BeginPanel("pipelines top", at, EditorUi.Edge);
        ui.Columns(13);
        bool any = document != null, some = document?.Selected != null, group = some && document.Selected.Group != null;
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes {document.FilePath} (Ctrl+S)" : "A pipeline built in code is changed there", enabled: any)) Save();
        if (ui.Button("RELOAD", help: "Reads the file again", enabled: any)) Reload();
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Step(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Step(document.Redo);
        if (ui.Button("+ SYSTEM", offer == Offer.System, "A system after the selected one, or at the end of the selected group: pick it on the right", enabled: any)) Show(Offer.System);
        if (ui.Button("+ GROUP", help: "An empty group there, by the name in the box over the systems", enabled: any)) Named(typed => document.AddGroup(Here, typed));
        if (ui.Button("+ INCLUDE", offer == Offer.Include, "A group whose entries are another file's: pick it on the right", enabled: any)) Show(Offer.Include);
        if (ui.Button("GROUP", help: "The selected entries become a group by the name in the box over the systems", enabled: some)) Named(document.GroupSelected);
        if (ui.Button("UNGROUP", help: "The entries of the selected group take its place", enabled: group)) Do(document.Ungroup);
        if (ui.Button("RENAME", help: "The selected group gets the name in the box over the systems", enabled: group)) Named(document.Rename);
        if (ui.Button("UP", help: "The selected entries tick earlier (Alt+Up); from the top of a group, before it", enabled: some)) Do(() => document.Move(-1));
        if (ui.Button("DOWN", help: "The selected entries tick later (Alt+Down); from the end of a group, after it", enabled: some)) Do(() => document.Move(1));
        if (ui.Button("DELETE", help: "The selected entries, groups with all in them (Del)", enabled: some)) Do(document.Delete);
        ui.EndPanel();
    }

    public void Draw(Rectangle left, Rectangle middle, Rectangle right, bool ctrl = false, bool shift = false)
    {
        Refresh();
        Sources(left);
        Systems(middle, ctrl, shift);
        ui.BeginPanel(offer == Offer.None ? "system" : "offer", right);
        if (document != null && offer == Offer.System) OfferSystems();
        else if (document != null && offer == Offer.Include) OfferIncludes();
        else if (rows != null) Details();
        ui.EndPanel();
    }

    // ---------------------------------------------------------------- the left: pipelines, components
    void Sources(Rectangle at)
    {
        int top = ui.Row * 2 + 10;
        ui.BeginPanel("pipelines head", new Rectangle(at.X, at.Y, at.Width, top));
        ui.Label("PIPELINES", EditorUi.Ink);
        ui.Columns(2);
        ui.Text("pipeline new", ref freshKey, "name, for NEW");
        if (ui.Button("NEW", help: "Writes an empty Pipelines/<name>.pipeline.json in the content")) New();
        ui.EndPanel();

        int height = Math.Min(at.Height / 3, ui.Row * Math.Max(5, catalog.Sources.Count) + 16);
        ui.BeginPanel("pipelines", new Rectangle(at.X, at.Y + top, at.Width, height));
        PipelineSource chosen = null;
        foreach (var s in catalog.Sources)
            if (ui.Item(s.Name, s == source, s.File != null && open.TryGetValue(s.Name, out var d) && d.Dirty, help: s.Help)) chosen = s;
        if (catalog.Sources.Count == 0) ui.Paragraph("none found: a public static method of the game that returns a PipelineAsset, or a *.pipeline.json in the content");
        ui.EndPanel();
        if (chosen != null && chosen != source) Open(chosen);

        // The search stays put over the list that scrolls.
        height += top;
        int head = ui.Row * 2 + 10;
        ui.BeginPanel("component head", new Rectangle(at.X, at.Y + height, at.Width, head));
        ui.Label($"COMPONENTS ({components.Count})", EditorUi.Ink);
        ui.Text("component search", ref componentSearch, "search");
        ui.EndPanel();
        ui.BeginPanel("components", new Rectangle(at.X, at.Y + height + head, at.Width, at.Height - height - head));
        var wanted = componentSearch.Trim();
        foreach (var (type, systems) in components)
            if (type.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                && ui.Entry(type.Name, type == picked, EditorUi.Ink, systems.ToString(), help: $"{type.FullName}: named by {systems} systems. Click to mark them")) Pick(type);
        ui.EndPanel();
    }

    void Pick(Type component) => picked = picked == component ? null : component;

    // ---------------------------------------------------------------- the middle: the systems in order
    string FoldKey(PipelineRow row) => $"{source.Name}#{row.Category}#{row.Path}";
    bool IsOpen(PipelineRow row) => row.Entry.Include == null ^ toggled.Contains(FoldKey(row));
    bool IsSelected(PipelineRow row) => row == selected || document?.Has(row.Entry) == true;

    void Pick(PipelineRow row, bool ctrl, bool shift)
    {
        offer = Offer.None;
        if (document == null || row.Included) { document?.Select(null); selected = row; return; }
        if (shift && selected is { Included: false } from && from.Parent == row.Parent && from.Category == row.Category)
        {
            // From the one picked last to this one, in the list both are in.
            var (a, b) = (rows.All.IndexOf(from), rows.All.IndexOf(row));
            document.Select(null);
            foreach (var r in rows.All.GetRange(Math.Min(a, b), Math.Abs(a - b) + 1)) if (r.Parent == row.Parent && r != row) document.Pick(r.Entry);
            document.Pick(row.Entry);
        }
        else if (ctrl) document.Pick(row.Entry);
        else document.Select(row.Entry);
        selected = document.Selected is { } last ? rows.All.Find(r => r.Entry == last) : null;
    }

    ComponentUse UseOf(PipelineRow row) => picked != null && row.Facts != null ? row.Facts.Components.GetValueOrDefault(picked) : 0;

    void Systems(Rectangle at, bool ctrl, bool shift)
    {
        int head = ui.Row * 4 + 10;
        ui.BeginPanel("systems head", new Rectangle(at.X, at.Y, at.Width, head));
        if (rows == null) { ui.Label("no pipeline open"); ui.EndPanel(); return; }
        int errors = rows.All.Sum(r => r.Problems.Count(p => p.Error)), warnings = rows.All.Sum(r => r.Problems.Count) - errors;
        ui.Label($"{Title}: {rows.Systems.Count} systems in tick order, {rows.Systems.Count(r => r.Batch > 0)} batch in {rows.BatchGroups} parallel groups", EditorUi.Ink);
        ui.Columns(2);
        ui.Text("system search", ref search, "search systems");
        if (ui.Button($"{errors} ERRORS, {warnings} WARNINGS", help: "Lists what is wrong with the order on the right", ink: errors > 0 ? EditorUi.Red : warnings > 0 ? EditorUi.Amber : EditorUi.Dim, enabled: errors + warnings > 0))
        {
            document?.Select(null);
            selected = null;
            offer = Offer.None;
        }
        ui.Columns(2);
        if (ui.Button(picked == null ? "no component picked" : picked.Name + "  x", picked != null, "Lets go of the component", enabled: picked != null)) picked = null;
        if (ui.Button("ONLY ITS SYSTEMS", only && picked != null, "Leaves out the systems that do not name the picked component", enabled: picked != null)) only = !only;
        if (document != null) ui.Text("group name", ref name, "a group's name, for + GROUP, + INCLUDE, GROUP and RENAME");
        else ui.Label($"built in code: {source.Name}");
        ui.EndPanel();

        if (pressed != null && ui.MouseDown && Math.Abs(ui.MouseY - pressedY) > ui.Row / 2) dragging = true;
        PipelineRow target = null;
        ESystemCategory end = 0;
        var where = PipelineDrop.After;
        ui.BeginPanel("systems", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        var wanted = search.Trim();
        bool narrowed = wanted.Length > 0 || only && picked != null;
        bool Shown(PipelineRow row) => row.IsGroup ? rows.Below(row).Any(Shown)
            : (row.Entry.Name ?? "").Contains(wanted, StringComparison.OrdinalIgnoreCase) && !(only && picked != null && UseOf(row) == 0);
        foreach (var category in SystemCatalog.Categories)
        {
            var mine = rows.All.FindAll(r => r.Category == category);
            if (mine.Count == 0 && document == null) continue;
            var time = rows.Times.TryGetValue(category, out var took) ? $"  {took.Serial:0} us in order, {took.Least:0} us at best" : "";
            bool shows = ui.Section($"{category} ({mine.Count(r => !r.IsGroup)}){time}", EditorUi.Amber, null, document == null ? [] : [('+', $"Adds a system at the end of {category}")], out char sign);
            if (dragging && ui.OnRow) { end = category; ui.MarkRow(0); }
            if (sign == '+') { document.Select(null); selected = null; offer = Offer.System; offerTo = category; }
            if (!shows) continue;
            for (int i = 0; i < mine.Count; i++)
            {
                var row = mine[i];
                if (narrowed && !Shown(row)) continue;
                bool isOpen = row.IsGroup && (narrowed || IsOpen(row));
                // (over a folded group stands what it begins with)
                if (rows.Staged.Contains(category) && !isOpen && (row.IsGroup ? rows.Below(row).FirstOrDefault() : row)?.Sync is { } why) ui.Label($"---- sync point, {why}", Faint);
                if (Line(row, isOpen)) Press(row, ctrl, shift);
                if (dragging && ui.OnRow && !row.Included)
                {
                    target = row;
                    float part = ui.RowPart;
                    where = !row.IsGroup ? part < .5f ? PipelineDrop.Before : PipelineDrop.After
                        : part < .3f ? PipelineDrop.Before : part > .7f && !isOpen || row.Entry.Children == null ? PipelineDrop.After : PipelineDrop.Into;
                    ui.MarkRow(where == PipelineDrop.Before ? -1 : where == PipelineDrop.After ? 1 : 0);
                }
                // (the rows after a group up to its end are what is in it)
                if (row.IsGroup && !isOpen) i += row.End - rows.All.IndexOf(row) - 1;
            }
        }
        ui.EndPanel();
        if (!ui.MouseDown) Drop(target, where, end);
    }

    /// <summary>One row; true when it was pressed.</summary>
    bool Line(PipelineRow row, bool isOpen)
    {
        var use = UseOf(row);
        // A folded group answers for what is in it.
        var problems = row.IsGroup && !isOpen ? row.Problems.Concat(rows.Below(row).SelectMany(r => r.Problems)).ToList() : row.Problems;
        var ink = problems.Exists(p => p.Error) ? EditorUi.Red : problems.Count > 0 ? EditorUi.Amber
            : picked != null && use == 0 || !row.Active ? IsSelected(row) ? EditorUi.Dim : Faint : row.Included ? EditorUi.Dim : EditorUi.Ink;
        Color? bar = row.Bar > 0 ? BatchInks[row.Bar % 2] : null;
        var help = problems.Count > 0 ? (problems.Find(p => p.Error) is { Text: not null } error ? error : problems[0]).Text : row.IsGroup ? row.Path : row.Entry.Name;
        if (!row.IsGroup)
            return ui.Entry($"{new string(' ', row.Depth * 2)}{row.Place,4}  {row.Name}", IsSelected(row), ink, use != 0 ? Words(use) : KindAndTime(row), use != 0 || row.Critical ? EditorUi.Amber : EditorUi.Dim, bar, help);
        var (press, toggle) = ui.Branch(row.Name, row.Depth, true, isOpen, IsSelected(row), ink, false, Kind(row), EditorUi.Dim, bar, help);
        if (toggle && !toggled.Remove(FoldKey(row))) toggled.Add(FoldKey(row));
        return press;
    }

    void Press(PipelineRow row, bool ctrl, bool shift)
    {
        bool mine = document != null && !row.Included;
        pressedOfMany = mine && !ctrl && !shift && document.Selection.Count > 1 && document.Has(row.Entry);
        if (!pressedOfMany) Pick(row, ctrl, shift);
        pressed = mine && !ctrl && !shift ? row.Entry : null;
        pressedY = ui.MouseY;
    }

    /// <summary>The button is up: what was dragged goes where it was let go.</summary>
    void Drop(PipelineRow target, PipelineDrop where, ESystemCategory end)
    {
        if (pressed == null) return;
        // (let go without a drag, the one of several pressed is alone selected)
        if (!dragging) { if (pressedOfMany && rows.All.Find(r => r.Entry == pressed) is { } row) Pick(row, false, false); }
        else if (target != null) { if (!document.Has(target.Entry)) Do(() => document.MoveTo(target.Entry, where)); }
        else if (end != 0) Do(() => document.MoveTo(end));
        pressed = null; dragging = pressedOfMany = false;
    }

    static string KindAndTime(PipelineRow row) => row.Took is { } took ? $"{Kind(row)}  {took.Took:0.0} us{(row.Critical ? ", critical" : "")}" : Kind(row);

    static string Kind(PipelineRow row)
    {
        var words = new List<string>();
        if (row.IsGroup)
        {
            if (row.Entry.Include != null) words.Add("from " + row.Entry.Include);
            words.Add(row.Systems == 1 ? "1 system" : $"{row.Systems} systems");
        }
        if (!row.Entry.Active) words.Add("off");
        if (row.Entry.NonPausable) words.Add("ticks paused");
        if (row.Entry.Sequential) words.Add("sequential");
        if (row.IsGroup) return string.Join(", ", words);
        if (row.Facts == null) words.Add("not found");
        else words.Add(row.Facts.Kind switch
        {
            SystemKind.Batch => $"batch, group {row.Batch}", SystemKind.DetachedBatch => $"detached, group {row.Batch}", SystemKind.Job => "job", SystemKind.InTurn => "in turn", _ => "exclusive",
        });
        return string.Join(", ", words);
    }

    static string Words(ComponentUse use)
    {
        var words = new List<string>();
        void Say(ComponentUse flag, string word) { if ((use & flag) != 0) words.Add(word); }
        Say(ComponentUse.Adds, "adds");
        Say(ComponentUse.Removes, "removes");
        Say(ComponentUse.Writes, "declares write");
        Say(ComponentUse.Reads, "declares read");
        Say(ComponentUse.Sets, "sets");
        if ((use & ComponentUse.Sets) == 0) Say(ComponentUse.Uses, "uses");
        Say(ComponentUse.With, "with");
        Say(ComponentUse.Without, "without");
        return string.Join(", ", words);
    }

    // ---------------------------------------------------------------- the right: what can be added
    string PlaceOfNew => document.Selected is { } entry && document.Find(entry) is { } at && at.Category == offerTo
        ? entry.Children != null ? $"at the end of {entry.Group}" : $"after {entry.Group ?? entry.Name[(entry.Name.LastIndexOf('.') + 1)..]}" : $"at the end of {offerTo}";

    void OfferHead(string title)
    {
        ui.Columns(2);
        ui.Label(title, EditorUi.Ink);
        if (ui.Button("DONE", help: "Back to what is selected (Esc)")) offer = Offer.None;
        ui.Label($"{offerTo}: {PlaceOfNew}");
        ui.Text("offer search", ref offerSearch, "search");
    }

    void OfferSystems()
    {
        OfferHead("ADD A SYSTEM");
        var there = rows.Systems.Where(r => r.Category == offerTo).Select(r => r.Entry.Name).ToHashSet(StringComparer.Ordinal);
        var wanted = offerSearch.Trim();
        var found = SystemCatalog.Types.Where(t => (!there.Contains(t.Key) || t.Value == typeof(SyncPointSystem)) && t.Key.Contains(wanted, StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.Value.Name, StringComparer.OrdinalIgnoreCase).ToList();
        string chosen = null;
        void List(string title, List<KeyValuePair<string, Type>> types)
        {
            if (types.Count == 0 || !ui.Section($"{title} ({types.Count})")) return;
            foreach (var (full, type) in types) if (ui.Entry(type.Name, false, EditorUi.Ink, typeof(EcsBatchSystem).IsAssignableFrom(type) ? "batch" : typeof(EcsJobSystem).IsAssignableFrom(type) ? "job" : "", help: full)) chosen = full;
        }
        List($"SAID TO BE FOR {offerTo}", found.FindAll(t => (SystemCatalog.CategoriesOf(t.Value) & offerTo) != 0));
        List("OTHERS", found.FindAll(t => (SystemCatalog.CategoriesOf(t.Value) & offerTo) == 0));
        if (chosen != null) Do(() => document.AddSystem(offerTo, chosen));
    }

    void OfferIncludes()
    {
        OfferHead("INCLUDE A FILE");
        ui.Paragraph($"Its entries of {offerTo} tick in their place here. They are changed in their own file. The group is named as typed over the systems, or as the file.");
        PipelineSource chosen = null;
        foreach (var other in catalog.Sources)
            if (other.File != null && other != source && other.Name.Contains(offerSearch.Trim(), StringComparison.OrdinalIgnoreCase) && ui.Entry(other.Name, false, EditorUi.Ink, help: other.File)) chosen = other;
        if (chosen == null) return;
        var key = Path.GetRelativePath(Path.GetDirectoryName(document.FilePath), chosen.File).Replace('\\', '/')[..^PipelineDocument.Ending.Length];
        var typed = name.Trim().Length > 0 ? name.Trim() : key[(key.LastIndexOf('/') + 1)..];
        if (Do(() => document.AddInclude(offerTo, typed, key))) { name = ""; offer = Offer.None; }
    }

    // ---------------------------------------------------------------- the right: what is selected
    void Details()
    {
        if (selected is not { } row) { Problems(); return; }
        ui.Label(row.Name, row.Wrong ? EditorUi.Red : EditorUi.Ink);
        if (document?.Selection.Count > 1) ui.Label($"and {document.Selection.Count - 1} more selected", EditorUi.Amber);
        Flags(row);
        if (row.IsGroup) { GroupDetails(row); return; }
        ui.Paragraph($"{row.Category}, {row.Place} of {rows.Systems.Count(r => r.Category == row.Category)}{(row.Entry.Active ? "" : ", starts off")}{(row.Entry.NonPausable ? ", ticks while paused" : "")}");
        if (row.Parent != null)
        {
            ui.Label($"in {row.Path}");
            if (row.Entry.Active && !row.Active) ui.Label("off: a group it is in is");
            if (!row.Entry.NonPausable && row.NonPausable) ui.Label("ticks while paused: a group it is in does");
        }
        if (row.Facts is not { } facts)
        {
            ui.Paragraph("No loaded assembly has an EcsSystem by this name: this pipeline cannot be built. Was it renamed, or is its assembly missing from codex.project.json?");
            return;
        }
        ui.Label(facts.Type.Namespace ?? "");
        var written = catalog.SourceOf(facts);
        if (written.Path != null && ui.Button($"{Path.GetFileName(written.Path)}:{written.Line}", help: $"Opens {Path.GetRelativePath(project.Root, written.Path)}")) OpenFile(written.Path);
        if (written.Summary.Length > 0) { ui.Space(); ui.Paragraph(written.Summary, EditorUi.Ink); }

        PipelineRow go = null;
        if (row.Problems.Count + facts.Needs.Count + facts.Makes.Count + facts.Ends.Count + facts.After.Count + facts.Before.Count > 0
            && ui.Section("ORDER", row.Wrong ? EditorUi.Red : row.Problems.Count > 0 ? EditorUi.Amber : null, "What it states in its constructor (Order()), against the order here")) go = Order(row, facts);
        if (ui.Section("HOW IT RUNS"))
        {
            ui.Paragraph(facts.Job ? "A job system: its tick is one job on whichever thread is free, after the systems before it that it conflicts with."
                : facts.Detached ? "A detached batch system: its group runs as jobs after the systems before it that it conflicts with, and the pipeline goes on meanwhile. What it records is applied at the next sync point."
                : !facts.Batch
                ? facts.Declares ? "It declares what it reads and writes: jobs on other components keep running beside it, and it may leave its own running."
                    : "It declares nothing: every job is finished and every command buffer played back before it ticks."
                : row.BatchSize > 1 ? $"A batch system in parallel group {row.Batch}, with {row.BatchSize - 1} more: a thread takes a batch of entities through all of them in order."
                : "A batch system, alone in its group: its entities are worked through on several threads.");
            if (row.Sync != null) ui.Paragraph($"There is a sync point before it: {row.Sync}.");
            if (row.Took is { } took) ui.Paragraph($"It took {took.Took:0.0} us a tick in {took.Runs} runs{(took.Sync > 0 ? $", and the sync point before it {took.Sync:0.0} us" : "")}.{(row.Critical ? " It is on the critical path: the category cannot be faster than the systems on it." : "")}");
            int gates = facts.Filters.Count(f => f.Gates != false);
            bool sure = facts.Filters.TrueForAll(f => f.Gates != null);
            ui.Paragraph(!sure ? "What gates it is settled when it is made: see its filters." : gates == 0 ? "No filter found that gates it: it ticks every time." : gates == 1 ? "It ticks when its gating filter has an entity." : $"It ticks when any of its {gates} gating filters has an entity.");
        }
        if (rows.Staged.Contains(row.Category))
        {
            if (row.WaitsFor.Count > 0 && ui.Section($"WAITS FOR ({row.WaitsFor.Count})", help: "The systems of its stage that finish first, and what causes it"))
                foreach (var (other, causes) in row.WaitsFor) if (ui.Entry($"{other.Place,4}  {other.Name}", false, EditorUi.Ink, causes, help: $"{other.Name}: {causes}. Click to go to it")) go = other;
            if (row.RunsBeside.Count > 0 && ui.Section($"RUNS BESIDE ({row.RunsBeside.Count})", help: "The systems of its stage that it can overlap with"))
                foreach (var other in row.RunsBeside) if (ui.Entry($"{other.Place,4}  {other.Name}", false, EditorUi.Ink, Kind(other), help: other.Entry.Name)) go = other;
        }
        if (row.BatchSize > 1 && ui.Section($"ITS PARALLEL GROUP ({row.BatchSize})"))
            foreach (var other in rows.Systems)
                if (other.Batch == row.Batch && ui.Entry($"{other.Place,4}  {other.Name}", other == row, EditorUi.Ink, help: other.Entry.Name)) go = other;
        if (facts.Filters.Count > 0 && ui.Section($"FILTERS ({facts.Filters.Count})"))
            foreach (var filter in facts.Filters)
            {
                ui.Paragraph($"{(filter.Gates switch { true => "gates: ", false => "lookup: ", null => "may gate: " })}{Names(filter.With)}{(filter.Without.Count > 0 ? "  without " + Names(filter.Without) : "")}{string.Concat(filter.Through.Select(t => $"  + {t}()"))}", filter.Gates != false ? EditorUi.Ink : EditorUi.Dim);
                ui.Space();
            }
        if (facts.Components.Count > 0 && ui.Section($"COMPONENTS IT NAMES ({facts.Components.Count})", help: "Read from its own code: what the functions it calls do is not here"))
            foreach (var (type, use) in facts.Components.OrderBy(c => c.Key.Name, StringComparer.OrdinalIgnoreCase))
                if (ui.Entry(type.Name, type == picked, EditorUi.Ink, Words(use), help: $"{type.Name}: {Words(use)}. Click to mark every system that names it")) Pick(type);
        if (facts.Services.Count > 0 && ui.Section($"SERVICES ({facts.Services.Count})"))
            foreach (var service in facts.Services) ui.Label(service, EditorUi.Ink);
        if (go != null) Pick(go, false, false);
    }

    /// <summary>The switches of what is selected, all of it together.</summary>
    void Flags(PipelineRow row)
    {
        if (document == null || row.Included || document.Selection.Count == 0) return;
        ui.Columns(2);
        if (ui.Toggle("active", row.Entry.Active, row.IsGroup ? "Off: nothing in it ticks until it is switched on" : "Off: it does not tick until it is switched on")) Do(() => document.SetActive(!row.Entry.Active));
        if (ui.Toggle("ticks paused", row.Entry.NonPausable, "It keeps ticking while the pipeline is paused" + (row.IsGroup ? ", with all in it" : ""))) Do(() => document.SetNonPausable(!row.Entry.NonPausable));
        if (row.IsGroup && ui.Toggle("sequential", row.Entry.Sequential, "Its detached and job systems run on the calling thread at their turn")) Do(() => document.SetSequential(!row.Entry.Sequential));
    }

    /// <summary>With nothing selected: everything that is wrong.</summary>
    void Problems()
    {
        PipelineRow go = null;
        var wrong = rows.All.FindAll(r => r.Problems.Count > 0);
        if (wrong.Count == 0) { ui.Label(rows.All.Count == 0 ? "empty: + SYSTEM adds one" : "click a system or a group"); return; }
        ui.Label("WHAT IS WRONG", EditorUi.Ink);
        foreach (var row in wrong.OrderByDescending(r => r.Wrong))
        {
            ui.Space();
            if (ui.Entry(row.Name, false, EditorUi.Ink, row.Category.ToString(), help: row.IsGroup ? row.Path : row.Entry.Name)) go = row;
            foreach (var problem in row.Problems) ui.Paragraph(problem.Text, problem.Error ? EditorUi.Red : EditorUi.Amber);
        }
        if (go != null) Pick(go, false, false);
    }

    /// <summary>What a system states and who answers it; returns the system clicked.</summary>
    PipelineRow Order(PipelineRow row, SystemFacts facts)
    {
        PipelineRow go = null;
        foreach (var problem in row.Problems) { ui.Paragraph(problem.Text, problem.Error ? EditorUi.Red : EditorUi.Amber); ui.Space(); }
        foreach (var (mark, optional) in facts.Needs)
        {
            var giver = rows.GiverOf(row, mark);
            if (ui.Entry($"needs {SystemFacts.NameOf(mark)}{(optional ? " (optional)" : "")}", false, EditorUi.Ink, giver != null ? "from " + giver.Name : "from nobody", help: giver != null ? $"Click to go to {giver.Name}" : null) && giver != null) go = giver;
        }
        foreach (var mark in facts.Makes)
        {
            var takers = rows.TakersOf(row, mark);
            ui.Entry($"makes {SystemFacts.NameOf(mark)}", false, EditorUi.Ink, takers.Count == 1 ? "for 1 system" : $"for {takers.Count} systems");
            foreach (var taker in takers) if (ui.Entry($"    {taker.Place,4}  {taker.Name}", false, EditorUi.Dim, help: $"It needs {mark.Name}. Click to go to it")) go = taker;
        }
        foreach (var mark in facts.Ends) ui.Label($"  ends {SystemFacts.NameOf(mark)}", EditorUi.Ink);
        foreach (var other in facts.After) ui.Label($"  after {SystemFacts.NameOf(other)}", EditorUi.Ink);
        foreach (var other in facts.Before) ui.Label($"  before {SystemFacts.NameOf(other)}", EditorUi.Ink);
        return go;
    }

    void GroupDetails(PipelineRow row)
    {
        PipelineRow go = null;
        ui.Paragraph($"{row.Category}, group {row.Path}{(row.Entry.Active ? "" : ", starts off")}{(row.Entry.NonPausable ? ", ticks while paused" : "")}");
        if (row.Entry.Active && !row.Active) ui.Label("off: a group it is in is");
        if (row.Entry.Include != null)
        {
            ui.Label($"its entries are those of {row.Entry.Include}");
            var other = IncludedSource(row);
            if (other != null && ui.Button($"OPEN {other.Name}", help: other.File)) { Open(other); return; }
        }
        foreach (var problem in row.Problems) ui.Paragraph(problem.Text, problem.Error ? EditorUi.Red : EditorUi.Amber);
        var (makes, inside, outside) = rows.MarksOf(row);
        if (makes.Count + outside.Count > 0 && ui.Section("ORDER", help: "What its systems state, taken together"))
        {
            foreach (var (mark, by) in outside)
            {
                var giver = rows.GiverOf(by, mark);
                if (ui.Entry($"needs {SystemFacts.NameOf(mark)}", false, EditorUi.Ink, giver != null ? "outside: " + giver.Name : "from nobody", help: $"{by.Name} needs it, and nothing before it in the group makes it")) go = giver ?? by;
            }
            foreach (var mark in makes) ui.Entry($"makes {SystemFacts.NameOf(mark)}", false, EditorUi.Ink, inside.Contains(mark) ? "needed inside" : "");
        }
        if (ui.Section($"ITS SYSTEMS ({row.Systems})"))
            foreach (var system in rows.Below(row))
                if (ui.Entry($"{system.Place,4}  {system.Name}", false, system.Wrong ? EditorUi.Red : system.Problems.Count > 0 ? EditorUi.Amber : system.Active ? EditorUi.Ink : Faint, Kind(system), help: system.Entry.Name)) go = system;
        if (go != null) Pick(go, false, false);
    }

    /// <summary>The file an including group of this file names, when the project has it.</summary>
    PipelineSource IncludedSource(PipelineRow row)
    {
        if (source.File == null || row.Included) return null;
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source.File), row.Entry.Include + PipelineDocument.Ending));
        return catalog.Sources.Find(s => s.File != null && Path.GetFullPath(s.File).Equals(path, StringComparison.OrdinalIgnoreCase));
    }

    static string Names(List<Type> types) => string.Join(", ", types.Select(t => t.Name));

    void OpenFile(string file)
    {
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or IOException) { say($"{file}: {e.Message}", true); }
    }
}
