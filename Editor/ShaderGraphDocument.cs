using System.Text.Json.Nodes;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.ShaderGraphs;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>An open shader graph: what is edited, and the steps back and forward (each the file's text). It needs no window.</summary>
public sealed class ShaderGraphDocument
{
    /// <summary>The file, from the content folder.</summary>
    public readonly string Name;
    public readonly string Path;
    /// <summary><see cref="Touch"/> after a change.</summary>
    public ShaderGraphFile File { get; private set; }

    readonly List<string> undo = new(), redo = new();
    string now, saved;
    bool touched;
    /// <summary>Counts the changes: who shows the graph looks again when it is another.</summary>
    public int Revision { get; private set; }

    /// <param name="text">What it holds in place of its file's contents; null: the file's, or a new material's graph.</param>
    public ShaderGraphDocument(string content, string name, string text = null)
    {
        Name = name;
        Path = System.IO.Path.Combine(content, name);
        if (System.IO.File.Exists(Path)) { Take(System.IO.File.ReadAllText(Path)); saved = now; }
        if (text != null || saved == null) Take(text ?? ShaderGraphFile.New(ShaderGraphKind.Material).ToText());
    }

    void Take(string text) { File = ShaderGraphFile.Parse(text); now = File.ToText(); touched = false; Revision++; }

    public bool Dirty => touched || now != saved;
    public bool CanUndo => undo.Count > 0 || touched;
    public bool CanRedo => redo.Count > 0;
    /// <summary>The text as it is at this moment, a change not ended yet with it.</summary>
    public string Text => touched ? File.ToText() : now;

    public void Touch() { touched = true; Revision++; }

    /// <summary>Ends a change: what was touched since the last time is one step back.</summary>
    public void Settle()
    {
        if (!touched) return;
        touched = false;
        string text = File.ToText();
        if (text == now) return;
        undo.Add(now); redo.Clear();
        now = text;
    }

    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);

    void Step(List<string> from, List<string> to)
    {
        Settle();
        if (from.Count == 0) return;
        string was = now;
        Take(from[^1]);
        from.RemoveAt(from.Count - 1);
        to.Add(was);
    }

    public void Save() { Settle(); PrefabFile.SaveText(Path, now); saved = now; }

    /// <summary>The file's contents again; undo brings back what was there.</summary>
    public void Reload()
    {
        if (!System.IO.File.Exists(Path)) throw new FileNotFoundException($"{Name} was never saved");
        Settle();
        string was = now;
        Take(System.IO.File.ReadAllText(Path));
        if (now != was) { undo.Add(was); redo.Clear(); }
        saved = now;
    }

    /// <summary>The graph as text when it differs from its file, else null.</summary>
    public string Pending() { Settle(); return now != saved ? now : null; }

    // ---------------------------------------------------------------- changes: the caller settles
    public GraphNode Add(string kind, N.Vector2 at)
    {
        var node = new GraphNode { Id = File.FreeId(), Kind = kind, At = at };
        if (ShaderGraphNodes.Find(kind)?.Special == GraphSpecial.Ramp) node.Stops = [new(0, 0, 0, 0), new(1, 1, 1, 1)];
        File.Nodes.Add(node);
        Touch();
        return node;
    }

    /// <summary>Takes nodes out, and the links from them. An Output stays: a material's graph has to have it.</summary>
    public void Remove(IReadOnlySet<int> ids)
    {
        File.Nodes.RemoveAll(n => ids.Contains(n.Id) && n.Kind != "Output");
        foreach (var node in File.Nodes)
            foreach (var (name, input) in node.Inputs.ToArray()) if (input.Linked && File.Node(input.Node) == null) node.Inputs.Remove(name);
        Touch();
    }

    /// <summary>Links an output to an input, in the place of what that had. False when it would close a circle.</summary>
    public bool Link(int from, string output, int to, string input)
    {
        if (File.Node(to) is not { } node || File.Node(from) == null || File.Needs(from, to)) return false;
        node.Inputs[input] = GraphInput.From(from, output);
        Touch();
        return true;
    }

    public void Unlink(int node, string input) { if (File.Node(node)?.Inputs.Remove(input) == true) Touch(); }

    /// <summary>Nodes and comments as a text to <see cref="Paste"/>, here or in another graph, with the parameters they name.</summary>
    public string Copy(IReadOnlySet<int> ids, IEnumerable<GraphComment> comments)
    {
        var part = new ShaderGraphFile { Kind = ShaderGraphKind.Subgraph, Nodes = File.Nodes.FindAll(n => ids.Contains(n.Id) && n.Kind != "Output"), Comments = [.. comments] };
        part.Parameters = File.Parameters.FindAll(p => part.Nodes.Exists(n => n.Kind == "Parameter" && n.Setting("Name") == p.Name));
        // (as text and back: what is copied is not what is edited, and links to what was left behind go)
        var fields = JsonNode.Parse(part.ToText()).AsObject();
        foreach (var node in fields["Nodes"].AsArray())
            if (node["Inputs"] is JsonObject inputs)
                foreach (var (name, value) in inputs.ToArray())
                    if (value is JsonValue v && v.TryGetValue(out string link) && !part.Nodes.Exists(n => link.StartsWith(n.Id + "."))) inputs.Remove(name);
        return fields.ToJsonString();
    }

    /// <summary>What <see cref="Copy"/> gave, moved by so much; the new nodes' numbers and the new comments. A parameter that is not here comes with it, one by the same name is taken for the same.</summary>
    public (HashSet<int> Nodes, List<GraphComment> Comments) Paste(string text, N.Vector2 by)
    {
        var part = ShaderGraphFile.Parse(text);
        int free = File.FreeId();
        var ids = new Dictionary<int, int>();
        foreach (var node in part.Nodes) { ids[node.Id] = free; node.Id = free++; node.At += by; }
        foreach (var node in part.Nodes)
            foreach (var (name, input) in node.Inputs.ToArray()) if (input.Linked) node.Inputs[name] = GraphInput.From(ids[input.Node], input.Port);
        if (File.Kind == ShaderGraphKind.Material) { foreach (var end in part.Nodes.FindAll(n => n.Kind == "Result")) { ids.Remove(ids.First(i => i.Value == end.Id).Key); part.Nodes.Remove(end); } }
        foreach (var p in part.Parameters) if (File.Parameter(p.Name) == null) File.Parameters.Add(p);
        foreach (var comment in part.Comments) comment.At += by;
        File.Nodes.AddRange(part.Nodes); File.Comments.AddRange(part.Comments);
        Touch();
        return ([.. ids.Values], part.Comments);
    }

    public GraphParameter AddParameter(GraphType type)
    {
        var p = new GraphParameter { Name = FreeName(type switch { GraphType.Texture => "Map", GraphType.Color => "Paint", _ => "Amount" }), Type = type, Default = type == GraphType.Texture ? MaterialValue.Of("") : MaterialValue.Of(type == GraphType.Float ? 0 : 1) };
        if (type == GraphType.Float) (p.Min, p.Max) = (0, 1);
        File.Parameters.Add(p);
        Touch();
        return p;
    }

    string FreeName(string stem)
    {
        for (int i = 0; ; i++) if ((i == 0 ? stem : stem + (i + 1)) is var name && File.Parameter(name) == null) return name;
    }

    /// <summary>Gives a parameter another name, in the nodes that stand for it too. False when it cannot have that one.</summary>
    public bool Rename(GraphParameter p, string name)
    {
        if (name == p.Name) return true;
        if (!ShaderGraphFile.IsName(name) || ShaderGraphFile.IsTaken(name) || File.Parameter(name) != null) return false;
        foreach (var node in File.Nodes) if (node.Kind == "Parameter" && node.Setting("Name") == p.Name) node.Settings["Name"] = name;
        p.Name = name;
        Touch();
        return true;
    }

    /// <summary>Another type, with a default that fits it.</summary>
    public void Retype(GraphParameter p, GraphType type)
    {
        if (type == p.Type) return;
        var was = p.Numbers;
        p.Default = type == GraphType.Texture ? MaterialValue.Of("") : p.Type == GraphType.Texture ? MaterialValue.Of(0) : new(was, ShaderGraphNodes.Width(type), null);
        p.Type = type;
        if (type != GraphType.Texture) p.Filter = p.Address = null;
        Touch();
    }

    /// <summary>Takes a parameter out, with the nodes that stand for it.</summary>
    public void Remove(GraphParameter p)
    {
        File.Parameters.Remove(p);
        Remove(File.Nodes.Where(n => n.Kind == "Parameter" && n.Setting("Name") == p.Name).Select(n => n.Id).ToHashSet());
    }
}
