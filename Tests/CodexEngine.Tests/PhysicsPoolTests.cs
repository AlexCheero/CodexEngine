using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>CollisionWorld's reuse of removed moving bodies' colliders, joints and collision groups.</summary>
static class PhysicsPoolTests
{
    static R.RigidBody Ball(R.CollisionWorld world, float x, R.BodyCollisionGroup group = null, int member = 0) =>
        world.CreateDynamicBody(R.CollisionShape.Sphere(.5f), new R.Vector3(x, 5, 0), R.Quaternion.identity, 1, 1, R.Vector3.zero, null, group, member);

    static int Near(R.CollisionWorld world, float x, R.Collider[] hits) =>
        world.OverlapSphereNonAlloc(new R.Vector3(x, 5, 0), .6f, hits, 1 << 1, R.QueryTriggerInteraction.Ignore);

    /// <summary>A removed body's collider serves a body made after the next step; a stale copy reads null and does nothing.</summary>
    [Test]
    public static void BodiesAreReusedAfterAStep()
    {
        using var world = new R.CollisionWorld(new R.CollisionLayerPair(1, 1));
        var hits = new R.Collider[4];
        var first = Ball(world, 0);
        var old = first.Collider;
        first.Dispose();
        var sameStep = Ball(world, 10);
        Check.That(sameStep.Collider != old, "a collider let go of is not reused within the step");
        world.Step(1 / 60f);
        var next = Ball(world, 20);
        Check.That(next.Collider == old, "the collider is reused after the step");
        Check.That(first.Collider == null, "a stale RigidBody reads no collider");
        first.Dispose();
        first.AddImpulse(new R.Vector3(0, 100, 0));
        Check.That(Near(world, 20, hits) == 1 && hits[0] == next.Collider, "a stale Dispose leaves the new body in the world");
        Check.Near(next.Collider.transform.position.x, 20, 1e-4f, "the reused node takes the new body's pose");
        world.Step(1 / 60f);
        Check.Near(next.LinearVelocity.y, -9.81f / 60, .02f, "a stale impulse does not reach the new body");
    }

    /// <summary>A joint goes with its bodies and its object serves the next joint; a group waits for its last member.</summary>
    [Test]
    public static void JointsAndGroupsAreReused()
    {
        using var world = new R.CollisionWorld(new R.CollisionLayerPair(1, 1));
        var group = world.CreateBodyCollisionGroup(2);
        group.DisablePair(0, 1);
        var a = Ball(world, 0, group, 0);
        var b = Ball(world, .8f, group, 1);
        var joint = world.CreateSwingTwistJoint(a, b, new R.Vector3(.4f, 5, 0), new R.Vector3(1, 0, 0), new R.Vector3(0, 1, 0), -10, 10, 10, 10);
        group.Dispose();
        world.Step(1 / 60f);
        var other = world.CreateBodyCollisionGroup(2);
        Check.That(other != group, "a disposed group is not reused while its bodies live");
        other.Dispose();
        a.Dispose(); b.Dispose();
        world.Step(1 / 60f);
        var again = world.CreateBodyCollisionGroup(2);
        Check.That(again == group, "the group is reused once its last body has gone");
        var c = Ball(world, 0, again, 0);
        var d = Ball(world, .8f, again, 1);
        var reused = world.CreateSwingTwistJoint(c, d, new R.Vector3(.4f, 5, 0), new R.Vector3(1, 0, 0), new R.Vector3(0, 1, 0), -10, 10, 10, 10);
        Check.That(reused == joint, "the joint removed with its bodies is reused");
        reused.Dispose();
        // The reused group collides every pair again: the two overlapping balls, no longer jointed, push apart.
        for (int i = 0; i < 30; i++) world.Step(1 / 60f);
        Check.That(c.Collider.transform.position.x < -.01f || d.Collider.transform.position.x > .81f, "a reused group's pairs collide again");
    }
}
