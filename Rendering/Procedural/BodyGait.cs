using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>Per-character state of the gait: phase, blends, springs and planted feet.</summary>
public struct BodyGait
{
    public bool Known;
    public int Life, Shots;
    public double Time, FootTime;
    public Vector3 Position, Velocity;
    public float Stride, GroundBlend, Air, UnsupportedTime, Crouch, Aim, Armed;
    public float LowerYaw, Forward, Side, Kick, KickVelocity;
    public float StrideLength, Up, Duck, DuckVelocity, Seed, FootDrop, FootDropVelocity, Kneel;
    public Vector2 Tilt, Acceleration;
    public Vector3 HeadTurn, HeadTurnVelocity;
    public float HeadTime, Swim, SwimPhase;
    /// <summary>The limp and the unsteadiness, eased toward the input.</summary>
    public float Limp, Unsteady;
    public bool LimpLeft;
    /// <summary>When the last shot was fired (clock seconds): the gun stays up and on target for a while after it.</summary>
    public double ShotTime;
    /// <summary>Each foot's hold on the ground.</summary>
    public FootPlant Left, Right;
}

/// <summary>A foot held where it came down, so it does not slide under the body.</summary>
public struct FootPlant
{
    /// <summary>The foot's place in the world while it is down.</summary>
    public Matrix Anchor;
    /// <summary>Down; or being let go, eased back to the stride.</summary>
    public bool Planted, Releasing;
    /// <summary>How much the hold has the foot (0..1).</summary>
    public float Weight;
}
