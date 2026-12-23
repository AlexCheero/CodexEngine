namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// The physics of a jointed body: some moving parts, the swing-twist joints between them and which pairs do not touch. What the
/// parts are is the caller's (<see cref="Ragdoll"/> takes it from a profile). One object serves body after body: its
/// lists stay, and the collision world reuses the bodies and joints. Begin, add the parts in their order, join them.
/// Main thread, outside a physics step.
/// </summary>
public sealed class JointedParts : IDisposable
{
    readonly CollisionWorld physics;
    readonly RigidBody[] bodies;
    readonly List<PhysicsConstraint> joints = new();
    BodyCollisionGroup group;

    public JointedParts(CollisionWorld physics, int parts) { this.physics = physics; bodies = new RigidBody[parts]; }

    /// <summary>The bodies are in the world.</summary>
    public bool Active { get; private set; }
    public int Count => bodies.Length;
    public ReadOnlySpan<RigidBody> Bodies => bodies;
    public IReadOnlyList<PhysicsConstraint> Joints => joints;
    public ref readonly RigidBody this[int part] => ref bodies[part];

    /// <summary>Lets go of the parts it had and makes room for new ones.</summary>
    public void Begin()
    {
        Stop();
        group = physics.CreateBodyCollisionGroup(bodies.Length);
        Active = true;
    }

    public RigidBody Add(int part, CollisionShape shape, Vector3 centre, Quaternion rotation, float mass, ushort layer, Vector3 velocity, in DynamicBodyMotion motion) =>
        bodies[part] = physics.CreateDynamicBody(shape, Runtime.Vector3.FromNumerics(centre), Runtime.Quaternion.FromNumerics(rotation), mass, layer, Runtime.Vector3.FromNumerics(velocity), motion, group, part);

    /// <summary>These two pass through each other.</summary>
    public void Apart(int a, int b) => group.DisablePair(a, b);

    /// <summary>
    /// Joins a part to its parent at a point: each one's line the twist is about and the way the wider cone opens, in world
    /// space, made square here; the joint's zero is where the two frames lie on each other. Degrees. The pair no longer touch.
    /// </summary>
    public void Join(int parent, int child, Vector3 at, Vector3 twistParent, Vector3 planeParent, Vector3 twistChild, Vector3 planeChild, float twistMin, float twistMax, float normalCone, float planeCone)
    {
        Apart(parent, child);
        joints.Add(physics.CreateSwingTwistJoint(bodies[parent], bodies[child], Runtime.Vector3.FromNumerics(at), Runtime.Vector3.FromNumerics(twistParent), Runtime.Vector3.FromNumerics(planeParent),
            Runtime.Vector3.FromNumerics(twistChild), Runtime.Vector3.FromNumerics(planeChild), twistMin, twistMax, normalCone, planeCone));
    }

    /// <summary>Where the solver left the parts, how fast the fastest that is awake goes; true when all are asleep.</summary>
    public bool Read(Span<Matrix4x4> poses, out float fastest)
    {
        fastest = 0;
        bool asleep = true;
        for (int i = 0; i < bodies.Length; i++)
        {
            poses[i] = bodies[i].Pose;
            if (!bodies[i].IsSleeping) { asleep = false; fastest = Math.Max(fastest, bodies[i].LinearVelocity.ToNumerics().Length()); }
        }
        return asleep;
    }

    /// <summary>Takes the parts and joints out of the world.</summary>
    public void Stop()
    {
        if (!Active) return;
        foreach (var j in joints) j.Dispose();
        joints.Clear();
        for (int i = 0; i < bodies.Length; i++) { bodies[i].Dispose(); bodies[i] = default; }
        Active = false;
        group?.Dispose(); group = null;
    }

    public void Dispose() => Stop();
}
