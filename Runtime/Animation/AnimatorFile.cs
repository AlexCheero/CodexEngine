using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Vector3 = System.Numerics.Vector3;

public enum ParameterKind : byte { Float, Int, Bool, Trigger }
public enum MotionKind : byte
{
    /// <summary>One clip, or none: nothing is played and the layer lets what is under it show.</summary>
    Clip,
    /// <summary>Between the two neighbours of a number.</summary>
    Blend1D,
    /// <summary>Between the children around a point, by how far along each other they are (speeds of one kind of move, aim offsets).</summary>
    Blend2D,
    /// <summary>The same by direction and length, for moves in every direction about a standing still at the middle.</summary>
    Directional2D,
    /// <summary>Each child by its own parameter.</summary>
    Direct,
}
public enum LayerBlend : byte { Override, Additive }
/// <summary>What may cut a transition short: the ones out of the state it leaves, the one it goes to, both, or nothing.</summary>
public enum Interruption : byte { None, Source, Destination, Either }
public enum TestKind : byte { True, False, Greater, Less, Equal, NotEqual }

public sealed class AnimatorParameter { public string Name = ""; public ParameterKind Kind; public float Value; }
public sealed class AnimatorBranch { public string Bone = ""; public float Weight = 1; }
/// <summary>The bones a layer moves: branches of the skeleton with a weight each, a later one within an earlier one's taking its place.</summary>
public sealed class AnimatorMask { public string Name = ""; public List<AnimatorBranch> Branches = new(); }

public sealed class AnimatorMotion
{
    public MotionKind Kind;
    public string Clip = "";
    /// <summary>The parameters a blend is taken at.</summary>
    public string X = "", Y = "";
    public List<AnimatorChild> Children = new();
}
public sealed class AnimatorChild
{
    /// <summary>Where the child stands: X alone in a <see cref="MotionKind.Blend1D"/>.</summary>
    public Vector2 At;
    public float Speed = 1;
    /// <summary>In a <see cref="MotionKind.Direct"/> blend: its weight.</summary>
    public string Parameter = "";
    public AnimatorMotion Motion = new();
}
public sealed class AnimatorStateData
{
    public string Name = "";
    public AnimatorMotion Motion = new();
    public float Speed = 1;
    /// <summary>A parameter the speed is multiplied by.</summary>
    public string SpeedParameter = "";
    /// <summary>Where the editor draws it.</summary>
    public Vector2 At;
}
public sealed class AnimatorTest { public string Parameter = ""; public TestKind Is; public float Value; }
public sealed class AnimatorTransition
{
    /// <summary>The state it leaves, or <c>*</c>: any.</summary>
    public string From = "";
    public string To = "";
    /// <summary>Seconds the two are blended over.</summary>
    public float Duration = .2f;
    /// <summary>Taken only as the state passes this share of itself (1: its end; a looping state passes it every time round). Below 0: at any time.</summary>
    public float ExitTime = -1;
    /// <summary>The share of the new state it starts at.</summary>
    public float Offset;
    public Interruption Interrupt;
    /// <summary>All must hold.</summary>
    public List<AnimatorTest> When = new();
}
public sealed class AnimatorLayer
{
    public string Name = "";
    public string Mask = "";
    public LayerBlend Blend;
    public float Weight = 1;
    /// <summary>A parameter the weight is multiplied by.</summary>
    public string WeightParameter = "";
    /// <summary>The state it starts in; empty: the first.</summary>
    public string Default = "";
    public List<AnimatorStateData> States = new();
    public List<AnimatorTransition> Transitions = new();
}
/// <summary>Two bones and an end that an <see cref="AnimatorIk"/> goal moves (an arm, a leg).</summary>
public sealed class AnimatorLimb
{
    public string Name = "", Upper = "", Lower = "", End = "";
    /// <summary>The way the joint bends, in model space, when the goal gives none; zero: as the animation has it.</summary>
    public Vector3 Pole;
}
public sealed class AnimatorLookBone { public string Bone = ""; public float Share = 1; }
/// <summary>The bones that turn to look at a point, from the lowest up, each its share of what is left.</summary>
public sealed class AnimatorLook
{
    public List<AnimatorLookBone> Bones = new();
    /// <summary>Which way the last bone looks in the rest pose, in model space.</summary>
    public Vector3 Forward = new(0, 0, -1);
    /// <summary>Degrees the look may leave the animation's.</summary>
    public float Limit = 80;
}

/// <summary>A state machine over a skeleton's clips as its file (<c>*.animator.json</c>) has it; <see cref="AnimatorProgram"/> is what runs.</summary>
public sealed class AnimatorFile
{
    public const string Extension = ".animator.json";

    public string Note = "";
    /// <summary>The <see cref="AnimationSet"/> its clips are in: its file without the ending, from the library's folder.</summary>
    public string Set = "";
    public List<AnimatorParameter> Parameters = new();
    public List<AnimatorMask> Masks = new();
    public List<AnimatorLayer> Layers = new();
    public List<AnimatorLimb> Limbs = new();
    public AnimatorLook Look;

    public static AnimatorFile Parse(string text, string name = "animator")
    {
        try { return JsonSerializer.Deserialize<AnimatorFile>(text, Format) ?? throw new InvalidDataException("empty"); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or InvalidDataException) { throw new InvalidDataException($"{name}: {e.Message}", e); }
    }
    public static AnimatorFile Load(string path) => Parse(File.ReadAllText(path), path);
    /// <summary>The file's text; what has its default is left out.</summary>
    public string ToText() => ComponentJson.Text(JsonSerializer.SerializeToNode(this, Format));
    public void Save(string path) => PrefabFile.SaveText(path, ToText());

    internal static readonly JsonSerializerOptions Format = new()
    {
        IncludeFields = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(), new Vector2Json(), new Vector3Json() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { LeaveOutDefaults } },
    };

    static void LeaveOutDefaults(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object || type.CreateObject == null) return;
        var fresh = type.CreateObject();
        foreach (var p in type.Properties)
        {
            var usual = p.Get?.Invoke(fresh);
            p.ShouldSerialize = (_, value) => value is ICollection list && usual != null ? list.Count > 0 : !Equals(value, usual);
        }
    }

    sealed class Vector2Json : JsonConverter<Vector2>
    {
        public override Vector2 Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o) => Numbers(ref r, 2) is var v ? new(v[0], v[1]) : default;
        public override void Write(Utf8JsonWriter w, Vector2 v, JsonSerializerOptions o) { w.WriteStartArray(); w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y); w.WriteEndArray(); }
    }
    sealed class Vector3Json : JsonConverter<Vector3>
    {
        public override Vector3 Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o) => Numbers(ref r, 3) is var v ? new(v[0], v[1], v[2]) : default;
        public override void Write(Utf8JsonWriter w, Vector3 v, JsonSerializerOptions o) { w.WriteStartArray(); w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y); w.WriteNumberValue(v.Z); w.WriteEndArray(); }
    }
    static float[] Numbers(ref Utf8JsonReader r, int count)
    {
        var v = new float[count];
        if (r.TokenType == JsonTokenType.Number) { v[0] = r.GetSingle(); return v; }
        if (r.TokenType != JsonTokenType.StartArray) throw new JsonException($"{count} numbers are wanted");
        for (int i = 0; r.Read() && r.TokenType != JsonTokenType.EndArray; i++) if (i < count) v[i] = r.GetSingle(); else throw new JsonException($"more than {count} numbers");
        return v;
    }
}
