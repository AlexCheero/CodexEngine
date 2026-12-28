using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

public partial class ProceduralFigure
{
    // ---------------------------------------------------------------- feet on the ground
    void PoseFeet(BodyRig avatar, ref BodyGait gait, in FigureInput pose, int bones, Vector2 forwardFeet)
    {
        var rig = avatar.Ik;
        float turn = MathHelper.ToRadians(DeltaAngle(gait.LowerYaw, pose.Yaw));
        var lower = Matrix.CreateRotationY(turn);
        if (!pose.Seated && pose.Board <= 0 && gait.Air < 1f)
        {
            float dt = (float)(gait.Time - gait.FootTime);
            if (dt > .15f) { gait.Left = default; gait.Right = default; }
            var root = Matrix.CreateRotationY(-MathHelper.ToRadians(gait.LowerYaw));
            root.Translation = pose.Feet;
            var inverse = Matrix.Invert(root);
            var left = FootGoal(rig.Legs[0], ref gait.Left, gait, root, inverse, avatar.Rest, gait.Stride, forwardFeet.X, dt, !gait.Right.Releasing, 1f, out float leftContact, out float leftFloor);
            var right = FootGoal(rig.Legs[1], ref gait.Right, gait, root, inverse, avatar.Rest, Phase(gait.Stride + .5f), forwardFeet.Y, dt, !gait.Left.Releasing, 1f - Ease(gait.Kneel), out float rightContact, out float rightFloor);
            // Level with each other the ankles stay a shin's thickness apart (a side step does not walk one leg through
            // the other); one well ahead of the other may pass it.
            float apart = right.M41 - left.M41, gap = avatar.Limits.AnkleGap * (1 - Math.Clamp((MathF.Abs(right.M43 - left.M43) - .2f) / .2f, 0, 1));
            if (apart < gap) { left.M41 -= (gap - apart) * .5f; right.M41 += (gap - apart) * .5f; }
            // A planted foot left behind the hips comes up on its toes (as a foot does before it leaves the ground) rather
            // than pull the hips down after it at every step.
            Matrix leftFlat = left, rightFlat = right;
            if (leftContact > 0) left = rig.Legs[0].HeelUp(movement[rig.Legs[0].Upper[0]].Translation, left);
            if (rightContact > 0) right = rig.Legs[1].HeelUp(movement[rig.Legs[1].Upper[0]].Translation, right);
            float need = Math.Min(.28f, Math.Max(HipDrop(rig.Legs[0], left), HipDrop(rig.Legs[1], right)));
            // The hips go down for ground that is lower under a foot (a kerb, a slope, a stair) as far as it is; for a
            // stride longer than the legs only a little: the foot comes off the ground early instead.
            float below = 0;
            if (!float.IsNaN(leftFloor)) below = Math.Max(below, -leftFloor);
            if (!float.IsNaN(rightFloor)) below = Math.Max(below, -rightFloor);
            below = Math.Min(below, need);
            need = below + Soft(need - below, Tuning.StrideDrop);
            // What the legs still cannot reach the hips sink to, and rise from, on a spring: the head rides smoothly, and a
            // leg a moment short of its foot lets the foot come a little early off the ground.
            if (dt <= 0 || dt > .15f) { gait.FootDrop = need; gait.FootDropVelocity = 0; }
            else
            {
                float stiffness = Tuning.FootDropStiffness;
                float x = gait.FootDrop - need, t = (gait.FootDropVelocity + stiffness * x) * dt, e = MathF.Exp(-stiffness * dt);
                gait.FootDrop = need + (x + t) * e;
                gait.FootDropVelocity = (gait.FootDropVelocity - stiffness * t) * e;
            }
            float drop = gait.FootDrop;
            // ... and no lower than a knee folds: a foot nearer its hip than that would be pushed through the ground.
            drop -= Math.Min(.2f, Math.Max(HipRise(rig.Legs[0], left, drop), HipRise(rig.Legs[1], right, drop)));
            for (int i = 0; i < bones; i++) movement[i].M42 -= drop;
            SolveFoot(rig.Legs[0], left, avatar.Rest, leftContact, leftFloor, leftFlat);
            SolveFoot(rig.Legs[1], right, avatar.Rest, rightContact, rightFloor, rightFlat);
        }
        else { gait.Left = default; gait.Right = default; gait.FootDrop = 0f; gait.FootDropVelocity = 0; }
        gait.FootTime = gait.Time;
        var spine = movement[avatar.Spine].Translation;
        var shift = Vector3.Transform(spine, lower) - spine;
        for (int i = 0; i < bones; i++)
        {
            if (avatar.Upper[i]) movement[i].Translation += shift;
            else movement[i] *= lower;
        }
    }

    Matrix FootGoal(CharacterIkRig.Limb leg, ref FootPlant plant, in BodyGait gait, Matrix root, Matrix inverse, Matrix[] rest,
        float phase, float forwardTravel, float dt, bool canRestep, float plantable, out float contact, out float floor)
    {
        int ankle = leg.End[0];
        floor = float.NaN;
        var foot = movement[ankle];
        var neutral = Stanced(rest[ankle], leg.Side);
        float ground = 1f - Ease(gait.Air);
        float lateral = Math.Abs(gait.Side) * ground;
        float outside = MathF.Sign(neutral.M41);
        float lane = neutral.M41 * .85f + outside * .05f;
        foot.M41 = MathHelper.Lerp(foot.M41, lane, lateral) - forwardTravel * gait.Side * .72f;
        if (lateral > 0f) foot.M41 = outside * Math.Max(.065f * lateral, outside * foot.M41);
        foot.M43 = MathHelper.Lerp(foot.M43, neutral.M43, (1f - Math.Abs(gait.Forward)) * ground);
        var world = foot * root;
        var probe = world.Translation;
        probe.Y = root.M42;
        bool hitFloor = Probe(probe, .46f, .50f, out var hitPoint, out var hitNormal) && hitNormal.Y >= .7071f;
        if (hitFloor)
        {
            float lift = Math.Max(0f, foot.M42 - neutral.M42);
            world.M42 = MathHelper.Lerp(world.M42, hitPoint.Y + neutral.M42 + lift, ground);
            // (how high the ground under this foot is above the body's own footing)
            floor = hitPoint.Y - root.M42;
        }
        float distance = Math.Min(phase, 1f - phase);
        float hold = MathHelper.Lerp(.16f, .105f, Math.Max(0f, gait.GroundBlend - Walk)) - .035f * lateral;
        bool idle = gait.GroundBlend < .10f;
        float stance = idle ? 1f : 1f - Ease((distance - hold) / .09f);
        if (stance <= 0f) plant = default;
        if (!plant.Planted && stance > 0f && hitFloor)
        {
            var aligned = Matrix.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.Up, hitNormal), 1f + hitNormal.Y)));
            var anchor = neutral * root;
            anchor *= aligned;
            anchor.Translation = hitPoint + hitNormal * neutral.M42;
            plant.Anchor = anchor;
            plant.Planted = true;
        }
        contact = 0f;
        if (plant.Planted)
        {
            var anchor = plant.Anchor;
            var delta = anchor.Translation - world.Translation;
            if (idle && canRestep && (delta.X * delta.X + delta.Z * delta.Z > .12f * .12f ||
                Vector3.Dot(Vector3.Normalize(anchor.Right), Vector3.Normalize(world.Right)) < .77f))
                plant.Releasing = true;
            // The ground under it came up or went down while the body stood there (a room's floor loaded after the body): it steps onto what is there now.
            if (idle && canRestep && hitFloor && Math.Abs(delta.Y) > .06f &&
                Probe(new Vector3(anchor.M41, root.M42, anchor.M43), .46f, .50f, out var under, out var slope) && slope.Y >= .7071f &&
                Math.Abs(under.Y + slope.Y * neutral.M42 - anchor.M42) > .06f)
                plant.Releasing = true;
            // A plant left far behind (a teleport, a shove) lets go at once.
            if (delta.LengthSquared() > .8f * .8f) plant.Releasing = true;
            plant.Weight = MoveTowards(plant.Weight, plant.Releasing ? 0f : 1f, dt / .08f);
            contact = Ease(plant.Weight) * stance * ground * plantable;
            if (contact >= 1f) world = anchor;
            else if (contact > 0f)
            {
                var relative = Matrix.Invert(world) * anchor;
                relative.Decompose(out _, out var rotation, out _);
                var at = Vector3.Lerp(world.Translation, anchor.Translation, contact);
                world *= Matrix.CreateFromQuaternion(Quaternion.Slerp(Quaternion.Identity, Quaternion.Normalize(rotation), contact));
                world.Translation = at;
            }
            if (idle && plant.Releasing) world.M42 += .055f * MathF.Sin(plant.Weight * MathHelper.Pi);
            if (plant.Releasing && plant.Weight == 0f) plant = default;
        }
        return world * inverse;
    }

    /// <summary>How far the hips must come up (once dropped by <paramref name="drop"/>) for a foot to be no nearer its hip than the knee folds.</summary>
    float HipRise(CharacterIkRig.Limb leg, Matrix foot, float drop)
    {
        var d = movement[leg.Upper[0]].Translation - new Vector3(0, drop, 0) - foot.Translation;
        float nearest = leg.Nearest;
        if (d.LengthSquared() >= nearest * nearest || d.Y <= 0) return 0;
        return MathF.Sqrt(Math.Max(0, nearest * nearest - d.X * d.X - d.Z * d.Z)) - d.Y;
    }

    float HipDrop(CharacterIkRig.Limb leg, Matrix foot)
    {
        var d = movement[leg.Upper[0]].Translation - foot.Translation;
        float vertical = MathF.Sqrt(Math.Max(.01f, leg.Reach * leg.Reach - d.X * d.X - d.Z * d.Z));
        return Math.Max(0f, d.Y - vertical);
    }

    /// <param name="floor">How high the ground under the foot is above the body's footing (NaN: none found).</param>
    /// <param name="flat">The foot's goal before its heel was raised: where its toes stay.</param>
    void SolveFoot(CharacterIkRig.Limb leg, Matrix target, Matrix[] rest, float contact, float floor = float.NaN, Matrix? flat = null)
    {
        var asked = target;
        int ankle = leg.End[0];
        var hip = movement[leg.Upper[0]].Translation;
        var shin = movement[leg.Lower[0]].Translation;
        var axis = Vector3.Normalize(movement[ankle].Translation - hip);
        var bend = shin - hip;
        var pole = bend - axis * Vector3.Dot(bend, axis) + .055f * Vector3.Forward;
        leg.Solve(movement, target, pole, contact > 0f ? LimbUse.Planted : LimbUse.Natural);
        // A foot in the air follows its shin, toes down as it swings through: it is lifted clear of the ground it passes over.
        // (by as much as it has left the ground: no jump as a planted foot lets go)
        if (contact < 1f && !float.IsNaN(floor) && (leg.Sunk(movement) + floor) * (1 - contact) is > .005f and var sunk)
        {
            target.M42 += Math.Min(sunk, .12f);
            leg.Solve(movement, target, pole, contact > 0f ? LimbUse.Planted : LimbUse.Natural);
        }
        if (contact <= 0f) return;
        var planted = Matrix.Invert(rest[ankle]) * movement[ankle];
        // A heel raised on a foot with a toe joint: the toes stay flat where the foot stood (moved with the ankle only by
        // as much as the leg fell short of the goal).
        if (flat is { } stood && leg.HasToe && stood != asked)
        {
            planted = Matrix.Invert(rest[ankle]) * stood;
            planted.Translation += movement[ankle].Translation - asked.Translation;
        }
        for (int i = 1; i < leg.End.Length; i++)
        {
            int toe = leg.End[i];
            movement[toe] = Matrix.Lerp(movement[toe], rest[toe] * planted, contact);
        }
    }
}
