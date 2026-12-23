using System.Text.Json;
using System.Text.Json.Nodes;
using CodexEngine.Runtime.Entities;
using Vector4 = System.Numerics.Vector4;

namespace CodexEngine.Timelines;

/// <summary>
/// Reads and writes <see cref="TimelineAsset"/>s. What is left out has its default, and is left out when written with it. A
/// key is <c>[at, value]</c>, <c>[at, value, "Smooth"]</c> or <c>[at, value, [x1, y1, x2, y2]]</c>; a value is a number, a
/// list of numbers, true or false, or an enum's name. A name it does not know is an error.
/// </summary>
public static class TimelineJson
{
    public const string Extension = ".timeline.json";
    static readonly JsonDocumentOptions Loose = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static TimelineAsset Parse(string text, string name = "timeline")
    {
        var asset = new TimelineAsset();
        try
        {
            foreach (var (key, value) in JsonNode.Parse(text, null, Loose).AsObject())
                switch (key)
                {
                    case "Note": asset.Note = value.GetValue<string>(); break;
                    case "Length": asset.Length = Finite(value); break;
                    case "Tracks": foreach (var track in value.AsArray()) asset.Tracks.Add(ReadTrack(track.AsObject())); break;
                    default: throw new InvalidDataException($"no field {key}");
                }
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or FormatException or JsonException or NullReferenceException)
        {
            throw new InvalidDataException($"{name}: {(e is NullReferenceException ? "a null in place of a value" : e.Message)}", e);
        }
        return asset;
    }

    static float Finite(JsonNode node) => node.GetValue<float>() is var f && float.IsFinite(f) ? f : throw new InvalidDataException("a number is not finite");
    static T Named<T>(JsonNode node) where T : struct, Enum =>
        Enum.TryParse<T>(node.GetValue<string>(), out var value) && Enum.IsDefined(value) ? value : throw new InvalidDataException($"no {typeof(T).Name} {node}");

    static TimelineTrack ReadTrack(JsonObject json)
    {
        var track = new TimelineTrack();
        foreach (var (key, value) in json)
            switch (key)
            {
                case "Kind": track.Kind = Named<TimelineTrackKind>(value); break;
                case "Target": track.Target = value.GetValue<string>(); break;
                case "Field": track.Field = value.GetValue<string>(); break;
                case "Absent": track.Absent = value.GetValue<bool>(); break;
                case "Muted": track.Muted = value.GetValue<bool>(); break;
                case "Priority": track.Priority = value.GetValue<int>(); break;
                case "Position": track.Position = ReadKeys(value, 3); break;
                case "Rotation": track.Rotation = ReadKeys(value, 4); break;
                case "Scale": track.Scale = ReadKeys(value, 1); break;
                case "FieldOfView": track.FieldOfView = ReadKeys(value, 1); break;
                case "Keys": track.Keys = ReadKeys(value, 0); break;
                case "Clips": foreach (var clip in value.AsArray()) track.Clips.Add(ReadClip(clip.AsObject())); break;
                default: throw new InvalidDataException($"a track has no field {key}");
            }
        track.Sort();
        return track;
    }

    /// <param name="size">The numbers a value has; 0: any.</param>
    static List<TimelineKey> ReadKeys(JsonNode json, int size)
    {
        var keys = new List<TimelineKey>();
        foreach (var one in json.AsArray())
        {
            var parts = one.AsArray();
            if (parts.Count is < 2 or > 3) throw new InvalidDataException($"a key is [at, value] or [at, value, easing], not {one.ToJsonString()}");
            var key = new TimelineKey { At = Finite(parts[0]), Easing = Easing.Linear };
            int numbers = 1;
            switch (parts[1].GetValueKind())
            {
                case JsonValueKind.True: key.Value.X = 1; key.Text = Yes; break;
                case JsonValueKind.False: key.Text = No; break;
                case JsonValueKind.String: key.Text = parts[1].GetValue<string>(); break;
                case JsonValueKind.Array:
                    var list = parts[1].AsArray();
                    if ((numbers = list.Count) is 0 or > 4) throw new InvalidDataException($"a value has 1 to 4 numbers, not {numbers}");
                    for (int i = 0; i < numbers; i++) key.Value[i] = Finite(list[i]);
                    break;
                default: key.Value.X = Finite(parts[1]); break;
            }
            if (size != 0 && (numbers != size || key.Text != null)) throw new InvalidDataException($"a value of {size} numbers is needed, not {parts[1].ToJsonString()}");
            key.Numbers = key.Text != null ? (byte)0 : (byte)numbers;
            if (key.Text is Yes or No) key.Text = null;
            if (parts.Count == 3)
            {
                if (parts[2] is JsonArray curve)
                {
                    key.Easing = Easing.Curve;
                    for (int i = 0; i < 4; i++) key.Curve[i] = Finite(curve[i]);
                }
                else key.Easing = Named<Easing>(parts[2]);
            }
            keys.Add(key);
        }
        return keys;
    }
    const string Yes = "\u0001true", No = "\u0001false";

    static TimelineClip ReadClip(JsonObject json)
    {
        var clip = new TimelineClip();
        foreach (var (key, value) in json)
            switch (key)
            {
                case "At": clip.At = Finite(value); break;
                case "Length": clip.Length = Finite(value); break;
                case "Name": clip.Name = value.GetValue<string>(); break;
                case "Speaker": clip.Speaker = value.GetValue<string>(); break;
                case "Offset": clip.Offset = Finite(value); break;
                case "Speed": clip.Speed = Finite(value); break;
                case "Loop": clip.Loop = value.GetValue<bool>(); break;
                case "BlendIn": clip.BlendIn = Finite(value); break;
                case "BlendOut": clip.BlendOut = Finite(value); break;
                case "Easing": clip.Easing = Named<Easing>(value); break;
                case "Value": clip.Value = Finite(value); break;
                default: throw new InvalidDataException($"a clip has no field {key}");
            }
        return clip;
    }

    // ---------------------------------------------------------------- writing
    public static string Write(TimelineAsset asset)
    {
        var json = new JsonObject();
        if (asset.Note.Length > 0) json["Note"] = asset.Note;
        if (asset.Length > 0) json["Length"] = Number(asset.Length);
        json["Tracks"] = new JsonArray(asset.Tracks.Select(t => (JsonNode)WriteTrack(t)).ToArray());
        return ComponentJson.Text(json);
    }

    // (to a ten thousandth of a millimetre or a second: what a drag leaves behind it is noise)
    static JsonNode Number(float f)
    {
        float n = (float)Math.Round(f, 7);
        // (no -0)
        return JsonValue.Create(n == 0 ? 0f : n);
    }

    static JsonObject WriteTrack(TimelineTrack track)
    {
        var json = new JsonObject { ["Kind"] = track.Kind.ToString() };
        if (track.Target.Length > 0) json["Target"] = track.Target;
        if (track.Field.Length > 0) json["Field"] = track.Field;
        if (track.Absent) json["Absent"] = true;
        if (track.Muted) json["Muted"] = true;
        if (track.Priority != new TimelineTrack().Priority) json["Priority"] = track.Priority;
        void Keys(string name, List<TimelineKey> keys) { if (keys.Count > 0) json[name] = new JsonArray(keys.Select(k => (JsonNode)WriteKey(in k)).ToArray()); }
        Keys("Position", track.Position); Keys("Rotation", track.Rotation); Keys("Scale", track.Scale); Keys("FieldOfView", track.FieldOfView); Keys("Keys", track.Keys);
        if (track.Clips.Count > 0) json["Clips"] = new JsonArray(track.Clips.Select(c => (JsonNode)WriteClip(c)).ToArray());
        return json;
    }

    static JsonArray WriteKey(in TimelineKey key)
    {
        JsonNode value;
        if (key.Text != null) value = JsonValue.Create(key.Text);
        else if (key.Numbers == 0) value = JsonValue.Create(key.Value.X != 0);
        else if (key.Numbers == 1) value = Number(key.Value.X);
        else
        {
            var list = new JsonArray();
            for (int i = 0; i < key.Numbers; i++) list.Add(Number(key.Value[i]));
            value = list;
        }
        var json = new JsonArray(Number(key.At), value);
        if (key.Easing == Easing.Curve) json.Add(new JsonArray(Number(key.Curve.X), Number(key.Curve.Y), Number(key.Curve.Z), Number(key.Curve.W)));
        else if (key.Easing != Easing.Linear) json.Add(key.Easing.ToString());
        return json;
    }

    static JsonObject WriteClip(TimelineClip clip)
    {
        var plain = new TimelineClip();
        var json = new JsonObject { ["At"] = Number(clip.At) };
        void Put(string name, float value, float usual) { if (value != usual) json[name] = Number(value); }
        Put("Length", clip.Length, 0);
        if (clip.Name.Length > 0) json["Name"] = clip.Name;
        if (clip.Speaker.Length > 0) json["Speaker"] = clip.Speaker;
        Put("Offset", clip.Offset, 0); Put("Speed", clip.Speed, plain.Speed);
        if (clip.Loop) json["Loop"] = true;
        Put("BlendIn", clip.BlendIn, 0); Put("BlendOut", clip.BlendOut, 0);
        if (clip.Easing != plain.Easing) json["Easing"] = clip.Easing.ToString();
        Put("Value", clip.Value, plain.Value);
        return json;
    }
}
