using System;
using System.Collections.Generic;
using Brutal.JoltApi;
using Brutal.Numerics;
using CodexEngine.Dynamics;
using N = System.Numerics;

namespace CodexEngine.Runtime;

/// <summary>A wheel and where its middle is in the body's space with the suspension half pressed.</summary>
public struct VehicleWheel
{
    public N.Vector3 Position;
    public RoadWheel Wheel;
}

/// <summary>
/// The solver's vehicle on one body: wheels on springs, an engine, a clutch, gears and differentials, worked out inside every
/// step, so it is as repeatable as the bodies are. It goes with its body. <see cref="CollisionWorld.CreateVehicle"/>.
/// </summary>
public sealed class PhysicsVehicle : IDisposable
{
    private readonly CollisionWorld world;
    private VehicleConstraint constraint;
    private readonly DriveKind kind;
    private readonly bool brakesToReverse, manual;
    private readonly VehicleWheel[] wheels;
    private readonly N.Vector3 forward, axle;
    private float direction = 1;
    private bool disposed;

    public RigidBody Body { get; }
    internal uint BodyId => Body.Id;
    public bool IsLive => !disposed;
    public int WheelCount => wheels.Length;

    internal PhysicsVehicle(CollisionWorld world, RigidBody body, VehicleConstraint constraint, in Drivetrain drive, VehicleWheel[] wheels)
    {
        this.world = world; Body = body; this.constraint = constraint; this.wheels = wheels;
        kind = drive.Kind; brakesToReverse = drive.BrakesToReverse; manual = drive.ManualGears;
        forward = N.Vector3.Normalize(drive.Forward);
        axle = N.Vector3.Cross(N.Vector3.UnitY, forward);
    }

    internal VehicleConstraint Constraint => constraint;

    private float SpeedAlong()
    {
        var facing = N.Vector3.Transform(forward, Body.Collider.transform.rotation.ToNumerics());
        return N.Vector3.Dot(Body.LinearVelocity.ToNumerics(), facing);
    }

    /// <summary>What the driver does until told otherwise: as <see cref="DriverInput"/> has it. Wakes the vehicle when it is anything.</summary>
    public void Drive(float throttle, float steer, float brake, float handBrake, int gear = 0)
    {
        if (disposed) return;
        throttle = Math.Clamp(throttle, -1, 1); steer = Math.Clamp(steer, -1, 1);
        brake = Math.Clamp(brake, 0, 1); handBrake = Math.Clamp(handBrake, 0, 1);
        if (throttle != 0 || steer != 0 || brake != 0 || handBrake != 0) world.Bodies.ActivateBody(BodyId);
        if (brakesToReverse && throttle != 0 && !manual)
        {
            if (throttle * direction < 0)
            {
                float speed = SpeedAlong();
                if (throttle > 0 && speed < -.1f || throttle < 0 && speed > .1f) { throttle = 0; brake = 1; }
                else direction = MathF.Sign(throttle);
            }
        }
        var controller = constraint.GetController();
        switch (kind)
        {
            case DriveKind.Tracked:
                var tracks = controller.AsTrackedVehicleController();
                // The inner track slows to a standstill; without throttle they turn against each other, on the spot.
                float left = 1, right = 1;
                if (steer != 0)
                {
                    if (throttle == 0 && brake == 0 && MathF.Abs(SpeedAlong()) < 1) { throttle = MathF.Abs(steer); (left, right) = steer > 0 ? (1, -1) : (-1, 1); }
                    else if (steer > 0) right = Math.Max(.05f, 1 - steer); else left = Math.Max(.05f, 1 + steer);
                }
                tracks.SetDriverInput(throttle, left, right, Math.Max(brake, handBrake));
                if (manual) Shift(tracks.GetTransmission(), gear);
                break;
            case DriveKind.Motorcycle:
                var cycle = controller.AsMotorcycleController();
                cycle.SetDriverInput(throttle, steer, brake, handBrake);
                if (manual) Shift(cycle.GetTransmission(), gear);
                break;
            default:
                var car = controller.AsWheeledVehicleController();
                car.SetDriverInput(throttle, steer, brake, handBrake);
                if (manual) Shift(car.GetTransmission(), gear);
                break;
        }
    }

    private static void Shift(VehicleTransmission box, int gear)
    {
        gear = Math.Clamp(gear, -1, box.GetGearRatios().Length);
        if (box.GetCurrentGear() != gear) box.Set(gear, gear == 0 ? 0 : 1);
    }

    internal void Read(ref VehicleMotion to)
    {
        var controller = constraint.GetController();
        var (engine, box) = kind switch
        {
            DriveKind.Tracked => (controller.AsTrackedVehicleController().GetEngine(), controller.AsTrackedVehicleController().GetTransmission()),
            DriveKind.Motorcycle => (controller.AsMotorcycleController().GetEngine(), controller.AsMotorcycleController().GetTransmission()),
            _ => (controller.AsWheeledVehicleController().GetEngine(), controller.AsWheeledVehicleController().GetTransmission())
        };
        to.Speed = SpeedAlong();
        to.Rpm = engine.GetCurrentRPM();
        to.Gear = box.GetCurrentGear();
        to.Shifting = box.IsSwitchingGear();
        to.Grounded = 0;
    }

    /// <summary>How the vehicle is going, as the last step left it.</summary>
    public VehicleMotion Motion
    {
        get
        {
            var motion = default(VehicleMotion);
            if (disposed) return motion;
            Read(ref motion);
            for (uint i = 0; i < wheels.Length; i++) if (constraint.GetWheel(i).HasContact()) motion.Grounded++;
            return motion;
        }
    }

    /// <summary>How a wheel is going; <see cref="WheelMotion.Rest"/> and its rotation are left as they are.</summary>
    public void ReadWheel(int index, ref WheelMotion to)
    {
        if (disposed) return;
        var wheel = constraint.GetWheel((uint)index);
        to.Suspension = wheel.GetSuspensionLength();
        to.Angle = wheel.GetRotationAngle();
        to.Steer = wheel.GetSteerAngle();
        to.Spin = wheel.GetAngularVelocity();
        to.Grounded = wheel.HasContact();
        if (to.Grounded)
        {
            to.Contact = CollisionWorld.Managed(wheel.GetContactPosition()).ToNumerics();
            to.Normal = CollisionWorld.Managed(wheel.GetContactNormal()).ToNumerics();
        }
        if (kind == DriveKind.Tracked) return;
        // (a wheel of a wheeled vehicle is this kind of wheel: the same object under its own type)
        var tyre = new WheelWV { Pointer = new WheelWV.Handle(wheel.Pointer.Value) };
        to.SlipAlong = tyre.GetLongitudinalSlip();
        to.SlipAcross = tyre.GetLateralSlip() * Mathf.Rad2Deg;
    }

    /// <summary>Where a wheel that goes so is in the body's space, steered and rolled.</summary>
    public void PlaceOf(int index, in WheelMotion wheel, out N.Vector3 position, out N.Quaternion rotation)
    {
        ref readonly var w = ref wheels[index];
        float half = (w.Wheel.SuspensionMin + w.Wheel.SuspensionMax) * .5f;
        position = w.Position + new N.Vector3(0, half - wheel.Suspension, 0);
        var steer = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, wheel.Steer);
        var roll = N.Quaternion.CreateFromAxisAngle(axle, wheel.Angle);
        rotation = N.Quaternion.Normalize(steer * roll * (wheel.RestRotation == default ? N.Quaternion.Identity : wheel.RestRotation));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        world.RemoveVehicle(this);
        constraint.Dispose();
        constraint = default;
    }
}

public partial class CollisionWorld
{
    private readonly List<PhysicsVehicle> vehicles = new();

    /// <summary>
    /// Makes a dynamic body a vehicle. Wheels with the same <see cref="RoadWheel.Axle"/> are a pair; a tracked vehicle's
    /// wheels are sorted to its two tracks by the side they are on.
    /// </summary>
    public PhysicsVehicle CreateVehicle(RigidBody body, in Drivetrain drive, ReadOnlySpan<VehicleWheel> wheels)
    {
        if (body.World != this || !body.InWorld) throw new ArgumentException("The body is not in this collision world.");
        if (wheels.Length == 0) throw new ArgumentException("A vehicle has wheels.");
        var forward = drive.Forward.LengthSquared() > 1e-6f ? N.Vector3.Normalize(drive.Forward with { Y = 0 }) : N.Vector3.UnitZ;
        var right = N.Vector3.Cross(forward, N.Vector3.UnitY);
        var native = new WheelSettings[wheels.Length];
        for (int i = 0; i < wheels.Length; i++) native[i] = WheelOf(in wheels[i], drive.Kind == DriveKind.Tracked, forward);

        using var settings = VehicleConstraintSettings.Create();
        settings.SetUp(new float3(0, 1, 0));
        settings.SetForward(Native(Vector3.FromNumerics(forward)));
        settings.SetMaxPitchRollAngle(Math.Clamp(drive.MaxTilt, 0, 180) * Mathf.Deg2Rad);
        settings.SetWheels(native);
        settings.SetAntiRollBars(AntiRollBars(wheels, right));
        VehicleControllerSettings controller = drive.Kind switch
        {
            DriveKind.Tracked => Tracked(in drive, wheels, right),
            DriveKind.Motorcycle => Cycle(in drive, wheels, right),
            _ => Car(in drive, wheels, right)
        };
        settings.SetController(controller);
        controller.Dispose();

        var constraint = VehicleConstraint.Create(system.GetBodyLockInterfaceNoLock().TryGetBody(body.Id), settings);
        foreach (var wheel in native) wheel.Dispose();
        ushort layer = body.Collider.Layer;
        float radius = wheels[0].Wheel.Radius;
        foreach (ref readonly var w in wheels) radius = Math.Min(radius, w.Wheel.Width * .5f);
        VehicleCollisionTester tester = drive.Probe switch
        {
            WheelProbe.Sphere => VehicleCollisionTesterCastSphere.Create(layer, Math.Max(.01f, radius), new float3(0, 1, 0), 80 * Mathf.Deg2Rad),
            WheelProbe.Cylinder => VehicleCollisionTesterCastCylinder.Create(layer, .1f),
            _ => VehicleCollisionTesterRay.Create(layer, new float3(0, 1, 0), 80 * Mathf.Deg2Rad)
        };
        if (drive.Ground != 0) tester.SetObjectLayerFilter(Filter(drive.Ground, QueryTriggerInteraction.Ignore));
        constraint.SetVehicleCollisionTester(tester);
        tester.Dispose();
        system.AddConstraint(constraint);
        system.AddStepListener(constraint);
        var vehicle = new PhysicsVehicle(this, body, constraint, drive with { Forward = forward }, wheels.ToArray());
        vehicles.Add(vehicle);
        return vehicle;
    }

    internal void RemoveVehicle(PhysicsVehicle vehicle)
    {
        vehicles.Remove(vehicle);
        system.RemoveStepListener(vehicle.Constraint);
        system.RemoveConstraint(vehicle.Constraint);
    }

    private static WheelSettings WheelOf(in VehicleWheel w, bool track, N.Vector3 forward)
    {
        ref readonly var from = ref w.Wheel;
        float low = Math.Max(0, from.SuspensionMin), high = Math.Max(low, from.SuspensionMax);
        WheelSettings to;
        if (track)
        {
            var tread = WheelSettingsTV.Create();
            tread.SetLongitudinalFriction(4 * from.GripAlong);
            tread.SetLateralFriction(2 * from.GripAcross);
            to = tread;
        }
        else
        {
            var tyre = WheelSettingsWV.Create();
            tyre.SetInertia(from.Inertia);
            tyre.SetMaxSteerAngle(from.MaxSteer * Mathf.Deg2Rad);
            tyre.SetMaxBrakeTorque(from.BrakeTorque);
            tyre.SetMaxHandBrakeTorque(from.HandBrakeTorque);
            // An ordinary tyre: it holds best sliding a little, and a little less once it slides whole. Along by the share of
            // its speed it slips, across by the angle in degrees.
            using (var along = Curve(0, 0, .06f, 1.2f * from.GripAlong, .2f, from.GripAlong)) tyre.SetLongitudinalFriction(along);
            using (var across = Curve(0, 0, 3, 1.2f * from.GripAcross, 20, from.GripAcross)) tyre.SetLateralFriction(across);
            to = tyre;
        }
        to.SetPosition(new float3(w.Position.X, w.Position.Y + (low + high) * .5f, w.Position.Z));
        to.SetWheelForward(new float3(forward.X, forward.Y, forward.Z));
        to.SetSuspensionMinLength(low);
        to.SetSuspensionMaxLength(high);
        using (var spring = SpringSettings.Create(SpringMode.FrequencyAndDamping, from.Frequency, from.Damping)) to.SetSuspensionSpring(spring);
        to.SetRadius(from.Radius);
        to.SetWidth(from.Width);
        return to;
    }

    private static LinearCurve Curve(float x0, float y0, float x1, float y1, float x2, float y2)
    {
        var curve = LinearCurve.Create();
        curve.Reserve(3);
        curve.AddPoint(x0, y0); curve.AddPoint(x1, y1); curve.AddPoint(x2, y2);
        return curve;
    }

    private static VehicleEngineSettings EngineOf(in Drivetrain drive)
    {
        var engine = VehicleEngineSettings.Create();
        engine.SetMaxTorque(drive.Torque);
        engine.SetMinRPM(drive.IdleRpm);
        engine.SetMaxRPM(Math.Max(drive.IdleRpm + 1, drive.MaxRpm));
        engine.SetInertia(drive.EngineInertia);
        engine.SetAngularDamping(drive.EngineDrag);
        using var torque = Curve(0, drive.TorqueAtIdle, Math.Clamp(drive.TorquePeak, .01f, .99f), 1, 1, drive.TorqueAtMax);
        engine.SetNormalizedTorque(torque);
        return engine;
    }

    private static VehicleTransmissionSettings GearsOf(in Drivetrain drive)
    {
        var box = VehicleTransmissionSettings.Create();
        box.SetMode(drive.ManualGears ? TransmissionMode.Manual : TransmissionMode.Auto);
        ReadOnlySpan<float> ratios = drive.Gears;
        int gears = 0;
        while (gears < ratios.Length && ratios[gears] > 0) gears++;
        if (gears > 0) box.SetGearRatios(ratios[..gears]);
        if (drive.ReverseGear < 0) box.SetReverseGearRatios([drive.ReverseGear]);
        box.SetSwitchTime(drive.ShiftTime);
        box.SetSwitchLatency(drive.ShiftPause);
        box.SetShiftUpRPM(drive.ShiftUpRpm);
        box.SetShiftDownRPM(drive.ShiftDownRpm);
        box.SetClutchStrength(drive.ClutchStrength);
        return box;
    }

    /// <summary>Each axle's wheels, the left one and the right one (-1: none), the axles in the order their first wheels come.</summary>
    private static List<(int Left, int Right)> AxlesOf(ReadOnlySpan<VehicleWheel> wheels, N.Vector3 right)
    {
        var axles = new List<(int, int)>();
        Span<bool> seen = stackalloc bool[256];
        for (int i = 0; i < wheels.Length; i++)
        {
            int number = wheels[i].Wheel.Axle;
            if (seen[number]) continue;
            seen[number] = true;
            int other = -1;
            for (int k = i + 1; k < wheels.Length; k++) if (wheels[k].Wheel.Axle == number) { other = k; break; }
            if (other < 0) axles.Add((-1, i));
            else axles.Add(N.Vector3.Dot(wheels[i].Position, right) <= N.Vector3.Dot(wheels[other].Position, right) ? (i, other) : (other, i));
        }
        return axles;
    }

    private static VehicleAntiRollBar[] AntiRollBars(ReadOnlySpan<VehicleWheel> wheels, N.Vector3 right)
    {
        var bars = new List<VehicleAntiRollBar>();
        foreach (var (a, b) in AxlesOf(wheels, right))
        {
            float stiffness = a < 0 ? 0 : (wheels[a].Wheel.AntiRoll + wheels[b].Wheel.AntiRoll) * .5f;
            if (stiffness > 0) bars.Add(new VehicleAntiRollBar { LeftWheel = a, RightWheel = b, Stiffness = stiffness });
        }
        return bars.ToArray();
    }

    private static VehicleDifferentialSettings[] DifferentialsOf(in Drivetrain drive, ReadOnlySpan<VehicleWheel> wheels, N.Vector3 right)
    {
        var all = new List<VehicleDifferentialSettings>();
        float whole = 0;
        foreach (var (a, b) in AxlesOf(wheels, right))
        {
            float share = Math.Max(a < 0 ? 0 : wheels[a].Wheel.Drive, wheels[b].Wheel.Drive);
            if (share <= 0) continue;
            whole += share;
            all.Add(new VehicleDifferentialSettings
            {
                LeftWheel = a, RightWheel = b, DifferentialRatio = drive.FinalDrive, LeftRightSplit = .5f, LimitedSlipRatio = Slip(in drive), EngineTorqueRatio = share
            });
        }
        var differentials = all.ToArray();
        for (int i = 0; i < differentials.Length; i++) differentials[i].EngineTorqueRatio /= whole;
        return differentials;
    }

    private static float Slip(in Drivetrain drive) => drive.LimitedSlip > 1 ? drive.LimitedSlip : float.MaxValue;

    private static VehicleControllerSettings Car(in Drivetrain drive, ReadOnlySpan<VehicleWheel> wheels, N.Vector3 right)
    {
        var to = WheeledVehicleControllerSettings.Create();
        using (var engine = EngineOf(in drive)) to.SetEngine(engine);
        using (var gears = GearsOf(in drive)) to.SetTransmission(gears);
        to.SetDifferentials(DifferentialsOf(in drive, wheels, right));
        to.SetDifferentialLimitedSlipRatio(Slip(in drive));
        return to;
    }

    private static VehicleControllerSettings Cycle(in Drivetrain drive, ReadOnlySpan<VehicleWheel> wheels, N.Vector3 right)
    {
        var to = MotorcycleControllerSettings.Create();
        using (var engine = EngineOf(in drive)) to.SetEngine(engine);
        using (var gears = GearsOf(in drive)) to.SetTransmission(gears);
        to.SetDifferentials(DifferentialsOf(in drive, wheels, right));
        to.SetDifferentialLimitedSlipRatio(Slip(in drive));
        to.SetMaxLeanAngle(drive.MaxLean * Mathf.Deg2Rad);
        to.SetLeanSpringConstant(drive.LeanSpring);
        to.SetLeanSpringDamping(drive.LeanDamping);
        return to;
    }

    private static VehicleControllerSettings Tracked(in Drivetrain drive, ReadOnlySpan<VehicleWheel> wheels, N.Vector3 right)
    {
        var to = TrackedVehicleControllerSettings.Create();
        using (var engine = EngineOf(in drive)) to.SetEngine(engine);
        using (var gears = GearsOf(in drive)) to.SetTransmission(gears);
        var side = new List<uint>();
        for (uint t = 0; t < 2; t++)
        {
            side.Clear();
            int sprocket = -1;
            float brake = 0;
            for (int i = 0; i < wheels.Length; i++)
            {
                if ((N.Vector3.Dot(wheels[i].Position, right) > 0 ? 1u : 0u) != t) continue;
                side.Add((uint)i);
                brake += wheels[i].Wheel.BrakeTorque;
                if (sprocket < 0 && wheels[i].Wheel.Drive > 0) sprocket = i;
            }
            if (side.Count == 0) throw new ArgumentException("A tracked vehicle has wheels on both sides.");
            var track = to.GetTracks(t);
            track.SetWheels(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(side));
            track.SetDrivenWheel(sprocket >= 0 ? (uint)sprocket : side[0]);
            track.SetDifferentialRatio(drive.FinalDrive);
            track.SetMaxBrakeTorque(brake);
        }
        return to;
    }
}
