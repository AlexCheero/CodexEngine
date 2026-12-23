using System.Numerics;
using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Saves;

namespace PondSample;

/// <summary>The collision layers. The scenery (0) needs no pair with itself.</summary>
public static class Layers
{
    public const byte World = 0, Things = 1, Walker = 2;
    public const int Solid = 1 << World | 1 << Things;
}

/// <summary>Who walks about: where they look, how they move. The entity stands at their feet.</summary>
[Saved]
public struct Walker : IComponent
{
    /// <summary>Radians. 0 looks along -Z; yaw grows to the left, pitch upward.</summary>
    [Degrees] public float Yaw, Pitch;
    [Tooltip("Metres a second"), Range(0, 20)] public float Speed;
    [Range(0, 20)] public float JumpSpeed;
    [Tooltip("Metres from the feet to the eyes"), Range(.5f, 2.5f)] public float EyeHeight;
    [Tooltip("Balls lying about before the oldest is taken away"), Range(1, 200)] public int MostBalls;
    /// <summary>Upward speed: what gravity has made of a jump.</summary>
    public float Rise;
    static Walker Default => new() { Speed = 4, JumpSpeed = 4.6f, EyeHeight = 1.65f, MostBalls = 24 };

    public readonly Quaternion Facing => Quaternion.CreateFromYawPitchRoll(Yaw, Pitch, 0);
}

/// <summary>What the walker is asked to do in this tick. Written by whoever plays them; <see cref="PondSession.Tick"/> forgets the presses.</summary>
public struct WalkerInput : IComponent
{
    /// <summary>Right and ahead, no longer than 1.</summary>
    public Vector2 Move;
    public bool Jump, Use, Throw;
}

/// <summary>Where a new game puts the walker, and which way they look.</summary>
public struct SpawnPoint : IComponent { }

/// <summary>A door leaf that can be opened by hand. It moves by the motor of the <c>HingeJoint</c> beside it, so a crate in the way stops it.</summary>
[Saved]
public struct Door : IComponent
{
    public bool Open;
    [Tooltip("Degrees"), Range(-180, 180)] public float OpenAngle;
    static Door Default => new() { OpenAngle = 90 };
}

/// <summary>Its <c>LocalLight</c> hangs on the entity: a light has a place of its own in the world, which <see cref="LanternSystem"/> keeps here.</summary>
public struct Lantern : IComponent
{
    [Tooltip("From the entity, in its space")] public Vector3 Offset;
}

/// <summary>It makes a splash as it falls into water.</summary>
public struct Splashes : IComponent
{
    /// <summary>It was in the water at the last tick.</summary>
    public bool In;
}

/// <summary>A ball the walker threw.</summary>
[Saved]
public struct Thrown : IComponent
{
    /// <summary>Counted up: the lowest is the oldest.</summary>
    public int Number;
    /// <summary>At the last tick: a ball whose speed changes at once has hit something.</summary>
    public Vector3 Velocity;
}

/// <summary>The speed a body starts with, as soon as it is there.</summary>
[NotAuthored]
public struct Launch : IComponent
{
    public Vector3 Velocity;
}

/// <summary>Where a thing stands and how it moves: only in saves, the body has it in play.</summary>
[Saved, NotAuthored]
public struct ThingPlace : IComponent
{
    public Vector3 Position, Velocity, Turning;
    public Quaternion Rotation;
}

public enum CueKind : byte { Splash, Knock, Door, Throw }

/// <summary>
/// Something to see and hear, an entity of its own. The simulation only says that it happened; the client plays it and takes it
/// away (a game without one deletes them).
/// </summary>
[NotAuthored]
public struct Cue : IComponent
{
    public CueKind Kind;
    public Vector3 Point, Normal;
    /// <summary>0 to 1.</summary>
    public float Strength;

    public static void Add(EcsWorld world, CueKind kind, Vector3 point, Vector3 normal, float strength) =>
        world.Add(world.Create(), new Cue { Kind = kind, Point = point, Normal = normal, Strength = Math.Clamp(strength, 0, 1) });
}
