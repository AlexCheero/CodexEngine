using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>
/// A two-handed thing (a gun) in any body's hands, by IK on its <see cref="BodyRig"/>: hold poses made for one skeleton
/// (<see cref="HoldPose"/>) cannot be given to another, so what they show is measured once in terms that carry over (the gun's
/// place from the firing shoulder over the arm's reach, its turn, and each hand's wrist, fingers and palm in the gun's own
/// space: the right on the grip, the left on the handguard of a long gun or cupping a pistol's grip) and rebuilt on the
/// other body: the gun swings about the firing shoulder to the aim's pitch (the trunk keeps its pose, the neck bends), about the firing shoulder with the kick, and
/// each hand reaches its place on the gun with the fingers closed round it.
/// </summary>
public sealed class IkHold
{
    /// <summary>Per aim key (0 ready, 1 sighted): the gun's turn in the body's frame, its place from the right shoulder in reaches.</summary>
    readonly Matrix[] turn = new Matrix[2];
    readonly Vector3[] place = new Vector3[2];
    /// <summary>Per hand (0 left, 1 right), per aim key: the wrist, the fingers' way and the palm's in the gun's space.</summary>
    readonly Vector3[,] wrist = new Vector3[2, 2], fingers = new Vector3[2, 2], palm = new Vector3[2, 2];
    /// <summary>Each of the gun's nodes relative to its root node (as the hold has them).</summary>
    Matrix[] nodes = [Matrix.Identity];
    /// <summary>A long gun: the support arm's elbow goes down under the handguard.</summary>
    public bool LongGun { get; private set; }

    /// <summary>The gun's node <paramref name="i"/> relative to its root node.</summary>
    public Matrix Node(int i) => i >= 0 && i < nodes.Length ? nodes[i] : Matrix.Identity;

    /// <summary>Measures a hold as <paramref name="holder"/>, the rig its poses were made for, has it.</summary>
    public static IkHold From(HoldPose hold, BodyRig holder, bool longGun)
    {
        var h = new IkHold { LongGun = longGun };
        var ik = holder.Ik;
        var keys = new[] { hold.Ready, hold.Sighted };
        for (int k = 0; k < 2; k++)
        {
            var bones = keys[k];
            var gun = bones[hold.Bones];
            var shoulder = bones[ik.Arms[1].Upper[0]].Translation;
            var turned = gun; turned.Translation = Vector3.Zero;
            h.turn[k] = turned;
            h.place[k] = (gun.Translation - shoulder) / Math.Max(.1f, ik.Arms[1].Reach);
            var into = Matrix.Invert(gun);
            for (int a = 0; a < 2; a++)
            {
                var arm = ik.Arms[a];
                var (f, p) = arm.HandAxes(bones);
                h.wrist[a, k] = Vector3.Transform(bones[arm.End[0]].Translation, into);
                h.fingers[a, k] = Vector3.Normalize(Vector3.TransformNormal(f, into));
                h.palm[a, k] = Vector3.Normalize(Vector3.TransformNormal(p, into));
            }
        }
        if (hold.Nodes > 0)
        {
            var root = Matrix.Invert(hold.Sighted[hold.Bones]);
            h.nodes = Enumerable.Range(0, hold.Nodes).Select(i => hold.Sighted[hold.Bones + i] * root).ToArray();
        }
        return h;
    }

    /// <summary>
    /// Puts the gun in the posed body's hands (<paramref name="bones"/>, model space): the arms raised and the neck bent to the aim's
    /// <paramref name="pitch"/> (degrees, positive down), the gun ready or sighted by <paramref name="aim"/> and kicked back
    /// and up by <paramref name="kick"/> about the firing shoulder, both hands on it. Returns the gun's root in model space.
    /// </summary>
    public Matrix Apply(BodyRig rig, Matrix[] bones, float pitch, float aim, float kick)
    {
        var ik = rig.Ik;
        float angle = -MathHelper.ToRadians(Math.Clamp(pitch, -70, 70));
        // The arms alone carry the gun to the pitch; the trunk keeps its pose and the head looks along the gun (as
        // with a hold pose: CharacterIkRig.Aim).
        if (ik.Pitch.Length > 2)
            Bend(bones, ik.Pitch[2], Math.Clamp(angle * .8f, -MathHelper.ToRadians(45), MathHelper.ToRadians(45)));
        var shoulder = bones[ik.Arms[1].Upper[0]].Translation;
        float reach = ik.Arms[1].Reach;
        aim = Math.Clamp(aim, 0, 1);
        var gun = Matrix.Lerp(turn[0], turn[1], aim);
        gun.Translation = shoulder + Vector3.Lerp(place[0], place[1], aim) * reach;
        // About the firing shoulder by the pitch (and a little more with the kick), the kick back along the barrel.
        gun *= CharacterIkRig.AroundX(shoulder, angle + MathHelper.ToRadians(5) * kick);
        gun.Translation += Vector3.TransformNormal(Vector3.Backward * (.045f * kick), gun);
        // Each hand to its place on the gun: the right first (it carries the gun), then the left.
        for (int a = 1; a >= 0; a--)
        {
            if (a >= ik.Arms.Length) continue;
            var arm = ik.Arms[a];
            var at = Vector3.Transform(Vector3.Lerp(wrist[a, 0], wrist[a, 1], aim), gun);
            var f = Vector3.TransformNormal(Vector3.Lerp(fingers[a, 0], fingers[a, 1], aim), gun);
            var p = Vector3.TransformNormal(Vector3.Lerp(palm[a, 0], palm[a, 1], aim), gun);
            var target = arm.Oriented(bones[arm.End[0]], f, p);
            target.Translation = at;
            float side = a == 0 ? -1 : 1;
            var pole = a == 0 && LongGun ? new Vector3(-.35f, -1, .1f) : new Vector3(side * .55f, -1, .25f);
            ik.Reach(bones, a, target, Vector3.Normalize(pole), LimbUse.Grip);
            if (a == 0 && LongGun) arm.Straighten(bones, .3f);
            arm.Curl(bones, a == 1 ? 1.05f : LongGun ? .75f : .9f);
        }
        return gun;
    }

    static void Bend(Matrix[] bones, int[] group, float radians)
    {
        if (group.Length == 0) return;
        var around = CharacterIkRig.AroundX(bones[group[0]].Translation, radians);
        foreach (int i in group) bones[i] *= around;
    }
}
