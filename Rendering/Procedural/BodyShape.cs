using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>
/// Body proportions: a rig's rest pose with each part a little larger or smaller (the torso and the limbs lengthened or
/// shortened, the head, the hands and the feet scaled, the shoulders and the hips set wider or narrower), each segment
/// changed about its own joint so the skinned mesh follows (the skin matrices are the variant's pose times the original
/// bind inverse). The feet stay on the ground: the body is lifted or lowered by the change in leg length. Height and
/// thickness are scales of the whole figure, applied with its world transform.
/// </summary>
public static class BodyShape
{
    /// <summary>Scales of each part (1: as authored).</summary>
    public readonly record struct Proportions(float Torso, float Limbs, float Head, float Shoulders, float Hips, float Hands, float Feet)
    {
        public static readonly Proportions Authored = new(1, 1, 1, 1, 1, 1, 1);
    }

    /// <summary>A rig with the torso scaled by <paramref name="torso"/> and the arms and legs by <paramref name="limbs"/>.</summary>
    public static BodyRig Vary(BodyRig rig, float torso, float limbs) => Vary(rig, new Proportions(torso, limbs, 1, 1, 1, 1, 1));

    public static BodyRig Vary(BodyRig rig, Proportions s)
    {
        var rest = rig.Rest;
        int n = rest.Length;
        var ik = rig.Ik;
        var change = new Matrix[n];
        var spine = rest[rig.Spine].Translation;
        float torso = s.Torso, limbs = s.Limbs;
        // Lift that keeps the ankles where they were.
        float lift = 0;
        foreach (var leg in ik.Legs) lift += (limbs - 1) * (rest[leg.Upper[0]].M42 - rest[leg.End[0]].M42) * .5f;
        var up = new Vector3(0, lift, 0);
        Vector3 TorsoShift(Vector3 p) => new(0, (p.Y - spine.Y) * (torso - 1), 0);
        // Everything starts lifted; the torso stretches upward from the spine joint.
        for (int i = 0; i < n; i++) change[i] = Matrix.CreateTranslation(up);
        foreach (int i in Descendants(rig, ik.Pitch[1]).Append(rig.Spine))
            change[i] = Matrix.CreateTranslation(-spine) * Matrix.CreateScale(1, torso, 1) * Matrix.CreateTranslation(spine + up);
        // The neck and head move with the top of the torso; the head (from its first bone, the skull) scales about itself.
        var neckShift = TorsoShift(rest[ik.Pitch[2][0]].Translation) + up;
        foreach (int i in ik.Pitch[2]) change[i] = Matrix.CreateTranslation(neckShift);
        if (s.Head != 1 && ik.Pitch[2].Length > 1)
        {
            var neck = rest[ik.Pitch[2][0]].Translation;
            // The skull: the nearest bone above the neck joint (its children are the face).
            int skull = ik.Pitch[2].Skip(1).OrderBy(i => Vector3.Distance(rest[i].Translation, neck)).First();
            var pivot = rest[skull].Translation;
            foreach (int i in ik.Pitch[2].Where(i => i != ik.Pitch[2][0]))
                change[i] = Matrix.CreateTranslation(-pivot) * Matrix.CreateScale(s.Head) * Matrix.CreateTranslation(pivot + neckShift);
        }
        foreach (var arm in ik.Arms)
        {
            var root = rest[arm.Upper[0]].Translation;
            var wider = new Vector3((root.X - spine.X) * (s.Shoulders - 1), 0, 0);
            Limb(arm, TorsoShift(root) + up + wider, s.Hands);
        }
        foreach (var leg in ik.Legs)
        {
            var root = rest[leg.Upper[0]].Translation;
            Limb(leg, up + new Vector3((root.X - spine.X) * (s.Hips - 1), 0, 0), s.Feet);
        }

        void Limb(CharacterIkRig.Limb limb, Vector3 attach, float end)
        {
            var root = rest[limb.Upper[0]].Translation; var joint = rest[limb.Lower[0]].Translation; var tip = rest[limb.End[0]].Translation;
            var newRoot = root + attach;
            var newJoint = newRoot + (joint - root) * limbs;
            var newEnd = newJoint + (tip - joint) * limbs;
            foreach (int i in limb.Upper) change[i] = Stretch(root, joint - root, limbs, newRoot);
            foreach (int i in limb.Lower) change[i] = Stretch(joint, tip - joint, limbs, newJoint);
            foreach (int i in limb.End) change[i] = Matrix.CreateTranslation(-tip) * Matrix.CreateScale(end) * Matrix.CreateTranslation(newEnd);
        }
        var varied = new Matrix[n];
        for (int i = 0; i < n; i++) varied[i] = rest[i] * change[i];
        var copy = new BodyRig { Rest = varied, Upper = rig.Upper, Spine = rig.Spine, Ik = ik.Variant(varied) };
        return copy;
    }

    /// <summary>Scales by <paramref name="s"/> along <paramref name="axis"/> about <paramref name="from"/>, then moves that point to <paramref name="to"/>.</summary>
    static Matrix Stretch(Vector3 from, Vector3 axis, float s, Vector3 to)
    {
        axis = Vector3.Normalize(axis);
        float k = s - 1;
        var scale = new Matrix(
            1 + k * axis.X * axis.X, k * axis.X * axis.Y, k * axis.X * axis.Z, 0,
            k * axis.Y * axis.X, 1 + k * axis.Y * axis.Y, k * axis.Y * axis.Z, 0,
            k * axis.Z * axis.X, k * axis.Z * axis.Y, 1 + k * axis.Z * axis.Z, 0,
            0, 0, 0, 1);
        return Matrix.CreateTranslation(-from) * scale * Matrix.CreateTranslation(to);
    }

    /// <summary>The chest's bones without the arms and the neck (they move with their own segments).</summary>
    static IEnumerable<int> Descendants(BodyRig rig, int[] chest)
    {
        var ik = rig.Ik;
        var skip = new HashSet<int>(ik.Pitch[2]);
        foreach (var arm in ik.Arms) { skip.UnionWith(arm.Upper); skip.UnionWith(arm.Lower); skip.UnionWith(arm.End); }
        return chest.Where(i => !skip.Contains(i));
    }
}
