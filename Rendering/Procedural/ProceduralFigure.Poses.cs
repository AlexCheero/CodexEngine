using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

public partial class ProceduralFigure
{
    /// <summary>
    /// Firing blind from cover: the gun, as the hold has it in both hands, is carried whole to <see cref="FigureInput.BlindAt"/>
    /// (its muzzle there, turned along <see cref="FigureInput.BlindDir"/>), as near as the arms reach from where the shoulders
    /// stay; the arms follow it by IK, elbows out. Nothing else moves: the trunk and head stay crouched or standing behind
    /// the wall. Blended in by <see cref="FigureInput.Blind"/>.
    /// </summary>
    /// <summary>How far short of the blind shot's point (<see cref="FigureInput.BlindAt"/>) the gun hand goes, metres: a pistol's grip to muzzle.</summary>
    const float BlindGrip = .2f;

    /// <summary>How much of a two-handed aim's turn off the body's facing (<see cref="FigureInput.AimTurn"/>) the chest takes, turning the shoulders toward the target; the arms swing the rest.</summary>
    const float AimChestShare = .5f;

    void BlindArms(BodyRig rig, in BodyGait gait, in FigureInput pose, HoldPose hold)
    {
        var ik = rig.Ik;
        if (ik.Arms.Length < 2) return;
        float w = Ease(pose.Blind);
        var right = ik.Arms[1]; var left = ik.Arms[0];
        var gun = Weapon;
        // The gun's way now (as the aim pointed it: the pitch about x).
        var now = Vector3.TransformNormal(Vector3.Forward, Matrix.CreateRotationX(-MathHelper.ToRadians(Math.Clamp(pose.Pitch, -70, 70))));
        var way = pose.BlindDir.LengthSquared() > 1e-6f ? Vector3.Normalize(pose.BlindDir) : now;
        var axis = Vector3.Cross(now, way);
        float angle = MathF.Atan2(axis.Length(), Vector3.Dot(now, way));
        var turn = axis.LengthSquared() > 1e-8f ? Matrix.CreateFromAxisAngle(Vector3.Normalize(axis), angle) : Matrix.Identity;
        // Turned about the gun hand, which goes where a pistol's grip would (BlindGrip short of the shot's point): a long
        // gun's barrel just sticks out further. (Put by its muzzle, a rifle's grip fell behind the head and swung round it
        // as the view turned, the reach clamps and the other hand snapping after it.) The shot's kick back along the barrel.
        var grip = final[right.End[0]].Translation;
        var to = pose.BlindAt - way * (BlindGrip + .04f * gait.Kick);
        var goal = gun * Matrix.CreateTranslation(-grip) * turn * Matrix.CreateTranslation(to);
        var inRight = final[right.End[0]] * Matrix.Invert(gun);
        var inLeft = final[left.End[0]] * Matrix.Invert(gun);
        // Short of it over a low wall (a kneeling body under a car's roof line): the chest leans in toward the wall from
        // the hips, up to 22 degrees, taking the shoulders nearer (the head stays behind the wall's face).
        {
            var shoulder = final[right.Upper[0]].Translation;
            var off = (inRight * goal).Translation - shoulder;
            float need = off.Length() - right.Reach * .9f;
            // (only for a reach up over the top: out round a corner at the shoulder's height it would put the head in the
            // wall; there the chest tips over sideways toward the corner instead, up to 14 degrees)
            float up = Math.Clamp(off.Y / .25f, 0, 1), reachShort = w * Math.Clamp(need / .2f, 0, 1);
            float lean = MathHelper.ToRadians(22) * reachShort * up;
            float roll = MathHelper.ToRadians(14) * reachShort * (1 - up) * -MathF.Sign(off.X);
            if (lean > 0 || roll != 0)
            {
                var bow = Around(final[rig.Spine].Translation, Matrix.CreateRotationX(-lean) * Matrix.CreateRotationZ(roll));
                for (int i = 0; i < rig.Bones; i++) if (rig.Upper[i]) final[i] *= bow;
                foreach (var a in ik.Arms) foreach (int e in a.End) if (!rig.Upper[e]) final[e] *= bow;
            }
        }
        // As far as the gun hand goes: the gun drawn back toward its shoulder until the hand is within reach.
        {
            var shoulder = final[right.Upper[0]].Translation;
            var off = (inRight * goal).Translation - shoulder;
            float most = right.Reach * .97f;
            if (off.Length() > most) goal.Translation += shoulder + Vector3.Normalize(off) * most - (inRight * goal).Translation;
        }
        // The other hand stays on it while it can reach; stuck out round a corner on the gun hand's side it lets go and
        // rests flat on the wall before the chest (one-handed, as blind fire round an end is).
        float support;
        {
            var shoulder = final[left.Upper[0]].Translation;
            float off = ((inLeft * goal).Translation - shoulder).Length(), most = left.Reach * .97f;
            support = Math.Clamp(1 - (off - most) / .12f, 0, 1);
        }
        var rest = final[left.End[0]];
        rest.Translation = final[left.Upper[0]].Translation + new Vector3(.08f, -.22f, -.3f);
        ik.Reach(final, 1, SkinnedPose.BlendPlace(final[right.End[0]], inRight * goal, w), Vector3.Normalize(new Vector3(.75f, -.6f, .25f)), LimbUse.Grip);
        // The gun follows the hand that holds it; the other hand onto it (or to the wall).
        var held = Matrix.Invert(inRight) * final[right.End[0]];
        if (support > 0) ik.Reach(final, 0, SkinnedPose.BlendPlace(rest, inLeft * held, support), Vector3.Normalize(new Vector3(-.75f, -.6f, .25f)), LimbUse.Grip);
        else ik.Reach(final, 0, SkinnedPose.BlendPlace(final[left.End[0]], rest, w), Vector3.Normalize(new Vector3(-.6f, -.8f, .1f)), LimbUse.Touch);
        var change = Matrix.Invert(gun) * held;
        Weapon = held;
        for (int i = 0; i < WeaponNodes.Length; i++) WeaponNodes[i] *= change;
    }

    /// <summary>A gun held by IK (<see cref="IkHold"/>) when armed without a hold pose; null for none.
    /// <see cref="Weapon"/> is then its root node in model space.</summary>
    public IkHold GunHold;

    // ---------------------------------------------------------------- riding, swimming, punching
    /// <summary>
    /// Sits the body on a seat: the hips go to the saddle, the torso leans over the bars, the hands reach for the grips
    /// (elbows out and down) and the feet for the pegs (knees forward). Blended in by <see cref="FigureInput.Ride"/>.
    /// </summary>
    void Ride(BodyRig rig, in FigureInput pose)
    {
        var ik = rig.Ik;
        float w = Ease(pose.Ride);
        int n = rig.Bones;
        var hips = (final[ik.Legs[0].Upper[0]].Translation + final[ik.Legs[1].Upper[0]].Translation) * .5f;
        var shift = (pose.RideHips - hips) * w;
        for (int i = 0; i < n; i++) final[i].Translation += shift;
        hips += shift;
        // In a car's seat the pelvis tips back with the seat (the legs are put to the pedals afterwards) and the back
        // takes the rest; the head stays level, looking at the road.
        float pelvisShare = pose.Wheel ? .6f : 0;
        if (pelvisShare > 0)
        {
            var tip = Around(hips, Matrix.CreateRotationX(-pose.RideLean * pelvisShare * w));
            for (int i = 0; i < n; i++) final[i] *= tip;
        }
        var spine = final[rig.Spine].Translation;
        var lean = Around(spine, Matrix.CreateRotationX(-(pose.RideLean + pose.RideTuck) * (1 - pelvisShare) * w));
        for (int i = 0; i < n; i++) if (rig.Upper[i]) final[i] *= lean;
        // At a wheel the head stays level; tucked on a saddle it comes back up by most of the tuck, looking ahead.
        float raise = pose.Wheel ? pose.RideLean * .85f : pose.RideTuck * .8f;
        if (raise != 0)
        {
            var neck = ik.Pitch[2];
            var level = Around(final[neck[0]].Translation, Matrix.CreateRotationX(raise * w));
            foreach (int i in neck) final[i] *= level;
        }
        for (int side = 0; side < 2; side++)
        {
            float x = side == 0 ? -1 : 1;
            var leg = ik.Legs[side];
            var foot = final[leg.End[0]];
            var footAt = new Vector3(pose.RideFoot.X * x, pose.RideFoot.Y, pose.RideFoot.Z);
            // Off the peg to the ground beside the bike (slow, stopped), or the knee out into a lean.
            float down = Ease(side == 0 ? pose.RideDown.X : pose.RideDown.Y), knee = Ease(side == 0 ? pose.RideKnee.X : pose.RideKnee.Y);
            if (down > 0) footAt = Vector3.Lerp(footAt, side == 0 ? pose.RideGround0 : pose.RideGround1, down);
            // A kick to the side: the leg drives straight out from the hip, the sole a little above the peg.
            float kick = side == pose.RideKickSide ? Ease(pose.RideKick) : 0;
            if (kick > 0) footAt = Vector3.Lerp(footAt, new Vector3(x * .95f, pose.RideFoot.Y + .3f, pose.RideFoot.Z * .3f), kick);
            foot.Translation = Vector3.Lerp(foot.Translation, footAt, w);
            var pole = Vector3.Normalize(pose.Wheel ? new Vector3(x * .3f, .7f, -1) : new Vector3(x * .25f, .1f, -1));
            pole = Vector3.Lerp(pole, Vector3.Normalize(new Vector3(x * .55f, 0, -1)), down);
            pole = Vector3.Lerp(pole, Vector3.Normalize(new Vector3(x * 1.8f, -.15f, -.5f)), knee);
            pole = Vector3.Lerp(pole, Vector3.Normalize(new Vector3(x * .2f, .3f, -1)), kick);
            leg.Solve(final, foot, Vector3.Normalize(pole));
            // Both hands hold a gun when shooting from the saddle; a punching hand leaves its grip.
            if ((Holding && (pose.OneHand <= 0 || side == 1)) || (pose.Punch > 0 && pose.Punch < .55f && side == pose.PunchHand)) continue;
            // The hand closes over the grip, the wrist straight behind it: palm down on a handlebar, knuckles forward; on a
            // wheel's rim at its side, the thumb up and the palm in.
            var arm = ik.Arms[side];
            var hand = final[arm.End[0]];
            var grip = new Vector3(pose.RideHand.X * x, pose.RideHand.Y, pose.RideHand.Z);
            var held = hand;
            held.Translation = Vector3.Lerp(hand.Translation, grip + (pose.Wheel ? new Vector3(0, -.03f, .06f) : new Vector3(-x * .01f, .015f, .05f)), w);
            // (a wheel's rim is held clear of the thighs under it: the hand is moved up off a knee rather than through it)
            ik.Reach(final, side, held, pose.Wheel ? new Vector3(x * .5f, -1, .25f) : new Vector3(x * .8f, -.6f, .3f), pose.Wheel ? LimbUse.Natural : LimbUse.Grip);
            arm.TurnHand(final, pose.Wheel ? .35f : 1.3f, pose.Wheel ? 0 : -.2f, 0, w);
            arm.Curl(final, 1.05f * w);
        }
    }

    /// <summary>
    /// On a skateboard: the hips down (knees bent over the deck, deeper loading an ollie), the chest leaning in over the
    /// toes, each foot to its place on the deck (or the back foot down on the ground pushing) with the knees forward and
    /// a little out; the arms hang loose a little away from the body for balance.
    /// </summary>
    void OnBoard(BodyRig rig, in FigureInput pose)
    {
        var ik = rig.Ik;
        float w = Ease(pose.Board);
        int n = rig.Bones;
        // (each ankle's height over the soles, from the standing pose before the hips go down)
        float ankle0 = final[ik.Legs[0].End[0]].Translation.Y, ankle1 = final[ik.Legs[1].End[0]].Translation.Y;
        var shift = new Vector3(0, -pose.BoardDrop * w, 0);
        for (int i = 0; i < n; i++) final[i].Translation += shift;
        var spine = final[rig.Spine].Translation;
        var lean = Around(spine, Matrix.CreateRotationX(-pose.BoardLean * w));
        for (int i = 0; i < n; i++) if (rig.Upper[i]) final[i] *= lean;
        // Standing sideways the shoulders open toward the nose and the head turns on to look the way it rolls.
        float twist = pose.BoardTwist * w;
        var twisted = Matrix.CreateRotationY(twist);
        if (twist != 0)
        {
            var turn = Around(spine, twisted);
            for (int i = 0; i < n; i++) if (rig.Upper[i]) final[i] *= turn;
        }
        if (pose.BoardLook != 0)
        {
            var neck = ik.Pitch[2];
            var look = Around(final[neck[0]].Translation, Matrix.CreateRotationY(pose.BoardLook * w));
            foreach (int i in neck) final[i] *= look;
        }
        for (int side = 0; side < ik.Legs.Length && side < 2; side++)
        {
            var leg = ik.Legs[side];
            float x = side == 0 ? -1 : 1;
            var foot = final[leg.End[0]];
            var at = (side == 0 ? pose.BoardFoot0 : pose.BoardFoot1) + new Vector3(0, side == 0 ? ankle0 : ankle1, 0);
            foot.Translation = Vector3.Lerp(foot.Translation, at, w);
            leg.Solve(final, foot, Vector3.Normalize(new Vector3(x * .35f, .1f, -1)));
        }
        // The arms a little out from the sides and forward.
        for (int a = 0; a < ik.Arms.Length && a < 2; a++)
        {
            var arm = ik.Arms[a];
            float side = a == 0 ? -1 : 1;
            var shoulder = final[arm.Upper[0]].Translation;
            var hand = final[arm.End[0]];
            // (in the chest's frame, turned with it)
            var held = arm.Oriented(hand, Vector3.TransformNormal(new Vector3(side * .35f, -1, -.1f), twisted), Vector3.TransformNormal(new Vector3(-side, 0, 0), twisted));
            held.Translation = shoulder + Vector3.TransformNormal(Vector3.Normalize(new Vector3(side * .42f, -1, -.18f)), twisted) * arm.Reach * .9f;
            ik.Reach(final, a, SkinnedPose.BlendPlace(hand, held, .8f * w), Vector3.TransformNormal(new Vector3(side * .6f, -.3f, .7f), twisted), LimbUse.Loose);
        }
    }

    /// <summary>
    /// Giving up: the hands up beside the head (from the shoulders: a little out and
    /// forward, the elbows bent out and down, the hands open with the palms out), or behind the back at the small of it
    /// (from the spine, wherever the kneel put the hips: the wrists crossed, the elbows back), weighted, over whatever the
    /// arms were doing.
    /// </summary>
    void Yield(BodyRig rig, in FigureInput pose)
    {
        var ik = rig.Ik;
        var spine = final[rig.Spine].Translation;
        for (int a = 0; a < ik.Arms.Length && a < 2; a++)
        {
            var arm = ik.Arms[a];
            float side = a == 0 ? -1 : 1;
            var hand = final[arm.End[0]];
            var shoulder = final[arm.Upper[0]].Translation;
            if (pose.HandsUp > 0)
            {
                float w = Ease(pose.HandsUp);
                var at = shoulder + new Vector3(side * .2f, .4f, -.1f);
                var held = arm.Oriented(hand, new Vector3(side * .15f, 1, -.1f), new Vector3(0, .1f, -1));
                held.Translation = at;
                ik.Reach(final, a, SkinnedPose.BlendPlace(hand, held, w), new Vector3(side, -.6f, .15f), LimbUse.Grip);
                arm.Curl(final, .15f * w);
            }
            else
            {
                float w = Ease(pose.HandsBehind);
                var at = spine + new Vector3(side * -.03f, .02f, .2f);
                var held = arm.Oriented(hand, new Vector3(-side * .6f, -.5f, .1f), new Vector3(0, 0, 1));
                held.Translation = at;
                ik.Reach(final, a, SkinnedPose.BlendPlace(hand, held, w), new Vector3(side * .7f, -.2f, .7f), LimbUse.Grip);
                arm.Curl(final, .55f * w);
            }
        }
    }

    /// <summary>
    /// Hands and feet on holds (parkour): each hand reaches for its point with the fingers over the hold and the palm
    /// down on it, the elbow out and back; each foot goes to its point with the knee forward. Weighted per limb, so a
    /// stunt can put one hand down (a vault) or step one foot after the other (a ladder).
    /// </summary>
    void Holds(BodyRig rig, in FigureInput pose)
    {
        var ik = rig.Ik;
        for (int a = 0; a < ik.Arms.Length && a < 2; a++)
        {
            float w = Ease(a == 0 ? pose.HandHold.X : pose.HandHold.Y);
            if (w <= 0) continue;
            var arm = ik.Arms[a];
            float side = a == 0 ? -1 : 1;
            var hand = final[arm.End[0]];
            var at = a == 0 ? pose.HandAt0 : pose.HandAt1;
            var shoulder = final[arm.Upper[0]].Translation;
            // Out of reach: as near as the arm goes along the line to it.
            var to = at - shoulder;
            if (to.Length() > arm.Reach * .98f) at = shoulder + Vector3.Normalize(to) * arm.Reach * .98f;
            var fingers = Vector3.Normalize(new Vector3(side * .1f, MathF.Max(.1f, to.Y > 0 ? .55f : -.2f), -1));
            var held = arm.Oriented(hand, fingers, new Vector3(0, -1, .25f));
            held.Translation = at;
            ik.Reach(final, a, SkinnedPose.BlendPlace(hand, held, w), new Vector3(side * .9f, -.5f, .4f), LimbUse.Grip);
            arm.Curl(final, 1.1f * w);
        }
        for (int side = 0; side < ik.Legs.Length && side < 2; side++)
        {
            float w = Ease(side == 0 ? pose.FootHold.X : pose.FootHold.Y);
            if (w <= 0) continue;
            var leg = ik.Legs[side];
            float x = side == 0 ? -1 : 1;
            var foot = final[leg.End[0]];
            foot.Translation = Vector3.Lerp(foot.Translation, side == 0 ? pose.FootAt0 : pose.FootAt1, w);
            // (the knee straight ahead of its hip: turned out, it comes up into the arm that holds the edge beside it)
            leg.Solve(final, foot, Vector3.Normalize(new Vector3(0, .1f, -1)));
        }
    }

    /// <summary>
    /// The arms on a parachute: under the canopy the hands reach up to the toggles above the shoulders, fists closed;
    /// falling free they spread out to the sides and toward the head (the body is laid face down by its world transform).
    /// </summary>
    void Chute(BodyRig rig, in FigureInput pose)
    {
        var ik = rig.Ik;
        for (int a = 0; a < ik.Arms.Length; a++)
        {
            var arm = ik.Arms[a];
            var shoulder = final[arm.Upper[0]].Translation;
            float side = MathF.Sign(rig.Rest[arm.Upper[0]].M41); if (side == 0) side = a == 0 ? -1 : 1;
            var hand = final[arm.End[0]];
            if (pose.Spread > 0)
            {
                var spread = arm.Oriented(hand, new Vector3(side, .3f, 0), new Vector3(0, 0, -1));
                spread.Translation = shoulder + new Vector3(side * .5f, .18f, .12f) * arm.Reach / .6f * .95f;
                ik.Reach(final, a, SkinnedPose.BlendPlace(hand, spread, Ease(pose.Spread)), new Vector3(0, -.2f, 1));
                hand = final[arm.End[0]];
            }
            if (pose.Hang > 0)
            {
                var toggle = arm.Oriented(hand, new Vector3(0, 1, -.15f), new Vector3(0, 0, -1));
                toggle.Translation = shoulder + Vector3.Normalize(new Vector3(side * .18f, 1, .05f)) * arm.Reach * .93f;
                ik.Reach(final, a, SkinnedPose.BlendPlace(hand, toggle, Ease(pose.Hang)), new Vector3(side, 0, .3f), LimbUse.Grip);
                arm.Curl(final, 1.2f * Ease(pose.Hang));
            }
        }
    }

    /// <summary>
    /// A one-handed gun held out from a seat: the gun turned from its hold to point along the aim (the hold's sighted
    /// pose gives the hand's grip on it), the right hand a little short of full reach from the shoulder along that line
    /// and a little below it, the chest turned part of the way toward the aim. The left hand keeps what the seat gave
    /// it (the handlebar, the wheel).
    /// </summary>
    void OneHanded(BodyRig rig, in FigureInput pose, HoldPose hold, float aim)
    {
        var ik = rig.Ik;
        var arm = ik.Arms[1];
        var other = ik.Arms[0];
        float w = Ease(pose.OneHand);
        float yaw = MathHelper.ToRadians(Math.Clamp(pose.AimYaw, -150, 110));
        float pitch = -MathHelper.ToRadians(Math.Clamp(pose.Pitch, -70, 70));
        // The left hand: on the grip where riding put it, else on a steering wheel low in front of the chest.
        var left = final[other.End[0]];
        if (pose.Ride <= 0)
        {
            var leftShoulder = final[other.Upper[0]].Translation;
            var wheel = other.Oriented(left, new Vector3(.25f, .35f, -1), new Vector3(.6f, -.3f, .2f));
            wheel.Translation = leftShoulder + new Vector3(.17f, -.24f, -.36f);
            left = SkinnedPose.BlendPlace(left, wheel, w);
        }
        // The chest turns toward the aim (up to 35 degrees to the right, 20 across to the left: further, and the arm that
        // keeps the wheel or the handlebar would lie across the chest); the arm does the rest.
        // (about the back's own line: leaning back in a car's seat, a turn about the upright would swing the shoulders out
        // to the side instead of turning them)
        var spine = final[rig.Spine].Translation;
        float chestTurn = Math.Clamp(yaw * .5f, -.6f, .35f) * w;
        var chestWay = Matrix.CreateRotationY(chestTurn);
        var twist = Around(spine, Matrix.CreateFromAxisAngle(BackLine(rig), chestTurn));
        for (int i = 0; i < rig.Bones; i++) if (rig.Upper[i]) final[i] *= twist;
        // (the chest as it now sits: leant back with the seat and turned)
        var chestSits = ik.ChestFrame(final); chestSits.Translation = Vector3.Zero;
        // Across the body (the right hand aiming left) the right arm comes over the left: the left hand goes lower on
        // the wheel's rim and its elbow down by the ribs.
        float across = MathHelper.SmoothStep(0, 1, Math.Clamp((yaw - .15f) / 1.4f, 0, 1)) * w;
        if (pose.Wheel) left.Translation += new Vector3(0, -.09f * across, 0);
        ik.Reach(final, 0, left, Vector3.Lerp(Vector3.TransformNormal(new Vector3(-.8f, -.6f, .3f), chestWay), Vector3.TransformNormal(new Vector3(-.5f, -.85f, .15f), chestSits), across), LimbUse.Grip);
        other.Curl(final, 1.05f * w);
        // The hand on the gun as the hold has it, and the gun's frame (standing, at no pitch).
        Matrix Hold(int i) => Matrix.Lerp(hold.Ready[i], hold.Sighted[i], aim);
        var follow = Matrix.Invert(rig.Rest[rig.Spine]) * movement[rig.Spine];
        var gun = Hold(hold.Bones) * follow;
        var handInGun = Hold(arm.End[0]) * follow * Matrix.Invert(gun);
        var turn = Matrix.CreateRotationX(pitch) * Matrix.CreateRotationY(yaw);
        var aimed = gun; aimed.Translation = Vector3.Zero;
        aimed *= turn;
        var direction = Vector3.TransformNormal(Vector3.Forward, turn);
        var shoulder = final[arm.Upper[0]].Translation;
        // To its own side and ahead: along the aim from the shoulder, a little short of full reach and a little below it.
        var straight = shoulder + direction * arm.Reach * .9f + new Vector3(0, -.04f, 0);
        // Across the body the upper arm points straight ahead from its shoulder (it cannot swing in through the chest
        // beside it) and the forearm lies across before the chest toward the mark, the gun held before the breastbone:
        // an arm straight from the right shoulder to a mark on the left would run through the chest.
        float rel = yaw - chestTurn, size = arm.Reach / .57f;
        var middle = (shoulder + final[other.Upper[0]].Translation) * .5f;
        var crossed = middle + Vector3.TransformNormal(new Vector3(-.092f * MathF.Sin(rel), -.02f, -(.26f + .245f * MathF.Cos(rel))) * size, chestSits);
        var handAt = Vector3.Lerp(straight, crossed, across);
        var reach = handAt - shoulder;
        float most = arm.Reach * MathHelper.Lerp(.97f, .9f, across);
        if (reach.Length() > most) handAt = shoulder + Vector3.Normalize(reach) * most;
        var handGoal = handInGun * aimed;
        handGoal.Translation = handAt;
        var elbowWay = Vector3.Lerp(new Vector3(.6f, -.8f, .2f), Vector3.TransformNormal(new Vector3(.75f, -.2f, -.6f), chestSits), across);
        ik.Reach(final, 1, SkinnedPose.BlendPlace(final[arm.End[0]], handGoal, w), elbowWay, LimbUse.Grip);
        // The gun follows the hand that holds it.
        var gunNow = Matrix.Invert(handInGun) * final[arm.End[0]];
        var change = Matrix.Invert(Weapon) * gunNow;
        Weapon = gunNow;
        for (int i = 0; i < hold.Nodes; i++) WeaponNodes[i] *= change;
    }

    /// <summary>The line of the back as posed: from the spine's joint up to between the shoulders (upright: straight up).</summary>
    protected Vector3 BackLine(BodyRig rig)
    {
        var ik = rig.Ik;
        var line = (final[ik.Arms[0].Upper[0]].Translation + final[ik.Arms[1].Upper[0]].Translation) * .5f - final[rig.Spine].Translation;
        return line.LengthSquared() < 1e-6f ? Vector3.Up : Vector3.Normalize(line);
    }

    /// <summary>
    /// A boxer's punch: both fists come up to guard, the striking one drives straight out from the shoulder to full
    /// reach at 0.14 s and returns, the shoulders turning into it; the guard drops away by 0.7 s. Thrown <paramref name="outward"/>
    /// (a rider's at someone beside the bike) the fist goes out to that side instead, the chest turning a little away.
    /// </summary>
    void Box(BodyRig rig, float t, int hand, float outward = 0)
    {
        var ik = rig.Ik;
        float guard = Ease(t / .06f) * (1 - Ease((t - .45f) / .25f));
        float strike = t < .14f ? Ease(t / .14f) : 1 - Ease((t - .14f) / .3f);
        // Turn the chest into the blow (out to the side: toward it, the other way).
        var spine = final[rig.Spine].Translation;
        float twist = MathHelper.Lerp(.35f, -.2f, outward);
        var turn = Around(spine, Matrix.CreateFromAxisAngle(BackLine(rig), (hand == 1 ? twist : -twist) * strike * guard));
        for (int i = 0; i < rig.Bones; i++) if (rig.Upper[i]) final[i] *= turn;
        for (int a = 0; a < ik.Arms.Length; a++)
        {
            var arm = ik.Arms[a];
            var shoulder = final[arm.Upper[0]].Translation;
            float side = MathF.Sign(rig.Rest[arm.Upper[0]].M41); if (side == 0) side = a == 0 ? -1 : 1;
            float scale = arm.Reach / .57f;
            var up = shoulder + new Vector3(-side * .04f, .04f, -.26f) * scale;
            var goal = up;
            float hit = a == hand ? strike : 0;
            if (a == hand)
            {
                var ahead = new Vector3(-side * .14f, .1f, -arm.Reach * .93f);
                var aside = new Vector3(side * arm.Reach * .9f, .08f, -arm.Reach * .2f);
                goal = Vector3.Lerp(up, shoulder + Vector3.Lerp(ahead, aside, outward), strike);
            }
            // Fists along their forearms: the palms in on guard, turning palm down as the blow lands.
            var wrist = final[arm.End[0]];
            var fist = wrist;
            fist.Translation = Vector3.Lerp(wrist.Translation, goal, guard);
            ik.Reach(final, a, fist, new Vector3(side * .3f, -1, .2f));
            arm.TurnHand(final, 1.4f * hit, 0, 0, guard);
            arm.Curl(final, 1.45f * guard);
        }
    }

    /// <summary>
    /// Front crawl: the arms circle from overhead through a pull under the chest and back over the water, half a turn
    /// apart; the legs flutter from the hip; then the whole body is laid forward about the hips with the head up.
    /// </summary>
    void Swim(BodyRig rig, in BodyGait gait, float weight)
    {
        // Coming into the water (and out of it) the stroke is blended in by where it puts the hands and feet and by how
        // far the body is laid forward, each limb solved for where that leaves it: bones blended between a standing
        // pose and a swimming one would pass through shapes no body has.
        var ik = rig.Ik;
        int n = rig.Bones;
        var hips = (final[ik.Legs[0].Upper[0]].Translation + final[ik.Legs[1].Upper[0]].Translation) * .5f;
        float phase = gait.SwimPhase;
        // The shoulders roll toward the arm that pulls (about the body's length: upright here, laid forward below).
        var spine = final[rig.Spine].Translation;
        var roll = Around(spine, Matrix.CreateRotationY(.3f * weight * MathF.Sin(MathHelper.TwoPi * phase)));
        for (int i = 0; i < n; i++) if (rig.Upper[i]) final[i] *= roll;
        for (int a = 0; a < ik.Arms.Length; a++)
        {
            var arm = ik.Arms[a];
            var shoulder = final[arm.Upper[0]].Translation;
            float side = arm.Side;
            float angle = -MathHelper.TwoPi * (phase + a * .5f);
            // Overhead (ahead, once laid forward), down through the pull under the chest to the hip, then back over the
            // water: there the elbow leads, high and out to the side, and the hand passes forward close under it, just
            // clear of the water (a hand swung wide with the elbow in asks the shoulder for a turn it has not got).
            float over = Math.Max(0, MathF.Sin(angle)), r = arm.Reach * MathHelper.Lerp(.92f, .6f, over);
            var hand = shoulder + new Vector3(side * (.1f + .12f * over), MathF.Cos(angle) * r, MathF.Sin(angle) * r * MathHelper.Lerp(.8f, .18f, over));
            var wrist = final[arm.End[0]];
            // (the elbow: out and up behind the hand through the pull; over the water, out to the side and a little up,
            // which a shoulder gives easily: straight up behind the back it does not, and the body's roll lifts it clear)
            var elbowWay = Vector3.Lerp(new Vector3(side, .2f, .8f), new Vector3(side, 0, .4f), Math.Min(1, over * 3));
            var pole = Vector3.Lerp(Vector3.Normalize(final[arm.Lower[0]].Translation - shoulder), Vector3.Normalize(elbowWay), weight);
            wrist.Translation = Vector3.Lerp(wrist.Translation, hand, weight);
            arm.Solve(final, wrist, pole);
            // The palm presses back on the water through the pull and hangs relaxed over it.
            arm.TurnHand(final, MathHelper.Lerp(1.35f, .9f, over), MathHelper.Lerp(.15f, .35f, over), 0, weight);
        }
        for (int l = 0; l < ik.Legs.Length; l++)
        {
            var leg = ik.Legs[l];
            float kick = MathF.Sin(MathHelper.TwoPi * phase * 3 + l * MathHelper.Pi) * .14f;
            // Toes pointed: the foot in line with its shin (the ankle's range decides how far).
            var foot = rig.Rest[leg.End[0]];
            var at = foot.Translation + new Vector3(0, .05f, kick) + (final[leg.Upper[0]].Translation - rig.Rest[leg.Upper[0]].Translation);
            foot.Translation = Vector3.Zero;
            foot *= Matrix.CreateRotationX(-1.1f);
            foot.Translation = at;
            leg.Solve(final, weight >= 1 ? foot : SkinnedPose.BlendPlace(final[leg.End[0]], foot, weight), Vector3.Forward);
        }
        // Lie forward 70 degrees about the hips, lifted so the head is out of the water, chin up.
        var lay = Around(hips, Matrix.CreateRotationX(-1.22f * weight));
        lay.Translation += new Vector3(0, .42f * weight, 0);
        for (int i = 0; i < n; i++) final[i] *= lay;
        var neck = ik.Pitch[2];
        var chin = Around(final[neck[0]].Translation, Matrix.CreateRotationX(.75f * weight));
        foreach (int i in neck) final[i] *= chin;
    }
}
