using System;
using Brutal.JoltApi;
using Brutal.Numerics;
using Axis = Brutal.JoltApi.SixDOFConstraintSettings.Axis;

namespace CodexEngine.Runtime;

/// <summary>
/// The motors of a joint's turns, each axis by itself: a spring in real units toward <see cref="PhysicsConstraint.DriveTo"/>, and the most torque each may
/// give either way. A muscle that extends more strongly than it bends has <see cref="Most"/> and <see cref="Back"/> apart. Axes are the joint's own
/// (x: the twist), as they lie on the second body; a hinge has only x.
/// </summary>
public struct TurnDrive
{
    /// <summary>N·m per radian, and N·m per radian a second.</summary>
    public Vector3 Stiffness, Damping;
    /// <summary>The most torque on the second body about the axis, and against it, in N·m; both 0 or more.</summary>
    public Vector3 Most, Back;
}

/// <summary>
/// What a joint did in the last solver step, as impulses: divided by the step's seconds they are newtons and newton metres. All are on the
/// second body; the first got the opposite.
/// </summary>
public struct JointLoad
{
    /// <summary>What kept the two bodies together at the joint, in world space (N·s). Of a slider, and of a six-axis joint that may move: along the joint's own axes, without the motors.</summary>
    public Vector3 Hold;
    /// <summary>What kept the turns locked or within their limits, about the joint's axes (N·m·s).</summary>
    public Vector3 Limit;
    /// <summary>What the motors of the turns gave, about the joint's axes (N·m·s).</summary>
    public Vector3 Motor;
}

public sealed partial class PhysicsConstraint
{
    private Vector3 turnStiffness, turnDamping;
    private bool turnsDriven;

    /// <summary>
    /// Sets the motors of a six-axis joint's free or limited turns or of a hinge; the torques may change every step at little cost. Nothing on another
    /// kind. Axes without stiffness and damping are off. See <see cref="DriveTo"/> for the target.
    /// </summary>
    public void DriveTurns(in TurnDrive drive)
    {
        if (disposed) return;
        var any = (Constraint)Joint;
        var kind = any.GetSubType();
        bool springs = !turnsDriven || drive.Stiffness != turnStiffness || drive.Damping != turnDamping;
        if (kind == ConstraintSubType.Hinge)
        {
            var hinge = any.AsHingeConstraint();
            var motor = hinge.GetMotorSettings();
            if (springs)
            {
                RealSpring(motor, drive.Stiffness.x, drive.Damping.x);
                hinge.SetMotorState(drive.Stiffness.x > 0 || drive.Damping.x > 0 ? MotorState.Position : MotorState.Off);
            }
            motor.SetTorqueLimits(-Math.Max(0, drive.Back.x), Math.Max(0, drive.Most.x));
        }
        else if (kind == ConstraintSubType.SixDOF)
        {
            var joint = any.AsSixDOFConstraint();
            Turn(joint, Axis.RotationX, drive.Stiffness.x, drive.Damping.x, drive.Most.x, drive.Back.x, springs);
            Turn(joint, Axis.RotationY, drive.Stiffness.y, drive.Damping.y, drive.Most.y, drive.Back.y, springs);
            Turn(joint, Axis.RotationZ, drive.Stiffness.z, drive.Damping.z, drive.Most.z, drive.Back.z, springs);
        }
        else return;
        if (springs) Wake();
        turnsDriven = true; turnStiffness = drive.Stiffness; turnDamping = drive.Damping;
        this.drive = JointDrive.Off; driveFrequency = -1;   // (a later SetMotor writes all of its own again)
    }

    private static void Turn(SixDOFConstraint joint, Axis axis, float stiffness, float damping, float most, float back, bool springs)
    {
        bool on = (stiffness > 0 || damping > 0) && !joint.IsFixedAxis(axis);
        if (on)
        {
            var motor = joint.GetMotorSettings(axis);
            if (springs) RealSpring(motor, stiffness, damping);
            motor.SetTorqueLimits(-Math.Max(0, back), Math.Max(0, most));
        }
        if (springs) joint.SetMotorState(axis, on ? MotorState.Position : MotorState.Off);
    }

    private static void RealSpring(MotorSettings motor, float stiffness, float damping)
    {
        if (!turningSpringMade) { turningSpring = SpringSettings.Create(SpringMode.StiffnessAndDamping, 0, 0); turningSpringMade = true; }
        turningSpring.SetStiffness(Math.Max(0, stiffness));
        turningSpring.SetDamping(Math.Max(0, damping));
        motor.SetSpringSettings(turningSpring);
    }

    /// <summary>What the joint held and gave in the last step (the last subdivision, if it had several).</summary>
    public JointLoad ReadLoad()
    {
        var load = new JointLoad();
        if (disposed) return load;
        var any = (Constraint)Joint;
        switch (any.GetSubType())
        {
            case ConstraintSubType.Fixed:
                var weld = any.AsFixedConstraint();
                load.Hold = CollisionWorld.Managed(weld.GetTotalLambdaPosition());
                load.Limit = CollisionWorld.Managed(weld.GetTotalLambdaRotation());
                break;
            case ConstraintSubType.Point: load.Hold = CollisionWorld.Managed(any.AsPointConstraint().GetTotalLambdaPosition()); break;
            case ConstraintSubType.Hinge:
                var hinge = any.AsHingeConstraint();
                var bend = hinge.GetTotalLambdaRotation();
                load.Hold = CollisionWorld.Managed(hinge.GetTotalLambdaPosition());
                load.Limit = new Vector3(hinge.GetTotalLambdaRotationLimits(), bend.X, bend.Y);
                load.Motor = new Vector3(hinge.GetTotalLambdaMotor(), 0, 0);
                break;
            case ConstraintSubType.Slider:
                var slider = any.AsSliderConstraint();
                var side = slider.GetTotalLambdaPosition();
                load.Hold = new Vector3(slider.GetTotalLambdaPositionLimits(), side.X, side.Y);
                load.Limit = CollisionWorld.Managed(slider.GetTotalLambdaRotation());
                break;
            case ConstraintSubType.SwingTwist:
                load.Hold = CollisionWorld.Managed(swingTwist.GetTotalLambdaPosition());
                load.Limit = new Vector3(swingTwist.GetTotalLambdaTwist(), swingTwist.GetTotalLambdaSwingY(), swingTwist.GetTotalLambdaSwingZ());
                load.Motor = CollisionWorld.Managed(swingTwist.GetTotalLambdaMotor());
                break;
            case ConstraintSubType.SixDOF:
                var six = any.AsSixDOFConstraint();
                load.Hold = CollisionWorld.Managed(six.GetTotalLambdaPosition());
                load.Limit = CollisionWorld.Managed(six.GetTotalLambdaRotation());
                load.Motor = CollisionWorld.Managed(six.GetTotalLambdaMotorRotation());
                break;
        }
        return load;
    }

    /// <summary>More passes of the solver for the bodies this joint ties into one heap than the world's <see cref="CollisionWorld.Tuning"/>: a rope of many links, a loaded ragdoll. 0: the world's.</summary>
    public void SetSolverSteps(int velocity, int position)
    {
        if (disposed) return;
        var any = (Constraint)Joint;
        any.SetNumVelocityStepsOverride((uint)Math.Clamp(velocity, 0, 255));
        any.SetNumPositionStepsOverride((uint)Math.Clamp(position, 0, 255));
    }
}
