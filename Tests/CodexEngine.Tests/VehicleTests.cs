using CodexECS;
using CodexEngine.Dynamics;
using CodexEngine.Runtime;
using N = System.Numerics;
using V = CodexEngine.Runtime.Vector3;

namespace CodexEngine.Tests;

/// <summary>The engine's vehicle on a flat floor.</summary>
static class VehicleTests
{
    static PhysicsVehicle Build(CollisionWorld world, DriveKind kind, bool manual = false)
    {
        var floor = world.CreateNode("floor");
        floor.layer = 1;
        floor.AddBox(new V(400, 1, 400));
        floor.position = new V(0, -.5f, 0);
        var body = world.CreateDynamicBody(CollisionShape.Box(new V(.9f, .3f, 2)), new V(0, 1, 0), CodexEngine.Runtime.Quaternion.identity, 1200, 2, V.zero);
        var drive = ComponentMeta<Drivetrain>.GetDefault();
        drive.Kind = kind; drive.ManualGears = manual;
        var wheels = new List<VehicleWheel>();
        for (int axle = 0; axle < 2; axle++)
            for (int side = -1; side <= 1; side += 2)
            {
                var wheel = ComponentMeta<RoadWheel>.GetDefault();
                wheel.Axle = (byte)axle; wheel.Drive = axle; wheel.MaxSteer = axle == 0 ? 35 : 0; wheel.HandBrakeTorque = axle == 1 ? 4000 : 0;
                wheels.Add(new() { Position = new(side * .8f, -.4f, axle == 0 ? 1.4f : -1.4f), Wheel = wheel });
            }
        return world.CreateVehicle(body, in drive, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(wheels));
    }

    static void Run(CollisionWorld world, PhysicsVehicle car, int steps, float throttle, float steer = 0, float brake = 0)
    {
        for (int i = 0; i < steps; i++) { car.Drive(throttle, steer, brake, 0); world.Step(1 / 60f); }
    }

    /// <summary>It stands on its wheels, drives the way it faces, turns right to the right and stops.</summary>
    [Test]
    public static void ACarDrives()
    {
        using var world = new CollisionWorld(new CollisionLayerPair(1, 2));
        var car = Build(world, DriveKind.Wheeled);
        Run(world, car, 120, 0);
        Check.That(car.Motion.Grounded == 4, "it stands on four wheels");
        Run(world, car, 180, 1);
        float fast = car.Motion.Speed;
        Check.That(fast > 4 && car.Body.Collider.transform.position.z > 3, $"it drives forward ({fast} m/s)");
        float was = car.Body.Collider.transform.position.x;
        Run(world, car, 90, .3f, 1);
        // (right of +z with y up is -x)
        Check.That(car.Body.Collider.transform.position.x < was - .5f, "it turns to the right");
        Run(world, car, 240, 0, 0, 1);
        Check.Near(car.Motion.Speed, 0, .2f, "it stops");
    }

    /// <summary>The same input gives the same places.</summary>
    [Test]
    public static void DrivingIsRepeatable()
    {
        static V Go()
        {
            using var world = new CollisionWorld(new CollisionLayerPair(1, 2));
            var car = Build(world, DriveKind.Wheeled);
            Run(world, car, 60, 0); Run(world, car, 120, 1, .4f); Run(world, car, 60, -1);
            return car.Body.Collider.transform.position;
        }
        V a = Go(), b = Go();
        Check.That(a.x == b.x && a.y == b.y && a.z == b.z, $"{a} and {b}");
    }

    [Test]
    public static void ATankDrives()
    {
        using var world = new CollisionWorld(new CollisionLayerPair(1, 2));
        var tank = Build(world, DriveKind.Tracked);
        Run(world, tank, 60, 0);
        Run(world, tank, 180, 1);
        Check.That(tank.Motion.Speed > 1, "it drives forward");
    }

    /// <summary>Two wheels stay up at speed, whatever feels for the road, and lean to where they turn.</summary>
    [Test]
    public static void AMotorcycleDrives()
    {
        foreach (var probe in new[] { WheelProbe.Ray, WheelProbe.Sphere, WheelProbe.Cylinder })
        {
            using var world = new CollisionWorld(new CollisionLayerPair(1, 2));
            var floor = world.CreateNode("floor");
            floor.layer = 1;
            floor.AddBox(new V(400, 1, 400));
            floor.position = new V(0, -.5f, 0);
            var body = world.CreateDynamicBody(CollisionShape.Box(new V(.2f, .3f, .8f)), new V(0, .9f, 0), CodexEngine.Runtime.Quaternion.identity, 240, 2, V.zero);
            var drive = ComponentMeta<Drivetrain>.GetDefault();
            drive.Kind = DriveKind.Motorcycle; drive.Probe = probe; drive.Torque = 150; drive.LeanSpring = 4000; drive.LeanDamping = 400;
            var wheels = new VehicleWheel[2];
            for (int i = 0; i < 2; i++)
            {
                var wheel = ComponentMeta<RoadWheel>.GetDefault();
                wheel.Axle = (byte)i; wheel.Drive = i; wheel.MaxSteer = i == 0 ? 30 : 0; wheel.Width = .08f;
                wheels[i] = new() { Position = new(0, -.2f, i == 0 ? .75f : -.75f), Wheel = wheel };
            }
            var cycle = world.CreateVehicle(body, in drive, wheels);
            Run(world, cycle, 180, 1);
            Check.That(cycle.Motion.Speed > 4, $"{probe}: it drives ({cycle.Motion.Speed} m/s)");
            Check.That(cycle.Motion.Rpm > drive.IdleRpm && cycle.Motion.Gear > 0, $"{probe}: in gear");
            Check.That((cycle.Body.Collider.transform.rotation * new V(0, 1, 0)).y > .9f, $"{probe}: upright");
            Run(world, cycle, 30, .3f, 1);
            // (right of +z with y up is -x)
            Check.That((cycle.Body.Collider.transform.rotation * new V(0, 1, 0)).x < -.1f, $"{probe}: it leans to the right");
        }
    }

    /// <summary>With gears by hand it stays in the one the driver asks for.</summary>
    [Test]
    public static void GearsChangeByHand()
    {
        using var world = new CollisionWorld(new CollisionLayerPair(1, 2));
        var car = Build(world, DriveKind.Wheeled, manual: true);
        Run(world, car, 60, 0);
        for (int i = 0; i < 120; i++) { car.Drive(1, 0, 0, 0, 2); world.Step(1 / 60f); }
        Check.That(car.Motion.Gear == 2, $"the second gear ({car.Motion.Gear})");
        Check.That(car.Motion.Speed > 1, "drives");
        car.Drive(0, 0, 0, 0, 99);
        Check.That(car.Motion.Gear is > 2 and < 9, "past the last is the last");
    }

    /// <summary>A vehicle goes with its body.</summary>
    [Test]
    public static void VehiclesGoWithTheirBodies()
    {
        using var world = new CollisionWorld(new CollisionLayerPair(1, 2));
        var car = Build(world, DriveKind.Wheeled);
        car.Body.Dispose();
        Check.That(!car.IsLive, "it is gone");
        world.Step(1 / 60f);
    }
}
