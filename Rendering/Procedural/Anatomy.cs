using CodexEngine.Runtime.Animation;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>
/// A posed body's joints read as a physiotherapist would: how far each elbow and knee is bent, where each upper arm and
/// thigh points from its socket and how far it is turned about its own length, how the wrists and ankles are bent and
/// twisted, how the chest sits on the pelvis and the head on the chest (degrees). The ranges a living body allows are
/// here too. A check of a game's poses can measure them against these; the
/// procedural body's limb solver clamps to the same ranges, so the two agree on what is natural.
/// </summary>
public static class Anatomy
{
    // (what a body allows is the joint table's: JointTable)

    public struct Arm
    {
        /// <summary>The elbow's bend from straight.</summary>
        public float Elbow;
        /// <summary>The upper arm's direction in the chest's frame: out to its own side, up, forward (a unit vector).</summary>
        public float Out, Up, Forward;
        /// <summary>The upper arm turned about its length from neutral: positive inward. NaN with the elbow straight.</summary>
        public float Twist;
        /// <summary>The wrist bent toward the palm (negative: toward the back of the hand) and toward the thumb (negative: the little finger).</summary>
        public float WristFlex, WristSide;
        /// <summary>The forearm turned palm down (negative: palm up) from thumb-up. NaN with the elbow straight.</summary>
        public float ForearmTwist;
        public bool HasHand;
    }

    public struct Leg
    {
        public float Knee;
        /// <summary>The thigh's direction in the pelvis's frame: out to its own side, up, forward.</summary>
        public float Out, Up, Forward;
        /// <summary>The thigh turned about its length: positive outward (the knee pointing out). NaN with the knee straight.</summary>
        public float Twist;
        /// <summary>The ankle: toes down positive, toes up negative; the foot turned out (positive) or in under the knee; rolled on its edge.</summary>
        public float Ankle, FootYaw, FootRoll;
    }

    public struct Joints
    {
        public Arm Left, Right;
        public Leg LeftLeg, RightLeg;
        /// <summary>The chest on the pelvis: forward bend (negative: back), side bend, twist.</summary>
        public float SpineBend, SpineSide, SpineTwist;
        /// <summary>The head on the chest: nod down (negative: up), tip, turn.</summary>
        public float NeckNod, NeckRoll, NeckTurn;
    }

    static float Deg(float radians) => MathHelper.ToDegrees(radians);
    static float Angle(Vector3 a, Vector3 b) => Deg(MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1, 1)));
    static float Asin(float x) => Deg(MathF.Asin(Math.Clamp(x, -1, 1)));

    /// <summary>The rotation that takes unit <paramref name="a"/> to unit <paramref name="b"/> the short way, applied to <paramref name="v"/>.</summary>
    public static Vector3 Swing(Vector3 a, Vector3 b, Vector3 v)
    {
        float c = Math.Clamp(Vector3.Dot(a, b), -1, 1);
        if (c > .99999f) return v;
        var axis = Vector3.Cross(a, b);
        if (c < -.99999f || axis.LengthSquared() < 1e-12f) axis = CharacterIkRig.Limb.Perpendicular(a);
        return Vector3.TransformNormal(v, Matrix.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(c)));
    }

    /// <summary>The angle from <paramref name="from"/> to <paramref name="to"/> about <paramref name="axis"/> (degrees), both taken square to it.</summary>
    public static float About(Vector3 axis, Vector3 from, Vector3 to)
    {
        from -= axis * Vector3.Dot(from, axis); to -= axis * Vector3.Dot(to, axis);
        if (from.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-10f) return float.NaN;
        return Deg(MathF.Atan2(Vector3.Dot(Vector3.Cross(from, to), axis), Vector3.Dot(from, to)));
    }

    /// <summary>
    /// Reads a pose (model-space bones). <paramref name="pelvis"/>, <paramref name="chest"/> and <paramref name="head"/>
    /// are those parts' turns from the rest pose (<see cref="BodyColliders.Frame"/>).
    /// </summary>
    public static Joints Measure(BodyRig rig, Matrix[] bones, Matrix pelvis, Matrix chest, Matrix head)
    {
        var ik = rig.Ik;
        Vector3 Axis(Matrix frame, Vector3 v) => Vector3.Normalize(Vector3.TransformNormal(v, frame));
        Vector3 cx = Axis(chest, Vector3.UnitX), cy = Axis(chest, Vector3.UnitY), cz = Axis(chest, Vector3.UnitZ);
        Vector3 px = Axis(pelvis, Vector3.UnitX), py = Axis(pelvis, Vector3.UnitY), pz = Axis(pelvis, Vector3.UnitZ);
        Vector3 hy = Axis(head, Vector3.UnitY), hz = Axis(head, Vector3.UnitZ);
        var j = new Joints();
        for (int s = 0; s < 2; s++)
        {
            var arm = ik.Arms[s];
            float side = MathF.Sign(rig.Rest[arm.Upper[0]].M41); if (side == 0) side = s == 0 ? -1 : 1;
            Vector3 shoulder = bones[arm.Upper[0]].Translation, elbow = bones[arm.Lower[0]].Translation, wrist = bones[arm.End[0]].Translation;
            var d = Vector3.Normalize(elbow - shoulder); var a = Vector3.Normalize(wrist - elbow);
            var m = new Arm { Elbow = Angle(d, a), Out = side * Vector3.Dot(d, cx), Up = Vector3.Dot(d, cy), Forward = -Vector3.Dot(d, cz), Twist = float.NaN, ForearmTwist = float.NaN };
            bool bent = m.Elbow > 18;
            if (bent)
            {
                // Neutral: the arm down, the forearm folding forward. Carried to where the arm points by the short turn.
                var reference = Swing(-cy, d, -cz);
                m.Twist = -side * About(d, reference, a);
            }
            if (arm.HasHand)
            {
                m.HasHand = true;
                var (fingers, palm) = arm.HandAxes(bones);
                var thumb = side * Vector3.Cross(fingers, palm);
                m.WristFlex = Asin(-Vector3.Dot(a, palm)); m.WristSide = Asin(-Vector3.Dot(a, thumb));
                if (Vector3.Dot(a, fingers) < 0) m.WristFlex = MathF.CopySign(180 - MathF.Abs(m.WristFlex), m.WristFlex);
                if (bent)
                {
                    // Thumb up with the palm toward the body's middle is neutral; the hinge's axis points to the arm's own side.
                    var hinge = Vector3.Normalize(Vector3.Cross(d, a));
                    m.ForearmTwist = -side * About(a, -side * hinge, palm);
                }
            }
            if (s == 0) j.Left = m; else j.Right = m;
        }
        for (int s = 0; s < 2; s++)
        {
            var leg = ik.Legs[s];
            float side = MathF.Sign(rig.Rest[leg.Upper[0]].M41); if (side == 0) side = s == 0 ? -1 : 1;
            Vector3 hip = bones[leg.Upper[0]].Translation, knee = bones[leg.Lower[0]].Translation, ankle = bones[leg.End[0]].Translation;
            var d = Vector3.Normalize(knee - hip); var shin = Vector3.Normalize(ankle - knee);
            var m = new Leg { Knee = Angle(d, shin), Out = side * Vector3.Dot(d, px), Up = Vector3.Dot(d, py), Forward = -Vector3.Dot(d, pz), Twist = float.NaN };
            // The kneecap's way: neutral, forward with the leg down; bent, away from where the shin folds.
            var reference = Swing(-py, d, -pz);
            // The shin's front: square to the shin, on the kneecap's side (away from where the thigh folds onto the calf).
            var shinFront = reference;
            if (m.Knee > 15)
            {
                var kneecap = Vector3.Normalize(-(shin - d * Vector3.Dot(shin, d)));
                m.Twist = side * About(d, reference, kneecap);
                shinFront = Vector3.Normalize(d - shin * Vector3.Dot(d, shin));
            }
            var restFoot = Matrix.Invert(rig.Rest[leg.End[0]]);
            var toes = Vector3.Normalize(Vector3.TransformNormal(Vector3.TransformNormal(Vector3.Forward, restFoot), bones[leg.End[0]]));
            var sole = Vector3.Normalize(Vector3.TransformNormal(Vector3.TransformNormal(Vector3.Up, restFoot), bones[leg.End[0]]));
            m.Ankle = 90 - Angle(shin, toes);
            float yaw = About(shin, shinFront, toes);
            m.FootYaw = float.IsNaN(yaw) ? 0 : side * yaw;
            var edge = Vector3.Cross(shin, toes);
            m.FootRoll = edge.LengthSquared() > 1e-6f ? Asin(Vector3.Dot(sole, Vector3.Normalize(edge))) : 0;
            if (s == 0) j.LeftLeg = m; else j.RightLeg = m;
        }
        j.SpineBend = Deg(MathF.Atan2(-Vector3.Dot(cy, pz), Vector3.Dot(cy, py)));
        j.SpineSide = Asin(Vector3.Dot(cy, px));
        j.SpineTwist = Deg(MathF.Atan2(Vector3.Dot(-cz, px), Vector3.Dot(-cz, -pz)));
        j.NeckNod = Deg(MathF.Atan2(-Vector3.Dot(hy, cz), Vector3.Dot(hy, cy)));
        j.NeckRoll = Asin(Vector3.Dot(hy, cx));
        j.NeckTurn = Deg(MathF.Atan2(Vector3.Dot(-hz, cx), Vector3.Dot(-hz, -cz)));
        return j;
    }

    /// <summary>
    /// Every range a pose breaks: what and by how many degrees. <paramref name="elbowMax"/> and
    /// <paramref name="kneeMax"/> are the body's own folds (<see cref="BodyLimits"/>).
    /// </summary>
    public static void Check(in Joints j, float elbowMax, float kneeMax, List<(string What, float Over)> into)
    {
        var all = ranges ??= new();
        all.Clear();
        Ranges(j, elbowMax, kneeMax, all);
        foreach (var (what, value, limit) in all) if (value > limit) into.Add((what, value - limit));
    }

    [ThreadStatic] static List<(string What, float Value, float Limit)> ranges;

    /// <summary>
    /// A joint's swing as the joint table reads it (<see cref="JointRange.Locate"/>): which way round its centre and how far,
    /// and its twist (NaN where a pose has none: a straight elbow's). <paramref name="side"/> 0 left, 1 right; the
    /// spine and the neck have one. For the elbow and the knee, the fold as the polar and NaN twist.
    /// </summary>
    public static (float Azimuth, float Polar, float Twist) Read(JointTable table, Joint joint, in Joints j, int side)
    {
        var r = table[joint];
        ref readonly Arm a = ref side == 0 ? ref j.Left : ref j.Right;
        ref readonly Leg l = ref side == 0 ? ref j.LeftLeg : ref j.RightLeg;
        switch (joint)
        {
            case Joint.Elbow: return (0, a.Elbow, float.NaN);
            case Joint.Knee: return (0, l.Knee, float.NaN);
            case Joint.Shoulder:
            {
                var (az, polar) = r.LocateDir(Vector3.Normalize(new Vector3(a.Out, a.Forward, a.Up)).ToNumerics());
                return (az, polar, a.Twist);
            }
            case Joint.Hip:
            {
                var (az, polar) = r.LocateDir(Vector3.Normalize(new Vector3(-l.Up, l.Forward, l.Out)).ToNumerics());
                return (az, polar, l.Twist);
            }
            case Joint.Wrist:
            {
                if (!a.HasHand) return (0, float.NaN, float.NaN);
                var (az, polar) = r.Locate(a.WristFlex, a.WristSide);
                return (az, polar, a.ForearmTwist);
            }
            case Joint.Ankle: { var (az, polar) = r.Locate(l.Ankle, l.FootYaw); return (az, polar, l.FootRoll); }
            case Joint.Spine: { var (az, polar) = r.Locate(j.SpineBend, j.SpineSide); return (az, polar, j.SpineTwist); }
            default: { var (az, polar) = r.Locate(j.NeckNod, j.NeckRoll); return (az, polar, j.NeckTurn); }
        }
    }

    /// <summary>
    /// Every range a pose is measured against, in <see cref="Check"/>'s order: what, the pose's value and the most it may be
    /// (degrees). The ranges are the joint table's
    /// (<see cref="JointTable.Current"/>); the elbow and the knee fold no further than the body's own flesh either
    /// (<paramref name="elbowMax"/>, <paramref name="kneeMax"/>: <see cref="BodyLimits"/>). Ranges a pose does not have
    /// (a straight elbow's twist) are left out.
    /// </summary>
    public static void Ranges(in Joints j, float elbowMax, float kneeMax, List<(string What, float Value, float Limit)> into)
    {
        var t = JointTable.Current;
        void Over(string what, float value, float limit) { if (!float.IsNaN(value)) into.Add((what, value, limit)); }
        void Swing(string name, JointRange r, (float Az, float Polar, float Twist) at)
        {
            if (float.IsNaN(at.Polar)) return;
            if (r.Kind == JointKind.Ball) Over(name + " " + r.Way(at.Az), at.Polar, r.ReachAt(at.Az));
            else
            {
                float x = at.Polar * MathF.Cos(MathHelper.ToRadians(at.Az - r.Axis)), y = at.Polar * MathF.Sin(MathHelper.ToRadians(at.Az - r.Axis));
                Over(name + " off its hinge", MathF.Abs(y), JointRange.HingeSlack);
                Over(name + " " + r.Way(r.Axis), x, r.Max);
                Over(name + " " + r.Way(r.Axis + 180), -x, r.Min);
            }
            if (float.IsNaN(at.Twist)) return;
            var (lo, hi) = r.TwistAt(at.Az, at.Polar);
            Over(name + " " + r.TwistUp, at.Twist, hi);
            Over(name + " " + r.TwistDown, -at.Twist, -lo);
        }
        for (int s = 0; s < 2; s++)
        {
            string side = s == 0 ? "left" : "right";
            Over(side + " elbow folded", s == 0 ? j.Left.Elbow : j.Right.Elbow, Math.Min(elbowMax, t.Elbow.Max));
            Swing(side + " shoulder", t.Shoulder, Read(t, Joint.Shoulder, j, s));
            Swing(side + " wrist", t.Wrist, Read(t, Joint.Wrist, j, s));
        }
        for (int s = 0; s < 2; s++)
        {
            string side = s == 0 ? "left" : "right";
            Over(side + " knee folded", s == 0 ? j.LeftLeg.Knee : j.RightLeg.Knee, Math.Min(kneeMax, t.Knee.Max));
            Swing(side + " hip", t.Hip, Read(t, Joint.Hip, j, s));
            Swing(side + " ankle", t.Ankle, Read(t, Joint.Ankle, j, s));
        }
        Swing("spine", t.Spine, Read(t, Joint.Spine, j, 0));
        Swing("neck", t.Neck, Read(t, Joint.Neck, j, 0));
    }
}
