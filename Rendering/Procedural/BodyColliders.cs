using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>The parts of a body the setup-time colliders stand for.</summary>
public enum ColliderPart
{
    Pelvis, Belly, Waist, Chest, Shoulders, Neck, Head,
    UpperArmL, ForearmL, HandL, UpperArmR, ForearmR, HandR,
    ThighL, ShinL, FootL, ThighR, ShinR, FootR,
    Count,
}

/// <summary>A skin vertex in the rig's rest pose (model space) and the bone that moves it most.</summary>
public readonly record struct SkinPoint(Vector3 Position, int Bone);

/// <summary>
/// Colliders for a body, for setup time (<see cref="BodyLimits.Measure"/>, checks of poses, fitting seats): a
/// capsule per limb segment, hand, foot, the neck and the head, and five capsules lying across the trunk from the pelvis
/// to the shoulders, each fitted to the skin it stands for and carried by one bone. Posed with the body they say where
/// its parts overlap (a hand in the chest, a knee in the other thigh) and whether a seated body stays inside a cabin.
/// The game itself never builds them: what they find is baked into restrictions (<see cref="BodyLimits"/>, a seat's place) that the procedural body applies as plain arithmetic.
/// </summary>
public sealed class BodyColliders
{
    /// <summary>A capsule in the rest pose (model space), carried by <see cref="Bone"/>.</summary>
    public readonly record struct Capsule(ColliderPart Part, int Bone, Vector3 A, Vector3 B, float Radius);
    /// <summary>A capsule as posed.</summary>
    public struct Posed { public ColliderPart Part; public Vector3 A, B; public float Radius; }

    public readonly Capsule[] Capsules;
    public readonly BodyRig Rig;
    /// <summary>The bones that carry the pelvis, the chest and the head (their turn from the rest pose is the part's frame).</summary>
    public readonly int PelvisBone, ChestBone, HeadBone;
    readonly Matrix[] restInverse;

    BodyColliders(BodyRig rig, Capsule[] capsules, int pelvis, int chest, int head)
    {
        Rig = rig; Capsules = capsules; PelvisBone = pelvis; ChestBone = chest; HeadBone = head;
        restInverse = rig.Rest.Select(Matrix.Invert).ToArray();
    }

    public Capsule this[ColliderPart part] => Capsules[Array.FindIndex(Capsules, c => c.Part == part)];

    /// <summary>Where every capsule is with the body posed as <paramref name="bones"/> (model space).</summary>
    public void Pose(Matrix[] bones, Posed[] into)
    {
        for (int i = 0; i < Capsules.Length; i++)
        {
            var c = Capsules[i];
            var m = restInverse[c.Bone] * bones[c.Bone];
            into[i] = new Posed { Part = c.Part, A = Vector3.Transform(c.A, m), B = Vector3.Transform(c.B, m), Radius = c.Radius };
        }
    }

    /// <summary>How a part has turned and moved from the rest pose.</summary>
    public Matrix Frame(Matrix[] bones, int bone) => restInverse[bone] * bones[bone];

    static float Percentile(List<float> values, float p, float fallback)
    {
        if (values.Count == 0) return fallback;
        values.Sort();
        return values[Math.Clamp((int)(p * (values.Count - 1) + .5f), 0, values.Count - 1)];
    }

    /// <summary>
    /// Fits the colliders to a rig's skin (vertices in the rest pose). With no skin, a grown adult's proportions stand in.
    /// </summary>
    public static BodyColliders Fit(BodyRig rig, IReadOnlyList<SkinPoint> skin)
    {
        var rest = rig.Rest; var ik = rig.Ik;
        int n = rest.Length;
        // Which segment each bone belongs to (-1: the trunk).
        var segment = new int[n];
        Array.Fill(segment, -1);
        for (int s = 0; s < 2; s++)
        {
            foreach (int b in ik.Arms[s].Upper) segment[b] = (int)ColliderPart.UpperArmL + 3 * s;
            foreach (int b in ik.Arms[s].Lower) segment[b] = (int)ColliderPart.ForearmL + 3 * s;
            foreach (int b in ik.Arms[s].End) segment[b] = (int)ColliderPart.HandL + 3 * s;
            foreach (int b in ik.Legs[s].Upper) segment[b] = (int)ColliderPart.ThighL + 3 * s;
            foreach (int b in ik.Legs[s].Lower) segment[b] = (int)ColliderPart.ShinL + 3 * s;
            foreach (int b in ik.Legs[s].End) segment[b] = (int)ColliderPart.FootL + 3 * s;
        }
        foreach (int b in ik.Pitch[2]) if (segment[b] < 0) segment[b] = (int)ColliderPart.Head;
        var byPart = new List<Vector3>[(int)ColliderPart.Count];
        for (int i = 0; i < byPart.Length; i++) byPart[i] = new();
        var trunk = new List<SkinPoint>();
        foreach (var p in skin)
        {
            if (p.Bone < 0 || p.Bone >= n) continue;
            if (segment[p.Bone] >= 0) byPart[segment[p.Bone]].Add(p.Position); else trunk.Add(p);
        }
        var list = new List<Capsule>();

        // ---- the limbs: joint to joint, as thick as the skin between the joints
        void Segment(ColliderPart part, int bone, Vector3 a, Vector3 b, float fallback, float low, float high)
        {
            var axis = b - a; float length = axis.Length();
            if (length < 1e-4f) { list.Add(new Capsule(part, bone, a, b, fallback)); return; }
            axis /= length;
            var d = new List<float>();
            foreach (var p in byPart[(int)part])
            {
                float t = Vector3.Dot(p - a, axis);
                if (t < length * .2f || t > length * .85f) continue;
                d.Add((p - a - axis * t).Length());
            }
            float r = Math.Clamp(Percentile(d, .7f, fallback), low, high);
            list.Add(new Capsule(part, bone, a, b, r));
        }
        Vector3 J(int bone) => rest[bone].Translation;
        float floor = float.MaxValue;
        foreach (var leg in ik.Legs) foreach (int b in leg.End) floor = Math.Min(floor, J(b).Y);
        if (skin.Count > 0) floor = Math.Min(floor, skin.Min(p => p.Position.Y));
        for (int s = 0; s < 2; s++)
        {
            var arm = ik.Arms[s]; var leg = ik.Legs[s];
            Segment(ColliderPart.UpperArmL + 3 * s, arm.Upper[0], J(arm.Upper[0]), J(arm.Lower[0]), .05f, .035f, .075f);
            Segment(ColliderPart.ForearmL + 3 * s, arm.Lower[0], J(arm.Lower[0]), J(arm.End[0]), .042f, .03f, .06f);
            // The hand: from the wrist through the middle of its skin (or of its finger bones) and as far again.
            var wrist = J(arm.End[0]);
            var middle = Vector3.Zero;
            var handSkin = byPart[(int)ColliderPart.HandL + 3 * s];
            if (handSkin.Count > 8) { foreach (var p in handSkin) middle += p; middle /= handSkin.Count; }
            else if (arm.End.Length > 1) { for (int k = 1; k < arm.End.Length; k++) middle += J(arm.End[k]); middle /= arm.End.Length - 1; }
            else middle = wrist + Vector3.Normalize(wrist - J(arm.Lower[0])) * .07f;
            var reach = middle - wrist;
            if (reach.Length() < .03f) reach = Vector3.Normalize(wrist - J(arm.Lower[0])) * .07f;
            if (reach.Length() > .1f) reach = Vector3.Normalize(reach) * .1f;
            list.Add(new Capsule(ColliderPart.HandL + 3 * s, arm.End[0], wrist + reach * .35f, wrist + reach * 1.6f, .036f));
            Segment(ColliderPart.ThighL + 3 * s, leg.Upper[0], J(leg.Upper[0]), J(leg.Lower[0]), .08f, .055f, .115f);
            Segment(ColliderPart.ShinL + 3 * s, leg.Lower[0], J(leg.Lower[0]), J(leg.End[0]), .055f, .04f, .08f);
            // The foot: along the sole from under the ankle to the toes (the body faces -Z).
            var ankle = J(leg.End[0]);
            float toe = ankle.Z - .16f;
            var footSkin = byPart[(int)ColliderPart.FootL + 3 * s];
            if (footSkin.Count > 8) toe = Percentile(footSkin.Select(p => p.Z).ToList(), .03f, toe);
            else foreach (int b in leg.End) toe = Math.Min(toe, J(b).Z - .05f);
            float fr = Math.Clamp((ankle.Y - floor) * .5f, .03f, .055f);
            list.Add(new Capsule(ColliderPart.FootL + 3 * s, leg.End[0], new Vector3(ankle.X, floor + fr, ankle.Z + .02f), new Vector3(ankle.X, floor + fr, toe + fr), fr));
        }

        // ---- the head and the neck
        var neck = J(ik.Pitch[2][0]);
        var headSkin = byPart[(int)ColliderPart.Head];
        int headBone = ik.Pitch[2][^1];
        // The bone that carries the skull: of the neck's group, the one with most skin above the neck joint.
        if (skin.Count > 0)
        {
            var count = new Dictionary<int, int>();
            foreach (var p in skin) if (p.Bone >= 0 && p.Bone < n && segment[p.Bone] == (int)ColliderPart.Head && p.Position.Y > neck.Y + .06f) count[p.Bone] = count.GetValueOrDefault(p.Bone) + 1;
            if (count.Count > 0) headBone = count.MaxBy(c => c.Value).Key;
        }
        var skull = headSkin.Where(p => p.Y > neck.Y + .07f).ToList();
        Vector3 head; float headRadius = .095f, headHalf = .035f;
        if (skull.Count > 20)
        {
            float top = Percentile(skull.Select(p => p.Y).ToList(), .98f, neck.Y + .26f);
            float bottom = neck.Y + .07f;
            var c = Vector3.Zero; foreach (var p in skull) c += p; c /= skull.Count;
            headRadius = Math.Clamp(Percentile(skull.Select(p => new Vector2(p.X - c.X, p.Z - c.Z).Length()).ToList(), .8f, .095f), .08f, .125f);
            headHalf = Math.Max(0, (top - bottom) * .5f - headRadius);
            head = new Vector3(c.X, (top + bottom) * .5f, c.Z);
        }
        else head = neck + new Vector3(0, .17f, -.02f);
        list.Add(new Capsule(ColliderPart.Head, headBone, head - Vector3.Up * headHalf, head + Vector3.Up * headHalf, headRadius));
        list.Add(new Capsule(ColliderPart.Neck, ik.Pitch[2][0], neck, head - Vector3.Up * (headHalf + headRadius * .5f), .055f));

        // ---- the trunk: five capsules lying across it, from the crotch to the shoulders
        var hipL = J(ik.Legs[0].Upper[0]); var hipR = J(ik.Legs[1].Upper[0]);
        var shoulderL = J(ik.Arms[0].Upper[0]); var shoulderR = J(ik.Arms[1].Upper[0]);
        float low = Math.Min(hipL.Y, hipR.Y) - .1f, high = Math.Max(neck.Y, Math.Max(shoulderL.Y, shoulderR.Y) + .04f);
        float hipWidth = MathF.Abs(hipR.X - hipL.X) * .5f + .075f, shoulderWidth = MathF.Abs(shoulderR.X - shoulderL.X) * .5f + .02f;
        // Central bones only carry the trunk (a collar bone is skinned to the shoulder but moves with the chest).
        var central = Enumerable.Range(0, n).Where(b => segment[b] < 0 && MathF.Abs(J(b).X) < .03f).ToList();
        int pelvisBone = Enumerable.Range(0, n).Where(b => segment[b] < 0 && !rig.Upper[b]).DefaultIfEmpty(rig.Spine)
            .MinBy(b => Vector3.Distance(J(b), (hipL + hipR) * .5f));
        int chestBone = ik.Pitch[1][0];
        const int Bands = 5;
        for (int k = 0; k < Bands; k++)
        {
            float y0 = low + (high - low) * k / Bands, y1 = low + (high - low) * (k + 1) / Bands, yc = (y0 + y1) * .5f;
            var band = trunk.Where(p => p.Position.Y >= y0 - .01f && p.Position.Y <= y1 + .01f).ToList();
            float t = (k + .5f) / Bands;
            float halfWidth = MathHelper.Lerp(hipWidth, shoulderWidth, t), halfDepth = MathHelper.Lerp(.115f, .11f, t), cx = 0, cz = MathHelper.Lerp((hipL.Z + hipR.Z) * .5f, (shoulderL.Z + shoulderR.Z) * .5f, t);
            int bone = !rig.Upper[pelvisBone] && k < 2 ? pelvisBone : k < 3 ? rig.Spine : chestBone;
            if (band.Count > 30)
            {
                var xs = band.Select(p => p.Position.X).ToList(); var zs = band.Select(p => p.Position.Z).ToList();
                float x0 = Percentile(xs, .04f, -halfWidth), x1 = Percentile(xs, .96f, halfWidth);
                float z0 = Percentile(zs, .06f, -halfDepth), z1 = Percentile(zs, .94f, halfDepth);
                halfWidth = (x1 - x0) * .5f; halfDepth = (z1 - z0) * .5f; cx = (x0 + x1) * .5f; cz = (z0 + z1) * .5f;
                // The central bone that moves most of this band's skin.
                var owners = band.Where(p => central.Contains(p.Bone)).GroupBy(p => p.Bone).ToList();
                if (owners.Count > 0) bone = owners.MaxBy(g => g.Count()).Key;
            }
            // The band is as deep as its skin and no taller than its share of the trunk (bands overlap a little).
            float r = Math.Min(halfDepth, (y1 - y0) * .5f + .035f);
            float half = Math.Max(0, halfWidth - r);
            list.Add(new Capsule(ColliderPart.Pelvis + k, bone, new Vector3(cx - half, yc, cz), new Vector3(cx + half, yc, cz), r));
        }
        return new BodyColliders(rig, list.OrderBy(c => c.Part).ToArray(), pelvisBone, chestBone, headBone);
    }

    /// <summary>
    /// The same colliders on a rig of other proportions (<see cref="BodyShape.Vary"/>): each capsule follows the change
    /// of its bone; hands, feet and heads grow or shrink with it.
    /// </summary>
    public BodyColliders For(BodyRig variant)
    {
        var capsules = new Capsule[Capsules.Length];
        for (int i = 0; i < capsules.Length; i++)
        {
            var c = Capsules[i];
            var change = restInverse[c.Bone] * variant.Rest[c.Bone];
            float scale = 1;
            if (c.Part is ColliderPart.HandL or ColliderPart.HandR or ColliderPart.FootL or ColliderPart.FootR or ColliderPart.Head)
                scale = MathF.Cbrt(MathF.Abs(change.Determinant()));
            capsules[i] = c with { A = Vector3.Transform(c.A, change), B = Vector3.Transform(c.B, change), Radius = c.Radius * scale };
        }
        return new BodyColliders(variant, capsules, PelvisBone, ChestBone, HeadBone);
    }

    // ---------------------------------------------------------------- geometry
    /// <summary>The nearest points of two segments and the distance between them.</summary>
    public static float SegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2, out Vector3 c1, out Vector3 c2)
    {
        var d1 = q1 - p1; var d2 = q2 - p2; var r = p1 - p2;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        float s, t;
        if (a <= 1e-9f && e <= 1e-9f) { c1 = p1; c2 = p2; return Vector3.Distance(c1, c2); }
        if (a <= 1e-9f) { s = 0; t = Math.Clamp(f / e, 0, 1); }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e <= 1e-9f) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
            else
            {
                float b = Vector3.Dot(d1, d2), denom = a * e - b * b;
                s = denom > 1e-9f ? Math.Clamp((b * f - c * e) / denom, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); }
            }
        }
        c1 = p1 + d1 * s; c2 = p2 + d2 * t;
        return Vector3.Distance(c1, c2);
    }

    /// <summary>How deep two posed capsules overlap (metres; negative: the gap between them).</summary>
    public static float Overlap(in Posed a, in Posed b) => a.Radius + b.Radius - SegmentDistance(a.A, a.B, b.A, b.B, out _, out _);

    /// <summary>The part of a capsule from <paramref name="from"/> to <paramref name="to"/> along it (0 at A, 1 at B).</summary>
    public static Posed Slice(in Posed c, float from, float to) =>
        new() { Part = c.Part, A = Vector3.Lerp(c.A, c.B, from), B = Vector3.Lerp(c.A, c.B, to), Radius = c.Radius };
}
