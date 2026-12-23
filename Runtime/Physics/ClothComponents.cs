using System.Runtime.CompilerServices;
using CodexECS;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;

namespace CodexEngine.Dynamics;

/// <summary>Which vertices of a sheet its entity holds.</summary>
public enum ClothPins : byte { None, TopEdge, TopCorners, LeftEdge, LeftCorners, Corners, AllEdges }

/// <summary>
/// A cloth that hangs from its entity: a flag (LeftEdge), a curtain (TopEdge), a sail (Corners). A sheet in the entity's
/// xy plane, or a mesh the game gave <see cref="SoftMeshes"/>. Read when it is made: take the <see cref="ClothRef"/> off to
/// have it made again. What is drawn comes from <see cref="SoftBody.CopyVertices"/>.
/// </summary>
public struct Cloth : IComponent
{
    [Tooltip("A soft mesh the game registered; empty: a sheet of the size below")] public Symbol Mesh;
    [Range(.01f, 1000)] public float Width;
    [Range(.01f, 1000)] public float Height;
    [Tooltip("Squares across and down"), Range(1, 256)] public int Columns;
    [Range(1, 256)] public int Rows;
    public ClothPins Pins;
    [Tooltip("The collision layer, as the game numbers them"), Range(0, 31)] public byte Layer;
    [Tooltip("Kilograms of the whole sheet"), Range(.001f, 1e4f)] public float Mass;
    [Tooltip("How much it gives per newton: 0 not at all, .001 as rubber"), Range(0, 1)] public float Stretch;
    [Range(0, 1)] public float Bend;
    [Tooltip("The share of its speed lost in a second"), Range(0, 10)] public float Damping;
    [Range(0, 4)] public float Friction;
    [Tooltip("Metres"), Range(0, 1)] public float Thickness;
    [Range(-4, 4)] public float GravityFactor;
    [Tooltip("How much of the wind it catches: 1 tight cloth, less for a net"), Range(0, 4)] public float WindShare;
    [Tooltip("Blows a closed mesh up; 0 for a sheet"), Range(0, 1e6f)] public float Pressure;
    static Cloth Default => new()
    {
        Width = 2, Height = 1.2f, Columns = 16, Rows = 10, Pins = ClothPins.LeftEdge, Mass = .3f, Stretch = 1e-7f, Bend = 1e-4f, Damping = .1f,
        Friction = .2f, Thickness = .01f, GravityFactor = 1, WindShare = 1
    };
}

/// <summary>The soft body <see cref="ClothSystem"/> made for a <see cref="Cloth"/>.</summary>
public struct ClothRef : IComponent
{
    public SoftBody Body;
    internal SoftMesh Own;
    public readonly bool IsLive => Body != null && Body.IsLive;
    static void Cleanup(ref ClothRef c) { c.Body?.Dispose(); c.Own?.Dispose(); c = default; }
}

/// <summary>A service with the soft meshes a <see cref="Cloth.Mesh"/> names.</summary>
public sealed class SoftMeshes
{
    readonly Dictionary<Symbol, SoftMesh> meshes = new();
    public void Add(Symbol name, SoftMesh mesh) => meshes[name] = mesh;
    public SoftMesh Find(Symbol name) => meshes.TryGetValue(name, out var m) ? m : null;
}

/// <summary>
/// A service: the wind of the whole world, with gusts. The same time and place always give the same wind, so a simulation
/// that advances <see cref="Time"/> by its own ticks stays repeatable (<see cref="ClothSystem"/> does so).
/// </summary>
public sealed class Wind
{
    /// <summary>The steady wind, in m/s.</summary>
    public N.Vector3 Velocity;
    /// <summary>How much of it comes and goes, 0 to 1, and over how many metres one gust reaches.</summary>
    public float Gusts = .4f, GustSize = 12;
    public double Time;

    public N.Vector3 At(N.Vector3 place)
    {
        float speed = Velocity.Length();
        if (speed < 1e-4f || Gusts <= 0) return Velocity;
        var along = Velocity / speed;
        // Gusts travel with the wind: three waves of lengths that do not repeat together, and one across that turns it a little.
        double way = (N.Vector3.Dot(place, along) - speed * Time) / Math.Max(.1f, GustSize), side = place.X * along.Z - place.Z * along.X;
        double gust = Math.Sin(way * 2.1) * .5 + Math.Sin(way * 5.3 + side * .21) * .3 + Math.Sin(way * 11.7 + side * .47) * .2;
        double veer = Math.Sin(way * 3.7 + 1.3) * .6 + Math.Sin(way * 8.9) * .4;
        return along * (speed * (1 + Gusts * (float)gust)) + new N.Vector3(-along.Z, 0, along.X) * (speed * Gusts * .35f * (float)veer);
    }
}

/// <summary>
/// Makes the soft bodies of <see cref="Cloth"/>s, carries their pins with their entities and blows them by the <see cref="Wind"/>
/// service, when there is one. List it before PhysicsStepSystem.
/// </summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class ClothSystem : EcsSystem
{
    readonly CollisionWorld physics;
    readonly Wind wind;
    readonly SoftMeshes meshes;
    readonly EcsFilter waiting, live, requests;
    readonly ComponentsPool<Cloth> cloths;
    readonly ComponentsPool<ClothRef> refs;
    readonly List<int> ids = new();

    public ClothSystem(EcsWorld world)
    {
        physics = world.Service<CollisionWorld>();
        world.TryService(out wind);
        world.TryService(out meshes);
        waiting = world.Filter().With<Cloth>().Without<ClothRef>().Build();
        live = world.Filter().With<ClothRef>().Build();
        requests = world.Filter().With<PhysicsStepRequest>().Build(gateSystem: false);
        cloths = world.GetComponentsPool<Cloth>();
        refs = world.GetComponentsPool<ClothRef>();
    }

    public override void Tick(EcsWorld world)
    {
        ids.Clear();
        foreach (int id in live) if (!refs[id].IsLive || !cloths.Has(id)) ids.Add(id);
        foreach (int id in ids) world.Remove<ClothRef>(id);
        ids.Clear();
        foreach (int id in waiting) ids.Add(id);
        foreach (int id in ids) Make(world, id);
        float dt = EntityBodies.PendingTime(world, requests);
        if (!(dt > 0)) return;
        if (wind != null) wind.Time += dt;
        foreach (int id in live)
        {
            var body = refs[id].Body;
            ref readonly var place = ref world.Get<WorldTransform>(id);
            // (a sheet has its entity's scale in its size already)
            body.MovePins(place.Position, place.Rotation, 1, dt);
            if (cloths[id].WindShare > 0) body.Blow(wind == null ? default : wind.At(place.Position), cloths[id].WindShare, dt);
        }
    }

    void Make(EcsWorld world, int id)
    {
        Cloth c = cloths[id];
        Transforms.Refresh(world, id);
        var place = world.Get<WorldTransform>(id);
        SoftMesh mesh, own = null;
        if (c.Mesh.IsEmpty)
        {
            int columns = Math.Clamp(c.Columns, 1, 256), rows = Math.Clamp(c.Rows, 1, 256);
            var pins = c.Pins;
            bool Pinned(int x, int y) => pins switch
            {
                ClothPins.TopEdge => y == 0,
                ClothPins.TopCorners => y == 0 && (x == 0 || x == columns),
                ClothPins.LeftEdge => x == 0,
                ClothPins.LeftCorners => x == 0 && (y == 0 || y == rows),
                ClothPins.Corners => (x == 0 || x == columns) && (y == 0 || y == rows),
                ClothPins.AllEdges => x == 0 || y == 0 || x == columns || y == rows,
                _ => false
            };
            mesh = own = SoftMesh.Sheet(c.Width * place.Scale, c.Height * place.Scale, columns, rows, Pinned,
                new SoftMaterial { Mass = c.Mass, Stretch = c.Stretch, Shear = c.Stretch * 10, Bend = c.Bend });
        }
        else if ((mesh = meshes?.Find(c.Mesh)) == null) return;
        var body = physics.CreateSoftBody(mesh, Vector3.FromNumerics(place.Position), Quaternion.FromNumerics(place.Rotation), c.Layer,
            new SoftMotion { Damping = c.Damping, Friction = c.Friction, Thickness = c.Thickness, GravityFactor = c.GravityFactor, Pressure = c.Pressure });
        world.Add(id, new ClothRef { Body = body, Own = own });
    }
}
