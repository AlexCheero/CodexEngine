using System.Numerics;

namespace CodexEngine.Cameras;

/// <summary>
/// A hand-held gun's inertial sight: where the gun points chases the view's line quickly (as a tank's barrel follows its
/// sight, but far faster) and never strays more than <see cref="Radius"/> of the screen's half-height from it. The game
/// aims along <see cref="Dir"/> and draws the crosshair at <see cref="Offset"/>; <see cref="Reset"/> snaps it back onto the
/// view (a scope, no gun). Presentation-side input shaping only. Allocates nothing.
/// </summary>
public struct InertialSight
{
    /// <summary>How fast the gun catches up with the view, per second (63% of the way in 1/Rate s).</summary>
    public float Rate;
    /// <summary>The farthest the crosshair strays from the screen's middle, as a share of the screen's half-height.</summary>
    public float Radius;

    public InertialSight(float rate, float radius) : this() { Rate = rate; Radius = radius; }

    /// <summary>Where the gun points (a unit vector in the world).</summary>
    public Vector3 Dir;
    /// <summary>Where <see cref="Dir"/> falls from the view's line, in tangents of the view's frame (right, up).</summary>
    public Vector2 Offset;
    /// <summary>Following (else the next <see cref="Follow"/> starts on the view's line).</summary>
    public bool Held;

    public void Reset() { Held = false; Offset = default; }

    /// <summary>One frame of <paramref name="dt"/> seconds toward <paramref name="look"/> (the view's line, recoil and sway
    /// on it) under a vertical field of view of <paramref name="fieldOfView"/> radians; returns the gun's line.</summary>
    public Vector3 Follow(Vector3 look, float dt, float fieldOfView)
    {
        if (!Held) { Dir = look; Offset = default; Held = true; return look; }
        var right = Vector3.Cross(look, Vector3.UnitY);
        if (right.LengthSquared() < 1e-6f) { Dir = look; Offset = default; return look; }
        right = Vector3.Normalize(right);
        var up = Vector3.Cross(right, look);
        var d = Vector3.Lerp(Dir, look, 1 - MathF.Exp(-Rate * dt));
        float along = Vector3.Dot(d, look);
        var o = new Vector2(Vector3.Dot(d, right), Vector3.Dot(d, up));
        float max = Radius * MathF.Tan(fieldOfView / 2);
        // (Turned more than a right angle in one frame: the sight sits on the rim on the side it was left behind.)
        if (along > 1e-3f) o /= along;
        else o = o.LengthSquared() > 1e-12f ? Vector2.Normalize(o) * max : default;
        float length = o.Length();
        if (length > max) o *= max / length;
        Offset = o;
        Dir = Vector3.Normalize(look + right * o.X + up * o.Y);
        return Dir;
    }
}
