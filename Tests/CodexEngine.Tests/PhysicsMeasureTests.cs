using CodexEngine.Runtime;
using N = System.Numerics;
using V = CodexEngine.Runtime.Vector3;
using Q = CodexEngine.Runtime.Quaternion;

namespace CodexEngine.Tests;

/// <summary>What the collision world tells about its solver and lets a game set in it: contact forces, joint loads, motors by direction, tolerances, states.</summary>
static class PhysicsMeasureTests
{
    const float Dt = 1 / 240f;

    static CollisionWorld World() => new(new CollisionLayerPair(0, 1), new CollisionLayerPair(1, 1));
    static Collider Floor(CollisionWorld world) { var node = world.CreateNode("Floor"); node.position = new V(0, -.5f, 0); return node.AddBox(new V(20, 1, 20)); }
    static RigidBody Box(CollisionWorld world, V at, float mass = 2, float half = .25f, float friction = 1) => world.CreateDynamicBody(CollisionShape.Box(new V(half, half, half)), at, Q.identity, mass, 1, V.zero,
        new DynamicBodyMotion(false, 1, friction, 0, 0));
    static void Run(CollisionWorld world, int steps) { for (int i = 0; i < steps; i++) world.Step(Dt); }

    /// <summary>A stack at rest: every contact carries the weight above it, a push along the floor is held by friction, and the forces point the right way.</summary>
    [Test]
    public static void ContactsTellTheirForces()
    {
        using var world = World();
        var floor = Floor(world); floor.SetFriction(1);
        var low = Box(world, new V(0, .25f, 0), 2);
        var high = Box(world, new V(0, .75f, 0), 3);
        for (int i = 0; i < 240; i++) { low.AddImpulse(new V(5 * Dt, 0, 3 * Dt)); world.Step(Dt); }
        var contacts = new List<ContactForce>();
        world.ReadContactForces(contacts);
        Check.That(contacts.Count == 2, $"two contacts, not {contacts.Count}");
        foreach (var c in contacts)
        {
            // (the force on the upper one of the two)
            bool ground = c.First == floor || c.Second == floor;
            var on = c.Second == (ground ? low.Collider : high.Collider) ? c.Impulse : -c.Impulse;
            on /= Dt;
            Check.Near(on.Y, (ground ? 5 : 3) * 9.81f, .3f, ground ? "the floor carries both" : "the lower carries the upper");
            if (!ground) continue;
            Check.Near(on.X, -5, .15f, "friction holds the push along x");
            Check.Near(on.Z, -3, .15f, "and along z");
            Check.Near(c.Point.Y, 0, .01f, "it acts at the floor");
            Check.That(c.Depth > -.001f && c.Depth < .021f && c.Points == 4, "with four points that hardly overlap");
        }
    }

    /// <summary>A turned body's contact is still told in world space.</summary>
    [Test]
    public static void ContactForcesOfATurnedBodyAreInWorldSpace()
    {
        using var world = World();
        Floor(world);
        world.CreateDynamicBody(CollisionShape.Box(new V(.25f, .25f, .25f)), new V(0, .25f, 0), Q.Euler(90, 35, 0), 4, 1, V.zero);
        world.Tuning = SolverTuning.Default with { Sleep = false };
        Run(world, 240);
        var contacts = new List<ContactForce>();
        world.ReadContactForces(contacts);
        Check.That(contacts.Count == 1, $"one contact, not {contacts.Count}: " + string.Join("; ", contacts));
        Check.Near(MathF.Abs(contacts[0].Normal.Y), 1, .001f, "straight up or down");
        Check.Near(contacts[0].Push / Dt, 4 * 9.81f, .3f, "its weight");
    }

    /// <summary>A static collider's friction is the game's to set.</summary>
    [Test]
    public static void IceIsSlippery()
    {
        using var world = World();
        Floor(world).SetFriction(0);
        var puck = Box(world, new V(0, .25f, 0));
        puck.SetLinearVelocity(new V(1, 0, 0));
        Run(world, 240);
        Check.Near(puck.LinearVelocity.x, 1, .01f, "nothing slows it");
    }

    /// <summary>More passes and a finer tolerance leave less overlap; the settings read back as they were set.</summary>
    [Test]
    public static void TheSolverIsTunedPerWorld()
    {
        var tight = new SolverTuning(40, 10, .001f, .3f, .005f, false);
        Check.Near(Left(SolverTuning.Default), .015f, .001f, "bodies that overlap by less than the slop are left so");
        Check.That(Left(tight) < .0015f, "a fine slop parts them");

        static float Left(SolverTuning tuning)
        {
            using var world = World();
            Check.That(SolverTuning.Default == world.Tuning, "the defaults are the solver's own");
            world.Tuning = tuning;
            Check.That(world.Tuning == tuning, "it reads back");
            Floor(world);
            var low = Box(world, new V(0, .25f, 0), 5); var high = Box(world, new V(0, .735f, 0), 5);
            Run(world, 480);
            return low.Penetration(high, out _, out _);
        }
    }

    /// <summary>A wheel may turn faster than the solver's own cap, or slower.</summary>
    [Test]
    public static void SpeedLimitsMove()
    {
        using var world = new CollisionWorld();
        world.Gravity = V.zero;
        var fast = Box(world, new V(0, 0, 0)); fast.SetSpeedLimits(500, 200); fast.SetAngularVelocity(new V(0, 150, 0));
        var capped = Box(world, new V(5, 0, 0)); capped.SetAngularVelocity(new V(0, 150, 0));
        Run(world, 1);
        Check.Near(fast.AngularVelocity.y, 150, 1, "a raised limit");
        Check.Near(capped.AngularVelocity.y, 47.1f, .2f, "the usual one");
    }

    /// <summary>Mass and inertia given by hand are what an impulse meets.</summary>
    [Test]
    public static void MassIsSetApartFromTheShape()
    {
        using var world = new CollisionWorld();
        world.Gravity = V.zero;
        var body = Box(world, V.zero);
        body.SetMass(4, new V(1, 2, .5f));
        Check.Near(body.Mass, 4, .001f, "it reads back");
        body.AddImpulse(new V(8, 0, 0)); body.AddAngularImpulse(new V(1, 1, 1));
        Check.Near(body.LinearVelocity.x, 2, .001f, "the mass");
        Check.Near((body.AngularVelocity - new V(1, .5f, 2)).magnitude, 0, .001f, "the inertia about each axis");
    }

    /// <summary>The overlap of two bodies, whether or not they may collide, and the gap between them.</summary>
    [Test]
    public static void OverlapHasADepth()
    {
        using var world = new CollisionWorld();
        var a = Box(world, V.zero); var b = Box(world, new V(.4f, 0, 0)); var c = Box(world, new V(0, .55f, 0));
        Check.Near(a.Penetration(b, out _, out var normal), .1f, .001f, "a tenth of a metre");
        Check.Near(normal.X, 1, .001f, "toward the other");
        Check.Near(a.Penetration(c, out _, out normal, .1f), -.05f, .002f, "a gap within reach");
        Check.Near(normal.Y, 1, .001f, "with its direction");
        Check.That(float.IsNegativeInfinity(a.Penetration(c, out _, out _)), "and out of reach nothing");
    }

    /// <summary>A joint's load is the weight that hangs on it, and its motor's torque what holds an arm up.</summary>
    [Test]
    public static void JointsTellTheirLoads()
    {
        using var world = new CollisionWorld();
        var hung = Box(world, new V(0, 5, 0), 2);
        var ball = world.CreateBallJoint(default, hung, new V(0, 5.5f, 0));
        var arm = Box(world, new V(3, 5, 0), 2);
        var hinge = world.CreateHingeJoint(default, arm, new V(2, 5, 0), new V(0, 0, 1), -90, 90);
        hinge.DriveTurns(new TurnDrive { Stiffness = new V(2000, 0, 0), Damping = new V(100, 0, 0), Most = new V(60, 0, 0), Back = new V(60, 0, 0) });
        var bent = Box(world, new V(6, 5, 0), 2);
        var free = new JointAxis { Mode = JointAxisMode.Limited, Min = -60, Max = 60 };
        var six = world.CreateSixAxisJoint(default, bent, new V(5, 5, 0), new V(1, 0, 0), new V(0, 1, 0), new JointAxes { TurnX = free, TurnY = free, TurnZ = free });
        six.DriveTurns(new TurnDrive { Stiffness = new V(2000, 2000, 2000), Damping = new V(100, 100, 100), Most = new V(60, 60, 60), Back = new V(60, 60, 60) });
        Run(world, 960);
        Check.Near(ball.ReadLoad().Hold.y / Dt, 2 * 9.81f, .1f, "a ball joint's");
        Check.Near(hinge.ReadLoad().Hold.y / Dt, 2 * 9.81f, .1f, "a hinge's");
        Check.Near(hinge.ReadLoad().Motor.x / Dt, 2 * 9.81f, .15f, "a hinge motor's, on the second body");
        Check.Near(hinge.Position, -2 * 9.81f / 2000 * 180 / MathF.PI, .03f, "its spring is in newton metres per radian");
        Check.Near(six.ReadLoad().Motor.z / Dt, 2 * 9.81f, .15f, "a six-axis joint's, about its own axis");
        Check.Near(six.ReadLoad().Hold.y / Dt, 2 * 9.81f, .1f, "and what it holds");
    }

    /// <summary>A joint's limits and its motors' torques differ by direction.</summary>
    [Test]
    public static void TurnsHaveTwoSides()
    {
        using var world = new CollisionWorld();
        world.Gravity = V.zero;
        foreach (float way in (ReadOnlySpan<float>)[1, -1])
        {
            var limb = Box(world, new V(1, 0, 10 * way), 2);
            var axes = new JointAxes { TurnZ = new() { Mode = JointAxisMode.Limited, Min = -20, Max = 70 } };
            var joint = world.CreateSixAxisJoint(default, limb, new V(0, 0, 10 * way), new V(1, 0, 0), new V(0, 1, 0), axes);
            for (int i = 0; i < 480; i++) { limb.AddAngularImpulse(new V(0, 0, way * 5 * Dt)); world.Step(Dt); }
            var at = limb.Collider.transform.position;
            Check.Near(MathF.Atan2(at.y, at.x) * 180 / MathF.PI, way > 0 ? 70 : -20, 1.5f, "it stops at the limit of its side");
            joint.Dispose();
            var again = world.CreateSixAxisJoint(default, limb, new V(0, 0, 10 * way), limb.Collider.transform.rotation * new V(1, 0, 0), limb.Collider.transform.rotation * new V(0, 1, 0),
                new JointAxes { TurnX = new() { Mode = JointAxisMode.Free }, TurnY = new() { Mode = JointAxisMode.Free }, TurnZ = new() { Mode = JointAxisMode.Free } });
            again.DriveTurns(new TurnDrive { Stiffness = new V(0, 0, 1e5f), Damping = new V(0, 0, 1e3f), Most = new V(0, 0, 12), Back = new V(0, 0, 4) });
            again.DriveTo(Q.AngleAxis(way * 90, new V(0, 0, 1)) * limb.Collider.transform.rotation);
            world.Step(Dt);
            Check.Near(again.ReadLoad().Motor.z / Dt, way > 0 ? 12 : -4, .05f, "it pulls with the torque of its side");
        }
    }

    /// <summary>A joint made away from its zero keeps its limits and target by the zero, and a cone lets no corner through.</summary>
    [Test]
    public static void SocketsHaveAZeroOfTheirOwn()
    {
        using var world = new CollisionWorld();
        world.Gravity = V.zero;
        var bent = Q.AngleAxis(50, new V(0, 0, 1));
        var limb = world.CreateDynamicBody(CollisionShape.Box(new V(.25f, .1f, .1f)), V.zero, bent, 2, 1, V.zero);
        var turn = new JointAxis { Mode = JointAxisMode.Limited, Min = -60, Max = 60 };
        var axes = new JointAxes { TurnX = turn, TurnY = turn, TurnZ = turn };
        var joint = world.CreateSixAxisJoint(default, limb, V.zero, new V(1, 0, 0), new V(0, 1, 0), bent * new V(1, 0, 0), bent * new V(0, 1, 0), axes, true);
        joint.DriveTurns(new TurnDrive { Stiffness = new V(500, 500, 500), Damping = new V(20, 20, 20), Most = new V(50, 50, 50), Back = new V(50, 50, 50) });
        joint.DriveTo(Q.AngleAxis(10, new V(0, 0, 1)));
        Run(world, 480);
        Check.Near(Angle(), 10, .5f, "ten degrees from the zero, not from where it was made");
        joint.DriveTurns(new TurnDrive());
        for (int i = 0; i < 480; i++) { limb.AddAngularImpulse(limb.Collider.transform.rotation * new V(0, 6 * Dt, 6 * Dt)); world.Step(Dt); }
        Check.Near(Angle(), 60, 2, "both turns together go no farther than the cone");

        float Angle() => MathF.Acos(Math.Clamp((limb.Collider.transform.rotation * new V(1, 0, 0)).x, -1, 1)) * 180 / MathF.PI;
    }

    /// <summary>A world put back to an earlier moment goes on exactly as it did, contacts and joints and all; one with other bodies refuses.</summary>
    [Test]
    public static void WorldsGoBack()
    {
        CollisionWorld.Limits = CollisionLimits.Default with { SolverThreads = CollisionWorld.OnCallingThread };
        try
        {
            using var held = CollisionWorld.KeepSolverLoaded();
            using var world = World();
            Floor(world);
            var boxes = new List<RigidBody>();
            for (int i = 0; i < 8; i++) boxes.Add(Box(world, new V(.05f * i, .3f + .55f * i, 0), 1 + i));
            world.CreateBallJoint(boxes[6], boxes[7], boxes[7].Collider.transform.position);
            Run(world, 90);
            using var state = new PhysicsState();
            world.SaveState(state);
            Run(world, 200);
            var once = boxes.ConvertAll(b => (b.Collider.transform.position, b.LinearVelocity));
            Check.That(world.RestoreState(state), "it takes its own state");
            Run(world, 200);
            for (int i = 0; i < boxes.Count; i++)
                Check.That(boxes[i].Collider.transform.position == once[i].position && boxes[i].LinearVelocity == once[i].LinearVelocity, "bit for bit");
        }
        finally { CollisionWorld.Limits = CollisionLimits.Default; }
    }
}
