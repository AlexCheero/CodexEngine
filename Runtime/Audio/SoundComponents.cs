using CodexECS;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// The data of sound. What plays it is on the devices' side (SoundSystem), so a simulation may hold and send these without a device.
namespace CodexEngine.Sound;

/// <summary>How a sound grows quiet between its near and far distance.</summary>
public enum SoundFalloff : byte
{
    /// <summary>As in the open: half as loud at twice the distance, and then to nothing at the far end.</summary>
    Natural,
    Linear,
    /// <summary>As loud everywhere up to the far end, only panned.</summary>
    None
}

/// <summary>
/// A sound its entity makes: an engine, a fire, a radio, a shout. It starts when <see cref="Playing"/> becomes true and a
/// sound that is not a loop sets that back at its end. Needs a <see cref="WorldTransform"/> unless it is <see cref="Flat"/>.
/// </summary>
public struct SoundSource : IComponent
{
    [Tooltip("The WAV, below the game's sound folder")] public Symbol Clip;
    [Tooltip("The mixer's bus it is on; empty: the master")] public Symbol Bus;
    [Tooltip("Whether it plays as the entity appears; in the game, starts and stops it")] public bool Playing;
    public bool Loop;
    [Tooltip("In the listener's ears rather than in the world")] public bool Flat;
    public SoundFalloff Falloff;
    [Tooltip("When there are too many, the lower number stays"), Range(0, 255)] public byte Priority;
    [Range(0, 1)] public float Volume;
    [Tooltip("1 as recorded, 2 an octave up"), Range(.5f, 2)] public float Pitch;
    [Tooltip("As loud as it gets up to here, in metres"), Range(0, 1000)] public float Near;
    [Tooltip("Not heard from here on"), Range(.1f, 10000)] public float Far;
    [Tooltip("How much speed changes its pitch: 1 as in life"), Range(0, 4)] public float Doppler;
    static SoundSource Default => new() { Playing = true, Priority = 128, Volume = 1, Pitch = 1, Near = 2, Far = 40, Doppler = 0 };
}

/// <summary>The ears: one entity's, usually the camera's. It hears along its transform's -Z, as a camera looks.</summary>
public struct SoundListener : IComponent
{
    [Range(0, 2)] public float Volume;
    static SoundListener Default => new() { Volume = 1 };
}

/// <summary>
/// One sound once, where nothing lasts to make it: add it on an entity of its own, and <c>SoundSystem</c> plays it and takes the
/// entity away.
/// </summary>
[NotAuthored]
public struct SoundOnce : IComponent
{
    public Symbol Clip, Bus;
    public Vector3 Position;
    public bool Flat;
    public byte Priority;
    /// <summary>0 counts as 1, for the fields that are left alone.</summary>
    public float Volume, Pitch, Near, Far;
}

public enum ReverbPreset : byte { Room, Bathroom, Hall, Cathedral, Cave, Tunnel, Street, Forest, Underwater, Metal }
public enum ZoneShape : byte { Box, Sphere }

/// <summary>
/// A room for the ear: while the listener is in it, everything in the world sounds as in there. At its edge it blends over
/// <see cref="Blend"/> metres; where two overlap, the higher <see cref="Priority"/> lies over the other.
/// </summary>
public struct ReverbZone : IComponent
{
    public ZoneShape Shape;
    public ReverbPreset Preset;
    public byte Priority;
    [Tooltip("A box's half extents; a ball's radius is X"), Box] public Vector3 HalfExtents;
    [Tooltip("Metres outside of it over which it fades"), Range(0, 100)] public float Blend;
    [Tooltip("Times the preset's own loudness"), Range(0, 2)] public float Wet;
    static ReverbZone Default => new() { HalfExtents = new(5, 2, 5), Blend = 2, Wet = 1 };

    /// <summary>How much of it a point has: 1 inside, 0 past its blend.</summary>
    public readonly float Weight(in WorldTransform at, Vector3 point)
    {
        var local = Vector3.Transform(point - at.Position, Quaternion.Conjugate(at.Rotation));
        float outside = Shape == ZoneShape.Sphere ? local.Length() - HalfExtents.X * at.Scale
            : Vector3.Max(Vector3.Abs(local) - HalfExtents * at.Scale, Vector3.Zero).Length();
        return outside <= 0 ? 1 : Blend > 0 ? Math.Clamp(1 - outside / Blend, 0, 1) : 0;
    }
}

/// <summary>What the ear makes of where a sound is. No device in it, so a check or a simulation (who hears a shot?) may ask too.</summary>
public static class Hearing
{
    /// <summary>Metres a second.</summary>
    public const float SpeedOfSound = 343;

    /// <summary>The share of its loudness a sound has at a distance.</summary>
    public static float Gain(SoundFalloff falloff, float distance, float near, float far)
    {
        if (distance >= far) return 0;
        if (falloff == SoundFalloff.None || distance <= near) return 1;
        near = MathF.Max(near, .01f);
        float left = Math.Clamp((far - distance) / MathF.Max(far - near, 1e-4f), 0, 1);
        if (falloff == SoundFalloff.Linear) return left;
        // (by the distance, and over the last quarter of the way down to nothing, so that it does not end at once)
        return near / distance * MathF.Min(1, left * 4);
    }

    /// <summary>-1 (left) to 1 (right) for a point from ears that stand so. What is near is in both ears.</summary>
    public static float Pan(in WorldTransform ears, Vector3 point, float near)
    {
        var way = point - ears.Position;
        float distance = way.Length();
        if (distance < 1e-3f) return 0;
        float side = Vector3.Dot(way, Vector3.Transform(Vector3.UnitX, ears.Rotation)) / distance;
        return Math.Clamp(side * MathF.Min(1, distance / MathF.Max(.5f, near)), -1, 1);
    }

    /// <summary>The change of pitch by speed: above 1 as the two come together.</summary>
    public static float Doppler(Vector3 source, Vector3 sourceVelocity, Vector3 ears, Vector3 earsVelocity, float strength)
    {
        var way = ears - source;
        float distance = way.Length();
        if (strength <= 0 || distance < 1e-3f) return 1;
        way /= distance;
        // (never past the speed of sound)
        float limit = SpeedOfSound * .8f;
        float from = Math.Clamp(Vector3.Dot(sourceVelocity, way) * strength, -limit, limit), to = Math.Clamp(Vector3.Dot(earsVelocity, way) * strength, -limit, limit);
        return Math.Clamp((SpeedOfSound - to) / (SpeedOfSound - from), .5f, 2);
    }
}
