using System.ComponentModel;
using System.Diagnostics;
using CodexECS;
using Microsoft.Xna.Framework;

namespace CodexEngine.Editor;

/// <summary>
/// The project's pipelines to look at, in place of the prefabs: the pipelines and the components their systems name on the
/// left, the systems in the order they tick in the middle, the one selected on the right. It changes nothing and runs no system.
/// </summary>
public sealed class PipelineView
{
    /// <summary>One system at its place. Group: the parallel group of batch systems it runs in, counted from 1; 0 for none.</summary>
    sealed class Row
    {
        public ESystemCategory Category;
        public int Place, Group, GroupSize;
        public PipelineEntry Entry;
        /// <summary>Null when no loaded assembly has the system.</summary>
        public SystemFacts Facts;
        public string Name => Facts != null ? SystemFacts.NameOf(Facts.Type) : Entry.Name ?? "(no name)";
    }

    static readonly Color[] GroupInks = [new(98, 168, 226), new(126, 200, 120)];
    static readonly Color Faint = new(92, 95, 100);

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly Action<string, bool> say;
    readonly PipelineCatalog catalog;
    readonly List<Row> rows = new();
    /// <summary>The components the open pipeline's systems name, and how many of them do.</summary>
    readonly List<(Type Type, int Systems)> components = new();
    PipelineSource open;
    Row selected;
    /// <summary>The component whose systems are marked.</summary>
    Type picked;
    string search = "", componentSearch = "";
    bool only;

    public string Title => open?.Name ?? "no pipeline";

    public PipelineView(EditorProject project, EditorUi ui, Action<string, bool> say, string first)
    {
        this.project = project; this.ui = ui; this.say = say;
        catalog = new PipelineCatalog(project);
        var wanted = first == null ? null : catalog.Sources.Find(s => s.Name.Equals(first, StringComparison.OrdinalIgnoreCase));
        if (first != null && wanted == null) say($"no pipeline {first}", true);
        wanted ??= catalog.Sources.FirstOrDefault();
        if (wanted != null) Open(wanted);
    }

    void Open(PipelineSource source)
    {
        PipelineAsset asset;
        // (the game's own code makes the list: whatever it throws is the message)
        try { asset = source.Open(); }
        catch (Exception e) { say($"{source.Name}: {e.Message}", true); return; }
        var was = selected;
        open = source;
        rows.Clear();
        foreach (var category in SystemCatalog.Categories)
            for (int i = 0; i < asset[category].Count; i++)
                rows.Add(new Row { Category = category, Place = i + 1, Entry = asset[category][i], Facts = catalog.FactsOf(asset[category][i].Name) });
        FindGroups();
        components.Clear();
        components.AddRange(rows.Where(r => r.Facts != null).SelectMany(r => r.Facts.Components.Keys).GroupBy(t => t)
            .Select(g => (g.Key, g.Count())).OrderBy(c => c.Key.Name, StringComparer.OrdinalIgnoreCase));
        selected = was == null ? null : rows.Find(r => r.Category == was.Category && r.Entry.Name == was.Entry.Name);
        if (picked != null && !components.Exists(c => c.Type == picked)) picked = null;
        int missing = rows.Count(r => r.Facts == null);
        if (missing > 0) say($"{source.Name}: {missing} systems are in no loaded assembly (red)", true);
    }

    /// <summary>The batch systems next to each other, as EcsPipeline takes them: one that is off keeps its place, one that does not join starts another group.</summary>
    void FindGroups()
    {
        int group = 0;
        for (int i = 0; i < rows.Count;)
        {
            if (rows[i].Facts?.Batch != true) { i++; continue; }
            int end = i + 1;
            while (end < rows.Count && rows[end].Category == rows[i].Category && rows[end].Facts is { Batch: true, JoinsGroup: true }) end++;
            group++;
            for (int size = end - i; i < end; i++) { rows[i].Group = group; rows[i].GroupSize = size; }
        }
    }

    public void Draw(Rectangle left, Rectangle middle, Rectangle right)
    {
        Sources(left);
        Systems(middle);
        ui.BeginPanel("system", right);
        Details();
        ui.EndPanel();
    }

    // ---------------------------------------------------------------- the left: pipelines, components
    void Sources(Rectangle at)
    {
        int height = Math.Min(at.Height / 3, ui.Row * (Math.Max(5, catalog.Sources.Count) + 1) + 16);
        ui.BeginPanel("pipelines", new Rectangle(at.X, at.Y, at.Width, height));
        ui.Label("PIPELINES", EditorUi.Ink);
        PipelineSource chosen = null;
        foreach (var source in catalog.Sources) if (ui.Item(source.Name, source == open, help: source.Help)) chosen = source;
        if (catalog.Sources.Count == 0) ui.Paragraph("none found: a public static method of the game that returns a PipelineAsset, or a *.pipeline.json in the content");
        ui.EndPanel();
        if (chosen != null) Open(chosen);

        // The search stays put over the list that scrolls.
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
    void Systems(Rectangle at)
    {
        int head = ui.Row * 3 + 10, groups = rows.Count == 0 ? 0 : rows.Max(r => r.Group);
        ui.BeginPanel("systems head", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label($"{Title}: {rows.Count} systems in tick order, {rows.Count(r => r.Group > 0)} batch in {groups} parallel groups", EditorUi.Ink);
        ui.Text("system search", ref search, "search systems");
        ui.Columns(2);
        if (ui.Button(picked == null ? "no component picked" : picked.Name + "  x", picked != null, "Lets go of the component", enabled: picked != null)) picked = null;
        if (ui.Button("ONLY ITS SYSTEMS", only && picked != null, "Leaves out the systems that do not name the picked component", enabled: picked != null)) only = !only;
        ui.EndPanel();

        ui.BeginPanel("systems", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        var wanted = search.Trim();
        foreach (var category in SystemCatalog.Categories)
        {
            int count = rows.Count(r => r.Category == category);
            if (count == 0 || !ui.Section($"{category} ({count})", EditorUi.Amber)) continue;
            foreach (var row in rows)
            {
                if (row.Category != category || !(row.Entry.Name ?? "").Contains(wanted, StringComparison.OrdinalIgnoreCase)) continue;
                var use = picked != null && row.Facts != null ? row.Facts.Components.GetValueOrDefault(picked) : 0;
                if (picked != null && only && use == 0) continue;
                var ink = row.Facts == null ? EditorUi.Red : picked != null && use == 0 || !row.Entry.Active ? Faint : EditorUi.Ink;
                if (ui.Entry($"{row.Place,4}  {row.Name}", row == selected, ink, use != 0 ? Words(use) : Kind(row), use != 0 ? EditorUi.Amber : EditorUi.Dim,
                    row.Group > 0 ? GroupInks[row.Group % 2] : null, row.Entry.Name)) selected = row;
            }
        }
        ui.EndPanel();
    }

    static string Kind(Row row)
    {
        var words = new List<string>();
        if (!row.Entry.Active) words.Add("off");
        if (row.Entry.NonPausable) words.Add("ticks paused");
        if (row.Facts == null) words.Add("not found");
        else if (row.Group > 0) words.Add($"batch, group {row.Group}");
        else if (row.Facts.Declares) words.Add("jobs");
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

    // ---------------------------------------------------------------- the right: the selected system
    void Details()
    {
        if (selected is not { } row) { ui.Label(rows.Count == 0 ? "" : "click a system"); return; }
        ui.Label(row.Name, row.Facts == null ? EditorUi.Red : EditorUi.Ink);
        ui.Label($"{row.Category}, {row.Place} of {rows.Count(r => r.Category == row.Category)}{(row.Entry.Active ? "" : ", starts off")}{(row.Entry.NonPausable ? ", ticks while paused" : "")}");
        if (row.Facts is not { } facts)
        {
            ui.Paragraph("No loaded assembly has an EcsSystem by this name: this pipeline cannot be built. Was it renamed, or is its assembly missing from codex.project.json?");
            return;
        }
        ui.Label(facts.Type.Namespace ?? "");
        var source = catalog.SourceOf(facts);
        if (source.Path != null && ui.Button($"{Path.GetFileName(source.Path)}:{source.Line}", help: $"Opens {Path.GetRelativePath(project.Root, source.Path)}")) OpenFile(source.Path);
        if (source.Summary.Length > 0) { ui.Space(); ui.Paragraph(source.Summary, EditorUi.Ink); }

        if (ui.Section("HOW IT RUNS"))
        {
            ui.Paragraph(!facts.Batch
                ? facts.Declares ? "It declares what it reads and writes: jobs on other components keep running beside it, and it may leave its own running."
                    : "It declares nothing: every job is finished and every command buffer played back before it ticks."
                : row.GroupSize > 1 ? $"A batch system in parallel group {row.Group}, with {row.GroupSize - 1} more: a thread takes a batch of entities through all of them in order."
                : "A batch system, alone in its group: its entities are worked through on several threads.");
            int gates = facts.Filters.Count(f => f.Gates != false);
            bool sure = facts.Filters.TrueForAll(f => f.Gates != null);
            ui.Paragraph(!sure ? "What gates it is settled when it is made: see its filters." : gates == 0 ? "No filter found that gates it: it ticks every time." : gates == 1 ? "It ticks when its gating filter has an entity." : $"It ticks when any of its {gates} gating filters has an entity.");
        }
        if (row.GroupSize > 1 && ui.Section($"ITS PARALLEL GROUP ({row.GroupSize})"))
            foreach (var other in rows)
                if (other.Group == row.Group && ui.Entry($"{other.Place,4}  {other.Name}", other == row, EditorUi.Ink, help: other.Entry.Name)) selected = other;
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
    }

    static string Names(List<Type> types) => string.Join(", ", types.Select(t => t.Name));

    void OpenFile(string file)
    {
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or IOException) { say($"{file}: {e.Message}", true); }
    }
}
