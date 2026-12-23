using CodexECS;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;

// A namespace of its own for the physics parts that are components: a game that imports CodexEngine.Runtime keeps its own
// names (a Joint, a Wheel) without a clash.
namespace CodexEngine.Dynamics;

public enum BodyShape : byte { Box, Sphere, Capsule, Cylinder }

/// <summary>
/// A solid body the entity gets when <see cref="PhysicsBodySystem"/> next ticks (<see cref="BodyRef"/>), where the entity stands
/// then. A dynamic one moves the entity after every step; a kinematic one follows the entity. The values are read when the body is made:
/// take the BodyRef off to have it made again.
/// </summary>
public struct PhysicsBody : IComponent
{
    public BodyShape Shape;
    [Tooltip("Follows the entity and pushes others, never pushed itself")] public bool Kinematic;
    public bool LockRotation;
    [Tooltip("Swept, so that it does not pass through thin things at speed")] public bool Continuous;
    [Tooltip("The collision layer, as the game numbers them"), Range(0, 31)] public byte Layer;
    [Box, Tooltip("A box's half extents; a ball's radius is X; a capsule's or cylinder's radius is X and its half height Y")] public N.Vector3 HalfExtents;
    [Tooltip("Kilograms"), Range(.001f, 1e6f)] public float Mass;
    [Range(0, 4)] public float Friction;
    [Tooltip("The share of its speed lost in a second"), Range(0, 10)] public float LinearDamping;
    [Range(0, 10)] public float AngularDamping;
    [Tooltip("1: falls as everything does, 0: hangs in the air"), Range(-4, 4)] public float GravityFactor;
    static PhysicsBody Default => new() { HalfExtents = new(.5f), Mass = 10, Friction = .5f, LinearDamping = .05f, AngularDamping = .05f, GravityFactor = 1 };
}

/// <summary>
/// The body an entity has: what joints, vehicles and water look for. A game that makes its bodies itself adds one to them with
/// <see cref="Borrowed"/> set, so that the body stays the game's to remove.
/// </summary>
public struct BodyRef : IComponent
{
    public RigidBody Body;
    /// <summary>The body does not go with this component.</summary>
    public bool Borrowed;
    public readonly bool IsLive => Body.InWorld;
    static void Cleanup(ref BodyRef r) { if (!r.Borrowed) r.Body.Dispose(); r = default; }
}

/// <summary>Order mark: every <see cref="PhysicsBody"/> of this tick has its body.</summary>
public struct BodiesMade { }

/// <summary>The bodies of entities, for what joins, drives or floats them.</summary>
public static class EntityBodies
{
    /// <summary>The nearest entity at or above <paramref name="id"/> that has a body, or 0.</summary>
    public static int Holder(EcsWorld world, int id)
    {
        for (; id != 0; id = world.ParentOf(id)) if (world.Have<BodyRef>(id) && world.Get<BodyRef>(id).IsLive) return id;
        return 0;
    }

    /// <summary>The seconds the solver will advance this tick: those of every request that waits for PhysicsStepSystem.</summary>
    internal static float PendingTime(EcsWorld world, EcsFilter requests)
    {
        float dt = 0;
        foreach (int id in requests) dt += world.Get<PhysicsStepRequest>(id).Dt;
        return dt;
    }
}

/// <summary>Makes the bodies of <see cref="PhysicsBody"/>s and moves the kinematic ones with their entities. List it before PhysicsStepSystem.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class PhysicsBodySystem : EcsSystem
{
    readonly CollisionWorld physics;
    readonly EcsFilter waiting, made, requests;
    readonly ComponentsPool<PhysicsBody> bodies;
    readonly ComponentsPool<BodyRef> refs;
    readonly List<int> make = new();

    public PhysicsBodySystem(EcsWorld world)
    {
        physics = world.Service<CollisionWorld>();
        waiting = world.Filter().With<PhysicsBody>().Without<BodyRef>().Build();
        made = world.Filter().With<PhysicsBody>().With<BodyRef>().Build();
        requests = world.Filter().With<PhysicsStepRequest>().Build(gateSystem: false);
        bodies = world.GetComponentsPool<PhysicsBody>();
        refs = world.GetComponentsPool<BodyRef>();
        Order().Makes<BodiesMade>();
    }

    public override void Tick(EcsWorld world)
    {
        make.Clear();
        foreach (int id in waiting) make.Add(id);
        foreach (int id in make)
        {
            Transforms.Refresh(world, id);
            var place = world.Get<WorldTransform>(id);
            world.Add(id, new BodyRef { Body = Make(in bodies[id], in place) });
        }
        float dt = EntityBodies.PendingTime(world, requests);
        if (!(dt > 0)) return;
        foreach (int id in made)
        {
            if (!bodies[id].Kinematic || !refs[id].IsLive) continue;
            ref readonly var place = ref world.Get<WorldTransform>(id);
            var body = refs[id].Body;
            var node = body.Collider.transform;
            if (node.position.ToNumerics() == place.Position && node.rotation.ToNumerics() == place.Rotation)
            {
                // (the solver keeps a kinematic body's speed until told otherwise)
                if (body.LinearVelocity.sqrMagnitude > 0) body.SetLinearVelocity(Vector3.zero);
                if (body.AngularVelocity.sqrMagnitude > 0) body.SetAngularVelocity(Vector3.zero);
            }
            else body.MoveKinematic(Vector3.FromNumerics(place.Position), Quaternion.FromNumerics(place.Rotation), dt);
        }
    }

    RigidBody Make(in PhysicsBody b, in WorldTransform place)
    {
        var half = b.HalfExtents * place.Scale;
        var shape = b.Shape switch
        {
            BodyShape.Sphere => CollisionShape.Sphere(half.X),
            BodyShape.Capsule => CollisionShape.Capsule(2 * half.Y, half.X),
            BodyShape.Cylinder => CollisionShape.Cylinder(2 * half.Y, half.X),
            _ => CollisionShape.Box(Vector3.FromNumerics(half))
        };
        var at = Vector3.FromNumerics(place.Position);
        var turn = Quaternion.FromNumerics(place.Rotation);
        if (b.Kinematic)
        {
            var moved = physics.CreateKinematicBody(shape, at, turn, b.Layer);
            moved.SetFriction(b.Friction);
            return moved;
        }
        var body = physics.CreateDynamicBody(shape, at, turn, b.Mass, b.Layer, Vector3.zero,
            new DynamicBodyMotion(b.LockRotation, b.GravityFactor, b.Friction, b.LinearDamping, b.AngularDamping));
        if (b.Continuous) body.SetContinuous(true);
        return body;
    }
}

/// <summary>
/// After a step, puts every entity with a dynamic <see cref="PhysicsBody"/> where its body is: its <see cref="WorldTransform"/>,
/// and its <see cref="LocalTransform"/> when it has one, so that what hangs from it follows with <see cref="TransformSystem"/>.
/// </summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class BodyPlaceSystem : EcsSystem
{
    readonly EcsFilter bodies;
    readonly ComponentsPool<PhysicsBody> kinds;
    readonly ComponentsPool<BodyRef> refs;
    readonly List<int> moved = new();

    public BodyPlaceSystem(EcsWorld world)
    {
        bodies = world.Filter().With<PhysicsBody>().With<BodyRef>().With<WorldTransform>().Build();
        kinds = world.GetComponentsPool<PhysicsBody>();
        refs = world.GetComponentsPool<BodyRef>();
        Order().Needs<PhysicsStepped>();
    }

    public override void Tick(EcsWorld world)
    {
        moved.Clear();
        foreach (int id in bodies)
        {
            if (kinds[id].Kinematic || !refs[id].IsLive) continue;
            var node = refs[id].Body.Collider.transform;
            ref var place = ref world.Get<WorldTransform>(id);
            var at = node.position.ToNumerics();
            var turn = node.rotation.ToNumerics();
            if (place.Position == at && place.Rotation == turn) continue;
            place.Position = at; place.Rotation = turn;
            moved.Add(id);
        }
        // (once all the places are known: one body may hang from another)
        foreach (int id in moved)
        {
            if (world.Have<LocalTransform>(id)) world.Get<LocalTransform>(id) = Transforms.Relative(world, world.ParentOf(id), in world.Get<WorldTransform>(id));
            else if (!world.Have<Hierarchy>(id)) continue;
            Transforms.Touch(world, id);
        }
    }
}
