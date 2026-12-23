using CodexECS;
using CodexEngine.Dynamics;
using CodexEngine.Runtime;
using N = System.Numerics;
using V = CodexEngine.Runtime.Vector3;

namespace CodexEngine.Tests;

/// <summary>The engine's vehicle on a flat floor.</summary>
static class VehicleTests
{
    static PhysicsVehicle Build(CollisionWorld world, DriveKind kind)
    {
        var floor = world.CreateNode("floor");
        floor.layer = 1;
        floor.AddBox(new V(400, 1, 400));
        floor.position = new V(0, -.5f, 0);
        var body = world.CreateDynamicBody(CollisionShape.Box(new V(.9f, .3f, 2)), new V(0, 1, 0), CodexEngine.Runtime.Quaternion.identity, 1200, 2, V.zero);
        var drive = ComponentMeta<Drivetrain>.GetDefault();
        drive.Kind = kind;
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
