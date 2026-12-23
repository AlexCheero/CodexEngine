using System.Runtime.InteropServices;
using CodexECS;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;

namespace CodexEngine.Dynamics;

/// <summary>
/// What every joint component says about its two bodies. The first is the nearest one at or above the joint's own entity: put
/// the component on the body's entity, or on an entity below it that stands where the joint is (a body may have several so).
/// The second is <see cref="Other"/>, or the one <see cref="OtherPath"/> leads to, or without either the next body up the
/// tree, or the world.
/// </summary>
public struct JointEnds
{
    /// <summary>The second body's entity, set in code. Not kept in files: <see cref="OtherPath"/> is.</summary>
    public Entity Other;
    [Tooltip("The other body from this entity: Door, ../Frame, /Body/Hatch. Empty: the next body above, or the world")] public Symbol OtherPath;
    [Tooltip("Fixed to the world, whatever is above")] public bool ToWorld;
    [Tooltip("The two bodies still collide with each other")] public bool Collide;
    [Tooltip("Where the joint is, in this entity's space")] public N.Vector3 Anchor;
    [Tooltip("Newtons that tear it apart; 0: none do"), Range(0, 1e9f)] public float BreakForce;
    [Tooltip("Newton metres that tear it apart; 0: none do"), Range(0, 1e9f)] public float BreakTorque;
}

/// <summary>A hinge's or slider's motor. A place is pulled to by a spring; degrees and N·m for a hinge, metres and N for a slider.</summary>
public struct JointMotor
{
    public JointDrive Drive;
    [Tooltip("A speed (degrees or metres a second) or a place (degrees or metres)")] public float Target;
    [Tooltip("The most force or torque it has"), Range(0, 1e9f)] public float MaxForce;
    [Tooltip("The spring toward a place, in Hz"), Range(0, 30)] public float Frequency;
    [Tooltip("1: stops without swinging past"), Range(0, 4)] public float Damping;
    internal static JointMotor Off => new() { MaxForce = 1000, Frequency = 2, Damping = 1 };
}

/// <summary>Two bodies as one piece.</summary>
public struct FixedJoint : IComponent
{
    public JointEnds Ends;
}

/// <summary>Two bodies that turn freely about one point.</summary>
public struct BallJoint : IComponent
{
    public JointEnds Ends;
}

/// <summary>A door: turns about one axis. Angles are in degrees from where the bodies stood when the joint was made.</summary>
public struct HingeJoint : IComponent
{
    public JointEnds Ends;
    [Tooltip("The axis, in this entity's space")] public N.Vector3 Axis;
    [Tooltip("Degrees; -180 with 180 turns freely"), Range(-180, 0)] public float Min;
    [Range(0, 180)] public float Max;
    [Tooltip("Above 0 the limits give as a spring of so many Hz"), Range(0, 30)] public float LimitFrequency;
    [Range(0, 4)] public float LimitDamping;
    [Tooltip("Newton metres that resist turning"), Range(0, 1e6f)] public float Friction;
    public JointMotor Motor;
    static HingeJoint Default => new() { Axis = N.Vector3.UnitY, Min = -180, Max = 180, LimitDamping = 1, Motor = JointMotor.Off };
}

/// <summary>A drawer: slides along one axis. Metres from where the bodies stood when the joint was made.</summary>
public struct SliderJoint : IComponent
{
    public JointEnds Ends;
    [Tooltip("The axis, in this entity's space")] public N.Vector3 Axis;
    [Range(-1e4f, 0)] public float Min;
    [Range(0, 1e4f)] public float Max;
    [Tooltip("Above 0 the limits give as a spring of so many Hz"), Range(0, 30)] public float LimitFrequency;
    [Range(0, 4)] public float LimitDamping;
    [Tooltip("Newtons that resist sliding"), Range(0, 1e6f)] public float Friction;
    public JointMotor Motor;
    static SliderJoint Default => new() { Axis = N.Vector3.UnitX, Min = -1, Max = 1, LimitDamping = 1, Motor = JointMotor.Off };
}

/// <summary>A rope, a rod or a spring between a point of each body.</summary>
public struct DistanceJoint : IComponent
{
    public JointEnds Ends;
    [Tooltip("The other end, in the other body's space (the world's for the world)")] public N.Vector3 OtherAnchor;
    [Tooltip("The least and the most metres apart. Max below 0: as far as they are when it is made"), Range(0, 1e4f)] public float Min;
    [Range(-1, 1e4f)] public float Max;
    [Tooltip("Above 0 it gives as a spring of so many Hz"), Range(0, 30)] public float Frequency;
    [Range(0, 4)] public float Damping;
    static DistanceJoint Default => new() { Max = -1, Damping = 1 };
}

/// <summary>A limb's socket: swings within a cone about an axis and twists about it.</summary>
public struct ConeJoint : IComponent
{
    public JointEnds Ends;
    [Tooltip("The middle of the cone, in this entity's space")] public N.Vector3 Axis;
    [Tooltip("Degrees from the middle to the side"), Range(0, 180)] public float HalfAngle;
    [Range(-180, 0)] public float TwistMin;
    [Range(0, 180)] public float TwistMax;
    [Tooltip("Newton metres that resist turning"), Range(0, 1e6f)] public float Friction;
    static ConeJoint Default => new() { Axis = N.Vector3.UnitY, HalfAngle = 45, TwistMin = -45, TwistMax = 45 };
}

/// <summary>Every move along and turn about the entity's own axes set by itself.</summary>
public struct SixAxisJoint : IComponent
{
    public JointEnds Ends;
    public JointAxes Axes;
}

/// <summary>
/// On an entity whose joint was torn apart: how hard it was pulled. While it is there no joint is made; take it off to mend it.
/// </summary>
[NotAuthored]
public struct JointBroken : IComponent
{
    public float Force, Torque;
}

/// <summary>The joint <see cref="JointSystem"/> made for an entity. Taken off, the joint goes, and is made again from its component.</summary>
public struct JointHandle : IComponent
{
    public PhysicsConstraint Joint;
    internal int Generation, Kind;
    internal ulong Stamp;
    /// <summary>It is still in the world.</summary>
    public readonly bool IsLive => Joint != null && Joint.Holds(Generation);
    static void Cleanup(ref JointHandle h) { if (h.IsLive) h.Joint.Dispose(); h = default; }
}

/// <summary>
/// Keeps a joint of the solver for every joint component: made once both bodies are there, tuned when the component changes
/// (limits, springs, friction, motors, breaking; for other ends or axes take the <see cref="JointHandle"/> off), gone with the
/// component, its entity or a body. One joint component to an entity. List it after PhysicsBodySystem and before PhysicsStepSystem.
/// </summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class JointSystem : EcsSystem
{
    readonly CollisionWorld physics;
    readonly EcsFilter live;
    readonly ComponentsPool<JointHandle> handles;
    readonly Kind[] kinds;
    readonly List<int> ids = new();

    public JointSystem(EcsWorld world)
    {
        physics = world.Service<CollisionWorld>();
        live = world.Filter().With<JointHandle>().Build();
        handles = world.GetComponentsPool<JointHandle>();
        kinds =
        [
            new Kind<FixedJoint, FixedRule>(world), new Kind<BallJoint, BallRule>(world), new Kind<HingeJoint, HingeRule>(world), new Kind<SliderJoint, SliderRule>(world),
            new Kind<DistanceJoint, DistanceRule>(world), new Kind<ConeJoint, ConeRule>(world), new Kind<SixAxisJoint, SixAxisRule>(world)
        ];
    }

    public override void Tick(EcsWorld world)
    {
        ids.Clear();
        foreach (int id in live)
        {
            ref var h = ref handles[id];
            if (!h.IsLive || !kinds[h.Kind].Tune(id, ref h)) ids.Add(id);
        }
        foreach (int id in ids)
        {
            ref var h = ref handles[id];
            bool broke = !h.IsLive && h.Joint != null && h.Joint.Broke(h.Generation);
            var how = broke ? new JointBroken { Force = h.Joint.BrokenForce, Torque = h.Joint.BrokenTorque } : default;
            world.Remove<JointHandle>(id);
            if (broke) world.Add(id, how);
        }
        for (int k = 0; k < kinds.Length; k++)
        {
            ids.Clear();
            foreach (int id in kinds[k].Waiting) ids.Add(id);
            // (one of two kinds on an entity: the first made stays)
            foreach (int id in ids) if (!world.Have<JointHandle>(id)) Make(world, id, k);
        }
    }

    void Make(EcsWorld world, int id, int kind)
    {
        var ends = kinds[kind].EndsOf(id);
        int first = EntityBodies.Holder(world, id);
        if (first == 0) return;
        int second = 0;
        if (!ends.ToWorld)
        {
            if (world.IsEntityValid(ends.Other)) second = EntityBodies.Holder(world, ends.Other.Slot());
            else if (!ends.OtherPath.IsEmpty) second = EntityBodies.Holder(world, EntityPath.Find(world, id, ends.OtherPath));
            else second = EntityBodies.Holder(world, world.ParentOf(first));
            // (a body that is named and not there yet is waited for)
            if (second == 0 && (ends.Other.Val != 0 || !ends.OtherPath.IsEmpty)) return;
            if (second == first) return;
        }
        Transforms.Refresh(world, id);
        var a = world.Get<BodyRef>(first).Body;
        var b = second == 0 ? default : world.Get<BodyRef>(second).Body;
        // The joint's entity may be out of date with its body, which the solver moves: its place is taken from the body's.
        var place = world.Get<WorldTransform>(id);
        if (first != id && world.Have<WorldTransform>(first))
        {
            Transforms.Refresh(world, first);
            var stood = world.Get<WorldTransform>(first);
            var local = Transforms.Relative(in stood, in place);
            var stands = Place(a, stood.Scale);
            place = Transforms.Compose(in stands, in local);
        }
        else if (first == id) place = Place(a, place.Scale);
        var made = kinds[kind].Make(physics, id, a, b, in place);
        if (!ends.Collide) physics.Separate(made);
        var handle = new JointHandle { Joint = made, Generation = made.Generation, Kind = kind };
        kinds[kind].Tune(id, ref handle);
        world.Add(id, handle);
    }

    static WorldTransform Place(RigidBody body, float scale)
    {
        var node = body.Collider.transform;
        return new() { Position = node.position.ToNumerics(), Rotation = node.rotation.ToNumerics(), Scale = scale };
    }

    // ---------------------------------------------------------------- the kinds
    abstract class Kind
    {
        public EcsFilter Waiting;
        public abstract JointEnds EndsOf(int id);
        public abstract PhysicsConstraint Make(CollisionWorld physics, int id, RigidBody a, RigidBody b, in WorldTransform place);
        /// <summary>Hands the joint the component's numbers when they changed; false when the component has gone.</summary>
        public abstract bool Tune(int id, ref JointHandle h);
    }

    interface IRule<T>
    {
        static abstract ref readonly JointEnds Ends(in T joint);
        static abstract PhysicsConstraint Make(CollisionWorld physics, RigidBody a, RigidBody b, in T joint, Vector3 at, in WorldTransform place);
        static abstract void Tune(PhysicsConstraint to, in T joint);
    }

    sealed class Kind<T, TRule> : Kind where T : unmanaged, IComponent where TRule : struct, IRule<T>
    {
        readonly ComponentsPool<T> joints;
        public Kind(EcsWorld world)
        {
            joints = world.GetComponentsPool<T>();
            Waiting = world.Filter().With<T>().Without<JointHandle>().Without<JointBroken>().Build();
        }
        public override JointEnds EndsOf(int id) => TRule.Ends(in joints[id]);
        public override PhysicsConstraint Make(CollisionWorld physics, int id, RigidBody a, RigidBody b, in WorldTransform place)
        {
            ref readonly var joint = ref joints[id];
            var at = place.Position + N.Vector3.Transform(TRule.Ends(in joint).Anchor * place.Scale, place.Rotation);
            return TRule.Make(physics, a, b, in joint, Vector3.FromNumerics(at), in place);
        }
        public override bool Tune(int id, ref JointHandle h)
        {
            if (!joints.Has(id)) return false;
            ref readonly var joint = ref joints[id];
            ulong stamp = Stamp(in joint);
            if (stamp == h.Stamp) return true;
            h.Stamp = stamp;
            ref readonly var ends = ref TRule.Ends(in joint);
            h.Joint.SetBreaking(ends.BreakForce, ends.BreakTorque);
            TRule.Tune(h.Joint, in joint);
            return true;
        }
        static ulong Stamp(in T value)
        {
            ulong hash = 14695981039346656037;
            foreach (byte b in MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value))) hash = (hash ^ b) * 1099511628211;
            return hash == 0 ? 1 : hash;
        }
    }

    static Vector3 Turned(N.Vector3 axis, in WorldTransform place) => Vector3.FromNumerics(N.Vector3.Transform(axis.LengthSquared() > 1e-12f ? axis : N.Vector3.UnitY, place.Rotation));

    // The component's body is the one that moves, so it is the solver's second: angles and places are then its own, seen from the other.
    struct FixedRule : IRule<FixedJoint>
    {
        public static ref readonly JointEnds Ends(in FixedJoint j) => ref j.Ends;
        public static PhysicsConstraint Make(CollisionWorld physics, RigidBody a, RigidBody b, in FixedJoint j, Vector3 at, in WorldTransform place) => physics.CreateFixedJoint(b, a);
        public static void Tune(PhysicsConstraint to, in FixedJoint j) { }
    }

    struct BallRule : IRule<BallJoint>
    {
        public static ref readonly JointEnds Ends(in BallJoint j) => ref j.Ends;
        public static PhysicsConstraint Make(CollisionWorld physics, RigidBody a, RigidBody b, in BallJoint j, Vector3 at, in WorldTransform place) => physics.CreateBallJoint(b, a, at);
        public static void Tune(PhysicsConstraint to, in BallJoint j) { }
    }

    struct HingeRule : IRule<HingeJoint>
    {
        public static ref readonly JointEnds Ends(in HingeJoint j) => ref j.Ends;
        public static PhysicsConstraint Make(CollisionWorld physics, RigidBody a, RigidBody b, in HingeJoint j, Vector3 at, in WorldTransform place) =>
            physics.CreateHingeJoint(b, a, at, Turned(j.Axis, in place), j.Min, j.Max);
        public static void Tune(PhysicsConstraint to, in HingeJoint j)
        {
            to.SetLimits(j.Min, j.Max, j.LimitFrequency, j.LimitDamping);
            to.SetFriction(j.Friction);
            to.SetMotor(j.Motor.Drive, j.Motor.Target, j.Motor.MaxForce, j.Motor.Frequency, j.Motor.Damping);
        }
    }

    struct SliderRule : IRule<SliderJoint>
    {
        public static ref readonly JointEnds Ends(in SliderJoint j) => ref j.Ends;
        public static PhysicsConstraint Make(CollisionWorld physics, RigidBody a, RigidBody b, in SliderJoint j, Vector3 at, in WorldTransform place) =>
            physics.CreateSliderJoint(b, a, at, Turned(j.Axis, in place), j.Min, j.Max);
        public static void Tune(PhysicsConstraint to, in SliderJoint j)
        {
            to.SetLimits(j.Min, j.Max, j.LimitFrequency, j.LimitDamping);
            to.SetFriction(j.Friction);
            to.SetMotor(j.Motor.Drive, j.Motor.Target, j.Motor.MaxForce, j.Motor.Frequency, j.Motor.Damping);
        }
    }

    struct DistanceRule : IRule<DistanceJoint>
    {
        public static ref readonly JointEnds Ends(in DistanceJoint j) => ref j.Ends;
        public static PhysicsConstraint Make(CollisionWorld physics, RigidBody a, RigidBody b, in DistanceJoint j, Vector3 at, in WorldTransform place)
        {
            var other = Vector3.FromNumerics(j.OtherAnchor);
            if (b.Collider is { } there) other = there.transform.position + there.transform.rotation * other;
            float apart = Vector3.Distance(at, other);
            var joint = physics.CreateDistanceJoint(b, a, other, at, j.Min, j.Max < 0 ? apart : j.Max);
            joint.Reach = apart;
            return joint;
        }
        public static void Tune(PhysicsConstraint to, in DistanceJoint j) => to.SetLimits(j.Min, j.Max < 0 ? to.Reach : j.Max, j.Frequency, j.Damping);
    }

    struct ConeRule : IRule<ConeJoint>
    {
        public static ref readonly JointEnds Ends(in ConeJoint j) => ref j.Ends;
        public static PhysicsConstraint Make(CollisionWorld physics, RigidBody a, RigidBody b, in ConeJoint j, Vector3 at, in WorldTransform place) =>
            physics.CreateConeJoint(b, a, at, Turned(j.Axis, in place), j.HalfAngle, j.TwistMin, j.TwistMax);
        public static void Tune(PhysicsConstraint to, in ConeJoint j)
        {
            to.SetCone(j.HalfAngle, j.HalfAngle, j.TwistMin, j.TwistMax);
            to.SetFriction(j.Friction);
        }
    }

    struct SixAxisRule : IRule<SixAxisJoint>
    {
        public static ref readonly JointEnds Ends(in SixAxisJoint j) => ref j.Ends;
        public static PhysicsConstraint Make(CollisionWorld physics, RigidBody a, RigidBody b, in SixAxisJoint j, Vector3 at, in WorldTransform place) =>
            physics.CreateSixAxisJoint(b, a, at, Turned(N.Vector3.UnitX, in place), Turned(N.Vector3.UnitY, in place), in j.Axes);
        public static void Tune(PhysicsConstraint to, in SixAxisJoint j) => to.SetAxes(in j.Axes);
    }
}
