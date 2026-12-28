using System.Text.Json;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>
/// What one body can do without its parts running into one another, measured once at setup with its colliders
/// (<see cref="BodyColliders"/>, fitted to its skin: <see cref="Measure"/>) and kept as plain numbers
/// in a file of the game's (<see cref="Save"/>): how far its elbows and knees fold before forearm meets upper arm and calf meets
/// thigh, how thick its limbs are, and the outline of its trunk and head that a hand or an elbow must stay out of. The procedural body
/// restricts every limb it solves with these (<see cref="CharacterIkRig"/>) as arithmetic on the bones it already has:
/// the game builds no collider for a character. A body with no measurements uses <see cref="Default"/>: an average
/// adult's joints and no outline.
/// </summary>
public sealed class BodyLimits
{
    /// <summary>The furthest the elbow and the knee bend from straight (degrees).</summary>
    public float ElbowFold { get; set; } = 146;
    public float KneeFold { get; set; } = 146;
    /// <summary>How thick the limbs are (radii, metres): what must clear the trunk, the head and the other limbs.</summary>
    public float UpperArm { get; set; } = .05f;
    public float Forearm { get; set; } = .042f;
    public float Hand { get; set; } = .036f;
    public float Thigh { get; set; } = .085f;
    public float Shin { get; set; } = .06f;
    public float Foot { get; set; } = .05f;
    /// <summary>How far the foot (the shoe) reaches ahead of the ankle, to its toes' end (metres).</summary>
    public float FootAhead { get; set; } = .19f;
    /// <summary>A stretch of the trunk's (or the head's) outline: a rounded bar from A to B in the rest pose, moving with one bone.</summary>
    public sealed class Bar
    {
        public int Bone { get; set; }
        public float[] A { get; set; }
        public float[] B { get; set; }
        public float Radius { get; set; }
    }
    /// <summary>The trunk from the pelvis up to the shoulders, then the head: where no hand, forearm or elbow may be.</summary>
    public Bar[] Outline { get; set; } = [];
    /// <summary>The bones whose turn from the rest pose is the pelvis's and the head's (-1: not known).</summary>
    public int PelvisBone { get; set; } = -1;
    public int HeadBone { get; set; } = -1;
    /// <summary>
    /// Each hand's own axes in its bone's space (left then right), for a rig whose rest pose does not show them (null:
    /// from the rest pose, where the wrists are straight and the palms face the thighs or, on arms held out, the ground): the way the fingers point with the
    /// wrist straight, and the way the palm faces.
    /// </summary>
    public float[][] Fingers { get; set; }
    public float[][] Palm { get; set; }
    /// <summary>The least a hanging arm stands out from the body's side (the sine of its angle out from straight down) so the arm clears the ribs and the hand the hip.</summary>
    public float ArmOut { get; set; } = .12f;
    /// <summary>How far apart the ankles and the knees stay (metres between their middles) so shins and thighs do not cross.</summary>
    public float AnkleGap { get; set; } = .13f;
    public float KneeGap { get; set; } = .17f;
    /// <summary>How tall the body sits: from its hip joints to the crown of its head (metres), which a cabin's headroom is measured against.</summary>
    public float Sitting { get; set; } = .93f;

    public static readonly BodyLimits Default = new();

    public override string ToString() =>
        $"elbow folds to {ElbowFold:F0}, knee to {KneeFold:F0}; radii arm {UpperArm:F3}/{Forearm:F3}, hand {Hand:F3}, leg {Thigh:F3}/{Shin:F3}; arm out {ArmOut:F2}, ankles {AnkleGap:F2} knees {KneeGap:F2} apart; sits {Sitting:F2} tall; outline of {Outline.Length}";

    static float[] F(Vector3 v) => [v.X, v.Y, v.Z];
    internal static Vector3 V(float[] f) => new(f[0], f[1], f[2]);

    /// <summary>Measures a body's limits with its colliders and its skin (setup time).</summary>
    public static BodyLimits Measure(BodyColliders c, IReadOnlyList<SkinPoint> skin = null)
    {
        var limits = new BodyLimits { PelvisBone = c.PelvisBone, HeadBone = c.HeadBone };
        var rig = c.Rig;
        // A joint folds until the flesh either side of it meets: the far segment, three fifths of the way along, touching
        // the near one (cloth and muscle give three centimetres between them).
        static float Fold(BodyColliders.Capsule near, BodyColliders.Capsule far)
        {
            float length = Vector3.Distance(far.A, far.B);
            float sine = Math.Clamp((near.Radius + far.Radius - .03f) / Math.Max(.05f, .6f * length), 0, 1);
            return 180 - MathHelper.ToDegrees(MathF.Asin(sine));
        }
        limits.ElbowFold = Math.Clamp(Math.Min(Fold(c[ColliderPart.UpperArmL], c[ColliderPart.ForearmL]), Fold(c[ColliderPart.UpperArmR], c[ColliderPart.ForearmR])), 130, 150);
        limits.KneeFold = Math.Clamp(Math.Min(Fold(c[ColliderPart.ThighL], c[ColliderPart.ShinL]), Fold(c[ColliderPart.ThighR], c[ColliderPart.ShinR])), 130, 150);
        float Thickest(ColliderPart a, ColliderPart b) => Math.Max(c[a].Radius, c[b].Radius);
        limits.UpperArm = Thickest(ColliderPart.UpperArmL, ColliderPart.UpperArmR); limits.Forearm = Thickest(ColliderPart.ForearmL, ColliderPart.ForearmR);
        limits.Hand = Thickest(ColliderPart.HandL, ColliderPart.HandR);
        limits.Thigh = Thickest(ColliderPart.ThighL, ColliderPart.ThighR); limits.Shin = Thickest(ColliderPart.ShinL, ColliderPart.ShinR);
        limits.Foot = Thickest(ColliderPart.FootL, ColliderPart.FootR);
        // (forward is -z; the collider's round end is part of the shoe)
        float Ahead(ColliderPart part, CharacterIkRig.Limb leg) => rig.Rest[leg.End[0]].M43 - Math.Min(c[part].A.Z, c[part].B.Z) + c[part].Radius * .6f;
        limits.FootAhead = Math.Clamp(Math.Max(Ahead(ColliderPart.FootL, rig.Ik.Legs[0]), Ahead(ColliderPart.FootR, rig.Ik.Legs[1])), .12f, .3f);
        limits.Outline = c.Capsules.Where(k => k.Part <= ColliderPart.Head && k.Part != ColliderPart.Neck)
            .Select(k => new Bar { Bone = k.Bone, A = F(k.A), B = F(k.B), Radius = k.Radius }).ToArray();

        // The hanging arm: out from the shoulder until the upper arm's far half clears the trunk beside it and the
        // forearm and hand clear the hip (both may press a centimetre or two into cloth).
        float armOut = .06f;
        for (int s = 0; s < 2; s++)
        {
            var upper = c[ColliderPart.UpperArmL + 3 * s]; var fore = c[ColliderPart.ForearmL + 3 * s];
            var shoulder = rig.Rest[rig.Ik.Arms[s].Upper[0]].Translation;
            float side = MathF.Sign(shoulder.X); if (side == 0) side = s == 0 ? -1 : 1;
            float upperLength = rig.Ik.Arms[s].UpperLength, lowerLength = rig.Ik.Arms[s].LowerLength;
            for (float sine = .06f; sine <= .5f; sine += .01f)
            {
                var down = Vector3.Normalize(new Vector3(side * sine, -MathF.Sqrt(1 - sine * sine), 0));
                var elbow = shoulder + down * upperLength; var wrist = elbow + down * lowerLength; var tip = wrist + down * .1f;
                bool clear = true;
                foreach (var k in c.Capsules)
                {
                    if (k.Part > ColliderPart.Chest) continue;
                    if (BodyColliders.SegmentDistance(Vector3.Lerp(shoulder, elbow, .5f), elbow, k.A, k.B, out _, out _) < upper.Radius + k.Radius - .02f) clear = false;
                    if (BodyColliders.SegmentDistance(elbow, tip, k.A, k.B, out _, out _) < fore.Radius + k.Radius - .01f) clear = false;
                }
                foreach (var part in new[] { ColliderPart.ThighL + 3 * s })
                {
                    var k = c[part];
                    if (BodyColliders.SegmentDistance(elbow, tip, k.A, Vector3.Lerp(k.A, k.B, .6f), out _, out _) < fore.Radius + k.Radius - .015f) clear = false;
                }
                armOut = Math.Max(armOut, sine);
                if (clear) break;
            }
        }
        limits.ArmOut = Math.Clamp(armOut, .08f, .4f);
        var head = c[ColliderPart.Head];
        limits.Sitting = Math.Max(head.A.Y, head.B.Y) + head.Radius - (rig.Rest[rig.Ik.Legs[0].Upper[0]].M42 + rig.Rest[rig.Ik.Legs[1].Upper[0]].M42) * .5f;
        limits.AnkleGap = Math.Clamp(2 * limits.Shin * .92f, .1f, .2f);
        limits.KneeGap = Math.Clamp(2 * (limits.Thigh * .55f + limits.Shin * .45f) * .95f, .12f, .24f);

        return limits;
    }

    // ---------------------------------------------------------------- the file
    /// <summary>A file of limits: each body's by its name, one for each of its shapes (<see cref="BodyShape"/>).</summary>
    public static Dictionary<string, BodyLimits[]> Load(string path)
    {
        if (!File.Exists(path)) return new();
        return JsonSerializer.Deserialize<Dictionary<string, BodyLimits[]>>(File.ReadAllText(path)) ?? new();
    }

    public static void Save(string path, Dictionary<string, BodyLimits[]> limits)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(limits, new JsonSerializerOptions { WriteIndented = false }));
    }

    /// <summary>The limits of a body's shape from the file (<see cref="Default"/> when it has none).</summary>
    public static BodyLimits Of(Dictionary<string, BodyLimits[]> file, string body, int shape = 0) =>
        file != null && file.TryGetValue(body, out var list) && list.Length > 0 ? list[Math.Min(shape, list.Length - 1)] : Default;
}
