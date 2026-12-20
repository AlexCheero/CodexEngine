using CodexECS;
using CodexEngine.Editor;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Tests;

using N = System.Numerics;

/// <summary>A layer a tool writes: read-only in a scene, or nested in it with the scene's changes.</summary>
static class GeneratedLayerTests
{
    const string File_ = "layers/props.scene.json";

    /// <summary>The scene of 100 cells with a generated layer of four boxes, the last with one hung under it.</summary>
    sealed class City : IDisposable
    {
        public readonly SceneCellsTests.Place Place = new();
        public string Layer => Path.Combine(Place.Scene, File_.Replace('/', Path.DirectorySeparatorChar));

        public City()
        {
            Place.Project.Components.Register(typeof(Crate).Assembly);
            PrefabFile.Parse("""
                {"Version": 1, "Nodes": [
                  {"Id": 1, "Components": {"Name": {"Value": "lamp"}, "LocalTransform": {}}},
                  {"Id": 2, "Parent": "1", "Components": {"Name": {"Value": "bulb"}, "LocalTransform": {"Position": [0, 3, 0]}, "Crate": {"Count": 7}}}]}
                """).Save(Place.Project.Prefabs.PathOf("lamp"));
            Generate(1000, 1001, 1002, 1003);
        }

        /// <summary>The tool: the same id is the same lamp on every run.</summary>
        public void Generate(params int[] ids) => Write(string.Join(",", ids.Select(id =>
            "{\"Id\": " + id + ", \"Parent\": \"1\", \"Prefab\": \"lamp\", \"Components\": {\"LocalTransform\": {\"Position\": [" + (id - 1000) * 5 + ", 0, 50]}}}")
            .Append("{\"Id\": 1100, \"Parent\": \"" + ids[^1] + "\", \"Components\": {\"Name\": {\"Value\": \"sticker\"}, \"LocalTransform\": {}}}")));

        public void Write(string nodes) => PrefabFile.SaveText(Layer, "{\"Version\": 1, \"Generated\": true, \"Seed\": 5, \"Nodes\": [" + nodes + "]}");
        public SceneDocument Open() => new(Place.Project, "land");
        public SceneSource Source() { var s = SceneSource.Open(Place.Scene, Place.Project.Prefabs); s.LoadAll(); return s; }
        public string Main => File.ReadAllText(Path.Combine(Place.Scene, "scene.json"));
        public void Dispose() => Place.Dispose();
    }

    static string Refused(Action act) { try { act(); } catch (InvalidOperationException e) { return e.Message; } return "not refused"; }

    /// <summary>Every entity of the scene by its stable id: where it stands and how many it counts. What nests the layer is left out.</summary>
    static string Picture(SceneSource s) => string.Join(" ", s.World.DescendantsOf(s.Root).ToList().Where(id => s.NodeOf(id) is not { Layer: not null, Inside: false })
        .Select(id => (Id: s.StableIdOf(id), At: s.World.Get<WorldTransform>(id).Position, Count: s.World.Have<Crate>(id) ? s.World.Get<Crate>(id).Count : 0)).OrderBy(e => e.Id));
    static List<int> ToList(this EcsWorld.DescendantRange all) { var list = new List<int>(); foreach (int id in all) list.Add(id); return list; }

    static void Move(SceneDocument d, string path, N.Vector3 to)
    {
        d.Selected = path;
        d.Carry(d.Grab(), d.World.Get<WorldTransform>(d.Find(path)).Position, to, N.Quaternion.Identity, 1);
        d.Settle();
    }

    [Test]
    public static void AGeneratedLayerIsOnlyLookedAt()
    {
        using var city = new City();
        string was = File.ReadAllText(city.Layer), main = city.Main;
        var d = city.Open();
        Check.That(d.IsGenerated("props") && !d.IsGenerated("signs") && d.Layers.SequenceEqual(["props", "signs"]) && !d.Dirty, "opened, its ids above the scene's NextId");
        int lamp = d.Find("1000");
        Check.That(d.LayerOf(lamp) == "props" && d.Locked(lamp).Contains("OVERRIDE HERE") && d.Locked(d.Find("2")) == null, d.Locked(lamp));
        var type = city.Place.Type<LocalTransform>();
        d.Selected = "1000";
        Check.That(Refused(() => d.Grab()).Contains("OVERRIDE HERE") && Refused(() => d.Delete()).Contains("generated") && Refused(() => d.Duplicate()).Contains("generated")
            && Refused(() => d.Set(lamp, type, new LocalTransform { Scale = 1 })).Contains("generated") && Refused(() => d.AddChild(lamp)).Contains("generated"), "nothing changes it");
        d.Selected = "2";
        Check.That(Refused(() => d.MoveToLayer("props")).Contains("would be lost") && Refused(() => d.PlaceNew("box", new WorldTransform { Scale = 1 }, d.Root, "props")).Contains("would be lost")
            && Refused(() => d.Set(d.Find("2"), city.Place.Type<SceneLayer>(), new SceneLayer { Name = "props" })).Contains("would be lost"), "nor is anything put in it");
        Check.That(!d.Dirty, "nothing to save");
        Move(d, "2", new(3, 0, 5));
        Check.That(d.Save(false).Done && File.ReadAllText(city.Layer) == was && city.Main == main, "another change is saved without it");

        // A tool that changes it through SceneSource is told, and the files stay.
        var source = city.Source();
        source.World.Get<LocalTransform>(source.Find(1000)).Position = new(1, 1, 1);
        string said = "";
        try { source.Save(); } catch (InvalidDataException e) { said = e.Message; }
        Check.That(said.Contains("the layer props is generated") && File.ReadAllText(city.Layer) == was, said);
    }

    [Test]
    public static void ChangesAreKeptInTheScene()
    {
        using var city = new City();
        string was = File.ReadAllText(city.Layer), before = Picture(city.Source());
        var d = city.Open();
        d.Selected = "1001/2";
        d.Override("props");
        Check.That(d.IsOverridden("props") && d.Selected == "303/1001/2" && d.Locked(d.Find("303/1001")) == null && d.Files()[File_].Count == 1, $"nested as {d.Selected}, shown as the layer");
        Check.That(d.Title(d.Find("303")) == "props" && d.IsPart(d.Find("303/1001/2")) && !d.IsPart(d.Find("303/1001")), "its entities are like the scene's own");
        Check.That(d.Save(false).Done && Picture(city.Source()) == before && d.Find("1001") == d.Find("303/1001"), "the same entities by the same stable ids");

        Move(d, "303/1001", new(6, 0, 51));
        d.Set(d.Find("303/1002/2"), city.Place.Type<Crate>(), new Crate { Radius = 2, Count = 9 });
        d.Settle();
        d.Selected = "303/1000";
        Check.That(d.Delete() && d.Find("303/1000") == 0 && d.DeletedOf("props").SequenceEqual(["1000"]), "one is deleted");
        Check.That(Refused(() => d.AddChild(d.Find("303/1001"))).Contains("hangs under it") && Refused(() => { d.Selected = "303"; d.Grab(); }).Contains("whole layer"), "what stays refused");
        d.Selected = "303/1001";
        Check.That(!d.Duplicate() && d.Save(false).Done, "saved");
        Check.That(File.ReadAllText(city.Layer) == was, "the tool's file is the tool's");
        var node = PrefabFile.Parse(city.Main).Nodes.Find(n => n.Id == 303);
        Check.That(node is { Prefab: File_, Parent: "1" } && node.Components.Count == 0 && string.Join(" ", node.Inside.Select(c => $"{c.Node}:{string.Join(",", c.Components.Keys)}-{string.Join(",", c.Removed)}")) == "1001:LocalTransform- 1002/2:Crate- 1000:-*", city.Main);

        var again = city.Source();
        Check.That(!city.Open().Dirty && again.Find(1000) == 0 && again.World.Get<WorldTransform>(again.Find(1001)).Position == new N.Vector3(6, 0, 51) && again.StableIdOf(again.Find(1001)) == 1001, "read back");

        // Back step by step: put back, undone; as the tool wrote it, undone.
        d.PutBack("props", "1000"); d.Settle();
        Check.That(d.Find("303/1000") != 0 && d.World.Get<Crate>(d.Find("303/1002/2")).Count == 9, "put back, the rest stays changed");
        d.Undo();
        Check.That(d.Find("303/1000") == 0, "undone");
        d.DropOverrides("props"); d.Settle();
        Check.That(!d.IsOverridden("props") && d.Find("303") == 0 && d.World.Get<Crate>(d.Find("1002/2")).Count == 7 && d.Locked(d.Find("1001")) != null, "as generated");
        d.Undo();
        Check.That(d.IsOverridden("props") && d.World.Get<Crate>(d.Find("303/1002/2")).Count == 9, "undone too");
        while (d.CanUndo) d.Undo();
        Check.That(!d.IsOverridden("props") && d.Find("1000") != 0, "back to the start");
        while (d.CanRedo) d.Redo();
        Check.That(d.Save(false).Done && PrefabFile.Parse(city.Main).Nodes.Exists(n => n.Prefab == File_) == d.IsOverridden("props"), "and forward");
    }

    [Test]
    public static void AnotherRunOfTheToolLosesNoChange()
    {
        using var city = new City();
        var d = city.Open();
        d.Override("props");
        Move(d, "303/1001", new(6, 0, 51));
        Move(d, "303/1002", new(11, 0, 51));
        d.Selected = "303/1000";
        d.Delete();
        Check.That(d.Save(false).Done && !d.LostOverrides().Any(), "saved");

        // 1001 and 1000 are gone, 1004 is new.
        city.Generate(1002, 1003, 1004);
        Check.That(d.Reload().StartsWith("read ") && !d.Dirty, "read again, and nothing to save by that");
        Check.That(d.World.Get<WorldTransform>(d.Find("303/1002")).Position.Z == 51 && d.World.Get<WorldTransform>(d.Find("303/1004")).Position.X == 20, "what is there is changed, what is new is there");
        Check.That(string.Join(" ", d.LostOverrides().Select(l => l.Change.Node).Order()) == "1000 1001", "both are listed");
        Move(d, "303/1003", new(16, 0, 51));
        Check.That(d.Save(false).Done && PrefabFile.Parse(city.Main).Nodes.Find(n => n.Id == 303).Inside.Count == 4, "and still in the file");

        // It comes back, and so does the change; the other is let go.
        city.Generate(1001, 1002, 1003, 1004);
        d = city.Open();
        Check.That(d.World.Get<WorldTransform>(d.Find("303/1001")).Position == new N.Vector3(6, 0, 51), "the change is there again");
        var (id, change) = d.LostOverrides().Single();
        d.DropLost(id, change); d.Settle();
        Check.That(!d.LostOverrides().Any() && d.Dirty, "let go");
        d.Undo();
        Check.That(d.LostOverrides().Single().Change.Node == "1000", "undone");
        d.Redo();
        Check.That(d.Save(false).Done && !city.Main.Contains("\"1000\""), "gone from the file");

        // A layer that is not there is said, and what is open stays.
        File.Delete(city.Layer);
        string said = "";
        try { d.Reload(); } catch (IOException e) { said = e.Message; }
        Check.That(said.Contains(File_) && d.Find("303/1001") != 0, said);
        said = "";
        try { city.Open(); } catch (IOException e) { said = e.Message; }
        Check.That(said.Contains(File_), said);
    }

    [Test]
    public static void IdsAndPlacesAreChecked()
    {
        using var city = new City();
        string Fails(Action act) { try { act(); } catch (InvalidDataException e) { return e.Message; } return "no"; }
        city.Generate(2, 1001);
        Check.That(Fails(() => city.Source()).Contains("entity 2: the id is taken"), "one of a cell's");
        city.Generate(1000, 1001);
        string path = Path.Combine(city.Place.Scene, "scene.json"), main = city.Main;
        string With(string nodes) => main.Replace("\"Nodes\": [", "\"Nodes\": [" + nodes + ",").Replace("\"NextId\": 303", "\"NextId\": 400");
        File.WriteAllText(path, With("{\"Id\": 310, \"Parent\": \"1\", \"Prefab\": \"" + File_ + "\"}, {\"Id\": 311, \"Parent\": \"1\", \"Prefab\": \"" + File_ + "\"}"));
        Check.That(Fails(() => city.Source()).Contains("nested already"), "twice");
        File.WriteAllText(path, With("{\"Id\": 311, \"Parent\": \"1\"}, {\"Id\": 310, \"Parent\": \"311\", \"Prefab\": \"" + File_ + "\"}"));
        Check.That(Fails(() => city.Source()).Contains("right under the root"), "under another");
        File.WriteAllText(path, main);
        // The scene's own new ids go past the tool's.
        city.Generate(303, 304, 306);
        var source = city.Source();
        int box = source.Add(new PrefabNode { Prefab = "box" }, source.Root);
        Check.That(source.StableIdOf(box) == 305 && source.NextId == 306 && source.StableIdOf(source.Add(new PrefabNode { Prefab = "box" }, source.Root)) == 307, "around them");
    }

    [Test]
    public static void ItIsFoundAndBakedAsChanged()
    {
        using var city = new City();
        var d = city.Open();
        d.Override("props");
        Move(d, "303/1001", new(6, 0, 51));
        d.Set(d.Find("303/1002/2"), city.Place.Type<Crate>(), new Crate { Radius = 2, Count = 9 });
        d.Settle();
        d.Selected = "303/1000";
        d.Delete();
        var hits = d.Find("lamp", null).Result;
        d.Select(hits.Where(h => h.Path == "1001").ToList());
        Check.That(hits.Count == 4 && d.Selected == "303/1001", $"{hits.Count} found, {d.Selected} selected");
        Check.That(d.Save(false).Done, "saved");

        // Baked it is the same as if the tool had written the changes.
        static bool Copied(Type t) => t == typeof(Crate) || t == typeof(LocalTransform);
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(city.Place.Project.Content).FullName, "none"), "");
        foreach (string cell in Directory.GetFiles(Path.Combine(city.Place.Scene, "cells"))) File.Delete(cell);
        string to = Path.Combine(city.Place.Folder, "baked");
        var report = SceneBake.Bake(SceneSource.Open(city.Place.Scene, city.Place.Project.Prefabs), to, new() { Content = city.Place.Project.Content, Copied = Copied });
        Check.That(report is { Done: true, Spawns: 3 }, report + " " + string.Join(" ", report.Errors));
        var world = new EcsWorld();
        using (var cells = new SceneCells(to, world, new PrefabLibrary(city.Place.Project.Prefabs.Folder, city.Place.Project.Components, Copied)))
        using (var streamer = new CodexEngine.Streaming.WorldStreamer<SceneCell>(cells, cells.Streaming(10, 20)))
        {
            Check.That(streamer.Preload(default, TimeSpan.FromSeconds(20)), "loaded");
            var there = new SortedDictionary<int, (N.Vector3, int)>();
            foreach (int id in world.Filter().With<FromScene>().With<Crate>().Build()) there.Add(world.Get<FromScene>(id).StableId, (world.Get<WorldTransform>(id).Position, world.Get<Crate>(id).Count));
            Check.That(there.Count == 3 && there[SceneSource.StableId(1001, "2")] == (new N.Vector3(6, 3, 51), 7) && there[SceneSource.StableId(1002, "2")] == (new N.Vector3(10, 3, 50), 9), string.Join(" ", there));
        }

        // A change that lost its entity is an error of the bake too.
        city.Generate(1002, 1003);
        report = SceneBake.Bake(SceneSource.Open(city.Place.Scene, city.Place.Project.Prefabs), to, new() { Content = city.Place.Project.Content, Copied = Copied });
        Check.That(report.Errors.Count == 2 && report.Errors.Exists(e => e.Contains("entity 303 (props)") && e.Contains("changes 1001")), string.Join("\n", report.Errors));
    }

    /// <summary>The tool cuts its layer into the scene's cells: a lamp in each of 0_0, 3_0 and 12_0, where the scene has no cell of its own.</summary>
    static void Cut(City city, bool generated = true)
    {
        if (File.Exists(city.Layer)) File.Delete(city.Layer);
        foreach (var (id, x) in new[] { (2000, 0), (2001, 3), (2002, 12) })
            PrefabFile.SaveText(Path.Combine(city.Place.Scene, SceneSource.FileOfLayer("props", x, 0)), "{\"Version\": 1, " + (generated ? "\"Generated\": true, " : "")
                + "\"Nodes\": [{\"Id\": " + id + ", \"Parent\": \"1\", \"Prefab\": \"lamp\", \"Components\": {\"LocalTransform\": {\"Position\": [" + (x * 10 + 5) + ", 0, 5]}}}]}");
    }

    [Test]
    public static void ALayerCutIntoCellsComesWithThem()
    {
        using var city = new City();
        Cut(city);
        var before = city.Place.Texts();
        var d = city.Place.Open(reach: 5);
        Check.That(d.Layers.Order().SequenceEqual(["props", "signs"]) && d.IsGenerated("props") && d.IsInCells("props") && d.AllCells.Count == 101 && d.Find("2000") == 0, "known, and not loaded");
        SceneCellsTests.Look(d, 0, 0);
        int lamp = d.Find("2000");
        Check.That(lamp != 0 && d.Find("2001") == 0 && d.IsLoaded(0, 0) && d.LayerOf(lamp) == "props/0_0" && !d.Dirty, "it comes with its cell: " + d.LayerOf(lamp));
        Check.That(d.Locked(lamp).Contains("OVERRIDE HERE") && Refused(() => d.MoveToLayer("props")) is var said, "and is only looked at");
        d.Hide("props", true);
        Check.That(!d.Shown().Contains(lamp) && d.IsHidden("props/0_0"), "hidden by the layer's name");
        d.Hide("props", false);
        SceneCellsTests.Look(d, 12, 0);
        Check.That(d.Find("2000") == 0 && d.Find("2002") != 0 && d.IsLoaded(12, 0), "a cell with nothing else in it, and the first went");

        // A change to one is kept in the scene, and its cell's part stays loaded with it.
        SceneCellsTests.Look(d, 0, 0);
        d.Selected = "2000";
        d.Override(d.LayerOf(d.Find("2000")));
        Check.That(d.Selected.EndsWith("/2000") && d.PartsOverridden("props").SequenceEqual(["props/0_0"]), "nested: " + d.Selected);
        string path = d.Selected;
        Move(d, path, new(6, 0, 5));
        Check.That(d.Save(false).Done, "saved");
        d.Select([]);
        SceneCellsTests.Look(d, 12, 0);
        Check.That(d.Find(path) != 0 && !d.Dirty && !d.IsLoaded(0, 0), "the change is scene.json's, the cell went");
        SceneCellsTests.Look(d, 0, 0);
        Check.That(d.IsLoaded(0, 0), "and comes again");
        d.StopStreaming();
        var after = city.Place.Texts();
        Check.That(after.Count == before.Count && before.All(t => t.Key == "scene.json" || after[t.Key] == t.Value), "only scene.json is written");
        var again = city.Source();
        Check.That(again.World.Get<WorldTransform>(again.Find(2000)).Position == new N.Vector3(6, 0, 5) && again.StableIdOf(again.Find(2000)) == 2000 && again.Find(2001) != 0 && again.Find(2002) != 0 && again.Save().Count == 0, "read back, whole");
        d = city.Open();
        Check.That(!d.Dirty && d.Find(path) != 0 && d.Find("2001") != 0, "opened again");
        d.DropOverrides("props/0_0"); d.Settle();
        Check.That(d.World.Get<WorldTransform>(d.Find("2000")).Position.X == 5 && !d.PartsOverridden("props").Any(), "as the tool wrote it");
        Check.That(d.Find("lamp", null).Result.Count == 3, "found in every cell");

        // Moved through SceneSource it is refused, wherever it went.
        var source = city.Source();
        source.World.Get<LocalTransform>(source.Find(2001)).Position = new(55, 0, 5);
        string told = "";
        try { source.Save(); } catch (InvalidDataException e) { told = e.Message; }
        Check.That(told.Contains("props/3_0 is generated"), told);
    }

    [Test]
    public static void OnlyAToolsLayerIsCutIntoCells()
    {
        using var city = new City();
        string Fails(Action act) { try { act(); } catch (InvalidDataException e) { return e.Message; } return "no"; }
        Cut(city, generated: false);
        Check.That(Fails(() => city.Source()) is var said && said.Contains("only a generated layer"), said);
        Cut(city);
        city.Generate(1000);
        Check.That(Fails(() => city.Source()) is var both && both.Contains("in cells too"), both);
        File.Delete(city.Layer);
        File.WriteAllText(Path.Combine(city.Place.Scene, "layers", "props", "all.scene.json"), "{}");
        Check.That(Fails(() => city.Source()) is var name && name.Contains("<x>_<z>"), name);
    }
}
