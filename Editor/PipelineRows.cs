using CodexECS;

namespace CodexEngine.Editor;

/// <summary>One entry of a pipeline at its place: a system, or a group with its rows after it.</summary>
public sealed class PipelineRow
{
    public ESystemCategory Category;
    public PipelineEntry Entry;
    public PipelineRow Parent;
    public int Depth;
    /// <summary>A group's own path; for a system that of the group it stands in, empty for none.</summary>
    public string Path;
    /// <summary>From an included file: shown, not changed here.</summary>
    public bool Included;
    /// <summary>With what the groups above it say.</summary>
    public bool Active, NonPausable;
    /// <summary>A system's number in its category's tick order, from 1.</summary>
    public int Place;
    /// <summary>A group's systems, and the index of the row after its last.</summary>
    public int Systems, End;
    /// <summary>The parallel group of batch systems a system runs in, counted from 1, 0 for none, and how many it has.</summary>
    public int Batch, BatchSize;
    /// <summary>The parallel group whose bar goes through the row: a system's own, or for a group's row one that runs across it.</summary>
    public int Bar;
    /// <summary>A system's stage in its category, from 1: the systems between the same two sync points.</summary>
    public int Stage;
    /// <summary>Why the pipeline synchronizes before it, or null when it does not.</summary>
    public string Sync;
    /// <summary>The systems of its stage it waits for, with the components, services and marks that cause it, and those it can overlap with.</summary>
    public readonly List<(PipelineRow Row, string Causes)> WaitsFor = new();
    public readonly List<PipelineRow> RunsBeside = new();
    /// <summary>What it took, when a profile was given that has it, and whether it is part of its category's critical path.</summary>
    public PipelineProfile.Cost? Took;
    public bool Critical;
    /// <summary>Null for a group, and for a system that no loaded assembly has.</summary>
    public SystemFacts Facts;
    public readonly List<OrderProblem> Problems = new();

    public bool IsGroup => Entry.Group != null;
    public string Name => IsGroup ? Entry.Group : Facts != null ? SystemFacts.NameOf(Facts.Type) : Entry.Name ?? "(no name)";
    public bool Wrong => Problems.Exists(p => p.Error);
}

/// <summary>
/// A pipeline laid out as the rows it is read in, from top to bottom, with what is wrong with its order (the statements are
/// taken from the systems' compiled code: none is constructed).
/// </summary>
public sealed class PipelineRows
{
    public readonly List<PipelineRow> All = new();
    public readonly List<PipelineRow> Systems = new();
    public readonly int BatchGroups;
    /// <summary>The categories with a detached batch system or a job system. In the others every system runs by itself, so their sync points say nothing.</summary>
    public readonly HashSet<ESystemCategory> Staged = new();
    /// <summary>With a profile: what each category took one system after another, and what it would take with unlimited threads.</summary>
    public readonly Dictionary<ESystemCategory, (double Serial, double Least)> Times = new();
    readonly PipelineCatalog catalog;
    readonly List<PipelineRow[]> sequences = new();

    public PipelineRows(PipelineAsset asset, PipelineCatalog catalog, PipelineProfile profile = null)
    {
        this.catalog = catalog;
        foreach (var category in SystemCatalog.Categories)
        {
            // (asked first: a cycle of includes or a file that is gone is one message, and the rows are then laid out without them)
            string broken = null;
            try { asset.Flatten(category, []); }
            catch (Exception e) when (e is InvalidOperationException) { broken = e.Message; }
            int place = 0;
            Add(asset, asset[category], null, "", false, category, broken, ref place);
        }
        Systems.AddRange(All.Where(r => !r.IsGroup));
        BatchGroups = FindBatches();
        foreach (var category in Systems.GroupBy(r => r.Category)) FindStages(category.Key, category.ToArray(), profile);
        foreach (var row in Systems)
            if (row.Facts != null)
                foreach (var (text, component) in row.Facts.Undeclared()) row.Problems.Add(new(false, $"{row.Name} ({row.Category}) {text}.", row.Facts.Type, null, component));
        foreach (var row in Systems.Where(r => r.Facts == null))
            row.Problems.Add(new(true, $"{row.Name} ({row.Category}): no loaded assembly has an EcsSystem by this name.", null, null, null));
        foreach (var twice in Systems.GroupBy(r => (r.Category, r.Entry.Name)).Where(g => g.Count() > 1 && g.Key.Name != typeof(SyncPointSystem).FullName))
            foreach (var row in twice.Skip(1)) row.Problems.Add(new(true, $"{row.Name} stands twice in {row.Category}.", row.Facts?.Type, null, null));
        foreach (var categories in PipelineOrder.Sequences)
        {
            var sequence = categories.SelectMany(c => Systems.Where(r => r.Category == c && r.Facts != null)).ToArray();
            sequences.Add(sequence);
            var problems = new List<OrderProblem>();
            PipelineOrder.Check(sequence.Select(r => r.Facts.OrderOf(r.Path, r.Category, r.Active)).ToList(), problems);
            foreach (var problem in problems) sequence[problem.At].Problems.Add(problem);
            FindUnseenEvents(sequence);
        }
    }

    void Add(PipelineAsset asset, List<PipelineEntry> entries, PipelineRow parent, string path, bool included, ESystemCategory category, string broken, ref int place)
    {
        foreach (var entry in entries)
        {
            if (entry == null) continue;
            var row = new PipelineRow
            {
                Category = category, Entry = entry, Parent = parent, Depth = parent == null ? 0 : parent.Depth + 1, Included = included,
                Path = entry.Group == null ? path : path.Length == 0 ? entry.Group : path + "/" + entry.Group,
                Active = entry.Active && parent?.Active != false, NonPausable = entry.NonPausable || parent?.NonPausable == true,
            };
            All.Add(row);
            if (!row.IsGroup)
            {
                row.Place = ++place;
                row.Facts = catalog.FactsOf(entry.Name);
                for (var up = parent; up != null; up = up.Parent) up.Systems++;
            }
            else if (entry.Children != null) Add(asset, entry.Children, row, row.Path, included, category, broken, ref place);
            else if (broken != null) row.Problems.Add(new(true, broken, null, null, null));
            else if (entry.Include != null)
            {
                var other = asset.Included(entry.Include);
                Add(other, other[category], row, row.Path, true, category, null, ref place);
            }
            row.End = All.Count;
        }
    }

    /// <summary>The batch systems next to each other, as EcsPipeline takes them: one that is off keeps its place, one that does not join starts another group, and a detached one and another never share one. Groups of the tree do not cut them.</summary>
    int FindBatches()
    {
        int group = 0;
        for (int i = 0; i < Systems.Count;)
        {
            if (Systems[i].Facts?.Batch != true) { i++; continue; }
            int end = i + 1;
            while (end < Systems.Count && Systems[end].Category == Systems[i].Category && Systems[end].Facts is { Batch: true, JoinsGroup: true } facts && facts.Detached == Systems[i].Facts.Detached) end++;
            group++;
            for (int size = end - i; i < end; i++) { Systems[i].Batch = Systems[i].Bar = group; Systems[i].BatchSize = size; }
        }
        // The rows of groups between two systems of one batch group carry its bar on.
        int last = 0;
        for (int i = 0; i < All.Count; i++)
        {
            if (!All[i].IsGroup) { last = All[i].Batch; continue; }
            int next = i + 1;
            while (next < All.Count && All[next].IsGroup) next++;
            if (last != 0 && next < All.Count && All[next].Batch == last) All[i].Bar = last;
        }
        return group;
    }

    /// <summary>Where a category synchronizes and what waits for what in it, by the same rules as the pipeline's own.</summary>
    void FindStages(ESystemCategory category, PipelineRow[] systems, PipelineProfile profile)
    {
        if (systems.Any(r => r.Facts?.Kind is SystemKind.Job or SystemKind.DetachedBatch)) Staged.Add(category);
        var stages = new PipelineStages(systems.Select(r => new StageFacts
        {
            Name = r.Name, Kind = r.Facts?.Kind ?? SystemKind.Exclusive, Access = r.Facts?.Access(), Joins = r.Facts?.JoinsGroup != false, SyncPoint = r.Facts?.Type == typeof(SyncPointSystem),
        }).ToList());
        for (int u = 0; u < stages.Units.Count; u++)
        {
            var unit = stages.Units[u];
            if (unit.First > 0) systems[unit.First].Sync = unit.Sync;
            for (int i = unit.First; i < unit.End; i++)
            {
                var row = systems[i];
                row.Stage = unit.Stage;
                foreach (var (other, causes) in unit.Waits)
                    for (int k = stages.Units[other].First; k < stages.Units[other].End; k++) row.WaitsFor.Add((systems[k], string.Join(", ", causes.Select(SystemFacts.NameOf))));
                for (int o = 0; o < stages.Units.Count; o++)
                {
                    var other = stages.Units[o];
                    if (o == u || other.Stage != unit.Stage || !MayOverlap(unit, u, other, o)) continue;
                    for (int k = other.First; k < other.End; k++) row.RunsBeside.Add(systems[k]);
                }
            }
        }
        if (profile == null) return;
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in systems)
        {
            var name = row.Entry.Name ?? "";
            int which = seen.GetValueOrDefault(name);
            seen[name] = which + 1;
            row.Took = profile.Of(category, name, which);
        }
        if (Array.TrueForAll(systems, r => r.Took == null)) return;
        var took = stages.Units.Select(u => systems[u.First..u.End].Sum(r => r.Took?.Took ?? 0)).ToList();
        var path = new List<int>();
        Times[category] = (took.Sum(), stages.CriticalPath(took, path));
        if (Staged.Contains(category)) foreach (int unit in path) foreach (var row in systems[stages.Units[unit].First..stages.Units[unit].End]) row.Critical = true;
    }

    /// <summary>Of two units of a stage, neither waits for the other and the earlier can still be running when the calling thread is at the later.</summary>
    static bool MayOverlap(StageUnit a, int atA, StageUnit b, int atB)
    {
        var (early, late, first) = atA < atB ? (a, b, atA) : (b, a, atB);
        return early.Kind is SystemKind.Job or SystemKind.DetachedBatch && late.Kind is not (SystemKind.Exclusive or SystemKind.Batch) && !late.Waits.Exists(w => w.Unit == first);
    }

    /// <summary>An event is removed at the start of the next tick, so who looks for one before any system makes it never finds it.</summary>
    static void FindUnseenEvents(PipelineRow[] sequence)
    {
        var first = new Dictionary<Type, int>();
        for (int i = 0; i < sequence.Length; i++)
            foreach (var (component, use) in sequence[i].Facts.Components)
                if ((use & ComponentUse.Adds) != 0 && SystemFacts.IsEvent(component)) first.TryAdd(component, i);
        for (int i = 0; i < sequence.Length; i++)
            foreach (var (component, use) in sequence[i].Facts.Components)
                // (the one that removes them looks for those of the tick before)
                if ((use & ComponentUse.With) != 0 && (use & ComponentUse.Removes) == 0 && first.TryGetValue(component, out int maker) && i < maker && sequence[i].Active)
                    sequence[i].Problems.Add(new(false,
                        $"{sequence[i].Name} ({sequence[i].Category}) looks for the event {component.Name}, which {sequence[maker].Name} is the first to add, after it: it never sees one, the event is removed at the start of the next tick.",
                        sequence[i].Facts.Type, sequence[maker].Facts.Type, component) { At = i });
    }

    // ---------------------------------------------------------------- who gives what to whom
    /// <summary>The system whose mark a row finds: the last active one before it that makes it, or null.</summary>
    public PipelineRow GiverOf(PipelineRow row, Type mark)
    {
        var sequence = SequenceOf(row);
        for (int i = Array.IndexOf(sequence, row) - 1; i >= 0; i--) if (sequence[i].Active && sequence[i].Facts.Makes.Contains(mark)) return sequence[i];
        return null;
    }

    /// <summary>The active systems that find the mark a row makes: those before the next one that makes it.</summary>
    public List<PipelineRow> TakersOf(PipelineRow row, Type mark)
    {
        var takers = new List<PipelineRow>();
        var sequence = SequenceOf(row);
        for (int i = Array.IndexOf(sequence, row) + 1; i > 0 && i < sequence.Length; i++)
        {
            if (!sequence[i].Active) continue;
            if (sequence[i].Facts.Needs.Exists(n => n.Mark == mark)) takers.Add(sequence[i]);
            if (sequence[i].Facts.Makes.Contains(mark) || sequence[i].Facts.Ends.Contains(mark)) break;
        }
        return takers;
    }

    PipelineRow[] SequenceOf(PipelineRow row) => sequences.Find(s => Array.IndexOf(s, row) >= 0) ?? [];

    public IEnumerable<PipelineRow> Below(PipelineRow group)
    {
        for (int i = All.IndexOf(group) + 1; i < group.End; i++) if (!All[i].IsGroup) yield return All[i];
    }

    /// <summary>A group's marks taken together: what it makes, what is made and needed inside it, and what it needs from outside with the first of its systems that does.</summary>
    public (List<Type> Makes, List<Type> Inside, List<(Type Mark, PipelineRow By)> Outside) MarksOf(PipelineRow group)
    {
        var (makes, inside, outside) = (new List<Type>(), new List<Type>(), new List<(Type Mark, PipelineRow By)>());
        foreach (var row in Below(group))
        {
            if (row.Facts == null || !row.Active) continue;
            foreach (var (mark, _) in row.Facts.Needs)
                if (makes.Contains(mark)) { if (!inside.Contains(mark)) inside.Add(mark); }
                else if (!outside.Exists(o => o.Mark == mark)) outside.Add((mark, row));
            foreach (var mark in row.Facts.Makes) if (!makes.Contains(mark)) makes.Add(mark);
        }
        return (makes, inside, outside);
    }
}

/// <summary>Pipelines from the command line, with no window: for builds, scripts and agents.</summary>
public static class PipelineTools
{
    /// <summary>
    /// Prints what is wrong with the order of every pipeline found, or of those whose name begins with
    /// <paramref name="wanted"/>. 1 when one has an error (it could not be built) or there is none.
    /// </summary>
    public static int Check(PipelineCatalog catalog, string wanted)
    {
        int seen = 0, bad = 0;
        foreach (var source in catalog.Sources)
        {
            if (wanted != null && !source.Name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)) continue;
            seen++;
            PipelineRows rows;
            try { rows = new PipelineRows(source.Open(), catalog); }
            // (the game's own code makes the list: whatever it throws is the message)
            catch (Exception e) { bad++; Console.WriteLine($"BAD  {source.Name}: {e.Message}"); continue; }
            var problems = rows.All.SelectMany(r => r.Problems).ToList();
            int errors = problems.Count(p => p.Error);
            if (errors > 0) bad++;
            Console.WriteLine($"{(errors > 0 ? "BAD " : "ok  ")} {source.Name}: {rows.Systems.Count} systems, {errors} errors, {problems.Count - errors} warnings");
            foreach (var problem in problems.OrderByDescending(p => p.Error)) Console.WriteLine($"  {(problem.Error ? "error  " : "warning")} {problem.Text}");
        }
        Console.WriteLine(seen == 0 ? $"no pipelines{(wanted == null ? "" : $" named {wanted}...")}" : $"{seen} pipelines, {bad} bad");
        return seen > 0 && bad == 0 ? 0 : 1;
    }
}
