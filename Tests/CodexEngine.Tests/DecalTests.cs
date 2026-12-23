using System.Numerics;
using CodexECS;
using CodexEngine.Decals;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Tests;

/// <summary>Decals without a device: the pool, their places, their order and their files.</summary>
static class DecalTests
{
    static DecalMark Mark(string look, short priority = 0, float start = 0, float duration = 0) =>
        DecalMark.At(look, Vector3.Zero, Vector3.UnitY, 1, 0, start) with { Priority = priority, Duration = duration };

    static bool Holds(DecalPool pool, string look)
    {
        foreach (var m in pool.Marks) if (m.Look == look) return true;
        return false;
    }

    [Test]
    public static void AFullPoolLosesTheLeastImportantThenTheOldest()
    {
        var pool = new DecalPool(3);
        pool.Add(Mark("poster", 5)); pool.Add(Mark("first")); pool.Add(Mark("second"));
        Check.That(pool.Add(Mark("third")) && pool.Count == 3, "a new one finds a place");
        Check.That(!Holds(pool, "first") && Holds(pool, "second") && Holds(pool, "poster"), "the oldest of the unimportant went");
        pool.Add(Mark("a", 5)); pool.Add(Mark("b", 5));
        Check.That(!pool.Add(Mark("fourth")), "refused when all there matter more");
    }

    [Test]
    public static void MarksGoOutAndGo()
    {
        var pool = new DecalPool(8);
        pool.Add(Mark("short", start: 10, duration: 4) with { Fade = 2 });
        pool.Add(Mark("lasting"));
        Check.Near(DecalPool.Strength(11, 10, 4, 2), 1, 1e-6f, "whole at first");
        Check.Near(DecalPool.Strength(13, 10, 4, 2), .5f, 1e-6f, "half way out");
        pool.Sweep(13.9f);
        Check.That(pool.Count == 2, "not over yet");
        pool.Sweep(14);
        Check.That(pool.Count == 1 && Holds(pool, "lasting"), "over; one without an end stays");
    }

    [Test]
    public static void AStuckMarkMovesWithItsParentAndGoesWithIt()
    {
        var world = new EcsWorld();
        int door = world.Create();
        world.Add(door, new WorldTransform { Position = new(10, 0, 0), Rotation = Quaternion.Identity, Scale = 2 });
        var pool = new DecalPool(4);
        pool.Stick(DecalMark.At("hole", new(11, 1, 0), Vector3.UnitZ, 1, 0, 0), world, door);
        world.Get<WorldTransform>(door).Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Check.That(DecalPool.Place(in pool.Marks[0], world, out var at, out var turned, out float scale), "its parent is there");
        Check.Near(Vector3.Distance(at, new(10, 1, -1)), 0, 1e-4f, "where the door's turn took it");
        Check.Near(Vector3.Distance(Vector3.Transform(Vector3.UnitZ, turned), Vector3.UnitX), 0, 1e-4f, "its way out turned as well");
        Check.Near(pool.Marks[0].HalfSize.X * scale, .5f, 1e-5f, "its size in the world is as given");
        world.Delete(door);
        pool.Sweep(0, world);
        Check.That(pool.Count == 0, "gone with the door");
    }

    [Test]
    public static void ADecalLiesOnItsSurface()
    {
        foreach (var normal in new[] { Vector3.UnitY, -Vector3.UnitY, Vector3.UnitX, Vector3.Normalize(new(1, 2, 3)) })
        {
            var turned = DecalPlace.On(normal, .7f);
            Check.Near(Vector3.Distance(Vector3.Transform(Vector3.UnitZ, turned), normal), 0, 1e-4f, "+Z runs out of the surface");
        }
        Check.Near(Vector3.Transform(Vector3.UnitY, DecalPlace.On(Vector3.UnitX)).Y, 1, 1e-4f, "upright on a wall");
        Check.Near(Vector3.Distance(Vector3.Transform(Vector3.UnitY, DecalPlace.On(Vector3.UnitY, new Vector3(3, 0, 0))), Vector3.UnitX), 0, 1e-4f, "its top along the way given");
    }

    [Test]
    public static void TheyAreDrawnByPriorityLayerAndAge()
    {
        var queue = new DecalQueue();
        queue.Add(0, 1, 7, 5).X.X = 1;
        queue.Add(-3, 0, 8, 9).X.X = 2;
        queue.Add(0, 0, 9, 6).X.X = 3;
        queue.Add(0, 0, 7, 2).X.X = 4;
        var kinds = queue.Sort(100, table: true).ToArray();
        string Order(int n) => string.Join(" ", queue.Ordered.Take(n).Select(i => i.X.X));
        Check.That(Order(4) == "2 4 3 1", "lowest priority first, then layer, then the older: " + Order(4));
        Check.That(kinds.SequenceEqual([0, 0, 0, 1]), "one run a layer with a texture table");
        kinds = queue.Sort(2, table: false).ToArray();
        Check.That(Order(2) == "3 1", "a budget drops the least important");
        Check.That(DecalQueue.TexturesOf(kinds[0]) == 9 && DecalQueue.LayerOf(kinds[1]) == 1, "without one the textures part them");
    }

    [Test]
    public static void ThePoolAndTheOrderAllocateNothingOnceWarm()
    {
        var pool = new DecalPool(64);
        var queue = new DecalQueue();
        var mark = Mark("hole", duration: 1);
        void Frame(int n)
        {
            for (int i = 0; i < 10; i++) pool.Add(in mark);
            pool.Sweep(n * .01f);
            queue.Clear();
            for (int i = 0; i < pool.Count; i++) queue.Add(0, 0, 0, pool.Age(i));
            queue.Sort(32, true);
        }
        for (int n = 0; n < 10; n++) Frame(n);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int n = 0; n < 200; n++) Frame(n);
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "no allocation");
    }

    [Test]
    public static void ALookFileSaysWhatIsWrong()
    {
        var looks = DecalLibrary.Parse("""{ "Hole/Stone": { "Albedo": "stone.png", "Detail": "stone_d.png", "Depth": 0.02, "Columns": 2, "Rows": 2, "Variants": 3 } }""");
        var cell = looks["Hole/Stone"].Cell(5);
        Check.That(cell.X == 0 && cell.Y == .5f && cell.Z == .5f, "the variant is counted round the pictures there are");
        foreach (var bad in new[] { """{ "a": { "Albedo": "a.png", "Colour": 1 } }""", """{ "a": { } }""", """{ "a": { "Albedo": "a.png", "Depth": 0.1 } }""", """{ "a": { "Albedo": "a.png", "AngleFade": [80, 60] } }""" })
        {
            bool threw = false;
            try { DecalLibrary.Parse(bad); } catch (InvalidDataException) { threw = true; }
            Check.That(threw, "refused: " + bad);
        }
    }

    [Test]
    public static void TheBoxIsClosedAndTurnedOutward()
    {
        var box = DecalRenderer.Box();
        for (int i = 0; i < box.Length; i += 3)
        {
            Vector3 a = At(box[i]), b = At(box[i + 1]), c = At(box[i + 2]);
            Check.That(Vector3.Dot(Vector3.Cross(b - a, c - a), a + b + c) < 0, "clockwise seen from outside");
        }
        static Vector3 At(int i) => new((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1);
    }
}
