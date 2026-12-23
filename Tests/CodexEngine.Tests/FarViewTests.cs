using CodexEngine.Editor;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Runtime.Terrains;
using CodexEngine.Streaming;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>The bake's far cells shown beyond the loaded cells of an open scene: nothing twice, nothing missing, and what is out of date is known.</summary>
static class FarViewTests
{
    /// <summary>The scene of 10 by 10 cells of 10 m with three boxes in each, on 100 m of flat ground, baked with two far levels.</summary>
    sealed class Land : IDisposable
    {
        public readonly SceneCellsTests.Place Place = new();
        public string Baked => Place.Project.BakedOf("land");
        public string Ground => Path.Combine(Place.Project.Content, "ground");
        readonly string scene;

        public Land(bool ground = true, float far = .5f)
        {
            scene = Path.Combine(Place.Scene, "scene.json");
            PrefabFile.Parse("""{"Version": 1, "Nodes": [{"Id": 1, "Components": {"Name": {"Value": "box"}, "LocalTransform": {}, "MeshRef": {"Mesh": "box.brm"}}}]}""").Save(Place.Project.Prefabs.PathOf("box"));
            Directory.CreateDirectory(Place.Project.Content);
            SceneBakeTests.Yard.Cube().Write(Path.Combine(Place.Project.Content, "box.brm"));
            if (ground)
            {
                var files = TerrainFiles.Create(Directory.CreateDirectory(Ground).FullName, new TerrainSettings { Base = -10, Spacing = 5, TileSamples = 5, Materials = [], Layers = [] });
                for (int x = 0; x < 5; x++)
                    for (int z = 0; z < 5; z++)
                    {
                        var tile = new TerrainTile { X = x, Z = z, Heights = new ushort[25] };
                        Array.Fill(tile.Heights, files.Settings.SampleOf(-1));
                        files.Save(tile);
                    }
                PrefabFile.SaveText(scene, File.ReadAllText(scene).Replace("\"SceneGrid\"", "\"TerrainRef\": {\"Folder\": \"ground\"}, \"SceneGrid\""));
            }
            Bake(far);
        }

        public void Bake(float smallest = .5f)
        {
            var report = SceneBake.Bake(SceneSource.Open(Place.Scene, Place.Project.Prefabs), Baked, new() { Content = Place.Project.Content, CellSize = 10, Far = new() { Factor = 2, Smallest = [smallest, smallest] } });
            Check.That(report.Done && report.FarCells > 0, report + " " + string.Join("; ", report.Errors.Take(3)));
        }

        public void Dispose() => Place.Dispose();
    }

    /// <summary>The view stands over a cell until nothing more comes, of the scene and of its far cells.</summary>
    static void Look(SceneDocument d, int x, int z, Func<bool> until = null)
    {
        var end = DateTime.UtcNow.AddSeconds(20);
        for (int quiet = 0, last = -1; quiet < 5;)
        {
            d.Settle();
            d.Stream(SceneCellsTests.At(x, z), SceneCellsTests.At(x, z));
            int now = d.Revision + (d.Far?.Revision ?? 0);
            if (d.Loading || d.Far?.Loading == true || now != last || until?.Invoke() == false) { quiet = 0; Thread.Sleep(1); } else quiet++;
            last = now;
            Check.That(DateTime.UtcNow < end, "it comes to rest within 20 seconds");
        }
    }

    /// <summary>Where each box is shown: those of the document, and those of the far cells that are not hidden.</summary>
    static List<(int X, int Z)> Boxes(SceneDocument d)
    {
        var all = new List<(int, int)>();
        foreach (int id in d.All()) if (d.World.Have<MeshRef>(id)) Add(d.World.Get<WorldTransform>(id).Position);
        foreach (var cell in d.Far.Cells) for (int i = 0; i < cell.Hidden.Length; i++) if (!cell.Hidden[i]) Add(cell.Baked.Scenery[i].Center);
        return all;
        void Add(N.Vector3 at) => all.Add(((int)MathF.Round(at.X), (int)MathF.Round(at.Z)));
    }

    static void EachOnce(SceneDocument d, string when)
    {
        var all = Boxes(d);
        Check.That(all.Count == 300 && all.Distinct().Count() == 300, $"{when}: {all.Count} boxes shown at {all.Distinct().Count()} places, not 300");
    }

    [Test]
    public static void FarCellsAreHiddenWhereFineOnesAreLoaded()
    {
        using var land = new Land();
        // (three fine cells each way: one and a half of the nearer far level's)
        var d = land.Place.Open(22);
        Look(d, 0, 0);
        Check.That(d.Far != null && d.FarProblem == null, d.FarProblem ?? "no far view");
        int loaded = d.AllCells.Count(c => d.IsLoaded(c.X, c.Z));
        Check.That(loaded is > 0 and < 100, $"{loaded} cells loaded");
        // (cells of 20 and 40 m over fine ones of 10: some are covered in part only)
        Check.That(d.Far.Cells.Any(c => c.Shown > 0 && c.Shown < c.Hidden.Length), "a far cell is covered in part");
        EachOnce(d, "at a corner");
        Look(d, 5, 4);
        EachOnce(d, "in the middle");
        // (those far away go again unless the view reaches over them)
        d.Reach = 200;
        d.LoadCells(d.AllCells.ToArray());
        Look(d, 5, 4);
        Check.That(d.Far.Cells.All(c => c.Shown == 0), "all loaded: nothing from afar");
        d.StopStreaming();
    }

    [Test]
    public static void WhatIsDeletedDoesNotComeBackFromAfar()
    {
        using var land = new Land();
        var d = land.Place.Open();
        Look(d, 0, 0);
        int box = d.All().First(id => d.World.Have<MeshRef>(id) && d.World.Get<WorldTransform>(id).Position is { X: < 10, Z: < 10 });
        d.Selected = d.NodeOf(box).Path;
        Check.That(d.Delete(), "it is deleted");
        d.Settle();
        Look(d, 0, 0);
        Check.That(Boxes(d).Count == 299, $"{Boxes(d).Count} boxes shown");
        d.StopStreaming();
    }

    [Test]
    public static void ItsAgeIsKnown()
    {
        using var land = new Land();
        var d = land.Place.Open();
        bool Known() => d.Far?.Cells.Count > 0 && d.Far.Cells.All(c => c.Age != FarAge.Looking);
        Look(d, 0, 0, Known);
        Check.That(d.Far.Aged is (0, 0) && d.Far.Cells.All(c => c.Age == FarAge.Current), "just baked: current");
        d.StopStreaming();

        // (another file of one cell, written outside)
        string file = Path.Combine(land.Place.Scene, "cells", "9_9.scene.json");
        string was = File.ReadAllText(file);
        File.WriteAllText(file, was.Replace("[92, 0, 95]", "[93, 0, 95]"));
        Check.That(File.ReadAllText(file) != was, "the cell is another");
        d = land.Place.Open();
        Look(d, 0, 0, Known);
        Check.That(d.Far.Cells.All(c => (c.Age == FarAge.Old) == (c.X0 <= 90 && c.X0 + c.Side > 90 && c.Z0 <= 90 && c.Z0 + c.Side > 90)), "those over it are out of date, no others");
        d.StopStreaming();
        File.WriteAllText(file, was.Replace("\n", "\r\n"));
        d = land.Place.Open();
        Look(d, 0, 0, Known);
        Check.That(d.Far.Aged is (0, 0), "how its lines end is no change");
        d.StopStreaming();

        // (a prefab that stands everywhere)
        string box = land.Place.Project.Prefabs.PathOf("box");
        File.WriteAllText(box, File.ReadAllText(box).Replace("\"box\"", "\"case\""));
        d = land.Place.Open();
        Look(d, 0, 0, Known);
        Check.That(d.Far.Cells.All(c => c.Age == FarAge.Old), "a prefab makes all it is in old");
        d.StopStreaming();
    }

    [Test]
    public static void TheGroundBelowCountsToo()
    {
        using var land = new Land();
        var files = new TerrainFiles(land.Ground);
        var tile = files.Load(4, 4);
        tile.Heights[12]++;
        files.Save(tile);
        var d = land.Place.Open();
        Look(d, 0, 0, () => d.Far?.Cells.Count > 0 && d.Far.Cells.All(c => c.Age != FarAge.Looking));
        Check.That(d.Far.Cells.Any(c => c.Age == FarAge.Old) && d.Far.Cells.All(c => (c.Age == FarAge.Old) == (c.X0 + c.Side > 80 && c.Z0 + c.Side > 80)), "the far cells over the tile are out of date");
        Check.That(d.Far.Grounds.Count == 2 && d.Far.Grounds[1].TryHeight(70, 70, out float height) && MathF.Abs(height + 1) < .1f, "there is ground far away");
        Check.That(d.Terrain.Terrain.Tile(4, 4) == null && d.TryGround(new(90, 50, 90), new(0, -1, 0), 100, out var at) && MathF.Abs(at.Y + 1) < .2f, "a ray finds it where none is loaded");
        d.StopStreaming();
    }

    [Test]
    public static void WhatIsNotSavedMakesItOld()
    {
        using var land = new Land();
        var d = land.Place.Open();
        Look(d, 0, 0, () => d.Far?.Cells.Count > 0 && d.Far.Cells.All(c => c.Age != FarAge.Looking));
        int box = d.All().First(id => d.World.Have<MeshRef>(id) && d.World.Get<WorldTransform>(id).Position is { X: < 10, Z: < 10 });
        var to = d.World.Get<WorldTransform>(box); to.Position.X += 1;
        d.Place(box, in to); d.Settle();
        Look(d, 0, 0);
        Check.That(d.Far.Cells.All(c => (c.Age == FarAge.Old) == (c.X0 <= 0 && c.Z0 <= 0)), "the cells over it, at once");
        d.Undo();
        Look(d, 0, 0);
        Check.That(d.Far.Aged.Old == 0, "undone it is as baked");
        d.StopStreaming();
    }

    [Test]
    public static void NoBakeOrNoneFarIsAsBefore()
    {
        using var land = new Land();
        var d = land.Place.Open();
        d.ShowsFar = false;
        Look(d, 0, 0);
        Check.That(d.Far == null, "switched off");
        d.StopStreaming();
        d = land.Place.Open();
        Check.That(!d.ShowsFar, "and remembered");
        d.ShowsFar = true;
        Directory.Delete(land.Baked, true);
        Look(d, 0, 0);
        Check.That(d.Far == null && d.FarProblem == null, "nothing baked, nothing wrong");
        d.StopStreaming();
    }

    /// <summary>What an older bake, or a game's own, does not say is not known; what is shown is still right.</summary>
    [Test]
    public static void AnOldBakeHasNoAge()
    {
        using var land = new Land(ground: false);
        var read = new SceneReader(land.Baked);
        // (the cells again, each without the record)
        var writer = new SceneWriter(land.Baked, "land", read.CellSize, read.Origin, read.FarLevels, read.FarFactor);
        for (int level = 1; level <= read.FarLevels; level++)
            for (int x = 0; x < 10; x++)
                for (int z = 0; z < 10; z++)
                {
                    var key = new CellKey(x, z, level);
                    if (!read.Exists(key)) continue;
                    var pieces = read.Read(key).Scenery.ToArray();
                    writer.FarCell(key, Array.ConvertAll(pieces, i => (new SceneryPlace("box.brm", i.At, default, i.Radius, i.StableId), (int)(i.Center.X / 10), (int)(i.Center.Z / 10))));
                }
        writer.Finish();
        var d = land.Place.Open();
        Look(d, 0, 0);
        Check.That(d.Far.Cells.Count > 0 && d.Far.Cells.All(c => c.Age == FarAge.Unknown) && d.Far.Aged is (0, > 0), "their age is not known");
        EachOnce(d, "without a record");
        d.StopStreaming();
    }

    [Test]
    public static void TheRecordIsReadAsWritten()
    {
        using var land = new Land();
        var read = new SceneReader(land.Baked);
        var stamps = new SourceStamps(land.Place.Scene, land.Place.Project.Prefabs, land.Ground);
        stamps.Refresh();
        var cell = read.Read(new(1, 2, 1));
        var from = FarSources.Of(cell);
        Check.That(from != null && from.FileOf.Length == cell.Scenery.Length && from.Files.Length == 4 && from.Tiles is [{ X: 1, Z: 2 }] && from.Ground != 0, "four files and a tile");
        for (int i = 0; i < from.FileOf.Length; i++)
            Check.That(from.Files[from.FileOf[i]].File == $"cells/{(int)(cell.Scenery[i].Center.X / 10)}_{(int)(cell.Scenery[i].Center.Z / 10)}.scene.json", $"piece {i} is of {from.Files[from.FileOf[i]].File}");
        Check.That(!from.IsOlderThan(stamps.Under(10, 20, 40, 40, 60)) && from.IsOlderThan(stamps.Under(10, 0, 0, 20, 20)), "as the bake, so the editor");
    }
}
