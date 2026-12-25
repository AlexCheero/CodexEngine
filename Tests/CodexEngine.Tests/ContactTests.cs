using CodexEngine.Runtime;
using V = CodexEngine.Runtime.Vector3;

namespace CodexEngine.Tests;

/// <summary>What the collision world tells of bodies that begin to touch.</summary>
static class ContactTests
{
    static CollisionWorld World()
    {
        var world = new CollisionWorld(new CollisionLayerPair(1, 2));
        var floor = world.CreateNode("floor");
        floor.layer = 1;
        floor.AddBox(new V(100, 1, 100));
        floor.position = new V(0, -.5f, 0);
        return world;
    }

    static RigidBody Ball(CollisionWorld world, float x, float y) => world.CreateDynamicBody(CollisionShape.Sphere(.5f), new V(x, y, 0), CodexEngine.Runtime.Quaternion.identity, 1, 2, V.zero);

    /// <summary>A ball that falls on the floor is told of once, with where and which way.</summary>
    [Test]
    public static void ALandingIsToldOnce()
    {
        using var world = World();
        world.ListenForContacts();
        var ball = Ball(world, 3, 2);
        var starts = new List<ContactStart>();
        for (int i = 0; i < 120; i++) { world.Step(1 / 60f); world.DrainContacts(starts); }
        Check.That(starts.Count == 1, $"one start ({starts.Count})");
        var it = starts[0];
        bool first = it.First == ball.Collider;
        Check.That(first || it.Second == ball.Collider, "of the ball");
        Check.That((first ? it.Second : it.First).transform.layer == 1, "with the floor");
        Check.Near(first ? it.Normal.Y : -it.Normal.Y, -1, .01f, "the way from the first to the second");
        Check.Near(it.Point.X, 3, .05f, "below the ball");
        Check.Near(it.Point.Y, 0, .2f, "at the floor");
    }

    /// <summary>What there is no room for is lost, the oldest stay, and what is cleared does not come.</summary>
    [Test]
    public static void ContactsKeepToTheirRoom()
    {
        using var world = World();
        world.ListenForContacts(4);
        for (int i = 0; i < 10; i++) Ball(world, i * 2, .51f);
        for (int i = 0; i < 30; i++) world.Step(1 / 60f);
        var starts = new List<ContactStart>();
        world.DrainContacts(starts);
        Check.That(starts.Count == 4, $"as many as there is room for ({starts.Count})");
        starts.Clear();
        world.DrainContacts(starts);
        Check.That(starts.Count == 0, $"and once ({starts.Count})");
        for (int i = 0; i < 3; i++) Ball(world, 30 + i * 2, .51f);
        for (int i = 0; i < 30; i++) world.Step(1 / 60f);
        world.ClearContacts();
        world.DrainContacts(starts);
        Check.That(starts.Count == 0, $"nothing after it is cleared ({starts.Count})");
    }
}
