using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>
/// One key pose of the gait as a tuning file writes it (relative to the rest pose, in the lower body's frame: x right,
/// y up; forward along the stride, scaled by its length; pitches and turns in radians). <see cref="ProceduralFigure"/>
/// mirrors a passing and a contact key into its four-key loop.
/// </summary>
public struct GaitKeyPose
{
    public float LeftX, LeftY, LeftForward, LeftPitch, RightX, RightY, RightForward, RightPitch, PelvisX, PelvisY, PelvisRoll, PelvisTwist, Lean;
}

/// <summary>
/// The numbers of the procedural gait: the lean, the run's bounce, the stride's length, the arms' swing, the head's spring, the
/// limp and the unsteadiness, and the key poses. The defaults are a grown adult's. A file may give others, and presets of them
/// (<see cref="Read"/>); with a <see cref="LiveFile{T}"/> a save of it shows at once in a running game. A game with more numbers
/// of its own in the same file derives from this class.
/// </summary>
public class GaitTuning
{
    // ---- the body over the feet
    /// <summary>Lean into the velocity (degrees per m/s), the share of it across the facing, and the lean into acceleration.</summary>
    public float LeanPerSpeed = 1.8f, StrafeLean = .5f, AccelerationLean = .35f;
    /// <summary>A run's bounce (metres, top to bottom): down onto the foot and up off it in one smooth swing.</summary>
    public float BounceHeight = .045f;
    /// <summary>How much of the deepest hip drop the stride needs is kept all the time (0: only what this phase needs).</summary>
    public float StepDropSteadiness = .5f;
    /// <summary>How far the hips sink for a stride longer than the legs (metres, approached softly).</summary>
    public float StrideDrop = .03f;
    /// <summary>The spring the hips ride on over planted feet (per second).</summary>
    public float FootDropStiffness = 16;
    // ---- the stride
    /// <summary>A walk's stride: base + per m/s, held between min and max (metres); a run's; how much a sideways step shortens it.</summary>
    public float WalkStride = .55f, WalkStridePerSpeed = .38f, WalkStrideMin = .9f, WalkStrideMax = 1.7f, RunStride = 2.2f, SideStrideShrink = .32f;
    /// <summary>The feet drawn toward the middle line walking and, on top, running (share of the rest pose's width).</summary>
    public float WalkNarrow = .3f, RunNarrow = .1f;
    // ---- the chest and the head
    /// <summary>The shoulders' turn against the hips' (1: as much again), and the head's spring (Hz, damping ratio) and how much of the chest's turn it takes back.</summary>
    public float ShoulderSwing = 1.1f, HeadSpringHz = 3.5f, HeadSpringDamping = .45f, HeadCounter = .85f;
    // ---- the arms
    /// <summary>The upper arm's swing (radians) walking and running, held forward running, the elbow's bend standing, walking and running.</summary>
    public float ArmSwingWalk = .32f, ArmSwingRun = .42f, ArmRunForward = .1f, ElbowBend = .14f, ElbowBendWalk = .12f, ElbowBendRun = 1.2f;
    /// <summary>The hand in toward the middle as it swings forward; the fingers closed running (0..1).</summary>
    public float ArmSwingIn = .18f, RunFist = .55f;
    // ---- a limp (a hurt leg) and unsteadiness (low health, a concussion, drink)
    /// <summary>The hurt leg's stance hurried through (share of a stride), the hips' drop, shift and roll over it, the chest's lean forward and its lurch over the leg.</summary>
    public float LimpHurry = .75f, LimpDrop = .07f, LimpShift = .05f, LimpRoll = .11f, LimpLean = .12f, LimpLurch = .16f;
    /// <summary>Unsteady: the knees' bend (metres off the hips), the hips' weave and the hunch (radians).</summary>
    public float UnsteadyDrop = .025f, UnsteadyWeave = .035f, UnsteadyLean = .06f;
    // ---- the key poses
    public GaitKeyPose WalkPassing = new() { RightY = .11f, RightForward = .02f, RightPitch = -.12f, PelvisY = 0f, PelvisRoll = -.026f, PelvisX = .013f, Lean = .03f };
    public GaitKeyPose WalkContact = new() { LeftY = .035f, LeftForward = -.25f, LeftPitch = -.42f, RightY = .015f, RightForward = .25f, RightPitch = .26f, PelvisY = -.022f, PelvisTwist = .11f, Lean = .05f };
    public GaitKeyPose RunPassing = new() { RightY = .30f, RightForward = -.07f, RightPitch = -.35f, PelvisY = -.0275f, PelvisRoll = -.03f, PelvisX = .01f, Lean = .13f };
    public GaitKeyPose RunContact = new() { LeftY = .14f, LeftForward = -.19f, LeftPitch = -.7f, RightY = .16f, RightForward = .18f, RightPitch = .12f, PelvisY = .0075f, PelvisTwist = .16f, Lean = .16f };
    public GaitKeyPose Rise = new() { LeftY = .30f, LeftForward = .12f, LeftPitch = -.25f, RightY = .16f, RightForward = -.08f, RightPitch = -.45f, PelvisY = .02f, PelvisTwist = .08f, Lean = .06f };
    public GaitKeyPose Fall = new() { LeftX = -.04f, LeftY = .07f, LeftForward = .06f, LeftPitch = .12f, RightX = .04f, RightY = .05f, RightForward = -.09f, RightPitch = -.2f, PelvisY = .01f, Lean = -.04f };

    /// <summary>Bumped on every change (a reload, a slider): bodies rebuild their key loops when it moves.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Version;

    /// <summary>The tuning every figure shares unless given its own.</summary>
    public static readonly GaitTuning Default = new();

    /// <summary>A walk's or a run's stride length at a steady pace (metres), as <see cref="ProceduralBody.Observe"/> settles to.</summary>
    public float StrideAt(float speed, float groundBlend)
    {
        float walkStride = Math.Clamp(WalkStride + speed * WalkStridePerSpeed, WalkStrideMin, WalkStrideMax);
        return MathHelper.Lerp(walkStride, RunStride, Math.Max(0f, groundBlend - 1));
    }

    /// <summary>Takes every number of another tuning; whoever uses this one sees the change at once.</summary>
    public virtual void CopyFrom(GaitTuning other)
    {
        foreach (var k in Knobs) k.Get(this) = k.Get(other);
        Version++;
    }

    // ---------------------------------------------------------------- the knobs (a tool's sliders, the file's keys)
    /// <summary>Where a number lives in a tuning.</summary>
    public delegate ref float Field(GaitTuning t);
    /// <summary>One number: its group, name (as the file writes it: key poses as Pose.Field), slider range and where it lives.</summary>
    public sealed record Knob(string Group, string Name, float Min, float Max, Field Get);

    static readonly string[] PoseFields = ["LeftX", "LeftY", "LeftForward", "LeftPitch", "RightX", "RightY", "RightForward", "RightPitch", "PelvisX", "PelvisY", "PelvisRoll", "PelvisTwist", "Lean"];

    static ref float PoseField(ref GaitKeyPose p, int i)
    {
        switch (i)
        {
            case 0: return ref p.LeftX; case 1: return ref p.LeftY; case 2: return ref p.LeftForward; case 3: return ref p.LeftPitch;
            case 4: return ref p.RightX; case 5: return ref p.RightY; case 6: return ref p.RightForward; case 7: return ref p.RightPitch;
            case 8: return ref p.PelvisX; case 9: return ref p.PelvisY; case 10: return ref p.PelvisRoll; case 11: return ref p.PelvisTwist;
            default: return ref p.Lean;
        }
    }

    /// <summary>Every number, in the order a tool lists them.</summary>
    public static readonly Knob[] Knobs = MakeKnobs();

    static Knob[] MakeKnobs()
    {
        var list = new List<Knob>
        {
            new("Body", "LeanPerSpeed", 0, 5, t => ref t.LeanPerSpeed),
            new("Body", "StrafeLean", 0, 1.5f, t => ref t.StrafeLean),
            new("Body", "AccelerationLean", 0, 1, t => ref t.AccelerationLean),
            new("Body", "BounceHeight", 0, .15f, t => ref t.BounceHeight),
            new("Body", "StepDropSteadiness", 0, 2, t => ref t.StepDropSteadiness),
            new("Body", "StrideDrop", 0, .1f, t => ref t.StrideDrop),
            new("Body", "FootDropStiffness", 2, 40, t => ref t.FootDropStiffness),
            new("Stride", "WalkStride", .2f, 1, t => ref t.WalkStride),
            new("Stride", "WalkStridePerSpeed", 0, 1, t => ref t.WalkStridePerSpeed),
            new("Stride", "WalkStrideMin", .4f, 1.5f, t => ref t.WalkStrideMin),
            new("Stride", "WalkStrideMax", 1, 2.5f, t => ref t.WalkStrideMax),
            new("Stride", "RunStride", 1.2f, 3.5f, t => ref t.RunStride),
            new("Stride", "SideStrideShrink", 0, .8f, t => ref t.SideStrideShrink),
            new("Stride", "WalkNarrow", 0, 1, t => ref t.WalkNarrow),
            new("Stride", "RunNarrow", 0, 1, t => ref t.RunNarrow),
            new("Head", "ShoulderSwing", 0, 3, t => ref t.ShoulderSwing),
            new("Head", "HeadSpringHz", .5f, 10, t => ref t.HeadSpringHz),
            new("Head", "HeadSpringDamping", .05f, 2, t => ref t.HeadSpringDamping),
            new("Head", "HeadCounter", 0, 1.5f, t => ref t.HeadCounter),
            new("Arms", "ArmSwingWalk", 0, 1, t => ref t.ArmSwingWalk),
            new("Arms", "ArmSwingRun", 0, 1.2f, t => ref t.ArmSwingRun),
            new("Arms", "ArmRunForward", -.3f, .5f, t => ref t.ArmRunForward),
            new("Arms", "ElbowBend", 0, 1, t => ref t.ElbowBend),
            new("Arms", "ElbowBendWalk", 0, 1, t => ref t.ElbowBendWalk),
            new("Arms", "ElbowBendRun", 0, 2, t => ref t.ElbowBendRun),
            new("Arms", "ArmSwingIn", 0, .6f, t => ref t.ArmSwingIn),
            new("Arms", "RunFist", 0, .75f, t => ref t.RunFist),
            new("Limp", "LimpHurry", 0, 1.5f, t => ref t.LimpHurry),
            new("Limp", "LimpDrop", 0, .2f, t => ref t.LimpDrop),
            new("Limp", "LimpShift", 0, .15f, t => ref t.LimpShift),
            new("Limp", "LimpRoll", 0, .3f, t => ref t.LimpRoll),
            new("Limp", "LimpLean", 0, .4f, t => ref t.LimpLean),
            new("Limp", "LimpLurch", 0, .5f, t => ref t.LimpLurch),
            new("Limp", "UnsteadyDrop", 0, .1f, t => ref t.UnsteadyDrop),
            new("Limp", "UnsteadyWeave", 0, .12f, t => ref t.UnsteadyWeave),
            new("Limp", "UnsteadyLean", 0, .25f, t => ref t.UnsteadyLean),
        };
        foreach (var (pose, field) in new (string, Field0)[] { ("WalkPassing", W0), ("WalkContact", W1), ("RunPassing", R0), ("RunContact", R1), ("Rise", Up), ("Fall", Down) })
            for (int i = 0; i < PoseFields.Length; i++)
            {
                int index = i;
                bool angle = PoseFields[i].EndsWith("Pitch") || PoseFields[i] is "PelvisRoll" or "PelvisTwist" or "Lean";
                float range = angle ? 1 : PoseFields[i].EndsWith("Forward") ? .5f : PoseFields[i].EndsWith('X') ? .1f : .4f;
                // (made once at the start: the knobs of the key poses capture their pose and field)
                list.Add(new Knob("Keys", $"{pose}.{PoseFields[i]}", -range, range, t => ref PoseField(ref field(t), index)));
            }
        return list.ToArray();
    }

    delegate ref GaitKeyPose Field0(GaitTuning t);
    static ref GaitKeyPose W0(GaitTuning t) => ref t.WalkPassing;
    static ref GaitKeyPose W1(GaitTuning t) => ref t.WalkContact;
    static ref GaitKeyPose R0(GaitTuning t) => ref t.RunPassing;
    static ref GaitKeyPose R1(GaitTuning t) => ref t.RunContact;
    static ref GaitKeyPose Up(GaitTuning t) => ref t.Rise;
    static ref GaitKeyPose Down(GaitTuning t) => ref t.Fall;

    // ---------------------------------------------------------------- the file
    static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, PropertyNameCaseInsensitive = true, WriteIndented = true,
    };

    /// <summary>
    /// A tuning from a file: its numbers over the defaults (a key it does not name keeps the default), or with
    /// <paramref name="preset"/> that preset's numbers over the file's (<c>"Presets": { "heavy": { ... } }</c>). A file
    /// path may name a preset after a colon (<c>tuning.json:heavy</c>).
    /// </summary>
    public static GaitTuning Read(string path, string preset = null) => Read<GaitTuning>(path, preset);

    /// <summary>The same for a tuning with more numbers than these.</summary>
    public static T Read<T>(string path, string preset = null) where T : GaitTuning, new()
    {
        int colon = path.LastIndexOf(':');
        if (preset == null && colon > 1 && !File.Exists(path)) { preset = path[(colon + 1)..]; path = path[..colon]; }
        var root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        var presets = root["Presets"]?.AsObject();
        root.Remove("Presets");
        if (preset != null)
        {
            var over = presets?[preset]?.AsObject() ?? throw new KeyNotFoundException($"{path} has no preset {preset}");
            Merge(root, over);
        }
        return root.Deserialize<T>(Options) ?? new T();
    }

    static void Merge(JsonObject into, JsonObject over)
    {
        foreach (var (key, value) in over)
        {
            if (value is JsonObject inner && into[key] is JsonObject target) Merge(target, inner);
            else into[key] = value?.DeepClone();
        }
    }

    /// <summary>The preset names the file holds.</summary>
    public static string[] PresetsIn(string path)
    {
        if (!File.Exists(path)) return [];
        var root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        return root["Presets"] is JsonObject p ? p.Select(kv => kv.Key).ToArray() : [];
    }

    /// <summary>
    /// Writes these numbers into the file: as its own (<paramref name="preset"/> null) or as a preset, only the numbers
    /// that differ from the file's own (the presets already there are kept).
    /// </summary>
    public void Write(string path, string preset = null)
    {
        JsonObject root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject() : new JsonObject();
        var presets = root["Presets"]?.AsObject();
        root.Remove("Presets");
        var mine = JsonSerializer.SerializeToNode(this, GetType(), Options)!.AsObject();
        if (preset == null)
        {
            root = mine;
            if (presets != null) root["Presets"] = presets;
        }
        else
        {
            var own = root.Deserialize(GetType(), Options) ?? new GaitTuning();
            var diff = new JsonObject();
            var ownNode = JsonSerializer.SerializeToNode(own, own.GetType(), Options)!.AsObject();
            foreach (var (key, value) in mine)
            {
                if (Whole(key))
                {
                    var entries = new JsonObject();
                    foreach (var (name, entry) in value!.AsObject())
                        if (!JsonNode.DeepEquals(ownNode[key]?[name], entry)) entries[name] = entry!.DeepClone();
                    if (entries.Count > 0) diff[key] = entries;
                }
                else if (value is JsonObject pose)
                {
                    var part = new JsonObject();
                    foreach (var (k, v) in pose)
                        if (ownNode[key]?[k]?.GetValue<float>() != v!.GetValue<float>()) part[k] = v.DeepClone();
                    if (part.Count > 0) diff[key] = part;
                }
                else if (ownNode[key]?.GetValue<float>() != value!.GetValue<float>()) diff[key] = value.DeepClone();
            }
            root["Presets"] = presets ?? new JsonObject();
            root["Presets"]![preset] = diff;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString(Options));
    }

    /// <summary>A dictionary of a derived tuning whose entries go into a preset whole when anything in them differs (else a preset holds single numbers).</summary>
    protected virtual bool Whole(string key) => false;
}
