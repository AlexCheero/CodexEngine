using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Content;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Quaternion = System.Numerics.Quaternion;

/// <summary>
/// How asset files are written as JSON: vectors as arrays, enums by name, what is null left out, short things on one line. A field
/// a file has and the type has not is an error, so a misspelt one is not read past.
/// </summary>
public static class AssetJson
{
    public static readonly JsonSerializerOptions Options = Make();

    static JsonSerializerOptions Make()
    {
        var options = new JsonSerializerOptions
        {
            ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        options.Converters.Add(new Vector2Json()); options.Converters.Add(new Vector3Json()); options.Converters.Add(new Vector4Json()); options.Converters.Add(new QuaternionJson());
        return options;
    }

    public static string Write<T>(T value) => ComponentJson.Text(JsonSerializer.SerializeToNode(value, Options));

    /// <summary>Reads a file, or throws an <see cref="InvalidDataException"/> that names it.</summary>
    public static T Load<T>(string path)
    {
        try { return Parse<T>(File.ReadAllText(path)); }
        catch (InvalidDataException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    public static T Parse<T>(string text)
    {
        try { return JsonSerializer.Deserialize<T>(text, Options) ?? throw new InvalidDataException("the file is empty"); }
        catch (JsonException e) { throw new InvalidDataException(e.Message, e); }
    }

    static void Numbers(ref Utf8JsonReader reader, scoped Span<float> to)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException($"{to.Length} numbers in brackets expected");
        for (int i = 0; i < to.Length; i++)
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.Number) throw new JsonException($"{to.Length} numbers in brackets expected");
            to[i] = reader.GetSingle();
        }
        if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray) throw new JsonException($"{to.Length} numbers in brackets expected");
    }

    static void Numbers(Utf8JsonWriter writer, params ReadOnlySpan<float> values)
    {
        writer.WriteStartArray();
        foreach (float v in values) writer.WriteNumberValue(float.IsFinite(v) ? v : 0);
        writer.WriteEndArray();
    }

    sealed class Vector2Json : JsonConverter<Vector2>
    {
        public override Vector2 Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o) { Span<float> v = stackalloc float[2]; Numbers(ref r, v); return new(v[0], v[1]); }
        public override void Write(Utf8JsonWriter w, Vector2 v, JsonSerializerOptions o) => Numbers(w, v.X, v.Y);
    }
    sealed class Vector3Json : JsonConverter<Vector3>
    {
        public override Vector3 Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o) { Span<float> v = stackalloc float[3]; Numbers(ref r, v); return new(v[0], v[1], v[2]); }
        public override void Write(Utf8JsonWriter w, Vector3 v, JsonSerializerOptions o) => Numbers(w, v.X, v.Y, v.Z);
    }
    sealed class Vector4Json : JsonConverter<Vector4>
    {
        public override Vector4 Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o) { Span<float> v = stackalloc float[4]; Numbers(ref r, v); return new(v[0], v[1], v[2], v[3]); }
        public override void Write(Utf8JsonWriter w, Vector4 v, JsonSerializerOptions o) => Numbers(w, v.X, v.Y, v.Z, v.W);
    }
    sealed class QuaternionJson : JsonConverter<Quaternion>
    {
        public override Quaternion Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o) { Span<float> v = stackalloc float[4]; Numbers(ref r, v); return new(v[0], v[1], v[2], v[3]); }
        public override void Write(Utf8JsonWriter w, Quaternion v, JsonSerializerOptions o) => Numbers(w, v.X, v.Y, v.Z, v.W);
    }
}
