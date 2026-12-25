using System.Runtime.CompilerServices;
using CodexECS;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;

namespace CodexEngine.Dynamics;

public enum DriveKind : byte
{
    Wheeled,
    /// <summary>Two wheels that keep themselves up by leaning into the turn.</summary>
    Motorcycle,
    /// <summary>A track of wheels on each side, steered by driving one faster than the other.</summary>
    Tracked
}

/// <summary>How a wheel feels for the ground: a ray is cheapest, a ball rides over kerbs, a cylinder is the wheel itself.</summary>
public enum WheelProbe : byte { Ray, Sphere, Cylinder }

[InlineArray(8)]
public struct GearRatios
{
    float first;
}

/// <summary>
/// A vehicle's engine, gears and differentials, on the entity whose body it drives (<see cref="BodyRef"/>); the entities below it
/// with a <see cref="RoadWheel"/> are its wheels. <see cref="DriveSystem"/> reads it when the vehicle is made: take the
/// <see cref="VehicleHandle"/> off to have changed numbers used.
/// </summary>
public struct Drivetrain : IComponent
{
    public DriveKind Kind;
    public WheelProbe Probe;
    [Tooltip("Gears change only when DriverInput.Gear says so")] public bool ManualGears;
    [Tooltip("Throttle against the way it rolls brakes first, then drives that way")] public bool BrakesToReverse;
    [Tooltip("The way it drives, in its own space")] public N.Vector3 Forward;
    [Tooltip("Layers the wheels stand on, a bit each. 0: those the body's layer collides with")] public int Ground;
    [Tooltip("It is held from tipping past this, in degrees; 180: never held"), Range(0, 180)] public float MaxTilt;
    [Tooltip("The engine's most torque, N·m"), Range(0, 1e5f)] public float Torque;
    [Range(0, 5000)] public float IdleRpm;
    [Range(100, 30000)] public float MaxRpm;
    [Tooltip("Shares of the most torque at idle and at the most revs"), Range(0, 1)] public float TorqueAtIdle;
    [Range(0, 1)] public float TorqueAtMax;
    [Tooltip("Where between idle and the most revs the torque is whole"), Range(0, 1)] public float TorquePeak;
    [Tooltip("kg·m² of what spins in the engine"), Range(.01f, 100)] public float EngineInertia;
    [Tooltip("The share of its speed the engine loses in a second"), Range(0, 10)] public float EngineDrag;
    [Tooltip("The forward gears' ratios, the first gear first; 0 ends them")] public GearRatios Gears;
    [Tooltip("The reverse gear's ratio, below 0"), Range(-20, 0)] public float ReverseGear;
    [Tooltip("Seconds without drive while a gear changes"), Range(0, 5)] public float ShiftTime;
    [Tooltip("Seconds before the next change"), Range(0, 5)] public float ShiftPause;
    [Range(0, 30000)] public float ShiftUpRpm;
    [Range(0, 30000)] public float ShiftDownRpm;
    [Range(0, 100)] public float ClutchStrength;
    [Tooltip("The final drive"), Range(.1f, 50)] public float FinalDrive;
    [Tooltip("How many times faster one wheel of an axle may turn than the other before the drive goes over to that; 0: no limit"), Range(0, 20)] public float LimitedSlip;
    [Tooltip("A motorcycle's most lean, in degrees"), Range(0, 80)] public float MaxLean;
    [Tooltip("The spring that leans it, N·m to a radian"), Range(0, 1e6f)] public float LeanSpring;
    [Range(0, 1e6f)] public float LeanDamping;

    static Drivetrain Default
    {
        get
        {
            var d = new Drivetrain
            {
                BrakesToReverse = true, Forward = N.Vector3.UnitZ, MaxTilt = 180, Torque = 500, IdleRpm = 1000, MaxRpm = 6000, TorqueAtIdle = .8f, TorqueAtMax = .8f,
                TorquePeak = .66f, EngineInertia = .5f, EngineDrag = .2f, ReverseGear = -2.9f, ShiftTime = .5f, ShiftPause = .5f, ShiftUpRpm = 4000,
                ShiftDownRpm = 2000, ClutchStrength = 10, FinalDrive = 3.42f, LimitedSlip = 1.4f, MaxLean = 45, LeanSpring = 5000, LeanDamping = 1000
            };
            d.Gears[0] = 2.66f; d.Gears[1] = 1.78f; d.Gears[2] = 1.3f; d.Gears[3] = 1; d.Gears[4] = .74f;
            return d;
        }
    }
}

/// <summary>
/// A wheel of the vehicle above it. Its entity stands where the wheel's middle is with the suspension half pressed, and is
/// moved, steered and turned about its axle as the vehicle drives, so a mesh on it needs nothing more.
/// </summary>
public struct RoadWheel : IComponent
{
    [Tooltip("Wheels of the same number share an axle: a differential, an anti-roll bar")] public byte Axle;
    [Tooltip("The axle's share of the engine's torque; 0 rolls freely. On a tracked vehicle the driven wheel turns its track"), Range(0, 1)] public float Drive;
    [Range(.01f, 10)] public float Radius;
    [Range(.01f, 10)] public float Width;
    [Tooltip("The suspension's length pressed and hanging, in metres"), Range(0, 5)] public float SuspensionMin;
    [Range(0, 5)] public float SuspensionMax;
    [Tooltip("The spring, in Hz: a lorry's 1, a racer's 3"), Range(.1f, 20)] public float Frequency;
    [Range(0, 4)] public float Damping;
    [Tooltip("Degrees it steers either way; 0: does not"), Range(0, 90)] public float MaxSteer;
    [Tooltip("N·m"), Range(0, 1e6f)] public float BrakeTorque;
    [Range(0, 1e6f)] public float HandBrakeTorque;
    [Tooltip("Grip along and across, times an ordinary tyre's"), Range(0, 10)] public float GripAlong;
    [Range(0, 10)] public float GripAcross;
    [Tooltip("kg·m²"), Range(.01f, 1000)] public float Inertia;
    [Tooltip("The spring between the axle's two wheels, N/m"), Range(0, 1e6f)] public float AntiRoll;
    static RoadWheel Default => new()
    {
        Radius = .35f, Width = .22f, SuspensionMin = .3f, SuspensionMax = .5f, Frequency = 1.5f, Damping = .5f, BrakeTorque = 1500,
        GripAlong = 1, GripAcross = 1, Inertia = .9f
    };
}

/// <summary>What the driver does, whoever it is: a player, a computer, a replay.</summary>
[NotAuthored]
public struct DriverInput : IComponent
{
    /// <summary>-1 (back) to 1.</summary>
    public float Throttle;
    /// <summary>-1 (left) to 1 (right).</summary>
    public float Steer;
    /// <summary>0 to 1.</summary>
    public float Brake, HandBrake;
    /// <summary>With <see cref="Drivetrain.ManualGears"/>: -1 reverse, 0 neutral, 1 and up.</summary>
    public int Gear;
}

/// <summary>How a vehicle is going, after every step.</summary>
[NotAuthored]
public struct VehicleMotion : IComponent
{
    /// <summary>Metres a second along the way it faces, below 0 backwards.</summary>
    public float Speed;
    public float Rpm;
    /// <summary>-1 reverse, 0 neutral, 1 and up.</summary>
    public int Gear;
    public bool Shifting;
    /// <summary>Wheels that touch something.</summary>
    public int Grounded;
}

/// <summary>How a wheel is going, after every step: for its sound, its marks and its dust.</summary>
[NotAuthored]
public struct WheelMotion : IComponent
{
    /// <summary>Where it stood in the vehicle's space when the vehicle was first made.</summary>
    public N.Vector3 Rest;
    /// <summary>Its turn there, which the steering and rolling are laid over.</summary>
    public N.Quaternion RestRotation;
    /// <summary>Where it touches and the ground's normal there, in the world. Only while <see cref="Grounded"/>.</summary>
    public N.Vector3 Contact, Normal;
    /// <summary>The suspension's length, the angle it has rolled, its steering in radians, and its speed in radians a second.</summary>
    public float Suspension, Angle, Steer, Spin;
    /// <summary>The tyre's sliding: along, as a share of its speed, and across, in degrees. 0 on a track.</summary>
    public float SlipAlong, SlipAcross;
    public bool Grounded;
}

/// <summary>The vehicle <see cref="DriveSystem"/> made for a <see cref="Drivetrain"/>. Taken off, it is made again.</summary>
public struct VehicleHandle : IComponent
{
    public PhysicsVehicle Vehicle;
    internal Entity[] Wheels;
    static void Cleanup(ref VehicleHandle h) { h.Vehicle?.Dispose(); h = default; }
}

/// <summary>
/// Makes the vehicles of <see cref="Drivetrain"/>s whose entities have a body and wheels, and hands them their
/// <see cref="DriverInput"/>. List it after PhysicsBodySystem and before PhysicsStepSystem.
/// </summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class DriveSystem : EcsSystem
{
    readonly CollisionWorld physics;
    readonly EcsFilter waiting, driven;
    readonly ComponentsPool<VehicleHandle> handles;
    readonly ComponentsPool<DriverInput> inputs;
    readonly List<int> ids = new();
    readonly List<Entity> wheels = new();
    readonly List<VehicleWheel> settings = new();

    public DriveSystem(EcsWorld world)
    {
        physics = world.Service<CollisionWorld>();
        waiting = world.Filter().With<Drivetrain>().With<BodyRef>().Without<VehicleHandle>().Build();
        driven = world.Filter().With<VehicleHandle>().Build();
        handles = world.GetComponentsPool<VehicleHandle>();
        inputs = world.GetComponentsPool<DriverInput>();
    }

    public override void Tick(EcsWorld world)
    {
        ids.Clear();
        foreach (int id in driven)
            if (!handles[id].Vehicle.IsLive || !world.Have<Drivetrain>(id)) ids.Add(id);
        foreach (int id in ids) world.Remove<VehicleHandle>(id);
        ids.Clear();
        foreach (int id in waiting) if (world.Get<BodyRef>(id).IsLive) ids.Add(id);
        foreach (int id in ids) Make(world, id);
        foreach (int id in driven)
        {
            if (inputs.Has(id)) { ref readonly var i = ref inputs[id]; handles[id].Vehicle.Drive(i.Throttle, i.Steer, i.Brake, i.HandBrake, i.Gear); }
            else handles[id].Vehicle.Drive(0, 0, 0, 0, 0);
        }
    }

    void Make(EcsWorld world, int id)
    {
        wheels.Clear(); settings.Clear();
        Transforms.Refresh(world, id);
        var body = world.Get<WorldTransform>(id);
        var back = N.Quaternion.Conjugate(body.Rotation);
        foreach (int w in world.DescendantsOf(id)) if (world.Have<RoadWheel>(w)) wheels.Add(world.GetById(w));
        if (wheels.Count == 0) return;
        foreach (var wheel in wheels)
        {
            int w = wheel.Slot();
            if (!world.Have<WheelMotion>(w))
            {
                Transforms.Refresh(world, w);
                ref readonly var place = ref world.Get<WorldTransform>(w);
                var rest = N.Vector3.Transform(place.Position - body.Position, back);
                var turn = N.Quaternion.Normalize(back * place.Rotation);
                world.Add(w, new WheelMotion { Rest = rest, RestRotation = turn });
            }
            settings.Add(new() { Position = world.Get<WheelMotion>(w).Rest, Wheel = world.Get<RoadWheel>(w) });
        }
        var made = physics.CreateVehicle(world.Get<BodyRef>(id).Body, in world.Get<Drivetrain>(id), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(settings));
        world.Add(id, new VehicleHandle { Vehicle = made, Wheels = wheels.ToArray() });
        world.TryAdd<VehicleMotion>(id);
    }
}

/// <summary>After a step: writes the <see cref="VehicleMotion"/>s and <see cref="WheelMotion"/>s and moves the wheels' entities.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class DriveReadSystem : EcsSystem
{
    readonly EcsFilter driven;
    readonly ComponentsPool<VehicleHandle> handles;

    public DriveReadSystem(EcsWorld world)
    {
        driven = world.Filter().With<VehicleHandle>().With<VehicleMotion>().Build();
        handles = world.GetComponentsPool<VehicleHandle>();
        Order().Needs<PhysicsStepped>();
    }

    public override void Tick(EcsWorld world)
    {
        foreach (int id in driven)
        {
            ref readonly var handle = ref handles[id];
            var vehicle = handle.Vehicle;
            if (!vehicle.IsLive) continue;
            ref var motion = ref world.Get<VehicleMotion>(id);
            vehicle.Read(ref motion);
            var node = vehicle.Body.Collider.transform;
            var body = new WorldTransform { Position = node.position.ToNumerics(), Rotation = node.rotation.ToNumerics(), Scale = 1 };
            for (int i = 0; i < handle.Wheels.Length; i++)
            {
                if (!world.IsEntityValid(handle.Wheels[i])) continue;
                int w = handle.Wheels[i].Slot();
                if (!world.Have<WheelMotion>(w)) continue;
                ref var wheel = ref world.Get<WheelMotion>(w);
                float was = wheel.Angle, length = wheel.Suspension, steer = wheel.Steer;
                vehicle.ReadWheel(i, ref wheel);
                if (wheel.Grounded) motion.Grounded++;
                if (was == wheel.Angle && length == wheel.Suspension && steer == wheel.Steer || !world.Have<LocalTransform>(w) || !world.Have<WorldTransform>(w)) continue;
                vehicle.PlaceOf(i, in wheel, out var at, out var turn);
                // (the wheel may hang under a part of the vehicle: its place there is what differs from the body's)
                int parent = world.ParentOf(w);
                var there = Transforms.Compose(in body, new LocalTransform { Position = at, Rotation = turn, Scale = world.Get<WorldTransform>(w).Scale });
                var above = Below(world, parent, id, in body);
                world.Get<LocalTransform>(w) = Transforms.Relative(in above, in there);
                Transforms.Touch(world, w);
            }
        }
    }

    /// <summary>Where a part of the vehicle is after the step: its own <see cref="WorldTransform"/> is of before it until <see cref="TransformSystem"/> ticks.</summary>
    static WorldTransform Below(EcsWorld world, int part, int vehicle, in WorldTransform body)
    {
        if (part == vehicle || part == 0) return body with { Scale = world.Get<WorldTransform>(vehicle).Scale };
        if (!world.Have<LocalTransform>(part)) return world.Get<WorldTransform>(part);
        var above = Below(world, world.ParentOf(part), vehicle, in body);
        return Transforms.Compose(in above, in world.Get<LocalTransform>(part));
    }
}
