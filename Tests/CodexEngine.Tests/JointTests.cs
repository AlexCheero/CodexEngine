using CodexECS;
using CodexEngine.Dynamics;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;
using V = CodexEngine.Runtime.Vector3;

namespace CodexEngine.Tests;

/// <summary>The joints of the collision world and the components that keep them.</summary>
static class JointTests
{
    static RigidBody Box(CollisionWorld world, float x, float y, bool kinematic = false)
    {
        var body = world.CreateDynamicBody(CollisionShape.Box(new V(.25f, .25f, .25f)), new V(x, y, 0), CodexEngine.Runtime.Quaternion.identity, 2, 1, V.zero);
        if (kinematic) body.SetKinematic(true);
        return body;
    }

    static V At(RigidBody body) => body.Collider.transform.position;

    static void Run(CollisionWorld world, int steps) { for (int i = 0; i < steps; i++) world.Step(1 / 60f); }

    /// <summary>A body hung from the world by each kind of joint stays where that kind lets it.</summary>
    [Test]
    public static void JointsHoldToTheWorld()
    {
        using var world = new CollisionWorld();
        var welded = Box(world, 0, 5);
        world.CreateFixedJoint(default, welded);
        var ball = Box(world, 10, 5);
        world.CreateBallJoint(default, ball, new V(11, 5, 0));
        var rope = Box(world, 20, 5);
        world.CreateDistanceJoint(default, rope, new V(20, 5, 0), new V(20, 5, 0), 0, 1.5f);
        Run(world, 240);
        Check.Near((At(welded) - new V(0, 5, 0)).magnitude, 0, .02f, "a fixed body does not fall");
        Check.Near((At(ball) - new V(11, 5, 0)).magnitude, 1, .03f, "a ball joint keeps its distance");
        Check.That(At(ball).y < 5, "and swings");
        Check.Near(At(rope).y, 3.5f, .05f, "a rope lets it fall to its length");
    }

    /// <summary>A hinge stops at its limit, and its motor turns it to an angle and holds it there.</summary>
    [Test]
    public static void HingesTurnWithinTheirLimits()
    {
        using var world = new CollisionWorld();
        var door = Box(world, 1, 5);
        var hinge = world.CreateHingeJoint(default, door, new V(0, 5, 0), new V(0, 0, 1), -30, 30);
        Run(world, 240);
        Check.Near(MathF.Abs(hinge.Position), 30, 2, "it falls to its limit");
        hinge.SetMotor(JointDrive.Position, 20, 1000, 4, 1);
        Run(world, 240);
        Check.Near(hinge.Position, 20, 3, "the motor lifts it");
    }

    /// <summary>A slider moves along its axis only, at its motor's speed until its limit.</summary>
    [Test]
    public static void SlidersMoveAlongTheirAxis()
    {
        using var world = new CollisionWorld();
        var drawer = Box(world, 0, 5);
        var slider = world.CreateSliderJoint(default, drawer, new V(0, 5, 0), new V(1, 0, 0), 0, 1);
        slider.SetMotor(JointDrive.Velocity, .5f, 1000);
        Run(world, 60);
        Check.Near(slider.Position, .5f, .06f, "half a metre in a second");
        Run(world, 120);
        Check.Near(slider.Position, 1, .03f, "and no further than its limit");
        Check.Near(At(drawer).y, 5, .02f, "it does not fall");
    }

    /// <summary>A joint that bears less than the weight on it goes in the first steps; one that bears more stays.</summary>
    [Test]
    public static void WeakJointsBreak()
    {
        using var world = new CollisionWorld();
        var heavy = Box(world, 0, 5);
        var weak = world.CreateBallJoint(default, heavy, new V(0, 5, 0));
        weak.SetBreaking(10, 0);
        int which = weak.Generation;
        var held = Box(world, 5, 5);
        var strong = world.CreateBallJoint(default, held, new V(5, 5, 0));
        strong.SetBreaking(200, 0);
        Run(world, 60);
        Check.That(!weak.Holds(which) && weak.Broke(which) && weak.BrokenForce > 10, "2 kg tear a joint of 10 N");
        Check.That(At(heavy).y < 4, "and fall");
        Check.That(!strong.Broke(strong.Generation) && strong.Holds(strong.Generation), "but not one of 200 N");
    }

    /// <summary>Every kind of joint measures what it carries: 2 kg that hang from it are 19.6 N, which one of 18 N does not hold and one of 22 N does.</summary>
    [Test]
    public static void EveryJointKnowsItsLoad()
    {
        var kinds = new (string Name, Func<CollisionWorld, RigidBody, V, PhysicsConstraint> Make)[]
        {
            ("fixed", (w, b, at) => w.CreateFixedJoint(default, b)),
            ("ball", (w, b, at) => w.CreateBallJoint(default, b, at)),
            ("distance", (w, b, at) => w.CreateDistanceJoint(default, b, at + new V(0, 1, 0), at, 1, 1)),
            ("hinge", (w, b, at) => w.CreateHingeJoint(default, b, at, new V(0, 0, 1))),
            ("slider", (w, b, at) => w.CreateSliderJoint(default, b, at, new V(1, 0, 0), -1, 1)),
            ("slider at its end", (w, b, at) => w.CreateSliderJoint(default, b, at, new V(0, 1, 0), 0, 0)),
            ("cone", (w, b, at) => w.CreateConeJoint(default, b, at, new V(0, 1, 0), 30, -30, 30)),
            ("six axes", (w, b, at) => w.CreateSixAxisJoint(default, b, at, new V(1, 0, 0), new V(0, 1, 0), default)),
        };
        using var world = new CollisionWorld();
        for (int i = 0; i < kinds.Length; i++)
        {
            var (name, make) = kinds[i];
            RigidBody heavy = Box(world, i * 5, 5), light = Box(world, i * 5, 10);
            PhysicsConstraint weak = make(world, heavy, At(heavy)), strong = make(world, light, At(light));
            weak.SetBreaking(18, 0); strong.SetBreaking(22, 0);
            int was = weak.Generation, kept = strong.Generation;
            Run(world, 60);
            Check.That(weak.Broke(was), $"{name}: 18 N give way");
            Check.Near(weak.BrokenForce, 19.62f, 1, name + ": to the weight");
            Check.That(At(heavy).y < 4, name + ": and it falls");
            Check.That(strong.Holds(kept), name + ": 22 N hold");
        }
    }

    /// <summary>Bodies that overlap stay together while a joint keeps them apart from colliding, and part when it goes.</summary>
    [Test]
    public static void JoinedBodiesDoNotCollide()
    {
        using var world = new CollisionWorld(new CollisionLayerPair(1, 1)) { Gravity = V.zero };
        RigidBody a = Box(world, 0, 5), b = Box(world, .2f, 5), c = Box(world, .4f, 5);
        var ab = world.CreateFixedJoint(a, b);
        world.Separate(ab);
        var bc = world.CreateFixedJoint(b, c);
        world.Separate(bc);
        // (a and c touch through no joint of their own: far enough apart not to matter would need another shape)
        var ac = world.CreateFixedJoint(a, c);
        world.Separate(ac);
        Run(world, 30);
        Check.Near((At(b) - At(a)).magnitude, .2f, .01f, "three overlapping bodies rest");
        ab.Dispose(); bc.Dispose(); ac.Dispose();
        Run(world, 60);
        Check.That((At(b) - At(a)).magnitude > .4f, "and part once nothing joins them");
    }

    static EcsWorld Scene(CollisionWorld physics, out EcsSystem[] systems)
    {
        var world = new EcsWorld();
        world.SetService(physics);
        systems = [new PhysicsBodySystem(world), new JointSystem(world), new PhysicsStepSystem(world), new BodyPlaceSystem(world)];
        return world;
    }

    static void Tick(EcsWorld world, EcsSystem[] systems, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Add(world.Create(), new PhysicsStepRequest { Dt = 1 / 60f, Substeps = 1 });
            foreach (var s in systems) { s.Tick(world); world.Sync(); }
        }
    }

    static int Solid(EcsWorld world, float x, float y, string name, int parent = 0)
    {
        int id = world.Create();
        var body = ComponentMeta<PhysicsBody>.GetDefault();
        body.HalfExtents = new(.25f); body.Mass = 2; body.Layer = 1;
        world.Add(id, body);
        world.Add(id, new LocalTransform { Position = new(x, y, 0), Rotation = N.Quaternion.Identity, Scale = 1 });
        world.Add(id, new Name { Value = name });
        if (parent != 0) world.SetParent(id, parent);
        return id;
    }

    /// <summary>A joint component makes its joint by a path, goes with it, and its entity follows the body.</summary>
    [Test]
    public static void ComponentsKeepTheirJoints()
    {
        using var physics = new CollisionWorld();
        var world = Scene(physics, out var systems);
        int frame = Solid(world, 0, 5, "Frame");
        world.Get<PhysicsBody>(frame).Kinematic = true;
        int door = Solid(world, 1, 0, "Door", frame);
        var hinge = ComponentMeta<HingeJoint>.GetDefault();
        hinge.Axis = N.Vector3.UnitZ; hinge.Ends.Anchor = new(-1, 0, 0);
        world.Add(door, hinge);
        int latch = Solid(world, 3, 5, "Latch");
        int point = world.Create();
        world.Add(point, new LocalTransform { Rotation = N.Quaternion.Identity, Scale = 1 });
        world.SetParent(point, latch);
        var rope = ComponentMeta<DistanceJoint>.GetDefault();
        rope.Ends.OtherPath = "/Frame/Door";
        rope.Ends.Other = world.GetById(door);
        world.Add(point, rope);
        Tick(world, systems, 120);
        Check.That(world.Get<JointHandle>(door).IsLive && world.Get<JointHandle>(point).IsLive, "both joints are made");
        Check.Near((world.Get<WorldTransform>(door).Position - new N.Vector3(0, 5, 0)).Length(), 1, .03f, "the door swings about its hinge, and its entity with it");
        Check.That(EntityPath.Find(world, door, "..") == frame && EntityPath.Find(world, frame, "Door") == door && EntityPath.Find(world, point, "/") == latch, "paths");
        world.Remove<HingeJoint>(door);
        Tick(world, systems, 1);
        Check.That(!world.Have<JointHandle>(door), "the joint goes with its component");
        world.Delete(latch);
        Tick(world, systems, 5);
        Check.That(world.Have<BodyRef>(door) && world.Get<BodyRef>(door).IsLive, "and what is left goes on");
    }

    /// <summary>A joint torn apart leaves a mark on its entity and is made again once that is taken off.</summary>
    [Test]
    public static void BrokenJointsAreMarked()
    {
        using var physics = new CollisionWorld();
        var world = Scene(physics, out var systems);
        int hung = Solid(world, 0, 5, "Hung");
        world.Add(hung, new BallJoint { Ends = new() { BreakForce = 5 } });
        Tick(world, systems, 30);
        Check.That(world.Have<JointBroken>(hung) && world.Get<JointBroken>(hung).Force > 5 && !world.Have<JointHandle>(hung), "it broke");
        world.Get<BallJoint>(hung).Ends.BreakForce = 0;
        world.Remove<JointBroken>(hung);
        Tick(world, systems, 1);
        Check.That(world.Get<JointHandle>(hung).IsLive, "it is mended");
    }

    /// <summary>The components are ones a prefab file can hold.</summary>
    [Test]
    public static void ComponentsAreAuthored()
    {
        var catalog = new ComponentCatalog();
        foreach (string name in new[] { "PhysicsBody", "FixedJoint", "BallJoint", "HingeJoint", "SliderJoint", "DistanceJoint", "ConeJoint", "SixAxisJoint", "Drivetrain", "RoadWheel" })
        {
            var type = catalog.Find(name);
            Check.That(type != null, name + " is offered");
            var written = ComponentJson.Write(type.Default());
            var read = ComponentJson.Read(written, type.Default());
            Check.That(System.Text.Json.Nodes.JsonNode.DeepEquals(ComponentJson.Write(read), written), name + " comes back from its JSON");
        }
    }
}
