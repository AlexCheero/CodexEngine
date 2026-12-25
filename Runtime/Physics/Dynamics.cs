using System;
using System.Collections.Generic;
using Brutal.JoltApi;
using Matrix4x4 = System.Numerics.Matrix4x4;

namespace CodexEngine.Runtime;

public readonly record struct CollisionLayerPair(ushort First, ushort Second);
/// <summary>
/// Jolt capacities: bodies, simultaneous broad-phase pairs and contact constraints, the solver's per-step scratch
/// memory in bytes, and the threads a step is shared between. Zero threads takes one for every two logical
/// processors, a thread to a core on most machines; <see cref="CollisionWorld.OnCallingThread"/> none at all. The solver's results do not depend on their number, only its
/// speed: with more threads than cores a crowded step itself got faster, but what a game does with the bodies
/// right after it got slower by as much or more.
/// </summary>
public readonly record struct CollisionLimits(int Bodies, int BodyPairs, int ContactConstraints, int SolverMemory, int SolverThreads = 0)
{
    public static readonly CollisionLimits Default = new(32768, 8192, 8192, 8 * 1024 * 1024);
}
public readonly record struct DynamicBodyMotion(bool LockRotation,float GravityFactor,float Friction,float LinearDamping,float AngularDamping=.05f);
public readonly record struct CompoundPart(CollisionShape Shape,Vector3 Position,Quaternion Rotation);

/// <summary>
/// Identifies members of one articulated object and the pairs of members that may collide. Once disposed and its last
/// member body gone, its pair table serves a later group of the same size (CollisionWorld.CreateBodyCollisionGroup):
/// drop a group's reference when disposing it.
/// </summary>
public sealed class BodyCollisionGroup : IDisposable
{
    private readonly CollisionWorld world;
    private readonly GroupFilterTable filter;
    private uint id;
    internal readonly int Size;
    // Bodies made in the group and still in the world: the pair table is theirs until the last one goes.
    internal int Members;
    internal bool Disposed;

    internal BodyCollisionGroup(CollisionWorld world,uint id,int bodyCount)
    {
        this.world=world;this.id=id;Size=bodyCount;
        filter=GroupFilterTable.Create((uint)bodyCount);
    }
    /// <summary>Made as new for another group: a new id and every pair colliding again.</summary>
    internal void Reuse(uint groupId)
    {
        id=groupId;Disposed=false;
        for(uint a=0;a<Size;a++)for(uint b=a+1;b<Size;b++)if(!filter.IsCollisionEnabled(a,b))filter.EnableCollision(a,b);
    }
    public void DisablePair(int first,int second)=>filter.DisableCollision((uint)first,(uint)second);
    public void EnablePair(int first,int second){if(!filter.IsCollisionEnabled((uint)first,(uint)second))filter.EnableCollision((uint)first,(uint)second);}
    internal void Apply(BodyInterface bodies,uint body,int member)
    {
        using var group=CollisionGroup.Create(filter,id,(uint)member);
        bodies.SetCollisionGroup(body,group);
    }
    internal void Apply(BodyCreationSettings settings,int member)
    {
        using var group=CollisionGroup.Create(filter,id,(uint)member);
        settings.SetCollisionGroup(group);
    }
    public void Dispose()
    {
        if(Disposed)return;
        Disposed=true;
        world.ReleaseGroup(this);
    }
    internal void Destroy()=>filter.Dispose();
}

/// <summary>Box dimensions are half extents. Capsule height includes both caps.</summary>
public readonly struct CollisionShape
{
    private enum Kind { Box, Sphere, Capsule, Cylinder }
    private readonly Kind kind;
    private readonly Vector3 dimensions;
    private CollisionShape(Kind kind, Vector3 dimensions) { this.kind = kind; this.dimensions = dimensions; }
    public static CollisionShape Box(Vector3 halfExtents) => new(Kind.Box, halfExtents);
    public static CollisionShape Sphere(float radius) => new(Kind.Sphere, new(radius, 0, 0));
    public static CollisionShape Capsule(float height, float radius) => new(Kind.Capsule, new(radius, height, 0));
    /// Upright cylinder with full height and rounded edges, suitable for stackable bodies.
    public static CollisionShape Cylinder(float height,float radius) => new(Kind.Cylinder,new(radius,height,0));
    internal Shape Create() => kind switch
    {
        Kind.Box => CollisionWorld.Box(dimensions),
        Kind.Sphere => SphereShape.Create(dimensions.x),
        Kind.Cylinder => CylinderShape.Create(dimensions.y*.5f,dimensions.x,Math.Min(.05f,Math.Min(dimensions.y*.25f,dimensions.x*.25f))),
        _ => CollisionWorld.Capsule(dimensions.y, dimensions.x)
    };
}

/// <summary>
/// A moving body. Its collider and node are reused for a later body once it is removed, so a copy kept past that
/// is stale: its Collider reads null, and what it does to the body (Dispose included) goes nowhere, as for a removed body.
/// </summary>
public readonly partial struct RigidBody : IDisposable
{
    internal readonly CollisionWorld World;
    private readonly Collider collider;
    private readonly int life;
    internal readonly uint Id;
    /// <summary>The body's collider, or null once the collider stands for a later body.</summary>
    public Collider Collider => collider != null && collider.Life == life ? collider : null;

    /// <summary>The body is still in its world. <see cref="Collider"/> may answer for a moment longer, until it is used again.</summary>
    public bool InWorld => Collider != null && World.Has(Id);

    internal RigidBody(CollisionWorld world, Collider collider) { World = world; this.collider = collider; life = collider.Life; Id = collider.Id; }
    public bool Cast(Vector3 startOffset,Vector3 direction,float distance,int layerMask,out RaycastHit hit)=>
        World.CastBody(this,startOffset,direction,distance,layerMask,out hit);
    public bool HasSupport(Vector3 up,float tolerance,float minimumDot,int layerMask)=>
        World.HasSupport(this,up,tolerance,minimumDot,layerMask);
    /// <summary>
    /// The layers of everything that holds the body up, as a mask, from one cast: the bits of layerMask whose
    /// bodies touch it within tolerance along up with a normal at least minimumDot upward. 0 means unsupported.
    /// One call replaces several HasSupport probes against different masks.
    /// </summary>
    public int SupportLayers(Vector3 up,float tolerance,float minimumDot,int layerMask)=>
        World.SupportLayers(this,up,tolerance,minimumDot,layerMask);
    public int OverlapNonAlloc(int layerMask,Collider[] results)=>World.OverlapBodyNonAlloc(this,layerMask,results);
    /// <summary>
    /// Counts what has been done to the body by hand: an impulse, a velocity, pose or motion type set, its removal.
    /// The solver's own motion does not count. Whoever read the body's pose, velocity or sleep on one thread can
    /// tell by it, later and on another, whether what it read still holds.
    /// </summary>
    public int Revision => World.RevisionOf(Id);
    public void SetKinematic(bool value){World.TouchBody(Id);World.Bodies.SetMotionType(Id,value?MotionType.Kinematic:MotionType.Dynamic,Activation.Activate);}
    public void AddImpulse(Vector3 impulse,Vector3 point){World.TouchBody(Id);World.Bodies.AddImpulse(Id,CollisionWorld.Native(impulse),CollisionWorld.Native(point));}
    public void MoveKinematic(Vector3 position,Quaternion rotation,float dt)
    {
        World.TouchBody(Id);
        World.Bodies.MoveKinematic(Id,CollisionWorld.Native(position),CollisionWorld.Native(rotation),dt);
    }
    public void AddImpulse(Vector3 impulse) { World.TouchBody(Id); World.Bodies.AddImpulse(Id, CollisionWorld.Native(impulse)); }
    public void SetAngularVelocity(Vector3 velocity) { World.TouchBody(Id); World.Bodies.SetAngularVelocity(Id, CollisionWorld.Native(velocity)); }
    public void SetLinearVelocity(Vector3 velocity) { World.TouchBody(Id); World.Bodies.SetLinearVelocity(Id, CollisionWorld.Native(velocity)); }
    public Vector3 LinearVelocity => CollisionWorld.Managed(World.Bodies.GetLinearVelocity(Id));
    public bool IsSleeping => !World.Bodies.IsActive(Id);
    public Vector3 AngularVelocity => CollisionWorld.Managed(World.Bodies.GetAngularVelocity(Id));
    /// <summary>Velocity of a world-space point carried by the body (linear plus angular).</summary>
    public Vector3 PointVelocity(Vector3 point) => CollisionWorld.Managed(World.Bodies.GetPointVelocity(Id, CollisionWorld.Native(point)));
    public void AddAngularImpulse(Vector3 impulse) { World.TouchBody(Id); World.Bodies.AddAngularImpulse(Id, CollisionWorld.Native(impulse)); }
    /// <summary>Places the body and sets its velocities, waking it: a respawn or a teleport.</summary>
    public void Teleport(Vector3 position, Quaternion rotation, Vector3 linear, Vector3 angular)
    {
        if (Collider is not {} c) return;
        // A move by hand: it counts for the body and for its layer (CollisionWorld.Revision).
        World.TouchBody(Id, c.Layer);
        World.Bodies.SetPositionRotationAndVelocity(Id, CollisionWorld.Native(position), CollisionWorld.Native(rotation), CollisionWorld.Native(linear), CollisionWorld.Native(angular));
        c.transform.SetSimulatedPose(position, rotation);
    }
    /// <summary>Swept collision for a fast body (a car at speed), so it cannot pass through thin geometry in one step.</summary>
    public void SetContinuous(bool value) => World.Bodies.SetMotionQuality(Id, value ? MotionQuality.LinearCast : MotionQuality.Discrete);
    public void SetFriction(float value) => World.Bodies.SetFriction(Id,value);
    /// <summary>
    /// Gives the body a new compound shape in place (a crushed hull, say), keeping its mass and inertia, and its centre
    /// of mass at <paramref name="centerOfMass"/> (body space) so the change does not shift how it handles.
    /// </summary>
    public void SetShape(ReadOnlySpan<CompoundPart> parts,Vector3 centerOfMass)
    {
        if (Collider is not {} c) return;
        World.TouchBody(Id, c.Layer);
        using var compound=CollisionWorld.CreateCompoundShape(parts);
        var offset=CollisionWorld.Native(centerOfMass)-compound.GetCenterOfMass();
        using var shape=OffsetCenterOfMassShape.Create(compound,offset);
        World.Bodies.SetShape(Id,shape,false,Activation.Activate);
    }
    public void SetGravityFactor(float factor) => World.Bodies.SetGravityFactor(Id,factor);
    /// <summary>
    /// Puts a body made outside any group into <paramref name="group"/> as its member <paramref name="member"/>, leaving the
    /// group it was in: bodies joined after they were made (a truck and its trailer, CreateSwingTwistJoint) that must not
    /// collide with each other. The group keeps its pair table while the body is in the world, as for one made in it.
    /// </summary>
    public void JoinGroup(BodyCollisionGroup group,int member){if(Collider is {} c)World.JoinGroup(c,Id,group,member);}
    public Matrix4x4 Pose => Matrix4x4.CreateFromQuaternion(Collider.transform.rotation.ToNumerics())
                          * Matrix4x4.CreateTranslation(Collider.transform.position.ToNumerics());
    public void Translate(Vector3 offset) => Collider.transform.position += offset;
    public void Dispose() => Collider?.Dispose();
}

/// <summary>
/// A joint between two bodies. It goes with either body; its object then serves a later joint (after the next step),
/// so drop a reference once the joint is disposed or a body it connects is removed.
/// </summary>
public sealed partial class PhysicsConstraint : IDisposable
{
    private readonly CollisionWorld world;
    internal TwoBodyConstraint Joint;
    private uint first, second;
    private bool disposed;
    private int generation;

    /// <summary>The joint as a swing-twist one (made by CollisionWorld.CreateSwingTwistJoint), else default.</summary>
    private SwingTwistConstraint swingTwist;
    private bool isSwingTwist;
    private bool driven;

    internal PhysicsConstraint(CollisionWorld world) => this.world = world;
    internal PhysicsConstraint Reuse(TwoBodyConstraint joint, uint firstBody, uint secondBody, bool isSwingTwist = false)
    {
        Joint = joint; first = firstBody; second = secondBody; disposed = false; driven = false; generation++;
        ResetTuning();
        this.isSwingTwist = isSwingTwist;
        swingTwist = isSwingTwist ? ((Constraint)joint).AsSwingTwistConstraint() : default;
        return this;
    }
    internal bool Connects(uint id) => id == first || id == second;

    /// <summary>Counts the joints this object has stood for: keep it with the reference (<see cref="Holds"/>).</summary>
    public int Generation => generation;
    /// <summary>Whether the object still stands for the joint it was when <see cref="Generation"/> read
    /// <paramref name="joint"/>: not disposed, not gone with one of its bodies, not serving a later joint.</summary>
    public bool Holds(int joint) => !disposed && generation == joint;

    /// <summary>Whether the joint's motors are on (<see cref="Drive"/>).</summary>
    public bool Driven => driven;

    /// <summary>The spring written into a joint's motor settings (the motor's own is handed out as a copy): one per thread,
    /// kept for the process.</summary>
    [ThreadStatic] private static SpringSettings motorSpring;
    [ThreadStatic] private static bool motorSpringMade;

    /// <summary>
    /// A swing-twist joint's motors (an active ragdoll's muscles): a spring of <paramref name="frequency"/> Hz with
    /// <paramref name="damping"/> (1: critical) toward the target orientation (<see cref="DriveTo"/>), its torque at most
    /// <paramref name="maxTorque"/> N·m about each axis. The spring is the solver's, so it is as stiff for a light forearm
    /// as for a heavy trunk. A frequency of 0 switches the motors off (the joint only limits again). Wakes both bodies.
    /// Nothing on another kind of joint.
    /// </summary>
    public void Drive(float frequency, float damping, float maxTorque)
    {
        if (disposed || !isSwingTwist) return;
        if (frequency <= 0)
        {
            if (!driven) return;
            swingTwist.SetSwingMotorState(MotorState.Off);
            swingTwist.SetTwistMotorState(MotorState.Off);
            driven = false;
            return;
        }
        Set(swingTwist.GetSwingMotorSettings(), frequency, damping, maxTorque);
        Set(swingTwist.GetTwistMotorSettings(), frequency, damping, maxTorque);
        if (!driven)
        {
            swingTwist.SetSwingMotorState(MotorState.Position);
            swingTwist.SetTwistMotorState(MotorState.Position);
            driven = true;
        }
        world.Bodies.ActivateBody(first);
        world.Bodies.ActivateBody(second);
    }

    static void Set(MotorSettings motor, float frequency, float damping, float maxTorque)
    {
        if (!motorSpringMade) { motorSpring = SpringSettings.Create(SpringMode.FrequencyAndDamping, frequency, damping); motorSpringMade = true; }
        motorSpring.SetFrequency(frequency);
        motorSpring.SetDamping(damping);
        motor.SetSpringSettings(motorSpring);
        motor.SetTorqueLimit(maxTorque);
    }

    /// <summary>
    /// The orientation a driven swing-twist or six-axis joint or a hinge pulls toward: the second body's rotation relative to the first's
    /// (R2 = R1 * <paramref name="relative"/>, both world rotations), clamped by the solver to the joint's limits.
    /// </summary>
    public void DriveTo(Quaternion relative)
    {
        if (disposed) return;
        if (!isSwingTwist)
        {
            var any = (Constraint)Joint;
            var kind = any.GetSubType();
            if (kind == ConstraintSubType.SixDOF) any.AsSixDOFConstraint().SetTargetOrientationBS(CollisionWorld.Native(relative));
            else if (kind == ConstraintSubType.Hinge) any.AsHingeConstraint().SetTargetOrientationBS(CollisionWorld.Native(relative));
            return;
        }
        swingTwist.SetTargetOrientationBS(CollisionWorld.Native(relative));
    }
    public void Dispose()
    {
        if (disposed) return;
        // (what it held up or kept apart may move now, asleep or not)
        Wake();
        disposed = true;
        world.RemoveConstraint(this);
    }
}

public partial class CollisionWorld
{
    private readonly List<Collider> dynamicColliders = new();
    private readonly List<PhysicsConstraint> constraints = new();
    // Moving bodies' colliders (with their nodes), joints and collision groups let go of, reused for later ones. What is
    // let go of during a step waits for the next solver step (Advance) before reuse, so whatever still holds it within
    // the step (a query hit, a contact, a copy of the RigidBody) sees it as it was.
    private readonly List<Collider> releasedBodies = new(), spareBodies = new();
    private readonly List<PhysicsConstraint> releasedJoints = new(), spareJoints = new();
    private readonly List<BodyCollisionGroup> releasedGroups = new(), spareGroups = new();
    private readonly object groupLock = new();
    private TempAllocatorImpl temporaryMemory;
    private JobSystemThreadPool solverJobs;
    private JobSystemSingleThreaded solverTurns;
    private JobSystem solver;
    private bool solverInitialized;
    private int nextCollisionGroup;

    public BodyCollisionGroup CreateBodyCollisionGroup(int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size,1);
        uint id=(uint)Interlocked.Increment(ref nextCollisionGroup);
        lock(groupLock)
            for(int i=spareGroups.Count-1;i>=0;i--)
                if(spareGroups[i].Size==size)
                {
                    var group=spareGroups[i];
                    spareGroups[i]=spareGroups[^1];spareGroups.RemoveAt(spareGroups.Count-1);
                    group.Reuse(id);
                    return group;
                }
        return new(this,id,size);
    }
    internal void ReleaseGroup(BodyCollisionGroup group)
    {
        lock(groupLock)if(group.Members==0)releasedGroups.Add(group);
    }
    internal void JoinGroup(Collider collider,uint id,BodyCollisionGroup group,int member)
    {
        if(collider.Group is {} old){collider.Group=null;LeaveGroup(old);}
        group.Apply(Bodies,id,member);
        collider.Group=group;
        lock(groupLock)group.Members++;
    }
    private void LeaveGroup(BodyCollisionGroup group)
    {
        lock(groupLock)if(--group.Members==0 && group.Disposed)releasedGroups.Add(group);
    }

    public RigidBody CreateDynamicBody(CollisionShape shape, Vector3 position, Quaternion rotation, float mass, ushort layer, Vector3 velocity,
        DynamicBodyMotion? motion=null,BodyCollisionGroup group=null,int member=0)
    {
        using var nativeShape = shape.Create();
        return CreateDynamicBody(nativeShape,position,rotation,mass,layer,velocity,motion,group,member);
    }

    /// <summary>
    /// A dynamic body shaped as the convex hull of <paramref name="corners"/>, given around its origin, such as a
    /// fractured mesh cell. Jolt bounds a hull's size, so a dense point set keeps its extreme points along 96 even
    /// directions.
    /// </summary>
    public RigidBody CreateDynamicHull(ReadOnlySpan<System.Numerics.Vector3> corners, Vector3 position, Quaternion rotation, float mass,
        ushort layer, Vector3 velocity, DynamicBodyMotion motion, float convexRadius=.02f)
    {
        if(corners.Length<4)throw new ArgumentException("A convex hull needs at least four points.",nameof(corners));
        var chosen=new HashSet<int>();
        if(corners.Length<=96)for(int i=0;i<corners.Length;i++)chosen.Add(i);
        else
        {
            const int directions=96;
            for(int d=0;d<directions;d++)
            {
                // A Fibonacci sphere of directions.
                float y=1-2*(d+.5f)/directions,r=MathF.Sqrt(1-y*y),a=d*2.3999632f;
                var axis=new System.Numerics.Vector3(MathF.Cos(a)*r,y,MathF.Sin(a)*r);
                int best=0;float most=float.NegativeInfinity;
                for(int i=0;i<corners.Length;i++){float along=System.Numerics.Vector3.Dot(corners[i],axis);if(along>most){most=along;best=i;}}
                chosen.Add(best);
            }
        }
        var points=new Brutal.Numerics.float3[chosen.Count];int k=0;
        foreach(int i in chosen)points[k++]=new(corners[i].X,corners[i].Y,corners[i].Z);
        using var settings=ConvexHullShapeSettings.Create(points,convexRadius,default);
        using var shape=settings.CreateShape();
        return CreateDynamicBody(shape,position,rotation,mass,layer,velocity,motion);
    }

    public RigidBody CreateDynamicCompound(ReadOnlySpan<CompoundPart> parts, Vector3 position, Quaternion rotation, float mass,
        ushort layer, Vector3 velocity, DynamicBodyMotion motion,BodyCollisionGroup group=null,int member=0)
    {
        using var shape=CreateCompoundShape(parts);
        return CreateDynamicBody(shape,position,rotation,mass,layer,velocity,motion,group,member);
    }

    internal static Shape CreateCompoundShape(ReadOnlySpan<CompoundPart> parts)
    {
        using var settings=StaticCompoundShapeSettings.Create();
        foreach(ref readonly var part in parts)
        {
            using var child=part.Shape.Create();
            settings.AddShape(Native(part.Position),Native(part.Rotation),child,0);
        }
        return settings.CreateShape();
    }

    private RigidBody CreateDynamicBody(Shape nativeShape,Vector3 position,Quaternion rotation,float mass,ushort layer,
        Vector3 velocity,DynamicBodyMotion? motion,BodyCollisionGroup group=null,int member=0)
    {
        using var settings = BodyCreationSettings.Create(nativeShape, Native(position), Native(rotation), MotionType.Dynamic, layer);
        group?.Apply(settings,member);
        if(motion is {} m)
        {
            if(m.LockRotation)settings.SetAllowedDOFs(AllowedDOFs.TranslationX|AllowedDOFs.TranslationY|AllowedDOFs.TranslationZ);
            settings.SetGravityFactor(m.GravityFactor);
            settings.SetFriction(m.Friction);
            settings.SetLinearDamping(m.LinearDamping);
            settings.SetAngularDamping(m.AngularDamping);
        }
        settings.SetOverrideMassProperties(OverrideMassProperties.CalculateInertia);
        using var properties = MassProperties.Create();
        properties.SetMass(mass);
        settings.SetMassPropertiesOverride(properties);
        var body=TrackMovingBody(settings,position,rotation,layer,group);
        body.SetLinearVelocity(velocity);
        return body;
    }

    public RigidBody CreateKinematicBody(CollisionShape shape,Vector3 position,Quaternion rotation,ushort layer,
        BodyCollisionGroup group=null,int member=0)
    {
        using var native=shape.Create();
        using var settings=BodyCreationSettings.Create(native,Native(position),Native(rotation),MotionType.Kinematic,layer);
        group?.Apply(settings,member);
        return TrackMovingBody(settings,position,rotation,layer,group);
    }

    private RigidBody TrackMovingBody(BodyCreationSettings settings,Vector3 position,Quaternion rotation,ushort layer,BodyCollisionGroup group)
    {
        return TrackMovingBody(Bodies.CreateAndAddBody(settings,Activation.Activate),position,rotation,layer,group);
    }

    private RigidBody TrackMovingBody(uint id,Vector3 position,Quaternion rotation,ushort layer,BodyCollisionGroup group)
    {
        Collider collider;
        if(spareBodies.Count>0)
        {
            collider=spareBodies[^1];spareBodies.RemoveAt(spareBodies.Count-1);
            collider.Reuse(id,layer,position,rotation);
        }
        else
        {
            var node=new CollisionNode(this,"Rigid body"){layer=layer};
            node.SetSimulatedPose(position,rotation);
            collider=new Collider(this,node,id);
        }
        collider.DynamicSlot=dynamicColliders.Count;
        dynamicColliders.Add(collider);
        if(group!=null){collider.Group=group;lock(groupLock)group.Members++;}
        return new RigidBody(this,collider);
    }

    /// <summary>Shared world-space anchor and normalized orthogonal joint axes. Limits are in degrees.</summary>
    public PhysicsConstraint CreateSwingTwistJoint(RigidBody first, RigidBody second, Vector3 position, Vector3 twistAxis,
        Vector3 planeAxis, float twistMin, float twistMax, float normalHalfCone, float planeHalfCone)
        => CreateSwingTwistJoint(first, second, position, twistAxis, planeAxis, twistAxis, planeAxis, twistMin, twistMax, normalHalfCone, planeHalfCone);

    /// <summary>
    /// A swing-twist joint whose limits are centred away from the bodies' present pose: the first body's frame
    /// (<paramref name="twistAxis1"/>, <paramref name="planeAxis1"/>) and the second's (<paramref name="twistAxis2"/>,
    /// <paramref name="planeAxis2"/>) are each given in world space now, and the joint's zero is where the two frames meet
    /// (a ragdoll's limb measured from its socket's natural middle, not from the pose it fell in). Limits are in degrees.
    /// </summary>
    public PhysicsConstraint CreateSwingTwistJoint(RigidBody first, RigidBody second, Vector3 position, Vector3 twistAxis1,
        Vector3 planeAxis1, Vector3 twistAxis2, Vector3 planeAxis2, float twistMin, float twistMax, float normalHalfCone, float planeHalfCone)
    {
        if (first.World != this || second.World != this) throw new ArgumentException("Both bodies must belong to this collision world.");
        using var settings = SwingTwistConstraintSettings.Create();
        settings.SetSpace(ConstraintSpace.WorldSpace);
        var anchor = Native(position);
        settings.SetPosition1(anchor);
        settings.SetPosition2(anchor);
        settings.SetTwistAxis1(Native(twistAxis1));
        settings.SetTwistAxis2(Native(twistAxis2));
        settings.SetPlaneAxis1(Native(planeAxis1));
        settings.SetPlaneAxis2(Native(planeAxis2));
        settings.SetTwistMinAngle(twistMin * Mathf.Deg2Rad);
        settings.SetTwistMaxAngle(twistMax * Mathf.Deg2Rad);
        settings.SetNormalHalfConeAngle(normalHalfCone * Mathf.Deg2Rad);
        settings.SetPlaneHalfConeAngle(planeHalfCone * Mathf.Deg2Rad);
        var bodies = system.GetBodyLockInterfaceNoLock();
        var joint = settings.Create(bodies.TryGetBody(first.Id), bodies.TryGetBody(second.Id));
        return Track(joint, first.Id, second.Id, true);
    }

    private PhysicsConstraint Track(TwoBodyConstraint joint, uint first, uint second, bool isSwingTwist = false)
    {
        PhysicsConstraint result;
        if (spareJoints.Count > 0) { result = spareJoints[^1]; spareJoints.RemoveAt(spareJoints.Count - 1); }
        else result = new PhysicsConstraint(this);
        result.Reuse(joint, first, second, isSwingTwist);
        system.AddConstraint(joint);
        constraints.Add(result);
        return result;
    }

    internal void RemoveConstraint(PhysicsConstraint constraint)
    {
        constraints.Remove(constraint);
        Untrack(constraint);
        system.RemoveConstraint(constraint.Joint);
        constraint.Joint.Dispose();
        constraint.Joint = default;
        releasedJoints.Add(constraint);
    }

    /// <summary>What was let go of before this step may now serve new bodies, joints and groups.</summary>
    private void RecycleReleased()
    {
        spareBodies.AddRange(releasedBodies);releasedBodies.Clear();
        spareJoints.AddRange(releasedJoints);releasedJoints.Clear();
        lock(groupLock){spareGroups.AddRange(releasedGroups);releasedGroups.Clear();}
    }

    private Action<int,int> syncRange;

    /// <summary>Threads for reading bodies back after the solver. Without them the calling thread does it.</summary>
    public CodexECS.JobScheduler Jobs { get; set; }

    /// <summary>How many times the solver has advanced: readers of body state compare it to skip repeated work.</summary>
    public long Steps { get; private set; }

    /// <summary>Advances the solver and reads every dynamic body's pose back into its transform.</summary>
    public void Step(float dt,int subdivisions=1)
    {
        Advance(dt,subdivisions);
        SyncPoses();
    }

    /// <summary>Reads every dynamic body's pose back into its transform, on the job threads when there are any.</summary>
    public void SyncPoses()
    {
        syncRange??=SyncRange;
        if (Jobs != null) Jobs.Run(dynamicColliders.Count,256,syncRange);
        else SyncRange(0,dynamicColliders.Count);
    }

    /// <summary>The same read-back as a job. Transforms of dynamic bodies are stale until it completes.</summary>
    public CodexECS.JobHandle SchedulePoseSync(CodexECS.JobHandle dependsOn=default)
    {
        syncRange??=SyncRange;
        return Jobs.ScheduleRange(dynamicColliders.Count,256,syncRange,dependsOn);
    }

    private void SyncRange(int start,int end)
    {
        for (int i = start; i < end; i++)
        {
            var collider = dynamicColliders[i];
            Bodies.GetPositionAndRotation(collider.Id, out var position, out var rotation);
            collider.transform.SetSimulatedPose(Managed(position), new Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W));
        }
    }

    /// <summary>Advances the solver only. Body transforms keep their old pose until the poses are synchronized.</summary>
    public void Advance(float dt,int subdivisions=1)
    {
        if (!solverInitialized)
        {
            temporaryMemory = TempAllocatorImpl.Create((uint)limits.SolverMemory);
            if (limits.SolverThreads < 0) solver = (JobSystem)(solverTurns = JobSystemSingleThreaded.Create(2048));
            else solver = (JobSystem)(solverJobs = JobSystemThreadPool.Create(2048, 8, limits.SolverThreads > 0 ? limits.SolverThreads : Math.Max(1, Environment.ProcessorCount / 2)));
            solverInitialized = true;
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(subdivisions,1);
        RecycleReleased();
        float interval=dt/subdivisions;
        for(int i=0;i<subdivisions;i++)
        {
            system.Update(interval,1,temporaryMemory,solver);
            if(breakable>0)BreakOverloaded(interval);
        }
        Steps++;
    }
    private void ReleaseDynamics()
    {
        lock (groupLock)
        {
            foreach (var group in spareGroups) group.Destroy();
            foreach (var group in releasedGroups) group.Destroy();
            spareGroups.Clear(); releasedGroups.Clear();
        }
        if (!solverInitialized) return;
        if (!solverJobs.IsNull()) solverJobs.Dispose();
        if (!solverTurns.IsNull()) solverTurns.Dispose();
        temporaryMemory.Dispose();
    }
}
