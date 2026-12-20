using CodexECS;
using CodexEngine.Editor;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Tests;

using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>World transforms kept current: moves, driven roots, reparenting, restores.</summary>
static class TransformTests
{
    const ESystemCategory Cat = ESystemCategory.LateFixedUpdate;

    static LocalTransform At(float x, float y, float z, float turn = 0, float scale = 1) =>
        new() { Position = new(x, y, z), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn), Scale = scale };

    static (EcsWorld World, EcsPipeline<ESystemCategory> Pipeline, TransformSystem System) Make()
    {
        var world = new EcsWorld();
        var pipeline = new EcsPipeline<ESystemCategory>(world, Cat) { Profile = true };
        TransformSystem system = null;
        pipeline.Register(Cat, w => system = new TransformSystem(w));
        return (world, pipeline, system);
    }

    static int Put(EcsWorld world, int parent, in LocalTransform local)
    {
        int id = world.Create();
        Transforms.Set(world, id, in local);
        if (parent != 0) world.SetParent(id, parent);
        return id;
    }

    static Vector3 Place(EcsWorld world, int id) => world.Get<WorldTransform>(id).Position;

    static void Same(in WorldTransform a, in WorldTransform b, string what)
    {
        Check.That((a.Position - b.Position).Length() < 1e-4f, $"{what}: at {a.Position}, not {b.Position}");
        Check.That(MathF.Abs(Quaternion.Dot(a.Rotation, b.Rotation)) > 1 - 1e-5f, $"{what}: turned {a.Rotation}, not {b.Rotation}");
        Check.Near(a.Scale, b.Scale, 1e-5f, what + ": scale");
    }

    [Test]
    public static void AMovedRootTakesItsTreeAlong()
    {
        var (world, pipeline, _) = Make();
        int root = Put(world, 0, At(0, 0, 0)), child = Put(world, root, At(1, 0, 0)), grandchild = Put(world, child, At(0, 2, 0));
        pipeline.Tick(Cat);
        Check.That(Place(world, grandchild) == new Vector3(1, 2, 0), $"as made: {Place(world, grandchild)}");
        Transforms.Set(world, root, At(10, 0, 0, MathF.PI / 2, 2));
        Check.That(Place(world, grandchild) == new Vector3(1, 2, 0), "nothing moves before the system ticks");
        pipeline.Tick(Cat);
        // (a quarter turn about Y takes +X to -Z)
        Check.That((Place(world, grandchild) - new Vector3(10, 4, -2)).Length() < 1e-4f, $"moved, turned and sized with the root: {Place(world, grandchild)}");
        Check.That(!world.HasAny<TransformMoved>(), "the tags are gone");
    }

    [Test]
    public static void ATagBelowATagIsCovered()
    {
        var (world, pipeline, system) = Make();
        // The child lies before its root in memory, so it is met first.
        int child = Put(world, 0, At(1, 0, 0)), root = Put(world, 0, At(0, 0, 0)), middle = Put(world, root, At(0, 1, 0)), other = Put(world, 0, At(7, 0, 0));
        world.SetParent(child, middle);
        pipeline.Tick(Cat);
        Check.That(system.Trees == 2, $"two trees, {system.Trees} updates");
        Transforms.Set(world, child, At(2, 0, 0));
        Transforms.Set(world, root, At(5, 0, 0));
        pipeline.Tick(Cat);
        Check.That(system.Trees == 3, $"the child goes with its root: {system.Trees - 2} updates");
        Check.That(Place(world, child) == new Vector3(7, 1, 0) && Place(world, other) == new Vector3(7, 0, 0), $"{Place(world, child)}");
        Transforms.Set(world, child, At(3, 0, 0));
        pipeline.Tick(Cat);
        Check.That(system.Trees == 4 && Place(world, child) == new Vector3(8, 1, 0) && Place(world, root) == new Vector3(5, 0, 0), "a child alone starts from its parent's place");
    }

    [Test]
    public static void ADrivenRootKeepsThePlaceItWasGiven()
    {
        var (world, pipeline, _) = Make();
        int root = world.Create();
        world.Add(root, new WorldTransform { Position = new(100, 0, 0), Rotation = Quaternion.Identity, Scale = 1 });
        int turret = Put(world, root, At(0, 3, 0)), barrel = Put(world, turret, At(0, 0, -2));
        pipeline.Tick(Cat);
        Check.That(Place(world, barrel) == new Vector3(100, 3, -2), "children start from it");
        world.Get<WorldTransform>(root).Position = new(50, 0, 0);
        Transforms.Touch(world, root);
        pipeline.Tick(Cat);
        Check.That(Place(world, root) == new Vector3(50, 0, 0) && Place(world, barrel) == new Vector3(50, 3, -2), $"{Place(world, root)}, {Place(world, barrel)}");
        int bare = world.Create(), below = Put(world, bare, At(1, 1, 1));
        Transforms.Touch(world, bare);
        pipeline.Tick(Cat);
        Check.That(world.IsIdValid(bare) && Place(world, bare) == default && Place(world, below) == Vector3.One, "one with no place at all stands at the origin");
    }

    [Test]
    public static void NothingMovedIsNotTicked()
    {
        var (world, pipeline, _) = Make();
        var registration = pipeline.Root(Cat);
        int root = Put(world, 0, At(0, 0, 0));
        Put(world, root, At(1, 0, 0));
        pipeline.Tick(Cat);
        long spent = registration.ProfiledTicks;
        Check.That(spent > 0, "it ticked with something moved");
        for (int i = 0; i < 100; i++) pipeline.Tick(Cat);
        Check.That(registration.ProfiledTicks == spent, "and not once after");
        Transforms.Touch(world, root);
        pipeline.Tick(Cat);
        Check.That(registration.ProfiledTicks > spent, "until something moves again");
    }

    [Test]
    public static void TouchAllWorksEverythingOutAgain()
    {
        var (world, pipeline, system) = Make();
        int root = Put(world, 0, At(1, 0, 0)), child = Put(world, root, At(0, 1, 0)), lone = Put(world, 0, At(4, 0, 0)), left = Put(world, root, At(9, 0, 0));
        world.Detach(left);
        int driven = world.Create(), lamp = Put(world, driven, At(0, 0, 1)), still = world.Create();
        world.Add(driven, new WorldTransform { Position = new(0, 0, 50), Rotation = Quaternion.Identity, Scale = 1 });
        world.Add(still, new WorldTransform { Position = new(3, 3, 3), Rotation = Quaternion.Identity, Scale = 1 });
        pipeline.Tick(Cat);
        // As after a rollback: the local transforms came back, the places did not.
        foreach (int id in new[] { root, child, lone, left, lamp }) world.Get<WorldTransform>(id) = default;
        long before = system.Trees;
        Transforms.TouchAll(world);
        pipeline.Tick(Cat);
        Check.That(Place(world, root) == new Vector3(1, 0, 0) && Place(world, child) == new Vector3(1, 1, 0) && Place(world, lamp) == new Vector3(0, 0, 51), "trees");
        Check.That(Place(world, lone) == new Vector3(4, 0, 0) && Place(world, left) == new Vector3(9, 0, 0), "and what stands alone");
        Check.That(Place(world, driven) == new Vector3(0, 0, 50) && Place(world, still) == new Vector3(3, 3, 3), "a place that was given stays");
        Check.That(system.Trees - before == 4, $"one update a tree: {system.Trees - before}");
    }

    [Test]
    public static void ANewParentKeepsThePlace()
    {
        var (world, pipeline, _) = Make();
        int a = Put(world, 0, At(3, 0, 1, .7f, 2)), b = Put(world, 0, At(-5, 2, 0, -1.9f, .5f)), child = Put(world, a, At(1, 1, 0, .3f, 3)), below = Put(world, child, At(0, 0, 1));
        pipeline.Tick(Cat);
        var (was, wasBelow) = (world.Get<WorldTransform>(child), world.Get<WorldTransform>(below));
        void Stays(int parent, string what)
        {
            Transforms.SetParentKeepingPlace(world, child, parent);
            Check.That(world.ParentOf(child) == parent, what);
            Same(in world.Get<WorldTransform>(child), in was, what);
            Transforms.TouchAll(world);
            pipeline.Tick(Cat);
            Same(in world.Get<WorldTransform>(child), in was, what + ", worked out again");
            Same(in world.Get<WorldTransform>(below), in wasBelow, what + ", below it");
        }
        Stays(b, "from one to another");
        Stays(0, "to none");
        Stays(a, "and back");

        // Moves the system has not seen yet count on both sides.
        Transforms.Set(world, a, At(20, 0, 0));
        Transforms.Set(world, b, At(0, 0, 30));
        Transforms.SetParentKeepingPlace(world, child, b);
        var place = world.Get<WorldTransform>(child);
        Check.That((place.Position - was.Position).Length() > 1, "it went with its old parent first");
        pipeline.Tick(Cat);
        Same(in world.Get<WorldTransform>(child), in place, "then stays there under the new one");
        Check.That(Place(world, b) == new Vector3(0, 0, 30), "which moved too");

        var local = world.Get<LocalTransform>(b);
        bool refused = false;
        try { Transforms.SetParentKeepingPlace(world, b, below); } catch (EcsException) { refused = true; }
        Check.That(refused && world.Get<LocalTransform>(b).Equals(local), "under its own child: refused, and nothing is written");
    }

    [Test]
    public static void TheEditorsTreeDragKeepsThePlace()
    {
        var root = Directory.CreateTempSubdirectory("codex-drag-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, EditorProject.FileName), "{}");
            var project = new EditorProject(root);
            PrefabFile.Parse("""
                {"Version": 1, "Nodes": [
                  {"Id": 1, "Components": {"Name": {"Value": "top"}, "LocalTransform": {}}},
                  {"Id": 2, "Parent": "1", "Components": {"Name": {"Value": "shelf"}, "LocalTransform": {"Position": [5, 0, 0], "Rotation": [0, 0.6, 0, 0.8], "Scale": 2}}},
                  {"Id": 3, "Parent": "1", "Components": {"Name": {"Value": "jar"}, "LocalTransform": {"Position": [1, 2, 3]}}},
                  {"Id": 4, "Parent": "3", "Components": {"Name": {"Value": "lid"}, "LocalTransform": {"Position": [0, 1, 0]}}}]}
                """).Save(project.Prefabs.PathOf("thing"));
            var d = new PrefabDocument(project, "thing");
            int Named(string name)
            {
                foreach (int id in d.World.DescendantsOf(d.Root)) if (d.World.Get<Name>(id).Value == Symbol.Of(name)) return id;
                throw new TestFailure("no " + name);
            }
            int jar = Named("jar"), lid = Named("lid"), shelf = Named("shelf");
            var (was, wasLid) = (d.World.Get<WorldTransform>(jar), d.World.Get<WorldTransform>(lid));
            d.Pick("3");
            d.Pick("1");
            Check.That(d.Reparent(shelf) && d.World.ParentOf(jar) == shelf, "hangs under the shelf");
            Same(in d.World.Get<WorldTransform>(jar), in was, "the jar");
            Same(in d.World.Get<WorldTransform>(lid), in wasLid, "its lid");
            Check.Near(d.World.Get<LocalTransform>(jar).Scale, .5f, 1e-5f, "its own scale makes up for the shelf's");
            Check.That(!d.World.HasAny<TransformMoved>(), "and it leaves no tag");
            Check.That(!d.Reparent(lid), "not under what is below it");
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public static void MovingAllocatesNothing()
    {
        var (world, pipeline, system) = Make();
        int root = Put(world, 0, At(0, 0, 0)), child = Put(world, root, At(1, 0, 0)), grandchild = Put(world, child, At(0, 1, 0)), other = Put(world, 0, At(9, 0, 0));
        void Run(int times)
        {
            for (int i = 0; i < times; i++)
            {
                Transforms.Set(world, root, At(i, 0, 0));
                if (i % 2 == 0) Transforms.Set(world, grandchild, At(0, i, 0));
                if (i % 16 == 0) { Transforms.TouchAll(world); Transforms.SetParentKeepingPlace(world, other, i % 32 == 0 ? child : 0); }
                pipeline.Tick(Cat);
            }
        }
        Run(200);
        long before = GC.GetAllocatedBytesForCurrentThread(), trees = system.Trees;
        Run(10_000);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(bytes == 0, $"{bytes} bytes");
        Check.That(system.Trees - trees >= 10_000 && Place(world, grandchild) == new Vector3(10_000, 9_998, 0), $"{Place(world, grandchild)}");
    }
}
