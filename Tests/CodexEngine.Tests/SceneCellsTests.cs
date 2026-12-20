using CodexECS;
using CodexEngine.Editor;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Tests;

using N = System.Numerics;

/// <summary>A scene of many cells as the editor has it open: those near the view loaded, its layers, looking through its files.</summary>
static class SceneCellsTests
{
    const int Cell = 10, Across = 10;

    /// <summary>A project with a scene of 100 cells, 0 to 9 each way, three boxes in each, and a layer with one entity.</summary>
    internal sealed class Place : IDisposable
    {
        public readonly string Folder = Path.Combine(Path.GetTempPath(), "codex-scene-cells-test-" + Guid.NewGuid().ToString("N"));
        public readonly EditorProject Project;
        public string Scene => Path.Combine(Project.Scenes, "land");

        public Place(bool scene = true)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, EditorProject.FileName), "{}");
            Project = new EditorProject(Folder);
            PrefabFile.Parse("""
                {"Version": 1, "Nodes": [
                  {"Id": 1, "Components": {"Name": {"Value": "box"}, "LocalTransform": {}, "MeshRef": {"Mesh": "box.brm"}}},
                  {"Id": 2, "Parent": "1", "Components": {"Name": {"Value": "lid"}, "LocalTransform": {"Position": [0, 1, 0]}, "GroundSnap": {}}}]}
                """).Save(Project.Prefabs.PathOf("box"));
            if (!scene) return;
            int id = 2;
            for (int x = 0; x < Across; x++)
                for (int z = 0; z < Across; z++)
                    Write($"cells/{x}_{z}", string.Join(",", Enumerable.Range(0, 3).Select(i =>
                        "{\"Id\": " + id++ + ", \"Parent\": \"1\", \"Prefab\": \"box\", \"Components\": {\"LocalTransform\": {\"Position\": [" + (x * Cell + 2 + i * 2) + ", 0, " + (z * Cell + 5) + "]}}}")));
            Write("layers/signs", "{\"Id\": " + id++ + ", \"Parent\": \"1\", \"Components\": {\"Name\": {\"Value\": \"sign\"}, \"LocalTransform\": {\"Position\": [5, 3, 5]}, \"SceneLayer\": {\"Name\": \"signs\"}}}");
            File.WriteAllText(Path.Combine(Scene, "scene.json"), "{\"Version\": 1, \"NextId\": " + id + ", \"Nodes\": [{\"Id\": 1, \"Components\": {\"Name\": {\"Value\": \"land\"}, \"LocalTransform\": {}, \"SceneGrid\": {\"CellSize\": " + Cell + "}}}]}");
        }

        void Write(string name, string nodes) => PrefabFile.SaveText(Path.Combine(Scene, name + ".scene.json"), "{\"Version\": 1, \"Nodes\": [" + nodes + "]}");

        public ComponentType Type<T>() => Project.Components.Find(typeof(T).Name);

        public SceneDocument Open(float reach = 12)
        {
            var d = new SceneDocument(Project, "land", all: false);
            d.Reach = reach;
            return d;
        }

        public Dictionary<string, string> Texts() => Directory.GetFiles(Scene, "*.json", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(Scene, f).Replace('\\', '/'), File.ReadAllText);

        public void Dispose() => Directory.Delete(Folder, true);
    }

    internal static N.Vector3 At(int x, int z) => new(x * Cell + 5, 0, z * Cell + 5);

    /// <summary>The view stands over a cell until nothing more comes or goes.</summary>
    internal static void Look(SceneDocument d, int x, int z)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        for (int quiet = 0, last = -1; quiet < 5; )
        {
            d.Settle();
            d.Stream(At(x, z), At(x, z));
            int now = d.Revision;
            if (d.Loading || now != last) { quiet = 0; Thread.Sleep(1); } else quiet++;
            last = now;
            Check.That(DateTime.UtcNow < until, "the cells come within 20 seconds");
        }
    }

    internal static string Loaded(SceneDocument d) => string.Join(" ", d.AllCells.Where(c => d.IsLoaded(c.X, c.Z)).Select(c => $"{c.X}_{c.Z}"));
    static void Do(SceneDocument d, Action act) { act(); d.Settle(); }
    static void Move(SceneDocument d, string path, N.Vector3 to) { d.Selected = path; Do(d, () => d.Carry(d.Grab(), d.World.Get<WorldTransform>(d.Find(path)).Position, to, N.Quaternion.Identity, 1)); }
    /// <summary>The lowest id of the three in a cell.</summary>
    static string First(int x, int z) => (2 + (x * Across + z) * 3).ToString();

    static bool Refused(Action act) { try { act(); return false; } catch (InvalidOperationException) { return true; } }

    [Test]
    public static void OnlyTheCellsNearTheViewAreLoaded()
    {
        using var place = new Place();
        var d = place.Open();
        Check.That(d.Streams && d.AllCells.Count == 100 && Loaded(d) == "" && d.Layers.Single() == "signs", "opened with no cell, and its layer");
        Look(d, 0, 0);
        Check.That(d.IsLoaded(0, 0) && d.IsLoaded(1, 1) && !d.IsLoaded(3, 0) && !d.IsLoaded(9, 9), Loaded(d));
        Check.That(!d.Dirty && !d.CanUndo, "loading is no change");
        Check.That(d.World.ParentOf(d.Find(First(0, 0))) == d.Root && d.Title(d.Find(First(0, 0))) == "box", "what is in them is there");
        Look(d, 9, 9);
        Check.That(d.IsLoaded(9, 9) && !d.IsLoaded(0, 0) && d.Find(First(0, 0)) == 0, "the others went: " + Loaded(d));
        Check.That(!d.Dirty && !d.CanUndo, "nor is letting go");
        d.StopStreaming();
    }

    [Test]
    public static void WhatIsNotSavedOrSelectedStays()
    {
        using var place = new Place();
        var d = place.Open();
        Look(d, 0, 0);
        Move(d, First(0, 0), new(3, 0, 8));
        d.Selected = First(1, 0);
        Look(d, 9, 9);
        Check.That(d.IsLoaded(0, 0) && d.IsUnsaved(0, 0), "a cell with changes stays");
        Check.That(d.IsLoaded(1, 0) && !d.IsUnsaved(1, 0) && !d.IsLoaded(1, 1), "so does one with something selected: " + Loaded(d));
        d.Select([]);
        Look(d, 9, 9);
        Check.That(d.IsLoaded(0, 0) && !d.IsLoaded(1, 0), "until it is not");
        Check.That(d.Save(false).Done, "saved");
        Look(d, 9, 9);
        Check.That(!d.IsLoaded(0, 0), "and the changed one once it is saved");
        d.StopStreaming();
    }

    [Test]
    public static void AChangeInOneCellSavesOnlyItsFile()
    {
        using var place = new Place();
        var before = place.Texts();
        var d = place.Open();
        Look(d, 4, 4);
        Move(d, First(4, 4), new(43, 0, 48));
        Check.That(d.Save(false).Done, "saved");
        var after = place.Texts();
        var changed = before.Where(t => after.GetValueOrDefault(t.Key) != t.Value).Select(t => t.Key).ToArray();
        Check.That(after.Count == before.Count && changed.SequenceEqual(["cells/4_4.scene.json"]), string.Join(" ", changed));
        d.StopStreaming();
    }

    [Test]
    public static void AStepGoesBackInCellsThatWereLetGo()
    {
        using var place = new Place();
        var before = place.Texts();
        var d = place.Open();
        Look(d, 0, 0);
        Move(d, First(0, 0), new(3, 0, 8));
        Check.That(d.Save(false).Done, "saved");
        d.Select([]);
        Look(d, 9, 9);
        Check.That(!d.IsLoaded(0, 0), "let go");
        d.Undo();
        Check.That(d.IsLoaded(0, 0) && d.World.Get<WorldTransform>(d.Find(First(0, 0))).Position == new N.Vector3(2, 0, 5) && d.AllCells.Count == 100, "undone, and the cell is back");
        Check.That(d.Unsaved.SequenceEqual(["cells/0_0.scene.json"]), string.Join(" ", d.Unsaved));
        d.Redo();
        Check.That(!d.Dirty, "done again it is as saved");
        // Into a cell that is not loaded: nothing of what is there is lost.
        Move(d, First(0, 0), At(5, 5));
        Check.That(d.IsLoaded(5, 5) && d.Files()["cells/5_5.scene.json"].Count == 4 && d.Save(false).Done, "over the border");
        Check.That(PrefabFile.Load(Path.Combine(place.Scene, "cells/5_5.scene.json")).Nodes.Count == 4 && PrefabFile.Load(Path.Combine(place.Scene, "cells/0_0.scene.json")).Nodes.Count == 2, "four in one and two in the other");
        d.Undo(); d.Undo();
        Check.That(d.Save(false).Done, "saved again");
        var after = place.Texts();
        Check.That(after.Count == before.Count && before.All(t => PrefabFile.Parse(after[t.Key]).ToText() == PrefabFile.Parse(t.Value).ToText()), "all undone it is as it was");
        d.StopStreaming();
    }

    [Test]
    public static void AnotherCellSizeIsForAllOfThem()
    {
        using var place = new Place();
        var d = place.Open();
        Look(d, 0, 0);
        Do(d, () => d.Set(d.Root, place.Type<SceneGrid>(), new SceneGrid { CellSize = 50 }));
        Check.That(!d.Streams && d.Files().Where(f => f.Key.StartsWith("cells/")).Sum(f => f.Value.Count) == 300, "all are loaded for it");
        Check.That(d.Save(false).Done && Directory.GetFiles(Path.Combine(place.Scene, "cells")).Length == 4, "and lie in four files");
        Check.That(d.Streams, "then they come and go again");
        d.Undo();
        Check.That(d.Save(false).Done && Directory.GetFiles(Path.Combine(place.Scene, "cells")).Length == 100, "undone, in a hundred");
        d.StopStreaming();
    }

    [Test]
    public static void UnsavedCellsAreThereNextTime()
    {
        using var place = new Place();
        var d = place.Open();
        Look(d, 7, 2);
        Move(d, First(7, 2), new(73, 0, 28));
        string kept = Path.Combine(place.Folder, "kept");
        Check.That(d.KeepPending(kept), "kept");
        d.StopStreaming();
        d = new SceneDocument(place.Project, "land", kept, all: false);
        d.Settle();
        Check.That(d.IsLoaded(7, 2) && d.IsUnsaved(7, 2) && Loaded(d) == "7_2", "only what had changes is loaded: " + Loaded(d));
        Check.That(d.World.Get<WorldTransform>(d.Find(First(7, 2))).Position == new N.Vector3(73, 0, 28), "with them");
        Look(d, 0, 0);
        Check.That(d.IsLoaded(7, 2) && d.Save(false).Done, "it stays until saved");
        d.StopStreaming();
    }

    [Test]
    public static void ACellThatCannotBeReadSaysSo()
    {
        using var place = new Place();
        File.WriteAllText(Path.Combine(place.Scene, "cells/1_0.scene.json"), "{ not json");
        var d = place.Open();
        Look(d, 0, 0);
        Check.That(d.ProblemOf(1, 0) != null && !d.IsLoaded(1, 0) && d.IsLoaded(0, 0), "the others are there");
        Check.That(!d.Dirty && File.ReadAllText(Path.Combine(place.Scene, "cells/1_0.scene.json")) == "{ not json", "and its file is left alone");
        d.StopStreaming();
    }

    [Test]
    public static void LayersAreHiddenLockedAndFilled()
    {
        using var place = new Place();
        var d = place.Open();
        Look(d, 0, 0);
        int sign = d.All().First(id => d.Title(id) == "sign");
        string path = d.NodeOf(sign).Path;
        d.Selected = path;
        d.Hide("signs", true);
        Check.That(!d.Shown().Contains(sign) && d.All().Contains(sign) && d.Selected != path && !d.Dirty, "hidden: not shown, not selected, no change");
        d.Hide("signs", false);
        d.Lock("signs", true);
        Check.That(d.Shown().Contains(sign) && !d.Shown(pick: true).Contains(sign), "locked: seen, not clicked on");
        d.Selected = path;
        Check.That(Refused(() => d.Delete()) && Refused(() => d.Grab()) && Refused(() => d.Set(sign, place.Type<Name>(), new Name { Value = "x" })) && Refused(() => d.Duplicate()) && Refused(() => d.MoveToLayer("")), "nothing changes it");
        d.Selected = First(0, 0);
        Check.That(Refused(() => d.MoveToLayer("signs")) && !d.Dirty, "nor goes into it");
        d.StopStreaming();
        d = place.Open();
        Check.That(d.IsLocked("signs") && !place.Texts().Values.Any(t => t.Contains("Locked")), "kept for the next time, outside the scene");
        d.Lock("signs", false);
        Look(d, 0, 0);
        d.Selected = First(0, 0) + "/2"; d.Pick(First(0, 1));
        Do(d, () => Check.That(d.MoveToLayer("props") == 2, "two go, whole"));
        Check.That(d.LayerOf(d.Find(First(0, 0))) == "props" && d.Files()["layers/props.scene.json"].Count == 2 && d.Layers.SequenceEqual(["props", "signs"]), "to a layer that was not there");
        Do(d, () => Check.That(d.MoveToLayer("") == 2, "and out of it"));
        Check.That(!d.Dirty, "back in their cells: " + string.Join(" ", d.Unsaved));
        d.StopStreaming();
    }

    [Test]
    public static void EntitiesAreFoundInFilesThatAreNotLoaded()
    {
        using var place = new Place();
        var d = place.Open();
        Look(d, 0, 0);
        Do(d, () => d.Set(d.Find(First(0, 0)), place.Type<Name>(), new Name { Value = "treasure" }));
        string loaded = Loaded(d);
        List<SceneHit> Find(string words, string component) => d.Find(words, component).GetAwaiter().GetResult();
        Check.That(Find("TREAS", null).Single().Path == First(0, 0), "by name, as it is now and not as it is saved");
        Check.That(Find("box", null).Count == 300 && Find("box", "SceneLayer").Count == 0 && Find("", "SceneLayer").Single().Title == "sign", "by prefab and by component");
        Check.That(Find("", "MeshRef").Count == 300 && Find("", "GroundSnap").Count == 300, "what a nested prefab brings counts, on its root and below");
        var far = Find(First(8, 8), null).Single();
        Check.That(far.File == "cells/8_8.scene.json" && Loaded(d) == loaded, "by id, and nothing was loaded for it");
        d.Select([far]);
        Check.That(d.IsLoaded(8, 8) && d.Selected == First(8, 8), "taking it loads its cell");
        d.StopStreaming();
    }
}
