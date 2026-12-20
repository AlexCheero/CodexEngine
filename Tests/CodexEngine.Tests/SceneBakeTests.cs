using System.Diagnostics;
using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Editor;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Runtime.Terrains;
using CodexEngine.Streaming;
using Foundry.Content;

namespace CodexEngine.Tests;

using N = System.Numerics;
using R = CodexEngine.Runtime;

/// <summary>A scene baked into cells, and the cells streamed into a world.</summary>
static class SceneBakeTests
{
    /// <summary>The game of these tests copies only its own component, and what says where things are.</summary>
    static bool Copied(Type type) => type == typeof(Crate) || type == typeof(LocalTransform);

    /// <summary>The scene of 100 cells, its boxes with a lid the game copies (entity 2 of the prefab) and a mesh to look at.</summary>
    sealed class Yard : IDisposable
    {
        public readonly SceneCellsTests.Place Place = new();
        public string Baked => Place.Project.BakedOf("land");
        public EditorProject Project => Place.Project;

        public Yard()
        {
            Project.Components.Register(typeof(Crate).Assembly);
            PrefabFile.Parse("""
                {"Version": 1, "Nodes": [
                  {"Id": 1, "Components": {"Name": {"Value": "box"}, "LocalTransform": {}, "MeshRef": {"Mesh": "box.brm"}}},
                  {"Id": 2, "Parent": "1", "Components": {"Name": {"Value": "lid"}, "LocalTransform": {"Position": [0, 1, 0]}, "Crate": {"Count": 7}}}]}
                """).Save(Project.Prefabs.PathOf("box"));
            Cube().Write(Path.Combine(Directory.CreateDirectory(Project.Content).FullName, "box.brm"));
        }

        /// <summary>One metre, its middle at the origin.</summary>
        static Geometry Cube()
        {
            var points = new List<float>(); var indices = new List<int>();
            for (int axis = 0; axis < 3; axis++)
                foreach (int side in new[] { -1, 1 })
                {
                    int first = points.Count / 3;
                    foreach (var (u, v) in new[] { (-.5f, -.5f), (.5f, -.5f), (.5f, .5f), (-.5f, .5f) })
                    {
                        var p = new float[3];
                        p[axis] = side * .5f; p[(axis + 1) % 3] = u; p[(axis + 2) % 3] = v;
                        points.AddRange(p);
                    }
                    indices.AddRange(side > 0 ? [first, first + 1, first + 2, first, first + 2, first + 3] : [first, first + 2, first + 1, first, first + 3, first + 2]);
                }
            int n = points.Count / 3;
            return new(points.ToArray(), points.ToArray(), new float[n * 4], new float[n * 2], Enumerable.Repeat(0xffffffff, n).ToArray(), indices.ToArray(), [new(0, indices.Count, "", 0)]);
        }

        public PrefabLibrary Prefabs(Func<Type, bool> copied) => new(Project.Prefabs.Folder, Project.Components, copied);
        public SceneSource Source() => SceneSource.Open(Place.Scene, Project.Prefabs);

        public SceneBakeReport Bake(float cell = 20, Func<Type, bool> copied = null, bool all = false) =>
            SceneBake.Bake(Source(), Baked, new() { Content = Project.Content, CellSize = cell, Copied = all ? null : copied ?? Copied });

        public string File(string name) => Path.Combine(Place.Scene, name);
        public void Dispose() => Place.Dispose();
    }

    /// <summary>A world the baked scene streams into.</summary>
    sealed class Game : IDisposable
    {
        public readonly EcsWorld World = new();
        public readonly R.CollisionWorld Collision = new();
        public readonly SceneCells Cells;
        public readonly WorldStreamer<SceneCell> Streamer;

        public Game(Yard yard, float load = 30, float unload = 40, Func<Type, bool> copied = null, bool all = false)
        {
            Cells = new SceneCells(yard.Baked, World, yard.Prefabs(all ? null : copied ?? Copied), Collision, layer: 3);
            Streamer = new(Cells, Cells.Streaming(load, unload));
        }

        public Game Go(float x, float z) { Check.That(Streamer.Preload(new(x, 0, z), TimeSpan.FromSeconds(20)), "the cells come within 20 seconds"); return this; }

        /// <summary>Every entity of the scene by its number, and where it stands.</summary>
        public SortedDictionary<int, N.Vector3> There()
        {
            var found = new SortedDictionary<int, N.Vector3>();
            foreach (int id in World.Filter().With<FromScene>().Build()) found.Add(World.Get<FromScene>(id).StableId, World.Get<WorldTransform>(id).Position);
            return found;
        }

        /// <summary>The height of what a ray straight down meets first.</summary>
        public float? Top(float x, float z) => Collision.Raycast(new R.Vector3(x, 100, z), new R.Vector3(0, -1, 0), out var hit, 200, 1 << 3, R.QueryTriggerInteraction.Ignore) ? 100 - hit.distance : null;

        public void Dispose() { Streamer.Dispose(); Cells.Dispose(); Collision.Dispose(); }
    }

    static string Text<T>(IEnumerable<T> all) => string.Join(" ", all);

    [Test]
    public static void ASceneBakesAndStreams()
    {
        using var yard = new Yard();
        var report = yard.Bake();
        Check.That(report.Done && report is { Cells: 25, Spawns: 300, Scenery: 300, Triangles: 3600, Written: 26 }, report + " " + Text(report.Errors));
        Check.That(yard.Bake() is { Done: true, Written: 0, Deleted: 0 }, "the same scene is the same bytes");

        // What the editor's side says is in the cells near 20, 20, and where.
        var source = yard.Source();
        source.LoadAll();
        var wanted = new SortedDictionary<int, N.Vector3>();
        foreach (int id in source.World.DescendantsOf(source.Root))
            if (source.World.Get<WorldTransform>(id).Position is { X: < 60, Z: < 60 } at && source.NodeOf(id).Path.Split('/')[0] is var own && own != "302") wanted.Add(source.StableIdOf(id), at);

        using var first = new Game(yard).Go(20, 20);
        using (var second = new Game(yard).Go(20, 20))
            Check.That(first.There().SequenceEqual(second.There()), "the same numbers on two runs");
        Check.That(first.There().SequenceEqual(wanted), $"{first.There().Count} of {wanted.Count}");
        Check.That(first.Cells.Active.Count == 9 && first.Cells.Active.Sum(c => c.Scenery.Length) == 108, $"{first.Cells.Active.Count} cells");
        ref readonly var item = ref first.Cells.Active.Single(c => c.Key.X == 0 && c.Key.Z == 0).Scenery[0];
        Check.That(item.Mesh == "box.brm" && item.StableId == 2 && item.Center == new N.Vector3(2, 0, 5) && MathF.Abs(item.Radius - MathF.Sqrt(.75f)) < 1e-5f, $"{item.StableId} at {item.Center}, {item.Radius}");
        foreach (int id in first.World.Filter().With<Crate>().Build())
            Check.That(first.World.Get<Crate>(id).Count == 7 && !first.World.Have<MeshRef>(id) && first.World.ParentOf(id) != 0, "a lid on its box, which has no mesh of its own");
        Check.That(MathF.Abs(first.Top(2, 5).Value - .5f) < .001f && MathF.Abs(first.Top(44, 45).Value - .5f) < .001f && first.Top(3, 9) == null, "the boxes are solid, with nothing between them");

        // Away from there it all goes, and what the game deleted is no trouble.
        first.World.Delete(first.World.Filter().With<Crate>().Build().First());
        first.Go(90, 90);
        Check.That(first.Top(2, 5) == null && first.Top(96, 95) != null && first.There().Values.All(p => p.X >= 40 && p.Z >= 40), "only what is near");
        first.Go(1000, 1000);
        Check.That(first.There().Count == 0 && first.Cells.Active.Count == 0 && first.Top(96, 95) == null, "nothing is left");
    }

    static int First(this EcsFilter filter) { foreach (int id in filter) return id; return 0; }
    static IEnumerable<int> Ids(EcsFilter filter) { var all = new List<int>(); foreach (int id in filter) all.Add(id); return all; }

    [Test]
    public static void WhatWasChangedOrMadeInTheSceneIsSpawnedSo()
    {
        using var yard = new Yard();
        // In cell 0, 0: a plain box; two with the same change inside; a thing made here with a box on it; a mark; a lone crate.
        PrefabFile.SaveText(yard.File("cells/0_0.scene.json"), """
            {"Version": 1, "Nodes": [
              {"Id": 2, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {"Position": [1, 0, 1]}}},
              {"Id": 3, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {"Position": [3, 0, 1], "Scale": 2}}, "Inside": {"2": {"Components": {"Crate": {"Count": 9}}}}},
              {"Id": 4, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {"Position": [6, 0, 1]}}, "Inside": {"2": {"Components": {"Crate": {"Count": 9}}}}},
              {"Id": 302, "Parent": "1", "Components": {"Name": {"Value": "table"}, "LocalTransform": {"Position": [1, 0, 8]}}},
              {"Id": 303, "Parent": "302", "Prefab": "box", "Components": {"LocalTransform": {"Position": [0, 5, 0]}}}]}
            """);
        File.Delete(yard.File("layers/signs.scene.json"));
        PrefabFile.SaveText(yard.File("scene.json"), """
            {"Version": 1, "NextId": 310, "Nodes": [{"Id": 1, "Components": {"Name": {"Value": "land"}, "LocalTransform": {}, "SceneGrid": {"CellSize": 10}, "Crate": {"Count": 42}}}]}
            """);
        var report = yard.Bake(cell: 10);
        Check.That(report.Done, Text(report.Errors));
        using var game = new Game(yard, load: 1, unload: 2).Go(5, 5);
        int Count(int own, string inside) { foreach (int id in Ids(game.World.Filter().With<Crate>().Build())) if (game.World.Get<FromScene>(id).StableId == SceneSource.StableId(own, inside)) return game.World.Get<Crate>(id).Count; return -1; }
        Check.That(Count(2, "2") == 7 && Count(3, "2") == 9 && Count(4, "2") == 9 && Count(303, "2") == 7, $"{Count(2, "2")} {Count(3, "2")} {Count(4, "2")} {Count(303, "2")}");
        var at = game.There();
        Check.That(at[SceneSource.StableId(3, "2")] == new N.Vector3(3, 2, 1) && at[SceneSource.StableId(303, "2")] == new N.Vector3(1, 6, 8) && at[302] == new N.Vector3(1, 0, 8), Text(at));
        var big = game.Cells.Active[0].Scenery.ToArray().Single(i => i.StableId == 3);
        Check.That(big.At.Scale == 2 && MathF.Abs(game.Top(3.9f, 1).Value - 1) < .001f, "as large as it was placed");
        Check.That(game.World.Get<Crate>(Ids(game.World.Filter().With<FromScene>().Build()).Single(id => game.World.Get<FromScene>(id).StableId == 1)).Count == 42 && game.World.IsEntityValid(game.Cells.Root), "the root's own");
        game.Go(1000, 1000);
        Check.That(game.There().Count == 1, "which stays");

        // The two that are the same share a prefab, and with everything copied the meshes are the entities' own.
        Check.That(BakedCell.Parse(File.ReadAllBytes(BakedScene.CellPath(yard.Baked, "0_0")), "").Prefabs.Count == 2, "one for the changed boxes, one for the table");
        Check.That(yard.Bake(cell: 10, all: true) is { Done: true, Scenery: 0 }, "a box with a live lid is spawned whole");
        using var whole = new Game(yard, load: 1, unload: 2, all: true).Go(5, 5);
        Check.That(Ids(whole.World.Filter().With<MeshRef>().Build()).Count() == 4, "with its mesh");
    }

    [Test]
    public static void OneCellForASceneLoadedWhole()
    {
        using var yard = new Yard();
        Check.That(yard.Bake(cell: 20).Done && yard.Bake(cell: 0) is { Done: true, Cells: 1, Deleted: 24 }, "what the larger bake left is gone");
        using var game = new Game(yard).Go(0, 0);
        Check.That(game.Cells.CellSize == 0 && game.There().Count == 600, $"{game.There().Count} entities");
        game.Go(-5000, 4000);
        Check.That(game.There().Count == 600, "wherever one is");
    }

    [Test]
    public static void ErrorsNameTheEntityAndNothingIsWritten()
    {
        using var yard = new Yard();
        PrefabFile.SaveText(yard.File("cells/0_0.scene.json"), """
            {"Version": 1, "Nodes": [
              {"Id": 2, "Parent": "1", "Prefab": "box"},
              {"Id": 2, "Parent": "1", "Prefab": "box"},
              {"Id": 3, "Parent": "1", "Prefab": "chest"}]}
            """);
        PrefabFile.SaveText(yard.File("cells/1_0.scene.json"), """{"Version": 1, "Nodes": [{"Id": 40, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {"Position": [15, 0, 5]}}, "Inside": {"9": {"Components": {"Crate": {"Count": 1}}}}}]}""");
        PrefabFile.SaveText(yard.File("cells/2_0.scene.json"), """{"Version": 1, "Nodes": [{"Id": 62, "Parent": "1", "Components": {"Name": {"Value": "rock"}, "LocalTransform": {"Position": [25, 0, 5]}, "MeshRef": {"Mesh": "rock.brm"}}}]}""");
        PrefabFile.SaveText(yard.File("cells/3_0.scene.json"), """{"Version": 1, "Nodes": [{"Id": 302, "Parent": "1", "Prefab": "box"}]}""");
        var report = yard.Bake();
        string all = string.Join("\n", report.Errors);
        bool Says(params string[] words) => report.Errors.Exists(e => words.All(e.Contains));
        Check.That(Says("0_0", "entity 2", "there twice") && Says("0_0", "entity 3", "chest") && Says("1_0", "entity 40", "changes 9 inside") && Says("2_0", "entity 62 (rock)", "rock.brm"), all);
        Check.That(report.Errors.Count >= 5 && Says("entity 302", "taken by one of"), all);
        Check.That(!report.Done && !Directory.Exists(yard.Baked), "nothing written");
        Check.That(BakeTools.Bake(yard.Project, "land") == 1 && BakeTools.Bake(yard.Project, "sea") == 1, "nor by the command");
    }

    /// <summary>Four flat tiles of 40 m at height 2, from 0, 0.</summary>
    static TerrainFiles Ground(Yard yard)
    {
        var files = TerrainFiles.Create(Path.Combine(Directory.CreateDirectory(Path.Combine(yard.Project.Content, "ground")).FullName), new TerrainSettings { Spacing = 5, TileSamples = 9, Materials = [], Layers = [new() { Name = "walk", Cell = 5, Derived = true }] });
        for (int x = 0; x < 2; x++)
            for (int z = 0; z < 2; z++)
            {
                var tile = new TerrainTile { X = x, Z = z, Heights = new ushort[81] };
                Array.Fill(tile.Heights, files.Settings.SampleOf(2));
                files.Save(tile);
            }
        PrefabFile.SaveText(yard.File("scene.json"), """
            {"Version": 1, "NextId": 310, "Nodes": [{"Id": 1, "Components": {"Name": {"Value": "land"}, "LocalTransform": {}, "SceneGrid": {"CellSize": 10}, "TerrainRef": {"Folder": "ground"}}}]}
            """);
        return files;
    }

    [Test]
    public static void TheTerrainComesWithTheCells()
    {
        using var yard = new Yard();
        Ground(yard);
        // (the tiles are 40 m, the scene is 100: what stands beyond them is wrong)
        var report = yard.Bake();
        Check.That(!report.Done && report.Errors.Exists(e => e.Contains("9_9") && e.Contains("outside the terrain")), Text(report.Errors.Take(3)));
        foreach (string file in Directory.GetFiles(yard.File("cells"))) File.Delete(file);
        void Cell(float y) => PrefabFile.SaveText(yard.File("cells/0_0.scene.json"), "{\"Version\": 1, \"Nodes\": [{\"Id\": 2, \"Parent\": \"1\", \"Prefab\": \"box\", \"Components\": {\"GroundSnap\": {\"Offset\": 0.5}, \"LocalTransform\": {\"Position\": [5, " + y.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", 5]}}}]}");
        Cell(3);
        report = yard.Bake();
        Check.That(report.Errors is [var one] && one.Contains("entity 2 (box)") && one.Contains("0.5 m above"), Text(report.Errors));
        Cell(2.5f);
        report = yard.Bake();
        Check.That(report is { Done: true, Cells: 16, Tiles: 4 }, report + Text(report.Errors));

        using var game = new Game(yard, load: 5, unload: 6).Go(18, 18);
        var ground = game.World.Service<Terrain>();
        Check.That(game.Cells.Active.Count == 4 && ground.Tiles.Count == 1, $"{game.Cells.Active.Count} cells on {ground.Tiles.Count} tiles");
        Check.That(ground.TryHeight(39, 39, out float height) && height == 2 && MathF.Abs(game.Top(30, 30).Value - 2) < .01f && MathF.Abs(game.Top(5, 5).Value - 3) < .01f, "ground to ask and to stand on, with a box on it");
        game.Go(40, 10);
        Check.That(ground.Tiles.Count == 2, "a tile in two cells is one");
        game.Go(70, 70);
        Check.That(ground.Tiles.Single() is { X: 1, Z: 1 } && game.Top(30, 30) == null, "the others went");
    }

    static void Wait(Func<bool> until, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!until()) { Check.That(clock.Elapsed.TotalSeconds < 30, $"{what}, within 30 seconds"); Thread.Sleep(5); }
    }

    static void MoveInTheEditor(Yard yard, string path, N.Vector3 to)
    {
        var d = new SceneDocument(yard.Project, "land") { Selected = path };
        d.Carry(d.Grab(), d.World.Get<WorldTransform>(d.Find(path)).Position, to, N.Quaternion.Identity, 1);
        Check.That(d.Save(false).Done, "saved");
    }

    [Test]
    public static void AnotherBakeTakesThePlaceOfTheLoaded()
    {
        using var yard = new Yard();
        var files = Ground(yard);
        foreach (string file in Directory.GetFiles(yard.File("cells"))) if (Path.GetFileName(file)[0] > '7' || Path.GetFileName(file)[2] > '7') File.Delete(file);
        Check.That(yard.Bake().Done, "baked");
        using var game = new Game(yard).Go(20, 20);
        int before = game.There().Count;
        MoveInTheEditor(yard, "2", new(3, 0, 9));
        yard.Bake();
        for (int i = 0; i < 60; i++) { Thread.Sleep(5); Check.That(game.Cells.Update() == 0, "nothing looks unless told to"); }

        game.Cells.Watch(.02f);
        int replaced = 0;
        Wait(() => (replaced += game.Cells.Update()) > 0, "the cell is replaced");
        Check.That(replaced == 1 && game.There()[2] == new N.Vector3(3, 0, 9) && game.There().Count == before, $"{replaced} cells, {game.There().Count} of {before} entities");
        Check.That(game.Top(3, 9) != null && game.Cells.Active.Single(c => c.Key is { X: 0, Z: 0 }).Scenery[0].Center == new N.Vector3(3, 0, 9), "and its body and its picture");

        // The ground of two tiles raised at their shared edge, which fits only when both are new.
        foreach (int x in new[] { 0, 1 })
        {
            var tile = files.Load(x, 0);
            for (int j = 1; j < 8; j++) tile.Heights[j * 9 + (x == 0 ? 8 : 0)] = files.Settings.SampleOf(5);
            files.Save(tile);
        }
        Check.That(yard.Bake() is { Done: true, Written: 3 }, "two tiles and the list");
        Wait(() => { game.Cells.Update(); return game.Cells.Terrain.TryHeight(40, 20, out float height) && height == 5; }, "the ground is raised");
        Check.That(MathF.Abs(game.Top(40, 21).Value - 5) < .01f, "to stand on too");

        // A cell that is no more, and one that is new.
        File.Delete(yard.File("cells/0_0.scene.json")); File.Delete(yard.File("cells/0_1.scene.json")); File.Delete(yard.File("cells/1_0.scene.json")); File.Delete(yard.File("cells/1_1.scene.json"));
        Check.That(yard.Bake().Done, "baked");
        Wait(() => { game.Cells.Update(); return game.There().Count == before - 24; }, "what was deleted goes");
    }

    /// <summary>The far end of <see cref="AChangeShowsInAnotherProcess"/>: nothing unless that test runs it.</summary>
    [Test]
    public static void TheOtherProcess()
    {
        if (Environment.GetEnvironmentVariable("CODEX_BAKED") is not { } baked) return;
        var world = new EcsWorld();
        var cells = new SceneCells(baked, world, new PrefabLibrary(Environment.GetEnvironmentVariable("CODEX_PREFABS"), new ComponentCatalog(typeof(Crate).Assembly), Copied));
        using var streamer = new WorldStreamer<SceneCell>(cells, cells.Streaming(30, 40));
        Check.That(streamer.Preload(new(20, 0, 20), TimeSpan.FromSeconds(20)), "streamed in");
        cells.Watch(.05f);
        N.Vector3 Box() { foreach (int id in Ids(world.Filter().With<FromScene>().Build())) if (world.Get<FromScene>(id).StableId == 2) return world.Get<WorldTransform>(id).Position; return default; }
        Console.WriteLine($"SEES {Box()}");
        var was = Box();
        Wait(() => { streamer.Update(new(20, 0, 20), default); cells.Update(); return Box() != was; }, "the change comes");
        Console.WriteLine($"SEES {Box()}");
    }

    [Test]
    public static void AChangeShowsInAnotherProcess()
    {
        using var yard = new Yard();
        yard.Bake();
        var start = new ProcessStartInfo(Environment.ProcessPath, "TheOtherProcess") { RedirectStandardOutput = true, UseShellExecute = false };
        start.Environment["CODEX_BAKED"] = yard.Baked; start.Environment["CODEX_PREFABS"] = yard.Project.Prefabs.Folder;
        using var other = Process.Start(start);
        string Seen() { while (other.StandardOutput.ReadLine() is { } line) if (line.StartsWith("SEES ")) return line[5..]; return "nothing more"; }
        string first = Seen();
        MoveInTheEditor(yard, "2", new(3, 0, 9));
        yard.Bake();
        string then = Seen();
        other.WaitForExit();
        Check.That(first == $"{new N.Vector3(2, 0, 5)}" && then == $"{new N.Vector3(3, 0, 9)}" && other.ExitCode == 0, $"{first}, then {then}");
    }

    [Test]
    public static void TheSceneryIsDrawn()
    {
        using var yard = new Yard();
        yard.Bake();
        using var game = new Game(yard).Go(20, 20);
        var frame = new FrameContext { Library = new MeshLibrary(name => new StaticMeshRenderer.Batch(new Microsoft.Xna.Framework.BoundingSphere(default, 1))) };
        game.World.SetService(frame);
        game.World.SetService(new CameraTarget { Width = 100, Height = 100 });
        var pipeline = new EcsPipeline<ESystemCategory>(game.World, ESystemCategory.LateUpdate);
        pipeline.Register(ESystemCategory.LateUpdate, w => new CameraSystem(w));
        pipeline.Register(ESystemCategory.LateUpdate, w => new MeshGatherSystem(w));
        pipeline.Register(ESystemCategory.LateUpdate, w => new SceneryGatherSystem(w));
        int camera = game.World.Create();
        game.World.Add(camera, new Camera { FieldOfView = MathF.PI / 2, Near = .1f, Far = 500 });
        // (from the far side of what is loaded, looking along -z)
        game.World.Add(camera, new WorldTransform { Position = new(30, 5, 100), Rotation = N.Quaternion.Identity, Scale = 1 });
        game.World.Add<ActiveCamera>(camera);
        void Tick() => pipeline.Tick(ESystemCategory.LateUpdate);

        Tick();
        Check.That(frame.Opaque.Count == 108 && frame.Blended.Count == 0 && frame.Casters.Count == 0, $"{frame.Opaque.Count} boxes seen");
        Check.That(frame.Opaque.Items[0] is { Mesh: not null, Opacity: 1 } one && (one.World.Translation - one.Bounds.Center).Length() < 1e-4f, "each with its mesh where it stands");
        // (a metre at 60 m and more is a pixel or less)
        frame.SmallestDrawn = 1.5f; frame.Area = new(0, 0, 100, 100);
        Tick();
        Check.That(frame.Opaque.Count is > 0 and < 60, $"{frame.Opaque.Count} large enough to draw");
        frame.SmallestDrawn = 0;
        game.World.Get<WorldTransform>(camera).Rotation = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, MathF.PI);
        Tick();
        Check.That(frame.Opaque.Count == 0, "none behind");
        game.World.Get<WorldTransform>(camera).Rotation = N.Quaternion.Identity;
        for (int i = 0; i < 100; i++) Tick();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) { game.Cells.Update(); Tick(); }
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "no garbage");
        game.Go(1000, 1000);
        Tick();
        Check.That(frame.Opaque.Count == 0, "gone with their cells");
    }

    /// <summary>A second scene, sea, with ids the first has too and terrain tiles of its own from x 80 on.</summary>
    static string Sea(Yard yard, int tileX = 2, float spacing = 5)
    {
        string folder = Path.Combine(yard.Project.Scenes, "sea"), ground = Path.Combine(yard.Project.Content, "seabed");
        foreach (string old in new[] { folder, ground }) if (Directory.Exists(old)) Directory.Delete(old, true);
        var files = TerrainFiles.Create(ground, new TerrainSettings { Spacing = spacing, TileSamples = 9, Materials = [], Layers = [new() { Name = "walk", Cell = spacing, Derived = true }] });
        var tile = new TerrainTile { X = tileX, Z = 0, Heights = new ushort[81] };
        Array.Fill(tile.Heights, files.Settings.SampleOf(2));
        files.Save(tile);
        float x = tileX * 8 * spacing + 5;
        PrefabFile.SaveText(Path.Combine(folder, "scene.json"), """
            {"Version": 1, "NextId": 310, "Nodes": [{"Id": 1, "Components": {"Name": {"Value": "sea"}, "LocalTransform": {}, "SceneGrid": {"CellSize": 10}, "TerrainRef": {"Folder": "seabed"}}}]}
            """);
        PrefabFile.SaveText(Path.Combine(folder, "cells", $"{(int)x / 10}_0.scene.json"), "{\"Version\": 1, \"Nodes\": [{\"Id\": 2, \"Parent\": \"1\", \"Prefab\": \"box\", \"Components\": {\"LocalTransform\": {\"Position\": [" + x + ", 2, 5]}}}]}");
        var report = SceneBake.Bake(SceneSource.Open(folder, yard.Project.Prefabs), yard.Project.BakedOf("sea"), new() { Content = yard.Project.Content, CellSize = 20, Copied = Copied });
        Check.That(report.Done, Text(report.Errors));
        return yard.Project.BakedOf("sea");
    }

    [Test]
    public static void SeveralScenesShareAWorld()
    {
        using var yard = new Yard();
        Ground(yard);
        foreach (string file in Directory.GetFiles(yard.File("cells"))) File.Delete(file);
        PrefabFile.SaveText(yard.File("cells/0_0.scene.json"), "{\"Version\": 1, \"Nodes\": [{\"Id\": 2, \"Parent\": \"1\", \"Prefab\": \"box\", \"Components\": {\"LocalTransform\": {\"Position\": [5, 2, 5]}}}]}");
        Check.That(yard.Bake().Done, "the first");
        string sea = Sea(yard);

        using var game = new Game(yard, load: 200, unload: 300).Go(40, 5);
        var set = game.World.Service<SceneSet>();
        var ground = game.World.Service<Terrain>();
        int Boxes(string scene) { int n = 0; foreach (int id in Ids(game.World.Filter().With<FromScene>().With<Crate>().Build())) if (game.World.Get<FromScene>(id).Scene == FromScene.NumberOf(scene)) n++; return n; }
        Check.That(ground.Tiles.Count == 4 && game.Top(100, 5) == null && Boxes("land") == 1 && Boxes("sea") == 0, "one alone");
        int before = set.Revision;

        var cells = new SceneCells(sea, game.World, yard.Prefabs(Copied), game.Collision, layer: 3);
        var streamer = new WorldStreamer<SceneCell>(cells, cells.Streaming(200, 300));
        Check.That(streamer.Preload(new(40, 0, 5), TimeSpan.FromSeconds(20)), "the second comes");
        Check.That(set.All.Count == 2 && set.Find("sea") == cells && set.Find("land") == game.Cells && game.World.Service<SceneCells>() == game.Cells && set.Revision != before, "both are known");
        Check.That(Boxes("land") == 1 && Boxes("sea") == 1 && FromScene.NumberOf("land") != FromScene.NumberOf("sea"), "the same id in each, told apart by the scene");
        Check.That(cells.Terrain == ground && ground.Tiles.Count == 5 && MathF.Abs(game.Top(100, 30).Value - 2) < .01f && MathF.Abs(game.Top(30, 30).Value - 2) < .01f, "one ground to stand on");

        bool Refused(string folder) { try { _ = new SceneCells(folder, game.World, yard.Prefabs(Copied), game.Collision, layer: 3); return false; } catch (InvalidOperationException) { return true; } }
        Check.That(Refused(sea) && set.All.Count == 2, "not the same one twice");

        streamer.Dispose(); cells.Dispose();
        Check.That(set.All.Count == 1 && ground.Tiles.Count == 4 && Boxes("land") == 1 && Boxes("sea") == 0, "it goes alone");
        Check.That(game.Top(100, 30) == null && MathF.Abs(game.Top(30, 30).Value - 2) < .01f, "and leaves the other its ground");
        Check.That(Refused(Sea(yard, tileX: 1)), "a tile both have");
        Check.That(Refused(Sea(yard, spacing: 4)), "grounds that do not fit");
        Check.That(set.All.Count == 1 && ground.Tiles.Count == 4, "and nothing changed");
    }

    [Test]
    public static void TheSceneryOfSeveralScenesIsDrawn()
    {
        using var yard = new Yard();
        yard.Bake();
        string folder = Path.Combine(yard.Project.Scenes, "far");
        foreach (string file in Directory.GetFiles(yard.Place.Scene, "*.json", SearchOption.AllDirectories))
            PrefabFile.SaveText(Path.Combine(folder, Path.GetRelativePath(yard.Place.Scene, file)), File.ReadAllText(file));
        Check.That(SceneBake.Bake(SceneSource.Open(folder, yard.Project.Prefabs), yard.Project.BakedOf("far"), new() { Content = yard.Project.Content, CellSize = 20, Copied = Copied }).Done, "baked");
        using var game = new Game(yard).Go(20, 20);
        var frame = new FrameContext { Library = new MeshLibrary(name => new StaticMeshRenderer.Batch(new Microsoft.Xna.Framework.BoundingSphere(default, 1))) };
        game.World.SetService(frame);
        game.World.SetService(new CameraTarget { Width = 100, Height = 100 });
        var pipeline = new EcsPipeline<ESystemCategory>(game.World, ESystemCategory.LateUpdate);
        pipeline.Register(ESystemCategory.LateUpdate, w => new CameraSystem(w));
        pipeline.Register(ESystemCategory.LateUpdate, w => new MeshGatherSystem(w));
        pipeline.Register(ESystemCategory.LateUpdate, w => new SceneryGatherSystem(w));
        int camera = game.World.Create();
        game.World.Add(camera, new Camera { FieldOfView = MathF.PI / 2, Near = .1f, Far = 500 });
        game.World.Add(camera, new WorldTransform { Position = new(30, 5, 100), Rotation = N.Quaternion.Identity, Scale = 1 });
        game.World.Add<ActiveCamera>(camera);
        int Seen() { pipeline.Tick(ESystemCategory.LateUpdate); return frame.Opaque.Count; }
        int one = Seen();
        var cells = new SceneCells(yard.Project.BakedOf("far"), game.World, yard.Prefabs(Copied), game.Collision, layer: 3);
        var streamer = new WorldStreamer<SceneCell>(cells, cells.Streaming(30, 40));
        Check.That(streamer.Preload(new(20, 0, 20), TimeSpan.FromSeconds(20)), "the second comes");
        int both = Seen();
        streamer.Dispose(); cells.Dispose();
        int left = Seen();
        Check.That(one > 0 && both == one * 2 && left == one, $"{one} seen, {both} with the second, {left} after it");
    }

    [Test]
    public static void TheProjectsCommands()
    {
        Check.That(ProjectCommand.Fill("\"a b/game.exe\" --map \"{scene}\" --at {at}", "isles/one", "1,2,3") == "\"a b/game.exe\" --map \"isles/one\" --at 1,2,3", "filled in");
        Check.That(ProjectCommand.Split("\"a b/game.exe\" --map x") == ("a b/game.exe", "--map x") && ProjectCommand.Split("dotnet run -- x") == ("dotnet", "run -- x") && ProjectCommand.Split("game") == ("game", ""), "taken apart");
        using var yard = new Yard();
        File.WriteAllText(Path.Combine(yard.Place.Folder, "bake it.cmd"), "@echo off\r\necho baking %1\r\necho of %CD%\r\necho trouble 1>&2\r\nexit /b 3\r\n");
        using var command = ProjectCommand.Start("\"bake it.cmd\" land", yard.Place.Folder, read: true);
        Wait(() => !command.Running, "it ends");
        Check.That(command.ExitCode == 3 && !command.Succeeded && command.Lines.Contains("baking land") && command.Lines.Any(l => l.StartsWith("trouble")) && command.Lines.Any(l => l.Contains("codex-scene-cells-test")), Text(command.Lines));
        bool refused = false;
        try { ProjectCommand.Start("no-such-program at all", yard.Place.Folder, read: true); } catch (InvalidOperationException) { refused = true; }
        Check.That(refused, "one that is not there");

        // The stock bake, as the editor's command line runs it; the layers a bake writes are read again.
        var ground = Ground(yard);
        foreach (string file in Directory.GetFiles(yard.File("cells"))) File.Delete(file);
        Check.That(BakeTools.Bake(yard.Project, null, cell: 20) == 0 && File.Exists(Path.Combine(yard.Baked, BakedScene.File)), "all scenes, to the project's folder");
        var terrain = new SceneDocument(yard.Project, "land").Terrain;
        ground.SaveLayer("walk", 1, 0, Enumerable.Repeat((byte)7, 64).ToArray());
        Check.That(terrain.ReadDerived() == 1 && terrain.Terrain.Layer("walk").At(41, 1) == 7 && !terrain.Dirty && terrain.ReadDerived() == 0, "as the bake wrote it, and nothing to save");
    }
}
