using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Tests;

using N = System.Numerics;

/// <summary>Scene folders read, changed and written (<see cref="SceneSource"/>).</summary>
static class SceneTests
{
    /// <summary>A folder with two prefabs and one scene, deleted afterwards.</summary>
    sealed class Place : IDisposable
    {
        public readonly string Folder = Path.Combine(Path.GetTempPath(), "codex-scene-test-" + Guid.NewGuid().ToString("N"));
        public string Scene => Path.Combine(Folder, "Scenes", "yard");

        public Place()
        {
            Write("Prefabs/box.prefab.json", """
                {"Version": 1, "Nodes": [
                  {"Id": 1, "Components": {"Name": {"Value": "box"}, "LocalTransform": {}, "MeshRef": {"Mesh": "box.brm"}}},
                  {"Id": 2, "Parent": "1", "Components": {"Name": {"Value": "lid"}, "LocalTransform": {"Position": [0, 1, 0]}, "Crate": {"Count": 7}}}]}
                """);
            Write("Prefabs/stack.prefab.json", """
                {"Version": 1, "Nodes": [
                  {"Id": 1, "Components": {"Name": {"Value": "stack"}, "LocalTransform": {}}},
                  {"Id": 2, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {"Position": [0, 2, 0]}}}]}
                """);
            // Three nested prefabs over two cells, one with a change inside; a lone entity in a layer.
            Write("Scenes/yard/scene.json", """
                {"Version": 1, "NextId": 10, "Made": {"By": "a test"}, "Nodes": [
                  {"Id": 1, "Components": {"LocalTransform": {}, "Name": {"Value": "yard"}, "SceneGrid": {"CellSize": 10}}}]}
                """);
            Write("Scenes/yard/cells/0_0.scene.json", """
                {"Version": 1, "Nodes": [
                  {"Id": 2, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {"Position": [1, 0, 1]}}},
                  {"Id": 3, "Parent": "1", "Prefab": "stack", "Components": {"LocalTransform": {"Position": [9, 0, 5]}}, "Inside": {"2/2": {"Components": {"Crate": {"Count": 9}}}}},
                  {"Id": 5, "Parent": "3", "Components": {"LocalTransform": {"Position": [4, 0, 0]}, "Lost": {"Kept": true}}}]}
                """);
            Write("Scenes/yard/cells/-1_0.scene.json", """
                {"Version": 1, "Nodes": [
                  {"Id": 4, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {"Position": [-1, 0, 5]}}}]}
                """);
            Write("Scenes/yard/layers/dressing.scene.json", """
                {"Version": 1, "Nodes": [
                  {"Id": 6, "Parent": "1", "Components": {"LocalTransform": {"Position": [50, 0, 0]}, "SceneLayer": {"Name": "dressing"}}}]}
                """);
        }

        public void Write(string file, string text)
        {
            string path = Path.Combine(Folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
        }

        public SceneSource Open(bool all = true)
        {
            var scene = SceneSource.Open(Scene, new PrefabLibrary(Path.Combine(Folder, "Prefabs"), new ComponentCatalog(typeof(SceneTests).Assembly)));
            if (all) scene.LoadAll();
            return scene;
        }

        /// <summary>Every file of the scene and its text.</summary>
        public SortedDictionary<string, string> Files() => new(Directory.GetFiles(Scene, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(Scene, f).Replace('\\', '/'), File.ReadAllText), StringComparer.Ordinal);

        public void Dispose() => Directory.Delete(Folder, true);
    }

    static void Move(SceneSource scene, int id, float x, float y, float z)
    {
        var at = scene.World.Get<LocalTransform>(id);
        at.Position = new(x, y, z);
        Transforms.Set(scene.World, id, in at);
    }

    static string Changed(IReadOnlyList<string> files) => string.Join(", ", files);

    /// <summary>Every entity's stable id, with where it is.</summary>
    static SortedDictionary<int, N.Vector3> Ids(SceneSource scene)
    {
        var found = new SortedDictionary<int, N.Vector3> { [scene.StableIdOf(scene.Root)] = default };
        foreach (int id in scene.World.DescendantsOf(scene.Root)) found.Add(scene.StableIdOf(id), scene.World.Get<WorldTransform>(id).Position);
        return found;
    }

    static string Refused<T>(Action act) where T : Exception
    {
        try { act(); } catch (T e) { return e.Message; }
        throw new InvalidOperationException($"no {typeof(T).Name}");
    }

    [Test]
    public static void ASceneLoadsWithTheSameIdsEachTime()
    {
        using var place = new Place();
        var scene = place.Open(all: false);
        Check.That(scene.Name == "yard" && scene.CellSize == 10 && scene.Cells.SequenceEqual([(-1, 0), (0, 0)]) && scene.Layers.SequenceEqual(["dressing"]), "its cells and layers are listed");
        Check.That(scene.World.ChildCount(scene.Root) == 0 && !scene.IsLoaded(0, 0), "none is loaded");
        // (in another order)
        scene.LoadLayer("dressing"); scene.LoadCell(0, 0); scene.LoadCell(0, 0); scene.LoadCell(-1, 0);
        var one = Ids(scene); var two = Ids(place.Open());
        // the root, 2 + 4 + 1 + 2 of the nested ones and the one under, and the layer's
        Check.That(one.Count == 1 + 2 + 3 + 1 + 2 + 1 && one.SequenceEqual(two), $"{one.Count} ids: {string.Join(" ", one.Keys)} / {string.Join(" ", two.Keys)}");
        Check.That(one.Keys.Count(id => id < 0) == 4 && one.ContainsKey(6), "an entity inside a nested prefab has a negative one, the scene's own theirs");
        Check.That(one[5] == new N.Vector3(13, 0, 5), "places add up");
        int lid = scene.World.DescendantsOf(scene.Find(3)).GetEnumerator() is var e && e.MoveNext() ? e.Current : 0;
        Check.That(scene.NodeOf(lid).Inside && scene.NodeOf(scene.Find(2)).Prefab == "box", "what each is in the file");
    }

    [Test]
    public static void NothingChangedIsNothingWritten()
    {
        using var place = new Place();
        var before = place.Files();
        Check.That(place.Open().Save().Count == 0 && place.Files().SequenceEqual(before), "a file written by hand stays as it was");

        // Written by the scene itself (here for a change to every file), it comes out the same when read and written again.
        var scene = place.Open();
        foreach (int id in new[] { scene.Root, scene.Find(2), scene.Find(4), scene.Find(6) }) scene.World.GetOrAddComponent<GroundSnap>(id).Offset = 1;
        Check.That(scene.Save().Count == 4, "four files");
        before = place.Files();
        Check.That(before["scene.json"].Contains("\"By\": \"a test\"") && before["cells/0_0.scene.json"].Contains("\"Lost\""), "with what it does not know");
        scene = place.Open();
        Check.That(scene.World.Get<Crate>(InsideCrate(scene)).Count == 9, "and what is changed inside a nested prefab");
        foreach (int id in new[] { scene.Root, scene.Find(2), scene.Find(4), scene.Find(6) }) scene.World.Get<GroundSnap>(id).Offset = 2;
        scene.Save();
        foreach (int id in new[] { scene.Root, scene.Find(2), scene.Find(4), scene.Find(6) }) scene.World.Get<GroundSnap>(id).Offset = 1;
        scene.Save();
        Check.That(place.Files().SequenceEqual(before), "the same bytes");
    }

    static int InsideCrate(SceneSource scene)
    {
        foreach (int id in scene.World.DescendantsOf(scene.Find(3))) if (scene.World.Have<Crate>(id)) return id;
        return 0;
    }

    [Test]
    public static void WhatCrossesTheBorderChangesFile()
    {
        using var place = new Place();
        var before = place.Files();
        var scene = place.Open(all: false);
        scene.LoadCell(0, 0);
        int moved = scene.Find(3), crate = scene.StableIdOf(InsideCrate(scene));
        // Into a cell that has a file and is not loaded: what is there stays.
        Move(scene, moved, -5, 0, 5);
        Check.That(scene.FileOf(scene.Find(5)) == "cells/-1_0.scene.json", "what hangs under it goes along, wherever it stands itself");
        Check.That(Refused<InvalidOperationException>(() => scene.Unload(0, 0)).Contains("not saved"), "a changed cell is not taken out");
        string written = Changed(scene.Save());
        Check.That(written == "cells/-1_0.scene.json, cells/0_0.scene.json", written);
        var again = place.Open();
        Check.That(again.Find(3) != 0 && again.Find(4) != 0 && again.FileOf(again.Find(3)) == "cells/-1_0.scene.json", "both are there");
        Check.That(again.StableIdOf(InsideCrate(again)) == crate && again.World.Get<Crate>(InsideCrate(again)).Count == 9, "with its id, and those inside it");

        // The last one out of a cell takes the file along; a new cell gets one.
        Move(again, again.Find(2), 25, 0, -1);
        written = Changed(again.Save());
        Check.That(written == "cells/2_-1.scene.json, cells/0_0.scene.json" && again.Cells.SequenceEqual([(-1, 0), (2, -1)]) && !File.Exists(Path.Combine(place.Scene, "cells", "0_0.scene.json")), written);

        // Into a layer, and out of it. The layer's file stays, empty.
        again.World.Add(again.Find(2), new SceneLayer { Name = "dressing" });
        again.World.Remove<SceneLayer>(again.Find(6));
        written = Changed(again.Save());
        Check.That(written == "cells/5_0.scene.json, layers/dressing.scene.json, cells/2_-1.scene.json", written);
        Check.That(place.Open().FileOf(place.Open().Find(2)) == "layers/dressing.scene.json", "kept there");

        // Without a grid all of it is in one file; nothing is lost, loaded or not.
        var flat = place.Open(all: false);
        var ids = Ids(place.Open()).Keys.ToArray();
        flat.World.Get<SceneGrid>(flat.Root).CellSize = 0;
        flat.Save();
        Check.That(flat.Cells.Count == 0 && string.Join(" ", place.Files().Keys) == "layers/dressing.scene.json scene.json", string.Join(" ", place.Files().Keys));
        Check.That(Ids(place.Open()).Keys.SequenceEqual(ids), "the same entities");
    }

    [Test]
    public static void SomethingInTheWrongFileIsMovedOnce()
    {
        using var place = new Place();
        place.Write("Scenes/yard/scene.json", """
            {"Version": 1, "NextId": 10, "Nodes": [
              {"Id": 1, "Components": {"SceneGrid": {"CellSize": 10}}},
              {"Id": 7, "Parent": "1", "Components": {"LocalTransform": {"Position": [3, 0, 3]}}}]}
            """);
        var scene = place.Open(all: false);
        string written = Changed(scene.Save());
        Check.That(written == "scene.json, cells/0_0.scene.json", written);
        Check.That(place.Open().Find(7) != 0 && place.Files().Values.Count(t => t.Contains("\"Id\": 7")) == 1, "in one file");
    }

    [Test]
    public static void NewEntitiesTakeTheNextId()
    {
        using var place = new Place();
        var scene = place.Open(all: false);
        int made = scene.Add(new PrefabNode { Prefab = "stack", Components = { ["LocalTransform"] = ComponentJson.Write(new LocalTransform { Position = new(1, 0, 1), Rotation = N.Quaternion.Identity, Scale = 1 }).AsObject() } }, scene.Root);
        int under = scene.Add(new PrefabNode(), made);
        Check.That(scene.StableIdOf(made) == 10 && scene.StableIdOf(under) == 11 && scene.World.ParentOf(under) == made && scene.NextId == 12, "in turn");
        scene.Delete(under);
        Check.That(scene.Find(11) == 0 && Refused<InvalidOperationException>(() => scene.Delete(scene.Root)) != null, "deleted, but never the root");
        Check.That(Changed(scene.Save()) == "scene.json, cells/0_0.scene.json", "the counter is saved, and the cell");
        var again = place.Open();
        Check.That(again.Find(10) != 0 && again.Find(2) != 0 && again.NextId == 12, "an id is not given twice");
        again.Unload(0, 0);
        Check.That(again.Find(10) == 0 && again.Find(4) != 0 && !again.IsLoaded(0, 0) && again.Cells.Count == 2, "unloaded");
        Check.That(again.Save().Count == 0, "which is no change");
        again.LoadCell(0, 0);
        Check.That(again.Find(10) != 0, "and back");
    }

    [Test]
    public static void SceneryIsWhatTheGameDoesNotCopy()
    {
        using var place = new Place();
        var scene = place.Open();
        int box = scene.Find(2), lid = 0;
        foreach (int id in scene.World.ChildrenOf(box)) lid = id;
        bool Copied(Type type) => type == typeof(Crate);
        Check.That(scene.IsScenery(box, Copied) && !scene.IsScenery(lid, Copied) && !scene.IsScenery(scene.Find(6), Copied), "a mesh alone; not live state, nor a bare place");
        scene.World.Add(box, new Crate());
        Check.That(!scene.IsScenery(box, Copied) && !scene.IsScenery(box, null), "a mesh with live state is spawned");
    }

    [Test]
    public static void WrongFilesFailNamingTheEntity()
    {
        using var place = new Place();
        string Cell(string node)
        {
            place.Write("Scenes/yard/cells/0_0.scene.json", $$"""{"Version": 1, "Nodes": [{{node}}]}""");
            var scene = place.Open(all: false);
            scene.LoadCell(-1, 0);
            string said = Refused<Exception>(() => scene.LoadCell(0, 0));
            Check.That(!scene.IsLoaded(0, 0) && scene.World.ChildCount(scene.Root) == 1, "the scene stays as it was");
            return said;
        }
        void Says(string node, params string[] words)
        {
            string said = Cell(node);
            foreach (string word in words.Append("0_0.scene.json")) Check.That(said.Contains(word), $"'{word}' in: {said}");
        }
        Says("""{"Id": 8, "Parent": "1", "Prefab": "Props/gone"}""", "entity 8", "Props/gone");
        Says("""{"Id": 4, "Parent": "1"}""", "entity 4", "-1_0.scene.json");
        Says("""{"Id": 8, "Parent": "1"}, {"Id": 8, "Parent": "1"}""", "entity 8", "twice");
        Says("""{"Id": 10, "Parent": "1"}""", "entity 10", "NextId");
        Says("""{"Id": 8, "Parent": "7"}""", "entity 8", "\"7\"");
        Says("""{"Id": 8, "Parent": "1", "Components": {"Crate": {"Size": 1}}}""", "entity 8", "Crate", "Size");

        place.Write("Scenes/yard/cells/0_0.scene.json", """{"Version": 1, "Nodes": []}""");
        var bad = place.Open();
        bad.World.Get<SceneLayer>(bad.Find(6)).Name = "a/b";
        Check.That(Refused<InvalidDataException>(() => bad.Save()).Contains("entity 6"), "a layer that cannot be a file");
        place.Write("Scenes/yard/scene.json", """{"Version": 1, "Nodes": [{"Id": 1}]}""");
        Check.That(Refused<InvalidDataException>(() => place.Open()).Contains("NextId"), "no counter");
    }

    [Test]
    public static void APrefabFileIsWrittenAsItWas()
    {
        var file = PrefabFile.Parse("""{"Version": 1, "Nodes": [{"Id": 1}]}""");
        Check.That(file.NextId == null && file.Members.Count == 0 && file.ToText().IndexOf("Nodes") > 0 && !file.ToText().Contains("NextId"), file.ToText());
        file = PrefabFile.Parse("""{"Version": 1, "Nodes": [{"Id": 1}], "Generated": true, "NextId": 4}""");
        file.NextId++;
        string text = file.ToText();
        Check.That(file.NextId == 5 && text.Contains("\"Generated\": true") && PrefabFile.Parse(text).ToText() == text, text);
    }
}
