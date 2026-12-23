using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using CodexEngine.Runtime.Content;

namespace CodexEngine.Runtime.ShaderGraphs;

/// <summary>Something wrong with a graph, and where.</summary>
/// <param name="Node">The node's number; <c>12/3</c>: node 3 of the graph that node 12 is; empty: the graph as a whole; <c>@Speed</c>: that parameter.</param>
public readonly record struct GraphProblem(string Node, string Message)
{
    /// <summary>The number of the node of this graph it is in or at, or 0.</summary>
    public int Id => int.TryParse(Node.AsSpan(0, Node.IndexOf('/') is >= 0 and var i ? i : Node.Length), out int id) ? id : 0;
    public override string ToString() => Node.Length == 0 ? Message : Node[0] == '@' ? $"parameter {Node[1..]}: {Message}" : $"node {Node}: {Message}";
}

/// <summary>A graph made into Slang by <see cref="ShaderGraphWriter"/>.</summary>
public sealed partial class GeneratedShader
{
    /// <summary>The effect's source; null when there are <see cref="Problems"/>.</summary>
    public string Text { get; internal set; }
    /// <summary>The same without the parameters' defaults: two graphs of one shape differ in what their material says, and need no other effect.</summary>
    public string Shape { get; internal set; }
    public List<GraphProblem> Problems { get; } = [];
    /// <summary>The parameters the surface uses: those the effect has.</summary>
    public List<GraphParameter> Parameters { get; } = [];
    /// <summary>What a material made for it has as its Alpha.</summary>
    public MaterialAlpha Alpha { get; internal set; }
    /// <summary>The graphs used as nodes, those within them too, from the content folder.</summary>
    public SortedSet<string> Subgraphs { get; } = new(StringComparer.Ordinal);
    internal string[] Nodes = [];

    /// <summary>What a line of the source, counted from 1, was written for, as <see cref="GraphProblem.Node"/> has it; empty: the frame around the graph.</summary>
    public string NodeAt(int line) => line >= 1 && line <= Nodes.Length ? Nodes[line - 1] ?? "" : "";

    [GeneratedRegex(@"^(?:fatal )?error(?:\[(?<code>\w+)\])?: (?<what>[^\r\n]+)\r?\n\s*--> (?<file>[^\r\n]+?):(?<line>\d+):\d+(?<rest>(?:\r?\n(?!\s*\r?$|--'|error|warning)[^\r\n]*)*)", RegexOptions.Multiline)] private static partial Regex Error();
    [GeneratedRegex(@"\^+ (?<more>[^\r\n]+)")] private static partial Regex Detail();

    /// <summary>What the compiler says is wrong, put at the nodes its lines were written for.</summary>
    /// <param name="said">All it wrote.</param>
    /// <param name="source">The name the source was compiled by.</param>
    public List<GraphProblem> ReadErrors(string said, string source)
    {
        var found = new List<GraphProblem>();
        foreach (Match m in Error().Matches(said))
        {
            string file = Path.GetFileName(m.Groups["file"].Value.Replace('\\', '/')), message = m.Groups["what"].Value.Trim();
            if (Detail().Match(m.Groups["rest"].Value) is { Success: true } more) message = more.Groups["more"].Value.Trim() is var detail && detail.StartsWith(message, StringComparison.Ordinal) ? detail : $"{message}: {detail}";
            int line = int.Parse(m.Groups["line"].Value, CultureInfo.InvariantCulture);
            bool mine = file.Equals(Path.GetFileName(source), StringComparison.OrdinalIgnoreCase);
            string node = mine ? NodeAt(line) : "";
            var problem = new GraphProblem(node, node.Length > 0 ? message : $"{message} ({file}, line {line})");
            if (!found.Contains(problem)) found.Add(problem);
        }
        // (one name taken twice is a mistake wherever the engine's own files say it: those lines help nobody)
        if (found.Exists(f => f.Node.Length > 0)) found.RemoveAll(f => f.Node.Length == 0);
        if (found.Count == 0) found.Add(new("", said.Trim() is { Length: > 0 } all ? all : "the compiler failed and said nothing"));
        return found;
    }

    /// <summary>A material with this effect and all its parameters, as the graph has them.</summary>
    /// <param name="shader">The compiled effect, from the content folder.</param>
    public MaterialFile MakeMaterial(string name, string shader)
    {
        var made = new MaterialFile { Name = name, Shader = shader, Alpha = Alpha };
        foreach (var p in Parameters)
        {
            if (p.Type == GraphType.Texture && !(p.Default.Texture?.Length > 0)) continue;
            (made.Parameters ??= new(StringComparer.Ordinal))[p.Name] = p.Type == GraphType.Texture ? p.Default : new MaterialValue(p.Numbers, ShaderGraphNodes.Width(p.Type), null);
        }
        return made;
    }
}

/// <summary>
/// Makes the Slang source of a material's own effect of a graph, by the contract at the top of Rendering/Shaders/MaterialPasses.inc.slang:
/// only what the <c>Output</c> asks for, what is asked for twice worked out once, and the same graph always as the same text.
/// </summary>
public sealed partial class ShaderGraphWriter
{
    /// <summary>The effect's own textures: bindings 24 to 31 (MaterialPasses.inc.slang).</summary>
    const int FirstTexture = 24, MostTextures = 8;

    readonly record struct Value(string Code, GraphType Type);
    /// <summary>What an input is given before it is of a type: code, or numbers.</summary>
    readonly record struct Raw(Value Made, Vector4 Numbers, int Count) { public GraphType Type => Count > 0 ? (GraphType)(Count - 1) : Made.Type; }

    /// <summary>A graph, or one used as a node of another.</summary>
    sealed class Scope
    {
        public ShaderGraphFile File;
        public string Name, Path = "";
        public Scope Outer;
        public GraphNode Node;
    }

    /// <summary>A function being written.</summary>
    sealed class Body
    {
        public bool Corner;
        public readonly List<(string Text, string Node)> Lines = [];
        public readonly Dictionary<string, string> Known = new(StringComparer.Ordinal);
        public readonly Dictionary<string, Value> Made = new(StringComparer.Ordinal);
    }

    sealed class Wrong(string node, string message) : Exception(message) { public readonly string Node = node; }

    readonly Func<string, string> read;
    readonly Dictionary<string, ShaderGraphFile> files = new(StringComparer.OrdinalIgnoreCase);
    readonly GeneratedShader result = new();
    readonly HashSet<string> used = new(StringComparer.Ordinal);
    readonly List<(string Text, string Node)> functions = [];
    readonly Dictionary<string, string> written = new(StringComparer.Ordinal);
    readonly List<string> visiting = [];
    bool clock, depth;
    Body body;

    ShaderGraphWriter(Func<string, string> read) => this.read = read;

    /// <summary>A graph as the source of an effect, or what is wrong with it.</summary>
    /// <param name="name">Its file from the content folder: the source says it is made of it.</param>
    /// <param name="read">The text of another graph by its file, for those used as nodes.</param>
    /// <param name="skinned">For meshes with bones.</param>
    public static GeneratedShader Write(ShaderGraphFile file, string name, Func<string, string> read, bool skinned = false)
    {
        var writer = new ShaderGraphWriter(read);
        writer.Whole(new Scope { File = file, Name = name.Replace('\\', '/') }, skinned);
        return writer.result;
    }

    /// <summary>A subgraph's first output as the colour of a surface, to look at it by itself.</summary>
    public static ShaderGraphFile Shown(ShaderGraphFile subgraph, string name)
    {
        var shown = new ShaderGraphFile();
        var node = new GraphNode { Id = 1, Kind = "Subgraph", Settings = { ["Graph"] = name } };
        shown.Nodes.Add(node);
        foreach (var p in subgraph.Parameters)
        {
            if (p.Type != GraphType.Texture) continue;
            shown.Parameters.Add(p);
            var given = new GraphNode { Id = shown.FreeId(), Kind = "Parameter", Settings = { ["Name"] = p.Name } };
            shown.Nodes.Add(given);
            node.Inputs[p.Name] = GraphInput.From(given.Id, "Value");
        }
        var output = new GraphNode { Id = shown.FreeId(), Kind = "Output", Settings = { ["Rest"] = "Plain" } };
        shown.Nodes.Add(output);
        if (PortsOf(subgraph, new() { Kind = "Subgraph", Settings = { ["Graph"] = name } }, _ => subgraph).Out is { Length: > 0 } outs)
            output.Inputs["BaseColor"] = GraphInput.From(1, outs[0].Name);
        return shown;
    }

    /// <summary>A node's inputs and outputs as they are for this very one: those of a parameter, a subgraph or a <c>Custom</c> are its own.</summary>
    /// <param name="graph">Another graph by its file; null when it cannot be read.</param>
    public static (GraphPort[] In, GraphOut[] Out) PortsOf(ShaderGraphFile file, GraphNode node, Func<string, ShaderGraphFile> graph)
    {
        if (ShaderGraphNodes.Find(node.Kind) is not { } kind) return ([], []);
        switch (kind.Special)
        {
            case GraphSpecial.Parameter: return ([], [new("Value", file.Parameter(node.Setting("Name"))?.Type ?? GraphType.Any, null)]);
            case GraphSpecial.Custom: return ([.. node.Ports.Select(p => new GraphPort(p.Name, p.Type, Must: p.Type == GraphType.Texture))], [new("Value", TypeOf(node.Setting("Type")), null)]);
            case GraphSpecial.Swizzle: return (kind.In, [new("Value", (GraphType)Math.Clamp(node.Setting("Mask").Length - 1, 0, 3), null)]);
            case GraphSpecial.Result: return ([new("Value", TypeOf(node.Setting("Type")))], []);
            case GraphSpecial.Subgraph:
                if (graph(node.Setting("Graph")) is not { } inner) return ([], []);
                return ([.. inner.Parameters.Select(p => new GraphPort(p.Name, p.Type, p.Numbers, Must: p.Type == GraphType.Texture, Help: p.Tooltip))],
                    [.. inner.Nodes.Where(n => n.Kind == "Result").OrderBy(n => n.Id).Select(n => new GraphOut(n.Setting("Name"), TypeOf(n.Setting("Type")), null))]);
            default: return (kind.In, kind.Out);
        }
    }

    static GraphType TypeOf(string name) => Enum.TryParse(name, out GraphType type) ? type : GraphType.Float;

    // ---------------------------------------------------------------- the whole
    void Whole(Scope top, bool skinned)
    {
        try { top.File.Check(); }
        catch (InvalidDataException e) { result.Problems.Add(new("", e.Message)); return; }
        var ends = top.File.Nodes.FindAll(n => n.Kind == "Output");
        if (top.File.Kind == ShaderGraphKind.Subgraph) result.Problems.Add(new("", "a subgraph is a node for other graphs: it makes no effect"));
        else if (ends.Count == 0) result.Problems.Add(new("", "there is no Output"));
        else if (ends.Count > 1) result.Problems.Add(new(ends[1].Id.ToString(), $"a second Output: node {ends[0].Id} is one"));
        if (top.File.Nodes.Find(n => n.Kind == "Result") is { } stray && top.File.Kind == ShaderGraphKind.Material) result.Problems.Add(new(stray.Id.ToString(), "a Result is an output of a subgraph; this is a material: Output"));
        if (result.Problems.Count > 0) return;
        var end = ends[0];
        bool Has(string input) => end.Inputs.ContainsKey(input);
        if (Has("Cutoff") && !Has("Alpha")) { result.Problems.Add(new(end.Id.ToString(), "Cutoff needs an Alpha to compare")); return; }
        result.Alpha = Has("Cutoff") ? MaterialAlpha.Mask : Has("Alpha") ? MaterialAlpha.Blend : MaterialAlpha.Opaque;
        string its = end.Id.ToString();

        // The surface.
        var surface = body = new Body();
        surface.Lines.Add((end.Setting("Rest") == "Plain" ? "    MaterialSurface s = GraphPlain(p);" : "    MaterialSurface s = StockMaterial(p);", null));
        void Field(string input, Func<string, string> code)
        {
            if (Has(input) && Try(() => Given(top, end, input).Code) is { } value) body.Lines.Add(($"    {code(value)}", its));
        }
        Field("BaseColor", v => $"s.color = max({v}.rgb, 0.0) * SrgbToLinear(p.tint);");
        if (Has("Alpha") && Try(() => Given(top, end, "Alpha").Code) is { } alpha)
        {
            body.Lines.Add(($"    s.alpha = GraphCoverage(p, {alpha});", its));
            if (!Has("Cutoff")) body.Lines.Add(($"    s.cut = MaterialCut(p.material, {alpha});", its));
            else Field("Cutoff", v => $"s.cut = {alpha} - {v};");
        }
        Field("Normal", v => $"s.normal = GraphUnit({v}, p.normal);");
        Field("Roughness", v => $"s.roughness = saturate({v} * p.roughness);");
        Field("Metalness", v => $"s.metalness = saturate({v});");
        Field("Occlusion", v => $"s.occlusion = saturate({v});");
        Field("Emission", v => $"s.glow = max({v}.rgb, 0.0) * p.glow;");
        Field("Clearcoat", v => $"s.coat = saturate({v});");
        Field("ClearcoatRoughness", v => $"s.coatRoughness = saturate({v});");
        Field("Scatter", v => $"s.scatter = saturate({v});");
        body.Lines.Add(("    return s;", null));

        // The holes in its shadow: the same alpha again, and nothing else.
        Body holes = null;
        if (Has("Alpha"))
        {
            holes = body = new Body();
            if (Try(() => Given(top, end, "Alpha").Code) is { } covers)
                if (!Has("Cutoff")) body.Lines.Add(($"    return MaterialCut(p.material, {covers});", its));
                else if (Try(() => Given(top, end, "Cutoff").Code) is { } edge) body.Lines.Add(($"    return {covers} - {edge};", its));
        }
        else if (end.Setting("Rest") == "Plain") (holes = new Body()).Lines.Add(("    return 1.0;", null));

        Body moved = null;
        if (Has("Offset"))
        {
            moved = body = new Body { Corner = true };
            if (Try(() => Given(top, end, "Offset").Code) is { } way) body.Lines.Add(($"    return {way};", its));
        }

        foreach (var p in top.File.Parameters) if (used.Contains(p.Name)) result.Parameters.Add(p);
        int textures = result.Parameters.Count(p => p.Type == GraphType.Texture), room = MostTextures - (depth ? 1 : 0);
        if (textures > room) result.Problems.Add(new("", $"{textures} textures are used, an effect has room for {room}{(depth ? " beside the depth of DepthFade" : "")}"));
        if (result.Problems.Count > 0) return;

        // ---- the file
        var lines = new List<(string Text, string Node)>
        {
            ($"// Generated from {top.Name} by the engine's shader graph (Docs/ShaderGraph.md): change the graph, not this file.", null),
        };
        void Line(string text) => lines.Add((text, null));
        if (skinned) Line("#define MATERIAL_SKINNED");
        Line("#define MATERIAL_SURFACE GraphSurface");
        if (holes != null) Line("#define MATERIAL_CUT GraphHoles");
        if (moved != null) Line("#define MATERIAL_MOVE GraphMoved");
        if (depth) Line("#define GRAPH_DEPTH");
        Line("#include \"MaterialSurface.inc.slang\"");
        Line("#include \"MaterialGraph.inc.slang\"");
        if (clock) { Line("#define MATERIAL_SECONDS"); Line("float Seconds;"); }
        int slot = FirstTexture;
        var plain = new Dictionary<int, string>();
        foreach (var p in result.Parameters)
        {
            if (p.Type == GraphType.Texture)
            {
                string filter = p.Filter ?? "Anisotropic";
                lines.Add(($"//! sampler {p.Name} filter={filter} address={p.Address ?? "Wrap"}{(filter == "Anisotropic" ? " anisotropy=8" : "")}", null));
                lines.Add(($"[[vk::binding({slot++}, 0)]] Sampler2D {p.Name};", "@" + p.Name));
                continue;
            }
            // (at the line's beginning and in one line: so the compiler finds the default)
            plain[lines.Count] = $"{Named(p.Type)} {p.Name};";
            lines.Add(($"{Named(p.Type)} {p.Name} = {Literal(p.Numbers, p.Type, apart: false)};", "@" + p.Name));
        }
        lines.AddRange(functions);
        void Function(string head, Body its)
        {
            if (its == null) return;
            Line(""); Line(head); Line("{"); lines.AddRange(its.Lines); Line("}");
        }
        Function("MaterialSurface GraphSurface(MaterialPoint p)", surface);
        Function("float GraphHoles(MaterialPoint p)", holes);
        Function("float3 GraphMoved(MaterialCorner p)", moved);
        Line(""); Line("#include \"MaterialPasses.inc.slang\"");

        var text = new StringBuilder(); var shape = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            text.Append(lines[i].Text).Append('\n');
            shape.Append(plain.GetValueOrDefault(i, lines[i].Text)).Append('\n');
        }
        result.Text = text.ToString(); result.Shape = shape.ToString();
        result.Nodes = lines.Select(l => l.Node).ToArray();
    }

    /// <summary>Does something that may find a mistake; that is kept, and null given.</summary>
    string Try(Func<string> what)
    {
        try { return what(); }
        catch (Wrong e)
        {
            visiting.Clear();
            var problem = new GraphProblem(e.Node, e.Message);
            if (!result.Problems.Contains(problem)) result.Problems.Add(problem);
            return null;
        }
    }

    // ---------------------------------------------------------------- types
    static string Named(GraphType type) => type switch { GraphType.Float => "float", GraphType.Float2 => "float2", GraphType.Float3 => "float3", GraphType.Texture => "Sampler2D", _ => "float4" };
    static int Width(GraphType type) => ShaderGraphNodes.Width(type);

    static string Number(float x)
    {
        string s = x.ToString("R", CultureInfo.InvariantCulture);
        return s.AsSpan().IndexOfAny('.', 'E') < 0 ? s + ".0" : s;
    }

    /// <param name="apart">It may come right after a sign of the code's.</param>
    static string Literal(Vector4 v, GraphType type, bool apart = true)
    {
        int width = Width(type);
        if (width == 1) return apart && (v.X < 0 || float.IsNegative(v.X)) ? $"({Number(v.X)})" : Number(v.X);
        var parts = new string[width];
        for (int i = 0; i < width; i++) parts[i] = Number(v[i]);
        return $"{Named(type)}({string.Join(", ", parts)})";
    }

    static string Says(GraphType type) => type switch { GraphType.Float => "a number", GraphType.Texture => "a texture", GraphType.Color => "a colour", _ => $"{Width(type)} numbers" };

    /// <summary>
    /// As another type: one number is that for each part (of a colour, its alpha 1), three become four with 1 as the last, and of more
    /// than are asked for the first are taken. Two do not become three.
    /// </summary>
    static Value As(Raw raw, GraphType to, string node, string port)
    {
        var from = raw.Type;
        if ((from == GraphType.Texture) != (to == GraphType.Texture)) throw new Wrong(node, $"{port} takes {Says(to)} and is given {Says(from)}{(from == GraphType.Texture ? ": a Texture node reads it" : "")}");
        if (to == GraphType.Texture) return raw.Made;
        int has = Width(from), wants = Width(to);
        if (has == 2 && wants > 2) throw new Wrong(node, $"{port} takes {Says(to)} and is given 2 numbers: Combine makes more of them");
        if (raw.Count > 0)
        {
            var n = raw.Numbers;
            if (has == 1) n = new(n.X, n.X, n.X, to == GraphType.Color ? 1 : n.X); else if (has == 3) n.W = 1;
            return new(Literal(n, to), to);
        }
        string code = raw.Made.Code;
        return new(has == wants ? code : has == 1 ? to == GraphType.Color ? $"float4((float3){code}, 1.0)" : $"(({Named(to)}){code})"
            : has < wants ? $"float4({code}, 1.0)" : code + (wants == 1 ? ".x" : wants == 2 ? ".xy" : ".xyz"), to);
    }

    // ---------------------------------------------------------------- nodes
    static string Path(Scope scope, GraphNode node) => scope.Path + node.Id.ToString(CultureInfo.InvariantCulture);

    /// <summary>What an input is given, as the type the node has it.</summary>
    Value Given(Scope scope, GraphNode node, string port)
    {
        var its = Array.Find(ShaderGraphNodes.Find(node.Kind).In, p => p.Name == port);
        return As(Raws(scope, node, its), its.Type, Path(scope, node), port);
    }

    Raw Raws(Scope scope, GraphNode node, GraphPort port)
    {
        if (node.Inputs.TryGetValue(port.Name, out var given))
        {
            if (given.Linked) return new(Made(scope, given.Node, given.Port), default, 0);
            for (int i = 0; i < 4; i++) if (!float.IsFinite(given.Numbers[i])) throw new Wrong(Path(scope, node), $"{port.Name} is no number");
            if (port.Type == GraphType.Texture) throw new Wrong(Path(scope, node), $"{port.Name} takes a texture and is given numbers: link a Parameter of type Texture");
            return new(default, given.Numbers, given.Count);
        }
        if (port.Must || port.Type == GraphType.Texture) throw new Wrong(Path(scope, node), $"{port.Name} has to be linked{(port.Type == GraphType.Texture ? ": to a Parameter of type Texture" : "")}");
        if (port.Code != null) { if (port.Code == "Seconds") clock = true; return new(new(port.Code, port.Type), default, 0); }
        return new(default, port.Unset, port.Type == GraphType.Any ? 1 : Width(port.Type));
    }

    /// <summary>A node's output, worked out on lines of its own the first time it is asked for in a function.</summary>
    Value Made(Scope scope, int id, string port)
    {
        var node = scope.File.Node(id);
        string path = Path(scope, node), key = path + "." + port;
        if (body.Made.TryGetValue(key, out var known)) return known;
        int circle = visiting.IndexOf(path);
        if (circle >= 0) throw new Wrong(path, $"it goes round in a circle: {string.Join(" from ", visiting.Skip(circle).Append(path))}");
        visiting.Add(path);
        var made = Make(scope, node, path, port);
        visiting.RemoveAt(visiting.Count - 1);
        return body.Made[key] = made;
    }

    Value Make(Scope scope, GraphNode node, string path, string port)
    {
        var kind = ShaderGraphNodes.Find(node.Kind);
        if (body.Corner && (kind.PixelOnly || kind.Special == GraphSpecial.Custom && node.Setting("Stage") == "Pixel"))
            throw new Wrong(path, $"{kind.Name} cannot move vertices (it is linked to the Output's Offset): it needs a pixel{(kind.Name == "Texture" ? "; TextureLevel reads a texture there" : "")}");
        switch (kind.Special)
        {
            case GraphSpecial.Output or GraphSpecial.Result: throw new Wrong(path, $"{kind.Name} has no outputs");
            case GraphSpecial.Parameter: return Parameter(scope, node, path);
            case GraphSpecial.Subgraph: return Subgraph(scope, node, path, port);
            case GraphSpecial.Custom: return Own(scope, node, path);
            case GraphSpecial.Ramp: return Ramp(node, As(Raws(scope, node, kind.In[0]), GraphType.Float, path, "X").Code, path);
        }

        // The type its open ports come to: the widest given.
        var raws = new Raw[kind.In.Length];
        var open = GraphType.Float;
        string widest = null;
        for (int i = 0; i < raws.Length; i++)
        {
            raws[i] = Raws(scope, node, kind.In[i]);
            if (kind.In[i].Type != GraphType.Any) continue;
            var its = raws[i].Type == GraphType.Color ? GraphType.Float4 : raws[i].Type;
            if (its == GraphType.Texture) throw new Wrong(path, $"{kind.In[i].Name} takes numbers and is given a texture: a Texture node reads it");
            if (Width(its) > 1 && Width(open) > 1 && (its == GraphType.Float2) != (open == GraphType.Float2))
                throw new Wrong(path, $"{widest} is given {Says(open)} and {kind.In[i].Name} {Says(its)}: Swizzle or Combine one of them");
            if (Width(its) > Width(open)) { open = its; widest = kind.In[i].Name; }
        }
        var given = new Dictionary<string, string>(StringComparer.Ordinal) { ["T"] = Named(open) };
        for (int i = 0; i < raws.Length; i++) given[kind.In[i].Name] = As(raws[i], kind.In[i].Type == GraphType.Any ? open : kind.In[i].Type, path, kind.In[i].Name).Code;
        foreach (var setting in kind.Settings)
        {
            string value = node.Setting(setting.Name);
            given["#" + setting.Name] = setting.Codes == null ? value : setting.Codes[Array.IndexOf(setting.Choices, value)];
        }

        if (kind.Special == GraphSpecial.Split)
        {
            int at = "XYZW".IndexOf(port[0]);
            if (at >= Width(open)) throw new Wrong(path, $"In is given {Says(open)}: there is no {port}");
            return new(open == GraphType.Float ? given["In"] : $"{given["In"]}.{"xyzw"[at]}", GraphType.Float);
        }
        if (kind.Special == GraphSpecial.Swizzle)
        {
            string mask = node.Setting("Mask");
            bool letters = mask.Length is >= 1 and <= 4 && (mask.All("xyzw".Contains) || mask.All("rgba".Contains));
            if (!letters) throw new Wrong(path, $"Mask is 1 to 4 letters of xyzw or of rgba, not \"{mask}\"");
            foreach (char c in mask) if (Math.Max("xyzw".IndexOf(c), "rgba".IndexOf(c)) >= Width(open)) throw new Wrong(path, $"In is given {Says(open)}: there is no {c}");
            var type = (GraphType)(mask.Length - 1);
            return open == GraphType.Float ? As(new(new(given["In"], open), default, 0), type, path, "In") : new($"{given["In"]}.{mask}", type);
        }

        if (kind.Body.Code != null) given["self"] = Local(kind.Body.Type, Fill(kind.Body.Code, given), path, kind.Name);
        var output = Array.Find(kind.Out, o => o.Name == port);
        var its2 = output.Type == GraphType.Any ? open : output.Type;
        // (a value only passed on is no line)
        return new(output.Code == "{Value}" ? given["Value"] : Local(its2, Fill(output.Code, given), path, kind.Name), its2);
    }

    static string Fill(string code, Dictionary<string, string> given)
    {
        var to = new StringBuilder();
        for (int at = 0; at < code.Length; at++)
        {
            if (code[at] != '{') { to.Append(code[at]); continue; }
            int end = code.IndexOf('}', at);
            to.Append(given[code[(at + 1)..end]]);
            at = end;
        }
        return to.ToString();
    }

    [GeneratedRegex(@"^[A-Za-z_]\w*(\.\w+)*$")] private static partial Regex Plain();
    [GeneratedRegex(@"\bSeconds\b")] private static partial Regex Clock();

    /// <summary>A name for an expression: a line that works it out, or the one there is already.</summary>
    string Local(GraphType type, string code, string node, string kind)
    {
        Sees(code);
        if (Plain().IsMatch(code)) return code;
        string key = Named(type) + " " + code;
        if (body.Known.TryGetValue(key, out var name)) return name;
        name = "v" + (body.Known.Count + 1).ToString(CultureInfo.InvariantCulture);
        body.Known.Add(key, name);
        body.Lines.Add(($"    {Named(type)} {name} = {code};   // {node} {kind}", node));
        return name;
    }

    void Sees(string code) { clock |= Clock().IsMatch(code); depth |= code.Contains("GraphDepthFade(", StringComparison.Ordinal); }

    Value Parameter(Scope scope, GraphNode node, string path)
    {
        string name = node.Setting("Name");
        if (scope.File.Parameter(name) is not { } its) throw new Wrong(path, name.Length == 0 ? "it does not say which parameter" : $"there is no parameter {name}");
        if (scope.Outer == null) { used.Add(name); return new(name, its.Type); }
        // Within a graph used as a node: what that node is given.
        var port = new GraphPort(name, its.Type, its.Numbers, Must: its.Type == GraphType.Texture);
        string outer = Path(scope.Outer, scope.Node);
        var given = As(Raws(scope.Outer, scope.Node, port), its.Type, outer, name);
        return given;
    }

    Value Subgraph(Scope scope, GraphNode node, string path, string port)
    {
        string name = node.Setting("Graph").Replace('\\', '/');
        if (name.Length == 0) throw new Wrong(path, "it does not say which graph");
        for (var at = scope; at != null; at = at.Outer) if (at.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) throw new Wrong(path, $"{name} would be a node of itself");
        if (!files.TryGetValue(name, out var file))
        {
            try { file = ShaderGraphFile.Parse(read(name)); }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException) { throw new Wrong(path, $"{name}: {e.Message}"); }
            files.Add(name, file);
        }
        result.Subgraphs.Add(name);
        if (file.Kind != ShaderGraphKind.Subgraph) throw new Wrong(path, $"{name} is a material's graph, not a subgraph");
        foreach (string given in node.Inputs.Keys) if (file.Parameter(given) == null) throw new Wrong(path, $"{name} has no input {given}");
        var results = file.Nodes.FindAll(n => n.Kind == "Result" && n.Setting("Name") == port);
        if (results.Count != 1) throw new Wrong(path, results.Count == 0 ? $"{name} has no output {port}" : $"{name} has {results.Count} Results named {port}");
        var inner = new Scope { File = file, Name = name, Path = path + "/", Outer = scope, Node = node };
        var type = TypeOf(results[0].Setting("Type"));
        string end = Path(inner, results[0]);
        var made = As(Raws(inner, results[0], ShaderGraphNodes.Find("Result").In[0]), type, end, "Value");
        return made;
    }

    /// <summary>One's own code: a function of its own, one for all nodes with the same.</summary>
    Value Own(Scope scope, GraphNode node, string path)
    {
        var type = TypeOf(node.Setting("Type"));
        var given = new string[node.Ports.Count]; var heads = new string[node.Ports.Count];
        for (int i = 0; i < given.Length; i++)
        {
            var port = node.Ports[i];
            given[i] = As(Raws(scope, node, new(port.Name, port.Type)), port.Type, path, port.Name).Code;
            heads[i] = $"{Named(port.Type)} {port.Name}";
        }
        string code = node.Setting("Code").Replace("\r", "").Trim('\n');
        if (string.IsNullOrWhiteSpace(code)) throw new Wrong(path, "Code is empty");
        Sees(code);
        string head = string.Join(", ", heads), key = $"{Named(type)}({head}) {code}";
        if (!written.TryGetValue(key, out var name))
        {
            written.Add(key, name = "GraphOwn" + (written.Count + 1).ToString(CultureInfo.InvariantCulture));
            functions.Add(("", null));
            functions.Add(($"{Named(type)} {name}({head})", path));
            functions.Add(("{", path));
            bool lines = Returns().IsMatch(code);
            if (!lines) code = "return " + code.Trim().TrimEnd(';') + ";";
            foreach (string line in code.Split('\n')) functions.Add(("    " + line, path));
            functions.Add(("}", path));
        }
        return new(Local(type, $"{name}({string.Join(", ", given)})", path, "Custom"), type);
    }
    [GeneratedRegex(@"\breturn\b")] private static partial Regex Returns();

    Value Ramp(GraphNode node, string x, string path)
    {
        if (node.Stops.Count == 0) throw new Wrong(path, "it has no Stops");
        // (in their order from the left; two at one place are an edge)
        var stops = node.Stops.OrderBy(s => s.X).ToList();
        static string Color(Vector4 s) => Literal(new(s.Y, s.Z, s.W, 0), GraphType.Float3);
        string code = Color(stops[0]);
        for (int i = 1; i < stops.Count; i++)
        {
            float from = stops[i - 1].X, wide = stops[i].X - from;
            string share = wide > 1e-5f ? $"saturate(({x} - {Literal(new(from), GraphType.Float)}) / {Number(wide)})" : $"step({Literal(new(from), GraphType.Float)}, {x})";
            code = $"lerp({code}, {Color(stops[i])}, {share})";
        }
        return new(stops.Count == 1 ? code : Local(GraphType.Float3, code, path, "Ramp"), GraphType.Float3);
    }
}
