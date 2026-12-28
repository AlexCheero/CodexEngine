using System.Text.Json;
using System.Text.Json.Serialization;
using CodexEngine.Runtime.Animation;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>The joints the table holds a range for (left and right share one).</summary>
public enum Joint { Shoulder, Elbow, Wrist, Hip, Knee, Ankle, Spine, Neck }

/// <summary>
/// A person's joints and how far each goes (<see cref="JointRange"/>). One table serves every body (<see cref="Current"/>)
/// unless a rig is given its own (<see cref="CharacterIkRig.Joints"/>). It starts as a grown adult's (<see cref="Defaults"/>);
/// a file may take its place, also while the program runs (<see cref="Live"/>).
/// </summary>
public sealed class JointTable
{
    public JointRange Shoulder { get; set; }
    public JointRange Elbow { get; set; }
    public JointRange Wrist { get; set; }
    public JointRange Hip { get; set; }
    public JointRange Knee { get; set; }
    public JointRange Ankle { get; set; }
    public JointRange Spine { get; set; }
    public JointRange Neck { get; set; }

    /// <summary>Moves on every change (a read, an edit): what caches of the derived limits compare.</summary>
    [JsonIgnore] public int Version;
    /// <summary>Derived from the ranges (<see cref="Derive"/>): the thigh's furthest raise forward from hanging, the toes' furthest down and up (degrees).</summary>
    [JsonIgnore] public float HipFlexMax { get; private set; } = 128;
    [JsonIgnore] public float PlantarMax { get; private set; } = 62;
    [JsonIgnore] public float DorsiMax { get; private set; } = 35;

    // (before Current: its initialiser goes through every joint)
    public static readonly Joint[] All = [Joint.Shoulder, Joint.Elbow, Joint.Wrist, Joint.Hip, Joint.Knee, Joint.Ankle, Joint.Spine, Joint.Neck];

    /// <summary>The table every body uses.</summary>
    public static JointTable Current { get; private set; } = Defaults();

    public JointRange this[Joint j]
    {
        get => j switch
        {
            Joint.Shoulder => Shoulder, Joint.Elbow => Elbow, Joint.Wrist => Wrist, Joint.Hip => Hip, Joint.Knee => Knee,
            Joint.Ankle => Ankle, Joint.Spine => Spine, _ => Neck,
        };
        set
        {
            switch (j)
            {
                case Joint.Shoulder: Shoulder = value; break;
                case Joint.Elbow: Elbow = value; break;
                case Joint.Wrist: Wrist = value; break;
                case Joint.Hip: Hip = value; break;
                case Joint.Knee: Knee = value; break;
                case Joint.Ankle: Ankle = value; break;
                case Joint.Spine: Spine = value; break;
                default: Neck = value; break;
            }
        }
    }

    /// <summary>Each range told what joint it is (its words, its sphere), the derived limits made again, the version moved.</summary>
    public void Derive()
    {
        var defaults = defaultTable;
        foreach (var j in All)
        {
            var r = this[j] ?? (defaults ?? Build())[j].Clone();
            if (r.Reach == null || r.Reach.Length != JointRange.Slices) r.Reach = new float[JointRange.Slices];
            if (r.TwistLo == null || r.TwistLo.Length != JointRange.Slices) r.TwistLo = new float[JointRange.Slices];
            if (r.TwistHi == null || r.TwistHi.Length != JointRange.Slices) r.TwistHi = new float[JointRange.Slices];
            As(j, r);
            if (r.Fold) r.Kind = JointKind.Hinge;
            Name(j, r);
            this[j] = r;
        }
        // the thigh raised forward from hanging (the sphere's first angle, the second 0), the toes down and up (the ankle's first angle)
        HipFlexMax = Along(Hip, 1);
        PlantarMax = Along(Ankle, 1);
        DorsiMax = Along(Ankle, -1);
        Version++;
    }

    /// <summary>How far along its first angle (<paramref name="sign"/> its way) a joint goes from 0 before it is out of range.</summary>
    static float Along(JointRange r, int sign)
    {
        float last = 0;
        for (float a = 0; a <= 179; a += .5f)
        {
            var (az, polar) = r.Locate(sign * a, 0);
            if (r.Excess(az, polar) > 0) { if (a > 0) break; else continue; }
            last = a;
        }
        return last;
    }

    /// <summary>What the range cannot know by itself: whether the joint swings on the sphere about its socket, or only folds.</summary>
    static JointRange As(Joint j, JointRange r) { r.Sphere = j is Joint.Shoulder or Joint.Hip; r.Fold = j is Joint.Elbow or Joint.Knee; return r; }

    static void Name(Joint j, JointRange r)
    {
        (r.Ways, r.TwistUp, r.TwistDown) = j switch
        {
            // (the shoulder's centre is out and forward: its first angle goes across the chest, its second up)
            Joint.Shoulder => (new[] { "swung across", "swung up", "swung back", "swung down" }, "turned inward", "turned outward"),
            Joint.Hip => (new[] { "swung forward", "swung out", "swung back", "swung across" }, "turned outward", "turned inward"),
            Joint.Wrist => (new[] { "bent to the palm", "bent to the thumb", "bent back", "bent to the little finger" }, "palm down", "palm up"),
            Joint.Ankle => (new[] { "toes down", "foot turned out", "toes up", "foot turned inward" }, "foot rolled", "foot rolled back"),
            Joint.Spine => (new[] { "bent forward", "bent sideways", "bent back", "bent the other side" }, "twisted", "twisted back"),
            Joint.Neck => (new[] { "nodded down", "tipped sideways", "tipped back", "tipped the other side" }, "turned", "turned back"),
            _ => (new[] { "folded", "folded", "folded", "folded" }, "twisted", "twisted back"),
        };
    }

    public JointTable Clone()
    {
        var t = new JointTable();
        foreach (var j in All) t[j] = this[j].Clone();
        t.Derive();
        return t;
    }

    /// <summary>Takes another table's ranges (copies), so every body sees the change at once.</summary>
    public void CopyFrom(JointTable other)
    {
        foreach (var j in All) this[j] = other[j].Clone();
        Derive();
    }

    // ---------------------------------------------------------------- the defaults: the constants the game had
    static JointTable defaultTable;

    /// <summary>The ranges the game had as constants (Anatomy's and the solver's), each plume marched out direction by direction until the old rule failed.</summary>
    public static JointTable Defaults() => (defaultTable ??= Build()).Clone();

    static JointTable Build()
    {
        var t = new JointTable();
        // shoulder: the upper arm out to its side (rest), forward (first), up (second); centre out and forward, level
        t.Shoulder = Ball(Joint.Shoulder, 45, 0, .9f, .88f, 0, (a, b) =>
        {
            var v = JointRange.SphereDir(a, b);   // (out, forward, up)
            float back = MathHelper.ToDegrees(MathF.Asin(Math.Clamp(-v.Y, -1, 1))), across = MathHelper.ToDegrees(MathF.Asin(Math.Clamp(-v.X, -1, 1)));
            return back <= MathHelper.Lerp(60, 35, Math.Clamp(v.Z + .2f, 0, 1)) && across <= (v.Y >= 0 ? 50 : 15);
        }, (a, b) =>
        {
            var v = JointRange.SphereDir(a, b);
            if (v.Z >= .8f) return (-180, 180);
            return (-MathHelper.Lerp(70, 100, Math.Clamp(v.Z + v.X * .5f + .5f, 0, 1)), 100);
        });
        // hip: the thigh hanging (rest), forward (first), out (second); centre half-raised and a little out
        t.Hip = Ball(Joint.Hip, 48, 12, .95f, .8f, 0, (a, b) =>
        {
            var v = JointRange.SphereDir(a, b);   // (down, forward, out)
            float flex = MathHelper.ToDegrees(MathF.Atan2(v.Y, v.X));
            float o = MathHelper.ToDegrees(MathF.Asin(Math.Clamp(v.Z, -1, 1)));
            return flex <= 128 && flex >= -32 && o <= 55 && -o <= 30;
        }, (_, _) => (-42, 58));
        // wrist: toward the palm (first), toward the thumb (second); the forearm's turn palm down
        t.Wrist = Ball(Joint.Wrist, 4, -7.5f, .6f, .9f, 9, (a, b) => a <= 80 && a >= -72 && b <= 25 && b >= -40, (_, _) => (-95, 95));
        // ankle: toes down (first), the foot turned out (second); the foot's roll
        t.Ankle = Ball(Joint.Ankle, 13.5f, 7.5f, .73f, .57f, 0, (a, b) => a <= 62 && a >= -35 && b <= 50 && b >= -35, (_, _) => (-35, 35));
        // spine: the chest bent forward (first), sideways (second); its twist
        t.Spine = Ball(Joint.Spine, 21.5f, 0, .85f, .85f, 0, (a, b) => a <= 78 && a >= -35 && MathF.Abs(b) <= 35, (_, _) => (-55, 55));
        // neck: the head nodded down (first), tipped sideways (second); its turn
        t.Neck = Ball(Joint.Neck, -2.5f, 0, .85f, .85f, 0, (a, b) => a <= 60 && a >= -65 && MathF.Abs(b) <= 42, (_, _) => (-82, 82));
        t.Elbow = As(Joint.Elbow, new JointRange { Kind = JointKind.Hinge, Max = 150 });
        t.Knee = As(Joint.Knee, new JointRange { Kind = JointKind.Hinge, Max = 150 });
        defaultTable = t;
        t.Derive();
        return t;
    }

    static JointRange Ball(Joint id, float ca, float cb, float comfort, float twistComfort, float forced, Func<float, float, bool> inside, Func<float, float, (float Lo, float Hi)> twist)
    {
        var r = As(id, new JointRange { CentreA = ca, CentreB = cb, Comfort = comfort, TwistComfort = twistComfort, Forced = forced });
        (r.CentreTwistLo, r.CentreTwistHi) = twist(ca, cb);
        for (int k = 0; k < JointRange.Slices; k++)
        {
            float az = k * 360f / JointRange.Slices, last = 0;
            for (float p = .5f; p < 179; p += .5f)
            {
                var (a, b) = r.Point(az, p);
                if (!inside(a, b)) break;
                last = p;
            }
            r.Reach[k] = last;
            // the edge's twist: a little inside the edge, where the old rule still held
            var (ea, eb) = r.Point(az, Math.Max(0, last - 1));
            (r.TwistLo[k], r.TwistHi[k]) = twist(ea, eb);
        }
        return r;
    }

    // ---------------------------------------------------------------- the file
    static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, PropertyNameCaseInsensitive = true, WriteIndented = true,
    };

    /// <summary>A table from a file; a joint it leaves out keeps the default.</summary>
    public static JointTable Read(string path)
    {
        var t = JsonSerializer.Deserialize<JointTable>(File.ReadAllText(path), Options) ?? new JointTable();
        t.Derive();
        return t;
    }

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // (one slice to a number, rounded: the file stays readable)
        foreach (var j in All)
        {
            var r = this[j];
            for (int k = 0; k < JointRange.Slices; k++) { r.Reach[k] = MathF.Round(r.Reach[k], 1); r.TwistLo[k] = MathF.Round(r.TwistLo[k], 1); r.TwistHi[k] = MathF.Round(r.TwistHi[k], 1); }
        }
        File.WriteAllText(path, JsonSerializer.Serialize(this, Options));
    }

    /// <summary><see cref="Current"/> kept as a file has it: <c>Live.Load(path)</c> at the start, <c>Watch</c> and <c>Poll</c> while the program runs.</summary>
    public static readonly LiveFile<JointTable> Live = new("joints", Read, t => Current.CopyFrom(t));
}
