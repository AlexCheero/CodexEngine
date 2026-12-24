using System;
using Brutal.JoltApi;
using Brutal.Numerics;

namespace CodexEngine.Runtime;

/// <summary>
/// How hard a world's solver works and how exactly it holds. More steps make joints and contacts give less, in proportion to their cost.
/// </summary>
/// <param name="VelocitySteps">Passes over all joints and contacts for the speeds (10).</param>
/// <param name="PositionSteps">Passes that take back what is still apart or overlaps (2).</param>
/// <param name="PenetrationSlop">Metres that bodies may overlap without being pushed apart (0.02).</param>
/// <param name="Baumgarte">The share of an error taken back in one position pass (0.2).</param>
/// <param name="SpeculativeContact">Metres at which a contact is made before the bodies touch (0.02).</param>
/// <param name="Sleep">Bodies at rest stop being solved until something touches them.</param>
public readonly record struct SolverTuning(int VelocitySteps, int PositionSteps, float PenetrationSlop, float Baumgarte, float SpeculativeContact, bool Sleep)
{
    /// <summary>What a world has until it is told otherwise: change this one (<c>SolverTuning.Default with { VelocitySteps = 30 }</c>).</summary>
    public static readonly SolverTuning Default = new(10, 2, .02f, .2f, .02f, true);
}

/// <summary>What a world was like at one moment (<see cref="CollisionWorld.SaveState"/>). Keep one and write it again and again.</summary>
public sealed class PhysicsState : IDisposable
{
    internal StateRecorderImpl Recorder = StateRecorderImpl.Create();
    internal CollisionWorld Of;
    internal long Steps;
    public int Bytes => (int)Recorder.GetDataSize();
    public void Dispose() { if (!Recorder.IsNull()) Recorder.Dispose(); Recorder = default; Of = null; }
}

public readonly partial struct RigidBody
{
    /// <summary>Metres and radians a second the body never exceeds; the solver's own are 500 and 47.1 (7.5 turns). For what spins fast.</summary>
    public void SetSpeedLimits(float linear, float angular)
    {
        if (!InWorld) return;
        var motion = World.BodyOf(Id).GetMotionPropertiesUnchecked();
        motion.SetMaxLinearVelocity(linear);
        motion.SetMaxAngularVelocity(angular);
    }

    /// <summary>
    /// Mass in kg and what the body resists to turning about the three axes of its own space, in kg·m², instead of what follows from its shape:
    /// a hollow or weighted thing, or a shape simpler than what it stands for. The centre of mass stays.
    /// </summary>
    public void SetMass(float mass, Vector3 inertia)
    {
        if (!InWorld) return;
        if (!(mass > 0) || !(inertia.x > 0) || !(inertia.y > 0) || !(inertia.z > 0)) throw new ArgumentException("Mass and inertia must be above 0.");
        World.TouchBody(Id);
        var motion = World.BodyOf(Id).GetMotionPropertiesUnchecked();
        motion.SetInverseMass(1 / mass);
        motion.SetInverseInertia(new float3(1 / inertia.x, 1 / inertia.y, 1 / inertia.z), new floatQuat(0, 0, 0, 1));
    }

    /// <summary>The body's mass in kg, 0 for one that nothing can push.</summary>
    public float Mass { get { float inverse = InWorld && World.BodyOf(Id).IsDynamic() ? World.BodyOf(Id).GetMotionPropertiesUnchecked().GetInverseMass() : 0; return inverse > 0 ? 1 / inverse : 0; } }

    /// <summary>
    /// How far two bodies overlap, in metres: what one would have to move along <paramref name="normal"/> (from this body toward the other) for them to
    /// just touch. Within <paramref name="reach"/> of each other but apart, it is the gap, below 0. Farther apart: negative infinity. Whether they may
    /// collide does not matter.
    /// </summary>
    public float Penetration(RigidBody other, out System.Numerics.Vector3 point, out System.Numerics.Vector3 normal, float reach = 0)
    {
        point = normal = default;
        if (!InWorld || !other.InWorld || other.World != World) return float.NegativeInfinity;
        return World.PenetrationOf(Id, other.Id, reach, out point, out normal);
    }
}

public sealed partial class Collider
{
    /// <summary>How much whatever slides on it is held back. A contact takes the geometric mean of its two bodies'. For the static world too.</summary>
    public void SetFriction(float value) { if (world.Has(Id)) world.Bodies.SetFriction(Id, value); }
}

public partial class CollisionWorld
{
    /// <summary><see cref="CollisionLimits.SolverThreads"/> for a world solved on the thread that steps it: no threads of its own. Best for many small worlds side by side.</summary>
    public const int OnCallingThread = -1;

    /// <summary>The solver's passes and tolerances. May be changed between steps.</summary>
    public SolverTuning Tuning
    {
        get
        {
            var s = system.GetPhysicsSettings();
            return new((int)s.NumVelocitySteps, (int)s.NumPositionSteps, s.PenetrationSlop, s.Baumgarte, s.SpeculativeContactDistance, s.AllowSleeping);
        }
        set
        {
            var s = system.GetPhysicsSettings();
            s.NumVelocitySteps = (uint)Math.Max(1, value.VelocitySteps);
            s.NumPositionSteps = (uint)Math.Max(1, value.PositionSteps);
            s.PenetrationSlop = Math.Max(0, value.PenetrationSlop);
            s.Baumgarte = value.Baumgarte;
            s.SpeculativeContactDistance = Math.Max(0, value.SpeculativeContact);
            s.AllowSleeping = value.Sleep;
            system.SetPhysicsSettings(in s);
        }
    }

    /// <summary>
    /// Writes down where all bodies are, how they move, and what the solver carries over from step to step (contacts, joints and their motors), so that
    /// <see cref="RestoreState"/> goes on from here exactly. Shapes, masses, limits and which bodies and joints there are do not belong to it.
    /// </summary>
    public void SaveState(PhysicsState into)
    {
        into.Recorder.Clear();
        system.SaveState((StateRecorder)into.Recorder, StateRecorderState.All, default);
        into.Of = this; into.Steps = Steps;
    }

    /// <summary>
    /// Puts the world back to a state it wrote itself. It must have the same bodies and joints as then: none made or removed since, or this is false and
    /// the world should be thrown away. The bodies' transforms follow.
    /// </summary>
    public bool RestoreState(PhysicsState from)
    {
        if (from.Of != this) throw new ArgumentException("The state is of another world.");
        from.Recorder.Rewind();
        bool all = system.RestoreState((StateRecorder)from.Recorder, default) && !from.Recorder.IsFailed();
        Steps = from.Steps;
        foreach (var collider in dynamicColliders) TouchBody(collider.Id, collider.Layer);
        SyncPoses();
        return all;
    }

    /// <summary>
    /// Keeps the solver's library ready while the result is not disposed. Otherwise the last world to go shuts it and the next one starts it again,
    /// which costs a program that makes one world after another.
    /// </summary>
    public static IDisposable KeepSolverLoaded() { TakeSolver(); return new SolverHold(); }

    private sealed class SolverHold : IDisposable
    {
        private bool released;
        public void Dispose() { if (released) return; released = true; LetGoOfSolver(); }
    }

    private static void TakeSolver()
    {
        lock (factoryLock)
            if (factoryUsers++ == 0) { Jolt.RegisterDefaultAllocator(); Factory.Instance = Factory.Create(); Jolt.RegisterTypes(); }
    }

    private static void LetGoOfSolver()
    {
        lock (factoryLock)
            if (--factoryUsers == 0) { Jolt.UnregisterTypes(); Factory.DestroyInstance(); }
    }

    private CollideShapeSettings depthSettings;
    internal float PenetrationOf(uint first, uint second, float reach, out System.Numerics.Vector3 point, out System.Numerics.Vector3 normal)
    {
        point = normal = default;
        if (depthSettings.IsNull()) depthSettings = CollideShapeSettings.Create();
        depthSettings.SetMaxSeparationDistance(Math.Max(0, reach));
        Body a = BodyOf(first), b = BodyOf(second);
        var placeA = a.GetCenterOfMassTransform();
        var placeB = b.GetCenterOfMassTransform();
        var hit = CollideShapeResult.Create();
        if (!PhysicsSystem.DefaultSimCollideBodyVsBodyClosest(a, b, in placeA, in placeB, depthSettings, out hit, default)) return float.NegativeInfinity;
        var axis = new System.Numerics.Vector3(hit.PenetrationAxis.X, hit.PenetrationAxis.Y, hit.PenetrationAxis.Z);
        normal = axis.LengthSquared() > 1e-20f ? System.Numerics.Vector3.Normalize(axis) : System.Numerics.Vector3.UnitY;
        point = (new System.Numerics.Vector3(hit.ContactPointOn1.X, hit.ContactPointOn1.Y, hit.ContactPointOn1.Z)
            + new System.Numerics.Vector3(hit.ContactPointOn2.X, hit.ContactPointOn2.Y, hit.ContactPointOn2.Z)) * .5f;
        return hit.PenetrationDepth;
    }

    private void ReleaseSolverControl()
    {
        ReleaseContactState();
        if (!depthSettings.IsNull()) depthSettings.Dispose();
        depthSettings = default;
    }
}
