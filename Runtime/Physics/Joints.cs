using System;
using System.Collections.Generic;
using Brutal.JoltApi;
using Brutal.Numerics;
using Axis = Brutal.JoltApi.SixDOFConstraintSettings.Axis;

namespace CodexEngine.Runtime;

/// <summary>What a joint's motor pulls toward: nothing, a speed or a place.</summary>
public enum JointDrive : byte { Off, Velocity, Position }

public enum JointAxisMode : byte { Locked, Limited, Free }

/// <summary>
/// One of a six-axis joint's ways to move: metres along a move axis, degrees about a turn axis (and newtons or newton metres).
/// A motor's spring is <see cref="Frequency"/> Hz with <see cref="Damping"/> (1: critical).
/// </summary>
public struct JointAxis
{
    public JointAxisMode Mode;
    public JointDrive Drive;
    public float Min, Max;
    /// <summary>The motor's speed or place, its most force, and its spring toward a place.</summary>
    public float Target, MaxForce, Frequency, Damping;
    /// <summary>The most force against the axis, where it is not <see cref="MaxForce"/> both ways (0: it is).</summary>
    public float MaxForceBack;
    public float Friction;
    /// <summary>Above 0 the limits of a move axis give as a spring does. Turn limits are always hard.</summary>
    public float LimitFrequency, LimitDamping;
}

/// <summary>The six axes of <see cref="CollisionWorld.CreateSixAxisJoint"/>: moves along x, y and z, then turns about them.</summary>
public struct JointAxes
{
    public JointAxis MoveX, MoveY, MoveZ, TurnX, TurnY, TurnZ;
}

public sealed partial class PhysicsConstraint
{
    internal bool Separated;
    /// <summary>How far apart a distance joint's ends were when it was made.</summary>
    internal float Reach;
    private float breakForce, breakTorque;
    private int brokenGeneration;
    private JointDrive drive;
    private float driveTarget, driveForce, driveFrequency, driveDamping;

    private void ResetTuning() { Separated = false; breakForce = breakTorque = 0; drive = JointDrive.Off; turnsDriven = false; }

    internal uint First => first;
    internal uint Second => second;
    internal bool Breakable => breakForce > 0 || breakTorque > 0;

    /// <summary>The force and torque that broke the joint, in N and N·m, once <see cref="Broke"/>.</summary>
    public float BrokenForce { get; private set; }
    public float BrokenTorque { get; private set; }
    /// <summary>Whether the joint it was when <see cref="Generation"/> read <paramref name="joint"/> was torn apart (<see cref="SetBreaking"/>).</summary>
    public bool Broke(int joint) => brokenGeneration == joint;

    /// <summary>The joint goes when a step holds it with more than this force (N) or torque (N·m). 0: never by that.</summary>
    public void SetBreaking(float force, float torque)
    {
        if (disposed) return;
        bool was = Breakable;
        breakForce = Math.Max(0, force); breakTorque = Math.Max(0, torque);
        if (Breakable != was) world.CountBreakable(Breakable ? 1 : -1);
    }

    /// <summary>
    /// The least and the most of what the joint leaves free: degrees of a hinge (-180 to 0, 0 to 180; both ends: it turns
    /// freely), metres of a slider or of a distance joint. Above a <paramref name="frequency"/> of 0 Hz the limits give as a
    /// spring. Nothing on another kind.
    /// </summary>
    public void SetLimits(float min, float max, float frequency = 0, float damping = 0)
    {
        if (disposed) return;
        var any = (Constraint)Joint;
        Spring(frequency, damping);
        switch (any.GetSubType())
        {
            case ConstraintSubType.Hinge:
                var hinge = any.AsHingeConstraint();
                hinge.SetLimits(CollisionWorld.LowAngle(min), CollisionWorld.HighAngle(max));
                hinge.SetLimitsSpringSettings(motorSpring);
                break;
            case ConstraintSubType.Slider:
                var slider = any.AsSliderConstraint();
                slider.SetLimits(CollisionWorld.LowReach(min), CollisionWorld.HighReach(max));
                slider.SetLimitsSpringSettings(motorSpring);
                break;
            case ConstraintSubType.Distance:
                var distance = any.AsDistanceConstraint();
                CollisionWorld.SetReach(distance, min, max);
                distance.SetLimitsSpringSettings(motorSpring);
                break;
            default: return;
        }
        Wake();
    }

    /// <summary>A swing-twist joint's limits in degrees, as it was made with them. Nothing on another kind.</summary>
    public void SetCone(float normalHalfCone, float planeHalfCone, float twistMin, float twistMax)
    {
        if (disposed || !isSwingTwist) return;
        swingTwist.SetNormalHalfConeAngle(normalHalfCone * Mathf.Deg2Rad);
        swingTwist.SetPlaneHalfConeAngle(planeHalfCone * Mathf.Deg2Rad);
        swingTwist.SetTwistMinAngle(twistMin * Mathf.Deg2Rad);
        swingTwist.SetTwistMaxAngle(twistMax * Mathf.Deg2Rad);
        Wake();
    }

    /// <summary>What resists the joint's motion while no motor drives it: N·m of a hinge or swing-twist joint, N of a slider.</summary>
    public void SetFriction(float friction)
    {
        if (disposed) return;
        var any = (Constraint)Joint;
        switch (any.GetSubType())
        {
            case ConstraintSubType.Hinge: any.AsHingeConstraint().SetMaxFrictionTorque(friction); break;
            case ConstraintSubType.Slider: any.AsSliderConstraint().SetMaxFrictionForce(friction); break;
            case ConstraintSubType.SwingTwist: swingTwist.SetMaxFrictionTorque(friction); break;
        }
    }

    /// <summary>
    /// A hinge's or a slider's motor. <paramref name="target"/> is a speed (degrees/s, m/s) or a place (degrees, metres from
    /// where the joint was made), <paramref name="maxForce"/> its most torque or force; a place is pulled to by a spring of
    /// <paramref name="frequency"/> Hz with <paramref name="damping"/> (a hinge's for the bodies' masses as they are when it is set). Wakes both bodies when something changed. A swing-twist
    /// joint's motors are <see cref="Drive"/>'s, a six-axis one's in its <see cref="JointAxes"/>.
    /// </summary>
    public void SetMotor(JointDrive drive, float target, float maxForce, float frequency = 2, float damping = 1)
    {
        if (disposed || this.drive == drive && (drive == JointDrive.Off
            || driveTarget == target && driveForce == maxForce && driveFrequency == frequency && driveDamping == damping)) return;
        var any = (Constraint)Joint;
        var state = State(drive);
        switch (any.GetSubType())
        {
            case ConstraintSubType.Hinge:
                var hinge = any.AsHingeConstraint();
                Set(hinge.GetMotorSettings(), frequency, damping, maxForce, TurningInertia(hinge));
                if (drive == JointDrive.Velocity) hinge.SetTargetAngularVelocity(target * Mathf.Deg2Rad);
                else if (drive == JointDrive.Position) hinge.SetTargetAngle(target * Mathf.Deg2Rad);
                hinge.SetMotorState(state);
                break;
            case ConstraintSubType.Slider:
                var slider = any.AsSliderConstraint();
                var motor = slider.GetMotorSettings();
                Set(motor, frequency, damping, maxForce);
                motor.SetForceLimit(maxForce);
                if (drive == JointDrive.Velocity) slider.SetTargetVelocity(target);
                else if (drive == JointDrive.Position) slider.SetTargetPosition(target);
                slider.SetMotorState(state);
                break;
            default: return;
        }
        this.drive = drive; driveTarget = target; driveForce = maxForce; driveFrequency = frequency; driveDamping = damping;
        Wake();
    }

    /// <summary>
    /// A hinge's motor. The solver's own spring in Hz knows only what the bodies resist to turning about their centres, so one that hangs
    /// beside the hinge would sag; this one is as stiff as the bodies are heavy to turn about the hinge itself.
    /// </summary>
    private static void Set(MotorSettings motor, float frequency, float damping, float maxTorque, float inertia)
    {
        if (!turningSpringMade) { turningSpring = SpringSettings.Create(SpringMode.StiffnessAndDamping, 0, 0); turningSpringMade = true; }
        float pace = 2 * MathF.PI * Math.Max(0, frequency);
        turningSpring.SetStiffness(inertia * pace * pace);
        turningSpring.SetDamping(2 * inertia * damping * pace);
        motor.SetSpringSettings(turningSpring);
        motor.SetTorqueLimit(maxTorque);
    }
    [ThreadStatic] private static SpringSettings turningSpring;
    [ThreadStatic] private static bool turningSpringMade;

    /// <summary>What the two bodies resist to turning against each other about a hinge that holds them together, in kg·m²; 0 when neither can.</summary>
    private float TurningInertia(HingeConstraint hinge)
    {
        var (turnA, massA, armA) = Of(first, hinge.GetLocalSpacePoint1(), hinge.GetLocalSpaceHingeAxis1());
        var (turnB, massB, armB) = Of(second, hinge.GetLocalSpacePoint2(), hinge.GetLocalSpaceHingeAxis2());
        // A torque between them turns each about its own centre; the hinge's force then takes back what would part them at the hinge.
        // (in the plane across the axis; both arms are given in one frame, turned a quarter, which changes no length and no product)
        var parts = armA * turnA + armB * turnB;
        float xx = massA + massB + armA.X * armA.X * turnA + armB.X * armB.X * turnB;
        float yy = massA + massB + armA.Y * armA.Y * turnA + armB.Y * armB.Y * turnB;
        float zz = massA + massB + armA.Z * armA.Z * turnA + armB.Z * armB.Z * turnB;
        float xy = armA.X * armA.Y * turnA + armB.X * armB.Y * turnB;
        float xz = armA.X * armA.Z * turnA + armB.X * armB.Z * turnB;
        float yz = armA.Y * armA.Z * turnA + armB.Y * armB.Z * turnB;
        float ease = turnA + turnB;
        var hold = new System.Numerics.Matrix4x4(xx, xy, xz, 0, xy, yy, yz, 0, xz, yz, zz, 0, 0, 0, 0, 1);
        if (System.Numerics.Matrix4x4.Invert(hold, out var give)) ease -= System.Numerics.Vector3.Dot(parts, System.Numerics.Vector3.Transform(parts, give));
        return ease > 1e-12f ? 1 / ease : 0;

        // How easily a body turns about its centre and moves (the inverses of its inertia and mass), and the way from its centre to the hinge.
        (float Turn, float Mass, System.Numerics.Vector3 Arm) Of(uint id, float3 point, float3 axis)
        {
            if (id == CollisionWorld.NoBody) return default;
            var body = world.BodyOf(id);
            if (!body.IsDynamic()) return default;
            var motion = body.GetMotionPropertiesUnchecked();
            var turned = body.GetRotation();
            var about = Turned(axis, turned);
            var arm = Turned(point, turned);
            arm -= about * System.Numerics.Vector3.Dot(arm, about);
            var eased = motion.MultiplyWorldSpaceInverseInertiaByVector(turned, new float3(about.X, about.Y, about.Z));
            return (System.Numerics.Vector3.Dot(new(eased.X, eased.Y, eased.Z), about), motion.GetInverseMass(), arm);
        }
        static System.Numerics.Vector3 Turned(float3 v, floatQuat q) => System.Numerics.Vector3.Transform(new System.Numerics.Vector3(v.X, v.Y, v.Z), new System.Numerics.Quaternion(q.X, q.Y, q.Z, q.W));
    }

    /// <summary>How far the joint has gone from where it was made: degrees of a hinge, metres of a slider. 0 for another kind.</summary>
    public float Position
    {
        get
        {
            if (disposed) return 0;
            var any = (Constraint)Joint;
            return any.GetSubType() switch
            {
                ConstraintSubType.Hinge => any.AsHingeConstraint().GetCurrentAngle() * Mathf.Rad2Deg,
                ConstraintSubType.Slider => any.AsSliderConstraint().GetCurrentPosition(),
                _ => 0
            };
        }
    }

    /// <summary>The limits, friction and motors of a six-axis joint, all six at once. Nothing on another kind.</summary>
    public void SetAxes(in JointAxes axes)
    {
        if (disposed || Joint.GetSubType() != ConstraintSubType.SixDOF) return;
        var joint = ((Constraint)Joint).AsSixDOFConstraint();
        joint.SetTranslationLimits(new(Low(axes.MoveX, 1), Low(axes.MoveY, 1), Low(axes.MoveZ, 1)), new(High(axes.MoveX, 1), High(axes.MoveY, 1), High(axes.MoveZ, 1)));
        joint.SetRotationLimits(new(Low(axes.TurnX, Mathf.Deg2Rad), Low(axes.TurnY, Mathf.Deg2Rad), Low(axes.TurnZ, Mathf.Deg2Rad)),
            new(High(axes.TurnX, Mathf.Deg2Rad), High(axes.TurnY, Mathf.Deg2Rad), High(axes.TurnZ, Mathf.Deg2Rad)));
        Set(joint, Axis.TranslationX, in axes.MoveX, true); Set(joint, Axis.TranslationY, in axes.MoveY, true); Set(joint, Axis.TranslationZ, in axes.MoveZ, true);
        Set(joint, Axis.RotationX, in axes.TurnX, false); Set(joint, Axis.RotationY, in axes.TurnY, false); Set(joint, Axis.RotationZ, in axes.TurnZ, false);
        joint.SetTargetVelocityCS(new(At(axes.MoveX, JointDrive.Velocity), At(axes.MoveY, JointDrive.Velocity), At(axes.MoveZ, JointDrive.Velocity)));
        joint.SetTargetPositionCS(new(At(axes.MoveX, JointDrive.Position), At(axes.MoveY, JointDrive.Position), At(axes.MoveZ, JointDrive.Position)));
        joint.SetTargetAngularVelocityCS(new(At(axes.TurnX, JointDrive.Velocity) * Mathf.Deg2Rad, At(axes.TurnY, JointDrive.Velocity) * Mathf.Deg2Rad, At(axes.TurnZ, JointDrive.Velocity) * Mathf.Deg2Rad));
        // (the twist about x first, then the swings: how the solver takes a rotation of the joint apart)
        var turn = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitZ, At(axes.TurnZ, JointDrive.Position) * Mathf.Deg2Rad)
            * System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, At(axes.TurnY, JointDrive.Position) * Mathf.Deg2Rad)
            * System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX, At(axes.TurnX, JointDrive.Position) * Mathf.Deg2Rad);
        joint.SetTargetOrientationCS(new(turn.X, turn.Y, turn.Z, turn.W));
        Wake();
    }

    // (an axis locked or free is the solver's by its limits: crossed ones, or endless ones)
    internal static float Low(in JointAxis axis, float unit) => axis.Mode == JointAxisMode.Locked ? float.MaxValue : axis.Mode == JointAxisMode.Free ? -float.MaxValue : axis.Min * unit;
    internal static float High(in JointAxis axis, float unit) => axis.Mode == JointAxisMode.Locked ? -float.MaxValue : axis.Mode == JointAxisMode.Free ? float.MaxValue : Math.Max(axis.Min, axis.Max) * unit;
    private static float At(in JointAxis axis, JointDrive drive) => axis.Drive == drive ? axis.Target : 0;
    private static MotorState State(JointDrive drive) => drive switch { JointDrive.Velocity => MotorState.Velocity, JointDrive.Position => MotorState.Position, _ => MotorState.Off };

    private static void Set(SixDOFConstraint joint, Axis which, in JointAxis axis, bool moves)
    {
        joint.SetMaxFriction(which, axis.Friction);
        if (moves)
        {
            Spring(axis.LimitFrequency, axis.LimitDamping);
            joint.SetLimitsSpringSettings(which, motorSpring);
        }
        if (axis.Drive != JointDrive.Off)
        {
            var motor = joint.GetMotorSettings(which);
            Set(motor, axis.Frequency, axis.Damping, axis.MaxForce);
            motor.SetForceLimit(axis.MaxForce);
            if (axis.MaxForceBack > 0) { motor.SetMinForceLimit(-axis.MaxForceBack); motor.SetMinTorqueLimit(-axis.MaxForceBack); }
        }
        joint.SetMotorState(which, State(axis.Drive));
    }

    /// <summary>Makes <see cref="motorSpring"/> this spring; it is copied by whatever takes it.</summary>
    private static void Spring(float frequency, float damping)
    {
        if (!motorSpringMade) { motorSpring = SpringSettings.Create(SpringMode.FrequencyAndDamping, frequency, damping); motorSpringMade = true; }
        motorSpring.SetFrequency(frequency);
        motorSpring.SetDamping(damping);
    }

    private void Wake() { world.WakeBody(first); world.WakeBody(second); }

    /// <summary>Whether the last step held the joint with more than it bears. One whose bodies sleep is held by what it was before.</summary>
    internal bool Overloaded(float dt)
    {
        if (!Breakable) return false;
        Load(out float force, out float torque);
        force /= dt; torque /= dt;
        if (!(breakForce > 0 && force > breakForce || breakTorque > 0 && torque > breakTorque)) return false;
        BrokenForce = force; BrokenTorque = torque;
        brokenGeneration = generation;
        return true;
    }

    internal void BreakNow() => Dispose();

    /// <summary>The impulses of the last step that held the joint together; what its motors gave does not count.</summary>
    private void Load(out float force, out float torque)
    {
        var any = (Constraint)Joint;
        force = torque = 0;
        switch (any.GetSubType())
        {
            case ConstraintSubType.Fixed:
                var weld = any.AsFixedConstraint();
                force = CollisionWorld.Managed(weld.GetTotalLambdaPosition()).magnitude;
                torque = CollisionWorld.Managed(weld.GetTotalLambdaRotation()).magnitude;
                break;
            case ConstraintSubType.Point: force = CollisionWorld.Managed(any.AsPointConstraint().GetTotalLambdaPosition()).magnitude; break;
            case ConstraintSubType.Distance: force = MathF.Abs(any.AsDistanceConstraint().GetTotalLambdaPosition()); break;
            case ConstraintSubType.Hinge:
                var hinge = any.AsHingeConstraint();
                force = CollisionWorld.Managed(hinge.GetTotalLambdaPosition()).magnitude;
                var bend = hinge.GetTotalLambdaRotation();
                torque = new Vector3(bend.X, bend.Y, hinge.GetTotalLambdaRotationLimits()).magnitude;
                break;
            case ConstraintSubType.Slider:
                var slider = any.AsSliderConstraint();
                var side = slider.GetTotalLambdaPosition();
                force = new Vector3(side.X, side.Y, slider.GetTotalLambdaPositionLimits()).magnitude;
                torque = CollisionWorld.Managed(slider.GetTotalLambdaRotation()).magnitude;
                break;
            case ConstraintSubType.SwingTwist:
                force = CollisionWorld.Managed(swingTwist.GetTotalLambdaPosition()).magnitude;
                torque = new Vector3(swingTwist.GetTotalLambdaTwist(), swingTwist.GetTotalLambdaSwingY(), swingTwist.GetTotalLambdaSwingZ()).magnitude;
                break;
            case ConstraintSubType.SixDOF:
                var six = any.AsSixDOFConstraint();
                force = CollisionWorld.Managed(six.GetTotalLambdaPosition()).magnitude;
                torque = CollisionWorld.Managed(six.GetTotalLambdaRotation()).magnitude;
                break;
        }
    }
}

/// <summary>
/// Bodies that joints hold together and that may not collide with one another where a joint says so: one collision group for
/// all that are joined, directly or through others, since a body is in one group only.
/// </summary>
internal sealed class JointedBodies
{
    internal BodyCollisionGroup Group;
    internal readonly List<Collider> Members = new();
    private readonly List<(int First, int Second)> pairs = new();

    internal JointedBodies(CollisionWorld world, int size) => Group = world.CreateBodyCollisionGroup(size);

    internal bool Fits(int more)
    {
        int free = Group.Size - Members.Count;
        for (int i = 0; i < Members.Count; i++) if (Members[i] == null) free++;
        return free >= more;
    }
    internal int Live { get { int n = 0; foreach (var c in Members) if (c != null) n++; return n; } }

    internal void Take(CollisionWorld world, Collider body)
    {
        int slot = Members.IndexOf(null);
        if (slot < 0) { slot = Members.Count; Members.Add(null); }
        Members[slot] = body;
        world.JoinGroup(body, body.Id, Group, slot);
        body.Jointed = this; body.JointedSlot = slot;
    }

    /// <summary>All of another's bodies and what it kept apart; the other is empty afterwards.</summary>
    internal void TakeAll(CollisionWorld world, JointedBodies from)
    {
        var bodies = from.Members.ToArray();
        foreach (var body in bodies) if (body != null) Take(world, body);
        foreach (var (a, b) in from.pairs) Part(bodies[a].JointedSlot, bodies[b].JointedSlot);
        from.Members.Clear(); from.pairs.Clear();
        from.Group.Dispose();
    }

    internal void Part(int a, int b)
    {
        var pair = a < b ? (a, b) : (b, a);
        if (pairs.Contains(pair)) return;
        pairs.Add(pair);
        Group.DisablePair(pair.Item1, pair.Item2);
    }

    internal void Rejoin(int a, int b)
    {
        var pair = a < b ? (a, b) : (b, a);
        if (pairs.Remove(pair)) Group.EnablePair(pair.Item1, pair.Item2);
    }

    /// <summary>A member's body goes from the world.</summary>
    internal void Drop(Collider body)
    {
        int slot = body.JointedSlot;
        for (int i = pairs.Count - 1; i >= 0; i--)
            if (pairs[i].First == slot || pairs[i].Second == slot) { Group.EnablePair(pairs[i].First, pairs[i].Second); pairs.RemoveAt(i); }
        Members[slot] = null;
        body.Jointed = null;
        if (Live == 0) { Members.Clear(); Group.Dispose(); }
    }
}

public partial class CollisionWorld
{
    /// <summary>The solver's id for no body: the world itself, as a joint's other end.</summary>
    internal const uint NoBody = 0xffffffff;
    private int breakable;
    internal void CountBreakable(int change) => breakable += change;

    internal static float LowAngle(float degrees) => degrees <= -179.99f ? -MathF.PI : Math.Min(0, degrees) * Mathf.Deg2Rad;
    internal static float HighAngle(float degrees) => degrees >= 179.99f ? MathF.PI : Math.Max(0, degrees) * Mathf.Deg2Rad;
    internal static float LowReach(float metres) => metres < -1e30f ? -float.MaxValue : Math.Min(0, metres);
    internal static float HighReach(float metres) => metres > 1e30f ? float.MaxValue : Math.Max(0, metres);

    // Every joint below holds its bodies as they stand when it is made. The second body may be default: the world itself.

    /// <summary>Two bodies as one piece.</summary>
    public PhysicsConstraint CreateFixedJoint(RigidBody first, RigidBody second)
    {
        var (a, b) = Ends(first, second);
        using var settings = FixedConstraintSettings.Create();
        settings.SetSpace(ConstraintSpace.WorldSpace);
        settings.SetAutoDetectPoint(true);
        return Track(settings.Create(a, b), IdOf(first), IdOf(second));
    }

    /// <summary>Two bodies free to turn about one point they share.</summary>
    public PhysicsConstraint CreateBallJoint(RigidBody first, RigidBody second, Vector3 position)
    {
        var (a, b) = Ends(first, second);
        using var settings = PointConstraintSettings.Create();
        settings.SetSpace(ConstraintSpace.WorldSpace);
        settings.SetPoint1(Native(position));
        settings.SetPoint2(Native(position));
        return Track(settings.Create(a, b), IdOf(first), IdOf(second));
    }

    /// <summary>A door's hinge: the second body turns about <paramref name="axis"/>, from its place now by the limits in degrees.</summary>
    public PhysicsConstraint CreateHingeJoint(RigidBody first, RigidBody second, Vector3 position, Vector3 axis, float min = -180, float max = 180)
    {
        var (a, b) = Ends(first, second);
        axis = Direction(axis);
        var normal = Native(Across(axis));
        using var settings = HingeConstraintSettings.Create();
        settings.SetSpace(ConstraintSpace.WorldSpace);
        settings.SetPoint1(Native(position)); settings.SetPoint2(Native(position));
        settings.SetHingeAxis1(Native(axis)); settings.SetHingeAxis2(Native(axis));
        settings.SetNormalAxis1(normal); settings.SetNormalAxis2(normal);
        settings.SetLimitsMin(LowAngle(min)); settings.SetLimitsMax(HighAngle(max));
        return Track(settings.Create(a, b), IdOf(first), IdOf(second));
    }

    /// <summary>A drawer or a lift: the second body moves along <paramref name="axis"/> only, from its place now by the limits in metres.</summary>
    public PhysicsConstraint CreateSliderJoint(RigidBody first, RigidBody second, Vector3 position, Vector3 axis, float min = -float.MaxValue, float max = float.MaxValue)
    {
        var (a, b) = Ends(first, second);
        axis = Direction(axis);
        var normal = Native(Across(axis));
        using var settings = SliderConstraintSettings.Create();
        settings.SetSpace(ConstraintSpace.WorldSpace);
        settings.SetPoint1(Native(position)); settings.SetPoint2(Native(position));
        settings.SetSliderAxis1(Native(axis)); settings.SetSliderAxis2(Native(axis));
        settings.SetNormalAxis1(normal); settings.SetNormalAxis2(normal);
        settings.SetLimitsMin(LowReach(min)); settings.SetLimitsMax(HighReach(max));
        return Track(settings.Create(a, b), IdOf(first), IdOf(second));
    }

    /// <summary>A rope or a rod between a point of each body: they stay from <paramref name="min"/> to <paramref name="max"/> metres apart.</summary>
    public PhysicsConstraint CreateDistanceJoint(RigidBody first, RigidBody second, Vector3 firstPoint, Vector3 secondPoint, float min, float max)
    {
        var (a, b) = Ends(first, second);
        using var settings = DistanceConstraintSettings.Create();
        settings.SetSpace(ConstraintSpace.WorldSpace);
        settings.SetPoint1(Native(firstPoint)); settings.SetPoint2(Native(secondPoint));
        settings.SetMinDistance(Math.Max(0, min)); settings.SetMaxDistance(Math.Max(Math.Max(0, min), max));
        var joint = settings.Create(a, b);
        SetReach(((Constraint)joint).AsDistanceConstraint(), min, max);
        return Track(joint, IdOf(first), IdOf(second));
    }

    /// <summary>
    /// How near and how far a distance joint's ends may be. A least of 0 is none at all, which the solver has to be told: to it ends at one
    /// point would be too near, and it would hold them there.
    /// </summary>
    internal static void SetReach(DistanceConstraint joint, float min, float max)
    {
        min = Math.Max(0, min); max = Math.Max(min, max);
        joint.SetDistance(min == 0 && max > 0 ? -1 : min, max);
    }

    /// <summary>Wakes a body that is in the world; nothing for the world itself or one that is just going.</summary>
    internal void WakeBody(uint id)
    {
        if (id != NoBody && !disposed && Has(id) && Bodies.IsAdded(id)) Bodies.ActivateBody(id);
    }

    /// <summary>A limb's socket with the same reach all round: a swing-twist joint of one cone.</summary>
    public PhysicsConstraint CreateConeJoint(RigidBody first, RigidBody second, Vector3 position, Vector3 twistAxis, float halfCone, float twistMin, float twistMax)
    {
        var (a, b) = Ends(first, second);
        twistAxis = Direction(twistAxis);
        var plane = Native(Across(twistAxis));
        using var settings = SwingTwistConstraintSettings.Create();
        settings.SetSpace(ConstraintSpace.WorldSpace);
        settings.SetPosition1(Native(position)); settings.SetPosition2(Native(position));
        settings.SetTwistAxis1(Native(twistAxis)); settings.SetTwistAxis2(Native(twistAxis));
        settings.SetPlaneAxis1(plane); settings.SetPlaneAxis2(plane);
        settings.SetTwistMinAngle(twistMin * Mathf.Deg2Rad); settings.SetTwistMaxAngle(twistMax * Mathf.Deg2Rad);
        settings.SetNormalHalfConeAngle(halfCone * Mathf.Deg2Rad); settings.SetPlaneHalfConeAngle(halfCone * Mathf.Deg2Rad);
        return Track(settings.Create(a, b), IdOf(first), IdOf(second), true);
    }

    /// <summary>A joint whose every move and turn is locked, limited, driven or free by itself, along world axes x and y as they are now.</summary>
    public PhysicsConstraint CreateSixAxisJoint(RigidBody first, RigidBody second, Vector3 position, Vector3 axisX, Vector3 axisY, in JointAxes axes)
        => CreateSixAxisJoint(first, second, position, axisX, axisY, axisX, axisY, axes);

    /// <summary>
    /// The same with its zero elsewhere than the bodies stand now: each body's axes are given in world space, and the joint's turns are 0 where the two
    /// sets meet. With <paramref name="cone"/> the turns about y and z are limited together by an ellipse of their <see cref="JointAxis.Max"/> (the same
    /// either way) instead of each by its own sides: for a socket whose range comes near to half a turn, where two sides would leave a corner in which
    /// the limb could pass behind itself.
    /// </summary>
    public PhysicsConstraint CreateSixAxisJoint(RigidBody first, RigidBody second, Vector3 position, Vector3 axisX, Vector3 axisY, Vector3 axisX2, Vector3 axisY2,
        in JointAxes axes, bool cone = false)
    {
        var (a, b) = Ends(first, second);
        (axisX, axisY) = Square(axisX, axisY);
        (axisX2, axisY2) = Square(axisX2, axisY2);
        using var settings = SixDOFConstraintSettings.Create();
        settings.SetSpace(ConstraintSpace.WorldSpace);
        settings.SetPosition1(Native(position)); settings.SetPosition2(Native(position));
        settings.SetAxisX1(Native(axisX)); settings.SetAxisX2(Native(axisX2));
        settings.SetAxisY1(Native(axisY)); settings.SetAxisY2(Native(axisY2));
        // (a pyramid's sides may each have a limit of their own; a cone's are the same both ways)
        settings.SetSwingType(cone ? SwingType.Cone : SwingType.Pyramid);
        Limit(settings, Axis.TranslationX, in axes.MoveX, 1); Limit(settings, Axis.TranslationY, in axes.MoveY, 1); Limit(settings, Axis.TranslationZ, in axes.MoveZ, 1);
        Limit(settings, Axis.RotationX, in axes.TurnX, Mathf.Deg2Rad); Limit(settings, Axis.RotationY, in axes.TurnY, Mathf.Deg2Rad); Limit(settings, Axis.RotationZ, in axes.TurnZ, Mathf.Deg2Rad);
        var joint = Track(settings.Create(a, b), IdOf(first), IdOf(second));
        joint.SetAxes(in axes);
        return joint;

        static (Vector3 X, Vector3 Y) Square(Vector3 x, Vector3 y)
        {
            x = Direction(x);
            y -= x * Vector3.Dot(x, y);
            return (x, y.sqrMagnitude > 1e-8f ? y.normalized : Across(x));
        }

        static void Limit(SixDOFConstraintSettings settings, Axis which, in JointAxis axis, float unit)
        {
            if (axis.Mode == JointAxisMode.Free) settings.MakeFreeAxis(which);
            else if (axis.Mode == JointAxisMode.Locked) settings.MakeFixedAxis(which);
            else settings.SetLimitedAxis(which, axis.Min * unit, Math.Max(axis.Min, axis.Max) * unit);
        }
    }

    private static uint IdOf(RigidBody body) => body.World == null ? NoBody : body.Id;

    private (Body First, Body Second) Ends(RigidBody first, RigidBody second)
    {
        if (first.World == null && second.World == null) throw new ArgumentException("A joint needs a body.");
        if (first.World != null && first.World != this || second.World != null && second.World != this) throw new ArgumentException("Both bodies must belong to this collision world.");
        var bodies = system.GetBodyLockInterfaceNoLock();
        return (Of(first), Of(second));
        Body Of(RigidBody body)
        {
            if (body.World == null) return Body.GetFixedToWorld();
            if (!body.InWorld) throw new ArgumentException("The body is no longer in the world.");
            return bodies.TryGetBody(body.Id);
        }
    }

    private static Vector3 Direction(Vector3 axis) => axis.sqrMagnitude > 1e-12f ? axis / axis.magnitude : throw new ArgumentException("A joint's axis has no length.");
    /// <summary>A direction square to another, the same for the same one.</summary>
    private static Vector3 Across(Vector3 axis) =>
        Vector3.Cross(axis, MathF.Abs(axis.y) < .9f ? Vector3.up : Vector3.right).normalized;

    /// <summary>
    /// The two bodies of a joint stop colliding with each other while it lasts. Bodies the game has put in a
    /// <see cref="BodyCollisionGroup"/> of its own keep that group's rules: nothing is done.
    /// </summary>
    public void Separate(PhysicsConstraint joint)
    {
        if (joint.Separated || !nodes.TryGetValue(joint.First, out var a) || !nodes.TryGetValue(joint.Second, out var b) || !a.Dynamic || !b.Dynamic) return;
        if (a.Group != null && a.Jointed == null || b.Group != null && b.Jointed == null) return;
        JointedBodies set = a.Jointed, other = b.Jointed;
        if (set == null || set != other)
        {
            if (set == null || other != null && other.Live > set.Live) (set, other) = (other, set);
            int more = (a.Jointed == null ? 1 : 0) + (b.Jointed == null ? 1 : 0);
            int coming = more + (other?.Live ?? 0);
            if (set == null || !set.Fits(coming))
            {
                var larger = new JointedBodies(this, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(4, (set?.Live ?? 0) + coming)));
                if (set != null) larger.TakeAll(this, set);
                set = larger;
            }
            if (other != null) set.TakeAll(this, other);
            if (a.Jointed == null) set.Take(this, a);
            if (b.Jointed == null) set.Take(this, b);
        }
        set.Part(a.JointedSlot, b.JointedSlot);
        joint.Separated = true;
    }

    /// <summary>What a joint that goes leaves behind: its bodies may collide again unless another joint keeps them apart.</summary>
    private void Untrack(PhysicsConstraint joint)
    {
        if (joint.Breakable) breakable--;
        if (!joint.Separated) return;
        joint.Separated = false;
        if (!nodes.TryGetValue(joint.First, out var a) || !nodes.TryGetValue(joint.Second, out var b) || a.Jointed == null || a.Jointed != b.Jointed) return;
        foreach (var other in constraints) if (other.Separated && other.Connects(joint.First) && other.Connects(joint.Second)) return;
        a.Jointed.Rejoin(a.JointedSlot, b.JointedSlot);
    }

    private void BreakOverloaded(float dt)
    {
        if (!(dt > 0)) return;
        for (int i = constraints.Count - 1; i >= 0; i--) if (constraints[i].Overloaded(dt)) constraints[i].BreakNow();
    }
}
