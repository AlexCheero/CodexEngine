using CodexECS;
using CodexEngine.Dynamics;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;
using Q = CodexEngine.Runtime.Quaternion;
using V = CodexEngine.Runtime.Vector3;

namespace CodexEngine.Tests;

/// <summary>The collision world: what its queries say against plain geometry, its nodes, its bodies and joints, characters, and the systems that drive it.</summary>
static class RuntimePhysicsTests
{
    const QueryTriggerInteraction Solid = QueryTriggerInteraction.Ignore, All = QueryTriggerInteraction.Collide;

    static void Run(CollisionWorld world, int steps) { for (int i = 0; i < steps; i++) world.Step(1 / 60f); }

    static CollisionNode Floor(CollisionWorld world, float side = 100, int layer = 1)
    {
        var n = world.CreateNode("floor"); n.layer = layer; n.AddBox(new V(side, 1, side)); n.position = new V(0, -.5f, 0);
        return n;
    }

    static (Collider, V, float, int)[] Balls(CollisionWorld world, Random random, int count, float most = .8f)
    {
        var made = new (Collider, V, float, int)[count];
        for (int i = 0; i < count; i++)
        {
            var node = world.CreateNode("ball"); node.layer = 1 + i % 3;
            node.position = new V(random.NextSingle() * 10 - 5, random.NextSingle() * 10 - 5, random.NextSingle() * 10 - 5);
            float r = .2f + random.NextSingle() * most;
            made[i] = (node.AddSphere(r, trigger: i % 5 == 4), node.position, r, node.layer);
        }
        world.OptimizeBroadPhase();
        return made;
    }

    static V Direction(Random random) { while (true) { var d = new V(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1); if (d.magnitude is > .1f and < 1) return d.normalized; } }

    /// <summary>Where a line first meets a ball from outside, or infinity.</summary>
    static float Meets(V from, V way, V centre, float radius)
    {
        var to = centre - from; double along = V.Dot(to, way), square = V.Dot(to, to) - along * along, rest = (double)radius * radius - square;
        if (rest < 0) return float.PositiveInfinity;
        double t = along - Math.Sqrt(rest);
        return t >= 0 ? (float)t : float.PositiveInfinity;
    }

    [Test]
    public static void RaysAndSweepsMeetWhatGeometrySays()
    {
        using var world = new CollisionWorld();
        var random = new Random(3);
        var balls = Balls(world, random, 40);
        var hits = new RaycastHit[64];
        int met = 0;
        for (int i = 0; i < 1500; i++)
        {
            var from = Direction(random) * 14; var way = (Direction(random) * 5 - from).normalized;
            float reach = random.NextSingle() * 25 + 1, radius = i % 2 == 0 ? 0 : .1f + random.Next(5) * .1f;
            int mask = random.Next(1, 8) << 1; var kinds = i % 3 == 0 ? All : Solid;
            var expected = balls.Where((b, k) => (mask & 1 << b.Item4) != 0 && (kinds == All || k % 5 != 4)).Select(b => (b, At: Meets(from, way, b.Item2, b.Item3 + radius))).Where(e => e.At <= reach).OrderBy(e => e.At).ToArray();
            // (a line that only grazes a ball may go either way)
            if (balls.Any(b => Math.Abs((V.Cross(b.Item2 - from, way)).magnitude - b.Item3 - radius) < .01f) || expected.Any(e => reach - e.At < .02f) || balls.Any(b => Math.Abs(Meets(from, way, b.Item2, b.Item3 + radius) - reach) < .02f)) continue;
            bool found = radius == 0 ? world.Raycast(from, way * 3, out var hit, reach, mask, kinds) : world.SphereCast(from, radius, way * .5f, out hit, reach, mask, kinds);
            Check.That(found == expected.Length > 0, $"{i}: met {found}, geometry says {expected.Length}");
            int count = radius == 0 ? world.RaycastNonAlloc(from, way, hits, reach, mask, kinds) : world.SphereCastNonAlloc(from, radius, way, hits, reach, mask, kinds);
            Check.That(count == expected.Length && hits[..count].Select(h => h.collider).ToHashSet().SetEquals(expected.Select(e => e.b.Item1)), $"{i}: {count} are met, geometry says {expected.Length}");
            if (radius == 0) Check.That(Physics.Linecast(from, from + way * reach, mask, kinds) == found && Physics.Raycast(from, way, out _, reach, mask, kinds) == found, "the same without naming the world");
            if (!found) continue;
            met++;
            var first = expected[0];
            Check.That(hit.collider == first.b.Item1, $"{i}: the nearest");
            Check.Near(hit.distance, first.At, .01f, $"{i}: how far");
            var normal = (from + way * first.At - first.b.Item2).normalized;
            Check.That((hit.normal - normal).magnitude < .05f, $"{i}: its normal {hit.normal}, not {normal}");
            Check.That((hit.point - (first.b.Item2 + normal * first.b.Item3)).magnitude < .02f, $"{i}: its point");
            if (radius == 0 && world.RaycastExcept(first.b.Item1, from, way, out var next, reach, mask, kinds)) Check.That(next.collider == expected[1].b.Item1, "without the first the second");
            else if (radius == 0) Check.That(expected.Length == 1, "without the only one none");
        }
        Check.That(met > 200, $"{met} are met");
    }

    [Test]
    public static void OverlapsAreWhatDistanceSays()
    {
        using var world = new CollisionWorld();
        var random = new Random(4);
        var balls = Balls(world, random, 60);
        var hits = new Collider[64];
        for (int i = 0; i < 500; i++)
        {
            V a = Direction(random) * 5, b = i % 2 == 0 ? a : a + Direction(random) * (1 + random.NextSingle() * 3);
            float r = .1f + random.Next(6) * .2f;
            int mask = random.Next(1, 8) << 1; var kinds = i % 3 == 0 ? All : Solid;
            float Apart(V p) { var d = b - a; float t = d.magnitude > 0 ? Math.Clamp(V.Dot(p - a, d) / V.Dot(d, d), 0, 1) : 0; return (p - a - d * t).magnitude; }
            var asked = balls.Where((x, k) => (mask & 1 << x.Item4) != 0 && (kinds == All || k % 5 != 4)).ToArray();
            if (asked.Any(x => Math.Abs(Apart(x.Item2) - x.Item3 - r) < .01f)) continue;
            var expected = asked.Where(x => Apart(x.Item2) < x.Item3 + r).Select(x => x.Item1).ToHashSet();
            int count = i % 2 == 0 ? world.OverlapSphereNonAlloc(a, r, hits, mask, kinds) : world.OverlapCapsuleNonAlloc(a, b, r, hits, mask, kinds);
            Check.That(count == expected.Count && hits[..count].ToHashSet().SetEquals(expected), $"{i}: {count}, geometry says {expected.Count}");
            Check.That(world.CheckCapsule(a, b, r, mask, kinds) == expected.Count > 0 && (i % 2 != 0 || Physics.CheckSphere(a, r, mask, kinds) == expected.Count > 0), "one is enough");
        }
        // Out of a floor by as much as it is in it.
        var floor = Floor(world, 100, 9);
        Check.That(Physics.ComputeCapsulePenetration(new V(30, .2f, 30), new V(30, 1.4f, 30), .4f, 1 << 9, out var out_) && Math.Abs(out_.y - .201f) < 2e-3f && Math.Abs(out_.x) + Math.Abs(out_.z) < 1e-3f, $"pushed up by {out_}");
        Check.That(!Physics.ComputeCapsulePenetration(new V(30, 1, 30), new V(30, 2, 30), .4f, 1 << 9, out _), "above it, not");
        // A box turned a quarter on its long side.
        var met = new RaycastHit[4];
        var post = world.CreateNode("post"); post.layer = 10; post.AddBox(new V(.2f, 4, .2f)); post.position = new V(50, 0, 51.5f);
        Check.That(Physics.BoxCastNonAlloc(new V(50, 0, 45), new V(2, .1f, .1f), V.forward, met, Q.AngleAxis(90, V.up), 10, 1 << 10, Solid) == 1, "a box is swept");
        Check.Near(met[0].distance, 51.4f - 47, .02f, "with its turn");
    }

    /// <summary>Past the masks that have a filter of the solver's own, the rest say the same.</summary>
    [Test]
    public static void ManyMasksAnswerAlike()
    {
        using var world = new CollisionWorld();
        for (int layer = 0; layer < 10; layer++)
        {
            var node = world.CreateNode("n"); node.layer = layer; node.position = new V(0, 0, layer * 2); node.AddSphere(.5f, trigger: layer == 9);
        }
        var hits = new RaycastHit[16];
        for (int mask = 1; mask < 512; mask++)
            foreach (var kinds in new[] { Solid, All })
            {
                int m = mask | (mask & 1) << 9;
                int count = world.RaycastNonAlloc(new V(0, 0, -5), V.forward, hits, 100, m, kinds);
                int expected = N.BitOperations.PopCount((uint)mask) + (kinds == All ? mask & 1 : 0);
                Check.That(count == expected, $"mask {m:x}, {kinds}: {count}, not {expected}");
            }
    }

    // ---------------------------------------------------------------- nodes
    [Test]
    public static void NodesCarryWhatHangsOnThem()
    {
        using var world = new CollisionWorld();
        var root = world.CreateNode("root"); var arm = world.CreateNode("arm"); var hand = world.CreateNode("hand");
        root.layer = arm.layer = hand.layer = 1;
        hand.AddSphere(.25f);
        arm.SetParent(root, false); hand.SetParent(arm, false);
        arm.localPosition = new V(0, 0, 2); hand.localPosition = new V(0, 0, 3);
        root.SetPositionAndRotation(new V(10, 0, 0), Q.AngleAxis(90, V.up));
        Check.That((hand.position - new V(15, 0, 0)).magnitude < 1e-4f && (hand.forward - V.right).magnitude < 1e-4f && hand.IsChildOf(root) && !root.IsChildOf(hand), "a child is where its parents put it");
        bool At(V p) => Physics.CheckSphere(p, .01f, 2, Solid);
        Check.That(At(new V(15, 0, 0)) && !At(default), "and so is its collider");
        arm.rotation = Q.identity;
        Check.That((hand.position - new V(12, 0, 3)).magnitude < 1e-4f && At(new V(12, 0, 3)), "a parent's turn, given in the world");
        hand.position = new V(1, 2, 3);
        hand.SetParent(null, true);
        Check.That((hand.position - new V(1, 2, 3)).magnitude < 1e-4f, "taken off it stays");
        root.position = V.zero;
        Check.That(At(new V(1, 2, 3)), "and goes with nobody");
        hand.SetParent(root, true); hand.localPosition = V.zero;
        int was = world.Revision(2);
        root.SetActive(false);
        Check.That(!hand.IsActiveInHierarchy && hand.activeSelf && !At(V.zero) && world.Revision(2) != was, "switched off with its parent");
        root.position = new V(5, 0, 0);
        root.SetActive(true);
        Check.That(At(new V(5, 0, 0)) && !At(V.zero), "back on it is where the parent went meanwhile");
        was = world.Revision(2);
        Check.That(world.Revision(4) != -1 && world.Revision(2) == was, "asking changes nothing");
        root.Dispose(); root.Dispose();
        Check.That(!At(new V(5, 0, 0)) && !hand.IsActiveInHierarchy, "it goes with its parent");
    }

    [Test]
    public static void ALevelsCollisionIsLoaded()
    {
        using var world = new CollisionWorld();
        string path = Path.GetTempFileName();
        string Item(string kind, string rest, string at, int layer, string group = "", bool trigger = false) =>
            $$"""{"name": "{{kind}}", "group": "{{group}}", "layer": {{layer}}, "surface": {{layer + 10}}, "position": [{{at}}], "rotation": [0, 0, 0.70710678, 0.70710678], "trigger": {{(trigger ? "true" : "false")}}, "kind": "{{kind}}", {{rest}}}""";
        try
        {
            void Level(params string[] items) => File.WriteAllText(path, "{\"colliders\": [" + string.Join(", ", items) + "]}");
            Level(Item("box", "\"size\": [4, 1, 1]", "0, 0, 0", 1), Item("capsule", "\"height\": 4, \"radius\": 0.5", "10, 0, 0", 2, "doors"), Item("sphere", "\"radius\": 1", "20, 0, 0", 3, "doors", true),
                Item("mesh", "\"vertices\": [[0,0,0],[2,0,0],[0,0,2]], \"indices\": [0,2,1]", "30, 0, 0", 4));
            world.LoadCollision(path);
            RaycastHit Down(float x, float y = 0) => world.Raycast(new V(x, 10, .3f), V.down, out var hit, 20, -1, All) ? hit : default;
            // (turned a quarter about z: the long side of the box is up)
            Check.Near(Down(0).point.y, 2, 1e-3f, "a box, turned"); Check.That(Down(0).collider.Surface == 11, "its surface");
            Check.That(world.Raycast(new V(5, 0, 0), V.right, out var side, 20, 1 << 2, Solid) && Math.Abs(side.point.x - 8) < 1e-3f, "a capsule, lying");
            Check.That(world.Raycast(new V(20, 10, 0), V.down, out _, 20, 1 << 3, All) && !world.Raycast(new V(20, 10, 0), V.down, out _, 20, 1 << 3, Solid), "a ball that is a trigger");
            Check.That(world.Raycast(new V(25, .5f, .5f), V.right, out side, 20, 1 << 4, Solid) && Math.Abs(side.point.x - 30) < 1e-3f, "a mesh, upright");
            Check.That(world.TryGetGroup("doors", out var doors) && doors == world.GetGroup("doors") && !world.TryGetGroup("x", out _), "a group");
            world.SetGroupActive("doors", false);
            Check.That(Down(10).collider == null && Down(0).collider != null, "is switched as one");
            world.SetGroupActive("doors", true);
            Check.That(Down(10).collider != null, "and back");
            Level(Item("cone", "\"x\": 1", "0, 0, 0", 1));
            bool refused = false;
            try { world.LoadCollision(path); } catch (InvalidDataException) { refused = true; }
            Check.That(refused, "a kind that is none is refused");
        }
        finally { File.Delete(path); }
    }

    // ---------------------------------------------------------------- bodies
    [Test]
    public static void BodiesMoveAsTheyArePushed()
    {
        using var world = new CollisionWorld(new CollisionLayerPair(1, 2)) { Gravity = V.zero };
        var still = new DynamicBodyMotion(false, 1, .5f, 0, 0);
        var ball = world.CreateDynamicBody(CollisionShape.Sphere(.5f), new V(0, 5, 0), Q.identity, 4, 2, new V(1, 0, 0), still);
        Run(world, 60);
        Check.Near(ball.Collider.transform.position.x, 1, .01f, "it goes on as it went");
        int was = ball.Revision;
        ball.AddImpulse(new V(0, 8, 0));
        Check.Near(ball.LinearVelocity.y, 2, 1e-3f, "an impulse over its mass");
        Check.That(ball.Revision != was, "counted as a hand on it");
        // Of a solid ball, 2/5 m r² = .4: an impulse at its side turns it.
        ball.SetLinearVelocity(V.zero); ball.SetAngularVelocity(V.zero);
        ball.AddImpulse(new V(0, 4, 0), ball.Collider.transform.position + new V(.5f, 0, 0));
        Check.Near(ball.AngularVelocity.z, 5, .02f, "a push at its side turns it"); Check.Near(ball.PointVelocity(ball.Collider.transform.position + new V(.5f, 0, 0)).y, 1 + 2.5f, .02f, "and that side goes faster");
        ball.SetAngularVelocity(V.zero); ball.AddAngularImpulse(new V(0, .4f, 0));
        Check.Near(ball.AngularVelocity.y, 1, .01f, "a turning impulse over its inertia");
        ball.Teleport(new V(0, 50, 0), Q.AngleAxis(90, V.up), V.zero, V.zero);
        Check.That(ball.Collider.transform.position.y == 50 && ball.LinearVelocity == V.zero, "set elsewhere");
        Check.Near(N.Vector3.Transform(N.Vector3.UnitZ, ball.Pose).X, 1, 1e-4f, "its pose");
        ball.Translate(new V(0, -1, 0));
        Check.Near(ball.Collider.transform.position.y, 49, 1e-4f, "moved by hand");
        world.Gravity = new V(0, -10, 0); ball.SetGravityFactor(.5f);
        Run(world, 60);
        Check.Near(ball.LinearVelocity.y, -5, .1f, "half the pull");
        ball.SetKinematic(true); ball.MoveKinematic(new V(3, 49, 0), Q.identity, 1 / 60f); world.Step(1 / 60f);
        Check.Near(ball.Collider.transform.position.x, 3, 1e-3f, "carried in one step");
        ball.Dispose();
        Check.That(!ball.InWorld, "gone");
        var next = world.CreateDynamicBody(CollisionShape.Box(new V(.5f, .5f, .5f)), V.zero, Q.identity, 1, 2, V.zero);
        world.Step(1 / 60f);
        Check.That(next.InWorld && !ball.InWorld, "and a later body is not it");
        ball.Dispose();
        Check.That(next.InWorld, "an old reference takes nothing away");
    }

    [Test]
    public static void ABodyFeelsWhatIsAboutIt()
    {
        using var world = new CollisionWorld(new CollisionLayerPair(1, 2), new CollisionLayerPair(2, 2));
        Floor(world);
        var crate = world.CreateDynamicBody(CollisionShape.Box(new V(.5f, .5f, .5f)), new V(0, .5f, 0), Q.identity, 10, 2, V.zero);
        var on = world.CreateDynamicBody(CollisionShape.Box(new V(.4f, .5f, .4f)), new V(0, 1.5f, 0), Q.identity, 10, 2, V.zero);
        Run(world, 60);
        Check.That(crate.HasSupport(V.up, .05f, .7f, 2), "the lower stands on the floor");
        Check.That(!on.HasSupport(V.up, .05f, .7f, 2), "the upper does not"); Check.That(on.HasSupport(V.up, .05f, .7f, 4), "but on the lower");
        Check.That(crate.SupportLayers(V.up, .05f, .7f, -1) == 2 && on.SupportLayers(V.up, .05f, .7f, -1) == 4, "by layer");
        Check.That(on.Cast(V.zero, V.right, 5, -1, out _) == false && on.Cast(new V(3, 0, 0), V.down, 5, 2, out var hit) && Math.Abs(hit.distance - 1) < .05f, "swept from beside it");
        // Turned, an offset is still the world's.
        on.Teleport(new V(0, 5, 0), Q.AngleAxis(90, V.up), V.zero, V.zero);
        var post = world.CreateNode("post"); post.layer = 3; post.AddBox(new V(1, 1, 1)); post.position = new V(6, 5, 3);
        Check.That(on.Cast(new V(6, 0, 0), V.forward, 5, 8, out hit) && Math.Abs(hit.distance - 2.1f) < .05f, "from an offset of the world, however it is turned");
        var found = new Collider[4];
        on.Teleport(new V(6, 5, 2.2f), Q.identity, V.zero, V.zero);
        Check.That(on.OverlapNonAlloc(8, found) == 1 && found[0].transform == post && on.OverlapNonAlloc(2, found) == 0, "what it is in");
        crate.SetFriction(0); crate.SetContinuous(true);
        crate.SetLinearVelocity(new V(3, 0, 0)); Run(world, 60);
        Check.That(crate.LinearVelocity.x > 1.4f, $"on ice it slides ({crate.LinearVelocity.x})");
        Run(world, 1); Check.That(!crate.IsSleeping, "and is awake");
    }

    [Test]
    public static void ShapesHaveTheirForms()
    {
        using var world = new CollisionWorld(new CollisionLayerPair(1, 2));
        Floor(world);
        var still = new DynamicBodyMotion(false, 1, .5f, .05f);
        float Rest(RigidBody b) { Run(world, 150); float y = b.Collider.transform.position.y; b.Dispose(); return y; }
        Check.Near(Rest(world.CreateDynamicBody(CollisionShape.Cylinder(2, .5f), new V(0, 1.1f, 0), Q.identity, 1, 2, V.zero)), 1, .02f, "a cylinder stands on its end");
        Check.Near(Rest(world.CreateDynamicBody(CollisionShape.Capsule(2, .5f), new V(0, 1.1f, 0), Q.AngleAxis(90, V.forward), 1, 2, V.zero)), .5f, .02f, "a capsule lies");
        // A hull of very many points: a cube's faces filled with them.
        var random = new Random(5);
        var cloud = Enumerable.Range(0, 600).Select(i => { var p = new N.Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 2 - N.Vector3.One; p[i % 3] = i % 2 * 2 - 1; return p; })
            .Concat(Enumerable.Range(0, 8).Select(i => new N.Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1))).ToArray();
        Check.Near(Rest(world.CreateDynamicHull(cloud, new V(0, 1.05f, 0), Q.identity, 5, 2, V.zero, still)), 1, .03f, "a hull keeps its extremes");
        bool refused = false;
        try { world.CreateDynamicHull(cloud.AsSpan(0, 3), V.zero, Q.identity, 1, 2, V.zero, still); } catch (ArgumentException) { refused = true; }
        Check.That(refused, "three points are no hull");
        // A dumb-bell, then crushed to its half.
        CompoundPart[] parts = [new(CollisionShape.Sphere(.5f), new V(-2, 0, 0), Q.identity), new(CollisionShape.Sphere(.5f), new V(2, 0, 0), Q.identity)];
        var bell = world.CreateDynamicCompound(parts, new V(0, .5f, 0), Q.identity, 5, 2, V.zero, still);
        Run(world, 60);
        Check.That(Physics.CheckSphere(new V(2, .5f, 0), .1f, 4, Solid) && !Physics.CheckSphere(new V(0, .5f, 0), .3f, 4, Solid), "two balls apart");
        bell.SetShape([new(CollisionShape.Sphere(.5f), new V(-1, 0, 0), Q.identity), new(CollisionShape.Sphere(.5f), new V(1, 0, 0), Q.identity)], V.zero);
        Run(world, 2);
        Check.That(Physics.CheckSphere(new V(1, .5f, 0), .1f, 4, Solid) && !Physics.CheckSphere(new V(2, .5f, 0), .3f, 4, Solid), "nearer now");
        bell.Dispose(); Run(world, 2);
        // Members of one group pass through each other where the pair is taken out, and only there.
        using var pile = new CollisionWorld(new CollisionLayerPair(2, 2)) { Gravity = V.zero };
        var group = pile.CreateBodyCollisionGroup(3);
        group.DisablePair(0, 1);
        RigidBody Ball(float x, float speed) => pile.CreateDynamicBody(CollisionShape.Sphere(.5f), new V(x, 0, 0), Q.identity, 1, 2, new V(speed, 0, 0), new DynamicBodyMotion(false, 0, 0, 0, 0));
        var a = Ball(-2, 2); var b = Ball(0, 0); var c = Ball(2, 0);
        a.JoinGroup(group, 0); b.JoinGroup(group, 1); c.JoinGroup(group, 2);
        Run(pile, 180);
        Check.That(Math.Abs(b.Collider.transform.position.x) < .01f && c.LinearVelocity.x > .5f, "through the one and into the other");
        group.EnablePair(0, 1); group.Dispose(); a.Dispose(); b.Dispose(); c.Dispose(); Run(pile, 2);
        Check.That(!ReferenceEquals(pile.CreateBodyCollisionGroup(2), group), "a group of another size is another");
    }

    // ---------------------------------------------------------------- joints
    static CollisionWorld Space() => new(new CollisionLayerPair(1, 2)) { Gravity = V.zero };
    static RigidBody Bar(CollisionWorld world, V at) => world.CreateDynamicBody(CollisionShape.Box(new V(.5f, .1f, .1f)), at, Q.identity, 2, 2, V.zero, new DynamicBodyMotion(false, 1, .5f, 0, 0));

    [Test]
    public static void MotorsTurnToTheirTargets()
    {
        using var world = Space();
        var bar = Bar(world, V.zero);
        var hinge = world.CreateHingeJoint(bar, default, V.zero, V.forward);
        hinge.SetMotor(JointDrive.Velocity, 90, 1000);
        Run(world, 30);
        Check.Near(MathF.Abs(bar.AngularVelocity.z), MathF.PI / 2, .02f, "at its speed"); Check.Near(MathF.Abs(hinge.Position), 45, 2, "as far as it went");
        hinge.SetMotor(JointDrive.Position, -30, 1000, 4, 1);
        Run(world, 120);
        Check.Near(hinge.Position, -30, .5f, "to its place");
        hinge.SetMotor(JointDrive.Off, 0, 0); hinge.SetFriction(50); bar.SetAngularVelocity(new V(0, 0, 2));
        Run(world, 30);
        Check.Near(bar.AngularVelocity.z, 0, .01f, "friction stops it");
        hinge.SetFriction(0); hinge.SetLimits(-10, 10); bar.SetAngularVelocity(new V(0, 0, 5));
        Run(world, 60);
        Check.That(Math.Abs(hinge.Position) < 11, $"within its limits ({hinge.Position})");
        hinge.Dispose(); hinge.Dispose();
        Check.That(hinge.Position == 0, "one that is gone is nowhere");

        var box = Bar(world, new V(0, 10, 0));
        var slider = world.CreateSliderJoint(box, default, new V(0, 10, 0), V.right);
        slider.SetMotor(JointDrive.Velocity, 1, 1000); Run(world, 60);
        Check.Near(MathF.Abs(slider.Position), 1, .03f, "a slider goes along"); Check.Near(box.Collider.transform.position.y, 10, 1e-3f, "and nowhere else");
        slider.SetMotor(JointDrive.Position, .25f, 1000, 4, 1); Run(world, 120);
        Check.Near(slider.Position, .25f, .01f, "to its place");
        slider.SetMotor(JointDrive.Off, 0, 0); slider.SetLimits(-.5f, .5f); slider.SetFriction(0); box.SetLinearVelocity(new V(4, 0, 0)); Run(world, 30);
        Check.That(MathF.Abs(slider.Position) < .52f, "and within its limits");
        slider.SetFriction(100); box.SetLinearVelocity(new V(-1, 0, 0)); Run(world, 20);
        Check.Near(box.LinearVelocity.x, 0, .01f, "friction holds it");
    }

    [Test]
    public static void SwingsAndConesKeepWithin()
    {
        using var world = Space();
        // (its twist axis is the bar's length; the limits are half angles)
        var arm = Bar(world, new V(.5f, 0, 0)); var hold = world.CreateKinematicBody(CollisionShape.Sphere(.05f), V.zero, Q.identity, 2);
        var joint = world.CreateSwingTwistJoint(hold, arm, V.zero, V.right, V.up, -15, 15, 40, 40);
        float Swing() => V.Angle(arm.Collider.transform.rotation * V.right, V.right);
        foreach (var (spin, most) in new[] { (new V(0, 6, 0), 40), (new V(0, 0, 6), 40), (new V(6, 0, 0), 15) })
        {
            arm.Teleport(new V(.5f, 0, 0), Q.identity, V.zero, V.zero);
            arm.SetAngularVelocity(spin);
            float far = 0, twist = 0;
            for (int i = 0; i < 90; i++) { world.Step(1 / 60f); far = Math.Max(far, Swing()); twist = Math.Max(twist, 2 * MathF.Abs(MathF.Atan2(arm.Collider.transform.rotation.x, arm.Collider.transform.rotation.w)) * Mathf.Rad2Deg); }
            Check.That(far < 43 && twist < 60, $"it swings {far} degrees and twists {twist}");
            Check.That((arm.Collider.transform.position - arm.Collider.transform.rotation * new V(.5f, 0, 0)).magnitude < .02f, "about its point");
        }
        // Driven to an orientation within its limits.
        arm.Teleport(new V(.5f, 0, 0), Q.identity, V.zero, V.zero);
        joint.SetFriction(1);
        joint.Drive(5, 1, 1000); joint.DriveTo(Q.AngleAxis(15, V.up));
        Check.That(joint.Driven, "driven");
        Run(world, 120);
        Check.Near(Swing(), 15, 1, "driven to its place");
        joint.SetCone(5, 5, -5, 5); Run(world, 120);
        Check.That(Swing() < 6.5f, $"narrower, it comes in ({Swing()})");
        joint.Drive(0, 0, 0); joint.Drive(0, 0, 0);
        Check.That(!joint.Driven, "let go");
        joint.SetLimits(0, 1); joint.SetMotor(JointDrive.Velocity, 1, 1); joint.SetAxes(default);
        Check.That(joint.Position == 0, "what is another kind's does nothing");

        var cone = Bar(world, new V(.5f, 20, 0));
        world.CreateConeJoint(cone, default, new V(0, 20, 0), V.right, 25, -30, 30);
        cone.SetAngularVelocity(new V(0, 4, 3));
        float wide = 0;
        for (int i = 0; i < 120; i++) { world.Step(1 / 60f); wide = Math.Max(wide, V.Angle(cone.Collider.transform.rotation * V.right, V.right)); }
        Check.That(wide is > 15 and < 28, $"a cone of 25 degrees lets it {wide}");
    }

    [Test]
    public static void DistancesAndSixAxesHold()
    {
        using var world = Space();
        var a = Bar(world, V.zero); var b = Bar(world, new V(3, 0, 0));
        var rope = world.CreateDistanceJoint(a, b, V.zero, new V(3, 0, 0), 0, 4);
        float Apart() => (a.Collider.transform.position - b.Collider.transform.position).magnitude;
        b.SetLinearVelocity(new V(3, 0, 0)); Run(world, 90);
        Check.That(Apart() < 4.05f && a.LinearVelocity.x > .5f, $"a rope tightens at its length ({Apart()})");
        rope.SetLimits(0, 1); Run(world, 180);
        Check.That(Apart() < 1.1f, $"wound in ({Apart()})");
        a.Dispose(); b.Dispose(); Run(world, 2);
        Check.That(rope.Position == 0, "it goes with its bodies");

        var axes = new JointAxes { MoveX = new() { Mode = JointAxisMode.Limited, Min = -1, Max = 1, Drive = JointDrive.Position, Target = .5f, MaxForce = 1000, Frequency = 4, Damping = 1 }, TurnZ = new() { Mode = JointAxisMode.Free, Drive = JointDrive.Velocity, Target = 90, MaxForce = 100, Frequency = 2, Damping = 1 } };
        var body = Bar(world, V.zero); var hold = world.CreateKinematicBody(CollisionShape.Sphere(.05f), V.zero, Q.identity, 2);
        var six = world.CreateSixAxisJoint(hold, body, V.zero, V.right, V.up, in axes);
        Run(world, 120);
        var at = body.Collider.transform.position;
        Check.Near(at.x, .5f, .02f, "pulled along the free way"); Check.That(MathF.Abs(at.y) + MathF.Abs(at.z) < .02f, "locked across it");
        Check.Near(body.AngularVelocity.z, MathF.PI / 2, .05f, "turned about the free axis"); Check.That(MathF.Abs(body.AngularVelocity.x) + MathF.Abs(body.AngularVelocity.y) < .02f, "locked about the others");
        axes.TurnZ = new() { Mode = JointAxisMode.Limited, Min = -20, Max = 20 }; axes.MoveX.Target = -.5f;
        six.SetAxes(in axes); Run(world, 240);
        Check.Near(body.Collider.transform.position.x, -.5f, .02f, "changed, the other way");
        Check.That(V.Angle(body.Collider.transform.rotation * V.right, V.right) < 22, "within what it may turn");
    }

    // ---------------------------------------------------------------- characters
    [Test]
    public static void ACharacterWalksItsLevel()
    {
        using var world = new CollisionWorld(new CollisionLayerPair(1, 2), new CollisionLayerPair(2, 3));
        Floor(world);
        CollisionNode Block(V size, V at, Q turn = default) { var n = world.CreateNode("b"); n.layer = 1; n.AddBox(size); n.SetPositionAndRotation(at, turn == default ? Q.identity : turn); return n; }
        Block(new V(4, .3f, 4), new V(5, .15f, 0)); Block(new V(1, 4, 4), new V(8.5f, 2, 0)); Block(new V(4, 1, 4), new V(0, 2.9f, 8));
        Block(new V(20, 1, 4), new V(0, 0, -20), Q.AngleAxis(60, V.forward));
        world.OptimizeBroadPhase();
        using var man = world.CreateCharacterMotor(V.zero, 1.8f, .4f, 45, .4f, .02f, 2, 2);
        const float dt = 1 / 60f;
        void Go(V way, int steps) { float fall = 0; for (int i = 0; i < steps; i++) { fall = man.Supported ? -1 : fall - 10 * dt; man.Move(new V(way.x, fall, way.z), dt); } }
        Go(V.zero, 30);
        Check.That(man.Supported && Math.Abs(man.Feet.y) < .04f && (man.Collider.transform.position - man.Feet - new V(0, .9f, 0)).magnitude < 1e-4f, $"it stands ({man.Feet})");
        Go(new V(3, 0, 0), 120);
        Check.That(man.Feet.x > 5.5f && Math.Abs(man.Feet.y - .3f) < .05f, $"up a low step ({man.Feet})");
        Go(new V(3, 0, 0), 120);
        Check.That(man.Feet.x is > 7.4f and < 7.62f && man.WallNormal.x < -.9f, $"and stops at a wall ({man.Feet})");
        Go(new V(-3, 0, 0), 5);
        Check.That(man.WallNormal == V.zero, "away from it there is none");
        man.Teleport(new V(0, .1f, 8)); Go(V.zero, 10);
        bool hit = false;
        for (int i = 0; i < 40; i++) { man.Move(new V(0, 4, 0), dt); hit |= man.Ceiling; }
        Check.That(hit && man.Feet.y < .65f, $"its head meets the ceiling ({man.Feet})");
        // Down through the air.
        man.Teleport(new V(20, 5, 20));
        Check.That(!man.Supported && man.Feet.y == 5, "in the air");
        Go(V.zero, 120);
        Check.That(man.Supported && man.Feet.y < .05f, "it lands");
        // Queries meet it, and not once it is gone.
        Check.That(world.Raycast(new V(20, 10, 20), V.down, out var ray, 20, 4, Solid) && ray.collider == man.Collider, "a ray meets it");
        // A steep slope does not hold it.
        man.Teleport(new V(0, 6, -20)); Go(V.zero, 200);
        Check.That(man.Feet.y < .2f, $"too steep, it slides off ({man.Feet})");
    }

    [Test]
    public static void ACharacterIsPushedOnlyWhenItMayBe()
    {
        foreach (bool pushed in new[] { true, false })
        {
            using var world = new CollisionWorld(new CollisionLayerPair(1, 2), new CollisionLayerPair(2, 3));
            Floor(world);
            using var man = world.CreateCharacterMotor(V.zero, 1.8f, .4f, 45, .3f, .02f, 2, 1 << 1 | 1 << 3);
            man.MovingContactsPush = pushed;
            Check.That(man.MovingContactsPush == pushed, "as told");
            var cart = world.CreateKinematicBody(CollisionShape.Box(new V(.5f, .5f, .5f)), new V(-1.1f, .6f, 0), Q.identity, 3);
            for (int i = 0; i < 30; i++)
            {
                cart.MoveKinematic(new V(-1.1f + (i + 1) * .02f, .6f, 0), Q.identity, 1 / 60f); world.Step(1 / 60f);
                man.Move(new V(0, -1, 0), 1 / 60f);
            }
            if (pushed) Check.That(man.Feet.x > .2f, $"a cart takes it along ({man.Feet.x})");
            else Check.That(man.Feet.x < .35f, $"or only pushes itself against it ({man.Feet.x})");
        }
    }

    // ---------------------------------------------------------------- the systems
    [Test]
    public static void SamplesAreReadAfterAStep()
    {
        foreach (bool threads in new[] { false, true })
        {
            using var jobs = threads ? new JobScheduler(2) : null;
            using var physics = new CollisionWorld(new CollisionLayerPair(1, 2)) { Jobs = jobs };
            var world = new EcsWorld { Jobs = jobs };
            world.SetService(physics);
            Floor(physics);
            var step = new PhysicsStepSystem(world); var sample = new BodySampleSystem(world);
            var ids = new List<int>();
            for (int i = 0; i < 20; i++)
            {
                int id = world.Create(); ids.Add(id);
                world.Add(id, new BodySample { Body = physics.CreateDynamicBody(CollisionShape.Sphere(.5f), new V(i * 2, i % 2 == 0 ? .5f : 40, 0), Q.identity, 1, 2, V.zero), SupportMask = i == 2 ? 0 : 2, SupportTolerance = .1f, SupportMinimumDot = .7f, SupportInterval = i % 3 });
            }
            void Step(int count) { for (int i = 0; i < count; i++) { world.Add(world.Create(), new PhysicsStepRequest { Dt = 1 / 60f }); world.Sync(); step.Tick(world); jobs?.CompleteAll(); world.Sync(); sample.SampleNow(world); } }
            step.Tick(world); Check.That(physics.Steps == 0, "no step is made that nobody asked for");
            Step(10);
            Check.That(physics.Steps == 10 && !sample.Begin(world), "ten were, and none is read twice");
            for (int i = 0; i < 20; i++)
            {
                ref readonly var s = ref world.Get<BodySample>(ids[i]);
                Check.That(s.Supported == (i % 2 == 0 && i != 2), $"body {i} is {(s.Supported ? "" : "not ")}held up");
                Check.That((s.Position - s.Body.Collider.transform.position.ToNumerics()).Length() < 1e-5f && (i % 2 == 0 ? Math.Abs(s.Velocity.Y) < .1f : s.Velocity.Y < -1.4f), "where it is and how it goes");
            }
        }
    }

    [Test]
    public static void EntitiesDrive()
    {
        using var physics = new CollisionWorld(new CollisionLayerPair(1, 2));
        Floor(physics, 400);
        var world = new EcsWorld();
        world.SetService(physics);
        EcsSystem[] systems = [new PhysicsBodySystem(world), new DriveSystem(world), new PhysicsStepSystem(world), new BodyPlaceSystem(world), new DriveReadSystem(world), new TransformSystem(world)];
        void Tick(int ticks) { for (int i = 0; i < ticks; i++) { world.Add(world.Create(), new PhysicsStepRequest { Dt = 1 / 60f, Substeps = 1 }); foreach (var s in systems) { s.Tick(world); world.Sync(); } } }
        int At(int parent, N.Vector3 p) { int id = world.Create(); world.Add(id, new LocalTransform { Position = p, Rotation = N.Quaternion.Identity, Scale = 1 }); if (parent != 0) world.SetParent(id, parent); return id; }
        int car = At(0, new(0, 1, 0));
        var body = ComponentMeta<PhysicsBody>.GetDefault();
        body.HalfExtents = new(.9f, .3f, 2); body.Mass = 1200; body.Layer = 2;
        world.Add(car, body); world.Add(car, ComponentMeta<Drivetrain>.GetDefault());
        Tick(2);
        Check.That(!world.Have<VehicleHandle>(car), "without wheels it is no vehicle");
        var wheels = new List<int>();
        int axle = At(car, new(0, -.4f, 1.4f));
        for (int i = 0; i < 4; i++)
        {
            // (the front wheels hang under a part of the car)
            int w = i < 2 ? At(axle, new(i % 2 * 1.6f - .8f, 0, 0)) : At(car, new(i % 2 * 1.6f - .8f, -.4f, -1.4f));
            var wheel = ComponentMeta<RoadWheel>.GetDefault(); wheel.Axle = (byte)(i / 2); wheel.Drive = i / 2; wheel.MaxSteer = i < 2 ? 35 : 0;
            world.Add(w, wheel); wheels.Add(w);
        }
        Tick(90);
        ref var motion = ref world.Get<VehicleMotion>(car);
        Check.That(world.Have<VehicleHandle>(car) && motion.Grounded == 4 && wheels.All(w => world.Get<WheelMotion>(w).Grounded), $"it stands on {motion.Grounded} wheels");
        world.Add(car, new DriverInput { Throttle = 1, Steer = .5f });
        Tick(120);
        motion = ref world.Get<VehicleMotion>(car);
        Check.That(motion.Speed > 2 && world.Get<WheelMotion>(wheels[0]).Steer != 0 && world.Get<WheelMotion>(wheels[2]).Steer == 0 && MathF.Abs(world.Get<WheelMotion>(wheels[2]).Spin) > 1, $"it drives at {motion.Speed} m/s");
        foreach (int w in wheels)
        {
            var to = N.Vector3.Transform(world.Get<WorldTransform>(w).Position - world.Get<WorldTransform>(car).Position, N.Quaternion.Conjugate(world.Get<WorldTransform>(car).Rotation));
            var rest = world.Get<WheelMotion>(w).Rest;
            Check.That(MathF.Abs(to.X - rest.X) < .03f && MathF.Abs(to.Z - rest.Z) < .03f && MathF.Abs(to.Y - rest.Y) < .3f, $"a wheel stays at its place in the car: {to}, made at {rest}");
        }
        var handle = world.Get<VehicleHandle>(car).Vehicle;
        world.Remove<Drivetrain>(car); Tick(2);
        Check.That(!world.Have<VehicleHandle>(car) && !handle.IsLive, "it goes with its drive");
        world.Add(car, ComponentMeta<Drivetrain>.GetDefault()); Tick(2);
        Check.That(world.Have<VehicleHandle>(car) && world.Get<WheelMotion>(wheels[0]).Rest.Y is > -.45f and < -.35f, "made again, its wheels are where they were first");
        world.Delete(car); Tick(3);
    }

    /// <summary>Equal crates stacked flush hold each other up; a wall one stands flush against does not.</summary>
    [Test]
    public static void SidesInOnePlaneDoNotHideWhatIsBelow()
    {
        using var world = new CollisionWorld(new CollisionLayerPair(1, 2), new CollisionLayerPair(2, 2));
        Floor(world);
        foreach (float off in new[] { 0, 1e-4f, -1e-4f, 1e-3f, .01f, .2f })
            for (float turn = 0; turn < 90; turn += 7.5f)
            {
                var q = Q.AngleAxis(turn, V.up);
                var low = world.CreateDynamicBody(CollisionShape.Box(new V(.5f, .5f, .5f)), new V(0, .5f, 0), q, 10, 2, V.zero);
                var high = world.CreateDynamicBody(CollisionShape.Box(new V(.5f, .5f, .5f)), new V(off, 1.5f, 0), q, 10, 2, V.zero);
                world.Step(1 / 60f);
                Check.That(high.HasSupport(V.up, .05f, .7f, 4) && high.SupportLayers(V.up, .05f, .7f, -1) == 4, $"{off} aside, turned {turn}: it stands on the lower");
                Check.That(low.SupportLayers(V.up, .05f, .7f, -1) == 2, "and the lower on the floor");
                low.Dispose(); high.Dispose();
            }
        var wall = world.CreateNode("wall"); wall.layer = 3; wall.AddBox(new V(1, 20, 4)); wall.position = new V(1, 10, 0);
        world.Step(1 / 60f);
        var beside = world.CreateDynamicBody(CollisionShape.Box(new V(.5f, .5f, .5f)), new V(0, 5, 0), Q.identity, 10, 2, V.zero);
        Check.That(beside.SupportLayers(V.up, .05f, .7f, -1) == 0, "a wall is no ground");
    }
}
