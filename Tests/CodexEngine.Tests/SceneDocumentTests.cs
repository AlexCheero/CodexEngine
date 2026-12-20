using CodexECS;
using CodexEngine.Editor;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Tests;

using N = System.Numerics;

/// <summary>Scenes as the editor has them open: changes, undo by file, saving (<see cref="SceneDocument"/>).</summary>
static class SceneDocumentTests
{
    /// <summary>A project with two prefabs and no scene, deleted afterwards.</summary>
    sealed class Place : IDisposable
    {
        public readonly string Folder = Path.Combine(Path.GetTempPath(), "codex-scene-document-test-" + Guid.NewGuid().ToString("N"));
        public readonly EditorProject Project;
        public string Scene => Path.Combine(Project.Scenes, "yard");

        public Place()
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, EditorProject.FileName), "{}");
            Project = new EditorProject(Folder);
            PrefabFile.Parse("""
                {"Version": 1, "Nodes": [
                  {"Id": 1, "Components": {"Name": {"Value": "box"}, "LocalTransform": {}, "MeshRef": {"Mesh": "box.brm"}}},
                  {"Id": 2, "Parent": "1", "Components": {"Name": {"Value": "lid"}, "LocalTransform": {"Position": [0, 1, 0]}}}]}
                """).Save(Project.Prefabs.PathOf("box"));
            PrefabFile.Parse("""
                {"Version": 1, "Nodes": [
                  {"Id": 1, "Components": {"Name": {"Value": "stack"}, "LocalTransform": {}}},
                  {"Id": 2, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {"Position": [0, 2, 0]}}}]}
                """).Save(Project.Prefabs.PathOf("stack"));
        }

        public ComponentType Type<T>() => Project.Components.Find(typeof(T).Name);

        /// <summary>Two boxes in cell 0,0, one in 1,0 and one in a layer, saved.</summary>
        public SceneDocument Yard()
        {
            var d = new SceneDocument(Project, "yard");
            Do(d, () => d.Set(d.Root, Type<SceneGrid>(), new SceneGrid { CellSize = 10 }));
            foreach (float x in new[] { 1f, 5, 12, 50 }) Do(d, () => { d.AddChild(d.Root, "box"); Move(d, x); });
            Do(d, () => d.Set(d.Find("5"), Type<SceneLayer>(), new SceneLayer { Name = "extra" }));
            Check.That(d.Save(false).Done, "saved");
            return d;
        }

        public void Dispose() => Directory.Delete(Folder, true);
    }

    static void Do(EntityDocument d, Action act) { act(); d.Settle(); }

    static void Move(EntityDocument d, float x) =>
        d.Carry(d.Grab(), d.World.Get<WorldTransform>(d.Find(d.Selected)).Position, new N.Vector3(x, 0, 1), N.Quaternion.Identity, 1);

    /// <summary>Every entity with its components and its place in the tree, and the file it is in.</summary>
    static string Picture(SceneDocument d)
    {
        var lines = new List<string>();
        foreach (var (file, tops) in d.Files())
            foreach (int top in tops)
            {
                void Line(int id)
                {
                    int parent = d.World.ParentOf(id);
                    var at = d.World.Get<WorldTransform>(id);
                    lines.Add($"{file} {d.NodeOf(id).Path} under {d.NodeOf(parent).Path} at {at.Position} {at.Rotation} {at.Scale} <{d.NodeOf(id).Prefab}> {d.Title(id)}");
                }
                Line(top);
                foreach (int id in d.World.DescendantsOf(top)) Line(id);
            }
        lines.Sort(StringComparer.Ordinal);
        return string.Join("\n", lines);
    }

    static string Only(IEnumerable<string> parts) => string.Join(", ", parts.Order(StringComparer.Ordinal));

    [Test]
    public static void ASceneIsMadeEditedSavedAndOpenedAgain()
    {
        using var place = new Place();
        var d = new SceneDocument(place.Project, "yard");
        Check.That(d.Dirty && d.Title(d.Root) == "yard" && !Directory.Exists(place.Scene), "a new one is only its root, and no file yet");
        var pictures = new List<string> { Picture(d) };
        void Step(string what, Action act)
        {
            Do(d, act);
            pictures.Add(Picture(d));
            Check.That(pictures[^1] != pictures[^2], what + " changes something");
        }
        Step("adding", () => d.AddChild(d.Root, "box"));
        Step("moving", () => Move(d, 3));
        Step("turning", () => d.Carry(d.Grab(), new(3, 0, 1), new(3, 0, 1), N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, 1), 1));
        Step("sizing", () => d.Carry(d.Grab(), new(3, 0, 1), new(3, 0, 1), N.Quaternion.Identity, 2));
        Step("adding another", () => d.AddChild(d.Root, "stack"));
        Step("moving it", () => Move(d, 8));
        Step("an entity in the first", () => d.AddChild(d.Find("2")));
        Step("copying both", () => { d.Selected = "2"; d.Pick("3"); Check.That(d.Duplicate(), "copied"); });
        Check.That(d.Selection.SequenceEqual(["5", "7"]) && d.World.ParentOf(d.Find("6")) == d.Find("5"), $"new ids, all of it: {string.Join(" ", d.Selection)}");
        Step("hanging one under another", () => { d.Selected = "7"; Check.That(d.Reparent(d.Find("2/2")), "under what is inside a nested prefab"); });
        Step("deleting", () => { d.Selected = "3"; Check.That(d.Delete(), "deleted"); });
        Step("a component inside a nested prefab", () => d.Set(d.Find("5/2"), place.Type<Name>(), new Name { Value = "cover" }));
        d.Selected = "5/2";
        Check.That(!d.Delete() && !d.Duplicate(), "what came with a prefab stays");

        for (int i = pictures.Count - 2; i >= 0; i--) { d.Undo(); Check.That(Picture(d) == pictures[i], $"undone to {i}:\n{Picture(d)}\nnot\n{pictures[i]}"); }
        Check.That(!d.CanUndo, "that was all");
        for (int i = 1; i < pictures.Count; i++) { d.Redo(); Check.That(Picture(d) == pictures[i], $"done again to {i}"); }
        Check.That(d.Save(false).Done && !d.Dirty && File.Exists(Path.Combine(place.Scene, "scene.json")), "saved");
        Check.That(Picture(new SceneDocument(place.Project, "yard")) == pictures[^1], "and the same when opened again");
        d.Undo();
        Check.That(d.Dirty && d.Save(false).Done && Picture(new SceneDocument(place.Project, "yard")) == pictures[^2], "a step back after saving is a change to save");
    }

    [Test]
    public static void AStepTouchesOnlyTheFilesItChanged()
    {
        using var place = new Place();
        var d = place.Yard();
        Check.That(Only(d.Files().Keys) == "cells/0_0.scene.json, cells/1_0.scene.json, layers/extra.scene.json, scene.json" && !d.Dirty, Only(d.Files().Keys));
        int first = d.Find("2"), second = d.Find("3"), other = d.Find("4"), layered = d.Find("5"), root = d.Root;
        // Over the border and back: both files, and no other.
        d.Selected = "2";
        Do(d, () => Move(d, 15));
        Check.That(Only(d.Unsaved) == "cells/0_0.scene.json, cells/1_0.scene.json", Only(d.Unsaved));
        Check.That(d.Files()["cells/1_0.scene.json"].Count == 2, "it is in the other one at once");
        d.Undo();
        Check.That(!d.Dirty && d.Root == root && d.Find("3") == second && d.Find("4") == other && d.Find("5") == layered && d.Find("2") != 0, "what did not change was not made again");
        // Out of the only cell it was alone in: that file goes, and comes back.
        d.Selected = "4";
        Do(d, () => Move(d, 2));
        Check.That(d.Save(false).Done && !File.Exists(Path.Combine(place.Scene, "cells/1_0.scene.json")), "an emptied cell has no file");
        d.Undo();
        Check.That(Only(d.Unsaved) == "cells/0_0.scene.json, cells/1_0.scene.json" && d.Save(false).Done && File.Exists(Path.Combine(place.Scene, "cells/1_0.scene.json")), "undone and saved it is back");
        // All of it, when the grid goes.
        Do(d, () => d.Set(d.Root, place.Type<SceneGrid>(), new SceneGrid()));
        Check.That(Only(d.Files().Keys) == "layers/extra.scene.json, scene.json" && d.Files()["scene.json"].Count == 3, Only(d.Files().Keys));
        d.Undo();
        Check.That(!d.Dirty && d.Files().Count == 4 && d.Root == root, $"and back: {Only(d.Unsaved)}");
        // A layer's name that cannot be a file's.
        Do(d, () => d.Set(d.Find("5"), place.Type<SceneLayer>(), new SceneLayer { Name = "a/b." }));
        Check.That(d.Files().ContainsKey("layers/a_b.scene.json"), Only(d.Files().Keys));
    }

    [Test]
    public static void AFileChangedOutsideIsNotOverwritten()
    {
        using var place = new Place();
        var d = place.Yard();
        string path = Path.Combine(place.Scene, "cells/0_0.scene.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Prefab\": \"box\"", "\"Prefab\": \"stack\""));
        d.Selected = "4";
        Do(d, () => Move(d, 13));
        Check.That(d.Save(false).Done, "another file is written");
        d.Selected = "2";
        Do(d, () => Move(d, 3));
        var (done, say) = d.Save(false);
        Check.That(!done && say.Contains("cells/0_0.scene.json") && !say.Contains("1_0") && d.Dirty, say);
        d.Reload();
        Check.That(!d.Dirty && d.NodeOf(d.Find("2")).Prefab == "stack", "read again");
        d.Undo();
        Check.That(d.Dirty && d.NodeOf(d.Find("2")).Prefab == "box" && d.World.Get<WorldTransform>(d.Find("2")).Position.X == 3, "and what was here is had back");
        File.AppendAllText(path, "\n");
        Check.That(!d.Save(false).Done && d.Save(true).Done && !d.Dirty, "asked twice it is");
    }

    [Test]
    public static void WhatIsNotSavedIsTakenUpNextTime()
    {
        using var place = new Place();
        var d = place.Yard();
        string left = Path.Combine(place.Project.UnsavedScenes, "yard");
        Check.That(!d.KeepPending(left) && !Directory.Exists(left), "nothing to keep");
        d.Selected = "4";
        Do(d, () => Move(d, 2));
        Do(d, () => d.AddChild(d.Root, "stack"));
        var picture = Picture(d);
        Check.That(d.KeepPending(left) && SceneSource.Keys(place.Project.UnsavedScenes).SequenceEqual(["yard"]), "kept");
        var again = new SceneDocument(place.Project, "yard", left);
        Check.That(again.Dirty && Picture(again) == picture, "taken up");
        again.Settle();
        again.Undo();
        Check.That(!again.Dirty && Picture(again) == Picture(new SceneDocument(place.Project, "yard")), "undo goes back to the files");
        again.Redo();
        Check.That(again.Save(false).Done && Picture(new SceneDocument(place.Project, "yard")) == picture, "saved");
        Check.That(!again.KeepPending(left) && SceneSource.Keys(place.Project.UnsavedScenes).Length == 0, "and no longer kept");
    }

    [Test]
    public static void PrefabsChangeUnderAScene()
    {
        using var place = new Place();
        var d = place.Yard();
        Do(d, () => d.Set(d.Find("2/2"), place.Type<Name>(), new Name { Value = "mine" }));
        int bare = d.Root;

        // Saved anew: the scene shows it, keeps what it changed, and has nothing to save for it.
        var box = new PrefabDocument(place.Project, "box");
        Do(box, () => box.Set(box.Root, place.Type<MeshRef>(), new MeshRef { Mesh = "crate.brm" }));
        box.Save(false);
        d.Refresh();
        Check.That(d.Root == bare && d.World.Get<MeshRef>(d.Find("4")).Mesh == Symbol.Of("crate.brm") && d.Title(d.Find("2/2")) == "mine" && Only(d.Unsaved) == "cells/0_0.scene.json", Only(d.Unsaved));

        // A new key: in the files, in what is open, and in the steps back.
        var files = PrefabFiles.SceneFiles(place.Project.Scenes);
        Check.That(files.Count == 4 && PrefabFiles.UsersOf(files, "box").Count == 3, "the scene's files use it");
        Check.That(PrefabFiles.ChangersOf(place.Project.Prefabs, "box", new HashSet<string> { "2" }, files).Scenes.Count == 0, "none on disk changes what is inside");
        Check.That(PrefabFiles.Rename(place.Project.Prefabs, "box", "case", files) == 4, "three of the scene, one prefab");
        d.Renamed("box", "case");
        Check.That(!d.Uses("box") && d.Uses("case") && Only(d.Unsaved) == "cells/0_0.scene.json", Only(d.Unsaved));
        d.Undo();
        Check.That(!d.Dirty && d.Title(d.Find("2/2")) == "lid" && d.NodeOf(d.Find("2")).Prefab == "case", "undone under the new key");
        d.Redo();
        Check.That(d.Save(false).Done, "not taken for a change from outside");
        Check.That(PrefabFiles.ChangersOf(place.Project.Prefabs, "case", new HashSet<string> { "2" }, files).Scenes.SequenceEqual(["yard/cells/0_0.scene.json"]), "now one does");
    }

    [Test]
    public static void ATreeBecomesAPrefab()
    {
        using var place = new Place();
        var d = place.Yard();
        Do(d, () => d.AddChild(d.Find("5"), "stack"));
        var at = d.World.Get<WorldTransform>(d.Find("6/2/2")).Position;
        Do(d, () => Check.That(d.MakePrefab(d.Find("5"), "made"), "made"));
        Check.That(d.NodeOf(d.Find("5")).Prefab == "made" && d.Find("6") == 0 && d.Selected == "5", "nested in its place, with its id");
        Check.That(d.Files()["layers/extra.scene.json"].Count == 1 && !File.ReadAllText(place.Project.Prefabs.PathOf("made")).Contains("SceneLayer"), "the layer is the scene's matter, not the prefab's");
        bool there = false;
        foreach (int id in d.World.DescendantsOf(d.Find("5"))) there |= d.World.Get<WorldTransform>(id).Position == at;
        Check.That(there, "everything stands where it did");
        d.Undo();
        Check.That(d.Find("6/2/2") != 0 && d.NodeOf(d.Find("5")).Prefab == "box", "undone");
    }
}
