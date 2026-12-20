using System.Diagnostics;
using System.Text.Json;
using CodexECS;

namespace CodexEngine.Tests;

/// <summary>Writes its name down when it ticks.</summary>
abstract class TreeProbe(EcsWorld world) : EcsSystem
{
    public static readonly List<string> Log = new();
    readonly EcsWorld made = world;
    public override void Tick(EcsWorld world) { Check.That(world == made, "a system ticks in the world it was made in"); Log.Add(GetType().Name); }
}

// A type can stand once in a category, so a tree of 40 systems takes 40 of them.
sealed class T00(EcsWorld w) : TreeProbe(w); sealed class T01(EcsWorld w) : TreeProbe(w); sealed class T02(EcsWorld w) : TreeProbe(w); sealed class T03(EcsWorld w) : TreeProbe(w);
sealed class T04(EcsWorld w) : TreeProbe(w); sealed class T05(EcsWorld w) : TreeProbe(w); sealed class T06(EcsWorld w) : TreeProbe(w); sealed class T07(EcsWorld w) : TreeProbe(w);
sealed class T08(EcsWorld w) : TreeProbe(w); sealed class T09(EcsWorld w) : TreeProbe(w); sealed class T10(EcsWorld w) : TreeProbe(w); sealed class T11(EcsWorld w) : TreeProbe(w);
sealed class T12(EcsWorld w) : TreeProbe(w); sealed class T13(EcsWorld w) : TreeProbe(w); sealed class T14(EcsWorld w) : TreeProbe(w); sealed class T15(EcsWorld w) : TreeProbe(w);
sealed class T16(EcsWorld w) : TreeProbe(w); sealed class T17(EcsWorld w) : TreeProbe(w); sealed class T18(EcsWorld w) : TreeProbe(w); sealed class T19(EcsWorld w) : TreeProbe(w);
sealed class T20(EcsWorld w) : TreeProbe(w); sealed class T21(EcsWorld w) : TreeProbe(w); sealed class T22(EcsWorld w) : TreeProbe(w); sealed class T23(EcsWorld w) : TreeProbe(w);
sealed class T24(EcsWorld w) : TreeProbe(w); sealed class T25(EcsWorld w) : TreeProbe(w); sealed class T26(EcsWorld w) : TreeProbe(w); sealed class T27(EcsWorld w) : TreeProbe(w);
sealed class T28(EcsWorld w) : TreeProbe(w); sealed class T29(EcsWorld w) : TreeProbe(w); sealed class T30(EcsWorld w) : TreeProbe(w); sealed class T31(EcsWorld w) : TreeProbe(w);
sealed class T32(EcsWorld w) : TreeProbe(w); sealed class T33(EcsWorld w) : TreeProbe(w); sealed class T34(EcsWorld w) : TreeProbe(w); sealed class T35(EcsWorld w) : TreeProbe(w);
sealed class T36(EcsWorld w) : TreeProbe(w); sealed class T37(EcsWorld w) : TreeProbe(w); sealed class T38(EcsWorld w) : TreeProbe(w); sealed class T39(EcsWorld w) : TreeProbe(w);

struct TreeMark : IComponent { public int Value; }

/// <summary>A batch system that writes down its Begin, Run and End.</summary>
abstract class TreeBatch(EcsWorld world) : EcsBatchSystem
{
    public override EcsFilter Entities { get; } = world.Filter().With<TreeMark>().Build();
    public override bool Begin(EcsWorld world) { TreeProbe.Log.Add(GetType().Name + " Begin"); return true; }
    public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands) => TreeProbe.Log.Add(GetType().Name + " Run");
    public override void End(EcsWorld world) => TreeProbe.Log.Add(GetType().Name + " End");
}
sealed class BatchA(EcsWorld w) : TreeBatch(w);
sealed class BatchB(EcsWorld w) : TreeBatch(w);

/// <summary>Counts its ticks; a closed type for each pair, to fill a long pipeline.</summary>
sealed class Filler<A, B> : EcsSystem
{
    int ticks;
    public override void Tick(EcsWorld world) => ticks++;
}

/// <summary>Pipelines as trees: the asset (groups, includes, file format) and the running pipeline's nodes.</summary>
static class PipelineTreeTests
{
    const ESystemCategory Cat = ESystemCategory.FixedUpdate;

    static readonly Type[] Probes = typeof(T00).Assembly.GetTypes().Where(t => t.BaseType == typeof(TreeProbe))
        .OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();

    static string Ticked(Action tick)
    {
        TreeProbe.Log.Clear();
        tick();
        return string.Join(" ", TreeProbe.Log);
    }

    static void Throws<T>(Action act, string what, params string[] named) where T : Exception
    {
        try { act(); }
        catch (T e)
        {
            foreach (var name in named) Check.That(e.Message.Contains(name), $"{what}: the message names {name}: {e.Message}");
            return;
        }
        Check.That(false, what + " must fail");
    }

    static string Names(PipelineAsset asset)
    {
        var leaves = new List<PipelineLeaf>();
        asset.Flatten(Cat, leaves);
        return string.Join(" ", leaves.Select(l => $"{l.Path}:{l.Entry.Name[(l.Entry.Name.LastIndexOf('.') + 1)..]}"));
    }

    /// <summary>40 systems in a random tree with random flags, with what each must do worked out beside it.</summary>
    static (PipelineAsset Asset, List<(string Name, bool Active, bool NonPausable)> Expected) RandomTree(int seed)
    {
        var random = new Random(seed);
        var asset = new PipelineAsset();
        var expected = new List<(string, bool, bool)>();
        var order = Probes.ToArray();
        random.Shuffle(order);
        int next = 0, groups = 0;
        void Fill(List<PipelineEntry> into, int depth, int until, bool active, bool nonPausable)
        {
            while (next < until)
            {
                bool on = random.Next(5) != 0, always = random.Next(5) == 0;
                if (depth < 5 && random.Next(3) == 0)
                {
                    var group = new PipelineEntry { Group = "G" + groups++, Active = on, NonPausable = always, Children = new() };
                    into.Add(group);
                    Fill(group.Children, depth + 1, Math.Min(until, next + random.Next(9)), active && on, nonPausable || always);
                    continue;
                }
                var type = order[next++];
                into.Add(new PipelineEntry { Name = type.FullName, Active = on, NonPausable = always });
                expected.Add((type.Name, active && on, nonPausable || always));
            }
        }
        Fill(asset[Cat], 0, order.Length, true, false);
        return (asset, expected);
    }

    [Test]
    public static void RandomTreesTickAsTheirFlatList()
    {
        Check.That(Probes.Length == 40, "there are 40 probe systems");
        int nested = 0;
        for (int seed = 0; seed < 20; seed++)
        {
            var (asset, expected) = RandomTree(seed);
            var leaves = new List<PipelineLeaf>();
            asset.Flatten(Cat, leaves);
            nested += leaves.Count(l => l.Path.Contains('/'));
            Check.That(leaves.Select(l => (l.Entry.Name[(l.Entry.Name.LastIndexOf('.') + 1)..], l.Active, l.NonPausable)).SequenceEqual(expected),
                $"seed {seed}: Flatten gives the systems depth first with their effective flags");

            // The flat pipeline of the same systems is the reference.
            var flat = new PipelineAsset();
            foreach (var leaf in leaves) flat[Cat].Add(new PipelineEntry { Name = leaf.Entry.Name, Active = leaf.Active, NonPausable = leaf.NonPausable });
            using var host = new PipelineHost(new EcsWorld(), PipelineAsset.Parse(asset.ToJson()));
            using var flatHost = new PipelineHost(new EcsWorld(), flat);
            string running = Ticked(() => host.Tick(Cat));
            Check.That(running == string.Join(" ", expected.Where(e => e.Active).Select(e => e.Name)), $"seed {seed}: the active systems tick in order");
            Check.That(running == Ticked(() => flatHost.Tick(Cat)), $"seed {seed}: the tree ticks as the flat pipeline");
            host.Pause(); flatHost.Pause();
            string paused = Ticked(() => host.Tick(Cat));
            Check.That(paused == string.Join(" ", expected.Where(e => e.Active && e.NonPausable).Select(e => e.Name)), $"seed {seed}: while paused the non-pausable tick");
            Check.That(paused == Ticked(() => flatHost.Tick(Cat)), $"seed {seed}: paused, the tree ticks as the flat pipeline");
            Check.That(Ticked(() => host.Tick(Cat, true)) == running, $"seed {seed}: a forced tick runs all the active ones");
        }
        Check.That(nested > 50, "the random trees do nest");
    }

    static PipelineAsset Frame()
    {
        var asset = new PipelineAsset().Add<T00>(Cat);
        var frame = asset.Group(Cat, "Frame").Add<T01>();
        frame.Group("Shadows").Add<T02>().Add<T03>();
        frame.Add<T04>();
        return asset.Add<T05>(Cat);
    }

    [Test]
    public static void GroupsSwitchOffAndOn()
    {
        using var host = new PipelineHost(new EcsWorld(), Frame());
        Check.That(Ticked(() => host.Tick(Cat)) == "T00 T01 T02 T03 T04 T05", "all tick");
        host.Switch(Cat, "Frame/Shadows", false);
        Check.That(Ticked(() => host.Tick(Cat)) == "T00 T01 T04 T05", "a group that is off skips its systems and nothing else");
        host.Switch(Cat, "Frame", false);
        Check.That(Ticked(() => host.Tick(Cat)) == "T00 T05", "a group that is off skips the groups in it");
        host.Switch(Cat, "Frame/Shadows", true);
        Check.That(Ticked(() => host.Tick(Cat)) == "T00 T05", "a group that is on below one that is off does not run");
        host.Switch<T01>(Cat, false);
        host.Switch(Cat, "Frame", true);
        Check.That(Ticked(() => host.Tick(Cat)) == "T00 T02 T03 T04 T05", "on again it runs, and a system switched off in the meantime stays off");
        host.Switch<T01>(Cat, true);
        host.Pipeline.Root(Cat).Active = false;
        Check.That(Ticked(() => host.Tick(Cat)) == "", "the root switches all of it");
        host.Pipeline.Root(Cat).Active = true;
        Check.That(Ticked(() => host.Tick(Cat)) == "T00 T01 T02 T03 T04 T05", "all tick again");
        Throws<KeyNotFoundException>(() => host.Switch(Cat, "Frame/Nothing", false), "switching a group that is not there", "Frame/Nothing");
    }

    [Test]
    public static void ANonPausableGroupTicksWhilePaused()
    {
        var asset = new PipelineAsset().Add<T00>(Cat);
        asset.Group(Cat, "Menu", nonPausable: true).Add<T01>().Group("Inner").Add<T02>();
        asset.Add<T03>(Cat, nonPausable: true);
        using var host = new PipelineHost(new EcsWorld(), asset);
        host.Pause();
        Check.That(Ticked(() => host.Tick(Cat)) == "T01 T02 T03", "the group's systems tick, at any depth");
        host.Pipeline.GetRegistration<T03>(Cat).NonPausable = false;
        Check.That(Ticked(() => host.Tick(Cat)) == "T01 T02", "a system's pause rule can be changed while it is made");
        host.Unpause();
        Check.That(Ticked(() => host.Tick(Cat)) == "T00 T01 T02 T03", "unpaused, all tick");
    }

    [Test]
    public static void ANodeTicksAlone()
    {
        using var host = new PipelineHost(new EcsWorld(), Frame());
        var frame = host.Node(Cat, "Frame");
        var shadows = host.Node(Cat, "Frame/Shadows");
        Check.That(Ticked(() => host.Tick(Cat, frame)) == "T01 T02 T03 T04", "only the node's systems, in order");
        Check.That(Ticked(() => host.Tick(Cat, shadows)) == "T02 T03", "only the inner node's");
        Check.That(frame.First == 1 && frame.End == 5 && shadows.First == 2 && shadows.End == 4 && shadows.Parent == frame && shadows.Path == "Frame/Shadows"
            && frame.Children.Count == 1 && frame.Parent == host.Pipeline.Root(Cat) && host.Pipeline.Root(Cat).End == 6, "nodes know their place");
        Check.That(host.Pipeline.GetRegistration<T03>(Cat).Parent == shadows, "a registration knows its node");
        host.Switch(Cat, "Frame", false);
        Check.That(Ticked(() => host.Tick(Cat, shadows)) == "", "a node below one that is off runs nothing");
        host.Switch(Cat, "Frame", true);
        host.Pipeline.Profile = true;
        host.Tick(Cat);
        long sum = 0;
        for (int i = frame.First; i < frame.End; i++) sum += host.Pipeline.Registrations[i].ProfiledTicks;
        Check.That(frame.ProfiledTicks == sum, "a node's time is its systems'");
        Throws<ArgumentException>(() => host.Tick(ESystemCategory.Update, frame), "ticking a node of another category");
        Check.That(host.Pipeline.Find(Cat, "Shadows") == null && host.Pipeline.Find(Cat, "") == host.Pipeline.Root(Cat), "Find goes from the root");
    }

    [Test]
    public static void BatchGroupsFormAcrossNodes()
    {
        EcsWorld World()
        {
            var world = new EcsWorld();
            world.Add(world.Create(), new TreeMark { Value = 1 });
            return world;
        }
        using var flat = new PipelineHost(World(), new PipelineAsset().Add<BatchA>(Cat).Add<BatchB>(Cat));
        var asset = new PipelineAsset();
        asset.Group(Cat, "One").Group("Inner").Add<BatchA>();
        asset.Group(Cat, "Two").Add<BatchB>();
        using var tree = new PipelineHost(World(), asset);
        string together = Ticked(() => flat.Tick(Cat));
        Check.That(together == "BatchA Begin BatchB Begin BatchA Run BatchB Run BatchA End BatchB End", "two neighbours run as one batch group: " + together);
        Check.That(Ticked(() => tree.Tick(Cat)) == together, "neighbours in different nodes run as one batch group too");
        Check.That(Ticked(() => tree.Tick(Cat, tree.Node(Cat, "One"))) == "BatchA Begin BatchA Run BatchA End", "ticking a node cuts the group at its border");
    }

    [Test]
    public static void WhereKeepsTheShape()
    {
        var subset = Frame().Where(type => type == typeof(T01) || type == typeof(T05));
        Check.That(Names(subset) == "Frame:T01 :T05", "what passes stays in its group: " + Names(subset));
        Check.That(subset.Find(Cat, "Frame/Shadows") == null, "a group left empty is dropped");
        var full = Frame();
        full.Where(type => false);
        Check.That(Names(full) == Names(Frame()), "the asset itself is not changed");
    }

    [Test]
    public static void IncludesInCode()
    {
        var weather = new PipelineAsset().Add<T10>(Cat);
        weather.Group(Cat, "Rain").Add<T11>();
        var asset = new PipelineAsset().Add<T00>(Cat).Include(Cat, "Weather", weather);
        asset.Group(Cat, "Game").Add<T01>().Include("Again", new PipelineAsset().Add<T12>(Cat), Cat).Add<T02>();
        weather.Add<T13>(Cat);
        weather.Find(Cat, "Rain").Active = false;
        using var host = new PipelineHost(new EcsWorld(), asset);
        Check.That(Ticked(() => host.Tick(Cat)) == "T00 T10 T11 T01 T12 T02", "the entries are copied at that moment");
        Check.That(host.Node(Cat, "Weather/Rain").End == 3, "an included group is a node below");
        Throws<ArgumentException>(() => asset.Include(Cat, "Weather", weather), "a name used twice", "Weather");
    }

    [Test]
    public static void IncludesByKey()
    {
        PipelineAsset Read(string key) => key switch
        {
            "Main" => PipelineAsset.Parse($$"""{"FixedUpdate":[{"Name":"{{typeof(T00).FullName}}"},{"Group":"W","Active":false,"Include":"Passes/Weather"}],"Update":[{"Group":"W","Include":"Passes/Weather"}]}"""),
            "Passes/Weather" => PipelineAsset.Parse($$"""{"FixedUpdate":[{"Name":"{{typeof(T01).FullName}}"},{"Group":"Rain","Include":"Rain"}],"Update":[{"Name":"{{typeof(T03).FullName}}"}]}"""),
            "Rain" or "Passes/Rain" => PipelineAsset.Parse($$"""{"FixedUpdate":[{"Name":"{{typeof(T02).FullName}}"}]}"""),
            "Loop" => PipelineAsset.Parse("""{"FixedUpdate":[{"Group":"A","Include":"Back"}]}"""),
            "Back" => PipelineAsset.Parse("""{"FixedUpdate":[{"Group":"B","Children":[{"Group":"C","Include":"Loop"}]}]}"""),
            _ => null
        };
        var main = Read("Main");
        using (var pipeline = main.Build(new EcsWorld(), Read))
        {
            Check.That(Ticked(() => pipeline.Tick(Cat)) == "T00", "an included group's flags are the including entry's");
            pipeline.Find(Cat, "W").Active = true;
            Check.That(Ticked(() => pipeline.Tick(Cat)) == "T00 T01 T02", "includes of includes are resolved");
            Check.That(Ticked(() => pipeline.Tick(ESystemCategory.Update)) == "T03", "an include takes the entries of the same category");
        }
        var kept = main.Where(type => type == typeof(T02), Read);
        Check.That(Names(kept) == "W/Rain:T02", "Where puts included entries in place: " + Names(kept));
        Throws<InvalidOperationException>(() => main.Build(new EcsWorld()), "an include with no resolver", "Passes/Weather");
        Throws<InvalidOperationException>(() => Read("Loop").Build(new EcsWorld(), Read), "a cycle", "Back -> Loop -> Back");

        // From files a key is a file beside the one that names it.
        string folder = Path.Combine(Path.GetTempPath(), "codex-pipelines-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "Passes"));
        try
        {
            string At(string key) => Path.Combine(folder, key + ".pipeline.json");
            foreach (var key in new[] { "Main", "Passes/Weather", "Passes/Rain", "Loop", "Back" }) Read(key).Save(At(key));
            var loaded = PipelineAsset.Load(At("Main"));
            Check.That(Names(loaded) == ":T00 W:T01 W/Rain:T02", "includes are found beside the file: " + Names(loaded));
            Check.That(loaded.ToJson() == main.ToJson(), "resolving leaves the asset as it was");
            var copied = new PipelineAsset().Include(Cat, "All", loaded);
            Check.That(Names(copied) == "All:T00 All/W:T01 All/W/Rain:T02", "a loaded asset included in code needs no resolver: " + Names(copied));
            Throws<InvalidOperationException>(() => PipelineAsset.Load(At("Loop")).Build(new EcsWorld()), "a cycle of files", "Loop -> Back -> Loop");
            File.Delete(At("Passes/Rain"));
            Throws<InvalidOperationException>(() => loaded.Build(new EcsWorld()), "a missing file", "W/Rain", "'Rain'");
        }
        finally { Directory.Delete(folder, true); }
    }

    [Test]
    public static void WrongTreesFailNamingThePlace()
    {
        var twice = Frame();
        twice.Find(Cat, "Frame/Shadows").Children.Add(new PipelineEntry { Name = typeof(T00).FullName });
        Throws<InvalidOperationException>(() => twice.Build(new EcsWorld()), "a system twice in a category", nameof(T00));
        var unknown = Frame();
        unknown.Find(Cat, "Frame/Shadows").Children.Add(new PipelineEntry { Name = "Missing.System" });
        Throws<InvalidOperationException>(() => unknown.Build(new EcsWorld()), "a system nobody has", "Missing.System", "Frame/Shadows", "entry 2");

        foreach (var (entry, why) in new[]
        {
            ("""{"Active":true}""", "neither kind"), ("""{"Name":"A","Group":"B","Children":[]}""", "both kinds"),
            ("""{"Name":"A","Children":[]}""", "a system with children"), ("""{"Group":"B"}""", "a group with nothing"),
            ("""{"Group":"B","Children":[],"Include":"C"}""", "a group with both"), ("""{"Group":"B/C","Children":[]}""", "a slash in a name"),
            ("""{"Group":"","Children":[]}""", "an empty name"), ("""{"Group":"Twin","Children":[]}""", "two siblings of one name"), ("null", "nothing at all")
        })
            Throws<InvalidDataException>(() => PipelineAsset.Parse($$"""{"FixedUpdate":[{"Group":"Outer","Children":[{"Group":"Twin","Children":[]},{{entry}}]}]}"""),
                why, "'Outer' entry 1");
        var built = new PipelineAsset();
        built[Cat].Add(new PipelineEntry { Group = "B" });
        Throws<InvalidOperationException>(() => built.Build(new EcsWorld()), "a wrong entry put in by hand", "entry 0");

        using var pipeline = new EcsPipeline<ESystemCategory>(new EcsWorld(), Cat);
        Throws<InvalidOperationException>(() => pipeline.EndGroup(Cat), "an end with no beginning");
        pipeline.BeginGroup(Cat, "Open");
        Throws<InvalidOperationException>(() => pipeline.Tick(Cat), "ticking with a group left open", "Open");
        pipeline.EndGroup(Cat);
        Throws<InvalidOperationException>(() => pipeline.BeginGroup(Cat, "Open"), "a second node of one name", "Open");
        pipeline.Tick(Cat);
    }

    /// <summary>The entry as it was before groups, for the text it wrote.</summary>
    sealed class FlatEntry { public string Name { get; set; } public bool Active { get; set; } = true; public bool NonPausable { get; set; } }

    [Test]
    public static void FilesReadAndWrite()
    {
        for (int seed = 0; seed < 20; seed++)
        {
            string text = RandomTree(seed).Asset.ToJson();
            Check.That(PipelineAsset.Parse(text).ToJson() == text, $"seed {seed}: a tree round-trips");
        }
        var include = PipelineAsset.Parse("""{"FixedUpdate":[{"Group":"G","NonPausable":true,"Include":"Passes/Weather"}]}""");
        var read = PipelineAsset.Parse(include.ToJson()).Find(Cat, "G");
        Check.That(read is { Include: "Passes/Weather", Active: true, NonPausable: true, Children: null, Name: null }, "an include round-trips");

        var deep = new PipelineAsset();
        var group = deep.Group(Cat, "0");
        for (int i = 1; i < 100; i++) group = group.Group(i.ToString());
        group.Add<T00>();
        Check.That(Names(PipelineAsset.Parse(deep.ToJson())) == Names(deep), "a hundred levels round-trip");

        // A flat asset is written as it was before groups.
        var flat = new PipelineAsset().Add<T00>(Cat).Add<T01>(Cat, false).Add<T02>(ESystemCategory.Update, true, true).Add(Cat, typeof(Filler<int, string>));
        var old = SystemCatalog.Categories.Where(c => c != ESystemCategory.Draw).ToDictionary(c => c.ToString(),
            c => flat[c].Select(e => new FlatEntry { Name = e.Name, Active = e.Active, NonPausable = e.NonPausable }).ToList());
        Check.That(flat.ToJson() == JsonSerializer.Serialize(old, new JsonSerializerOptions { WriteIndented = true }), "a flat asset's text is what it was");
    }

    [Test]
    public static void ATreeCostsNothingATick()
    {
        const int Systems = 200, Ticks = 10_000;
        var kinds = new[] { typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
            typeof(float), typeof(double), typeof(char), typeof(bool), typeof(decimal), typeof(Guid), typeof(DateTime) };
        EcsPipeline<ESystemCategory> Make(bool tree)
        {
            var pipeline = new EcsPipeline<ESystemCategory>(new EcsWorld(), Cat);
            for (int i = 0; i < Systems; i++)
            {
                // Ten groups of four groups of five.
                if (tree && i % 20 == 0) pipeline.BeginGroup(Cat, "Outer" + i);
                if (tree && i % 5 == 0) pipeline.BeginGroup(Cat, "Inner" + i);
                var type = typeof(Filler<,>).MakeGenericType(kinds[i / kinds.Length], kinds[i % kinds.Length]);
                pipeline.Register(Cat, _ => (EcsSystem)Activator.CreateInstance(type));
                if (tree && i % 5 == 4) pipeline.EndGroup(Cat);
                if (tree && i % 20 == 19) pipeline.EndGroup(Cat);
            }
            return pipeline;
        }
        (double Best, long Bytes) Run(EcsPipeline<ESystemCategory> pipeline)
        {
            long before = GC.GetAllocatedBytesForCurrentThread(), from = Stopwatch.GetTimestamp();
            for (int i = 0; i < Ticks; i++) pipeline.Tick(Cat);
            long took = Stopwatch.GetTimestamp() - from;
            return (took * 1000.0 / Stopwatch.Frequency, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        using var flat = Make(false);
        using var tree = Make(true);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Run(flat); Run(tree);
        double flatBest = double.MaxValue, treeBest = double.MaxValue;
        for (int round = 0; round < 7; round++)
        {
            var a = Run(flat);
            var b = Run(tree);
            flatBest = Math.Min(flatBest, a.Best); treeBest = Math.Min(treeBest, b.Best);
            Check.That(b.Bytes == 0, $"{Ticks} ticks of a tree allocate {b.Bytes} bytes");
        }
        Console.WriteLine($"  {Ticks} ticks of {Systems} systems, best of 7: flat {flatBest:0.0} ms, tree {treeBest:0.0} ms");
        // Two flat pipelines differ by a third on a busy machine: the numbers are for reading, the bound only catches work added to the loop.
        Check.That(treeBest < flatBest * 2, "a tree takes the flat pipeline's time");
    }
}
