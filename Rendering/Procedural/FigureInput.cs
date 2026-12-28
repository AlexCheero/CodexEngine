using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>What drives a body this frame. Yaw and pitch in degrees: yaw clockwise from -Z seen from above, pitch positive down.</summary>
public struct FigureInput
{
    public Vector3 Feet;
    public float Yaw, Pitch;
    public bool Grounded, Crouched, Aiming, Armed, Seated;
    public int Life;          // changes on teleports, resetting the springs
    public int Shots;         // bumps per shot fired
    /// <summary>How hard each shot kicks the arms (the gun's RecoilUp / 1.2, .5..2.5; 0 counts as 1): a magnum jumps, a .380 twitches.</summary>
    public float Recoil;
    public float Seed;
    /// <summary>The rider's pose over a seat (0..1): the hips at <see cref="RideHips"/>, hands on the grips, feet on the pegs, all in model space.</summary>
    public float Ride, RideLean;
    /// <summary>
    /// A rider's tuck (radians, more forward lean on a saddle as the speed grows): the torso goes
    /// on down over the tank by it, the head turned back up by most of it so the eyes stay on the road.
    /// </summary>
    public float RideTuck;
    /// <summary>At a car's wheel (not on a saddle): the back leans with the seat from the hips, the head stays level, the hands hold a wheel's rim.</summary>
    public bool Wheel;
    public Vector3 RideHips, RideHand, RideFoot;   // the right-hand side; the left mirrors in x
    /// <summary>
    /// Steadying the bike with a leg, per side (x: the left foot, -x in model space; y: the right): how far the foot is
    /// down on the ground at <see cref="RideGround0"/> / <see cref="RideGround1"/>, and how far the knee is out in a lean.
    /// </summary>
    public Vector2 RideDown, RideKnee;
    public Vector3 RideGround0, RideGround1;
    /// <summary>Swimming (0..1): the body lies forward in the water, arms in a crawl and legs kicking.</summary>
    public float Swim;
    /// <summary>Seconds since a punch was thrown (negative: none) and which hand (0 left, 1 right).</summary>
    public float Punch;
    public int PunchHand;
    /// <summary>A seated punch thrown out to the side (0 straight ahead, 1 square to the side: a rider's at someone beside the bike).</summary>
    public float PunchOut;
    /// <summary>A rider's kick out to the side (0 the foot on its peg, 1 the leg out straight) and which leg (0 left, 1 right).</summary>
    public float RideKick;
    public int RideKickSide;
    /// <summary>Under a parachute (0..1): hands up on the steering toggles. Falling free (0..1): arms spread.</summary>
    public float Hang, Spread;
    /// <summary>
    /// Holding a one-handed gun out of a vehicle (0..1): the right arm alone points it along <see cref="AimYaw"/> (degrees,
    /// counter-clockwise from the body's front, seen from above) and the pitch; the left hand stays where it was.
    /// </summary>
    public float OneHand, AimYaw;
    /// <summary>On foot with a gun up: how far the gun turns off the body's facing toward the target (radians, counter-clockwise from above).</summary>
    public float AimTurn;
    /// <summary>
    /// Firing blind from cover (0..1, eased in by the caller): only the arms come up, over a low wall or out round a tall
    /// one's end, the gun's muzzle to <see cref="BlindAt"/> pointing along <see cref="BlindDir"/> (model space); the body
    /// keeps its crouch or stance behind the wall (ProceduralFigure.BlindArms).
    /// </summary>
    public float Blind;
    public Vector3 BlindAt, BlindDir;
    /// <summary>A hurt leg (0..1) and which: the gait favours it.</summary>
    public float Limp;
    public bool LimpLeft;
    /// <summary>Unsteady on the feet (0..1): low health or a concussion.</summary>
    public float Unsteady;
    // ---- climbing: hands and feet on holds (model space), each pair with its weight (0..1); fingers over the hold
    /// <summary>The hands on holds (a ledge, a rung, a bar): where each goes and how much (left, right).</summary>
    public Vector3 HandAt0, HandAt1;
    public Vector2 HandHold;
    /// <summary>The feet on holds (a rung, the wall, the ledge's top): where each goes and how much (left, right).</summary>
    public Vector3 FootAt0, FootAt1;
    public Vector2 FootHold;
    // ---- on a skateboard (0..1): no stride, the hips down by BoardDrop (knees bent), the feet at BoardFoot0/1 over the
    // deck (model space, the deck's top at y 0), the chest leaning toward the toes; the chest turned by BoardTwist and the
    // head on by BoardLook (radians about y, positive toward the body's left: standing sideways, toward the nose)
    public float Board, BoardDrop, BoardLean, BoardTwist, BoardLook;
    public Vector3 BoardFoot0, BoardFoot1;
    // ---- giving up (ProceduralFigure.Yield): the hands up beside the head, open, palms out;
    // the hands behind the back at the small of it, crossed at the wrists to be cuffed (0..1 each)
    public float HandsUp, HandsBehind;
    // ---- for a figure that adds poses of its own (a class derived from ProceduralFigure)
    /// <summary>The fists up on the feet (0..1): a fighter's stance under the gait, the left foot ahead. The arms are the derived figure's.</summary>
    public float Guard;
    /// <summary>The body is laid out by something else after this pose (a dive, a fall): the hips keep to the facing and nothing leans.</summary>
    public bool Laid;
    /// <summary>Crouched and still, the body squats on both feet instead of going down on one knee.</summary>
    public bool Squat;
}
