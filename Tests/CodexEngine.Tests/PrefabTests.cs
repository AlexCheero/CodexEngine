using System.Numerics;
using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Tests;

public struct Crate : IComponent
{
    [Sphere] public float Radius;
    public int Count;
    static Crate Default => new() { Radius = 2, Count = 3 };
}

/// <summary>The tree of entities (<see cref="Hierarchy"/>) and prefabs made of it.</summary>
static class PrefabTests
{
    static int[] Children(EcsWorld world, int id) { var list = new List<int>(); foreach (int c in world.ChildrenOf(id)) list.Add(c); return list.ToArray(); }
    static int[] Below(EcsWorld world, int id) { var list = new List<int>(); foreach (int c in world.DescendantsOf(id)) list.Add(c); return list.ToArray(); }

    static int Make(EcsWorld world, int parent = 0)
    {
        int id = world.Create();
        world.Add(id, new Crate { Count = id });
        if (parent != 0) world.SetParent(id, parent);
        return id;
    }

    [Test]
    public static void ChildrenKeepTheirOrder()
    {
        var world = new EcsWorld();
        int root = Make(world), a = Make(world, root), b = Make(world, root), c = Make(world, root), under = Make(world, b);
        Check.That(Children(world, root).SequenceEqual([a, b, c]), "in the order they were attached");
        Check.That(Below(world, root).SequenceEqual([a, b, under, c]), "parents before children");
        world.Detach(b);
        Check.That(Children(world, root).SequenceEqual([a, c]) && world.ParentOf(b) == 0 && world.ParentOf(under) == b, "a detached child takes its own along");
        world.SetParent(a, root);
        Check.That(Children(world, root).SequenceEqual([c, a]) && world.ChildCount(root) == 2, "attached again: last");
        world.SetParent(root, b);
        Check.That(world.RootOf(a) == b && world.IsWithin(a, b) && !world.IsWithin(b, a), "up to the top");
        bool refused = false;
        try { world.SetParent(b, a); } catch (Exception) { refused = true; }
        Check.That(refused, "a parent below its child is refused");
    }

    [Test]
    public static void DeletingTakesTheTree()
    {
        var world = new EcsWorld();
        int root = Make(world), a = Make(world, root), b = Make(world, a), c = Make(world, a), d = Make(world, root), outside = Make(world);
        world.Delete(a);
        Check.That(!world.IsIdValid(a) && !world.IsIdValid(b) && !world.IsIdValid(c), "what was below it is gone");
        Check.That(world.IsIdValid(outside) && Children(world, root).SequenceEqual([d]), "the rest stays, the parent forgets it");
        int e = Make(world, d);
        world.Lock();
        world.Delete(e); world.Delete(d); world.Delete(root);
        Check.That(world.IsIdValid(root), "put off while the world is locked");
        world.Unlock();
        Check.That(!world.IsIdValid(root) && !world.IsIdValid(d) && !world.IsIdValid(e) && world.IsIdValid(outside), "parents and children deleted together");
    }

    [Test]
    public static void EntitiesMadeTogetherLieTogether()
    {
        var world = new EcsWorld();
        var group = new BitMask();
        group.Set(ComponentMeta<Crate>.Id);
        var seen = new HashSet<int>();
        foreach (int n in new[] { 1, 5, 64, 30, 40, 100, 3 })
        {
            var ids = new int[n];
            world.CreateConsecutive(ids, in group);
            for (int i = 0; i < n; i++)
            {
                Check.That(seen.Add(ids[i]) && world.IsIdValid(ids[i]), "each a live entity of its own");
                if (i % 64 != 0) Check.That(ids[i] == ids[i - 1] + 1, "one after another");
            }
        }
    }

    static PrefabLibrary Library(string folder) => new(folder, new ComponentCatalog(typeof(PrefabTests).Assembly));

    [Test]
    public static void PrefabsNestAndSpawn()
    {
        var folder = Path.Combine(Path.GetTempPath(), "codex-prefab-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            PrefabFile.Parse("""
                {"Version": 1, "Nodes": [
                  {"Id": 1, "Components": {"Name": {"Value": "box"}, "LocalTransform": {"Position": [1, 0, 0]}, "Crate": {}}},
                  {"Id": 2, "Parent": "1", "Components": {"Name": {"Value": "lid"}, "LocalTransform": {"Position": [0, 1, 0]}, "Crate": {"Count": 7}}}]}
                """).Save(Path.Combine(folder, "box.prefab.json"));
            PrefabFile.Parse("""
                {"Version": 1, "Nodes": [
                  {"Id": 1, "Components": {"Name": {"Value": "stack"}, "LocalTransform": {"Position": [0, 0, 5]}}},
                  {"Id": 2, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {"Position": [2, 0, 0]}}, "Inside": {"2": {"Components": {"Crate": {"Radius": 9}}}}},
                  {"Id": 3, "Parent": "1", "Components": {"Name": {"Value": "mark"}, "PrefabOnly": {}}},
                  {"Id": 4, "Parent": "3", "Components": {"Name": {"Value": "under the mark"}}}]}
                """).Save(Path.Combine(folder, "stack.prefab.json"));
            var library = Library(folder);
            Check.That(library.Keys().SequenceEqual(["box", "stack"]), "both are found");
            var stack = library.Get("stack");
            Check.That(stack.Entities.Length == 5, "the nested one is opened out");
            int lid = stack.Find("lid");
            var crate = library.World.Get<Crate>(lid);
            Check.That(crate.Radius == 9 && crate.Count == 7, "a change made where it is nested goes over the field, the others stay");
            Check.That(library.World.Get<WorldTransform>(lid).Position == new Vector3(2, 1, 5), "places add up down the tree");

            var world = new EcsWorld();
            for (int i = 0; i < 3; i++)
            {
                int root = stack.Spawn(world);
                var below = Below(world, root);
                Check.That(below.Length == 2 && below[1] == below[0] + 1, "what is only the prefab's is left out, the rest lies together");
                Check.That(world.Get<Crate>(below[0]).Count == 3 && world.Get<Crate>(below[1]).Radius == 9, "with the prefab's values");
                Check.That(world.Get<FromPrefab>(below[1]).Source.Equals(library.World.GetById(lid)), "and the way back to it");
            }

            // Only what a game calls its live state is copied; the rest, and entities of nothing else, stay in the prefab.
            var lean = new PrefabLibrary(folder, library.Components, t => t == typeof(Crate)).Get("stack");
            Check.That(lean.SpawnCount == 3, "an entity with nothing to copy is not made, one with it is, and those above it");
            lean.Give(new LocalTransform { Scale = 3 });
            int made = world.Create();
            world.Add(made, new Name { Value = Symbol.Of("mine") });
            lean.Spawn(world, made);
            Check.That(world.Get<LocalTransform>(made).Scale == 3 && world.Get<Name>(made).Value == Symbol.Of("mine"), "an entity that is there already becomes the root, with what copies are given, and keeps what it had");
            int half = world.Create();
            world.Add(half, new LocalTransform { Scale = 5 });
            lean.Give(new Crate { Count = 4 });
            lean.Complete(world, half);
            Check.That(world.Get<LocalTransform>(half).Scale == 5 && world.Get<Crate>(half).Count == 4 && Below(world, half).Length == 0, "completing an entity keeps what it has and adds the root's rest");
            Check.That(Below(world, made).Length == 2 && !world.Have<Name>(Below(world, made)[0]) && !world.Have<FromPrefab>(made), "without what is not copied");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
