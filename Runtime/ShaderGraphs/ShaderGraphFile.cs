using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.ShaderGraphs;

using Vector2 = System.Numerics.Vector2;

/// <summary>What goes along a link of a graph.</summary>
public enum GraphType
{
    Float, Float2, Float3, Float4,
    /// <summary>Linear, with alpha: a <see cref="Float4"/> that an editor shows as a colour.</summary>
    Color,
    Texture,
    /// <summary>Of a node's port: a number of as many parts as the widest that comes to the node's ports of this type.</summary>
    Any
}

public enum ShaderGraphKind
{
    /// <summary>It ends in one <c>Output</c> and becomes a material's effect.</summary>
    Material,
    /// <summary>A node for other graphs: its parameters are that node's inputs, its <c>Result</c>s the outputs.</summary>
    Subgraph
}

/// <summary>What a node's input is given: another node's output, or numbers. In the file <c>"12.Value"</c>, a number, or 2 to 4 numbers in brackets.</summary>
[JsonConverter(typeof(Json))]
public readonly record struct GraphInput(int Node, string Port, Vector4 Numbers, int Count)
{
    public static GraphInput From(int node, string port) => new(node, port, default, 0);
    public static GraphInput Of(float x) => new(0, null, new(x, 0, 0, 0), 1);
    public static GraphInput Of(Vector4 v, int count) => new(0, null, v, count);
    public bool Linked => Port != null;

    internal sealed class Json : JsonConverter<GraphInput>
    {
        public override GraphInput Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o)
        {
            if (r.TokenType == JsonTokenType.String)
            {
                string link = r.GetString();
                int dot = link.IndexOf('.');
                if (dot > 0 && dot < link.Length - 1 && int.TryParse(link.AsSpan(0, dot), out int node)) return From(node, link[(dot + 1)..]);
                throw new JsonException($"\"{link}\" is no link: a node's number, a dot and its output (\"12.Value\") expected");
            }
            if (r.TokenType is not (JsonTokenType.Number or JsonTokenType.StartArray)) throw new JsonException("an input is a number, 2 to 4 numbers in brackets or a link (\"12.Value\")");
            var value = JsonSerializer.Deserialize<MaterialValue>(ref r, o);
            return Of(value.Numbers, value.Count);
        }

        public override void Write(Utf8JsonWriter w, GraphInput v, JsonSerializerOptions o)
        {
            if (v.Linked) w.WriteStringValue($"{v.Node}.{v.Port}");
            else JsonSerializer.Serialize(w, new MaterialValue(v.Numbers, v.Count, null), o);
        }
    }
}

/// <summary>An input of a <c>Custom</c> node.</summary>
public sealed class GraphPortData
{
    public string Name { get; set; } = "";
    public GraphType Type { get; set; }
}

public sealed class GraphNode
{
    /// <summary>Its number, from 1; links name it.</summary>
    public int Id { get; set; }
    /// <summary>One of <see cref="ShaderGraphNodes.All"/>.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Where it stands in the editor.</summary>
    public Vector2 At { get; set; }
    /// <summary>What its inputs are given, by their names. One left out has the port's own default.</summary>
    public SortedDictionary<string, GraphInput> Inputs { get => inputs; set => inputs = new(value, StringComparer.Ordinal); }
    /// <summary>What it is told besides, by the names its kind has; one left out is the first of the choices.</summary>
    public SortedDictionary<string, string> Settings { get => settings; set => settings = new(value, StringComparer.Ordinal); }
    /// <summary>The inputs of a <c>Custom</c> node.</summary>
    public List<GraphPortData> Ports { get; set; } = [];
    /// <summary>The colours of a <c>Ramp</c>: where, 0 to 1, then red, green and blue, linear.</summary>
    public List<Vector4> Stops { get; set; } = [];

    // (in the order of the letters whatever the language, so that a graph has one text)
    SortedDictionary<string, GraphInput> inputs = new(StringComparer.Ordinal);
    SortedDictionary<string, string> settings = new(StringComparer.Ordinal);

    /// <summary>A setting, or what it is when it is left out.</summary>
    public string Setting(string name) => Settings.GetValueOrDefault(name) ?? (ShaderGraphNodes.Find(Kind) is { } kind ? Array.Find(kind.Settings, s => s.Name == name)?.Default : null) ?? "";
}

/// <summary>What a material may set of the effect. In a subgraph: an input of the node it becomes.</summary>
public sealed class GraphParameter
{
    /// <summary>Its name in the effect and among <see cref="MaterialFile.Parameters"/>.</summary>
    public string Name { get; set; } = "";
    public GraphType Type { get; set; }
    /// <summary>Numbers, or a texture's file from the content folder.</summary>
    public MaterialValue Default { get; set; } = MaterialValue.Of(0);
    /// <summary>What an editor lets it be set to.</summary>
    public float? Min { get; set; }
    public float? Max { get; set; }
    public string Tooltip { get; set; }
    /// <summary>Of a texture: Linear, Point or Anisotropic; Wrap, Clamp or Mirror.</summary>
    public string Filter { get; set; }
    public string Address { get; set; }

    /// <summary>The default as its type has it: one number for several is that for each, a colour of three is opaque.</summary>
    [JsonIgnore]
    public Vector4 Numbers => Default.IsTexture ? default
        : Default.Count <= 1 && Type != GraphType.Float ? Type == GraphType.Color ? new(Default.Numbers.X, Default.Numbers.X, Default.Numbers.X, 1) : new(Default.Numbers.X)
        : Type == GraphType.Color && Default.Count == 3 ? Default.Numbers with { W = 1 } : Default.Numbers;
}

/// <summary>A titled frame in the editor; what stands in it goes along when it is moved.</summary>
public sealed class GraphComment
{
    public Vector2 At { get; set; }
    public Vector2 Size { get; set; } = new(400, 240);
    public string Text { get; set; } = "";
}

/// <summary>
/// A surface put together of nodes (<c>name.shadergraph.json</c>, Docs/ShaderGraph.md). <see cref="ShaderGraphWriter"/> makes the
/// Slang source of a material's own effect of it.
/// </summary>
public sealed partial class ShaderGraphFile
{
    public const string Extension = ".shadergraph.json";
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public ShaderGraphKind Kind { get; set; }
    /// <summary>Makes the second effect too, for meshes with bones (<c>name.skinned.cfx</c>).</summary>
    public bool Skinned { get; set; }
    /// <summary>What it is for; of a subgraph: what the add menu says of it.</summary>
    public string Tooltip { get; set; }
    public List<GraphParameter> Parameters { get; set; } = [];
    public List<GraphNode> Nodes { get; set; } = [];
    public List<GraphComment> Comments { get; set; } = [];

    public GraphNode Node(int id) => Nodes.Find(n => n.Id == id);
    public GraphParameter Parameter(string name) => Parameters.Find(p => p.Name == name);
    public int FreeId() { int most = 0; foreach (var n in Nodes) most = Math.Max(most, n.Id); return most + 1; }

    /// <summary>A graph to begin with: the one node it needs.</summary>
    public static ShaderGraphFile New(ShaderGraphKind kind)
    {
        var file = new ShaderGraphFile { Kind = kind };
        file.Nodes.Add(kind == ShaderGraphKind.Material ? new() { Id = 1, Kind = "Output", At = new(600, 100) }
            : new() { Id = 1, Kind = "Result", At = new(600, 100), Settings = { ["Name"] = "Value", ["Type"] = nameof(GraphType.Float) } });
        return file;
    }

    /// <summary>Whether a node's outcome depends on another: a link from it to that one would close a circle.</summary>
    public bool Needs(int node, int other)
    {
        var seen = new HashSet<int>(); var left = new Stack<int>();
        left.Push(node);
        while (left.TryPop(out int at))
        {
            if (at == other) return true;
            if (!seen.Add(at) || Node(at) is not { } its) continue;
            foreach (var input in its.Inputs.Values) if (input.Linked) left.Push(input.Node);
        }
        return false;
    }

    // ---------------------------------------------------------------- reading and writing
    public static ShaderGraphFile Load(string path)
    {
        try { return Parse(File.ReadAllText(path)); }
        catch (InvalidDataException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    /// <summary>A graph by its text. A kind of node, an input, a setting or a field that there is not is an <see cref="InvalidDataException"/> that names it.</summary>
    public static ShaderGraphFile Parse(string text)
    {
        // (the version first: a newer file's other fields would be the complaint)
        try
        {
            if (JsonNode.Parse(text, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is not JsonObject fields) throw new InvalidDataException("a graph is an object in braces");
            if (fields["Version"] is JsonValue v && v.TryGetValue(out int version) && version is < 1 or > CurrentVersion) throw new InvalidDataException($"a graph of version {version}; this reads up to {CurrentVersion}");
        }
        catch (JsonException e) { throw new InvalidDataException(e.Message, e); }
        var file = AssetJson.Parse<ShaderGraphFile>(text);
        file.Check();
        return file;
    }

    public string ToText()
    {
        Nodes.Sort((a, b) => a.Id.CompareTo(b.Id));
        var fields = (JsonObject)JsonSerializer.SerializeToNode(this, AssetJson.Options);
        Tidy(fields, nameof(Skinned)); Tidy(fields, nameof(Parameters)); Tidy(fields, nameof(Comments));
        foreach (var node in fields[nameof(Nodes)].AsArray())
            foreach (string name in new[] { nameof(GraphNode.Inputs), nameof(GraphNode.Settings), nameof(GraphNode.Ports), nameof(GraphNode.Stops) }) Tidy(node.AsObject(), name);
        return ComponentJson.Text(fields);

        static void Tidy(JsonObject of, string name)
        {
            if (of[name] is JsonArray { Count: 0 } or JsonObject { Count: 0 } || of[name] is JsonValue v && v.TryGetValue(out bool on) && !on) of.Remove(name);
        }
    }

    public void Save(string path) => PrefabFile.SaveText(path, ToText());

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*$")] private static partial Regex Word();
    /// <summary>A name the shader can have: letters, digits and _, beginning with a letter.</summary>
    public static bool IsName(string name) => name != null && Word().IsMatch(name);

    /// <summary>What Slang or the generated code has by that name already.</summary>
    static readonly HashSet<string> taken = new(StringComparer.Ordinal)
    {
        "p", "s", "float", "float2", "float3", "float4", "int", "uint", "bool", "half", "double", "void", "if", "else", "for", "while", "do", "switch", "case", "default", "break", "continue", "return", "discard",
        "struct", "class", "enum", "interface", "extension", "static", "const", "in", "out", "inout", "uniform", "true", "false", "this", "This", "let", "var", "func", "typealias", "namespace", "using", "import",
        "vector", "matrix", "texture", "sampler", "Texture2D", "Sampler2D", "Seconds", "EyePosition", "ViewProjection", "World", "Palette", "Tint", "InstanceBase",
    };
    public static bool IsTaken(string name) => taken.Contains(name) || name.Length > 1 && name[0] == 'v' && name.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

    static InvalidDataException Wrong(string what) => new(what);

    /// <summary>Throws an <see cref="InvalidDataException"/> for what is wrong whatever other files say; the rest <see cref="ShaderGraphWriter"/> finds.</summary>
    public void Check()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in Parameters)
        {
            if (!IsName(p.Name) || IsTaken(p.Name)) throw Wrong($"a parameter cannot be named \"{p.Name}\": letters, digits and _, beginning with a letter, and no word of the shader's own");
            if (!names.Add(p.Name)) throw Wrong($"two parameters are named {p.Name}");
            if (p.Type == GraphType.Any) throw Wrong($"parameter {p.Name}: Any is no type for it");
            if ((p.Type == GraphType.Texture) != p.Default.IsTexture && !(p.Type == GraphType.Texture && p.Default == MaterialValue.Of(0)))
                throw Wrong($"parameter {p.Name}: its default is {(p.Default.IsTexture ? "a texture's file" : "numbers")} and its type {p.Type}");
            if (p.Type != GraphType.Texture && p.Default.Count > 1 && p.Default.Count != ShaderGraphNodes.Width(p.Type) && !(p.Type == GraphType.Color && p.Default.Count == 3))
                throw Wrong($"parameter {p.Name}: a default of {p.Default.Count} numbers for a {p.Type}");
            if (p.Filter is not (null or "Linear" or "Point" or "Anisotropic")) throw Wrong($"parameter {p.Name}: Filter is Linear, Point or Anisotropic, not {p.Filter}");
            if (p.Address is not (null or "Wrap" or "Clamp" or "Mirror")) throw Wrong($"parameter {p.Name}: Address is Wrap, Clamp or Mirror, not {p.Address}");
        }
        var ids = new HashSet<int>();
        foreach (var node in Nodes) if (node.Id < 1 || !ids.Add(node.Id)) throw Wrong(node.Id < 1 ? $"a node ({node.Kind}) with the number {node.Id}: they begin at 1" : $"two nodes have the number {node.Id}");
        foreach (var node in Nodes)
        {
            string its = $"node {node.Id} ({node.Kind})";
            if (ShaderGraphNodes.Find(node.Kind) is not { } kind) throw Wrong($"node {node.Id}: there is no kind of node named \"{node.Kind}\"{Near(node.Kind, ShaderGraphNodes.All.Select(k => k.Name))}");
            foreach (var (name, value) in node.Settings)
            {
                if (Array.Find(kind.Settings, s => s.Name == name) is not { } setting) throw Wrong($"{its} has no setting {name}{Near(name, kind.Settings.Select(s => s.Name))}");
                if (setting.Choices is { } choices && Array.IndexOf(choices, value) < 0) throw Wrong($"{its}: {name} is one of {string.Join(", ", choices)}, not \"{value}\"");
            }
            if (node.Ports.Count > 0 && kind.Special != GraphSpecial.Custom) throw Wrong($"{its}: only a Custom node has Ports of its own");
            if (node.Stops.Count > 0 && kind.Special != GraphSpecial.Ramp) throw Wrong($"{its}: only a Ramp has Stops");
            var ports = new HashSet<string>(StringComparer.Ordinal);
            foreach (var port in node.Ports)
                if (!IsName(port.Name) || IsTaken(port.Name) || !ports.Add(port.Name) || port.Type == GraphType.Any) throw Wrong($"{its}: \"{port.Name}\" of type {port.Type} cannot be an input");
            foreach (var (name, input) in node.Inputs)
            {
                // (a subgraph's are known when it is read)
                if (kind.Special == GraphSpecial.Custom ? !ports.Contains(name) : kind.Special != GraphSpecial.Subgraph && !Array.Exists(kind.In, p => p.Name == name))
                    throw Wrong($"{its} has no input {name}{Near(name, kind.In.Select(p => p.Name))}");
                if (!input.Linked) continue;
                if (Node(input.Node) is not { } from) throw Wrong($"{its}: {name} is linked to node {input.Node}, which there is not");
                if (ShaderGraphNodes.Find(from.Kind) is { } source && source.Special != GraphSpecial.Subgraph && !Array.Exists(source.Out, p => p.Name == input.Port))
                    throw Wrong($"{its}: {name} is linked to node {from.Id} ({from.Kind}), which has no output {input.Port}{Near(input.Port, source.Out.Select(p => p.Name))}");
            }
        }
    }

    /// <summary>What was probably meant, or all there is when that is little.</summary>
    static string Near(string wrong, IEnumerable<string> right)
    {
        var all = right.ToArray();
        if (Array.Find(all, r => r.Equals(wrong, StringComparison.OrdinalIgnoreCase)) is { } same) return $"; it is {same}";
        return all.Length is > 0 and <= 12 ? $"; there are {string.Join(", ", all)}" : "";
    }
}
