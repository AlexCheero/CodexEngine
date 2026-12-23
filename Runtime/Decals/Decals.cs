using System.Numerics;
using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Decals;

/// <summary>
/// A picture laid on whatever surface lies in the box about the entity: a poster, a stain, a painted line, a hole. It is thrown
/// along the entity's -Z, with the picture's right along +X and its top along +Y (<see cref="DecalPlace.On"/> turns an entity so
/// for a point of a surface). Drawn by a frame that has decals (<c>FrameExtras.Decals</c>) after the solid things and before
/// what is seen through; moving the entity moves it.
/// </summary>
public struct Decal : IComponent
{
    [Tooltip("What it shows: a look of the decal library")] public Symbol Look;
    [Box, Tooltip("Half the box: the picture's half width and height, and how far in front and behind it finds surfaces")] public Vector3 HalfSize;
    [Tooltip("Multiplies the picture's colours")] public Vector3 Tint;
    [Range(0, 1)] public float Opacity;
    [Tooltip("Light it gives off itself: linear, times the picture's colour")] public Vector3 Emission;
    [Tooltip("Higher ones lie over lower ones, and are the last to go when there are too many")] public short Priority;
    [Range(0, 7), Tooltip("The layer a surface can refuse")] public byte Layer;
    [Tooltip("Which of the look's pictures, counted round; the same number gives the same one")] public byte Variant;
    static Decal Default => new() { HalfSize = new(.5f, .5f, .25f), Tint = Vector3.One, Opacity = 1 };
}

/// <summary>Beside a <see cref="Decal"/>: it lasts from <see cref="Start"/> for <see cref="Duration"/> seconds on the <see cref="DecalClock"/>, then <see cref="DecalLifeSystem"/> deletes its entity.</summary>
[NotAuthored]
public struct DecalLife : IComponent
{
    public float Start, Duration;
    /// <summary>Seconds at the end over which it goes out.</summary>
    public float Fade;

    /// <summary>How much of it is left to see.</summary>
    public readonly float Strength(float now) => DecalPool.Strength(now, Start, Duration, Fade);
}

/// <summary>On an entity with a mesh: decals of these layers do not lie on it (bit 0: layer 0). A walker keeps the road's paint off its boots.</summary>
public struct DecalRefusal : IComponent
{
    public byte Layers;
    static DecalRefusal Default => new() { Layers = 255 };
}

/// <summary>The time decals' lives are measured against. Whoever owns the world sets <see cref="Now"/> before it ticks.</summary>
public sealed class DecalClock
{
    public float Now;
}

/// <summary>Deletes the entities of decals whose time is over. Needs the world's <see cref="DecalClock"/>.</summary>
[System(ESystemCategory.Update)]
public sealed class DecalLifeSystem : EcsSystem
{
    readonly DecalClock clock;
    readonly FilterRows<DecalLife> lives;

    public DecalLifeSystem(EcsWorld world)
    {
        clock = world.Service<DecalClock>();
        lives = world.Filter().With<DecalLife>().Build().Rows<DecalLife>();
        Declare().Read<DecalLife>().Write<Decal>();
    }

    public override void Tick(EcsWorld world)
    {
        CompleteDependency();
        EntityCommandBuffer commands = null;
        foreach (var row in lives)
        {
            if (clock.Now - row.Item1.Start < row.Item1.Duration) continue;
            commands ??= world.CreateCommandBuffer();
            commands.Delete(row.Id);
        }
    }
}

/// <summary>Turns a point of a surface into a decal's place.</summary>
public static class DecalPlace
{
    /// <summary>The rotation of a decal lying on a surface of this unit normal, turned about it by <paramref name="spin"/> radians. Upright on a wall when it is 0.</summary>
    public static Quaternion On(Vector3 normal, float spin = 0)
    {
        var up = MathF.Abs(normal.Y) > .99f ? Vector3.UnitZ : Vector3.UnitY;
        var right = Vector3.Normalize(Vector3.Cross(up, normal));
        return Along(right, normal, spin);
    }

    /// <summary>The same with the picture's top as near to <paramref name="top"/> as the surface lets it (a drag mark along a way).</summary>
    public static Quaternion On(Vector3 normal, Vector3 top)
    {
        var right = Vector3.Cross(top, normal);
        return right.LengthSquared() < 1e-8f ? On(normal) : Along(Vector3.Normalize(right), normal, 0);
    }

    static Quaternion Along(Vector3 right, Vector3 normal, float spin)
    {
        var up = Vector3.Cross(normal, right);
        var turned = Quaternion.CreateFromRotationMatrix(new Matrix4x4(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, normal.X, normal.Y, normal.Z, 0, 0, 0, 0, 1));
        return spin == 0 ? turned : Quaternion.Normalize(Quaternion.CreateFromAxisAngle(normal, spin) * turned);
    }
}
