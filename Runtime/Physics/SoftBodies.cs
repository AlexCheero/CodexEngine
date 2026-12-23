using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Brutal.JoltApi;
using Brutal.Numerics;
using N = System.Numerics;
using NativeVertex = Brutal.JoltApi.SoftBodyVertex;

namespace CodexEngine.Runtime;

/// <summary>What a soft body is made of. A give is how much it stretches per newton: 0 not at all, 1e-6 firm, 1e-3 rubber.</summary>
public struct SoftMaterial()
{
    /// <summary>Kilograms of the whole, spread evenly over its vertices.</summary>
    public float Mass = 1;
    /// <summary>How much its edges, its diagonals and its folds give.</summary>
    public float Stretch = 1e-7f, Shear = 1e-6f, Bend = 1e-4f;
    /// <summary>Each vertex also keeps within its first distance from the nearest pinned one, so that a long cloth does not sag. 0: does not; 1: exactly that far.</summary>
    public float Tether = 1.05f;
}

/// <summary>
/// The mesh of soft bodies, made once and shared by all that are the same: which vertices are joined, how much each edge
/// gives, which are pinned. Vertices of the mesh at one place (a render mesh's seams) are one to the solver.
/// </summary>
public sealed class SoftMesh : IDisposable
{
    internal SoftBodySharedSettings Settings;
    /// <summary>The solver's vertex of each vertex of the mesh.</summary>
    internal readonly int[] Solver;
    internal readonly int[] Triangles;
    internal readonly int[] Pins;
    internal readonly N.Vector3[] PinPlaces;
    public int VertexCount => Solver.Length;
    /// <summary>The triangles as they were given, for drawing.</summary>
    public ReadOnlySpan<int> Indices => indices;
    private readonly int[] indices;
    internal int SolverCount { get; }

    /// <param name="pinned">The vertices that only <see cref="SoftBody.MovePins"/> moves; empty: none.</param>
    public SoftMesh(ReadOnlySpan<N.Vector3> positions, ReadOnlySpan<int> indices, ReadOnlySpan<bool> pinned, in SoftMaterial material)
    {
        if (indices.Length < 3 || indices.Length % 3 != 0) throw new ArgumentException("A soft mesh is triangles.", nameof(indices));
        if (pinned.Length != 0 && pinned.Length != positions.Length) throw new ArgumentException("A pin for every vertex, or none.", nameof(pinned));
        this.indices = indices.ToArray();
        Solver = new int[positions.Length];
        var places = new Dictionary<N.Vector3, int>(positions.Length);
        var points = new List<N.Vector3>();
        var held = new List<bool>();
        for (int i = 0; i < positions.Length; i++)
        {
            if (!places.TryGetValue(positions[i], out int at)) { places[positions[i]] = at = points.Count; points.Add(positions[i]); held.Add(false); }
            Solver[i] = at;
            if (pinned.Length != 0 && pinned[i]) held[at] = true;
        }
        SolverCount = points.Count;
        float lightness = points.Count / Math.Max(1e-4f, material.Mass);
        var vertices = new SoftBodySharedSettings.Vertex[points.Count];
        var pins = new List<int>();
        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i].Position = new float3(points[i].X, points[i].Y, points[i].Z);
            vertices[i].InvMass = held[i] ? 0 : lightness;
            if (held[i]) pins.Add(i);
        }
        Pins = pins.ToArray();
        PinPlaces = new N.Vector3[Pins.Length];
        for (int i = 0; i < Pins.Length; i++) PinPlaces[i] = points[Pins[i]];
        var triangles = new List<int>(indices.Length);
        Settings = SoftBodySharedSettings.Create();
        Settings.SetVertices(vertices);
        for (int i = 0; i < indices.Length; i += 3)
        {
            int a = Solver[indices[i]], b = Solver[indices[i + 1]], c = Solver[indices[i + 2]];
            if (a == b || b == c || a == c) continue;
            triangles.Add(a); triangles.Add(b); triangles.Add(c);
            var face = new SoftBodySharedSettings.Face();
            face.Vertex[0] = (uint)a; face.Vertex[1] = (uint)b; face.Vertex[2] = (uint)c;
            Settings.AddFace(ref face);
        }
        Triangles = triangles.ToArray();
        bool tethered = material.Tether > 0 && Pins.Length > 0;
        ReadOnlySpan<SoftBodySharedSettings.VertexAttributes> attributes =
        [
            new()
            {
                Compliance = material.Stretch, ShearCompliance = material.Shear, BendCompliance = material.Bend,
                LRAType = tethered ? SoftBodySharedSettings.LRAType.EuclideanDistance : SoftBodySharedSettings.LRAType.None,
                LRAMaxDistanceMultiplier = Math.Max(1, material.Tether)
            }
        ];
        Settings.CreateConstraints(attributes, SoftBodySharedSettings.BendType.Distance, 8 * Mathf.Deg2Rad);
        Settings.Optimize();
    }

    /// <summary>A sheet of <paramref name="columns"/> by <paramref name="rows"/> squares about the middle of the xy plane, its top row first.</summary>
    public static SoftMesh Sheet(float width, float height, int columns, int rows, Func<int, int, bool> pinned, in SoftMaterial material)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1); ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        var positions = new N.Vector3[(columns + 1) * (rows + 1)];
        var pins = new bool[positions.Length];
        for (int y = 0, v = 0; y <= rows; y++)
            for (int x = 0; x <= columns; x++, v++)
            {
                positions[v] = new(width * ((float)x / columns - .5f), height * (.5f - (float)y / rows), 0);
                pins[v] = pinned != null && pinned(x, y);
            }
        var indices = new int[columns * rows * 6];
        for (int y = 0, i = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
            {
                int a = y * (columns + 1) + x, b = a + 1, c = a + columns + 1, d = c + 1;
                // (the diagonals alternate, so that the sheet folds the same to both sides)
                if (((x + y) & 1) == 0) { indices[i++] = a; indices[i++] = c; indices[i++] = b; indices[i++] = b; indices[i++] = c; indices[i++] = d; }
                else { indices[i++] = a; indices[i++] = c; indices[i++] = d; indices[i++] = a; indices[i++] = d; indices[i++] = b; }
            }
        return new SoftMesh(positions, indices, pins, in material);
    }

    /// <summary>Bodies already made of it keep what they need.</summary>
    public void Dispose() { if (!Settings.IsNull()) Settings.Dispose(); Settings = default; }
}

/// <summary>How a soft body moves.</summary>
public struct SoftMotion()
{
    /// <summary>The share of its speed lost in a second.</summary>
    public float Damping = .1f;
    public float GravityFactor = 1, Friction = .2f;
    /// <summary>How thick it is to what it touches, in metres.</summary>
    public float Thickness = .01f;
    /// <summary>What blows a closed mesh up, as the gas inside has it (n·R·T in N·m). 0 for a cloth.</summary>
    public float Pressure;
    /// <summary>More are stiffer and cost more.</summary>
    public int Iterations = 5;
}

/// <summary>
/// A cloth, a rope net or a cushion in a <see cref="CollisionWorld"/>. It collides with rigid bodies and the scene, not with
/// itself or other soft bodies. <see cref="CollisionWorld.CreateSoftBody"/>.
/// </summary>
public sealed class SoftBody : IDisposable
{
    private readonly CollisionWorld world;
    private readonly SoftMesh mesh;
    private readonly RigidBody body;
    private readonly N.Vector3[] normals;

    internal SoftBody(CollisionWorld world, SoftMesh mesh, RigidBody body)
    {
        this.world = world; this.mesh = mesh; this.body = body;
        normals = new N.Vector3[mesh.SolverCount];
    }

    /// <summary>It as any other body, for what a query hits and for its speed. Its rotation is always none.</summary>
    public RigidBody Body => body;
    public bool IsLive => body.InWorld;
    public int VertexCount => mesh.VertexCount;
    public ReadOnlySpan<int> Indices => mesh.Indices;
    public bool IsSleeping => body.IsSleeping;

    /// <summary>The solver's own vertices, in place. Only between steps.</summary>
    private Span<NativeVertex> Vertices(out N.Vector3 origin)
    {
        origin = CollisionWorld.Managed(world.Bodies.GetCenterOfMassPosition(body.Id)).ToNumerics();
        var native = world.BodyOf(body.Id).GetMotionPropertiesUnchecked();
        var vertices = new SoftBodyMotionProperties { Pointer = new SoftBodyMotionProperties.Handle(native.Pointer.Value) }.GetVertices();
        return MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(vertices), vertices.Length);
    }

    private static N.Vector3 Of(float3 v) => new(v.X, v.Y, v.Z);
    private static float3 Of(N.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>
    /// The mesh's vertices where the last step left them, in the world, and their normals (either may be empty). Allocates
    /// nothing: write straight into what is drawn from.
    /// </summary>
    public void CopyVertices(Span<N.Vector3> positions, Span<N.Vector3> normals)
    {
        if (!IsLive) return;
        var vertices = Vertices(out var origin);
        var map = mesh.Solver;
        if (!positions.IsEmpty) for (int i = 0; i < map.Length; i++) positions[i] = origin + Of(vertices[map[i]].Position);
        if (normals.IsEmpty) return;
        var sums = this.normals;
        Array.Clear(sums);
        var triangles = mesh.Triangles;
        for (int i = 0; i < triangles.Length; i += 3)
        {
            var a = Of(vertices[triangles[i]].Position);
            var n = N.Vector3.Cross(Of(vertices[triangles[i + 1]].Position) - a, Of(vertices[triangles[i + 2]].Position) - a);
            sums[triangles[i]] += n; sums[triangles[i + 1]] += n; sums[triangles[i + 2]] += n;
        }
        for (int i = 0; i < sums.Length; i++) sums[i] = sums[i].LengthSquared() > 1e-20f ? N.Vector3.Normalize(sums[i]) : N.Vector3.UnitY;
        for (int i = 0; i < map.Length; i++) normals[i] = sums[map[i]];
    }

    /// <summary>
    /// The next <paramref name="dt"/> seconds of steps carry the pinned vertices to where the mesh has them when it stands at
    /// this place. Call it every step, or they go on at the speed they had.
    /// </summary>
    public void MovePins(N.Vector3 position, N.Quaternion rotation, float scale, float dt)
    {
        if (!IsLive || mesh.Pins.Length == 0 || !(dt > 0)) return;
        var vertices = Vertices(out var origin);
        bool moves = false;
        for (int i = 0; i < mesh.Pins.Length; i++)
        {
            ref var pin = ref vertices[mesh.Pins[i]];
            var way = position + N.Vector3.Transform(mesh.PinPlaces[i] * scale, rotation) - (origin + Of(pin.Position));
            if (way.LengthSquared() < 1e-10f) { pin.Velocity = default; continue; }
            pin.Velocity = Of(way / dt);
            moves = true;
        }
        if (moves) world.Bodies.ActivateBody(body.Id);
    }

    /// <summary>
    /// Air that moves at <paramref name="wind"/> m/s pushes every triangle that stands across it for <paramref name="dt"/>
    /// seconds; still air (zero) slows what moves through it. <paramref name="share"/>: 1 as a tight cloth, less for a net.
    /// </summary>
    public void Blow(N.Vector3 wind, float share, float dt)
    {
        if (!IsLive || !(dt > 0) || !(share > 0) || wind == default && IsSleeping) return;
        const float air = 1.2f;
        var vertices = Vertices(out _);
        var triangles = mesh.Triangles;
        for (int i = 0; i < triangles.Length; i += 3)
        {
            ref var a = ref vertices[triangles[i]];
            ref var b = ref vertices[triangles[i + 1]];
            ref var c = ref vertices[triangles[i + 2]];
            N.Vector3 at = Of(a.Position), normal = N.Vector3.Cross(Of(b.Position) - at, Of(c.Position) - at);
            float twice = normal.Length();
            if (twice < 1e-10f) continue;
            normal /= twice;
            var past = wind - (Of(a.Velocity) + Of(b.Velocity) + Of(c.Velocity)) / 3;
            float across = N.Vector3.Dot(past, normal);
            // ½ρ·area·v² to three vertices; never more in one step than carries them along with the air
            float push = .5f * air * share * twice * .5f * past.Length() * dt / 3;
            Push(ref a, normal * across, push); Push(ref b, normal * across, push); Push(ref c, normal * across, push);
        }
        if (wind != default) world.Bodies.ActivateBody(body.Id);
    }

    private static void Push(ref NativeVertex vertex, N.Vector3 along, float push)
    {
        if (vertex.InvMass > 0) vertex.Velocity = Of(Of(vertex.Velocity) + along * Math.Min(push * vertex.InvMass, .25f));
    }

    public void Dispose() { if (body.InWorld) body.Dispose(); }
}

public partial class CollisionWorld
{
    internal Body BodyOf(uint id) => system.GetBodyLockInterfaceNoLock().TryGetBody(id);

    /// <summary>
    /// A soft body of <paramref name="mesh"/> at a place, in a collision layer. Hundreds of vertices are cheap, thousands are not.
    /// </summary>
    public SoftBody CreateSoftBody(SoftMesh mesh, Vector3 position, Quaternion rotation, ushort layer, in SoftMotion motion)
    {
        using var settings = SoftBodyCreationSettings.Create(mesh.Settings, Native(position), Native(rotation), layer);
        settings.SetLinearDamping(motion.Damping);
        settings.SetGravityFactor(motion.GravityFactor);
        settings.SetFriction(motion.Friction);
        settings.SetVertexRadius(motion.Thickness);
        settings.SetPressure(motion.Pressure);
        settings.SetNumIterations((uint)Math.Max(1, motion.Iterations));
        // (so its vertices are the world's turned, and hits come from both sides of it)
        settings.SetMakeRotationIdentity(true);
        settings.SetUpdatePosition(true);
        settings.SetFacesDoubleSided(true);
        uint id = Bodies.CreateAndAddSoftBody(settings, Activation.Activate);
        return new SoftBody(this, mesh, TrackMovingBody(id, position, Quaternion.identity, layer, null));
    }
}
