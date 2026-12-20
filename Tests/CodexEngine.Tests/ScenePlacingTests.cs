using CodexECS;
using CodexEngine.Editor;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Tests;

using N = System.Numerics;

/// <summary>Setting prefabs down in a scene, and the symmetry that does the same at their images.</summary>
static class ScenePlacingTests
{
    static WorldTransform At(float x, float z, float turn = 0) => new() { Position = new(x, 0, z), Rotation = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, turn), Scale = 1 };
    static bool Near(N.Vector3 a, N.Vector3 b) => N.Vector3.Distance(a, b) < 1e-3f;
    static void Do(SceneDocument d, Action act) { act(); d.Settle(); }
    static WorldTransform Where(SceneDocument d, int id) => d.World.Get<WorldTransform>(id);
    static int Placed(SceneDocument d) => d.World.ChildCount(d.Root);

    static readonly Symmetry[] kinds = [new(SymmetryKind.MirrorX), new(SymmetryKind.MirrorZ), new(SymmetryKind.Both), new(SymmetryKind.Turns, 3), new(SymmetryKind.Turns, 5)];

    [Test]
    public static void ImagesLookTheMirroredWay()
    {
        var at = At(3, 7) with { Rotation = N.Quaternion.Normalize(new(.2f, .5f, -.1f, .8f)) };
        foreach (var s in kinds)
            for (int k = 0; k < s.Count; k++)
            {
                var image = s.Image(k, in at);
                foreach (var way in new[] { -N.Vector3.UnitZ, N.Vector3.UnitY })
                {
                    var is_ = N.Vector3.Transform(way, at.Rotation);
                    var should = s.Image(k, new N.Vector2(is_.X, is_.Z));
                    Check.That(Near(N.Vector3.Transform(way, image.Rotation), new(should.X, is_.Y, should.Y)), $"{s} {k}: {way}");
                }
                var back = s.Back(k, in image);
                Check.That(Near(back.Position, at.Position) && MathF.Abs(N.Quaternion.Dot(back.Rotation, at.Rotation)) > 1 - 1e-5f, $"{s} {k}: and back");
            }
    }

    [Test]
    public static void ImagesArePlacedMovedTurnedCopiedAndDeleted()
    {
        using var place = new SceneCellsTests.Place(scene: false);
        foreach (var s in kinds)
        {
            var d = new SceneDocument(place.Project, "yard") { Symmetry = s };
            List<int> made = null;
            Do(d, () => made = d.PlaceNew("box", At(3, 7, .6f), d.Root, snap: true));
            Check.That(made.Count == s.Count && d.Selection.Count == 1 && made.TrueForAll(id => d.World.Have<GroundSnap>(id)), $"{s}: one at each image, standing on the ground");
            void Right(string what)
            {
                var first = Where(d, made[0]);
                for (int k = 0; k < s.Count; k++)
                {
                    var should = s.Image(k, in first); var now = Where(d, made[k]);
                    Check.That(Near(now.Position, should.Position) && MathF.Abs(N.Quaternion.Dot(now.Rotation, should.Rotation)) > 1 - 1e-5f && MathF.Abs(now.Scale - should.Scale) < 1e-4f, $"{s}: {what}, image {k} at {now.Position}, not {should.Position}");
                }
            }
            Right("placed");
            Do(d, () => d.Carry(d.Grab(), new(3, 0, 7), new(5, 1, 6), N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, .4f), 2));
            Right("moved, turned and sized");
            // By an image: the first one follows.
            d.Selected = d.NodeOf(made[^1]).Path;
            var last = Where(d, made[^1]).Position;
            Do(d, () => d.Carry(d.Grab(), last, last + new N.Vector3(1, 0, 2), N.Quaternion.Identity, 1));
            Right("moved by the last");
            Do(d, () => d.Set(made[0], place.Type<LocalTransform>(), d.World.Get<LocalTransform>(made[0]) with { Position = new(9, 0, 4) }));
            Right("set in the inspector");
            int before = Placed(d);
            Do(d, () => Check.That(d.Duplicate(), "copied"));
            Check.That(Placed(d) == before + s.Count, $"{s}: the copies are as many");
            var copies = new List<int>();
            foreach (int id in d.World.ChildrenOf(d.Root)) if (!made.Contains(id)) copies.Add(id);
            var from = Where(d, d.Find(d.Selected)).Position;
            Do(d, () => d.Carry(d.Grab(), from, from + new N.Vector3(1, 0, 0), N.Quaternion.Identity, 1));
            Right("the copies moved, not the first ones");
            Check.That(copies.TrueForAll(c => !made.Exists(m => Near(Where(d, m).Position, Where(d, c).Position))), $"{s}: all the copies moved");
            Do(d, () => Check.That(d.Delete(), "deleted"));
            Check.That(Placed(d) == before, $"{s}: and went together");
            d.Undo();
            Check.That(Placed(d) == before + s.Count, "one step");
        }
    }

    [Test]
    public static void OneMovedByItselfNoLongerFollows()
    {
        using var place = new SceneCellsTests.Place(scene: false);
        var d = new SceneDocument(place.Project, "yard") { Symmetry = new(SymmetryKind.MirrorX) };
        List<int> made = null;
        Do(d, () => made = d.PlaceNew("box", At(3, 7), d.Root));
        d.Symmetry = new(SymmetryKind.Off);
        Do(d, () => d.Carry(d.Grab(), new(3, 0, 7), new(4, 0, 7), N.Quaternion.Identity, 1));
        Check.That(Where(d, made[1]).Position.X == -3, "with symmetry off the image stays");
        d.Symmetry = new(SymmetryKind.MirrorX);
        Do(d, () => d.Carry(d.Grab(), new(4, 0, 7), new(5, 0, 7), N.Quaternion.Identity, 1));
        Check.That(Where(d, made[1]).Position.X == -3, "and where it is no image it is left alone");
        Do(d, () => d.Delete());
        Check.That(Placed(d) == 1, "also when the other is deleted");
        // On the mirror itself there is one.
        Do(d, () => Check.That(d.PlaceNew("box", At(0, 2), d.Root).Count == 1, "on the mirror one is enough"));
        Do(d, () => d.PlaceNew("box", At(5, 2), d.Root, "props"));
        Check.That(d.Files()["layers/props.scene.json"].Count == 2, "both into the layer");
        d.Lock("props", true);
        bool refused = false;
        try { d.PlaceNew("box", At(5, 2), d.Root, "props"); } catch (InvalidOperationException) { refused = true; }
        Check.That(refused, "not into a locked one");
    }

    [Test]
    public static void ImagesInCellsFarAwayFollow()
    {
        using var place = new SceneCellsTests.Place();
        var d = new SceneDocument(place.Project, "land", all: false) { Reach = 12, Symmetry = new(SymmetryKind.MirrorX) };
        SceneCellsTests.Look(d, 9, 9);
        List<int> made = null;
        Do(d, () => made = d.PlaceNew("box", At(97, 97), d.Root));
        string first = d.NodeOf(made[0]).Path, image = d.NodeOf(made[1]).Path;
        Check.That(d.Save(false).Done && File.Exists(Path.Combine(place.Scene, "cells/-10_9.scene.json")), "each in its own cell");
        d.Select([]);
        SceneCellsTests.Look(d, 0, 0);
        SceneCellsTests.Look(d, 9, 9);
        Check.That(d.Find(first) != 0 && d.Find(image) == 0, "the image is not loaded");
        d.Selected = first;
        Do(d, () => d.Carry(d.Grab(), new(97, 0, 97), new(96, 0, 95), N.Quaternion.Identity, 1));
        Check.That(d.Find(image) != 0 && Near(Where(d, d.Find(image)).Position, new(-96, 0, 95)), "until it has to follow");
        d.StopStreaming();
    }

    /// <summary>Two scenes open at once, the second with its root set off from the origin: what goes over stands where it stood.</summary>
    [Test]
    public static void EntitiesMoveToAnotherScene()
    {
        using var place = new SceneCellsTests.Place();
        var from = place.Open(reach: 500);
        SceneCellsTests.Look(from, 4, 4);
        PrefabFile.SaveText(Path.Combine(place.Project.Scenes, "isle", "scene.json"), """
            {"Version": 1, "NextId": 9, "Nodes": [{"Id": 1, "Components": {"Name": {"Value": "isle"}, "LocalTransform": {"Position": [100, 0, 0]}}}, {"Id": 2, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {}}}]}
            """);
        var to = new SceneDocument(place.Project, "isle", all: false);
        var were = (All(from), All(to));
        from.Selected = "2";
        from.Pick("8");
        var stood = from.Tops().ConvertAll(id => from.World.Get<WorldTransform>(id).Position);
        Check.That(from.MoveTo(to) == 2, "two moved");
        Check.That(to.Selection.Count == 2 && to.Picked().TrueForAll(id => to.NodeOf(id).Prefab == "box" && to.World.ChildCount(id) == 1 && int.Parse(to.NodeOf(id).Path) >= 9), "they are selected there, whole, with ids of that scene");
        var stand = to.Picked().ConvertAll(id => to.World.Get<WorldTransform>(id).Position);
        Check.That(stood.Zip(stand).All(p => N.Vector3.Distance(p.First, p.Second) < 1e-3f), $"{string.Join(" ", stood)} became {string.Join(" ", stand)}");
        Check.That(from.Find("2") == 0 && from.Find("8") == 0 && from.Dirty && to.Dirty && All(from) == were.Item1 - 4 && All(to) == were.Item2 + 4, "and gone here");
        from.Undo();
        Check.That(from.Find("2") != 0 && from.Find("8") != 0 && All(from) == were.Item1 && All(to) == were.Item2 + 4, "each scene has its own step");
        to.Undo();
        Check.That(!from.Dirty && !to.Dirty && All(to) == were.Item2, "to undo");
        from.Select([]);
        bool refused = false;
        try { from.MoveTo(to); } catch (InvalidOperationException) { refused = true; }
        Check.That(refused && !to.Dirty, "the root stays");
        from.StopStreaming();

        static int All(SceneDocument d) => d.All().Count();
    }
}
