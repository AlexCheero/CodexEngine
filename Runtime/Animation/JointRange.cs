using System.Text.Json.Serialization;

namespace CodexEngine.Runtime.Animation;

using Vector3 = System.Numerics.Vector3;

/// <summary>How a joint moves: about one axis (a hinge), or any way with a twist (a ball).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JointKind { Ball, Hinge }

/// <summary>
/// One joint's range of motion as people measure it. A ball's swing is read as a direction about its centre: how
/// far (<c>polar</c>, degrees) and which way round (<c>azimuth</c>, degrees; 0 toward its first angle, 90 its second).
/// A wide joint (a shoulder, a hip) reads it on the sphere about the socket (<see cref="Sphere"/>), a narrow one on a flat
/// map of its two bends. Its plume is the
/// furthest swing in each of <see cref="Slices"/> directions; its twist range is given at the centre and at the plume's
/// edge in each direction, in proportion between. A hinge bends along one line through the centre (<see cref="Axis"/>):
/// up to <see cref="Max"/> one way and <see cref="Min"/> the other, no side swing, no twist. One
/// that only folds (an elbow, a knee: <see cref="Fold"/>) is read as that (0 straight .. <see cref="Max"/>).
/// </summary>
public sealed class JointRange
{
    public const int Slices = 32;
    /// <summary>What a hinge allows off its line and in twist (degrees): a joint is never quite exact.</summary>
    public const float HingeSlack = 3;

    public JointKind Kind { get; set; } = JointKind.Ball;
    /// <summary>The ball's centre (and a hinge's line's origin): its two angles (degrees).</summary>
    public float CentreA { get; set; }
    public float CentreB { get; set; }
    /// <summary>The plume: the furthest swing from the centre in each direction round it (degrees, slice k at k*360/Slices).</summary>
    public float[] Reach { get; set; } = new float[Slices];
    /// <summary>The twist range at the plume's edge in each direction (degrees).</summary>
    public float[] TwistLo { get; set; } = new float[Slices];
    public float[] TwistHi { get; set; } = new float[Slices];
    /// <summary>The twist range at the centre.</summary>
    public float CentreTwistLo { get; set; }
    public float CentreTwistHi { get; set; }
    /// <summary>A hinge's line: its direction round the centre (degrees), its reach along it and back.</summary>
    public float Axis { get; set; }
    public float Min { get; set; }
    public float Max { get; set; }
    /// <summary>A free limb keeps to the plume shrunk toward its centre by this (the solver's easy range).</summary>
    public float Comfort { get; set; } = 1;
    /// <summary>... and to the twist range shrunk toward its middle by this.</summary>
    public float TwistComfort { get; set; } = 1;
    /// <summary>How far past the range (degrees) a hand forced by what it grips may go.</summary>
    public float Forced { get; set; }

    // What joint it is, told by its owner after reading: the file holds the range alone.
    /// <summary>The swing is a direction on the sphere about the socket.</summary>
    [JsonIgnore] public bool Sphere { get; set; }
    /// <summary>Read as one fold, 0 .. <see cref="Max"/>.</summary>
    [JsonIgnore] public bool Fold { get; set; }

    public JointRange Clone()
    {
        var c = (JointRange)MemberwiseClone();
        c.Reach = (float[])Reach.Clone(); c.TwistLo = (float[])TwistLo.Clone(); c.TwistHi = (float[])TwistHi.Clone();
        return c;
    }

    // ---------------------------------------------------------------- where a swing is
    static float Rad(float d) => MathF.PI / 180f * d;
    static float Deg(float r) => 180f / MathF.PI * r;
    static float Lerp(float a, float b, float t) => a + (b - a) * t;
    // (added up in one order on every machine, not as the library's vector code happens to: solvers feed on these)
    static float Dot(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>A direction on the sphere from its two angles: (toward the rest line, the first angle's way, the second's).</summary>
    public static Vector3 SphereDir(float a, float b) => new(MathF.Cos(Rad(a)) * MathF.Cos(Rad(b)), MathF.Sin(Rad(a)) * MathF.Cos(Rad(b)), MathF.Sin(Rad(b)));

    /// <summary>The two angles of a direction on the sphere (see <see cref="SphereDir"/>).</summary>
    public static (float A, float B) SphereAngles(Vector3 v) => (Deg(MathF.Atan2(v.Y, v.X)), Deg(MathF.Asin(Math.Clamp(v.Z, -1, 1))));

    /// <summary>
    /// Where a swing is about the centre: <paramref name="a"/> and <paramref name="b"/> are the joint's two angles (degrees;
    /// for a sphere joint the direction's angles as <see cref="SphereAngles"/> gives them).
    /// </summary>
    public (float Azimuth, float Polar) Locate(float a, float b)
    {
        if (!Sphere)
        {
            float dx = a - CentreA, dy = b - CentreB;
            return (Wrap(Deg(MathF.Atan2(dy, dx))), MathF.Sqrt(dx * dx + dy * dy));
        }
        return LocateDir(SphereDir(a, b));
    }

    /// <summary><see cref="Locate"/> for a sphere joint's direction (in its (rest, first, second) frame, unit).</summary>
    public (float Azimuth, float Polar) LocateDir(Vector3 v)
    {
        var (c, e0, e90) = CentreFrame();
        float cos = Math.Clamp(Dot(v, c), -1, 1);
        var t = v - c * cos;
        float az = Dot(t, t) < 1e-12f ? 0 : Deg(MathF.Atan2(Dot(t, e90), Dot(t, e0)));
        return (Wrap(az), Deg(MathF.Acos(cos)));
    }

    /// <summary>The centre's direction and the two ways round it (azimuth 0 and 90) on the sphere.</summary>
    public (Vector3 C, Vector3 E0, Vector3 E90) CentreFrame()
    {
        float a = Rad(CentreA), b = Rad(CentreB);
        var c = SphereDir(CentreA, CentreB);
        var e0 = new Vector3(-MathF.Sin(a), MathF.Cos(a), 0);
        var e90 = new Vector3(-MathF.Cos(a) * MathF.Sin(b), -MathF.Sin(a) * MathF.Sin(b), MathF.Cos(b));
        return (c, e0, e90);
    }

    /// <summary>The joint's two angles at <paramref name="polar"/> from the centre the <paramref name="azimuth"/> way.</summary>
    public (float A, float B) Point(float azimuth, float polar)
    {
        if (!Sphere) return (CentreA + polar * MathF.Cos(Rad(azimuth)), CentreB + polar * MathF.Sin(Rad(azimuth)));
        return SphereAngles(PointDir(azimuth, polar));
    }

    /// <summary>A sphere joint's direction at <paramref name="polar"/> from the centre the <paramref name="azimuth"/> way.</summary>
    public Vector3 PointDir(float azimuth, float polar)
    {
        var (c, e0, e90) = CentreFrame();
        float p = Rad(polar), z = Rad(azimuth);
        return c * MathF.Cos(p) + (e0 * MathF.Cos(z) + e90 * MathF.Sin(z)) * MathF.Sin(p);
    }

    public static float Wrap(float degrees) { degrees %= 360; return degrees < 0 ? degrees + 360 : degrees; }

    static float Sample(float[] values, float azimuth)
    {
        float f = Wrap(azimuth) / (360f / Slices);
        int k = (int)f;
        float t = f - k;
        k %= Slices;
        return values[k] + (values[(k + 1) % Slices] - values[k]) * t;
    }

    /// <summary>The plume's reach the <paramref name="azimuth"/> way (degrees).</summary>
    public float ReachAt(float azimuth) => Sample(Reach, azimuth);

    // ---------------------------------------------------------------- what a swing may be
    /// <summary>
    /// Degrees past the range: the plume (or a hinge's line) shrunk toward the centre by <paramref name="scale"/> and grown
    /// by <paramref name="extra"/> degrees. Zero inside.
    /// </summary>
    public float Excess(float azimuth, float polar, float scale = 1, float extra = 0)
    {
        if (float.IsNaN(polar)) return 0;
        if (Kind == JointKind.Ball) return Math.Max(0, polar - (ReachAt(azimuth) * scale + extra));
        float x = polar * MathF.Cos(Rad(azimuth - Axis)), y = polar * MathF.Sin(Rad(azimuth - Axis));
        return Math.Max(0, MathF.Abs(y) - HingeSlack - extra) + Math.Max(0, x - (Max * scale + extra)) + Math.Max(0, -x - (Min * scale + extra));
    }

    /// <summary>The nearest swing inside the range (as <see cref="Excess"/> takes it): pulled back toward the centre, or onto a hinge's line.</summary>
    public (float Azimuth, float Polar) Project(float azimuth, float polar, float scale = 1, float extra = 0)
    {
        if (Kind == JointKind.Ball) return (azimuth, Math.Min(polar, Math.Max(0, ReachAt(azimuth) * scale + extra)));
        float x = polar * MathF.Cos(Rad(azimuth - Axis)), y = polar * MathF.Sin(Rad(azimuth - Axis));
        x = Math.Clamp(x, -(Min * scale + extra), Max * scale + extra);
        float slack = HingeSlack + extra;
        y = Math.Clamp(y, -slack, slack);
        return (Wrap(Axis + Deg(MathF.Atan2(y, x))), MathF.Sqrt(x * x + y * y));
    }

    /// <summary>The twist allowed at a swing (degrees): the centre's range and the edge's in proportion, shrunk toward its middle by <paramref name="scale"/>, grown by <paramref name="extra"/>.</summary>
    public (float Lo, float Hi) TwistAt(float azimuth, float polar, float scale = 1, float extra = 0)
    {
        float lo, hi;
        if (Kind == JointKind.Hinge) { lo = -HingeSlack; hi = HingeSlack; }
        else
        {
            float reach = ReachAt(azimuth);
            float f = float.IsNaN(polar) ? 0 : Math.Clamp(polar / Math.Max(1, reach), 0, 1);
            lo = Lerp(CentreTwistLo, Sample(TwistLo, azimuth), f);
            hi = Lerp(CentreTwistHi, Sample(TwistHi, azimuth), f);
        }
        float mid = (lo + hi) * .5f, half = (hi - lo) * .5f * scale;
        return (mid - half - extra, mid + half + extra);
    }

    /// <summary>Degrees of twist past the range at a swing (<see cref="TwistAt"/>). Zero for an unknown twist (NaN).</summary>
    public float TwistExcess(float azimuth, float polar, float twist, float scale = 1, float extra = 0)
    {
        if (float.IsNaN(twist)) return 0;
        var (lo, hi) = TwistAt(azimuth, polar, scale, extra);
        return Math.Max(0, twist - hi) + Math.Max(0, lo - twist);
    }

    // ---------------------------------------------------------------- the words a finding is named by
    [JsonIgnore] public string[] Ways = ["one way", "the second way", "the other way", "back the second way"];
    [JsonIgnore] public string TwistUp = "twisted", TwistDown = "twisted back";

    /// <summary>The way a swing at <paramref name="azimuth"/> goes, in words (the nearest of the four).</summary>
    public string Way(float azimuth) => Ways[(int)MathF.Round(Wrap(azimuth) / 90) % 4];

    // ---------------------------------------------------------------- recording a range from takes
    /// <summary>Grows the plume to hold a swing (and the twist range a twist, when given), and marks the direction reached.</summary>
    public void Grow(float azimuth, float polar, float twist, bool[] reached, bool[] twisted)
    {
        if (float.IsNaN(polar)) return;
        if (Kind == JointKind.Hinge && !Fold)
        {
            float x = polar * MathF.Cos(Rad(azimuth - Axis));
            if (x > Max) Max = x;
            if (-x > Min) Min = -x;
            return;
        }
        if (Fold) { if (polar > Max) Max = polar; return; }
        float f = Wrap(azimuth) / (360f / Slices);
        int k = (int)MathF.Round(f) % Slices;
        // (the two slices either side take it in proportion to how near they are; the nearest at least reaches it)
        if (Reach[k] < polar) Reach[k] = polar;
        if (reached != null) reached[k] = true;
        if (float.IsNaN(twist) || twisted == null) return;
        float share = Math.Clamp(polar / Math.Max(1, Reach[k]), 0, 1);
        if (share < .5f)
        {
            if (twist > CentreTwistHi) CentreTwistHi = twist;
            if (twist < CentreTwistLo) CentreTwistLo = twist;
            // (an edge that twists less pulls the range in on the way out to it: the centre makes up for that)
            if (twisted[k])
            {
                float top = Lerp(CentreTwistHi, TwistHi[k], share), bottom = Lerp(CentreTwistLo, TwistLo[k], share);
                if (twist > top) CentreTwistHi += (twist - top) / (1 - share);
                if (twist < bottom) CentreTwistLo -= (bottom - twist) / (1 - share);
            }
            return;
        }
        // the edge such that the range between the centre's and it holds the twist here
        float hi = CentreTwistHi + (twist - CentreTwistHi) / share, lo = CentreTwistLo + (twist - CentreTwistLo) / share;
        if (!twisted[k]) { TwistHi[k] = Math.Max(CentreTwistHi, 0); TwistLo[k] = Math.Min(CentreTwistLo, 0); twisted[k] = true; }
        if (twist > CentreTwistHi && hi > TwistHi[k]) TwistHi[k] = hi;
        if (twist < CentreTwistLo && lo < TwistLo[k]) TwistLo[k] = lo;
    }

    /// <summary>A take's directions never reached filled between the nearest reached either side (round the circle).</summary>
    public static void Fill(float[] values, bool[] reached)
    {
        int first = Array.IndexOf(reached, true);
        if (first < 0) return;
        for (int k = 0; k < Slices; k++)
        {
            if (reached[k]) continue;
            int back = 1, ahead = 1;
            while (!reached[(k - back + Slices) % Slices]) back++;
            while (!reached[(k + ahead) % Slices]) ahead++;
            values[k] = Lerp(values[(k - back + Slices) % Slices], values[(k + ahead) % Slices], back / (float)(back + ahead));
        }
    }
}
