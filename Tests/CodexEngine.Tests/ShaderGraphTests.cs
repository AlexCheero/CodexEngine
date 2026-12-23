using CodexEngine.Editor;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.ShaderGraphs;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>Shader graphs without a device or a compiler: the file, the Slang made of it, what is refused, the material and the editor's document.</summary>
static class ShaderGraphTests
{
    static void Refused(Action act, string says)
    {
        try { act(); }
        catch (InvalidDataException e) { Check.That(e.Message.Contains(says), $"it says \"{says}\": {e.Message}"); return; }
        Check.That(false, $"refused with \"{says}\"");
    }

    static string Nothing(string name) => throw new InvalidDataException("no file " + name);

    /// <summary>A material's graph of nodes written as in a file; node 1 is the Output, given these inputs.</summary>
    static ShaderGraphFile Graph(string output, string nodes = "", string parameters = "") => ShaderGraphFile.Parse(
        "{\"Version\": 1, \"Parameters\": [" + parameters + "], \"Nodes\": [{\"Id\": 1, \"Kind\": \"Output\", \"Inputs\": {" + output + "}}" + (nodes.Length > 0 ? ", " + nodes : "") + "]}");

    static GeneratedShader Made(ShaderGraphFile graph, Func<string, string> read = null)
    {
        var made = ShaderGraphWriter.Write(graph, "Shaders/a.shadergraph.json", read ?? Nothing);
        Check.That(made.Text != null, "it is made: " + string.Join("; ", made.Problems));
        return made;
    }

    static void Wrong(ShaderGraphFile graph, int node, string says, Func<string, string> read = null)
    {
        var made = ShaderGraphWriter.Write(graph, "Shaders/a.shadergraph.json", read ?? Nothing);
        Check.That(made.Text == null && made.Problems.Exists(p => p.Id == node && p.Message.Contains(says)), $"node {node} says \"{says}\": {string.Join("; ", made.Problems)}");
    }

    static int Count(string text, string part) => text.Split(part).Length - 1;

    // ---------------------------------------------------------------- the file
    [Test]
    public static void AGraphIsTheSameAfterTheFile()
    {
        var file = Graph("\"BaseColor\": \"2.RGBA\", \"Roughness\": 0.25, \"Emission\": [1, 2, 3]",
            """{"Id": 2, "Kind": "Texture", "At": [10, -20], "Inputs": {"Texture": "3.Value"}, "Settings": {"Read": "Data"}}, {"Id": 3, "Kind": "Parameter", "Settings": {"Name": "Map"}}, {"Id": 4, "Kind": "Ramp", "Stops": [[0, 1, 0, 0], [1, 0, 0, 1]]}, {"Id": 5, "Kind": "Custom", "Ports": [{"Name": "A", "Type": "Float3"}], "Settings": {"Code": "A * 2"}}""",
            """{"Name": "Map", "Type": "Texture", "Default": "Textures/a.btex", "Filter": "Point", "Address": "Clamp"}, {"Name": "Heat", "Type": "Float", "Default": 2, "Min": 0, "Max": 9, "Tooltip": "warmth"}""");
        file.Comments.Add(new() { At = new(1, 2), Size = new(300, 200), Text = "here" });
        string text = file.ToText();
        var again = ShaderGraphFile.Parse(text);
        Check.That(again.ToText() == text, "the same text");
        Check.That(again.Node(1).Inputs["BaseColor"] == GraphInput.From(2, "RGBA") && again.Node(1).Inputs["Emission"] == GraphInput.Of(new N.Vector4(1, 2, 3, 0), 3), "links and numbers");
        Check.That(again.Node(2).At == new N.Vector2(10, -20) && again.Node(2).Setting("Read") == "Data" && again.Node(4).Stops.Count == 2 && again.Node(5).Ports[0].Type == GraphType.Float3, "a node's own");
        var heat = again.Parameter("Heat");
        Check.That(heat.Min == 0 && heat.Max == 9 && heat.Tooltip == "warmth" && again.Parameter("Map").Default.Texture == "Textures/a.btex" && again.Comments[0].Text == "here", "parameters and comments");
    }

    [Test]
    public static void MistakesInAFileAreNamed()
    {
        Refused(() => ShaderGraphFile.Parse("""{"Version": 99, "Later": 1}"""), "version 99");
        Refused(() => ShaderGraphFile.Parse("""{"Version": 1, "Nods": []}"""), "Nods");
        Refused(() => ShaderGraphFile.Parse("[]"), "object");
        Refused(() => Graph("", """{"Id": 2, "Kind": "Texure"}"""), "Texure");
        Refused(() => Graph("\"Colour\": 1"), "Colour");
        Refused(() => Graph("\"Roughness\": \"7.Value\""), "node 7");
        Refused(() => Graph("\"Roughness\": \"2.Valu\"", """{"Id": 2, "Kind": "Float"}"""), "Valu");
        Refused(() => Graph("\"Roughness\": \"two\""), "two");
        Refused(() => Graph("", """{"Id": 1, "Kind": "Float"}"""), "number 1");
        Refused(() => Graph("", """{"Id": 2, "Kind": "Blend", "Settings": {"Mode": "Burn"}}"""), "Burn");
        Refused(() => Graph("", "", """{"Name": "float3"}"""), "float3");
        Refused(() => Graph("", "", """{"Name": "A"}, {"Name": "A"}"""), "two parameters");
        Refused(() => Graph("", "", """{"Name": "A", "Type": "Texture", "Default": 3}"""), "default");
    }

    // ---------------------------------------------------------------- the source
    [Test]
    public static void OnlyWhatTheOutputAsksForIsWrittenAndOnce()
    {
        var made = Made(Graph("\"Roughness\": \"4.Value\", \"Metalness\": \"5.Value\"", """
            {"Id": 2, "Kind": "Sine", "Inputs": {"X": "6.Value"}}, {"Id": 3, "Kind": "Sine", "Inputs": {"X": "6.Value"}},
            {"Id": 4, "Kind": "Add", "Inputs": {"A": "2.Value", "B": 1}}, {"Id": 5, "Kind": "Add", "Inputs": {"A": "3.Value", "B": 2}},
            {"Id": 6, "Kind": "Parameter", "Settings": {"Name": "Heat"}}, {"Id": 7, "Kind": "Cosine", "Inputs": {"X": "8.Value"}}, {"Id": 8, "Kind": "Parameter", "Settings": {"Name": "Cold"}}
            """, """{"Name": "Heat", "Default": 0.5}, {"Name": "Cold"}"""));
        Check.That(Count(made.Text, "sin(") == 1, "two nodes that say the same are one line");
        Check.That(!made.Text.Contains("cos(") && !made.Text.Contains("Cold"), "what nothing asks for is not there");
        Check.That(made.Text.Contains("\nfloat Heat = 0.5;\n") && made.Parameters.Count == 1 && made.Parameters[0].Name == "Heat", "the parameter is the effect's, with its default");
        Check.That(!made.Text.Contains("MATERIAL_SECONDS") && !made.Text.Contains("MATERIAL_CUT") && !made.Text.Contains("MATERIAL_MOVE"), "nor what it does not do");
        Check.That(made.Text.StartsWith("// Generated from Shaders/a.shadergraph.json") && made.Text.TrimEnd().EndsWith("#include \"MaterialPasses.inc.slang\""), "it says what it is of, and follows the contract");
    }

    [Test]
    public static void TheSameGraphIsTheSameTextInAnyOrder()
    {
        var a = Graph("\"BaseColor\": \"2.Value\", \"Roughness\": \"3.Value\"", """{"Id": 2, "Kind": "Color", "Inputs": {"Value": [1, 0, 0, 1]}}, {"Id": 3, "Kind": "Checker"}""");
        var b = Graph("\"Roughness\": \"3.Value\", \"BaseColor\": \"2.Value\"", """{"Id": 3, "Kind": "Checker", "At": [5, 5]}, {"Id": 2, "Kind": "Color", "Inputs": {"Value": [1, 0, 0, 1]}}""");
        Check.That(Made(a).Text == Made(b).Text && Made(a).Text == Made(a).Text, "neither the order in the file nor where nodes stand counts");
        var was = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
            Check.That(Made(a).Text == Made(b).Text && !Made(Graph("\"Roughness\": 0.25")).Text.Contains("0,25"), "nor the language");
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = was; }
    }

    [Test]
    public static void ADefaultChangesTheTextAndNotTheShape()
    {
        ShaderGraphFile With(string value) => Graph("\"Roughness\": \"2.Value\"", """{"Id": 2, "Kind": "Parameter", "Settings": {"Name": "Heat"}}""", $$"""{"Name": "Heat", "Default": {{value}}}""");
        var (a, b) = (Made(With("1")), Made(With("2")));
        Check.That(a.Text != b.Text && a.Shape == b.Shape, "the material says it: no other effect is needed");
    }

    [Test]
    public static void NumbersGrowAndShrinkToWhatAsks()
    {
        const string some = """{"Id": 2, "Kind": "Float", "Inputs": {"Value": 0.5}}, {"Id": 3, "Kind": "Normal"}, {"Id": 4, "Kind": "UV"}, {"Id": 5, "Kind": "VertexColor"}, {"Id": 6, "Kind": "Add", "Inputs": {"A": "5.RGBA", "B": "5.R"}}""";
        Check.That(Made(Graph("\"BaseColor\": \"5.R\"", some)).Text.Contains("float4((float3)p.color.r, 1.0)"), "a number as a colour is grey and opaque");
        Check.That(Made(Graph("\"BaseColor\": \"3.Value\"", some)).Text.Contains("float4(p.normal, 1.0)"), "three as a colour are opaque");
        Check.That(Made(Graph("\"Roughness\": \"3.Value\"", some)).Text.Contains("p.normal.x"), "of three, one is the first");
        Check.That(Made(Graph("\"BaseColor\": \"6.Value\"", some)).Text.Contains("p.color + ((float4)p.color.r)"), "the widest given decides");
        Wrong(Graph("\"BaseColor\": \"4.Value\"", some), 1, "2 numbers");
        Wrong(Graph("\"BaseColor\": \"7.Value\"", some + """, {"Id": 7, "Kind": "Add", "Inputs": {"A": "3.Value", "B": "4.Value"}}"""), 7, "Combine");
    }

    [Test]
    public static void NegativeNumbersStandApart()
    {
        var made = Made(Graph("\"Roughness\": \"2.Value\"", """{"Id": 2, "Kind": "Subtract", "Inputs": {"A": "3.R", "B": -1}}, {"Id": 3, "Kind": "VertexColor"}"""));
        Check.That(made.Text.Contains("p.color.r - (-1.0)"), "a sign beside a sign: " + made.Text);
    }

    // ---------------------------------------------------------------- what is wrong
    [Test]
    public static void ACircleIsRefused()
    {
        var file = Graph("\"Roughness\": \"2.Value\"", """{"Id": 2, "Kind": "Add", "Inputs": {"A": "3.Value"}}, {"Id": 3, "Kind": "Add", "Inputs": {"A": "2.Value"}}""");
        Wrong(file, 2, "circle");
        Check.That(file.Needs(2, 3) && file.Needs(3, 2) && file.Needs(1, 3) && !file.Needs(2, 1), "who depends on whom");
    }

    [Test]
    public static void TypesThatDoNotFitAreSaidAtTheirNode()
    {
        const string map = """{"Name": "Map", "Type": "Texture", "Default": ""}""";
        const string its = """{"Id": 2, "Kind": "Parameter", "Settings": {"Name": "Map"}}""";
        Wrong(Graph("\"BaseColor\": \"2.Value\"", its, map), 1, "texture");
        Wrong(Graph("\"Roughness\": \"3.Value\"", its + """, {"Id": 3, "Kind": "Sine", "Inputs": {"X": "2.Value"}}""", map), 3, "texture");
        Wrong(Graph("\"BaseColor\": \"3.RGBA\"", """{"Id": 3, "Kind": "Texture"}"""), 3, "linked");
        Wrong(Graph("\"Roughness\": \"3.Value\"", """{"Id": 3, "Kind": "Parameter", "Settings": {"Name": "Gone"}}"""), 3, "Gone");
        Wrong(Graph("\"Roughness\": \"3.Z\"", """{"Id": 3, "Kind": "Split", "Inputs": {"In": "4.Value"}}, {"Id": 4, "Kind": "UV"}"""), 3, "no Z");
        Wrong(Graph("\"Cutoff\": 0.5"), 1, "Alpha");
    }

    [Test]
    public static void APixelsNodeCannotMoveVertices()
    {
        Wrong(Graph("\"Offset\": \"2.Value\"", """{"Id": 2, "Kind": "Fresnel"}"""), 2, "vertices");
        Wrong(Graph("\"Offset\": \"2.RGB\"", """{"Id": 2, "Kind": "Texture", "Inputs": {"Texture": "3.Value"}}, {"Id": 3, "Kind": "Parameter", "Settings": {"Name": "Map"}}""", """{"Name": "Map", "Type": "Texture", "Default": ""}"""), 2, "TextureLevel");
        var made = Made(Graph("\"Offset\": \"2.Object\"", """{"Id": 2, "Kind": "Position"}"""));
        Check.That(made.Text.Contains("#define MATERIAL_MOVE GraphMoved") && made.Text.Contains("float3 GraphMoved(MaterialCorner p)"), "what needs no pixel can");
    }

    [Test]
    public static void MoreTexturesThanAnEffectHasRoomForAreRefused()
    {
        static string Before(int i) => i == 0 ? "0" : $"\"{49 + i}.Value\"";
        string parameters = string.Join(", ", Enumerable.Range(0, 9).Select(i => $$"""{"Name": "Map{{i}}", "Type": "Texture", "Default": ""}"""));
        string nodes = string.Join(", ", Enumerable.Range(0, 9).Select(i => $$"""
            {"Id": {{10 + i}}, "Kind": "Parameter", "Settings": {"Name": "Map{{i}}"} }, {"Id": {{30 + i}}, "Kind": "Texture", "Inputs": {"Texture": "{{10 + i}}.Value"} },
            {"Id": {{50 + i}}, "Kind": "Add", "Inputs": {"A": "{{30 + i}}.R", "B": {{Before(i)}} } }
            """));
        Wrong(Graph("\"Roughness\": \"58.Value\"", nodes, parameters), 0, "9 textures");
        Check.That(Made(Graph("\"Roughness\": \"57.Value\"", nodes, parameters)).Text.Contains("[[vk::binding(31, 0)]] Sampler2D Map7;"), "eight fit");
    }

    // ---------------------------------------------------------------- cut out and seen through
    [Test]
    public static void AlphaMakesTheHolesOfTheShadowToo()
    {
        const string checker = """{"Id": 2, "Kind": "Checker"}""";
        var blend = Made(Graph("\"Alpha\": \"2.Value\"", checker));
        Check.That(blend.Alpha == MaterialAlpha.Blend && blend.Text.Contains("#define MATERIAL_CUT GraphHoles") && Count(blend.Text, "GraphChecker(") == 2, "in the surface and in its shadow");
        var mask = Made(Graph("\"Alpha\": \"2.Value\", \"Cutoff\": 0.3", checker));
        Check.That(mask.Alpha == MaterialAlpha.Mask && mask.Text.Contains("- 0.3;"), "cut where the graph says");
        Check.That(Made(Graph("\"Roughness\": 1")).Alpha == MaterialAlpha.Opaque, "else it is solid");
    }

    // ---------------------------------------------------------------- one's own code, and time
    [Test]
    public static void CodeOfOnesOwnIsAFunctionAndOnlyOnce()
    {
        const string port = "\"Ports\": [{\"Name\": \"A\", \"Type\": \"Float\"}]";
        var made = Made(Graph("\"Roughness\": \"2.Value\", \"Metalness\": \"3.Value\", \"Occlusion\": \"4.Value\"", $$"""
            {"Id": 2, "Kind": "Custom", {{port}}, "Inputs": {"A": 1}, "Settings": {"Code": "A * Seconds"} }, {"Id": 3, "Kind": "Custom", {{port}}, "Inputs": {"A": 2}, "Settings": {"Code": "A * Seconds"} },
            {"Id": 4, "Kind": "Custom", {{port}}, "Settings": {"Code": "float b = A;\nreturn b;"} }
            """));
        Check.That(Count(made.Text, "float GraphOwn") == 2 && made.Text.Contains("return A * Seconds;") && made.Text.Contains("GraphOwn1(1.0)") && made.Text.Contains("GraphOwn1(2.0)"), "one for both, given each its own");
        Check.That(made.Text.Contains("    float b = A;\n    return b;\n"), "lines stay lines");
        Check.That(made.Text.Contains("#define MATERIAL_SECONDS\nfloat Seconds;\n"), "it asks for the clock");
    }

    [Test]
    public static void TheCompilersErrorsAreAtTheirNodes()
    {
        var made = Made(Graph("\"Roughness\": \"2.Value\"", """{"Id": 2, "Kind": "Custom", "Settings": {"Code": "wobble(1.0)"}}"""));
        int line = Array.FindIndex(made.Text.Split('\n'), l => l.Contains("return wobble")) + 1;
        Check.That(made.NodeAt(line) == "2" && made.NodeAt(1) == "" && made.NodeAt(100000) == "", "a line knows its node");
        string said = $"error[E30015]: undefined identifier\n --> /tmp/a.slang:{line}:12\n  |\n{line} |     return wobble(1.0);\n  |            ^^^^^^ undefined identifier 'wobble'.\n--'\n";
        var errors = made.ReadErrors(said, "/tmp/a.slang");
        Check.That(errors.Count == 1 && errors[0].Id == 2 && errors[0].Message == "undefined identifier 'wobble'.", string.Join("; ", errors));
        errors = made.ReadErrors("the compiler fell over", "/tmp/a.slang");
        Check.That(errors.Count == 1 && errors[0].Id == 0 && errors[0].Message.Contains("fell over"), "what is no error's form is said as it is");
    }

    // ---------------------------------------------------------------- subgraphs
    const string Twice = """
        {"Version": 1, "Kind": "Subgraph", "Parameters": [{"Name": "In", "Type": "Float", "Default": 3}],
         "Nodes": [{"Id": 1, "Kind": "Result", "Inputs": {"Value": "3.Value"}}, {"Id": 2, "Kind": "Parameter", "Settings": {"Name": "In"}}, {"Id": 3, "Kind": "Multiply", "Inputs": {"A": "2.Value", "B": 2}}]}
        """;

    [Test]
    public static void ASubgraphIsWrittenWhereItIsUsed()
    {
        const string node = """{"Id": 2, "Kind": "Subgraph", "Settings": {"Graph": "twice.shadergraph.json"}, "Inputs": {"In": "3.R"}}, {"Id": 3, "Kind": "VertexColor"}, {"Id": 4, "Kind": "Subgraph", "Settings": {"Graph": "twice.shadergraph.json"}}""";
        var made = Made(Graph("\"Roughness\": \"2.Value\", \"Metalness\": \"4.Value\"", node), _ => Twice);
        Check.That(made.Text.Contains("p.color.r * 2.0") && made.Text.Contains("3.0 * 2.0"), "with what it is given, or its default: " + made.Text);
        Check.That(made.Text.Contains("// 2/3 Multiply") && made.Parameters.Count == 0 && made.Subgraphs.SetEquals(["twice.shadergraph.json"]), "its nodes have a path, its inputs are no parameters");
        var (ins, outs) = ShaderGraphWriter.PortsOf(null, new() { Kind = "Subgraph", Settings = { ["Graph"] = "x" } }, _ => ShaderGraphFile.Parse(Twice));
        Check.That(ins.Length == 1 && ins[0].Name == "In" && outs.Length == 1 && outs[0].Name == "Value", "its ports");
        Made(ShaderGraphWriter.Shown(ShaderGraphFile.Parse(Twice), "twice.shadergraph.json"), _ => Twice);
    }

    [Test]
    public static void MistakesWithSubgraphsAreSaid()
    {
        string Node(string more = "") => $$"""{"Id": 2, "Kind": "Subgraph", "Settings": {"Graph": "b.shadergraph.json"}{{more}}}""";
        Wrong(Graph("\"Roughness\": \"2.Value\"", Node()), 2, "no file");
        Wrong(Graph("\"Roughness\": \"2.Other\"", Node()), 2, "Other", _ => Twice);
        Wrong(Graph("\"Roughness\": \"2.Value\"", Node(""", "Inputs": {"Gone": 1}""")), 2, "Gone", _ => Twice);
        const string itself = """{"Version": 1, "Kind": "Subgraph", "Nodes": [{"Id": 1, "Kind": "Result", "Inputs": {"Value": "2.Value"}}, {"Id": 2, "Kind": "Subgraph", "Settings": {"Graph": "b.shadergraph.json"}}]}""";
        Wrong(Graph("\"Roughness\": \"2.Value\"", Node()), 2, "itself", _ => itself);
        var alone = ShaderGraphWriter.Write(ShaderGraphFile.Parse(Twice), "twice.shadergraph.json", Nothing);
        Check.That(alone.Text == null && alone.Problems[0].Message.Contains("subgraph"), "it makes no effect by itself");
    }

    // ---------------------------------------------------------------- the material
    [Test]
    public static void ParametersEndInTheMaterial()
    {
        var made = Made(Graph("\"BaseColor\": \"2.Value\", \"Roughness\": \"3.Value\", \"Emission\": \"5.RGBA\"",
            """{"Id": 2, "Kind": "Parameter", "Settings": {"Name": "Paint"}}, {"Id": 3, "Kind": "Parameter", "Settings": {"Name": "Rough"}}, {"Id": 4, "Kind": "Parameter", "Settings": {"Name": "Map"}}, {"Id": 5, "Kind": "Texture", "Inputs": {"Texture": "4.Value"}}""",
            """{"Name": "Paint", "Type": "Color", "Default": [1, 0.5, 0]}, {"Name": "Rough", "Default": 0.4}, {"Name": "Map", "Type": "Texture", "Default": "Textures/a.btex"}, {"Name": "Unused"}"""));
        var file = MaterialFile.Parse(made.MakeMaterial("a", "Shaders/a.cfx").ToText());
        Check.That(file.Shader == "Shaders/a.cfx" && file.Alpha == MaterialAlpha.Opaque && file.Parameters.Count == 3, "the effect and what it has");
        Check.That(file.Parameters["Paint"].Numbers == new N.Vector4(1, .5f, 0, 1) && file.Parameters["Rough"] == MaterialValue.Of(.4f) && file.Parameters["Map"].Texture == "Textures/a.btex", "the graph's defaults");
    }

    // ---------------------------------------------------------------- every kind
    [Test]
    public static void EveryKindSaysWhatItIsAndNamesOnlyWhatItHas()
    {
        foreach (var kind in ShaderGraphNodes.All)
        {
            Check.That(kind.Help?.Length > 0 && kind.Group?.Length > 0, kind.Name + " says what it does");
            var names = kind.In.Select(p => p.Name).Concat(kind.Settings.Select(s => "#" + s.Name)).Append("T").Append("self").ToHashSet();
            foreach (string code in kind.Out.Select(o => o.Code).Append(kind.Body.Code))
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(code ?? "", @"\{([^}]*)\}"))
                    Check.That(names.Contains(m.Groups[1].Value), $"{kind.Name} has {m.Value}");
            foreach (var setting in kind.Settings) Check.That(setting.Codes == null || setting.Codes.Length == setting.Choices.Length, $"{kind.Name}.{setting.Name}: a code for each choice");
        }
    }

    // ---------------------------------------------------------------- the editor's document
    static ShaderGraphDocument Document(string text = null) => new(Path.Combine(Path.GetTempPath(), "codex-no-such-folder"), "a.shadergraph.json", text);

    [Test]
    public static void ChangesGoBackAndForward()
    {
        var d = Document();
        d.Settle();
        string first = d.Text;
        var node = d.Add("Checker", new(5, 5));
        Check.That(d.Link(node.Id, "Value", 1, "Roughness"), "linked");
        d.Settle();
        string second = d.Text;
        Check.That(d.Dirty && d.CanUndo && second != first, "a change");
        d.Undo(); Check.That(d.Text == first && d.CanRedo, "back");
        d.Redo(); Check.That(d.Text == second && d.File.Node(1).Inputs["Roughness"].Node == node.Id, "and forward");
        d.Remove(new HashSet<int> { 1, node.Id });
        Check.That(d.File.Nodes.Count == 1 && d.File.Node(1).Inputs.Count == 0, "the Output stays, without the link");
    }

    [Test]
    public static void ALinkThatClosesACircleIsNotMade()
    {
        var d = Document();
        int a = d.Add("Add", default).Id, b = d.Add("Add", default).Id;
        Check.That(d.Link(a, "Value", b, "A") && !d.Link(b, "Value", a, "A") && !d.Link(a, "Value", a, "B"), "the second would");
    }

    [Test]
    public static void WhatIsPastedIsNewAndLinkedWithin()
    {
        var d = Document();
        var p = d.AddParameter(GraphType.Float);
        var value = d.Add("Parameter", new(0, 0)); value.Settings["Name"] = p.Name;
        var one = d.Add("Sine", new(100, 0)); d.Link(value.Id, "Value", one.Id, "X");
        var two = d.Add("Add", new(200, 0)); d.Link(one.Id, "Value", two.Id, "A"); two.Inputs["B"] = GraphInput.Of(3);
        string copied = d.Copy(new HashSet<int> { one.Id, two.Id }, []);
        var (nodes, _) = d.Paste(copied, new(10, 10));
        Check.That(nodes.Count == 2 && !nodes.Contains(one.Id) && d.File.Nodes.Count == 6, "two more");
        var pasted = d.File.Nodes.Single(n => nodes.Contains(n.Id) && n.Kind == "Add");
        Check.That(nodes.Contains(pasted.Inputs["A"].Node) && pasted.Inputs["B"].Numbers.X == 3 && pasted.At == new N.Vector2(210, 10), "linked to each other");
        Check.That(d.File.Nodes.Single(n => nodes.Contains(n.Id) && n.Kind == "Sine").Inputs.Count == 0, "and not to what stayed behind");
        var other = Document();
        other.Paste(d.Copy(new HashSet<int> { value.Id }, []), default);
        Check.That(other.File.Parameter(p.Name) != null, "a parameter comes along into another graph");
        ShaderGraphFile.Parse(d.Text);
    }

    [Test]
    public static void AParameterIsRenamedInItsNodes()
    {
        var d = Document();
        var p = d.AddParameter(GraphType.Float); var q = d.AddParameter(GraphType.Float);
        Check.That(p.Name != q.Name, "each its own name");
        var node = d.Add("Parameter", default); node.Settings["Name"] = p.Name;
        Check.That(d.Rename(p, "Heat") && node.Setting("Name") == "Heat" && !d.Rename(p, q.Name) && !d.Rename(p, "1st") && !d.Rename(p, "float"), "to one it can have");
        d.Retype(p, GraphType.Texture);
        ShaderGraphFile.Parse(d.Text);
        d.Remove(p);
        Check.That(d.File.Node(node.Id) == null, "gone with its node");
    }
}
