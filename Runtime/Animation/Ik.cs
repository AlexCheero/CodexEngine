namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// Solvers over bones in model space (row vectors; any one space will do, the world's too). Bones that hang under a moved one
// go with it. Nothing here allocates or keeps anything.

/// <summary>Small turns and moves the solvers are made of.</summary>
public static class BoneTurns
{
    /// <summary>The shortest turn from one unit direction to another.</summary>
    public static Quaternion Between(Vector3 from, Vector3 to)
    {
        float cosine = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        return cosine < -.999999f ? Quaternion.CreateFromAxisAngle(Vector3.Normalize(Perpendicular(from)), MathF.PI)
            : Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1f + cosine));
    }

    public static Vector3 Perpendicular(Vector3 v) => Vector3.Cross(v, MathF.Abs(v.Y) < .9f ? Vector3.UnitY : Vector3.UnitX);

    /// <summary>A turn about a point that also carries that point to another.</summary>
    public static Matrix4x4 About(Vector3 pivot, Quaternion turn, Vector3 to)
    {
        var m = Matrix4x4.CreateFromQuaternion(turn);
        m.Translation = to - Vector3.TransformNormal(pivot, m);
        return m;
    }

    /// <summary>Moves a bone and all below it.</summary>
    public static void Move(Skeleton skeleton, Span<Matrix4x4> model, int bone, in Matrix4x4 by)
    {
        for (int i = bone; i < model.Length; i++) if (skeleton.IsUnder(i, bone)) model[i] *= by;
    }

    /// <summary>A direction made to stand square to a unit axis; where it runs along it, any that does.</summary>
    public static Vector3 Square(Vector3 v, Vector3 axis)
    {
        v -= axis * Vector3.Dot(v, axis);
        return Vector3.Normalize(v.LengthSquared() < 1e-10f ? Perpendicular(axis) : v);
    }
}

/// <summary>An arm or a leg: two bones and the joint between, its end put at a goal.</summary>
public static class TwoBoneIk
{
    /// <summary>
    /// Where the joint of a limb is when its end is <paramref name="distance"/> from its root: so far along the line between
    /// them, and so far off it.
    /// </summary>
    public static void Bend(float upper, float lower, float distance, out float along, out float bend)
    {
        along = (upper * upper - lower * lower + distance * distance) / (2f * distance);
        bend = MathF.Sqrt(Math.Max(0f, upper * upper - along * along));
    }

    /// <summary>The joint's and the end's places for a goal, the end as near it as the limb reaches.</summary>
    /// <param name="pole">The way the joint goes; only its part square to the limb's line counts.</param>
    public static void Place(Vector3 root, float upper, float lower, Vector3 goal, Vector3 pole, out Vector3 joint, out Vector3 end)
    {
        var toward = goal - root;
        float asked = toward.Length();
        var axis = asked > 1e-6f ? toward / asked : -Vector3.UnitY;
        float distance = Math.Clamp(asked, MathF.Abs(upper - lower) + 1e-5f, upper + lower);
        Bend(upper, lower, distance, out float along, out float bend);
        joint = root + along * axis + bend * BoneTurns.Square(pole, axis);
        end = root + distance * axis;
    }

    /// <summary>
    /// Moves a limb of a skeleton: its end toward <paramref name="position"/> and turned toward
    /// <paramref name="rotation"/>, each by its weight.
    /// </summary>
    /// <param name="pole">Zero: the joint goes on bending the way it does.</param>
    public static void Solve(Skeleton skeleton, Span<Matrix4x4> model, int upper, int lower, int end, Vector3 position, Quaternion rotation, Vector3 pole, float weight = 1, float turnWeight = 0)
    {
        Vector3 root = model[upper].Translation, joint = model[lower].Translation, tip = model[end].Translation;
        float a = Vector3.Distance(root, joint), b = Vector3.Distance(joint, tip);
        if (a < 1e-6f || b < 1e-6f) return;
        if (weight > 0)
        {
            if (pole == Vector3.Zero) pole = joint - root;
            Place(root, a, b, Vector3.Lerp(tip, position, Math.Min(1, weight)), pole, out var newJoint, out var newTip);
            var hand = model[end];
            var turn = BoneTurns.Between((joint - root) / a, Vector3.Normalize(newJoint - root));
            BoneTurns.Move(skeleton, model, upper, BoneTurns.About(root, turn, root));
            var from = Vector3.Normalize(model[end].Translation - newJoint);
            BoneTurns.Move(skeleton, model, lower, BoneTurns.About(newJoint, BoneTurns.Between(from, Vector3.Normalize(newTip - newJoint)), newJoint));
            // The end keeps the turn it had: a hand does not swing with the forearm.
            hand.Translation = newTip;
            if (Matrix4x4.Invert(model[end], out var back)) BoneTurns.Move(skeleton, model, end, back * hand);
        }
        if (turnWeight <= 0) return;
        var now = BoneTransform.FromMatrix(model[end]);
        var want = Quaternion.Slerp(now.Rotation, rotation, Math.Min(1, turnWeight));
        BoneTurns.Move(skeleton, model, end, BoneTurns.About(now.Position, Quaternion.Normalize(want * Quaternion.Conjugate(now.Rotation)), now.Position));
    }

    /// <summary>
    /// The same for a rig that lists the bones each part carries (its roll and helper bones with it; the first of each list is
    /// the joint itself): the end takes <paramref name="goal"/>'s turn, at the nearest place within reach.
    /// </summary>
    public static void Solve(Span<Matrix4x4> model, ReadOnlySpan<int> upper, ReadOnlySpan<int> lower, ReadOnlySpan<int> end, Matrix4x4 goal, Vector3 pole)
    {
        Vector3 root = model[upper[0]].Translation, joint = model[lower[0]].Translation;
        var was = model[end[0]];
        var tip = was.Translation;
        Place(root, Vector3.Distance(root, joint), Vector3.Distance(joint, tip), goal.Translation, pole, out var newJoint, out var newTip);
        Segment(model, upper, root, joint, root, newJoint);
        Segment(model, lower, joint, tip, newJoint, newTip);
        goal.Translation = newTip;
        if (!Matrix4x4.Invert(was, out var back)) return;
        var carry = back * goal;
        foreach (int i in end) model[i] *= carry;
    }

    static void Segment(Span<Matrix4x4> model, ReadOnlySpan<int> bones, Vector3 from, Vector3 tip, Vector3 to, Vector3 newTip)
    {
        var move = BoneTurns.About(from, BoneTurns.Between(Vector3.Normalize(tip - from), Vector3.Normalize(newTip - to)), to);
        foreach (int i in bones) model[i] *= move;
    }

    /// <summary>
    /// The least move that brings two limbs within reach at once: <paramref name="a"/> and <paramref name="b"/> lead from each
    /// one's root to its goal. For one weapon in two hands, or hips over two planted feet: both keep their hold.
    /// </summary>
    public static Vector3 SharedReach(Vector3 a, float reachA, Vector3 b, float reachB)
    {
        float da = a.Length(), db = b.Length();
        if (da <= reachA && db <= reachB) return Vector3.Zero;
        if (da > reachA)
        {
            var nearest = a * (1f - reachA / da);
            if (Vector3.DistanceSquared(nearest, b) <= reachB * reachB + 1e-7f) return nearest;
        }
        if (db > reachB)
        {
            var nearest = b * (1f - reachB / db);
            if (Vector3.DistanceSquared(nearest, a) <= reachA * reachA + 1e-7f) return nearest;
        }
        // On both spheres at once: the nearest point of the circle they meet in.
        var apart = b - a;
        float distance = apart.Length();
        if (distance < 1e-6f) return Vector3.Zero;
        var axis = apart / distance;
        float along = (reachA * reachA - reachB * reachB + distance * distance) / (2f * distance);
        var centre = a + along * axis;
        float radius = MathF.Sqrt(Math.Max(0f, reachA * reachA - along * along));
        return centre + radius * BoneTurns.Square(-centre, axis);
    }
}

/// <summary>A bone of a looking or aiming chain and its share of the turn that is left when its time comes; the last should take all (1).</summary>
public struct AimBone { public int Bone; public float Share; }

/// <summary>Turns a chain of bones (the spine, the neck, the head) so that the last one's look meets a target.</summary>
public static class AimIk
{
    /// <param name="forward">Which way the last bone looks in its own space.</param>
    /// <param name="limit">Radians the look may leave the one the pose has.</param>
    public static void Solve(Skeleton skeleton, Span<Matrix4x4> model, ReadOnlySpan<AimBone> chain, Vector3 forward, Vector3 target, float weight, float limit = MathF.PI)
    {
        if (chain.Length == 0 || weight <= 0) return;
        int eye = chain[^1].Bone;
        var was = Vector3.TransformNormal(forward, model[eye]);
        var to = target - model[eye].Translation;
        if (was.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-6f) return;
        was = Vector3.Normalize(was); to = Vector3.Normalize(to);
        float angle = MathF.Acos(Math.Clamp(Vector3.Dot(was, to), -1, 1)), turned = Math.Min(angle, limit) * Math.Min(1, weight);
        if (angle < 1e-4f) return;
        var goal = Vector3.Normalize(Vector3.Transform(was, Quaternion.Slerp(Quaternion.Identity, BoneTurns.Between(was, to), turned / angle)));
        foreach (var link in chain)
        {
            var now = Vector3.Normalize(Vector3.TransformNormal(forward, model[eye]));
            var pivot = model[link.Bone].Translation;
            var turn = Quaternion.Slerp(Quaternion.Identity, BoneTurns.Between(now, goal), Math.Clamp(link.Share, 0, 1));
            BoneTurns.Move(skeleton, model, link.Bone, BoneTurns.About(pivot, turn, pivot));
        }
    }
}

/// <summary>A chain of any length (a tail, a tentacle, a rope of bones) reaching for a point: FABRIK.</summary>
public static class ChainIk
{
    /// <summary>
    /// Moves a chain's joints, root first, so that the last is at <paramref name="goal"/> and every link keeps its length.
    /// Out of reach, it lies straight toward it. Returns how far the end is from the goal.
    /// </summary>
    public static float Solve(Span<Vector3> joints, ReadOnlySpan<float> lengths, Vector3 goal, int rounds = 12, float tolerance = 1e-3f)
    {
        int last = joints.Length - 1;
        if (last < 1) return last < 0 ? 0 : Vector3.Distance(joints[0], goal);
        var root = joints[0];
        float reach = 0;
        for (int i = 0; i < last; i++) reach += lengths[i];
        var toward = goal - root;
        if (toward.LengthSquared() >= reach * reach)
        {
            var way = Vector3.Normalize(toward);
            for (int i = 0; i < last; i++) joints[i + 1] = joints[i] + way * lengths[i];
            return Vector3.Distance(joints[last], goal);
        }
        // A straight chain pointed at the goal has no side to bend to: it is given one.
        var line = Vector3.Normalize(joints[last] - root);
        if (last > 1 && toward.LengthSquared() > 1e-10f && !(MathF.Abs(Vector3.Dot(line, Vector3.Normalize(toward))) < .9999f))
        {
            bool straight = true;
            for (int i = 1; i < last && straight; i++) straight = Vector3.Cross(joints[i] - root, line).LengthSquared() < 1e-8f * reach * reach;
            if (straight) joints[1] += Vector3.Normalize(BoneTurns.Perpendicular(line)) * lengths[0] * .05f;
        }
        for (int round = 0; round < rounds && Vector3.DistanceSquared(joints[last], goal) > tolerance * tolerance; round++)
        {
            joints[last] = goal;
            for (int i = last - 1; i >= 0; i--) joints[i] = joints[i + 1] + Way(joints[i] - joints[i + 1]) * lengths[i];
            joints[0] = root;
            for (int i = 0; i < last; i++) joints[i + 1] = joints[i] + Way(joints[i + 1] - joints[i]) * lengths[i];
        }
        return Vector3.Distance(joints[last], goal);
    }
    static Vector3 Way(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitY;

    /// <summary>The same for bones, each hanging under the one before; the chain's turns are the shortest that do it.</summary>
    public static float Solve(Skeleton skeleton, Span<Matrix4x4> model, ReadOnlySpan<int> chain, Vector3 goal, float weight = 1, int rounds = 12)
    {
        if (chain.Length < 2) return 0;
        Span<Vector3> joints = stackalloc Vector3[chain.Length];
        Span<float> lengths = stackalloc float[chain.Length - 1];
        for (int i = 0; i < chain.Length; i++) joints[i] = model[chain[i]].Translation;
        for (int i = 0; i < lengths.Length; i++) lengths[i] = Vector3.Distance(joints[i], joints[i + 1]);
        goal = Vector3.Lerp(joints[^1], goal, Math.Clamp(weight, 0, 1));
        float off = Solve(joints, lengths, goal, rounds);
        for (int i = 0; i < lengths.Length; i++)
        {
            Vector3 at = model[chain[i]].Translation, now = model[chain[i + 1]].Translation - at, want = joints[i + 1] - at;
            if (now.LengthSquared() < 1e-12f || want.LengthSquared() < 1e-12f) continue;
            BoneTurns.Move(skeleton, model, chain[i], BoneTurns.About(at, BoneTurns.Between(Vector3.Normalize(now), Vector3.Normalize(want)), at));
        }
        return off;
    }
}

/// <summary>What is under a foot, as the game's ray found it, in the pose's space.</summary>
public struct FootGround
{
    public float Height;
    public Vector3 Normal;
    public bool Hit;
}

/// <summary>
/// Feet on uneven ground: the clip walks on a flat floor at height 0, and each foot is raised or lowered by how far the
/// ground under it is from that, the hips going down with the lower one so that it reaches. Kept between frames, so a step
/// up a kerb is a rise and not a jump. One a body; the game casts the rays, one from above each foot.
/// </summary>
public struct FootPlacement
{
    /// <summary>How far each foot is moved now, the ground's lean under it, and how far down the hips go.</summary>
    public float Left, Right, Hips;
    Quaternion leanLeft, leanRight;

    /// <param name="most">Ground further off than this from the floor is not stepped to (metres).</param>
    /// <param name="rate">How fast the feet follow the ground (1/s).</param>
    public void Update(in FootGround left, in FootGround right, float dt, float most = .4f, float rate = 14)
    {
        float share = 1 - MathF.Exp(-rate * Math.Max(0, dt));
        Ease(ref Left, ref leanLeft, left, most, share); Ease(ref Right, ref leanRight, right, most, share);
        Hips = Math.Min(0, Math.Min(Left, Right));
    }

    static void Ease(ref float offset, ref Quaternion lean, in FootGround ground, float most, float share)
    {
        if (lean == default) lean = Quaternion.Identity;
        bool stands = ground.Hit && MathF.Abs(ground.Height) <= most && ground.Normal.Y > .5f;
        offset += ((stands ? ground.Height : 0) - offset) * share;
        lean = BoneTransform.Nlerp(lean, stands ? BoneTurns.Between(Vector3.UnitY, Vector3.Normalize(ground.Normal)) : Quaternion.Identity, share);
    }

    /// <summary>
    /// Puts the pose on the ground: the hips lowered, then each leg to its foot. <paramref name="flat"/> says how much a foot
    /// lies on the ground now (0: high in its swing, and then it does not lean with it).
    /// </summary>
    public readonly void Apply(Skeleton skeleton, Span<Matrix4x4> model, int hips, (int Upper, int Lower, int End) left, (int Upper, int Lower, int End) right, float flatLeft = 1, float flatRight = 1)
    {
        if (leanLeft == default) return;
        Matrix4x4 footLeft = model[left.End], footRight = model[right.End];
        BoneTurns.Move(skeleton, model, hips, Matrix4x4.CreateTranslation(0, Hips, 0));
        Foot(skeleton, model, left, footLeft, Left, leanLeft, flatLeft);
        Foot(skeleton, model, right, footRight, Right, leanRight, flatRight);
    }

    static void Foot(Skeleton skeleton, Span<Matrix4x4> model, (int Upper, int Lower, int End) leg, in Matrix4x4 foot, float offset, Quaternion lean, float flat)
    {
        var turn = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, lean, Math.Clamp(flat, 0, 1)) * BoneTransform.FromMatrix(foot).Rotation);
        TwoBoneIk.Solve(skeleton, model, leg.Upper, leg.Lower, leg.End, foot.Translation + new Vector3(0, offset, 0), turn, Vector3.Zero, 1, 1);
    }
}

/// <summary>A joint's range as a cone and a twist, for a bone's turn from its rest.</summary>
public struct SwingTwistLimit
{
    /// <summary>The bone's own length, in its space.</summary>
    public Vector3 Axis;
    /// <summary>Radians: how far the bone may swing from its rest, and turn about itself each way.</summary>
    public float Swing, TwistMin, TwistMax;

    /// <summary>The nearest turn within the range. <paramref name="turn"/> is from the rest: <c>conj(rest) * local</c>.</summary>
    public readonly Quaternion Clamp(Quaternion turn)
    {
        var axis = Vector3.Normalize(Axis);
        // turn = swing * twist: the twist is its part about the axis.
        float along = Vector3.Dot(new Vector3(turn.X, turn.Y, turn.Z), axis);
        var twist = new Quaternion(axis * along, turn.W);
        twist = twist.LengthSquared() > 1e-10f ? Quaternion.Normalize(twist) : Quaternion.Identity;
        var swing = Quaternion.Normalize(turn * Quaternion.Conjugate(twist));
        if (swing.W < 0) swing = Quaternion.Negate(swing);
        float angle = 2 * MathF.Acos(Math.Clamp(swing.W, -1, 1));
        if (angle > Swing) swing = Quaternion.Slerp(Quaternion.Identity, swing, Swing / angle);
        float about = 2 * MathF.Atan2(along, turn.W);
        about -= MathF.Floor(about / MathF.Tau + .5f) * MathF.Tau;
        return Quaternion.Normalize(swing * Quaternion.CreateFromAxisAngle(axis, Math.Clamp(about, TwistMin, TwistMax)));
    }
}
