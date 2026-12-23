using CodexECS;
using CodexEngine.Editor;

namespace CodexEngine.Tests;

// The editor tells an event by these names alone; the engine's own are in CodexNetworking.
[Flags] enum MadeUpFlags { None = 0, Predicted = 1, Event = 16 }
[AttributeUsage(AttributeTargets.Struct)] sealed class ReplicatedAttribute(MadeUpFlags flags = MadeUpFlags.None) : Attribute { public readonly MadeUpFlags Flags = flags; }
[Replicated(MadeUpFlags.Predicted | MadeUpFlags.Event)] struct Bang : IComponent { }
[Replicated(MadeUpFlags.Predicted)] struct Lasting : IComponent { }

sealed class BangMaker(EcsWorld world) : EcsSystem
{
    readonly EcsFilter all = world.Filter().With<TreeMark>().Build();
    public override void Tick(EcsWorld world) { foreach (var entity in all) { world.Add(entity, new Bang()); world.Add(entity, new Lasting()); } }
}
sealed class BangListener(EcsWorld world) : EcsSystem { public readonly EcsFilter Bangs = world.Filter().With<Bang>().Build(), Lasting = world.Filter().With<Lasting>().Build(); }
sealed class BangSweeper(EcsWorld world) : EcsSystem
{
    readonly EcsFilter all = world.Filter().With<Bang>().Build();
    public override void Tick(EcsWorld world) { foreach (var entity in all) world.Remove<Bang>(entity); }
}
sealed class Stater : EcsSystem { public Stater(EcsWorld world) => Order().Needs<GridBuilt>().Needs<PathsFound>(optional: true).Makes<TreeMark>().Ends<Bang>().After<GridSystem>().Before<GridReader>(); }

struct Shown : IComponent { public int Value; }
struct Hidden : IComponent { public int Value; }
sealed class ShownService { }

[System(ESystemCategory.FixedUpdate)]
public sealed class EditorJob : EcsJobSystem
{
    readonly ComponentsPool<Shown> shown;
    public EditorJob(EcsWorld world) { shown = Write<Shown>(world); ReadService<ShownService>(world); }
    protected override void Run(EntityCommandBuffer commands) { if (shown.Has(1)) shown[1].Value++; commands.Set(1, new Hidden { Value = 3 }); }
}

[System(ESystemCategory.FixedUpdate)]
public sealed class EditorDetached : EcsBatchSystem
{
    readonly ComponentsPool<Hidden> hidden;
    public override EcsFilter Entities { get; }
    // (the planted fault: it reads Shown, as it says, and sets Hidden, which it does not)
    public EditorDetached(EcsWorld world) { Declare().Read<Shown>().Detached(); hidden = world.GetComponentsPool<Hidden>(); Entities = world.Filter().With<Hidden>().Build(); }
    public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands) { foreach (int id in batch) hidden[id].Value = 2; }
}

[System(ESystemCategory.FixedUpdate)]
public sealed class EditorInTurn : EcsSystem { public EditorInTurn(EcsWorld world) => WriteService<ShownService>(world); }

/// <summary>What the native editor does with pipelines, without its window: the document of a file, and its rows.</summary>
static class PipelineEditorTests
{
    const ESystemCategory Fixed = ESystemCategory.FixedUpdate;

    /// <summary>A project of its own in a folder that is gone after.</summary>
    static void In(Action<string, EditorProject> what)
    {
        var root = Directory.CreateTempSubdirectory("codex-pipelines-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, EditorProject.FileName), "{}");
            Directory.CreateDirectory(Path.Combine(root, "Content"));
            what(Path.Combine(root, "Content"), new EditorProject(root));
        }
        finally { Directory.Delete(root, true); }
    }

    static string Put(string content, string key, PipelineAsset asset)
    {
        var path = PipelineDocument.PathOf(content, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        asset.Save(path);
        return path;
    }

    /// <summary>T00, Frame { T01, Shadows { T02, T03 }, T04 }, T05.</summary>
    static PipelineAsset TwoLevels()
    {
        var asset = new PipelineAsset().Add<T00>(Fixed);
        var frame = asset.Group(Fixed, "Frame").Add<T01>();
        frame.Group("Shadows").Add<T02>().Add<T03>();
        frame.Add<T04>();
        return asset.Add<T05>(Fixed);
    }

    /// <summary>A category as "T00 Frame(T01 Shadows(T02 T03) T04) T05".</summary>
    static string Tree(List<PipelineEntry> entries) => string.Join(" ", entries.Select(e =>
        e.Group == null ? e.Name[(e.Name.LastIndexOf('.') + 1)..] : e.Include != null ? $"{e.Group}<{e.Include}>" : $"{e.Group}({Tree(e.Children)})"));
    static string Tree(PipelineDocument d) => Tree(d.Asset[Fixed]);

    static PipelineEntry Named(PipelineDocument d, string name)
    {
        PipelineEntry Look(List<PipelineEntry> list) => list.Select(e => (e.Group ?? e.Name).EndsWith(name) ? e : e.Children != null ? Look(e.Children) : null).FirstOrDefault(e => e != null);
        return Look(d.Asset[Fixed]) ?? throw new TestFailure("no entry " + name);
    }

    static void Pick(PipelineDocument d, params string[] names) { d.Select(null); foreach (var name in names) d.Pick(Named(d, name)); }

    static void Done(string why, PipelineDocument d, string tree, string what)
    {
        Check.That(why == null, $"{what}: refused: {why}");
        Check.That(Tree(d) == tree, $"{what}: {Tree(d)} (expected {tree})");
        d.Settle();
    }

    static void Refused(string why, PipelineDocument d, string tree, string what)
    {
        Check.That(why != null, what + " must be refused");
        Check.That(Tree(d) == tree, $"{what}: refused, yet it changed: {Tree(d)}");
    }

    const string Start = "T00 Frame(T01 Shadows(T02 T03) T04) T05";

    [Test] public static void DocumentEditsATree() => In((content, project) =>
    {
        Put(content, "Pipelines/two", TwoLevels());
        var d = new PipelineDocument(content, "Pipelines/two");
        Check.That(Tree(d) == Start && !d.Dirty && !d.CanUndo, "opens as it is, with nothing to save");

        Pick(d, "T01");
        Done(d.AddSystem(Fixed, typeof(T06).FullName), d, "T00 Frame(T01 T06 Shadows(T02 T03) T04) T05", "a system after the selected one, in its group");
        Pick(d, "Shadows");
        Done(d.AddSystem(Fixed, typeof(T07).FullName), d, "T00 Frame(T01 T06 Shadows(T02 T03 T07) T04) T05", "a system into the selected group");
        Refused(d.AddSystem(Fixed, typeof(T00).FullName), d, "T00 Frame(T01 T06 Shadows(T02 T03 T07) T04) T05", "a system that is there already");
        Pick(d, "T03", "T02");
        Done(d.GroupSelected("Pair"), d, "T00 Frame(T01 T06 Shadows(Pair(T02 T03) T07) T04) T05", "neighbours become a group, in their order");
        Pick(d, "T00", "T05");
        Refused(d.GroupSelected("Far"), d, "T00 Frame(T01 T06 Shadows(Pair(T02 T03) T07) T04) T05", "entries apart as one group");
        Pick(d, "Pair");
        Done(d.Rename("Two"), d, "T00 Frame(T01 T06 Shadows(Two(T02 T03) T07) T04) T05", "a new name");
        Refused(d.Rename("a/b"), d, "T00 Frame(T01 T06 Shadows(Two(T02 T03) T07) T04) T05", "a name that is a path");
        Check.That(d.Selected?.Group == "Two", "what was selected still is after a refusal");
        d.SetActive(false); d.SetNonPausable(true); d.Settle();
        Done(d.Ungroup(), d, "T00 Frame(T01 T06 Shadows(T02 T03 T07) T04) T05", "a group taken apart");
        Check.That(!Named(d, "T02").Active && Named(d, "T03").NonPausable && Named(d, "T07").Active, "the entries keep what their group said");
        Pick(d, "T06");
        Done(d.Delete(), d, "T00 Frame(T01 Shadows(T02 T03 T07) T04) T05", "a system deleted");
        Check.That(d.Selected?.Group == "Shadows", "then the next one is selected");
        Pick(d, "Frame", "T02");
        Done(d.Delete(), d, "T00 T05", "a group deleted with all in it");
        Done(d.AddGroup(Fixed, "Empty"), d, "T00 T05 Empty()", "an empty group after the selected one");
        Pick(d, "T05");
        Refused(d.AddGroup(Fixed, "Empty"), d, "T00 T05 Empty()", "a second group of the name in one list");
    });

    [Test] public static void RowsShowStages() => In((content, project) =>
    {
        var asset = new PipelineAsset().Add<EditorJob>(Fixed).Add<EditorDetached>(Fixed).Add<EditorInTurn>(Fixed).Add<SyncPointSystem>(Fixed).Add<T00>(Fixed).Add<SyncPointSystem>(Fixed);
        static string Line(Type system, int took) => $"{{\"Name\":\"{system.FullName}\",\"Runs\":10,\"Microseconds\":{took}}}";
        var profile = PipelineProfile.Parse("{\"FixedUpdate\":{\"Ticks\":10,\"Systems\":[" + string.Join(',', Line(typeof(EditorJob), 5), Line(typeof(EditorDetached), 7), Line(typeof(EditorInTurn), 2)) + "]}}");
        var rows = new PipelineRows(asset, new PipelineCatalog(project), profile);
        PipelineRow job = rows.Systems[0], detached = rows.Systems[1], turn = rows.Systems[2], sync = rows.Systems[3];
        Check.That(rows.Staged.Contains(Fixed), "a job system makes stages");
        Check.That(job.Facts.Kind == SystemKind.Job && detached.Facts.Kind == SystemKind.DetachedBatch && turn.Facts.Kind == SystemKind.InTurn && sync.Facts.Kind == SystemKind.Exclusive, "the kinds");
        Check.That(detached.WaitsFor.Count == 1 && detached.WaitsFor[0].Row == job && detached.WaitsFor[0].Causes == nameof(Shown), "the batches wait for the job's Shown");
        Check.That(turn.WaitsFor.Count == 1 && turn.WaitsFor[0].Causes == nameof(ShownService), "the system in turn for its service");
        Check.That(turn.RunsBeside.Count == 1 && turn.RunsBeside[0] == detached && detached.RunsBeside.Contains(turn) && job.RunsBeside.Count == 0, "and it runs beside the batches");
        Check.That(job.Stage == 1 && turn.Stage == 1 && turn.Sync == null && sync.Sync != null && sync.Stage == 2, "a sync point ends the stage");
        Check.That(!rows.Systems.Exists(r => r.Wrong), "two sync points are no error");
        Check.That(detached.Problems.Exists(p => !p.Error && p.Mark == typeof(Hidden) && p.Text.Contains("Write<Hidden>")), "the undeclared write is a warning");
        Check.That(!job.Problems.Exists(p => p.Mark == typeof(Hidden)), "a value made for a command is not");
        Check.That(job.Critical && detached.Critical && !turn.Critical && rows.Times[Fixed] == (14, 12), $"the critical path: {rows.Times[Fixed]}");
    });

    [Test] public static void DocumentMovesEntries() => In((content, project) =>
    {
        Put(content, "two", TwoLevels());
        var d = new PipelineDocument(content, "two");
        Pick(d, "T04");
        Done(d.Move(-1), d, "T00 Frame(T01 T04 Shadows(T02 T03)) T05", "up over a group");
        Pick(d, "T02", "T03");
        Done(d.Move(1), d, "T00 Frame(T01 T04 Shadows() T02 T03) T05", "two out of the end of their group");
        Done(d.Move(1), d, "T00 Frame(T01 T04 Shadows()) T02 T03 T05", "and of the one above");
        Done(d.Move(1), d, "T00 Frame(T01 T04 Shadows()) T05 T02 T03", "and down");
        Refused(d.Move(1), d, "T00 Frame(T01 T04 Shadows()) T05 T02 T03", "past the end");
        Done(d.MoveTo(Named(d, "Shadows"), PipelineDrop.Into), d, "T00 Frame(T01 T04 Shadows(T02 T03)) T05", "dropped into a group");
        Pick(d, "T05");
        Done(d.MoveTo(Named(d, "T02"), PipelineDrop.After), d, "T00 Frame(T01 T04 Shadows(T02 T05 T03))", "dropped between rows of a group");
        Pick(d, "Frame");
        Refused(d.MoveTo(Named(d, "T05"), PipelineDrop.Before), d, "T00 Frame(T01 T04 Shadows(T02 T05 T03))", "a group into itself");
        Done(d.MoveTo(Named(d, "T00"), PipelineDrop.Before), d, "Frame(T01 T04 Shadows(T02 T05 T03)) T00", "a group before a system");
        Pick(d, "Shadows");
        Check.That(d.MoveTo(ESystemCategory.Update) == null && Tree(d.Asset[ESystemCategory.Update]) == "Shadows(T02 T05 T03)", "to another category");
    });

    [Test] public static void DocumentStepsBackAndForward() => In((content, project) =>
    {
        Put(content, "two", TwoLevels());
        var d = new PipelineDocument(content, "two");
        Pick(d, "T01");
        d.Settle();
        d.Delete(); d.Settle();
        Pick(d, "Shadows"); d.Settle();
        d.Ungroup(); d.Settle();
        const string end = "T00 Frame(T02 T03 T04) T05";
        Check.That(Tree(d) == end, Tree(d));
        d.Undo();
        Check.That(Tree(d) == "T00 Frame(Shadows(T02 T03) T04) T05" && d.Selected?.Group == "Shadows", $"one back, its selection too: {Tree(d)}");
        d.Undo();
        Check.That(Tree(d) == Start && d.Selected?.Name == typeof(T01).FullName && !d.Dirty && !d.CanUndo, "both back: as the file is");
        d.Redo(); d.Redo();
        Check.That(Tree(d) == end && !d.CanRedo, "and forward");
        d.Undo();
        Pick(d, "T05"); d.Delete(); d.Settle();
        Check.That(!d.CanRedo, "a change drops what was ahead");
        for (int i = 0; i < 320; i++) { Pick(d, "T00"); d.SetActive(i % 2 != 0); d.Settle(); }
        int steps = 0;
        while (d.CanUndo) { d.Undo(); steps++; }
        Check.That(steps == 300, $"at most 300 steps are kept, not {steps}");
    });

    [Test] public static void DocumentSavesAndReloads() => In((content, project) =>
    {
        var path = Put(content, "two", TwoLevels());
        File.WriteAllText(path, File.ReadAllText(path).ReplaceLineEndings("\n") + "\n");
        var d = new PipelineDocument(content, "two");
        Check.That(!d.Dirty, "line ends are no change");
        Pick(d, "Shadows");
        d.SetNonPausable(true); d.Settle();
        Check.That(d.Dirty && d.Save(false).Done && !d.Dirty, "saves");
        var text = File.ReadAllText(path);
        Check.That(!text.Contains('\r') && text.EndsWith("}\n"), "the file's line ends stay");
        Check.That(Directory.GetFiles(content).Length == 1, "nothing is left beside it");
        var again = new PipelineDocument(content, "two");
        Check.That(Tree(again) == Start && Named(again, "Shadows").NonPausable, "reads back the same");

        File.WriteAllText(path, new PipelineAsset().Add<T09>(Fixed).ToJson());
        Pick(d, "T00"); d.Delete(); d.Settle();
        Check.That(!d.Save(false).Done && File.ReadAllText(path).Contains("T09"), "refuses a file that changed on disk");
        d.Reload();
        Check.That(Tree(d) == "T09" && !d.Dirty, "reloads");
        d.Undo();
        Check.That(Tree(d) == "Frame(T01 Shadows(T02 T03) T04) T05" && d.Dirty, "what was there comes back with undo");
        File.WriteAllText(path, "{}");
        Check.That(d.Save(true).Done && File.ReadAllText(path).Contains("Shadows"), "overwrites when told to");

        Pick(d, "T05"); d.Delete();
        var unsaved = d.Pending();
        Check.That(unsaved != null, "there is something to keep");
        var taken = new PipelineDocument(content, "two", unsaved);
        Check.That(Tree(taken) == "Frame(T01 Shadows(T02 T03) T04)" && taken.Dirty && taken.CanUndo, "taken up as a change over the file");

        var fresh = new PipelineDocument(content, "Pipelines/new");
        Check.That(fresh.Dirty && fresh.Save(false).Done && PipelineAsset.Load(fresh.FilePath)[Fixed].Count == 0, "a new, empty file");
    });

    [Test] public static void DocumentIncludesOtherFiles() => In((content, project) =>
    {
        Put(content, "Pipelines/main", new PipelineAsset().Add<T00>(Fixed));
        Put(content, "Pipelines/weather", new PipelineAsset().Add<T10>(Fixed).Add<T11>(Fixed));
        var back = new PipelineAsset();
        back[Fixed].Add(new PipelineEntry { Group = "Main", Include = "main" });
        Put(content, "Pipelines/ring", back);
        Put(content, "Pipelines/again", new PipelineAsset().Add<T00>(Fixed));
        var d = new PipelineDocument(content, "Pipelines/main");
        Done(d.AddInclude(Fixed, "Weather", "weather"), d, "T00 Weather<weather>", "a file beside it");
        Refused(d.AddInclude(Fixed, "Again", "again"), d, "T00 Weather<weather>", "a file with a system that is there");
        Refused(d.AddInclude(Fixed, "Gone", "gone"), d, "T00 Weather<weather>", "a file that is not there");
        Pick(d, "T00");
        Refused(d.MoveTo(Named(d, "Weather"), PipelineDrop.Into), d, "T00 Weather<weather>", "a system into another file's entries");
        Pick(d, "Weather");
        Refused(d.Ungroup(), d, "T00 Weather<weather>", "another file's entries taken apart");
        Check.That(d.Save(false).Done, "saves");
        var ring = new PipelineDocument(content, "Pipelines/main");
        Refused(ring.AddInclude(Fixed, "Ring", "ring"), ring, "T00 Weather<weather>", "a ring of files");

        var rows = new PipelineRows(ring.Asset, new PipelineCatalog(project));
        Check.That(string.Join(" ", rows.All.Select(r => $"{r.Name}:{r.Depth}{(r.Included ? "i" : "")}")) == "T00:0 Weather:0 T10:1i T11:1i", "the included rows are marked");
        Check.That(ring.Find(rows.All[2].Entry) == null, "and are none of the document's");

        File.Delete(PipelineDocument.PathOf(content, "Pipelines/weather"));
        rows = new PipelineRows(new PipelineDocument(content, "Pipelines/main").Asset, new PipelineCatalog(project));
        Check.That(rows.All.Count == 2 && rows.All[1].Wrong, "a file gone since is an error on its group's row, not the end of the view");
    });

    [Test] public static void RowsFollowTheTree() => In((content, project) =>
    {
        var asset = new PipelineAsset().Add<T00>(Fixed);
        var frame = asset.Group(Fixed, "Frame").Add<BatchA>();
        var inner = frame.Group("Inner", nonPausable: true).Add<BatchB>().Add<T01>();
        asset.Find(Fixed, "Frame").Active = false;
        var rows = new PipelineRows(asset, new PipelineCatalog(project));
        Check.That(string.Join(" ", rows.All.Select(r => $"{r.Name}:{r.Depth}:{r.Place}")) == "T00:0:1 Frame:0:0 BatchA:1:2 Inner:1:0 BatchB:2:3 T01:2:4", string.Join(" ", rows.All.Select(r => $"{r.Name}:{r.Depth}:{r.Place}")));
        var (group, a, below, b, last) = (rows.All[1], rows.All[2], rows.All[3], rows.All[4], rows.All[5]);
        Check.That(group.Systems == 3 && below.Systems == 2 && group.End == 6 && below.Path == "Frame/Inner" && b.Path == "Frame/Inner", "what a group has");
        Check.That(rows.BatchGroups == 1 && a.Batch == 1 && b.Batch == 1 && a.BatchSize == 2 && below.Bar == 1 && group.Bar == 0 && last.Batch == 0, "a parallel group runs on through a group's border");
        Check.That(rows.All[0].Active && !a.Active && !b.Active && b.NonPausable && !a.NonPausable && b.Entry.Active, "flags come down from the groups");
        Check.That(rows.All.TrueForAll(r => r.Problems.Count == 0), "nothing is wrong");
    });

    [Test] public static void OrderIsReadFromCompiledCode() => In((content, project) =>
    {
        var catalog = new PipelineCatalog(project);
        var facts = catalog.FactsOf(typeof(Stater).FullName);
        Check.That(facts.Needs.SequenceEqual([(typeof(GridBuilt), false), (typeof(PathsFound), true)]), "needs: " + string.Join(", ", facts.Needs));
        Check.That(facts.Makes.SequenceEqual([typeof(TreeMark)]) && facts.Ends.SequenceEqual([typeof(Bang)]), "makes and ends");
        Check.That(facts.After.SequenceEqual([typeof(GridSystem)]) && facts.Before.SequenceEqual([typeof(GridReader)]), "after and before");

        // The same verdict as building it gives.
        var asset = new PipelineAsset();
        asset.Group(Fixed, "Grid").Add<GridReader>().Add<GridSystem>();
        var rows = new PipelineRows(asset, catalog);
        var reader = rows.Systems[0];
        Check.That(reader.Wrong && reader.Problems.Count == 1 && reader.Problems[0].Mark == typeof(GridBuilt), "the error is on the row of the system that has it");
        string thrown = null;
        try { asset.Build(new EcsWorld()); } catch (PipelineOrderException e) { thrown = e.Message; }
        Check.That(thrown?.Contains(reader.Problems[0].Text) == true, $"{reader.Problems[0].Text} <> {thrown}");
        var (makes, inside, outside) = rows.MarksOf(rows.All[0]);
        Check.That(makes.SequenceEqual([typeof(GridBuilt)]) && inside.Count == 0 && outside.Count == 1 && outside[0].By == reader, "a need met too late is one from outside");

        asset = new PipelineAsset().Add<GridSystem>(Fixed).Add<GridReader>(Fixed).Add<GridGuest>(ESystemCategory.LateFixedUpdate);
        rows = new PipelineRows(asset, catalog);
        Check.That(rows.All.TrueForAll(r => r.Problems.Count == 0), "in order");
        Check.That(rows.GiverOf(rows.Systems[1], typeof(GridBuilt)) == rows.Systems[0] && rows.TakersOf(rows.Systems[0], typeof(GridBuilt)).SequenceEqual(rows.Systems.Skip(1)), "who gives it and who takes it, over both fixed categories");
    });

    [Test] public static void AnEventNobodySeesIsAWarning() => In((content, project) =>
    {
        var catalog = new PipelineCatalog(project);
        Check.That(SystemFacts.IsEvent(typeof(Bang)) && !SystemFacts.IsEvent(typeof(Lasting)) && !SystemFacts.IsEvent(typeof(TreeMark)), "an event is told by its attribute");
        var rows = new PipelineRows(new PipelineAsset().Add<BangSweeper>(Fixed).Add<BangListener>(Fixed).Add<BangMaker>(Fixed), catalog);
        var problem = rows.Systems[1].Problems.Single();
        Check.That(!problem.Error && problem.Mark == typeof(Bang) && problem.Text.Contains("it never sees one"), problem.Text);
        Check.That(rows.Systems[0].Problems.Count == 0, "the one that removes them looks for the last tick's");
        rows = new PipelineRows(new PipelineAsset().Add<BangMaker>(Fixed).Add<BangListener>(Fixed), catalog);
        Check.That(rows.Systems.TrueForAll(r => r.Problems.Count == 0), "after the one that makes them it sees them");
    });
}
