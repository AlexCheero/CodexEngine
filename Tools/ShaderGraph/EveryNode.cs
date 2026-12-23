using System.Numerics;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.ShaderGraphs;

namespace CodexEngine.Tools;

/// <summary>Graphs that between them use every output of every kind of node, with every choice of its settings: what a new kind is tried with (<c>--every-node</c>).</summary>
static class EveryNode
{
    /// <summary>By name; those named *.sub are subgraphs. Each output is added to the glow, or for <paramref name="corner"/> to the vertices' offset.</summary>
    public static Dictionary<string, ShaderGraphFile> Graphs()
    {
        var graphs = new Dictionary<string, ShaderGraphFile>(StringComparer.Ordinal);
        var inner = ShaderGraphFile.New(ShaderGraphKind.Subgraph);
        inner.Parameters.Add(new() { Name = "Way", Type = GraphType.Float2 });
        inner.Parameters.Add(new() { Name = "Map", Type = GraphType.Texture });
        Add(inner, 2, "Parameter", ("Name", "Way")); Add(inner, 3, "Parameter", ("Name", "Map"));
        var level = Add(inner, 4, "TextureLevel");
        level.Inputs["Texture"] = GraphInput.From(3, "Value"); level.Inputs["UV"] = GraphInput.From(2, "Value");
        inner.Node(1).Settings["Type"] = nameof(GraphType.Float3); inner.Node(1).Inputs["Value"] = GraphInput.From(4, "RGB");
        graphs["every.sub" + ShaderGraphFile.Extension] = inner;

        // By the width of what comes to the open ports.
        for (int width = 1; width <= 4; width++) { graphs[$"every_pixel{width}{ShaderGraphFile.Extension}"] = One(width, false); graphs[$"every_corner{width}{ShaderGraphFile.Extension}"] = One(width, true); }
        return graphs;
    }

    static GraphNode Add(ShaderGraphFile file, int id, string kind, params (string Name, string Value)[] settings)
    {
        var node = new GraphNode { Id = id, Kind = kind };
        foreach (var (name, value) in settings) node.Settings[name] = value;
        file.Nodes.Add(node);
        return node;
    }

    static ShaderGraphFile One(int width, bool corner)
    {
        var file = ShaderGraphFile.New(ShaderGraphKind.Material);
        file.Skinned = width == 3;
        file.Parameters.Add(new() { Name = "Map", Type = GraphType.Texture, Default = MaterialValue.Of("") });
        file.Parameters.Add(new() { Name = "Amount", Default = MaterialValue.Of(.5f) });
        file.Parameters.Add(new() { Name = "Way2", Type = GraphType.Float2, Default = MaterialValue.Of(new Vector2(-1, .5f)) });
        file.Parameters.Add(new() { Name = "Way3", Type = GraphType.Float3, Default = MaterialValue.Of(new Vector3(1, -2, 3)) });
        file.Parameters.Add(new() { Name = "Way4", Type = GraphType.Float4, Default = MaterialValue.Of(1) });
        file.Parameters.Add(new() { Name = "Paint", Type = GraphType.Color, Default = MaterialValue.Of(new Vector3(1, .2f, 0)) });
        int id = 2;
        var ofWidth = Add(file, id++, "Parameter", ("Name", width switch { 1 => "Amount", 2 => "Way2", 3 => "Way3", _ => "Paint" }));
        var map = Add(file, id++, "Parameter", ("Name", "Map"));
        var place = Add(file, id++, "Position");
        var spread = Add(file, id++, "Swizzle", ("Mask", width switch { 1 => "x", 2 => "yx", 3 => "zyx", _ => "wzyx" })); spread.Inputs["In"] = GraphInput.From(ofWidth.Id, "Value");
        GraphNode sum = null;
        void Take(int from, string port, GraphType type)
        {
            if (type == GraphType.Texture) return;
            // (two numbers do not become three)
            string output = port;
            if (type == GraphType.Float2) { var first = Add(file, id++, "Split"); first.Inputs["In"] = GraphInput.From(from, port); (from, output) = (first.Id, "Y"); }
            var next = Add(file, id++, "Add");
            if (sum != null) next.Inputs["A"] = GraphInput.From(sum.Id, "Value");
            next.Inputs["B"] = GraphInput.From(from, output);
            sum = next;
        }
        foreach (string name in new[] { "Amount", "Way2", "Way3", "Way4", "Paint" }) Take(Add(file, id++, "Parameter", ("Name", name)).Id, "Value", file.Parameter(name).Type);
        foreach (var kind in ShaderGraphNodes.All)
        {
            if (corner && kind.PixelOnly || kind.Special is GraphSpecial.Output or GraphSpecial.Result or GraphSpecial.Parameter) continue;
            int choices = kind.Settings.Where(s => s.Choices != null).Select(s => s.Choices.Length).DefaultIfEmpty(1).Max();
            for (int choice = 0; choice < choices; choice++)
            {
                var node = Add(file, id++, kind.Name);
                foreach (var setting in kind.Settings) if (setting.Choices is { } some) node.Settings[setting.Name] = some[Math.Min(choice, some.Length - 1)];
                if (kind.Special == GraphSpecial.Subgraph) node.Settings["Graph"] = "every.sub" + ShaderGraphFile.Extension;
                if (kind.Special == GraphSpecial.Swizzle) node.Settings["Mask"] = "xyzw"[(width - 1)..width] + "x";
                if (kind.Special == GraphSpecial.Ramp) node.Stops = [new(0, 1, 0, 0), new(.5f, 0, 1, 0), new(.5f, 0, 0, 1), new(1, 1, 1, 1)];
                if (kind.Special == GraphSpecial.Custom)
                {
                    if (corner) node.Settings["Stage"] = "Any";
                    node.Ports = [new() { Name = "A", Type = GraphType.Float3 }, new() { Name = "Look", Type = GraphType.Texture }];
                    node.Settings["Code"] = choice % 2 == 0 ? "Look.SampleLevel(A.xy, 0).r * A.z" : "float x = A.x;\nx += A.y;\nreturn x;";
                }
                var (ins, outs) = ShaderGraphWriter.PortsOf(file, node, _ => Graphs1());
                foreach (var port in ins)
                    if (port.Type == GraphType.Texture) node.Inputs[port.Name] = GraphInput.From(map.Id, "Value");
                    else if (port.Type == GraphType.Any) node.Inputs[port.Name] = GraphInput.From(ofWidth.Id, "Value");
                    else if (port.Type is GraphType.Float3 or GraphType.Color && port.Code == null) node.Inputs[port.Name] = GraphInput.From(place.Id, "Object");
                foreach (var port in outs)
                    if (kind.Special != GraphSpecial.Split || "XYZW".IndexOf(port.Name[0]) < width)
                        Take(node.Id, port.Name, port.Type == GraphType.Any ? width switch { 1 => GraphType.Float, 2 => GraphType.Float2, 3 => GraphType.Float3, _ => GraphType.Float4 } : port.Type);
            }
        }
        var end = file.Node(1);
        if (corner) { end.Inputs["Offset"] = GraphInput.From(sum.Id, "Value"); return file; }
        if (width % 2 == 0) end.Settings["Rest"] = "Plain";
        foreach (var port in ShaderGraphNodes.Find("Output").In)
            if (port.Name != "Offset" && (port.Name != "Cutoff" || width > 2)) end.Inputs[port.Name] = GraphInput.From(sum.Id, "Value");
        return file;
    }

    static ShaderGraphFile inside;
    static ShaderGraphFile Graphs1() => inside ??= new() { Kind = ShaderGraphKind.Subgraph, Parameters = { new() { Name = "Way", Type = GraphType.Float2 }, new() { Name = "Map", Type = GraphType.Texture } },
        Nodes = { new() { Id = 1, Kind = "Result", Settings = { ["Name"] = "Value", ["Type"] = nameof(GraphType.Float3) } } } };
}
