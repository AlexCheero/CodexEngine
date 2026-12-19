using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering;

/// <summary>
/// Reads and writes <see cref="ParticleEffect"/>s. A field left out has its default, and is left out when written with it.
/// A range is <c>[min, max]</c> or one number, a vector <c>[x, y, z]</c>, a colour <c>"#rrggbb"</c> or <c>"#rrggbbaa"</c>,
/// a curve <c>[[at, value], ...]</c> and a gradient <c>[[at, "#rrggbbaa"], ...]</c> in order. A name it does not know is an error.
/// </summary>
public static class ParticleJson
{
    public const string Extension = ".particles.json";
    static readonly FieldInfo[] emitterFields = typeof(ParticleEmitter).GetFields(BindingFlags.Public | BindingFlags.Instance);
    static readonly FieldInfo[] previewFields = typeof(ParticlePreview).GetFields(BindingFlags.Public | BindingFlags.Instance);

    public static ParticleEffect Parse(string text, string name = "effect")
    {
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var effect = new ParticleEffect();
        try
        {
            foreach (var part in document.RootElement.EnumerateObject())
                switch (part.Name)
                {
                    case "Note": effect.Note = part.Value.GetString() ?? ""; break;
                    case "Cpu": effect.Cpu = part.Value.GetBoolean(); break;
                    case "Preview": Read(effect.Preview, previewFields, part.Value); break;
                    case "Emitters":
                        foreach (var one in part.Value.EnumerateArray())
                        {
                            var emitter = new ParticleEmitter();
                            Read(emitter, emitterFields, one);
                            effect.Emitters.Add(emitter);
                        }
                        break;
                    default: throw new InvalidDataException($"no field {part.Name}");
                }
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            throw new InvalidDataException($"{name}: {e.Message}", e);
        }
        return effect;
    }

    public static string Write(ParticleEffect effect)
    {
        var parts = new List<string>();
        if (effect.Note.Length > 0) parts.Add("  \"Note\": " + JsonSerializer.Serialize(effect.Note, Plain));
        if (effect.Cpu) parts.Add("  \"Cpu\": true");
        var emitters = effect.Emitters.Select(e => Object(e, new ParticleEmitter(), emitterFields, "      ", "Name"));
        parts.Add("  \"Emitters\": [" + (effect.Emitters.Count == 0 ? "" : "\n    " + string.Join(",\n    ", emitters) + "\n  ") + "]");
        var preview = Object(effect.Preview, new ParticlePreview(), previewFields, "    ");
        if (preview != "{}") parts.Add("  \"Preview\": " + preview);
        return "{\n" + string.Join(",\n", parts) + "\n}\n";
    }
    static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A copy that shares nothing with the first.</summary>
    public static ParticleEmitter Copy(ParticleEmitter from)
    {
        var copy = new ParticleEmitter();
        foreach (var f in emitterFields) f.SetValue(copy, f.GetValue(from));
        copy.SizeOverLife = new(from.SizeOverLife); copy.ColorOverLife = new(from.ColorOverLife);
        return copy;
    }

    static string Object(object of, object plain, FieldInfo[] fields, string indent, string always = null)
    {
        var lines = new List<string>();
        foreach (var f in fields)
        {
            string now = Text(f.GetValue(of));
            if (f.Name == always || now != Text(f.GetValue(plain))) lines.Add($"{indent}\"{f.Name}\": {now}");
        }
        return lines.Count == 0 ? "{}" : "{\n" + string.Join(",\n", lines) + "\n" + indent[2..] + "}";
    }

    static string Number(float v) => MathF.Round(v, 5).ToString("0.#####", CultureInfo.InvariantCulture);

    public static string Hex(Color c) => c.A == 255 ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : $"#{c.R:x2}{c.G:x2}{c.B:x2}{c.A:x2}";

    /// <summary>A colour as written, or null when it is none.</summary>
    public static Color? ColorOf(string hex)
    {
        hex = hex?.Trim().TrimStart('#');
        if (hex == null || hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return null;
        if (hex.Length == 6) v = v << 8 | 255;
        return new Color((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    /// <summary>A field's value as it is written.</summary>
    public static string Text(object value) => value switch
    {
        string s => JsonSerializer.Serialize(s, Plain),
        bool b => b ? "true" : "false",
        float f => Number(f),
        ParticleRange r => r.Min == r.Max ? Number(r.Min) : $"[{Number(r.Min)}, {Number(r.Max)}]",
        Vector3 v => $"[{Number(v.X)}, {Number(v.Y)}, {Number(v.Z)}]",
        Color c => $"\"{Hex(c)}\"",
        Enum e => $"\"{e}\"",
        List<ParticleSizeKey> keys => "[" + string.Join(", ", keys.Select(k => $"[{Number(k.At)}, {Number(k.Value)}]")) + "]",
        List<ParticleColorKey> keys => "[" + string.Join(", ", keys.Select(k => $"[{Number(k.At)}, \"{Hex(k.Color)}\"]")) + "]",
        _ => throw new InvalidOperationException($"cannot write a {value?.GetType().Name}"),
    };

    static void Read(object into, FieldInfo[] fields, JsonElement from)
    {
        foreach (var part in from.EnumerateObject())
        {
            var field = Array.Find(fields, f => f.Name == part.Name) ?? throw new InvalidDataException($"no field {part.Name}");
            try { field.SetValue(into, Value(field.FieldType, part.Value)); }
            catch (Exception e) when (e is InvalidOperationException or FormatException or IndexOutOfRangeException or ArgumentException)
            { throw new InvalidDataException($"{part.Name}: {e.Message}", e); }
        }
    }

    static Color ReadColor(JsonElement v) => ColorOf(v.GetString()) ?? throw new FormatException($"no colour {v}");

    static object Value(Type type, JsonElement v)
    {
        if (type == typeof(string)) return v.GetString() ?? "";
        if (type == typeof(bool)) return v.GetBoolean();
        if (type == typeof(float)) return v.GetSingle();
        if (type == typeof(ParticleRange)) return v.ValueKind == JsonValueKind.Number ? new ParticleRange(v.GetSingle()) : new ParticleRange(v[0].GetSingle(), v[1].GetSingle());
        if (type == typeof(Vector3)) return new Vector3(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        if (type == typeof(Color)) return ReadColor(v);
        if (type.IsEnum) return Enum.Parse(type, v.GetString() ?? "");
        if (type == typeof(List<ParticleSizeKey>)) return v.EnumerateArray().Select(k => new ParticleSizeKey { At = k[0].GetSingle(), Value = k[1].GetSingle() }).OrderBy(k => k.At).ToList();
        if (type == typeof(List<ParticleColorKey>)) return v.EnumerateArray().Select(k => new ParticleColorKey { At = k[0].GetSingle(), Color = ReadColor(k[1]) }).OrderBy(k => k.At).ToList();
        throw new InvalidOperationException($"cannot read a {type.Name}");
    }
}
