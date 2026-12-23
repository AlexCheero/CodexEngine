using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using Brutal.JoltApi;
using Brutal.Numerics;

namespace CodexEngine.Runtime;

/// <summary>A transform for one physics attachment or group of attachments. Gameplay ownership stays in ECS.</summary>
public sealed class CollisionNode : IDisposable
{
    // Made on first use: most nodes hold one collider and no children.
    private List<CollisionNode> children;
    private List<Collider> colliders;
    private CollisionNode parent;
    private Vector3 offset;
    private Quaternion orientation = Quaternion.identity;
    private bool disposed;
    public readonly string name;
    public int layer;
    public bool activeSelf { get; private set; } = true;
    public bool IsActiveInHierarchy => !disposed && activeSelf && (parent == null || parent.IsActiveInHierarchy);

    private readonly CollisionWorld world;
    public CollisionNode(string name) : this(CollisionWorld.Current, name) { }
    internal CollisionNode(CollisionWorld world, string name) { this.world = world; this.name = name; }
    internal void SetSimulatedPose(Vector3 at, Quaternion q)
    {
        offset = parent == null ? at : Quaternion.Inverse(parent.rotation) * (at - parent.position);
        orientation = parent == null ? q : Quaternion.Inverse(parent.rotation) * q;
    }
    internal void Attach(Collider collider) => (colliders ??= new(1)).Add(collider);
    /// <summary>Whether the node holds only the collider and nothing hangs from it or holds it: a moving body's own node, as made.</summary>
    internal bool HoldsOnly(Collider collider) => parent == null && (children == null || children.Count == 0) && colliders is [var only] && only == collider;
    /// <summary>A released moving body's node made as new for the next body: active, unparented, posed, its collider kept.</summary>
    internal void Reuse(int layer, Vector3 at, Quaternion q)
    {
        disposed = false; activeSelf = true; this.layer = layer;
        offset = at; orientation = q;
    }
    public Vector3 localPosition { get => offset; set { offset = value; Synchronize(); } }
    public Vector3 position
    {
        get => parent == null ? offset : parent.position + parent.rotation * offset;
        set { offset = parent == null ? value : Quaternion.Inverse(parent.rotation) * (value - parent.position); Synchronize(); }
    }
    public Quaternion rotation
    {
        get => parent == null ? orientation : parent.rotation * orientation;
        set { orientation = parent == null ? value : Quaternion.Inverse(parent.rotation) * value; Synchronize(); }
    }
    public Vector3 forward => rotation * Vector3.forward;
    public void SetPositionAndRotation(Vector3 at, Quaternion q)
    {
        offset = parent == null ? at : Quaternion.Inverse(parent.rotation) * (at - parent.position);
        orientation = parent == null ? q : Quaternion.Inverse(parent.rotation) * q;
        Synchronize();
    }
    public void SetParent(CollisionNode target, bool worldPositionStays)
    {
        Vector3 at = position;
        Quaternion q = rotation;
        parent?.children.Remove(this);
        parent = target;
        if (parent != null) (parent.children ??= new()).Add(this);
        if (worldPositionStays) SetPositionAndRotation(at,q); else Synchronize();
    }
    public bool IsChildOf(CollisionNode other)
    {
        for (CollisionNode n = this; n != null; n = n.parent) if (n == other) return true;
        return false;
    }
    public void SetActive(bool active) { if (activeSelf == active) return; activeSelf = active; Synchronize(); }
    private void Synchronize()
    {
        if (colliders != null) foreach (Collider collider in colliders) collider.Synchronize();
        if (children != null) foreach (CollisionNode child in children) child.Synchronize();
    }
    public Collider AddBox(Vector3 size, bool trigger = false)
    {
        using Shape shape = CollisionWorld.Box(size * .5f);
        return Add(shape, trigger);
    }
    public Collider AddCapsule(float height, float radius, bool trigger = false)
    {
        using Shape shape = CollisionWorld.Capsule(height,radius);
        return Add(shape, trigger);
    }
    public Collider AddSphere(float radius, bool trigger = false)
    {
        using Shape shape = SphereShape.Create(radius);
        return Add(shape, trigger);
    }
    /// <summary>One static broad-phase body containing local-space primitive shapes.</summary>
    public Collider AddCompound(ReadOnlySpan<CompoundPart> parts,bool trigger=false)
    {
        using var compound=CollisionWorld.CreateCompoundShape(parts);
        return Add(compound,trigger);
    }
    /// <summary>
    /// Adds indexed static geometry directly from a content bake, in node-local space: flat positions (xyz) and three indices a
    /// triangle. Triangles with less than <paramref name="minimumArea"/> square metres are left out; null when none is left.
    /// </summary>
    public Collider AddMesh(ReadOnlySpan<float> positions, ReadOnlySpan<int> indices, bool trigger = false, float minimumArea = 1e-4f)
    {
        using var shape = PreparedShape.Mesh(positions, indices, minimumArea);
        return shape == null ? null : Add(shape.Live, trigger);
    }
    /// <summary>Adds the ground as a grid of heights (<see cref="PreparedShape.HeightField"/>), the first at the node's origin.</summary>
    public Collider AddHeightField(ReadOnlySpan<float> heights, int side, float spacing)
    {
        using var shape = PreparedShape.HeightField(heights, side, spacing);
        return Add(shape.Live, false);
    }
    internal Collider AddMesh(ReadOnlySpan<float3> vertices, ReadOnlySpan<IndexedTriangle> triangles, bool trigger = false)
    {
        using var settings = MeshShapeSettings.Create(vertices, triangles, ReadOnlySpan<PhysicsMaterial>.Empty);
        using Shape shape = MeshShape.Create(settings);
        return Add(shape, trigger);
    }
    internal Collider Add(Shape shape, bool trigger)
    {
        var collider = new Collider(world, this, shape, trigger);
        Attach(collider);
        return collider;
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        while (children?.Count > 0) children[^1].Dispose();
        if (colliders != null) foreach (Collider c in colliders) c.Dispose();
        parent?.children.Remove(this);
        parent = null;
    }
}

public sealed class Collider : IDisposable
{
    private readonly CollisionWorld world;
    // A moving body's collider is reused for a later body once removed (CollisionWorld.TrackMovingBody), with a new id and Life.
    internal uint Id;
    /// <summary>How many bodies this collider has stood for: a RigidBody made for an earlier one is stale.</summary>
    internal int Life;
    /// <summary>The group the body was made in, while it counts as a member (BodyCollisionGroup.Members).</summary>
    internal BodyCollisionGroup Group;
    /// <summary>The bodies kept apart by joints this one is among (CollisionWorld.Separate), and its number there.</summary>
    internal JointedBodies Jointed;
    internal int JointedSlot;
    public readonly CollisionNode transform;
    /// <summary>Authored surface identifier, or -1 on a runtime attachment.</summary>
    public int Surface { get; internal set; } = -1;
    internal Collider(CollisionWorld world, CollisionNode node, Shape shape, bool trigger)
    {
        this.world = world;
        transform = node;
        layer = (ushort)(node.layer + (trigger ? 32 : 0));
        using var body = BodyCreationSettings.Create(shape, CollisionWorld.Native(node.position), CollisionWorld.Native(node.rotation),
            MotionType.Static, layer);
        body.SetIsSensor(trigger);
        Id = world.Bodies.CreateAndAddBody(body,Activation.DontActivate);
        world.TouchLayer(layer);
        world.Register(this);
        if (!node.IsActiveInHierarchy) world.Bodies.RemoveBody(Id);
    }
    internal Collider(CollisionWorld world, CollisionNode node, uint bodyId)
    {
        this.world = world;
        transform = node;
        layer = (ushort)node.layer;
        Id = bodyId;
        Dynamic = true;
        node.Attach(this);
        world.TouchLayer(layer);
        world.Register(this);
    }
    // The object layer the body was made in.
    private ushort layer;
    internal ushort Layer => layer;
    /// <summary>Whether the collider is a moving body (dynamic or kinematic) rather than part of the static world.</summary>
    public bool Dynamic { get; }
    internal int DynamicSlot=-1;
    /// <summary>The collider and its node made as new for another moving body (CollisionWorld.TrackMovingBody).</summary>
    internal void Reuse(uint bodyId, ushort bodyLayer, Vector3 at, Quaternion q)
    {
        Id = bodyId; layer = bodyLayer; Life++; Surface = -1; DynamicSlot = -1;
        transform.Reuse(bodyLayer, at, q);
        world.TouchLayer(layer);
        world.Register(this);
    }
    public void SetCapsule(float height,float radius)
    {
        using Shape shape = CollisionWorld.Capsule(height,radius);
        world.Bodies.SetShape(Id,shape,false,Activation.DontActivate);
        world.TouchLayer(layer);
    }
    internal void Synchronize()
    {
        world.TouchBody(Id,layer);
        bool added = world.Bodies.IsAdded(Id);
        if (!transform.IsActiveInHierarchy) { if (added) world.Bodies.RemoveBody(Id); return; }
        world.Bodies.SetPositionAndRotationWhenChanged(Id,CollisionWorld.Native(transform.position),CollisionWorld.Native(transform.rotation),Activation.DontActivate);
        if (!added) world.Bodies.AddBody(Id,Activation.DontActivate);
    }
    public void Dispose() { world.TouchBody(Id,layer); world.Remove(Id); }
}

public partial class CollisionWorld : IDisposable
{
    // Queries select their world through the execution context, including child worker tasks.
    private static readonly AsyncLocal<CollisionWorld> active = new();
    public static CollisionWorld Current => active.Value ?? throw new InvalidOperationException("No collision world is active in this execution context.");
    private static readonly object factoryLock = new();
    private static int factoryUsers;
    private readonly BroadPhaseLayerInterfaceTable layers;
    private readonly ObjectLayerPairFilterTable pairs;
    private readonly ObjectVsBroadPhaseLayerFilterTable broad;
    private readonly PhysicsSystem system;
    internal readonly BodyInterface Bodies;
    private readonly NarrowPhaseQuery query;
    /// <summary>The collider of each body, by the body's index (its id less the sequence number), made at the world's size:
    /// registering and looking up never allocate (a dictionary here grew now and then, by when Jolt's ids came round).</summary>
    private readonly ColliderTable nodes;
    private readonly Dictionary<string,CollisionNode> groups = new(StringComparer.Ordinal);
    private readonly CollisionNode scene;
    private readonly CollisionWorld previous;
    private bool disposed;

    /// <summary>Capacities for worlds created from now on. Raise them before building a world for an unusually large crowd.</summary>
    public static CollisionLimits Limits { get; set; } = CollisionLimits.Default;
    private readonly CollisionLimits limits;

    public CollisionWorld(params ReadOnlySpan<CollisionLayerPair> collisions)
    {
        lock (factoryLock)
        {
            if (factoryUsers++ == 0) { Jolt.RegisterDefaultAllocator(); Factory.Instance = Factory.Create(); Jolt.RegisterTypes(); }
        }
        layers = BroadPhaseLayerInterfaceTable.Create(64,1);
        pairs = ObjectLayerPairFilterTable.Create(64);
        for (ushort i = 0; i < 64; i++) layers.MapObjectToBroadPhaseLayer(i,0);
        foreach (var pair in collisions) pairs.EnableCollision(pair.First, pair.Second);
        broad = ObjectVsBroadPhaseLayerFilterTable.Create(layers,1,pairs,64);
        limits = Limits;
        bodyRevisions = new int[limits.Bodies];
        nodes = new ColliderTable(limits.Bodies);
        system = PhysicsSystem.Create();
        system.Init((uint)limits.Bodies,0,(uint)limits.BodyPairs,(uint)limits.ContactConstraints,layers,broad,pairs);
        Bodies = system.GetBodyInterface();
        query = system.GetNarrowPhaseQuery();
        CreateQuerySettings();
        scene = new CollisionNode(this, "Level collision");
        previous = active.Value;
        active.Value = this;
    }
    // How often a body of each object layer has been added, removed, moved or reshaped by hand, and how often
    // each body has had a hand on it at all, by its index among the solver's bodies. The counts stand apart from
    // the bodies' own objects: the job threads read those all the time, and a write would empty their caches of them.
    private readonly int[] layerRevisions = new int[64];
    private int[] bodyRevisions;
    private const uint BodyIndex = 0x7fffff;
    internal void TouchLayer(ushort layer) => layerRevisions[layer & 63]++;
    internal void TouchBody(uint body) => bodyRevisions[body & BodyIndex]++;
    internal void TouchBody(uint body, ushort layer) { TouchBody(body); TouchLayer(layer); }
    internal int RevisionOf(uint body) => bodyRevisions[body & BodyIndex];
    /// <summary>
    /// Counts what has been done by hand to the bodies of the layers in the mask: one added, removed, moved or
    /// reshaped. What the solver moves does not count. A query's answer about those layers, given once, still
    /// holds for the same query while the count has not changed and the solver has not stepped.
    /// </summary>
    public int Revision(int layerMask)
    {
        int sum = 0;
        for (int layer = 0; layer < 32; layer++)
            if ((layerMask & (1 << layer)) != 0) sum += layerRevisions[layer];
        return sum;
    }
    internal static float3 Native(Vector3 v) => new(v.x,v.y,v.z);
    internal static floatQuat Native(Quaternion q) => new(q.x,q.y,q.z,q.w);
    internal static Vector3 Managed(float3 v) => new(v.X,v.Y,v.Z);
    internal static Shape Capsule(float height,float radius) => height <= 2*radius ? (Shape)SphereShape.Create(radius) : CapsuleShape.Create(height*.5f-radius,radius);
    internal static Shape Box(Vector3 half) => BoxShape.Create(Native(half),Math.Min(.01f,Math.Min(half.x,Math.Min(half.y,half.z))*.25f));
    internal void Register(Collider c) => nodes[c.Id] = c;
    internal bool Has(uint id) => nodes.TryGetValue(id, out _);
    /// <summary>What pulls every body, in m/s² (0, -9.81, 0 from the start). A body's own share is its gravity factor.</summary>
    public Vector3 Gravity { get => Managed(system.GetGravity()); set => system.SetGravity(Native(value)); }
    public CollisionNode CreateNode(string name)=>new(this,name);
    internal void Remove(uint id)
    {
        if (!nodes.TryRemove(id,out var collider)) return;
        if (collider.Dynamic)
        {
            for (int i = constraints.Count - 1; i >= 0; i--)
                if (constraints[i].Connects(id)) constraints[i].Dispose();
            for (int i = vehicles.Count - 1; i >= 0; i--)
                if (vehicles[i].BodyId == id) vehicles[i].Dispose();
            collider.Jointed?.Drop(collider);
            if(collider.DynamicSlot>=0)
            {
                int last=dynamicColliders.Count-1;
                var tail=dynamicColliders[last];
                dynamicColliders[collider.DynamicSlot]=tail;
                tail.DynamicSlot=collider.DynamicSlot;
                dynamicColliders.RemoveAt(last);
                collider.DynamicSlot=-1;
                if(collider.transform.HoldsOnly(collider))releasedBodies.Add(collider);
            }
            if(collider.Group is {} group){collider.Group=null;LeaveGroup(group);}
        }
        if (Bodies.IsAdded(id)) Bodies.RemoveBody(id);
        Bodies.DestroyBody(id);
    }
    public static Vector3 ReadPoint(JsonElement a) => new(a[0].GetSingle(),a[1].GetSingle(),a[2].GetSingle());
    public void LoadCollision(string collisionPath)
    {
        using var input = File.OpenRead(collisionPath);
        using var data = JsonDocument.Parse(input);
        foreach (var item in data.RootElement.GetProperty("colliders"u8).EnumerateArray())
        {
            var node = new CollisionNode(this, item.GetProperty("name"u8).GetString()) { layer = item.GetProperty("layer"u8).GetInt32() };
            var group = item.GetProperty("group"u8).GetString();
            var root = scene;
            if (!string.IsNullOrEmpty(group) && !groups.TryGetValue(group,out root))
            {
                root = groups[group] = new CollisionNode(this, group);
                root.SetParent(scene,false);
            }
            node.SetParent(root,false);
            var rot = item.GetProperty("rotation"u8);
            node.SetPositionAndRotation(ReadPoint(item.GetProperty("position"u8)),new Quaternion(rot[0].GetSingle(),rot[1].GetSingle(),rot[2].GetSingle(),rot[3].GetSingle()));
            bool trigger = item.GetProperty("trigger"u8).GetBoolean();
            Collider collider;
            switch (item.GetProperty("kind"u8).GetString())
            {
                case "box": collider=node.AddBox(ReadPoint(item.GetProperty("size"u8)),trigger); break;
                case "capsule": collider=node.AddCapsule(item.GetProperty("height"u8).GetSingle(),item.GetProperty("radius"u8).GetSingle(),trigger); break;
                case "sphere": collider=node.AddSphere(item.GetProperty("radius"u8).GetSingle(),trigger); break;
                case "mesh":
                    var vert = item.GetProperty("vertices"u8);
                    var index = item.GetProperty("indices"u8);
                    var vertices = new float3[vert.GetArrayLength()];
                    var triangles = new IndexedTriangle[index.GetArrayLength()/3];
                    int n = 0;
                    foreach (var p in vert.EnumerateArray()) vertices[n++] = Native(ReadPoint(p));
                    n = 0;
                    var iter = index.EnumerateArray();
                    while (iter.MoveNext())
                    {
                        uint a = iter.Current.GetUInt32(); iter.MoveNext(); uint b = iter.Current.GetUInt32(); iter.MoveNext();
                        triangles[n++] = IndexedTriangle.Create(a,b,iter.Current.GetUInt32(),0);
                    }
                    collider = node.AddMesh(vertices, triangles, trigger);
                    break;
                default: throw new InvalidDataException("Unknown collider kind in "+collisionPath);
            }
            collider.Surface=item.GetProperty("surface"u8).GetInt32();
        }
        OptimizeBroadPhase();
    }
    /// <summary>Finish bulk insertion before starting concurrent scene queries.</summary>
    public void OptimizeBroadPhase() => system.OptimizeBroadPhase();
    public CollisionNode GetGroup(string name) => groups[name];
    public bool TryGetGroup(string name, out CollisionNode group) => groups.TryGetValue(name, out group);
    public void SetGroupActive(string group,bool enabled) => groups[group].SetActive(enabled);
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        while (vehicles.Count > 0) vehicles[^1].Dispose();
        while (constraints.Count > 0) constraints[^1].Dispose();
        scene.Dispose();
        for (int i = 0; i < nodes.Capacity; i++) if (nodes.At(i) is Collider left) Remove(left.Id);
        DisposeQuerySettings();
        ReleaseDynamics();
        system.Dispose(); ReleaseContacts(); broad.Dispose(); pairs.Dispose(); layers.Dispose();
        if (active.Value == this) active.Value = previous;
        lock (factoryLock)
        {
            if (--factoryUsers == 0) { Jolt.UnregisterTypes(); Factory.DestroyInstance(); }
        }
    }
}

/// <summary>
/// Colliders by Jolt body id (<see cref="CollisionWorld"/>): an array by the id's body index, each entry checked against
/// the whole id (the sequence number in the top bits tells a reused index apart). Written on the thread that adds and
/// removes bodies; read from the query threads (a reference read is atomic). Throws on a missing id, as a dictionary did.
/// </summary>
internal sealed class ColliderTable
{
    private const uint Index = 0x7fffff;
    private readonly Collider[] items;

    public ColliderTable(int capacity) => items = new Collider[capacity];

    public int Capacity => items.Length;

    public Collider At(int index) => items[index];

    public Collider this[uint id]
    {
        get => TryGetValue(id, out var c) ? c : throw new KeyNotFoundException($"No collider for body {id:X8}.");
        set => items[id & Index] = value;
    }

    public bool TryGetValue(uint id, out Collider collider)
    {
        uint i = id & Index;
        collider = i < (uint)items.Length ? items[i] : null;
        if (collider != null && collider.Id == id) return true;
        collider = null;
        return false;
    }

    public bool TryRemove(uint id, out Collider collider)
    {
        if (!TryGetValue(id, out collider)) return false;
        items[id & Index] = null;
        return true;
    }
}
