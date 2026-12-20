using CodexECS;
using CodexEngine.Runtime;

namespace CodexEngine.Tests;

struct GridBuilt { }
struct PathsFound { }

sealed class GridSystem : EcsSystem { public GridSystem(EcsWorld world) => Order().Makes<GridBuilt>(); }
sealed class GridReader : EcsSystem { public GridReader(EcsWorld world) => Order().Needs<GridBuilt>(); }
sealed class GridGuest : EcsSystem { public GridGuest(EcsWorld world) => Order().Needs<GridBuilt>(optional: true); }
sealed class GridFollower : EcsSystem { public GridFollower(EcsWorld world) => Order().After<GridSystem>(); }
sealed class GridSpoiler : EcsSystem { public GridSpoiler(EcsWorld world) => Order().Ends<GridBuilt>(); }
[System(ESystemCategory.Update | ESystemCategory.Draw)] sealed class PictureSystem(EcsWorld world) : EcsSystem { public readonly EcsWorld Made = world; }

/// <summary>What systems state about their order, against the order they are listed in.</summary>
static class PipelineOrderTests
{
    const ESystemCategory Fixed = ESystemCategory.FixedUpdate, Late = ESystemCategory.LateFixedUpdate;

    static readonly Type Grid = typeof(GridBuilt), Paths = typeof(PathsFound);
    static readonly Type A = typeof(T00), B = typeof(T01), C = typeof(T02);

    static OrderFacts Of(Type system, Type[] needs = null, Type[] maybe = null, Type[] makes = null, Type[] ends = null,
        Type[] after = null, Type[] before = null, bool active = true, ESystemCategory category = Fixed) => new()
    {
        System = system, Path = "", Category = category, Active = active,
        Needs = (needs ?? []).Select(t => (t, false)).Concat((maybe ?? []).Select(t => (t, true))).ToList(),
        Makes = makes?.ToList(), Ends = ends?.ToList(), After = after?.ToList(), Before = before?.ToList()
    };

    /// <summary>The sequence has exactly this one problem, about these types, and its text names them.</summary>
    static void One(string what, bool error, Type system, Type other, Type mark, params OrderFacts[] sequence)
    {
        var problems = new List<OrderProblem>();
        PipelineOrder.Check(sequence, problems);
        string all = string.Join(" | ", problems.Select(p => p.Text));
        Check.That(problems.Count == 1, $"{what}: one problem, not {problems.Count}: {all}");
        var p = problems[0];
        Check.That(p.Error == error && p.System == system && p.Other == other && p.Mark == mark, $"{what}: {p}");
        foreach (var named in new[] { system, other, mark })
            Check.That(named == null || p.Text.Contains(named.Name), $"{what}: the text names {named?.Name}: {p.Text}");
    }

    static void None(string what, params OrderFacts[] sequence)
    {
        var problems = new List<OrderProblem>();
        PipelineOrder.Check(sequence, problems);
        Check.That(problems.Count == 0, $"{what}: {string.Join(" | ", problems.Select(p => p.Text))}");
    }

    static string Fails(Action act, string what)
    {
        try { act(); }
        catch (PipelineOrderException e)
        {
            Check.That(e.Problems.Count > 0 && e.Problems.All(p => p.Error && e.Message.Contains(p.Text)), $"{what}: the message lists the errors");
            return e.Message;
        }
        Check.That(false, what + " must fail");
        return null;
    }

    [Test]
    public static void ANeedIsMetByAnEarlierMaker()
    {
        None("made, then needed by two", Of(A, makes: [Grid]), Of(B, needs: [Grid]), Of(C, needs: [Grid]));
        One("needed, made later", true, A, B, Grid, Of(A, needs: [Grid]), Of(B, makes: [Grid]));
        One("needed, never made", true, A, null, Grid, Of(A, needs: [Grid]), Of(B));
        One("needed, its maker is off", true, B, A, Grid, Of(A, makes: [Grid], active: false), Of(B, needs: [Grid]));
        One("needed by the one that makes it", true, A, A, Grid, Of(A, needs: [Grid], makes: [Grid]));
        None("a system that is off states nothing", Of(A, needs: [Grid], active: false), Of(B));
    }

    [Test]
    public static void ANeedIsNotMetOnceEnded()
    {
        One("made, ended, needed", true, C, B, Grid, Of(A, makes: [Grid]), Of(B, needs: [Grid], ends: [Grid]), Of(C, needs: [Grid]));
        None("ended and made anew by one system", Of(A, makes: [Grid]), Of(B, needs: [Grid], ends: [Grid], makes: [Grid]), Of(C, needs: [Grid]));
        One("ended, never made", false, A, null, Grid, Of(A, ends: [Grid]));
        One("ended twice", false, C, B, Grid, Of(A, makes: [Grid]), Of(B, needs: [Grid], ends: [Grid]), Of(C, ends: [Grid]));
    }

    [Test]
    public static void AnOptionalNeedIsAskedOnlyWithAMaker()
    {
        None("no maker", Of(A, maybe: [Grid]));
        None("the maker is off", Of(A, maybe: [Grid]), Of(B, makes: [Grid], active: false));
        None("met", Of(A, makes: [Grid]), Of(B, maybe: [Grid]));
        One("made later", true, A, B, Grid, Of(A, maybe: [Grid]), Of(B, makes: [Grid]));
    }

    [Test]
    public static void WorkForNobodyIsAWarning()
    {
        One("made and never needed", false, A, null, Grid, Of(A, makes: [Grid]), Of(B));
        One("made twice", false, B, A, Grid, Of(A, makes: [Grid]), Of(B, makes: [Grid]), Of(C, needs: [Grid]));
        None("made again after it was needed", Of(A, makes: [Grid]), Of(B, needs: [Grid]), Of(C, makes: [Grid]), Of(typeof(T03), needs: [Grid]));
    }

    [Test]
    public static void AfterAndBeforeHoldWhenBothAreListed()
    {
        None("after, right", Of(A), Of(B, after: [A]));
        None("before, right", Of(A, before: [B]), Of(B));
        None("the other is not listed", Of(A, after: [C], before: [B]));
        None("the other is off", Of(A, after: [B]), Of(B, active: false));
        One("after, wrong", true, A, B, null, Of(A, after: [B]), Of(B));
        One("before, wrong", true, B, A, null, Of(A), Of(B, before: [A]));
    }

    [Test]
    public static void ASystemInACategoryNotItsOwnIsAWarning()
    {
        One("listed in FixedUpdate", false, typeof(PictureSystem), null, null, Of(typeof(PictureSystem)));
        None("listed in Draw", Of(typeof(PictureSystem), category: ESystemCategory.Draw));
        None("a pipeline whose groups are not categories", Of(typeof(PictureSystem), category: 0));
    }

    [Test]
    public static void MarksCarryWithinASequenceOnly()
    {
        using (var pipeline = new PipelineAsset().Add<GridReader>(Late).Add<GridSystem>(Fixed).Build(new EcsWorld()))
            Check.That(pipeline.OrderWarnings.Count == 0, "FixedUpdate makes what LateFixedUpdate needs");
        using (new PipelineAsset().Add<GridSystem>(ESystemCategory.Update).Add<GridReader>(ESystemCategory.Draw).Build(new EcsWorld())) { }
        string message = Fails(() => new PipelineAsset().Add<GridSystem>(Fixed).Add<GridReader>(ESystemCategory.Update).Build(new EcsWorld()),
            "a need across two sequences");
        Check.That(message.Contains(nameof(GridReader)) && message.Contains(nameof(GridBuilt)), message);
        var listed = PipelineOrder.Sequences.SelectMany(s => s).ToList();
        Check.That(listed.Count == listed.Distinct().Count() && SystemCatalog.Categories.Except(listed).SequenceEqual([ESystemCategory.Reactive]),
            "every category but Reactive is in one sequence");
    }

    [Test]
    public static void BuildChecksTheTreeAndItsSubsets()
    {
        var asset = new PipelineAsset();
        asset.Group(Fixed, "Sense").Add<GridSystem>();
        asset.Group(Fixed, "Think").Add<GridGuest>().Add<GridReader>();
        using (asset.Build(new EcsWorld())) { }
        using (asset.Where(type => type == typeof(GridGuest)).Build(new EcsWorld())) { }
        string message = Fails(() => asset.Where(type => type != typeof(GridSystem)).Build(new EcsWorld()), "a subset without the maker");
        Check.That(message.Contains("GridReader (FixedUpdate Think)") && !message.Contains(nameof(GridGuest)), "only the plain need fails: " + message);

        asset[Fixed].Reverse();
        message = Fails(() => asset.Build(new EcsWorld()), "the groups swapped");
        Check.That(message.Contains("GridSystem (FixedUpdate Sense)") && message.Split('\n').Length == 3, "both needs, a line each: " + message);
        asset.CheckOrder = false;
        using (asset.Build(new EcsWorld())) { }
        using (asset.Where(type => true).Build(new EcsWorld())) { }

        asset = new PipelineAsset().Add<GridSystem>(Fixed, active: false).Add<GridReader>(Fixed);
        Fails(() => asset.Build(new EcsWorld()), "a maker that starts off");
        asset = new PipelineAsset().Add<GridSystem>(Fixed).Add<PictureSystem>(Fixed);
        using (var odd = asset.Build(new EcsWorld()))
            Check.That(odd.OrderWarnings.Count == 2 && odd.OrderWarnings.All(p => !p.Error), "warnings do not stop it and are kept");
        using (var plain = new PipelineAsset().Add<T00>(Fixed).Add<T01>(Late).Build(new EcsWorld()))
            Check.That(plain.OrderWarnings.Count == 0, "a pipeline that states nothing builds as before");
    }

    [Test]
    public static void ASwitchThatBreaksANeedIsPutBack()
    {
        var asset = new PipelineAsset();
        asset.Group(Fixed, "Sense").Add<GridSystem>();
        asset.Add<GridReader>(Fixed);
        using var host = new PipelineHost(new EcsWorld(), asset);
        Fails(() => host.Switch<GridSystem>(Fixed, false), "the maker switched off");
        Check.That(host.Pipeline.GetRegistration<GridSystem>(Fixed).Active, "the system stays on");
        Fails(() => host.Switch(Fixed, "Sense", false), "the maker's group switched off");
        Check.That(host.Node(Fixed, "Sense").Active && host.Pipeline.GetRegistration<GridSystem>(Fixed).Runs, "the group stays on");
        host.Switch<GridReader>(Fixed, false);
        Check.That(host.Pipeline.OrderWarnings.Count == 1, "the maker now works for nobody");
        host.Switch(Fixed, "Sense", false);
        Fails(() => host.Switch<GridReader>(Fixed, true), "the reader switched on without the maker");
        host.Switch(Fixed, "Sense", true);
        host.Switch<GridReader>(Fixed, true);
        Check.That(host.Pipeline.OrderWarnings.Count == 0, "both on again");

        asset.CheckOrder = false;
        using var loose = new PipelineHost(new EcsWorld(), asset);
        loose.Switch<GridSystem>(Fixed, false);
        Check.That(!loose.Pipeline.GetRegistration<GridSystem>(Fixed).Active, "an asset that is not checked switches freely");
    }

    [Test]
    public static void APipelineFilledByHandIsCheckedByHand()
    {
        using var pipeline = new EcsPipeline<DayOfWeek>(new EcsWorld(), DayOfWeek.Monday, DayOfWeek.Tuesday);
        pipeline.Register(DayOfWeek.Monday, w => new GridFollower(w));
        pipeline.Register(DayOfWeek.Monday, w => new PictureSystem(w));
        pipeline.Register(DayOfWeek.Tuesday, w => new GridSystem(w));
        pipeline.Register(DayOfWeek.Tuesday, w => new GridSpoiler(w));
        pipeline.Register(DayOfWeek.Tuesday, w => new GridReader(w));
        var problems = new List<OrderProblem>();
        pipeline.CheckOrder(problems, null, DayOfWeek.Monday, DayOfWeek.Tuesday);
        Check.That(problems.Count == 2 && problems.All(p => p.Error) && problems[0].System == typeof(GridFollower) && problems[1].Other == typeof(GridSpoiler),
            string.Join(" | ", problems.Select(p => p.Text)));
        problems.Clear();
        pipeline.CheckOrder(problems, _ => Fixed, DayOfWeek.Monday);
        Check.That(problems.Count == 1 && problems[0].System == typeof(PictureSystem), "with categories given, a system in the wrong one is told");
    }

    [Test]
    public static void ThePhysicsSystemsStateTheirOrder()
    {
        EcsWorld World() { var world = new EcsWorld(); world.SetService(new CollisionWorld()); return world; }
        using (var right = new PipelineAsset().Add<PhysicsStepSystem>(Fixed).Add<BodySampleSystem>(Fixed).Build(World()))
            Check.That(right.OrderWarnings.Count == 0, "the step, then the sampler");
        Fails(() => new PipelineAsset().Add<BodySampleSystem>(Fixed).Add<PhysicsStepSystem>(Fixed).Build(World()), "the sampler before the step");
    }

    [Test]
    public static void DrawIsWrittenOnlyWhenUsed()
    {
        Check.That(!new PipelineAsset().Add<T00>(Fixed).ToJson().Contains("\"Draw\""), "a file without it keeps its text");
        var drawn = PipelineAsset.Parse(new PipelineAsset().Add<PictureSystem>(ESystemCategory.Draw).ToJson());
        Check.That(drawn[ESystemCategory.Draw].Count == 1, "with a system in it, it is written and read");
    }
}
