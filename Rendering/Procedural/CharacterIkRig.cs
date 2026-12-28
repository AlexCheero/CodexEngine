using CodexEngine.Runtime.Animation;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>How a limb is being used when it is solved: what of it must be left as asked.</summary>
[Flags]
public enum LimbUse
{
    /// <summary>A free hand or foot: kept out of the body, its wrist or ankle within easy range.</summary>
    Natural = 0,
    /// <summary>The hand holds something (a gun, a bar, the ground it pushes on): it stays where it is put, turned as it is put, up to what a wrist can do at all.</summary>
    Grip = 1,
    /// <summary>The foot is flat on the ground: its ankle is left as the ground has it.</summary>
    Planted = 2,
    /// <summary>The hand is put on something near the body on purpose: it is not pushed away from the body.</summary>
    Touch = 4,
    /// <summary>No restrictions at all (the bare two-bone solve).</summary>
    Unrestrained = 8,
    /// <summary>
    /// A hanging or swinging arm: it lies against the hip and its hand brushes the thigh as it passes. It is kept out of
    /// the body's firm middle only, not held clear by the whole thickness of arm, hip and thigh (which stands the
    /// hands a hand's breadth wide of the body).
    /// </summary>
    Loose = 16,
}

/// <summary>
/// Two-bone limbs over a sampled skin in model space. Each joint owns its
/// roll and helper bones. Model space: x right, y up, z backward (the body faces -Z).
/// Every solve is restricted to what the body can do (<see cref="BodyLimits"/>, measured at setup with colliders fitted
/// to its skin): the elbow and the knee fold no further than their flesh allows, they point only where the shoulder and
/// the hip can turn them, hands and elbows stay out of the trunk, the head and the thighs, a wrist bends and a forearm
/// turns within their ranges, and a foot off the ground follows its shin. All of it is arithmetic on the bones' places:
/// no collider exists while the game runs.
/// </summary>
public sealed class CharacterIkRig
{
    public Limb[] Arms { get; set; }
    public Limb[] Legs { get; set; }
    /// <summary>Bone groups bent for view pitch: pelvis and spine, chest, neck and head.</summary>
    public int[][] Pitch { get; set; }
    /// <summary>
    /// Each bone's parent (-1: none), where the skeleton is known: the hands then close along their fingers' own joints
    /// (<see cref="Limb.Curl"/>) without a hold pose to learn a grip from.
    /// </summary>
    public int[] Parents { get; set; }
    Vector3 crouchShift;
    /// <summary>Standing and crouched eye heights, which size the squat.</summary>
    public float EyeHeight = 1.7f, CrouchEyeHeight = 1.05f;

    /// <summary>The ranges of motion this body's joints keep to: every body's (<see cref="JointTable.Current"/>) unless given its own.</summary>
    public JointTable Joints = JointTable.Current;

    BodyLimits limits = BodyLimits.Default;
    Matrix[] restInverse = [];
    Matrix[] reference = [];
    int pelvisBone, chestBone;
    Bar[] outline = [];
    /// <summary>What this body can do without its parts meeting (see <see cref="BodyLimits"/>).</summary>
    public BodyLimits Limits => limits;

    // (the ranges a limb keeps to are the joint table's, JointTable.Current: a free limb the plume shrunk by its Comfort,
    // a gripping hand the whole of it)

    /// <summary>The same limbs bound to another rest pose (a body of other proportions) with its own limits.</summary>
    public CharacterIkRig Variant(Matrix[] reference, BodyLimits limits = null)
    {
        static Limb Copy(Limb l) => new() { Upper = l.Upper, Lower = l.Lower, End = l.End };
        var rig = new CharacterIkRig { Arms = Arms.Select(Copy).ToArray(), Legs = Legs.Select(Copy).ToArray(), Pitch = Pitch, Parents = Parents, EyeHeight = EyeHeight, CrouchEyeHeight = CrouchEyeHeight, Joints = Joints };
        rig.Bind(reference, limits ?? this.limits);
        return rig;
    }

    public void Bind(Matrix[] reference, BodyLimits limits = null)
    {
        this.reference = reference;
        restInverse = reference.Select(Matrix.Invert).ToArray();
        for (int i = 0; i < Arms.Length; i++) Arms[i].Bind(this, reference, true, i);
        for (int i = 0; i < Legs.Length; i++) Legs[i].Bind(this, reference, false, i);
        if (Parents != null) foreach (var arm in Arms) arm.MakeGrip(reference, Parents);
        // Size the squat against the standing legs. A swinging foot can tuck past this resting angle without pushing
        // the entire pelvis up on each step.
        crouchShift = new Vector3(0, CrouchEyeHeight - EyeHeight, .26f);
        foreach (var leg in Legs)
        {
            var delta = reference[leg.Upper[0]].Translation + crouchShift - reference[leg.End[0]].Translation;
            float minVerticalSq = leg.CrouchReachSquared - delta.X * delta.X - delta.Z * delta.Z;
            if (minVerticalSq > 0f) crouchShift.Y += Math.Max(0f, MathF.Sqrt(minVerticalSq) - delta.Y);
        }
        SetLimits(limits ?? this.limits);
    }

    /// <summary>Gives the body its measured limits (after <see cref="Bind"/>).</summary>
    public void SetLimits(BodyLimits measured)
    {
        limits = measured ?? BodyLimits.Default;
        chestBone = Pitch[1][0];
        pelvisBone = limits.PelvisBone >= 0 && limits.PelvisBone < restInverse.Length ? limits.PelvisBone : Pitch[0][0];
        outline = limits.Outline.Where(b => b.Bone >= 0 && b.Bone < restInverse.Length)
            .Select(b => new Bar { Bone = b.Bone, A = BodyLimits.V(b.A), B = BodyLimits.V(b.B), Radius = b.Radius }).ToArray();
        if (limits.Fingers != null && limits.Palm != null)
            for (int i = 0; i < Arms.Length && i < limits.Fingers.Length; i++)
                Arms[i].SetHandAxes(BodyLimits.V(limits.Fingers[i]), BodyLimits.V(limits.Palm[i]));
    }

    /// <summary>
    /// How far a foot must be from its hip along <paramref name="axis"/> for the thigh to be flexed no further than a hip
    /// goes (the knee in front of that line by the leg's fold): zero when any distance will do.
    /// </summary>
    float UnfoldedFor(Matrix[] bones, Vector3 axis, float upper, float lower)
    {
        var pelvis = PelvisFrame(bones);
        var down = -Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, pelvis));
        var ahead = -Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, pelvis));
        // Only a foot ahead of the hips draws the knee up toward the chest.
        if (Vector3.Dot(axis, ahead) <= 0) return 0;
        float raised = MathF.Acos(Math.Clamp(Vector3.Dot(axis, down), -1, 1));
        float room = MathHelper.ToRadians(Joints.HipFlexMax - 8) - raised;
        if (room >= MathHelper.PiOver2) return 0;
        // The thigh stands off the hip-to-foot line by the angle whose cosine is along / upper: along must be at least this.
        float along = upper * MathF.Cos(Math.Max(0, room));
        float inside = along * along - (upper * upper - lower * lower);
        return inside <= 0 ? along : along + MathF.Sqrt(inside);
    }

    /// <summary>A part's turn (and move) from the rest pose: its frame.</summary>
    public Matrix Frame(Matrix[] bones, int bone) => restInverse[bone] * bones[bone];
    public Matrix ChestFrame(Matrix[] bones) => Frame(bones, chestBone);
    public Matrix PelvisFrame(Matrix[] bones) => Frame(bones, pelvisBone);

    // ---------------------------------------------------------------- the body's outline (numbers from the setup-time colliders)
    struct Bar { public int Bone; public Vector3 A, B; public float Radius; }

    /// <summary>The outline as the body is posed: the trunk and the head (first <paramref name="trunk"/> of them), then the thighs, then the shins.</summary>
    int PoseOutline(Matrix[] bones, Span<Bar> into, out int trunk, bool loose = false)
    {
        int n = 0;
        foreach (var b in outline)
        {
            if (n >= into.Length - 6) break;
            var m = restInverse[b.Bone] * bones[b.Bone];
            into[n++] = new Bar { A = Vector3.Transform(b.A, m), B = Vector3.Transform(b.B, m), Radius = b.Radius };
        }
        trunk = n;
        if (n == 0) return 0;
        foreach (var leg in Legs)
        {
            if (n >= into.Length) break;
            // (a thigh tapers to the knee; for a loose arm, whose hand brushes it in passing, the bars are the thigh's
            // firm middle, thinner than the cloth and flesh its measure goes round)
            var hip = bones[leg.Upper[0]].Translation; var knee = bones[leg.Lower[0]].Translation;
            var middle = Vector3.Lerp(hip, knee, .45f);
            into[n++] = new Bar { A = hip, B = middle, Radius = limits.Thigh * (loose ? .82f : .9f) };
            if (n < into.Length) into[n++] = new Bar { A = middle, B = Vector3.Lerp(hip, knee, .96f), Radius = limits.Thigh * (loose ? .74f : .86f) };
        }
        foreach (var leg in Legs)
        {
            if (n >= into.Length) break;
            var knee = bones[leg.Lower[0]].Translation; var ankle = bones[leg.End[0]].Translation;
            into[n++] = new Bar { A = knee, B = ankle, Radius = limits.Shin * .85f };
        }
        return n;
    }

    /// <summary>
    /// How far a free hand should move for its arm to be out of the body: the hand's middle out of everything, the
    /// forearm out of the trunk, the head and the legs, and the upper arm's far half out of the trunk below the
    /// shoulders (it lies against the ribs: only one well into them is moved).
    /// </summary>
    Vector3 ClearArm(Vector3 shoulder, Vector3 elbow, Vector3 wrist, ReadOnlySpan<Bar> bars, int trunk, bool loose = false)
    {
        var forearm = wrist - elbow;
        float length = forearm.Length();
        if (length < 1e-4f) return Vector3.Zero;
        forearm /= length;
        // The hand itself lies on beyond the wrist along the forearm: its middle, then its fingers' ends.
        var palm = wrist + forearm * .085f;
        // (a loose arm lies against the hip and its hand brushes the thigh: what is kept out is the limb's firm middle,
        // not the full girth its measure goes round. Held clear by their whole thickness, the hands swing wide of the body.)
        var move = PushOut(palm, limits.Hand * (loose ? .85f : 1), bars) - palm;
        var tips = wrist + forearm * .17f + move;
        move += PushOut(tips, limits.Hand * (loose ? 1 : .7f), bars) - tips;
        float foreRadius = Math.Max(.01f, limits.Forearm - (loose ? .03f : .012f));
        var from = Vector3.Lerp(elbow, wrist, .3f);
        float deepest = 0; Vector3 push = default;
        foreach (ref readonly var b in bars)
        {
            float d = BodyColliders.SegmentDistance(from, wrist, b.A, b.B, out var p, out var q);
            float depth = b.Radius + foreRadius - d;
            if (depth <= deepest) continue;
            // Near a bar's middle the short way out is anyone's guess: back toward the shoulder then, where the arm came from.
            var away = d > 1e-5f ? (p - q) / d : Vector3.Zero;
            float sure = Math.Clamp(d / Math.Max(.01f, b.Radius * .6f), 0, 1);
            var back = shoulder - p;
            if (sure < 1 && back.LengthSquared() > 1e-6f) away = Vector3.Normalize(away * sure + Vector3.Normalize(back) * (1 - sure));
            if (away.LengthSquared() < .5f) continue;
            // (the wrist moves further than a point part of the way along the forearm does)
            deepest = depth; push = away * (depth / Math.Max(.45f, Vector3.Distance(p, elbow) / length));
        }
        if (push.LengthSquared() > move.LengthSquared()) move = push;
        int below = Math.Min(bars.Length, Math.Max(0, trunk - 2));
        if (below > 0)
        {
            var half = Vector3.Lerp(shoulder, elbow, .55f);
            deepest = 0; push = default;
            for (int i = 0; i < below; i++)
            {
                ref readonly var b = ref bars[i];
                float d = BodyColliders.SegmentDistance(half, elbow, b.A, b.B, out var p, out var q);
                float depth = b.Radius + limits.UpperArm - d - .055f;
                if (depth <= deepest || d < 1e-5f) continue;
                deepest = depth; push = (p - q) / d * (depth * 1.5f);
            }
            // ... and out of a thigh drawn up beside it.
            for (int i = trunk; i < Math.Min(trunk + 4, bars.Length); i++)
            {
                ref readonly var b = ref bars[i];
                float d = BodyColliders.SegmentDistance(half, elbow, b.A, b.B, out var p, out var q);
                float depth = b.Radius + limits.UpperArm - d - .04f;
                if (depth <= deepest || d < 1e-5f) continue;
                deepest = depth; push = (p - q) / d * (depth * 1.5f);
            }
            if (push.LengthSquared() > move.LengthSquared()) move = push;
        }
        return move;
    }

    /// <summary>How deep the arms as solved are in the body: each upper arm's far half in the trunk below the shoulders (past where it lies against the ribs), each forearm in anything.</summary>
    float ArmsDepth(Matrix[] bones, ReadOnlySpan<Bar> bars, int trunk)
    {
        float deepest = float.MinValue;
        int below = Math.Min(bars.Length, Math.Max(0, trunk - 2));
        foreach (var arm in Arms)
        {
            Vector3 shoulder = bones[arm.Upper[0]].Translation, elbow = bones[arm.Lower[0]].Translation, wrist = bones[arm.End[0]].Translation;
            if (below > 0) deepest = Math.Max(deepest, Depth(Vector3.Lerp(shoulder, elbow, .55f), elbow, limits.UpperArm, bars[..below]) - .055f);
            deepest = Math.Max(deepest, Depth(Vector3.Lerp(elbow, wrist, .3f), wrist, Math.Max(.01f, limits.Forearm - .012f), bars) - .01f);
        }
        return deepest;
    }

    /// <summary>How deep an arm's upper arm (its far half, toward the elbow) is in the trunk below the shoulders (metres; none: zero or less).</summary>
    float UpperArmDepth(Matrix[] bones, Limb arm, ReadOnlySpan<Bar> trunk)
    {
        Vector3 shoulder = bones[arm.Upper[0]].Translation, elbow = bones[arm.Lower[0]].Translation;
        return Depth(Vector3.Lerp(shoulder, elbow, .55f), elbow, limits.UpperArm, trunk);
    }

    /// <summary>How far an aiming support arm's upper arm may lie in the ribs before the gun is pushed out (metres): an arm rests against them.</summary>
    const float ArmOnRibs = .05f;

    static Vector3 Closest(Vector3 a, Vector3 b, Vector3 p)
    {
        var ab = b - a; float l = ab.LengthSquared();
        return l < 1e-10f ? a : a + ab * Math.Clamp(Vector3.Dot(p - a, ab) / l, 0, 1);
    }

    /// <summary>How deep a ball at <paramref name="p"/> is in the outline (metres; none: zero or less).</summary>
    static float Depth(Vector3 p, float radius, ReadOnlySpan<Bar> bars)
    {
        float deepest = float.MinValue;
        foreach (ref readonly var b in bars) deepest = Math.Max(deepest, b.Radius + radius - Vector3.Distance(p, Closest(b.A, b.B, p)));
        return deepest;
    }

    /// <summary>How deep the stretch from <paramref name="from"/> to <paramref name="to"/> runs into the outline.</summary>
    static float Depth(Vector3 from, Vector3 to, float radius, ReadOnlySpan<Bar> bars)
    {
        float deepest = float.MinValue;
        foreach (ref readonly var b in bars) deepest = Math.Max(deepest, b.Radius + radius - BodyColliders.SegmentDistance(from, to, b.A, b.B, out _, out _));
        return deepest;
    }

    /// <summary>A ball moved out of the outline the short way.</summary>
    static Vector3 PushOut(Vector3 p, float radius, ReadOnlySpan<Bar> bars)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            float deepest = 0; Vector3 away = default;
            foreach (ref readonly var b in bars)
            {
                var q = Closest(b.A, b.B, p);
                float d = Vector3.Distance(p, q), depth = b.Radius + radius - d;
                if (depth <= deepest) continue;
                deepest = depth; away = d > 1e-5f ? (p - q) / d : Vector3.Forward;
            }
            if (deepest <= 0) break;
            p += away * (deepest + .001f);
        }
        return p;
    }

    public sealed class Limb
    {
        public int[] Upper { get; set; }
        public int[] Lower { get; set; }
        public int[] End { get; set; }
        float upperLength, lowerLength;
        public float Reach => upperLength + lowerLength;
        public float UpperLength => upperLength;
        public float LowerLength => lowerLength;
        public float MinimumReach => MathF.Abs(upperLength - lowerLength) + 1e-5f;
        internal float CrouchReachSquared { get; private set; }
        CharacterIkRig rig;
        JointTable Joints => rig?.Joints ?? JointTable.Current;
        bool isArm;
        /// <summary>-1 for the left limb, +1 for the right.</summary>
        public float Side { get; private set; }

        // ---- arms only: the forearm takes most of a hand's twist; the hand's axes and a gripping hand learnt from a hold pose
        float twistShare;
        Matrix handInForearm;
        Vector3 twistProbe, fingersLocal, palmLocal;
        // ---- legs only: the foot's toes and sole in its bone's space, and the ball of the foot it turns on when the heel lifts
        Vector3 toesLocal, soleLocal, ballLocal;
        float restAnkleHeight, restBallHeight;
        // ---- the rest pose's segments: where each starts, the way it points and its joint's hinge (the axis the joint
        // folds about: to the limb's own side for an arm folding forward, across for a knee folding back)
        Vector3 restUpperAt, restLowerAt, restUpperDirection, restLowerDirection, restUpperHinge, restLowerHinge;
        Matrix[] grip;
        public bool HasHand { get; private set; }
        /// <summary>The axis the elbow or knee folds about as posed (the rest pose's hinge carried by the upper segment).</summary>
        public Vector3 HingeNow(Matrix[] bones) => rig == null ? Vector3.UnitX : Vector3.Normalize(Vector3.TransformNormal(restUpperHinge, rig.Frame(bones, Upper[0])));
        /// <summary>The way a leg's toes point (a unit vector) with the foot as <paramref name="foot"/>.</summary>
        public Vector3 ToesOf(in Matrix foot) => Vector3.Normalize(Vector3.TransformNormal(toesLocal, foot));
        /// <summary>A leg's toes' direction as posed.</summary>
        public Vector3 ToesNow(Matrix[] bones) => Vector3.Normalize(Vector3.TransformNormal(toesLocal, bones[End[0]]));

        internal void Bind(CharacterIkRig rig, Matrix[] reference, bool arm, int index)
        {
            this.rig = rig; isArm = arm;
            Side = MathF.Sign(reference[Upper[0]].M41); if (Side == 0) Side = index == 0 ? -1 : 1;
            upperLength = Vector3.Distance(reference[Upper[0]].Translation, reference[Lower[0]].Translation);
            lowerLength = Vector3.Distance(reference[Lower[0]].Translation, reference[End[0]].Translation);
            restUpperAt = reference[Upper[0]].Translation; restLowerAt = reference[Lower[0]].Translation;
            restUpperDirection = Vector3.Normalize(restLowerAt - restUpperAt);
            restLowerDirection = Vector3.Normalize(reference[End[0]].Translation - restLowerAt);
            // An elbow folds the forearm forward, a knee the shin back; a limb at rest already a little folded shows its own hinge.
            var hinge = Vector3.Cross(restUpperDirection, restLowerDirection);
            // (only a limb folded a quarter of a right angle or more: less is the modeller's hand, not the joint's)
            if (hinge.LengthSquared() < .15f || Vector3.Dot(hinge, Vector3.Cross(restUpperDirection, arm ? Vector3.Forward : Vector3.Backward)) < 0)
                hinge = Vector3.Cross(restUpperDirection, arm ? Vector3.Forward : Vector3.Backward);
            if (hinge.LengthSquared() < 1e-6f) hinge = Perpendicular(restUpperDirection);
            restUpperHinge = Vector3.Normalize(hinge - restUpperDirection * Vector3.Dot(hinge, restUpperDirection));
            var lowerHinge = hinge - restLowerDirection * Vector3.Dot(hinge, restLowerDirection);
            restLowerHinge = Vector3.Normalize(lowerHinge.LengthSquared() > 1e-6f ? lowerHinge : Perpendicular(restLowerDirection));
            // Leave room for the calf, boot and thigh volumes at full crouch (125 degrees of knee flexion).
            CrouchReachSquared = upperLength * upperLength + lowerLength * lowerLength +
                2f * upperLength * lowerLength * MathF.Cos(MathHelper.ToRadians(125f));
            if (!arm)
            {
                var inverseFoot = Matrix.Invert(reference[End[0]]);
                toesLocal = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, inverseFoot));
                soleLocal = Vector3.Normalize(Vector3.TransformNormal(Vector3.Up, inverseFoot));
                // The ball: the toe bone where the rig has one ahead of and below the ankle, else where a foot this size has it.
                var ankleAt = reference[End[0]].Translation;
                float size = lowerLength / .42f;
                var ball = ankleAt + new Vector3(0, -.085f * size, -.13f * size);
                hasToe = End.Length > 1 && reference[End[1]].M43 < ankleAt.Z - .05f && reference[End[1]].M42 < ankleAt.Y;
                if (hasToe) ball = reference[End[1]].Translation;
                ballLocal = Vector3.Transform(ball, inverseFoot);
                restAnkleHeight = ankleAt.Y; restBallHeight = ball.Y;
                return;
            }
            twistShare = .65f;
            var hand = reference[End[0]];
            handInForearm = hand * Matrix.Invert(reference[Lower[0]]);
            var restAxis = Vector3.Normalize(hand.Translation - reference[Lower[0]].Translation);
            var inverse = Matrix.Invert(hand);
            twistProbe = Vector3.Normalize(Perpendicular(Vector3.Normalize(Vector3.TransformNormal(restAxis, inverse))));
            // The hand's axes from the rest pose, where the wrists are straight: the fingers point the way the forearm
            // does; the palm faces in toward the thigh on hanging arms, down on arms held out (measured limits give the
            // palm from the hand's skin instead: SetHandAxes).
            HasHand = false;
            if (End.Length < 4) return;
            var fingers = restAxis;
            var palm = MathF.Abs(fingers.Y) > .6f ? new Vector3(-Side, 0, 0) : Vector3.Down;
            palm -= fingers * Vector3.Dot(palm, fingers);
            if (palm.LengthSquared() < 1e-4f) return;
            fingersLocal = Vector3.Normalize(Vector3.TransformNormal(fingers, inverse));
            palmLocal = Vector3.Normalize(Vector3.TransformNormal(Vector3.Normalize(palm), inverse));
            HasHand = true;
        }

        /// <summary>The hand's axes in its bone's space, as measured from its skin (<see cref="BodyLimits"/>).</summary>
        public void SetHandAxes(Vector3 fingers, Vector3 palm)
        {
            if (!isArm || fingers.LengthSquared() < .5f || palm.LengthSquared() < .5f) return;
            fingersLocal = Vector3.Normalize(fingers);
            palm -= fingersLocal * Vector3.Dot(palm, fingersLocal);
            palmLocal = Vector3.Normalize(palm);
            HasHand = true;
        }

        /// <summary>Learns a gripping hand from a pose that holds something (a pistol's hold): the fingers' shape relative to the wrist, which <see cref="Curl"/> closes a hand toward.</summary>
        public void LearnGrip(Matrix[] pose)
        {
            var inverse = Matrix.Invert(pose[End[0]]);
            grip = End.Select(e => pose[e] * inverse).ToArray();
        }

        /// <summary>
        /// A gripping hand made from the rest pose where the skeleton's own joints are known (bodies which
        /// have no hold pose to learn one from): each finger folded toward the palm at its three joints, the thumb laid
        /// across them. As far closed as a hand holds a bar; <see cref="Curl"/> closes it further into a fist.
        /// </summary>
        public void MakeGrip(Matrix[] rest, int[] parents)
        {
            if (!HasHand || End.Length < 4) return;
            int hand = End[0];
            var wrist = rest[hand];
            var fingers = Vector3.Normalize(Vector3.TransformNormal(fingersLocal, wrist));
            var palm = Vector3.Normalize(Vector3.TransformNormal(palmLocal, wrist));
            var thumbWay = Side * Vector3.Cross(fingers, palm);
            var folds = new List<(int[] Chain, Vector3 Axis, float[] Bends)>();
            for (int k = 1; k < End.Length; k++)
            {
                if (End[k] >= parents.Length || parents[End[k]] != hand) continue;
                // The finger: this bone and, each after its parent, the bones down to its tip.
                var chain = new List<int> { k };
                for (; ; )
                {
                    int last = End[chain[^1]], next = -1;
                    for (int j = 1; j < End.Length; j++) if (End[j] < parents.Length && parents[End[j]] == last) { next = j; break; }
                    if (next < 0) break;
                    chain.Add(next);
                }
                if (chain.Count < 2) continue;   // (something hung on the hand, not a finger)
                var along = rest[End[chain[1]]].Translation - rest[End[chain[0]]].Translation;
                if (along.LengthSquared() < 1e-8f) continue;
                along = Vector3.Normalize(along);
                // The thumb leaves the hand toward its own side; it folds across the fingers, they toward the palm.
                bool thumb = Vector3.Dot(along, thumbWay) > .3f && Vector3.Dot(along, fingers) < .85f;
                Vector3 axis; float[] bends;
                if (thumb)
                {
                    var across = Vector3.Normalize(palm * .7f + fingers * .45f - thumbWay * .45f);
                    axis = Vector3.Cross(along, across);
                    bends = [.4f, .3f, .35f];
                }
                else
                {
                    axis = Vector3.Cross(fingers, palm);
                    bends = [.95f, 1.05f, .75f];
                }
                if (axis.LengthSquared() < 1e-8f) continue;
                folds.Add((chain.ToArray(), Vector3.Normalize(axis), bends));
            }
            if (folds.Count == 0) return;
            var inverse = Matrix.Invert(wrist);
            // The hand at each of a few closings (the fingers' bones swing on arcs: between two near ones a straight
            // blend is close enough), from open to a fist shut tight.
            closings = GripSteps.Select(amount =>
            {
                var closed = End.Select(e => rest[e]).ToArray();
                foreach (var (chain, axis, bends) in folds)
                {
                    var folded = Matrix.Identity;
                    for (int j = 0; j < chain.Length; j++)
                    {
                        var pivot = Vector3.Transform(rest[End[chain[j]]].Translation, folded);
                        var turn = Matrix.CreateFromAxisAngle(axis, bends[Math.Min(j, bends.Length - 1)] * amount);
                        turn.Translation = pivot - Vector3.TransformNormal(pivot, turn);
                        folded *= turn;
                        closed[chain[j]] = rest[End[chain[j]]] * folded;
                    }
                }
                return closed.Select(m => m * inverse).ToArray();
            }).ToArray();
            grip = closings[Array.IndexOf(GripSteps, 1f)];
        }

        static readonly float[] GripSteps = [0, .3f, .65f, 1, 1.25f, 1.5f];
        Matrix[][] closings;

        /// <summary>The hand's fingers' direction and palm normal as posed in <paramref name="bones"/>.</summary>
        public (Vector3 Fingers, Vector3 Palm) HandAxes(Matrix[] bones)
        {
            var hand = bones[End[0]];
            return (Vector3.Normalize(Vector3.TransformNormal(fingersLocal, hand)), Vector3.Normalize(Vector3.TransformNormal(palmLocal, hand)));
        }

        /// <summary><paramref name="hand"/> turned about its own origin so its fingers point along <paramref name="fingers"/> and its palm faces <paramref name="palm"/>.</summary>
        public Matrix Oriented(Matrix hand, Vector3 fingers, Vector3 palm)
        {
            if (!HasHand) return hand;
            var f = Vector3.Normalize(Vector3.TransformNormal(fingersLocal, hand));
            var p = Vector3.TransformNormal(palmLocal, hand); p = Vector3.Normalize(p - f * Vector3.Dot(p, f));
            fingers = Vector3.Normalize(fingers);
            palm -= fingers * Vector3.Dot(palm, fingers);
            if (palm.LengthSquared() < 1e-6f) return hand;
            palm = Vector3.Normalize(palm);
            var turn = Matrix.Transpose(Basis(f, p)) * Basis(fingers, palm);
            var at = hand.Translation;
            hand.Translation = Vector3.Zero;
            hand *= turn;
            hand.Translation = at;
            return hand;

            static Matrix Basis(Vector3 x, Vector3 y)
            {
                var z = Vector3.Cross(x, y);
                return new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
            }
        }

        /// <summary>
        /// Turns the solved hand so its fingers lie along the forearm bent by <paramref name="flex"/> toward the palm and
        /// <paramref name="side"/> toward the thumb (radians; zero: a straight wrist), with the thumb toward
        /// <paramref name="thumb"/> as nearly as the forearm's turn allows; by <paramref name="weight"/> of the way there.
        /// </summary>
        public void AlignHand(Matrix[] bones, Vector3 thumb, float flex = 0, float side = 0, float weight = 1)
        {
            if (!HasHand) return;
            var wrist = bones[End[0]].Translation; var elbow = bones[Lower[0]].Translation;
            var forearm = wrist - elbow;
            if (forearm.LengthSquared() < 1e-8f) return;
            forearm = Vector3.Normalize(forearm);
            thumb -= forearm * Vector3.Dot(thumb, forearm);
            if (thumb.LengthSquared() < 1e-6f) thumb = Perpendicular(forearm);
            thumb = Vector3.Normalize(thumb);
            // Right hand: palm = thumb x fingers; left: fingers x thumb.
            var palm = Side * Vector3.Cross(thumb, forearm);
            var fingers = forearm;
            if (flex != 0) fingers = Vector3.Normalize(fingers * MathF.Cos(flex) + palm * MathF.Sin(flex));
            if (side != 0) fingers = Vector3.Normalize(fingers * MathF.Cos(side) + thumb * MathF.Sin(side));
            var from = bones[End[0]]; var to = Oriented(from, fingers, palm);
            from.Translation = Vector3.Zero; to.Translation = Vector3.Zero;
            var change = Matrix.Invert(from) * to;
            if (weight < 1)
            {
                if (weight <= 0) return;
                change = Matrix.CreateFromQuaternion(Quaternion.Slerp(Quaternion.Identity, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(change)), weight));
            }
            Turn(bones, wrist, change);
            Clamp(bones, bones[Upper[0]].Translation, elbow, wrist, false);
            Retwist(bones);
        }

        /// <summary>
        /// The forearm's share of the hand's twist taken again from the hand as it now is (the solve took it from the
        /// hand it was given, before this turn): the forearm set back as the solve placed it, then rolled.
        /// </summary>
        void Retwist(Matrix[] bones)
        {
            if (rig == null || rig.reference.Length > bones.Length || twistShare <= 0) return;
            Vector3 shoulder = bones[Upper[0]].Translation, elbow = bones[Lower[0]].Translation, wrist = bones[End[0]].Translation;
            var line = wrist - elbow;
            var fold = Vector3.Cross(elbow - shoulder, line);
            if (fold.LengthSquared() < 1e-12f || line.LengthSquared() < 1e-10f) return;
            PlaceSegment(bones, rig.reference, Lower, restLowerAt, restLowerDirection, restLowerHinge, elbow, Vector3.Normalize(line), Vector3.Normalize(fold));
            Untwist(bones, elbow, wrist);
        }

        /// <summary>
        /// Turns the solved hand so its fingers lie along the forearm (bent by <paramref name="flex"/> toward the palm and
        /// <paramref name="side"/> toward the thumb, radians) and the forearm is turned <paramref name="pronation"/>
        /// (radians) palm down from thumb-up (negative: palm up), measured against the elbow's hinge: a hand placed
        /// this way cannot be wrung or broken at the wrist whatever the arm does. By <paramref name="weight"/> of the way.
        /// </summary>
        public void TurnHand(Matrix[] bones, float pronation, float flex = 0, float side = 0, float weight = 1)
        {
            if (!HasHand) return;
            Vector3 shoulder = bones[Upper[0]].Translation, elbow = bones[Lower[0]].Translation, wrist = bones[End[0]].Translation;
            var forearm = wrist - elbow; var upper = elbow - shoulder;
            if (forearm.LengthSquared() < 1e-8f || upper.LengthSquared() < 1e-8f) return;
            forearm = Vector3.Normalize(forearm);
            // The hinge's axis points to the arm's own side on a hanging arm folded forward; thumb-up, the palm faces the other way.
            var hinge = Vector3.Cross(Vector3.Normalize(upper), forearm);
            if (hinge.LengthSquared() < 1e-7f) return;
            var palm = -Side * Vector3.Normalize(hinge);
            var (easyLo, easyHi) = Joints.Wrist.TwistAt(0, 0, Joints.Wrist.TwistComfort);
            pronation = Math.Clamp(pronation, MathHelper.ToRadians(easyLo), MathHelper.ToRadians(easyHi));
            palm = Vector3.TransformNormal(palm, Matrix.CreateFromAxisAngle(forearm, -Side * pronation));
            var thumb = Side * Vector3.Cross(forearm, palm);
            AlignHand(bones, thumb, flex, side, weight);
        }

        /// <summary>Turns the hand about the wrist toward the forearm's line by <paramref name="amount"/> (0..1): less bend at the wrist.</summary>
        public void Straighten(Matrix[] bones, float amount)
        {
            if (!HasHand || amount <= 0) return;
            var hand = bones[End[0]];
            var line = hand.Translation - bones[Lower[0]].Translation;
            if (line.LengthSquared() < 1e-8f) return;
            var f = Vector3.Normalize(Vector3.TransformNormal(fingersLocal, hand));
            float c = Math.Clamp(Vector3.Dot(f, Vector3.Normalize(line)), -1, 1);
            if (c > .9999f || c < -.999f) return;
            var turn = Matrix.CreateFromQuaternion(Quaternion.Slerp(Quaternion.Identity, Quaternion.Normalize(new Quaternion(Vector3.Cross(f, Vector3.Normalize(line)), 1 + c)), amount));
            var pivot = hand.Translation;
            turn.Translation = pivot - Vector3.TransformNormal(pivot, turn);
            foreach (int i in End) bones[i] *= turn;
        }

        /// <summary>Closes the fingers by <paramref name="amount"/> (0..1) toward the learnt grip: holding a bar, or a fist.</summary>
        public void Curl(Matrix[] bones, float amount)
        {
            if (grip == null || amount <= 1e-4f) return;
            var wrist = bones[End[0]];
            if (closings != null)
            {
                // A hand made from its own joints: set to that closing outright, between the two nearest that were made.
                amount = Math.Min(amount, GripSteps[^1]);
                int step = 1;
                while (step < GripSteps.Length - 1 && GripSteps[step] < amount) step++;
                float t = (amount - GripSteps[step - 1]) / (GripSteps[step] - GripSteps[step - 1]);
                for (int k = 1; k < End.Length; k++)
                    bones[End[k]] = SkinnedPose.BlendPlace(closings[step - 1][k], closings[step][k], t) * wrist;
                return;
            }
            for (int k = 1; k < End.Length; k++)
            {
                var closed = grip[k] * wrist;
                bones[End[k]] = amount >= 1 ? closed : SkinnedPose.BlendPlace(bones[End[k]], closed, amount);
            }
        }

        /// <summary>Rolls the forearm about its own axis to take <see cref="twistShare"/> of the hand's twist, so the wrist does not wring.</summary>
        void Untwist(Matrix[] bones, Vector3 elbow, Vector3 wrist)
        {
            if (twistShare <= 0) return;
            var axis = wrist - elbow;
            if (axis.LengthSquared() < 1e-8f) return;
            axis = Vector3.Normalize(axis);
            var expected = Vector3.TransformNormal(twistProbe, handInForearm * bones[Lower[0]]);
            var actual = Vector3.TransformNormal(twistProbe, bones[End[0]]);
            expected -= axis * Vector3.Dot(expected, axis); actual -= axis * Vector3.Dot(actual, axis);
            if (expected.LengthSquared() < 1e-8f || actual.LengthSquared() < 1e-8f) return;
            float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(expected, actual), axis), Vector3.Dot(expected, actual));
            var turn = Matrix.CreateFromAxisAngle(axis, angle * twistShare);
            turn.Translation = elbow - Vector3.TransformNormal(elbow, turn);
            foreach (int i in Lower) bones[i] *= turn;
        }

        /// <summary>
        /// A planted foot's goal with its heel raised (the foot turned on its ball, or on its toes' end where the rig
        /// has no toe joint: what stays on the ground stays where it is) as far as brings the ankle within the leg's
        /// reach of <paramref name="hip"/>: the last of a stride, the leg stretched out behind. A real foot comes up on
        /// its toes there; without it the hips would be pulled down after the foot at every step.
        /// </summary>
        public Matrix HeelUp(Vector3 hip, Matrix foot, float most = .9f)
        {
            float reach = Reach * .995f;
            var ankle = foot.Translation;
            if (Vector3.DistanceSquared(hip, ankle) <= reach * reach) return foot;
            var toes = Vector3.Normalize(Vector3.TransformNormal(toesLocal, foot));
            var sole = Vector3.Normalize(Vector3.TransformNormal(soleLocal, foot));
            var across = Vector3.Cross(sole, toes);
            if (across.LengthSquared() < 1e-8f) return foot;
            across = Vector3.Normalize(across);
            var pivot = Vector3.Transform(ballLocal, foot);
            if (!hasToe) pivot += toes * Math.Clamp((rig?.limits ?? BodyLimits.Default).FootAhead - Vector3.Dot(pivot - ankle, toes), .04f, .14f);
            Vector3 At(float angle) => pivot + Vector3.TransformNormal(ankle - pivot, Matrix.CreateFromAxisAngle(across, angle));
            float sign = Vector3.Dot(At(.2f) - ankle, sole) > 0 ? 1 : -1;
            // (only where the raised ankle comes nearer the hip: a foot out ahead is not helped)
            if (Vector3.Distance(hip, At(sign * .2f)) >= Vector3.Distance(hip, ankle) - .002f) return foot;
            // No further than an ankle points its toes (the leg stretched out: the shin lies along the line from the hip).
            for (int i = 0; i < 6; i++)
            {
                var shin = Vector3.Normalize(At(sign * most) - hip);
                var pointed = Vector3.TransformNormal(toes, Matrix.CreateFromAxisAngle(across, sign * most));
                if (MathF.Asin(Math.Clamp(Vector3.Dot(pointed, shin), -1, 1)) <= MathHelper.ToRadians(Joints.PlantarMax - 6)) break;
                most *= .8f;
            }
            float angle = most;
            if (Vector3.Distance(hip, At(sign * most)) <= reach)
            {
                float lo = 0, hi = most;
                for (int i = 0; i < 9; i++)
                {
                    float mid = (lo + hi) * .5f;
                    if (Vector3.Distance(hip, At(sign * mid)) > reach) lo = mid; else hi = mid;
                }
                angle = hi;
            }
            var turn = Matrix.CreateFromAxisAngle(across, sign * angle);
            turn.Translation = pivot - Vector3.TransformNormal(pivot, turn);
            return foot * turn;
        }
        /// <summary>Whether the foot has a joint at its ball (toe bones that stay flat when the heel rises).</summary>
        public bool HasToe => hasToe;
        bool hasToe;

        /// <summary>How far the foot's lowest part (heel, ball or toes) is under where it rests on flat ground (metres; none: zero or less).</summary>
        public float Sunk(Matrix[] bones)
        {
            var foot = bones[End[0]];
            // (the toes bend where they meet the ground: their ends may be a little under where the ball rests; how far
            // the shoe reaches beyond the ball is the body's own: BodyLimits.FootAhead)
            var ball = Vector3.Transform(ballLocal, foot);
            var toes = Vector3.Normalize(Vector3.TransformNormal(toesLocal, foot));
            float beyond = Math.Clamp((rig?.limits ?? BodyLimits.Default).FootAhead - Vector3.Dot(ball - foot.Translation, toes), .04f, .14f);
            var tip = ball + toes * beyond;
            return Math.Max(restAnkleHeight - foot.M42, Math.Max(restBallHeight - ball.Y, restBallHeight - tip.Y - .02f));
        }

        /// <summary>How near this limb's end comes to its root on this body: its joint folded as far as its flesh lets it (<see cref="BodyLimits"/>).</summary>
        public float Nearest => FoldedReach(isArm ? (rig?.limits ?? BodyLimits.Default).ElbowFold : (rig?.limits ?? BodyLimits.Default).KneeFold);

        /// <summary>How near the limb's end comes to its root when the joint is folded as far as it goes.</summary>
        float FoldedReach(float foldDegrees)
        {
            float inside = MathHelper.ToRadians(180 - foldDegrees);
            return MathF.Sqrt(Math.Max(1e-6f, upperLength * upperLength + lowerLength * lowerLength - 2 * upperLength * lowerLength * MathF.Cos(inside)));
        }

        /// <summary>
        /// Puts the limb's end at <paramref name="goal"/> (as near as the limb reaches and folds), the joint toward
        /// <paramref name="pole"/> as far as the body allows, and carries the hand or foot there turned as the goal is,
        /// within the wrist's or the ankle's range.
        /// </summary>
        public void Solve(Matrix[] bones, Matrix goal, Vector3 pole, LimbUse use = LimbUse.Natural)
        {
            Vector3 shoulder = bones[Upper[0]].Translation;
            Vector3 elbow = bones[Lower[0]].Translation;
            Matrix wristPose = bones[End[0]];
            Vector3 wrist = wristPose.Translation;
            Vector3 origin = shoulder;
            bool restrain = rig != null && (use & LimbUse.Unrestrained) == 0;
            bool gripping = (use & LimbUse.Grip) != 0, loose = (use & LimbUse.Loose) != 0;
            var limits = rig?.limits ?? BodyLimits.Default;
            Span<Bar> bars = stackalloc Bar[16];
            int count = 0, trunk = 0;
            Vector3 target = goal.Translation;
            // (the outline: six bars of trunk and head, two to a thigh, one to a shin)
            if (restrain && isArm)
            {
                count = rig.PoseOutline(bones, bars, out trunk, loose);
                if (count > 0 && (use & (LimbUse.Touch | LimbUse.Grip)) == 0) target = PushOut(target, limits.Hand + (loose ? 0 : .012f), bars[..count]);
            }
            // (never quite straight when restrained: an elbow keeps the way it bends, which the hand's turn is measured against)
            float reach = restrain ? Reach * .9992f : Reach;
            float nearest = MinimumReach;
            if (restrain) nearest = Math.Max(nearest, FoldedReach(isArm ? (gripping ? Math.Max(limits.ElbowFold, Joints.Elbow.Max) : limits.ElbowFold) : limits.KneeFold));
            Vector3 axis, side, end, joint;
            float distance, along, bend;
            bool free = count > 0 && (use & (LimbUse.Touch | LimbUse.Grip)) == 0;
            for (int pass = 0; ; pass++)
            {
                Vector3 toward = target - origin;
                float requested = toward.Length();
                axis = requested > 1e-6f ? toward / requested : Vector3.Down;
                distance = Math.Clamp(requested, Math.Min(nearest, reach), reach);
                // A foot off the ground drawn up in front: the knee comes no higher than a hip flexes (the thigh into the
                // belly). The leg unfolds along its line until the thigh is within that.
                if (restrain && !isArm && (use & LimbUse.Planted) == 0)
                    distance = Math.Min(reach, Math.Max(distance, rig.UnfoldedFor(bones, axis, upperLength, lowerLength)));
                TwoBoneIk.Bend(upperLength, lowerLength, distance, out along, out bend);
                side = pole - axis * Vector3.Dot(pole, axis);
                if (side.LengthSquared() < 1e-10f) side = Perpendicular(axis);
                side = Vector3.Normalize(side);
                end = origin + distance * axis;
                if (restrain && bend > .015f)
                    side = isArm ? rig.RestrainElbow(bones, this, origin, axis, along, bend, side, end, bars[..count], trunk, gripping, loose)
                        : rig.RestrainKnee(bones, this, origin, axis, along, bend, side, end);
                joint = origin + along * axis + bend * side;
                if (!free || pass >= 3) break;
                // The hand's middle, the forearm and the elbow are kept out of the body too: the hand moves until they are.
                var clear = rig.ClearArm(origin, joint, end, bars[..count], trunk, loose);
                if (clear.LengthSquared() < .004f * .004f) break;
                target = end + clear;
            }
            goal.Translation = end;
            if (rig != null && rig.reference.Length == bones.Length || rig != null && rig.reference.Length <= bones.Length)
            {
                // Each segment from the rest pose, pointed along its new line with its joint's hinge square to the limb's
                // plane: the upper arm (thigh) turns about its length exactly as far as the elbow (knee) has swung round,
                // whatever pose came before.
                var fold = Vector3.Cross(joint - origin, end - joint);
                if (fold.LengthSquared() < 1e-10f) fold = -Vector3.Cross(axis, side);
                fold = Vector3.Normalize(fold);
                PlaceSegment(bones, rig.reference, Upper, restUpperAt, restUpperDirection, restUpperHinge, origin, Vector3.Normalize(joint - origin), fold);
                PlaceSegment(bones, rig.reference, Lower, restLowerAt, restLowerDirection, restLowerHinge, joint, Vector3.Normalize(end - joint), fold);
            }
            else
            {
                MoveSegment(bones, Upper, shoulder, elbow, origin, joint);
                MoveSegment(bones, Lower, elbow, wrist, joint, goal.Translation);
            }
            // Carry the complete authored wrist and finger pose rigidly to the solved endpoint.
            Matrix correction = Matrix.Invert(wristPose) * goal;
            foreach (int i in End) bones[i] *= correction;
            if (isArm)
            {
                if (restrain) Clamp(bones, origin, joint, end, gripping);
                Untwist(bones, joint, end);
            }
            else if (restrain && (use & LimbUse.Planted) == 0) rig.RestrainAnkle(bones, this, origin, joint, end);
            else if (restrain && (use & LimbUse.Unrestrained) == 0 && !lifting)
            {
                // Flat on the ground under a shin that leans further over it than an ankle bends (a deep crouch, a long
                // stride's back foot): the heel comes up, the foot turning on its ball, and the leg is put to it again.
                var shin = end - joint;
                if (shin.LengthSquared() < 1e-8f) return;
                shin = Vector3.Normalize(shin);
                var foot = bones[End[0]];
                var toes = Vector3.Normalize(Vector3.TransformNormal(toesLocal, foot));
                float dorsi = MathF.Acos(Math.Clamp(Vector3.Dot(shin, toes), -1, 1)) - MathHelper.PiOver2;
                float over = dorsi - MathHelper.ToRadians(Joints.DorsiMax - 5);
                if (over <= .01f) return;
                var across = Vector3.Cross(shin, toes);
                if (across.LengthSquared() < 1e-8f) return;
                var ball = Vector3.Transform(ballLocal, foot);
                var turn = Matrix.CreateFromAxisAngle(Vector3.Normalize(across), -Math.Min(over, .9f));
                turn.Translation = ball - Vector3.TransformNormal(ball, turn);
                lifting = true;
                try { Solve(bones, foot * turn, pole, use); } finally { lifting = false; }
            }
        }
        bool lifting;

        void Turn(Matrix[] bones, Vector3 pivot, Matrix rotation)
        {
            rotation.Translation = pivot - Vector3.TransformNormal(pivot, rotation);
            foreach (int i in End) bones[i] *= rotation;
        }

        /// <summary>
        /// Brings the wrist back within its range: bent toward the palm or the back of the hand, to the thumb or the
        /// little finger, and the forearm's turn palm down or up (against the elbow's hinge, when it is bent).
        /// </summary>
        public void Clamp(Matrix[] bones, Vector3 shoulder, Vector3 elbow, Vector3 wrist, bool gripping)
        {
            if (!HasHand) return;
            var forearm = wrist - elbow;
            if (forearm.LengthSquared() < 1e-8f) return;
            forearm = Vector3.Normalize(forearm);
            // A free hand keeps to the wrist's plume shrunk by its comfort; a gripping one to all of it and a little past (Forced).
            var w = Joints.Wrist;
            float scale = gripping ? 1 : w.Comfort, extra = gripping ? w.Forced : 0;
            var (fingers, palm) = HandAxes(bones);
            palm = Vector3.Normalize(palm - fingers * Vector3.Dot(palm, fingers));
            var thumb = Side * Vector3.Cross(fingers, palm);
            float af = Vector3.Dot(forearm, fingers), an = Vector3.Dot(forearm, palm), at = Vector3.Dot(forearm, thumb);
            float deviation = MathF.Asin(Math.Clamp(-at, -1, 1)), flex = MathF.Atan2(-an, af);
            float flexTo = flex, deviationTo = deviation;
            var (az, polar) = w.Locate(MathHelper.ToDegrees(flex), MathHelper.ToDegrees(deviation));
            if (w.Excess(az, polar, scale, extra) > 0)
            {
                (az, polar) = w.Project(az, polar, scale, extra);
                var (fa, fb) = w.Point(az, polar);
                flexTo = MathHelper.ToRadians(fa); deviationTo = MathHelper.ToRadians(fb);
            }
            if (flexTo != flex || deviationTo != deviation)
            {
                // Where the forearm should lie in the hand's frame, turned to where the forearm is.
                var wanted = fingers * (MathF.Cos(deviationTo) * MathF.Cos(flexTo)) - palm * (MathF.Cos(deviationTo) * MathF.Sin(flexTo)) - thumb * MathF.Sin(deviationTo);
                Turn(bones, wrist, FromTo(Vector3.Normalize(wanted), forearm));
            }
            var upper = elbow - shoulder;
            if (upper.LengthSquared() < 1e-8f) return;
            upper = Vector3.Normalize(upper);
            if (Vector3.Dot(upper, forearm) > MathF.Cos(MathHelper.ToRadians(18))) return;   // a straight elbow has no hinge to turn against
            var hinge = Vector3.Normalize(Vector3.Cross(upper, forearm));
            (_, palm) = HandAxes(bones);
            float twist = Anatomy.About(forearm, -Side * hinge, palm);
            if (float.IsNaN(twist)) return;
            float pronation = -Side * twist;
            var (lo, hi) = w.TwistAt(az, polar, gripping ? 1 : w.TwistComfort);
            float to = Math.Clamp(pronation, lo, hi);
            if (to != pronation) Turn(bones, wrist, Matrix.CreateFromAxisAngle(forearm, MathHelper.ToRadians(-Side * (to - pronation))));
        }

        /// <summary>Brings a foot off the ground back within the ankle's range: toes down or up, turned out or in under the knee, rolled on its edge.</summary>
        public void ClampFoot(Matrix[] bones, Vector3 hip, Vector3 knee, Vector3 ankle, Vector3 shinFront)
        {
            var shin = ankle - knee;
            if (shin.LengthSquared() < 1e-8f) return;
            shin = Vector3.Normalize(shin);
            var front = shinFront - shin * Vector3.Dot(shinFront, shin);
            if (front.LengthSquared() < 1e-8f) return;
            front = Vector3.Normalize(front);
            var side = Vector3.Cross(shin, front);
            var foot = bones[End[0]];
            var toes = Vector3.Normalize(Vector3.TransformNormal(toesLocal, foot));
            var sole = Vector3.TransformNormal(soleLocal, foot);
            sole -= toes * Vector3.Dot(sole, toes);
            if (sole.LengthSquared() < 1e-8f) return;
            sole = Vector3.Normalize(sole);
            // The foot's three turns on its shin, each read over its whole circle (a foot that comes from two poses blended
            // can arrive upside down): the toes down along the shin, turned out from the shin's front, and the sole rolled
            // about the toes' line.
            float plantar = MathF.Asin(Math.Clamp(Vector3.Dot(toes, shin), -1, 1));
            var flat = toes - shin * Vector3.Dot(toes, shin);
            float outward = flat.LengthSquared() < 1e-6f ? 0 : Side * MathF.Atan2(Vector3.Dot(flat, side), Vector3.Dot(flat, front));
            var level = front * MathF.Cos(Side * outward) + side * MathF.Sin(Side * outward);
            var up = -shin * MathF.Cos(plantar) + level * MathF.Sin(plantar);
            float roll = MathF.Atan2(Vector3.Dot(sole, Vector3.Cross(shin, level)), Vector3.Dot(sole, up));
            // within the ankle's plume shrunk by its comfort, and its roll within the comfortable twist there
            var range = Joints.Ankle;
            float plantarTo = plantar, outwardTo = outward;
            var (az, polar) = range.Locate(MathHelper.ToDegrees(plantar), MathHelper.ToDegrees(outward));
            if (range.Excess(az, polar, range.Comfort) > 0)
            {
                (az, polar) = range.Project(az, polar, range.Comfort);
                var (pa, pb) = range.Point(az, polar);
                plantarTo = MathHelper.ToRadians(pa); outwardTo = MathHelper.ToRadians(pb);
            }
            var (rollLo, rollHi) = range.TwistAt(az, polar, range.TwistComfort);
            float rollTo = Math.Clamp(roll, MathHelper.ToRadians(rollLo), MathHelper.ToRadians(rollHi));
            if (plantarTo == plantar && outwardTo == outward && rollTo == roll) return;
            // The foot set afresh from the three turns as they may be.
            level = front * MathF.Cos(Side * outwardTo) + side * MathF.Sin(Side * outwardTo);
            var toesTo = level * MathF.Cos(plantarTo) + shin * MathF.Sin(plantarTo);
            var soleTo = (-shin * MathF.Cos(plantarTo) + level * MathF.Sin(plantarTo)) * MathF.Cos(rollTo) + Vector3.Cross(shin, level) * MathF.Sin(rollTo);
            Turn(bones, ankle, Matrix.Transpose(Basis(toes, sole)) * Basis(toesTo, soleTo));

            static Matrix Basis(Vector3 x, Vector3 y)
            {
                var z = Vector3.Cross(x, y);
                return new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
            }
        }

        static Matrix FromTo(Vector3 a, Vector3 b)
        {
            float c = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
            if (c > .999999f) return Matrix.Identity;
            if (c < -.9999f) return Matrix.CreateFromAxisAngle(Vector3.Normalize(Perpendicular(a)), MathHelper.Pi);
            return Matrix.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(Vector3.Cross(a, b), 1f + c)));
        }

        /// <summary>
        /// A segment's bones taken from the rest pose and set along <paramref name="direction"/> from <paramref name="at"/>,
        /// turned about that line so the joint's hinge lies along <paramref name="hinge"/>.
        /// </summary>
        static void PlaceSegment(Matrix[] bones, Matrix[] rest, int[] group, Vector3 restAt, Vector3 restDirection, Vector3 restHinge, Vector3 at, Vector3 direction, Vector3 hinge)
        {
            hinge -= direction * Vector3.Dot(hinge, direction);
            hinge = hinge.LengthSquared() > 1e-10f ? Vector3.Normalize(hinge) : Vector3.Normalize(Perpendicular(direction));
            static Matrix Basis(Vector3 x, Vector3 y)
            {
                var z = Vector3.Cross(x, y);
                return new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
            }
            var turn = Matrix.Transpose(Basis(restDirection, restHinge)) * Basis(direction, hinge);
            turn.Translation = at - Vector3.TransformNormal(restAt, turn);
            foreach (int i in group) bones[i] = rest[i] * turn;
        }

        static void MoveSegment(Matrix[] bones, int[] group, Vector3 from, Vector3 oldTip, Vector3 to, Vector3 newTip)
        {
            var oldDirection = Vector3.Normalize(oldTip - from);
            var newDirection = Vector3.Normalize(newTip - to);
            float cosine = Math.Clamp(Vector3.Dot(oldDirection, newDirection), -1f, 1f);
            var turn = cosine < -.999999f
                ? Quaternion.CreateFromAxisAngle(Vector3.Normalize(Perpendicular(oldDirection)), MathHelper.Pi)
                : Quaternion.Normalize(new Quaternion(Vector3.Cross(oldDirection, newDirection), 1f + cosine));
            var transform = Matrix.CreateFromQuaternion(turn);
            transform.Translation = to - Vector3.TransformNormal(from, transform);
            foreach (int i in group) bones[i] *= transform;
        }

        public static Vector3 Perpendicular(Vector3 v) => Vector3.Cross(v, MathF.Abs(v.Y) < .9f ? Vector3.Up : Vector3.Right);
    }

    // ---------------------------------------------------------------- where an elbow and a knee may point

    /// <summary>
    /// The way the elbow points round the line from shoulder to wrist: the asked way if the shoulder can turn the arm so
    /// and the elbow and forearm clear the trunk, the head and the thighs; else the nearest way that is.
    /// </summary>
    Vector3 RestrainElbow(Matrix[] bones, Limb arm, Vector3 shoulder, Vector3 axis, float along, float bend, Vector3 side, Vector3 wrist,
        ReadOnlySpan<Bar> bars, int trunk, bool gripping, bool loose = false)
    {
        var chest = ChestFrame(bones);
        var frame = new ChestAxes
        {
            X = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, chest)), Y = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, chest)),
            Z = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, chest)), Gripping = gripping, Loose = loose, Trunk = Math.Min(trunk, bars.Length),
        };
        var across = Vector3.Cross(axis, side);
        // Out from the body is tried before in toward it.
        if (Vector3.Dot(across, arm.Side * frame.X) < 0) across = -across;
        Vector3 Way(float angle) => side * MathF.Cos(angle) + across * MathF.Sin(angle);
        float asked = ElbowCost(arm, shoulder, shoulder + along * axis + bend * side, wrist, frame, bars);
        if (asked <= Clear) return side;
        // (as Least below, written out: the outline's span cannot go into a delegate)
        float step = MathHelper.ToRadians(10), bestAngle = 0, best = asked;
        for (int k = 1; k <= 36; k++)
        {
            float angle = (k + 1) / 2 * step * ((k & 1) == 1 ? 1 : -1);
            if (MathHelper.ToDegrees(MathF.Abs(angle)) * Turned >= best) break;
            float cost = ElbowCost(arm, shoulder, shoulder + along * axis + bend * Way(angle), wrist, frame, bars) + MathHelper.ToDegrees(MathF.Abs(angle)) * Turned;
            if (cost < best) { best = cost; bestAngle = angle; }
        }
        for (float reach = step * .5f; reach > MathHelper.ToRadians(.6f); reach *= .5f)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                float angle = bestAngle + sign * reach;
                float cost = ElbowCost(arm, shoulder, shoulder + along * axis + bend * Way(angle), wrist, frame, bars) + MathHelper.ToDegrees(MathF.Abs(angle)) * Turned;
                if (cost < best) { best = cost; bestAngle = angle; }
            }
        return Way(bestAngle);
    }

    /// <summary>What a degree of turning a joint away from the asked way costs, in degrees of fault.</summary>
    const float Turned = .25f;

    /// <summary>A joint's fault (degrees) turned <c>angle</c> radians round from the asked way. A struct the search is
    /// generic over, so a solve makes no closure or delegate (it ran every frame for each leg).</summary>
    interface IFaultAt { float At(float angle); }

    /// <summary>
    /// How far round from the asked way (radians) a joint is best turned: where its fault plus a quarter of a degree for
    /// every degree turned is least. A small fault is so borne where it is (the joint does not leap a long way to be rid
    /// of a little), a large one is turned away from, and the answer moves smoothly as the fault grows.
    /// </summary>
    static float Least<T>(float asked, in T fault) where T : struct, IFaultAt
    {
        float step = MathHelper.ToRadians(10), bestAngle = 0, best = asked;
        for (int k = 1; k <= 36; k++)
        {
            float angle = (k + 1) / 2 * step * ((k & 1) == 1 ? 1 : -1);
            // Nothing further round can be better than what is in hand.
            if (MathHelper.ToDegrees(MathF.Abs(angle)) * Turned >= best) break;
            float cost = fault.At(angle) + MathHelper.ToDegrees(MathF.Abs(angle)) * Turned;
            if (cost < best) { best = cost; bestAngle = angle; }
        }
        // Between the steps: the least nearby.
        for (float reach = step * .5f; reach > MathHelper.ToRadians(.6f); reach *= .5f)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                float angle = bestAngle + sign * reach;
                float cost = fault.At(angle) + MathHelper.ToDegrees(MathF.Abs(angle)) * Turned;
                if (cost < best) { best = cost; bestAngle = angle; }
            }
        return bestAngle;
    }

    /// <summary>A fault this small (degrees) is none.</summary>
    const float Clear = .01f;

    struct ChestAxes { public Vector3 X, Y, Z; public bool Gripping, Loose; public int Trunk; }

    /// <summary>
    /// What is wrong with an elbow at <paramref name="joint"/>, in degrees past the shoulder's ranges plus three for
    /// every centimetre the upper arm's far half is in the trunk or the head, or the forearm in anything.
    /// </summary>
    float ElbowCost(Limb arm, Vector3 shoulder, Vector3 joint, Vector3 wrist, in ChestAxes chest, ReadOnlySpan<Bar> bars)
    {
        bool g = chest.Gripping;
        var d = Vector3.Normalize(joint - shoulder); var a = Vector3.Normalize(wrist - joint);
        float o = arm.Side * Vector3.Dot(d, chest.X), up = Vector3.Dot(d, chest.Y), forward = -Vector3.Dot(d, chest.Z);
        // the upper arm within the shoulder's plume (shrunk by its comfort for a free arm), turned within its twist there
        var range = Joints.Shoulder;
        var (az, polar) = range.LocateDir(Vector3.Normalize(new Vector3(o, forward, up)).ToNumerics());
        float cost = range.Excess(az, polar, g ? 1 : range.Comfort);
        if (Vector3.Dot(d, a) < .951f)
        {
            float twist = -arm.Side * Anatomy.About(d, Anatomy.Swing(-chest.Y, d, -chest.Z), a);
            cost += range.TwistExcess(az, polar, twist, g ? 1 : range.TwistComfort);
        }
        if (bars.Length == 0) return cost;
        float upperRadius = Math.Max(.01f, limits.UpperArm - .03f), foreRadius = Math.Max(.01f, limits.Forearm - (chest.Loose ? .03f : .012f)), elbowRadius = Math.Min(upperRadius, .035f);
        // (the upper arm lies against the ribs: the trunk below the chest and the head are what an elbow can be in)
        // An elbow rests against the ribs: it is in the trunk only when it is two centimetres into it.
        if (chest.Trunk > 0)
        {
            int below = Math.Max(0, chest.Trunk - 3);
            if (below > 0) cost += 300 * Math.Max(0, Depth(Vector3.Lerp(shoulder, joint, .75f), joint, elbowRadius, bars[..below]) - .02f);
            cost += 300 * Math.Max(0, Depth(joint, upperRadius, bars[(chest.Trunk - 1)..chest.Trunk]));
        }
        cost += 300 * Math.Max(0, Depth(Vector3.Lerp(joint, wrist, .25f), Vector3.Lerp(joint, wrist, .9f), foreRadius, bars));
        return cost;
    }

    /// <summary>The way the knee points: the asked way if the hip can turn the thigh so, else the nearest way it can.</summary>
    Vector3 RestrainKnee(Matrix[] bones, Limb leg, Vector3 hip, Vector3 axis, float along, float bend, Vector3 side, Vector3 ankle)
    {
        var pelvis = PelvisFrame(bones);
        var knee = new KneeFault
        {
            Py = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, pelvis)), Pz = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, pelvis)),
            Px = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, pelvis)),
            Hip = hip, Axis = axis, Side = side, Across = Vector3.Cross(axis, side), Ankle = ankle, Along = along, Bend = bend, LegSide = leg.Side, Range = Joints.Hip,
        };
        float asked = knee.Cost(side);
        if (asked <= Clear) return side;
        return knee.Way(Least(asked, in knee));
    }

    /// <summary><see cref="RestrainKnee"/>'s fault: the knee's twist against the hip, and the thigh no further out to the
    /// side, across the other leg or behind than a hip takes it.</summary>
    struct KneeFault : IFaultAt
    {
        public Vector3 Px, Py, Pz, Hip, Axis, Side, Across, Ankle;
        public float Along, Bend, LegSide;
        public JointRange Range;

        public readonly Vector3 Way(float angle) => Side * MathF.Cos(angle) + Across * MathF.Sin(angle);

        public readonly float At(float angle) => Cost(Way(angle));

        public readonly float Cost(Vector3 s)
        {
            var joint = Hip + Along * Axis + Bend * s;
            var d = Vector3.Normalize(joint - Hip); var shin = Vector3.Normalize(Ankle - joint);
            if (Vector3.Dot(d, shin) > .966f) return 0;
            var kneecap = -(shin - d * Vector3.Dot(shin, d));
            float twist = LegSide * Anatomy.About(d, Anatomy.Swing(-Py, d, -Pz), kneecap);
            // ... and the thigh itself no further out to the side, across the other leg or behind than a hip takes it.
            float o = LegSide * Vector3.Dot(d, Px), up = Vector3.Dot(d, Py), forward = -Vector3.Dot(d, Pz);
            var (az, polar) = Range.LocateDir(Vector3.Normalize(new Vector3(-up, forward, o)).ToNumerics());
            return Range.Excess(az, polar, Range.Comfort) + Range.TwistExcess(az, polar, twist, Range.TwistComfort);
        }
    }

    /// <summary>
    /// How far (radians, about the upright, signed as a turn about Y) a planted foot is turned on its shin past
    /// <paramref name="most"/>: 0 within it. A thigh turns out only so far, and an ankle hardly turns a foot at all, so a
    /// foot that pivots further than both has to turn back by this. The shin's front goes over smoothly from the bent
    /// knee's to the hip's as the leg straightens.
    /// </summary>
    public float FootOver(Matrix[] bones, Limb leg, float most)
    {
        Vector3 hip = bones[leg.Upper[0]].Translation, knee = bones[leg.Lower[0]].Translation, ankle = bones[leg.End[0]].Translation;
        var d = knee - hip; var shin = ankle - knee;
        if (d.LengthSquared() < 1e-8f || shin.LengthSquared() < 1e-8f) return 0;
        d = Vector3.Normalize(d); shin = Vector3.Normalize(shin);
        var pelvis = PelvisFrame(bones);
        var front = -Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, pelvis));
        front.Y = 0;
        var bent = d - shin * Vector3.Dot(d, shin); bent.Y = 0;
        // (a knee under 15 degrees shows no way of its own, one over 35 all of it)
        float fold = MathHelper.ToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(d, shin), -1, 1)));
        float share = Math.Clamp((fold - 15) / 20, 0, 1);
        if (front.LengthSquared() < 1e-6f || bent.LengthSquared() < 1e-6f) return 0;
        front = Vector3.Lerp(Vector3.Normalize(front), Vector3.Normalize(bent), share);
        var toes = leg.ToesNow(bones);
        float turned = MathF.Atan2(front.Z * toes.X - front.X * toes.Z, front.X * toes.X + front.Z * toes.Z);
        return turned - Math.Clamp(turned, -most, most);
    }

    void RestrainAnkle(Matrix[] bones, Limb leg, Vector3 hip, Vector3 knee, Vector3 ankle)
    {
        var d = knee - hip; var shin = ankle - knee;
        if (d.LengthSquared() < 1e-8f || shin.LengthSquared() < 1e-8f) return;
        d = Vector3.Normalize(d); shin = Vector3.Normalize(shin);
        // The shin's front: bent, away from where the thigh folds onto the calf; straight, the way the hip turns the leg.
        Vector3 front;
        if (Vector3.Dot(d, shin) < .966f) front = d - shin * Vector3.Dot(d, shin);
        else
        {
            var pelvis = PelvisFrame(bones);
            front = Anatomy.Swing(-Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, pelvis)), d, -Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, pelvis)));
        }
        leg.ClampFoot(bones, hip, knee, ankle, front);
    }

    public void Crouch(Matrix[] gait, int count, bool[] upperBody, float weight)
    {
        var leftFoot = gait[Legs[0].End[0]];
        var rightFoot = gait[Legs[1].End[0]];
        var shift = crouchShift * weight;
        // Keep the feet where the gait placed them. Sit back to make room for the thighs and calves, then incline the
        // torso over the support feet.
        shift += SharedReachOffset(
            leftFoot.Translation - (gait[Legs[0].Upper[0]].Translation + shift), Legs[0].Reach,
            rightFoot.Translation - (gait[Legs[1].Upper[0]].Translation + shift), Legs[1].Reach);
        float torsoHeight = gait[Pitch[2][0]].Translation.Y - gait[Pitch[0][0]].Translation.Y;
        for (int i = 0; i < count; i++) gait[i].Translation += shift;
        float balance = MathF.Atan2(shift.Z - .12f * weight, torsoHeight);
        Matrix lean = AroundX(gait[Pitch[0][0]].Translation, MathHelper.ToRadians(-18) * weight - balance);
        for (int i = 0; i < count; i++) if (upperBody[i]) gait[i] *= lean;
        Legs[0].Solve(gait, leftFoot, Vector3.Forward, LimbUse.Planted);
        Legs[1].Solve(gait, rightFoot, Vector3.Forward, LimbUse.Planted);
    }

    /// <summary>
    /// Points the weapon along the view pitch (degrees, positive down) with the arms alone and returns the weapon's extra
    /// transform: the trunk keeps its pose, the gun is pitched about the firing shoulder and the hands follow it by IK;
    /// the head looks along it.
    /// </summary>
    /// <param name="turn">A turn of the weapon about the upright axis through <paramref name="turnAbout"/> (the firing
    /// shoulder when not given; radians, counter-clockwise from above): the gun pointed at a target off the body's facing.</param>
    /// <param name="muzzle">Where the gun's muzzle is in the hold (in the bones' space, before this pitch), when known: it is kept out of the body with the hands.</param>
    public Matrix Aim(Matrix[] bones, float pitch, float aim, float kick, float support = 0, float turn = 0, Vector3? muzzle = null, Vector3? turnAbout = null)
    {
        var left = bones[Arms[0].End[0]];
        var right = bones[Arms[1].End[0]];
        var shoulder = bones[Arms[1].Upper[0]].Translation;
        var pivot = turnAbout ?? shoulder;
        float angle = -MathHelper.ToRadians(pitch);
        Bend(Pitch[2], Math.Clamp(angle * .8f, -MathHelper.ToRadians(45), MathHelper.ToRadians(45)));
        // The weapon rotates about the firing shoulder. Kick travels back along the pitched barrel.
        Matrix Pitched(float by)
        {
            var g = AroundX(shoulder, by + MathHelper.ToRadians(5f) * kick);
            if (turn != 0) { var yaw = Matrix.CreateRotationY(turn); yaw.Translation = pivot - Vector3.TransformNormal(pivot, yaw); g *= yaw; }
            g.Translation += Vector3.TransformNormal(Vector3.Backward * (.045f * kick), g);
            g.Translation += SharedReachOffset(
                bones[Arms[0].Upper[0]].Translation - Vector3.Transform(left.Translation, g), Arms[0].Reach,
                bones[Arms[1].Upper[0]].Translation - Vector3.Transform(right.Translation, g), Arms[1].Reach);
            return g;
        }
        var gun = Pitched(angle);
        Span<Bar> bars = stackalloc Bar[16];
        int count = PoseOutline(bones, bars, out int trunk);
        float taken = 1;
        // Pointed down, the gun goes no further than where the hands on it or its barrel would meet the body: squatting,
        // the knees are before the chest and nobody aims through them; a thing held close is not swung down into the belly.
        // (the head still looks where the view looks)
        if (count > 0 && angle < 0 && GunDepth(gun, left.Translation, right.Translation, muzzle, limits.Hand, bars[..count]) > 0)
        {
            float clear = 0, into = 1;
            for (int i = 0; i < 6; i++)
            {
                float share = (clear + into) * .5f;
                if (GunDepth(Pitched(angle * share), left.Translation, right.Translation, muzzle, limits.Hand, bars[..count]) > 0) into = share; else clear = share;
            }
            taken = clear;
            gun = Pitched(angle * taken);
        }
        // The elbows as the hold has them: the way each arm is asked to bend.
        var leftPole = bones[Arms[0].Lower[0]].Translation - bones[Arms[0].Upper[0]].Translation;
        var rightPole = bones[Arms[1].Lower[0]].Translation - bones[Arms[1].Upper[0]].Translation;
        // (a long gun's support arm: the elbow down under the handguard and the wrist nearer straight)
        if (support > 0) leftPole = Vector3.Lerp(Vector3.Normalize(leftPole), Vector3.Normalize(new Vector3(-.35f, -1, .1f)), support);
        for (int attempt = 0; ; attempt++)
        {
            // Drawn in close, the hands on the gun stay out of the trunk and the thighs: moved clear together, the short way.
            for (int pass = 0; pass < 2 && count > 0; pass++)
            {
                var shift = Vector3.Zero;
                foreach (var hand in stackalloc[] { left.Translation, right.Translation })
                {
                    var at = Vector3.Transform(hand, gun);
                    var clear = PushOut(at, limits.Hand + .03f, bars[..count]) - at;
                    if (clear.LengthSquared() > shift.LengthSquared()) shift = clear;
                }
                if (shift.LengthSquared() < 1e-6f) break;
                gun.Translation += shift;
            }
            Arms[0].Solve(bones, left * gun, leftPole, LimbUse.Grip);
            if (support > 0) Arms[0].Straighten(bones, .45f * support);
            Arms[1].Solve(bones, right * gun, rightPole, LimbUse.Grip);
            // The other arm's upper arm well into the ribs (a wide launcher held across the chest, a target off to the gun
            // hand's side): the gun goes out before the chest, the hands with it, until that arm lies against them. (Winging
            // the elbow out does not do it: the support arm is near straight, so its elbow is where the hand puts it.)
            for (int out_ = 0; out_ < 3 && trunk > 2; out_++)
            {
                float into = UpperArmDepth(bones, Arms[0], bars[..(trunk - 2)]) - ArmOnRibs;
                if (into <= 0) break;
                gun.Translation += Vector3.Forward * Math.Min(into + .01f, .08f);
                Arms[0].Solve(bones, left * gun, leftPole, LimbUse.Grip);
                if (support > 0) Arms[0].Straighten(bones, .45f * support);
                Arms[1].Solve(bones, right * gun, rightPole, LimbUse.Grip);
            }
            // Pointed down so far that an elbow or a forearm is driven into the belly: less far.
            if (attempt >= 3 || angle >= 0 || count == 0 || taken <= .02f || ArmsDepth(bones, bars[..count], trunk) <= 0) break;
            taken *= .72f;
            gun = Pitched(angle * taken);
        }
        return gun;

        void Bend(int[] group, float radians)
        {
            var turn = AroundX(bones[group[0]].Translation, radians);
            foreach (int i in group) bones[i] *= turn;
        }
    }

    /// <summary>How deep the hands on a gun, its muzzle or the middle of its barrel are in the body's outline with the gun moved by <paramref name="gun"/> (metres; clear: zero or less).</summary>
    static float GunDepth(in Matrix gun, Vector3 left, Vector3 right, Vector3? muzzle, float hand, ReadOnlySpan<Bar> bars)
    {
        var l = Vector3.Transform(left, gun); var r = Vector3.Transform(right, gun);
        float deepest = Math.Max(Depth(l, hand + .02f, bars), Depth(r, hand + .02f, bars));
        if (muzzle is { } m)
        {
            var end = Vector3.Transform(m, gun);
            // (the barrel from the hand furthest along it to its end)
            var grip = Vector3.DistanceSquared(l, end) < Vector3.DistanceSquared(r, end) ? l : r;
            deepest = Math.Max(deepest, Depth(Vector3.Lerp(grip, end, .35f), end, .03f, bars));
        }
        return deepest;
    }

    /// <summary>Bends the chest and head only (unarmed): looking up and down without a weapon to carry.</summary>
    public void Look(Matrix[] bones, float pitch)
    {
        float angle = Math.Clamp(-MathHelper.ToRadians(pitch) * .6f, -MathHelper.ToRadians(40), MathHelper.ToRadians(40));
        var chest = AroundX(bones[Pitch[1][0]].Translation, angle * .3f);
        foreach (int i in Pitch[1]) bones[i] *= chest;
        var head = AroundX(bones[Pitch[2][0]].Translation, angle * .7f);
        foreach (int i in Pitch[2]) bones[i] *= head;
    }

    // Valid translations form one reach sphere per limb. Choose the nearest point common to both so a single weapon or
    // pelvis transform preserves both contacts.
    public static Vector3 SharedReachOffset(Vector3 a, float ra, Vector3 b, float rb)
    {
        float da = a.Length(), db = b.Length();
        if (da <= ra && db <= rb) return Vector3.Zero;
        if (da > ra)
        {
            var nearest = a * (1f - ra / da);
            if (Vector3.DistanceSquared(nearest, b) <= rb * rb + 1e-7f) return nearest;
        }
        if (db > rb)
        {
            var nearest = b * (1f - rb / db);
            if (Vector3.DistanceSquared(nearest, a) <= ra * ra + 1e-7f) return nearest;
        }
        var separation = b - a;
        float distance = separation.Length();
        var axis = separation / distance;
        float along = (ra * ra - rb * rb + distance * distance) / (2f * distance);
        var center = a + along * axis;
        var radial = axis * Vector3.Dot(center, axis) - center;
        float radius = MathF.Sqrt(Math.Max(0f, ra * ra - along * along));
        if (radial.LengthSquared() < 1e-12f) radial = Vector3.Cross(axis, MathF.Abs(axis.Y) < .9f ? Vector3.Up : Vector3.Right);
        return center + radius * Vector3.Normalize(radial);
    }

    /// <summary>Moves one arm's hand to a target, bending the elbow the way it already bends.</summary>
    public void Reach(Matrix[] bones, int arm, Matrix target, LimbUse use = LimbUse.Natural) => SolveArm(bones, Arms[arm], target, use);

    /// <summary>Moves one arm's hand to a target with the elbow pointing toward <paramref name="pole"/>.</summary>
    public void Reach(Matrix[] bones, int arm, Matrix target, Vector3 pole, LimbUse use = LimbUse.Natural) => Arms[arm].Solve(bones, target, pole, use);

    static void SolveArm(Matrix[] bones, Limb arm, Matrix target, LimbUse use = LimbUse.Natural)
    {
        var pole = bones[arm.Lower[0]].Translation - bones[arm.Upper[0]].Translation;
        arm.Solve(bones, target, pole, use);
    }

    public static Matrix AroundX(Vector3 pivot, float angle)
    {
        var result = Matrix.CreateRotationX(angle);
        result.Translation = pivot - Vector3.TransformNormal(pivot, result);
        return result;
    }
}
