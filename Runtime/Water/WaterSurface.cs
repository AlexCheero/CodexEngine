using System.Numerics;
using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Waters;

/// <summary>
/// The surface of a sea, a lake or a pool, lying level at the entity's height: how far it reaches and how it moves. What floats
/// asks <see cref="WaterField"/>; a frame with water (<c>FrameExtras.Water</c>) draws it, coloured by a <see cref="WaterLook"/> beside this.
/// </summary>
public struct WaterSurface : IComponent
{
    [Tooltip("Metres along the entity's x and z about its place; 0: without end")] public Vector2 Size;
    [Tooltip("The long waves, trough to crest, as sailors give them (m); 0: none"), Range(0, 30)] public float SwellHeight;
    [Tooltip("From crest to crest (m)"), Range(1, 500)] public float SwellLength;
    [Tooltip("The way they run, from +x toward +z"), Degrees] public float Direction;
    [Tooltip("How much the waves differ in direction"), Range(0, 2)] public float Spread;
    [Tooltip("0: round waves. Higher: sharp crests and flat troughs"), Range(0, 1)] public float Choppiness;
    [Tooltip("Metres a second: raises the small waves, which lean the light and move nothing"), Range(0, 40)] public float Wind;
    [Tooltip("Another number, another sea of the same kind")] public int Seed;
    static WaterSurface Default => new() { SwellHeight = .4f, SwellLength = 18, Spread = .6f, Choppiness = .5f, Wind = 5, Seed = 1 };
}

/// <summary>How a <see cref="WaterSurface"/> looks. Colours are linear.</summary>
public struct WaterLook : IComponent
{
    [Tooltip("How much of the light a metre of water takes, by colour: red goes first")] public Vector3 Absorption;
    [Tooltip("What deep water gives back of the light on it")] public Vector3 Body;
    [Tooltip("What shines through a wave with the sun behind it")] public Vector3 Glow;
    [Tooltip("How much of that colour a metre of water adds: mud and algae"), Range(0, 10)] public float Murk;
    [Tooltip("How far the waves bend what is seen through them"), Range(0, 2)] public float Refraction;
    [Tooltip("Foam where the water is shallower than this (m); 0: none"), Range(0, 10)] public float ShoreFoam;
    [Tooltip("Foam on the crests: 0 none, 1 a stormy sea"), Range(0, 1)] public float CrestFoam;
    [Tooltip("Depth over which the water's edge goes out into the ground (m)"), Range(0, 2)] public float Edge;
    public static readonly WaterLook Sea = new()
    {
        Absorption = new(.45f, .09f, .07f), Body = new(.012f, .052f, .07f), Glow = new(.012f, .075f, .06f), Murk = .12f,
        Refraction = .6f, ShoreFoam = 1.1f, CrestFoam = .35f, Edge = .12f,
    };
    static WaterLook Default => Sea;
}

/// <summary>One surface of a <see cref="WaterField"/>, as its entity had it at the last refresh.</summary>
public sealed class WaterBody
{
    public int Entity { get; internal set; }
    public WaterSurface Surface;
    public WaterLook Look;
    /// <summary>The middle of it; its height is the still water's.</summary>
    public Vector3 Place;
    /// <summary>The way its x runs over the ground (x, z).</summary>
    public Vector2 Along = Vector2.UnitX;
    public readonly WaterSwell Swell = new();

    public bool Endless => Surface.Size.X <= 0 || Surface.Size.Y <= 0;

    /// <summary>Whether it lies over (x, z).</summary>
    public bool Covers(float x, float z)
    {
        if (Endless) return true;
        var d = new Vector2(x - Place.X, z - Place.Z);
        return MathF.Abs(Vector2.Dot(d, Along)) <= Surface.Size.X * .5f && MathF.Abs(d.Y * Along.X - d.X * Along.Y) <= Surface.Size.Y * .5f;
    }

    /// <summary>The surface's height in the world over (x, z).</summary>
    public float Height(float x, float z, double seconds, out Vector3 normal) => Place.Y + Swell.Above(x, z, seconds, out normal);
}

/// <summary>
/// The waters of a world, as a service: where the surface is over a place, for swimming, boats and splashes. The simulation
/// keeps <see cref="Seconds"/> (its own time, so it is the same on every machine and on a replay); the picture draws the same water at the
/// frame's time, which should be that time too. <see cref="WaterSystem"/> fills it.
/// </summary>
public sealed class WaterField
{
    readonly List<WaterBody> bodies = new();
    int count;

    public double Seconds;
    public int Count => count;
    public WaterBody this[int body] => bodies[body];

    /// <summary>The highest surface over (x, z). False when there is no water there.</summary>
    public bool TryHeight(float x, float z, out float height, out Vector3 normal)
    {
        bool found = false;
        height = 0; normal = Vector3.UnitY;
        for (int i = 0; i < count; i++)
        {
            if (!bodies[i].Covers(x, z)) continue;
            float at = bodies[i].Height(x, z, Seconds, out var faces);
            if (found && at <= height) continue;
            found = true; height = at; normal = faces;
        }
        return found;
    }

    /// <summary>How deep a point is under the surface (m), below 0 over it; minus infinity where there is no water.</summary>
    public float Depth(Vector3 point) => TryHeight(point.X, point.Z, out float height, out _) ? height - point.Y : float.NegativeInfinity;

    /// <summary>The surface over (x, z) from the still level of one entity's water: a height function for whatever wants that alone. 0 when the entity has none.</summary>
    public float Above(int entity, float x, float z)
    {
        for (int i = 0; i < count; i++) if (bodies[i].Entity == entity) return bodies[i].Swell.Above(x, z, Seconds);
        return 0;
    }

    /// <summary>Takes the surfaces of a world's entities as they are now.</summary>
    public void Refresh(EcsWorld world, EcsFilter surfaces)
    {
        count = 0;
        foreach (int id in surfaces)
        {
            if (count == bodies.Count) bodies.Add(new WaterBody());
            var body = bodies[count++];
            ref readonly var at = ref world.Get<WorldTransform>(id);
            body.Entity = id;
            body.Surface = world.Get<WaterSurface>(id);
            body.Surface.Size *= at.Scale;
            body.Look = world.Have<WaterLook>(id) ? world.Get<WaterLook>(id) : WaterLook.Sea;
            body.Place = at.Position;
            var along = Vector3.Transform(Vector3.UnitX, at.Rotation);
            var flat = new Vector2(along.X, along.Z);
            body.Along = flat.LengthSquared() > 1e-6f ? Vector2.Normalize(flat) : Vector2.UnitX;
            body.Swell.Set(in body.Surface);
        }
    }
}

/// <summary>Fills the world's <see cref="WaterField"/> from its <see cref="WaterSurface"/>s. List it before what floats.</summary>
[System(ESystemCategory.FixedUpdate | ESystemCategory.Update)]
public sealed class WaterSystem : EcsSystem
{
    readonly WaterField field;
    readonly EcsFilter surfaces;

    public WaterSystem(EcsWorld world)
    {
        field = world.Service<WaterField>();
        surfaces = world.Filter().With<WaterSurface>().With<WorldTransform>().Build(gateSystem: false);
    }

    public override void Tick(EcsWorld world) => field.Refresh(world, surfaces);
}
