using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.ShaderGraphs;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>The nodes and their links, the menu that adds to them, and the fields of what is selected.</summary>
public sealed partial class ShaderGraphView
{
    /// <summary>Where each graph was left: the place in the upper left corner, and whether it is seen at half its size.</summary>
    readonly Dictionary<string, (N.Vector2 Corner, bool Far)> places = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<int> selected = [];
    readonly List<GraphComment> marked = [];
    /// <summary>What <see cref="Copy"/> took: for every graph.</summary>
    string clipboard;

    N.Vector2 corner;
    bool far, panning;
    Rectangle canvas;

    /// <summary>A node as it is laid out in this frame.</summary>
    sealed record Laid(GraphNode Node, GraphPort[] In, GraphOut[] Out, Rectangle At);
    readonly List<Laid> laid = [];
    /// <summary>The node whose numbers the mouse may take: the one it was last over with nothing in hand.</summary>
    int live;

    /// <summary>A link in the hand: from an output that waits for an input, or the other way round.</summary>
    (int Node, string Port, bool FromOutput)? link;
    /// <summary>Where a frame round nodes was begun, on the graph.</summary>
    N.Vector2 boxFrom;

    static Color InkOf(GraphType type) => type switch
    {
        GraphType.Float => new(150, 200, 150), GraphType.Float2 => new(130, 200, 220), GraphType.Float3 => new(150, 160, 240), GraphType.Float4 => new(200, 150, 230),
        GraphType.Color => new(240, 210, 110), GraphType.Texture => new(230, 130, 90), _ => new(190, 190, 190)
    };
    /// <summary>A linear colour as the panels show one.</summary>
    static Color Shown(N.Vector4 v) { static float S(float x) => MathF.Pow(Math.Clamp(x, 0, 1), 1 / 2.2f); return new(S(v.X), S(v.Y), S(v.Z), 1f); }

    static string TitleOf(GraphNode node) => node.Kind switch
    {
        "Parameter" => node.Setting("Name") is { Length: > 0 } name ? name : "Parameter",
        "Subgraph" => node.Setting("Graph") is { Length: > 0 } file ? System.IO.Path.GetFileName(Short(file)) : "Subgraph",
        "Result" => "Result " + node.Setting("Name"), "Swizzle" => "Swizzle " + node.Setting("Mask"), "Blend" => "Blend " + node.Setting("Mode"), "Select" => "Select " + node.Setting("Test"),
        _ => node.Kind
    };

    // ---------------------------------------------------------------- places
    float Zoom => far ? .5f : 1;
    int High => Math.Max(1, (int)(ui.Row * Zoom));
    int Wide => (int)(ui.Letter * 26 * Zoom);
    Vector2 OnScreen(N.Vector2 at) => new(canvas.X + (at.X - corner.X) * Zoom, canvas.Y + (at.Y - corner.Y) * Zoom);
    N.Vector2 OnGraph(Point at) => new((at.X - canvas.X) / Zoom + corner.X, (at.Y - canvas.Y) / Zoom + corner.Y);
    Rectangle OnScreen(GraphComment c) { var a = OnScreen(c.At); return new((int)a.X, (int)a.Y, (int)(c.Size.X * Zoom), (int)(c.Size.Y * Zoom)); }

    Laid Lay(GraphNode node)
    {
        var (ins, outs) = ShaderGraphWriter.PortsOf(document.File, node, GraphOf);
        var a = OnScreen(node.At);
        return new(node, ins, outs, new((int)a.X, (int)a.Y, Wide, High * (1 + ins.Length + outs.Length) + 4));
    }

    Rectangle OutRow(Laid n, int i) => new(n.At.X, n.At.Y + High * (1 + i), n.At.Width, High);
    Rectangle InRow(Laid n, int i) => OutRow(n, n.Out.Length + i);
    static Vector2 OutPin(Rectangle row) => new(row.Right, row.Y + row.Height / 2);
    static Vector2 InPin(Rectangle row) => new(row.X, row.Y + row.Height / 2);

    void Select(int id) { selected.Clear(); marked.Clear(); selected.Add(id); parameter = null; }
    void Center(int id)
    {
        if (document.File.Node(id) is not { } node || canvas.Width == 0) return;
        corner = node.At - new N.Vector2(canvas.Width - Wide, canvas.Height - High * 6) / 2 / Zoom;
    }

    /// <summary>Another graph is shown: what was selected in the last is not in this.</summary>
    void Forget()
    {
        selected.Clear(); marked.Clear(); link = null; menu = null; live = 0;
        if (places.TryGetValue(document.Name, out var place)) (corner, far) = place; else unseen = true;
    }
    /// <summary>All nodes are to be brought into view once it is known how large that is.</summary>
    bool unseen;

    void ShowAll()
    {
        unseen = false;
        var nodes = document.File.Nodes;
        if (nodes.Count == 0) { corner = default; return; }
        N.Vector2 least = new(float.MaxValue), most = new(float.MinValue);
        far = false;
        foreach (var node in nodes) { var at = Lay(node).At; least = N.Vector2.Min(least, node.At); most = N.Vector2.Max(most, node.At + new N.Vector2(at.Width, at.Height)); }
        far = most.X - least.X > canvas.Width - 20 || most.Y - least.Y > canvas.Height - 20;
        corner = (least + most) / 2 - new N.Vector2(canvas.Width, canvas.Height) / 2 / Zoom;
    }

    // ---------------------------------------------------------------- the canvas
    void Canvas(Rectangle at, EditorInput input)
    {
        canvas = at;
        if (unseen) ShowAll();
        var file = document.File;
        // (undo makes the graph anew: what is gone is not selected)
        selected.RemoveWhere(id => file.Node(id) == null);
        marked.RemoveAll(c => !file.Comments.Contains(c));
        ui.BeginPanel("graph canvas", at, EditorUi.Well, wheel: false);
        bool free = at.Contains(ui.Pointer) && !(menu != null && menuAt.Contains(ui.Pointer));
        Move(input, free);

        int step = far ? 50 : 100;
        for (float x = -Rest(corner.X * Zoom, step); x < at.Width; x += step) ui.Box(new(at.X + (int)x, at.Y, 1, at.Height), EditorUi.Back);
        for (float y = -Rest(corner.Y * Zoom, step); y < at.Height; y += step) ui.Box(new(at.X, at.Y + (int)y, at.Width, 1), EditorUi.Back);
        static float Rest(float x, float step) => x - step * MathF.Floor(x / step);

        foreach (var comment in file.Comments)
        {
            var box = OnScreen(comment);
            bool on = marked.Contains(comment);
            ui.Box(box, new Color(70, 80, 100, 70));
            ui.Box(new(box.X, box.Y, box.Width, ui.Row), on ? EditorUi.On : EditorUi.Over);
            ui.Frame(box, on ? EditorUi.On : EditorUi.Over);
            ui.Words(comment.Text.Length > 0 ? comment.Text : "comment", box.X + 6, box.Y + 2, EditorUi.Ink, box.Width - 10);
            ui.Box(new(box.Right - 10, box.Bottom - 10, 10, 10), EditorUi.Over);
        }

        laid.Clear();
        foreach (var node in file.Nodes) laid.Add(Lay(node));
        var under = free ? laid.FindLast(n => n.At.Contains(ui.Pointer)) : null;
        if (!ui.Holding) live = under?.Node.Id ?? 0;

        foreach (var to in laid)
            for (int i = 0; i < to.In.Length; i++)
                if (to.Node.Inputs.TryGetValue(to.In[i].Name, out var given) && given.Linked && laid.Find(n => n.Node.Id == given.Node) is { } from)
                {
                    int port = Array.FindIndex(from.Out, o => o.Name == given.Port);
                    bool lit = selected.Contains(to.Node.Id) || selected.Contains(from.Node.Id);
                    // (an output that went away with a subgraph's: the link is there still, and wrong)
                    var ink = port < 0 ? EditorUi.Red : InkOf(from.Out[port].Type);
                    ui.Wire(OutPin(OutRow(from, Math.Max(0, port))), InPin(InRow(to, i)), lit ? ink : ink * .75f, lit ? 3 : 2);
                }
        foreach (var n in laid) if (n.At.Intersects(at)) Node(n);
        if (link is { } hand && laid.Find(n => n.Node.Id == hand.Node) is { } end)
        {
            int port = hand.FromOutput ? Array.FindIndex(end.Out, o => o.Name == hand.Port) : Array.FindIndex(end.In, o => o.Name == hand.Port);
            var pointer = new Vector2(ui.Pointer.X, ui.Pointer.Y);
            // (with the menu open the link waits where it was let go)
            if (menu != null) pointer = OnScreen(menuFor);
            if (port >= 0) { if (hand.FromOutput) ui.Wire(OutPin(OutRow(end, port)), pointer, EditorUi.Amber); else ui.Wire(pointer, InPin(InRow(end, port)), EditorUi.Amber); }
        }

        Hands(input, under, free);
        ui.EndPanel();
        places[document.Name] = (corner, far);
    }

    void Move(EditorInput input, bool free)
    {
        bool Down(ButtonState now) => now == ButtonState.Pressed;
        bool middle = Down(input.Mouse.MiddleButton) && !Down(input.LastMouse.MiddleButton), right = Down(input.Mouse.RightButton) && !Down(input.LastMouse.RightButton);
        if (free && !ui.Holding && (middle || right)) panning = true;
        if (!Down(input.Mouse.MiddleButton) && !Down(input.Mouse.RightButton)) panning = false;
        if (panning) corner -= new N.Vector2(ui.PointerMoved.X, ui.PointerMoved.Y) / Zoom;
        if (!free || input.Wheel == 0) return;
        if (input.Ctrl) Nearer(input.Wheel < 0);
        else if (input.Shift) corner.X -= input.Wheel / 120f * 80 / Zoom;
        else corner.Y -= input.Wheel / 120f * 80 / Zoom;
    }

    /// <summary>To half the size or back, what is under the mouse staying there.</summary>
    void Nearer(bool away)
    {
        var at = OnGraph(ui.Pointer);
        far = away;
        corner = at - new N.Vector2(ui.Pointer.X - canvas.X, ui.Pointer.Y - canvas.Y) / Zoom;
    }

    void Node(Laid n)
    {
        var (node, box) = (n.Node, n.At);
        bool on = selected.Contains(node.Id), bad = problems.Exists(p => p.Id == node.Id);
        ui.Box(box, EditorUi.Back);
        ui.Box(new(box.X, box.Y, box.Width, High), bad ? EditorUi.Red * .6f : on ? EditorUi.On : EditorUi.Bar);
        ui.Frame(box, bad ? EditorUi.Red : on ? EditorUi.On : EditorUi.Over, on ? 2 : 1);
        ui.Words(TitleOf(node), box.X + 6, box.Y + (High - ui.Row) / 2 + 2, EditorUi.Ink, box.Width - 8);
        void Pin(Vector2 pin, Color ink) { int s = far ? 3 : 5; ui.Box(new((int)pin.X - s, (int)pin.Y - s, s * 2, s * 2), ink); }
        for (int i = 0; i < n.Out.Length; i++)
        {
            var row = OutRow(n, i);
            if (!far) ui.Words(n.Out[i].Name, row.Right - 10 - n.Out[i].Name.Length * ui.Letter, row.Y + 2, EditorUi.Dim, row.Width - 12);
            Pin(OutPin(row), InkOf(n.Out[i].Type));
        }
        for (int i = 0; i < n.In.Length; i++)
        {
            var row = InRow(n, i);
            var port = n.In[i];
            bool given = node.Inputs.TryGetValue(port.Name, out var input);
            Pin(InPin(row), given && input.Linked ? InkOf(port.Type) : InkOf(port.Type) * .6f);
            if (far) continue;
            ui.Words(port.Name, row.X + 10, row.Y + 2, given ? EditorUi.Ink : EditorUi.Dim, row.Width - 12);
            if (!given || !input.Linked) Inline(n, port, given ? input : null, new Rectangle(row.X + ui.Letter * 11, row.Y, row.Width - ui.Letter * 11 - 4, row.Height - 2));
        }
    }

    /// <summary>What an input is without a link, at its row: numbers to drag and type, a colour, or what the surface gives.</summary>
    void Inline(Laid n, GraphPort port, GraphInput? given, Rectangle at)
    {
        if (port.Type == GraphType.Texture) { ui.Words("link a texture", at.X, at.Y + 2, port.Must ? EditorUi.Red : EditorUi.Dim, at.Width); return; }
        if (port.Must) { ui.Words("link it", at.X, at.Y + 2, EditorUi.Red, at.Width); return; }
        if (given == null && port.Code != null) { ui.Words(port.Says ?? port.Code, at.X, at.Y + 2, EditorUi.Dim, at.Width); return; }
        // (the end's: nothing given is the material's own)
        if (given == null && n.Node.Kind == "Output") { ui.Words("-", at.Right - ui.Letter * 2, at.Y + 2, EditorUi.Dim, at.Width); return; }
        var (v, count) = Numbers(port, given);
        if (port.Type == GraphType.Color && count >= 3) { ui.Box(new(at.X, at.Y + 2, at.Width, at.Height - 4), Shown(v)); return; }
        bool mine = live == n.Node.Id;
        for (int i = 0; i < count; i++)
        {
            var cell = new Rectangle(at.X + at.Width * i / count, at.Y, at.Width / count - 2, at.Height);
            string id = $"graph {document.Name} {n.Node.Id}.{port.Name}.{i}";
            float x = v[i];
            string format = count > 2 ? "0.#" : "0.###";
            if (!mine && !ui.TypingIn(id)) { ui.Box(cell, EditorUi.Well); var text = x.ToString(format, System.Globalization.CultureInfo.InvariantCulture); ui.Words(text, Math.Max(cell.X + 2, cell.Right - 4 - text.Length * ui.Letter), cell.Y + 2, EditorUi.Ink, cell.Width); continue; }
            if (ui.NumberIn(cell, id, "", ref x, .01f, -1e6f, 1e6f, format, help: port.Help)) { v[i] = x; Put(n.Node, port, v, count); }
        }
    }

    /// <summary>An input's numbers, and how many: those given, or the port's own.</summary>
    static (N.Vector4, int) Numbers(GraphPort port, GraphInput? given) => given is { Linked: false } g ? (g.Numbers, g.Count) : (port.Unset, Math.Max(1, ShaderGraphNodes.Width(port.Type)));

    void Put(GraphNode node, GraphPort port, N.Vector4 v, int count) { node.Inputs[port.Name] = GraphInput.Of(v, count); document.Touch(); }

    // ---------------------------------------------------------------- the mouse on it
    void Hands(EditorInput input, Laid under, bool free)
    {
        var pointer = ui.Pointer;
        bool more = input.Ctrl || input.Shift;

        // The pins, of the foremost first, a little beyond the node too.
        for (int k = laid.Count - 1; k >= 0 && free && !ui.Holding && menu == null; k--)
        {
            var n = laid[k];
            for (int i = 0; i < n.Out.Length; i++)
            {
                if (!Near(OutPin(OutRow(n, i)))) continue;
                ui.Hovers(canvas, $"{n.Out[i].Name}: {n.Out[i].Type}   drag it to an input, or to an empty place for a new node");
                if (ui.Drag("graph link", true).Pressed) { link = (n.Node.Id, n.Out[i].Name, true); return; }
            }
            for (int i = 0; i < n.In.Length; i++)
            {
                if (!Near(InPin(InRow(n, i)))) continue;
                var port = n.In[i];
                bool linked = n.Node.Inputs.TryGetValue(port.Name, out var given) && given.Linked;
                ui.Hovers(canvas, $"{port.Name}: {port.Type}{(port.Help != null ? ", " + port.Help : "")}   {(linked ? "drag: takes the link off   right click: cuts it" : "drag it to an output")}");
                if (linked && ui.RightPress) { document.Unlink(n.Node.Id, port.Name); panning = false; return; }
                if (!ui.Drag("graph link", true).Pressed) continue;
                if (linked) { document.Unlink(n.Node.Id, port.Name); link = (given.Node, given.Port, true); picked = true; }
                else link = (n.Node.Id, port.Name, false);
                return;
            }
        }
        if (link != null && menu == null)
        {
            if (!ui.Drag("graph link", false).Held) Let(under, free);
            return;
        }

        if (menu != null) return;

        // A node: taken, and all that is selected with it.
        var (pressed, held) = ui.Drag("graph node", under != null);
        if (pressed)
        {
            parameter = null;
            int id = under.Node.Id;
            if (more) { if (!selected.Remove(id)) selected.Add(id); }
            else if (!selected.Contains(id)) Select(id);
        }
        else if (held) Shift(document.File.Nodes.Where(n => selected.Contains(n.Id)), marked);
        if (under != null || held) { if (under != null && ui.Hovers(under.At) && ShaderGraphNodes.Find(under.Node.Kind) is { } kind) ui.Hovers(new(under.At.X, under.At.Y, under.At.Width, High), kind.Help); return; }

        // A comment: by its title, or its lower right corner.
        foreach (var comment in Enumerable.Reverse(document.File.Comments))
        {
            var box = OnScreen(comment);
            int i = document.File.Comments.IndexOf(comment);
            var size = ui.Drag("graph comment size " + i, free && new Rectangle(box.Right - 12, box.Bottom - 12, 14, 14).Contains(pointer));
            if (size.Held) { comment.Size = N.Vector2.Max(comment.Size + By(), new(80, ui.Row * 2)); Changed(); return; }
            var title = ui.Drag("graph comment " + i, free && new Rectangle(box.X, box.Y, box.Width, ui.Row).Contains(pointer));
            if (title.Pressed)
            {
                // (what stands in it goes along)
                if (!more) { selected.Clear(); marked.Clear(); }
                parameter = null;
                if (!marked.Contains(comment)) marked.Add(comment);
                foreach (var n in laid) if (box.Contains(n.At)) selected.Add(n.Node.Id);
            }
            if (title.Held) { if (!title.Pressed) Shift(document.File.Nodes.Where(n => selected.Contains(n.Id)), marked); return; }
        }

        // The ground: a frame round nodes.
        var ground = ui.Drag("graph ground", free);
        if (ground.Pressed) { boxFrom = OnGraph(pointer); if (!more) { selected.Clear(); marked.Clear(); } parameter = null; }
        if (!ground.Held) return;
        var from = OnScreen(boxFrom);
        var frame = new Rectangle(Math.Min((int)from.X, pointer.X), Math.Min((int)from.Y, pointer.Y), Math.Abs(pointer.X - (int)from.X), Math.Abs(pointer.Y - (int)from.Y));
        ui.Frame(frame, EditorUi.Amber);
        if (frame.Width < 3 && frame.Height < 3) return;
        foreach (var n in laid) if (n.At.Intersects(frame)) selected.Add(n.Node.Id); else if (!more) selected.Remove(n.Node.Id);
        foreach (var c in document.File.Comments) if (frame.Contains(OnScreen(c))) { if (!marked.Contains(c)) marked.Add(c); } else if (!more) marked.Remove(c);

        bool Near(Vector2 pin) { int reach = far ? 6 : 9; return Math.Abs(pointer.X - pin.X) <= reach && Math.Abs(pointer.Y - pin.Y) <= Math.Min(reach, High / 2); }
        N.Vector2 By() => new N.Vector2(ui.PointerMoved.X, ui.PointerMoved.Y) / Zoom;
        void Changed() { if (ui.PointerMoved != Point.Zero) document.Touch(); }
        void Shift(IEnumerable<GraphNode> nodes, IEnumerable<GraphComment> comments)
        {
            if (ui.PointerMoved == Point.Zero) return;
            foreach (var n in nodes) n.At += By();
            foreach (var c in comments) c.At += By();
            document.Touch();
        }
    }
    /// <summary>The link in the hand was taken off an input: let go over nothing, it is gone.</summary>
    bool picked;

    /// <summary>The link is let go: on a node's row, on nothing.</summary>
    void Let(Laid under, bool free)
    {
        var (node, port, output) = link.Value;
        bool taken = picked;
        picked = false;
        if (under == null)
        {
            // (a click on a pin is no drag to nowhere)
            if (!free || taken || laid.Find(n => n.Node.Id == node) is { } its && new Rectangle(its.At.X - 12, its.At.Y, its.At.Width + 24, its.At.Height).Contains(ui.Pointer)) link = null;
            else OpenMenu(OnGraph(ui.Pointer));
            return;
        }
        link = null;
        if (under.Node.Id == node) return;
        for (int i = 0; i < (output ? under.In.Length : under.Out.Length); i++)
        {
            if (!(output ? InRow(under, i) : OutRow(under, i)).Contains(ui.Pointer)) continue;
            if (output) Join(node, port, under.Node.Id, under.In[i].Name); else Join(under.Node.Id, under.Out[i].Name, node, port);
            return;
        }
        // On its title: the first that fits.
        Fit(under.Node, (node, port, output));
    }

    GraphType? TypeOut(int id, string port) => document.File.Node(id) is { } n && Array.Find(ShaderGraphWriter.PortsOf(document.File, n, GraphOf).Out, o => o.Name == port) is { } o ? o.Type : null;
    GraphType? TypeIn(int id, string port) => document.File.Node(id) is { } n && Array.Find(ShaderGraphWriter.PortsOf(document.File, n, GraphOf).In, o => o.Name == port) is { } o ? o.Type : null;

    void Join(int from, string output, int to, string input)
    {
        if (TypeOut(from, output) is not { } gives || TypeIn(to, input) is not { } takes) return;
        if ((gives == GraphType.Texture) != (takes == GraphType.Texture)) say(gives == GraphType.Texture ? $"{input} takes numbers: a Texture node reads a texture" : $"{input} takes a texture: a Parameter of type Texture", true);
        else if (!document.Link(from, output, to, input)) say("that would go round in a circle", true);
    }

    /// <summary>Joins a link in the hand to the first port of a node that takes it, one without a link before the others.</summary>
    void Fit(GraphNode node, (int Node, string Port, bool FromOutput) hand)
    {
        var (ins, outs) = ShaderGraphWriter.PortsOf(document.File, node, GraphOf);
        if (hand.FromOutput)
        {
            bool texture = TypeOut(hand.Node, hand.Port) == GraphType.Texture;
            var fits = ins.Where(p => (p.Type == GraphType.Texture) == texture).ToArray();
            if ((Array.Find(fits, p => !node.Inputs.TryGetValue(p.Name, out var g) || !g.Linked) ?? fits.FirstOrDefault()) is { } port) Join(hand.Node, hand.Port, node.Id, port.Name);
        }
        else if (Array.Find(outs, p => (p.Type == GraphType.Texture) == (TypeIn(hand.Node, hand.Port) == GraphType.Texture)) is { } port) Join(node.Id, port.Name, hand.Node, hand.Port);
    }

    // ---------------------------------------------------------------- the menu that adds
    sealed record Choice(string Name, string Group, string Help, Func<N.Vector2, GraphNode> Make);
    List<Choice> menu;
    Rectangle menuAt;
    N.Vector2 menuFor;
    string menuSearch = "";
    bool menuFresh;

    /// <param name="at">Where the node goes, on the graph; null: at the mouse, or in the middle.</param>
    void OpenMenu(N.Vector2? at)
    {
        coded = false;
        menuFor = at ?? (canvas.Contains(ui.Pointer) ? OnGraph(ui.Pointer) : OnGraph(new Point(canvas.X + canvas.Width / 2, canvas.Y + canvas.Height / 3)));
        menuSearch = ""; menuFresh = true;
        GraphNode Add(string kind, N.Vector2 at, string setting = null, string value = null)
        {
            var node = document.Add(kind, at);
            if (setting != null) node.Settings[setting] = value;
            return node;
        }
        menu = [];
        bool inner = document.File.Kind == ShaderGraphKind.Subgraph;
        foreach (var p in document.File.Parameters) menu.Add(new(p.Name, inner ? "Inputs" : "Parameters", p.Tooltip ?? p.Type.ToString(), to => Add("Parameter", to, "Name", p.Name)));
        foreach (var kind in ShaderGraphNodes.All)
        {
            if (kind.Special is GraphSpecial.Parameter or GraphSpecial.Subgraph || kind.Special == GraphSpecial.Output && (inner || document.File.Nodes.Exists(n => n.Kind == "Output")) || kind.Special == GraphSpecial.Result && !inner) continue;
            menu.Add(new(kind.Name, kind.Group, kind.Help, to =>
            {
                var node = Add(kind.Name, to);
                if (kind.Special == GraphSpecial.Result)
                    for (int i = 2; document.File.Nodes.Exists(n => n != node && n.Kind == "Result" && n.Setting("Name") == node.Setting("Name")); i++) node.Settings["Name"] = "Value" + i;
                return node;
            }));
        }
        foreach (string name in Names.Union(open.Keys, StringComparer.OrdinalIgnoreCase))
            if (name != document.Name && GraphOf(name) is { Kind: ShaderGraphKind.Subgraph } graph) menu.Add(new(Short(name), "Subgraphs", graph.Tooltip ?? name, to => Add("Subgraph", to, "Graph", name)));
        foreach (var type in new[] { GraphType.Float, GraphType.Float2, GraphType.Float3, GraphType.Float4, GraphType.Color, GraphType.Texture })
            menu.Add(new($"new {type} {(inner ? "input" : "parameter")}", "Parameters", "Makes one, and a node of it", to =>
            {
                var p = document.AddParameter(type);
                (parameterMade, parameterName) = (p.Name, p.Name);
                return Add("Parameter", to, "Name", p.Name);
            }));
    }
    string parameterMade;

    void Menu(Rectangle at, EditorInput input)
    {
        if (menu == null) return;
        int wide = Math.Min(at.Width, ui.Letter * 48), high = Math.Min(at.Height, ui.Row * 18);
        var place = OnScreen(menuFor);
        menuAt = new(Math.Clamp((int)place.X, at.X, Math.Max(at.X, at.Right - wide)), Math.Clamp((int)place.Y, at.Y, Math.Max(at.Y, at.Bottom - high)), wide, high);
        bool take = input.Pressed(Keys.Enter), leave = input.Pressed(Keys.Escape) || !menuFresh && input.LeftPressed && !menuAt.Contains(ui.Pointer);
        if (menuFresh) ui.TypeInto("graph menu search");
        menuFresh = false;
        ui.BeginPanel("graph menu head", new(menuAt.X, menuAt.Y, wide, ui.Row + 12), EditorUi.Bar);
        ui.Text("graph menu search", ref menuSearch, "search a node", clears: false);
        ui.EndPanel();
        ui.BeginPanel("graph menu", new(menuAt.X, menuAt.Y + ui.Row + 12, wide, high - ui.Row - 12), EditorUi.Bar);
        string wanted = menuSearch.Trim();
        // (those whose name begins so come first, then those that have it in them, then those that say it)
        int Rank(Choice c) => c.Name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) ? 0 : c.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase) ? 1
            : c.Group.Contains(wanted, StringComparison.OrdinalIgnoreCase) || c.Help.Contains(wanted, StringComparison.OrdinalIgnoreCase) ? 2 : 3;
        var found = wanted.Length == 0 ? menu : menu.Where(c => Rank(c) < 3).OrderBy(Rank).ToList();
        Choice chosen = null;
        string group = null;
        foreach (var one in found)
        {
            if (wanted.Length == 0 && one.Group != group) ui.Label(group = one.Group, EditorUi.Amber);
            if (ui.Entry(one.Name, false, EditorUi.Ink, wanted.Length > 0 ? one.Group : "", help: one.Help)) chosen = one;
        }
        if (found.Count == 0) ui.Label("no node says that");
        ui.EndPanel();
        if (take && wanted.Length > 0) chosen ??= found.FirstOrDefault();
        if (chosen != null)
        {
            var node = chosen.Make(menuFor);
            if (link is { } hand) Fit(node, hand);
            Select(node.Id);
            if (parameterMade != null) { parameter = parameterMade; parameterMade = null; }
        }
        if (chosen != null || leave) { menu = null; link = null; }
    }

    // ---------------------------------------------------------------- commands
    void AddComment()
    {
        if (coded) coded = false;
        N.Vector2 least = new(float.MaxValue), most = new(float.MinValue);
        foreach (var n in document.File.Nodes)
        {
            if (!selected.Contains(n.Id)) continue;
            var at = Lay(n).At;
            least = N.Vector2.Min(least, n.At); most = N.Vector2.Max(most, n.At + new N.Vector2(at.Width, at.Height) / Zoom);
        }
        var comment = new GraphComment();
        if (least.X <= most.X) { comment.At = least - new N.Vector2(20, ui.Row + 14); comment.Size = most - comment.At + new N.Vector2(20, 20); }
        else comment.At = canvas.Contains(ui.Pointer) ? OnGraph(ui.Pointer) : corner + new N.Vector2(60, 60);
        document.File.Comments.Add(comment);
        document.Touch();
        selected.Clear(); marked.Clear(); marked.Add(comment); parameter = null;
    }

    void Paste(string text, N.Vector2 by) => Try(() =>
    {
        var (nodes, comments) = document.Paste(text, by);
        selected.Clear(); marked.Clear();
        selected.UnionWith(nodes); marked.AddRange(comments);
        parameter = null;
    });

    bool Copy()
    {
        if (selected.Count + marked.Count == 0) return false;
        clipboard = document.Copy(selected, marked);
        pasted = 0;
        return true;
    }
    /// <summary>How often what was copied has been pasted: each lies beside the last.</summary>
    int pasted;

    void Remove()
    {
        foreach (var c in marked) document.File.Comments.Remove(c);
        document.Remove(selected);
        if (document.File.Nodes.Exists(n => n.Kind == "Output" && selected.Contains(n.Id))) say("the Output stays: a material's graph has to have it", false);
        selected.Clear(); marked.Clear();
    }

    /// <summary>The keys, while nothing is typed or dragged.</summary>
    public void Shortcuts(EditorInput input)
    {
        if (document == null) return;
        if (menu != null) return;
        if (input.Ctrl)
        {
            if (input.Pressed(Keys.S)) Save();
            if (input.Pressed(Keys.Z)) Try(input.Shift ? document.Redo : document.Undo);
            if (input.Pressed(Keys.Y)) Try(document.Redo);
            if (input.Pressed(Keys.C)) Copy();
            if (input.Pressed(Keys.X) && Copy()) Remove();
            if (input.Pressed(Keys.V) && clipboard != null) { pasted++; Paste(clipboard, new N.Vector2(30, 30) * pasted); }
            if (input.Pressed(Keys.D) && selected.Count + marked.Count > 0) Paste(document.Copy(selected, marked), new(30, 30));
            if (input.Pressed(Keys.A)) { selected.Clear(); marked.Clear(); selected.UnionWith(document.File.Nodes.Select(n => n.Id)); marked.AddRange(document.File.Comments); }
            return;
        }
        if (input.Pressed(Keys.A)) OpenMenu(null);
        if (input.Pressed(Keys.C)) AddComment();
        if (input.Pressed(Keys.Delete) && selected.Count + marked.Count > 0) Remove();
        if (input.Pressed(Keys.F)) { if (selected.Count == 1) Center(selected.First()); else unseen = true; }
        if (input.Pressed(Keys.Z)) Nearer(!far);
        if (input.Pressed(Keys.K)) picture.Lamp = !picture.Lamp;
        if (input.Pressed(Keys.Escape)) { selected.Clear(); marked.Clear(); parameter = null; }
    }

    // ---------------------------------------------------------------- what is selected, at the right
    void Fields()
    {
        if (parameter != null && document.File.Parameter(parameter) is { } p) { ParameterFields(p); return; }
        parameter = null;
        if (selected.Count == 1 && document.File.Node(selected.First()) is { } node) { NodeFields(node); return; }
        if (selected.Count == 0 && marked.Count == 1) { CommentFields(marked[0]); return; }
        if (selected.Count + marked.Count > 1) { ui.Label($"{selected.Count} NODES, {marked.Count} COMMENTS", EditorUi.Ink); ui.Label("Ctrl+C, X, D; Del; C: a comment round them"); return; }
        var file = document.File;
        ui.Label(file.Kind == ShaderGraphKind.Subgraph ? "A SUBGRAPH" : "A MATERIAL'S GRAPH", EditorUi.Ink);
        string tip = file.Tooltip ?? "";
        ui.Label("what it is for");
        if (ui.Text("graph tooltip", ref tip, "a line for the add menu", clears: false)) { file.Tooltip = tip.Length > 0 ? tip : null; document.Touch(); }
        if (file.Kind == ShaderGraphKind.Subgraph) { ui.Paragraph("Its parameters are the inputs of the node it becomes, each Result an output. The picture shows the first Result as a colour."); return; }
        if (ui.Toggle("for meshes with bones too", file.Skinned, "Builds a second effect, name.skinned.cfx")) { file.Skinned = !file.Skinned; document.Touch(); }
        ui.Label($"builds {CodexEngine.Tools.GraphBuilder.EffectOf(document.Name)}");
        if (shader?.Text != null) ui.Label($"a material of it: Alpha {shader.Alpha}, {shader.Parameters.Count} parameters");
    }

    void CommentFields(GraphComment c)
    {
        ui.Label("COMMENT", EditorUi.Ink);
        string text = c.Text;
        if (ui.Text("graph comment text", ref text, "its title", clears: false)) { c.Text = text; document.Touch(); }
    }

    /// <summary>Numbers side by side, over a strip of the colour when they are one.</summary>
    bool Cells(string id, ref N.Vector4 v, int count, bool colour, float least = -1e6f, float most = 1e6f)
    {
        if (colour) ui.Strip([Shown(v)]);
        bool any = false;
        if (count > 1) ui.Columns(count);
        for (int i = 0; i < count; i++)
        {
            float x = v[i];
            if (ui.Number(id + "." + i, count > 1 ? (colour ? "RGBA" : "XYZW")[i].ToString() : "", ref x, most - least < 100 ? (most - least) / 400 : .01f, least, most, "0.###")) { v[i] = x; any = true; }
        }
        return any;
    }

    static readonly string[] typeNames = ["Float", "Float2", "Float3", "Float4", "Color", "Texture"];
    static readonly string[] filters = ["Anisotropic", "Linear", "Point"], addresses = ["Wrap", "Clamp", "Mirror"];

    /// <summary>One of a few, as buttons; the one clicked, or null.</summary>
    string OneOf(IReadOnlyList<string> all, string now, int across)
    {
        string clicked = null;
        for (int i = 0; i < all.Count; i++)
        {
            if (i % across == 0) ui.Columns(across);
            if (ui.Button(all[i], all[i] == now) && all[i] != now) clicked = all[i];
        }
        // (a last row that is not full ends here)
        for (int i = all.Count; i % across != 0; i++) ui.Label("");
        return clicked;
    }

    void ParameterFields(GraphParameter p)
    {
        bool inner = document.File.Kind == ShaderGraphKind.Subgraph;
        ui.Label(inner ? "INPUT" : "PARAMETER", EditorUi.Ink);
        ui.Columns(3);
        if (ui.Button("NODE", help: "A node of it, on the canvas")) { var node = document.Add("Parameter", corner + new N.Vector2(60, 60)); node.Settings["Name"] = p.Name; Select(node.Id); return; }
        int at = document.File.Parameters.IndexOf(p);
        if (ui.Button("UP", help: "Before the one above it, in a material's list as well", enabled: at > 0)) { document.File.Parameters.RemoveAt(at); document.File.Parameters.Insert(at - 1, p); document.Touch(); }
        if (ui.Button("DELETE", ink: EditorUi.Red, help: "Takes it out, and the nodes of it")) { document.Remove(p); parameter = null; return; }
        ui.Label("name");
        if (!ui.TypingIn("graph parameter name")) parameterName = p.Name;
        if (ui.Text("graph parameter name", ref parameterName, "letters, digits, _", clears: false) && document.Rename(p, parameterName)) parameter = p.Name;
        if (parameterName != p.Name) ui.Label("cannot be named so: it is " + p.Name, EditorUi.Red);
        ui.Label("type");
        if (OneOf(typeNames, p.Type.ToString(), 3) is { } type) document.Retype(p, Enum.Parse<GraphType>(type));
        ui.Label("default");
        string id = $"graph parameter {document.Name} {document.File.Parameters.IndexOf(p)}";
        if (p.Type == GraphType.Texture)
        {
            string now = p.Default.Texture ?? "";
            if (now.Length > 0 && pictures.Of(System.IO.Path.Combine(project.Content, now)) is { } small) ui.Picture(small, ui.Row * 3);
            if (ui.Text(id + " file", ref now, "none: white", clears: false)) { p.Default = MaterialValue.Of(now); document.Touch(); }
            if (ui.Fold(id + " pick", "choose one") && Pick(now) is { } file) { p.Default = MaterialValue.Of(file); document.Touch(); }
            ui.Label("read");
            if (OneOf(filters, p.Filter ?? "Anisotropic", 3) is { } filter) { p.Filter = filter == "Anisotropic" ? null : filter; document.Touch(); }
            if (OneOf(addresses, p.Address ?? "Wrap", 3) is { } address) { p.Address = address == "Wrap" ? null : address; document.Touch(); }
        }
        else
        {
            var v = p.Numbers;
            int count = ShaderGraphNodes.Width(p.Type);
            float least = p.Min ?? -1e6f, most = Math.Max(least, p.Max ?? 1e6f);
            if (Cells(id, ref v, count, p.Type == GraphType.Color, least, most)) { p.Default = new MaterialValue(v, count, null); document.Touch(); }
            bool ranged = p.Min != null || p.Max != null;
            if (ui.Toggle("held in a range", ranged, "What the editor lets a material set")) { p.Min = ranged ? null : 0; p.Max = ranged ? null : 1; document.Touch(); }
            else if (ranged)
            {
                ui.Columns(2);
                float a = p.Min ?? 0, b = p.Max ?? 1;
                bool any = ui.Number(id + " min", "from", ref a, .01f, -1e6f, b, "0.###");
                any |= ui.Number(id + " max", "to", ref b, .01f, a, 1e6f, "0.###");
                if (any) { (p.Min, p.Max) = (a, b); document.Touch(); }
            }
        }
        ui.Label("what it does");
        string tip = p.Tooltip ?? "";
        if (ui.Text(id + " tip", ref tip, "a line for who sets it", clears: false)) { p.Tooltip = tip.Length > 0 ? tip : null; document.Touch(); }
    }

    /// <summary>The content folder's textures as small pictures; the one clicked, or null.</summary>
    string Pick(string now)
    {
        ui.Text("graph pick", ref pickSearch, "search textures");
        var found = project.Assets(".btex").Where(f => f.Contains(pickSearch.Trim(), StringComparison.OrdinalIgnoreCase)).Take(49).ToList();
        if (found.Count == 0) { ui.Label("no .btex texture by that name"); return null; }
        int clicked = ui.Tiles(Math.Min(48, found.Count), ui.Row * 4, i => new(pictures.Of(System.IO.Path.Combine(project.Content, found[i])), "", System.IO.Path.GetFileNameWithoutExtension(found[i]), found[i] == now, null, found[i]));
        if (found.Count > 48) ui.Label("more: search for them");
        return clicked >= 0 ? found[clicked] : null;
    }

    void NodeFields(GraphNode node)
    {
        var kind = ShaderGraphNodes.Find(node.Kind);
        ui.Label($"{node.Id}  {node.Kind}", EditorUi.Ink);
        ui.Paragraph(kind.Help + (kind.PixelOnly ? ". Pixels only: not for the Output's Offset" : ""));
        foreach (var problem in problems) if (problem.Id == node.Id) ui.Paragraph(problem.Message, EditorUi.Red);
        foreach (var setting in kind.Settings) if (Setting(node, kind, setting)) return;
        if (kind.Special == GraphSpecial.Custom && CustomPorts(node)) return;
        if (kind.Special == GraphSpecial.Ramp && Stops(node)) return;
        var (ins, _) = ShaderGraphWriter.PortsOf(document.File, node, GraphOf);
        if (ins.Length > 0) ui.Label("INPUTS", EditorUi.Ink);
        foreach (var port in ins)
        {
            bool has = node.Inputs.TryGetValue(port.Name, out var given);
            string id = $"graph field {document.Name} {node.Id}.{port.Name}";
            if (has && given.Linked)
            {
                string from = document.File.Node(given.Node) is { } source ? TitleOf(source) : "?";
                if (ui.Item($"{port.Name}: {from} . {given.Port}", false, dot: InkOf(port.Type), help: "Click: goes there")) { Select(given.Node); Center(given.Node); return; }
                continue;
            }
            if (has && ui.RightClickNext()) { node.Inputs.Remove(port.Name); document.Touch(); return; }
            ui.Label($"{port.Name}{(has ? "" : port.Must || port.Type == GraphType.Texture ? ": link it" : port.Code != null ? $": {port.Says}" : node.Kind == "Output" ? ": as the material has it" : "")}", has ? EditorUi.Amber : null);
            if (port.Must || port.Type == GraphType.Texture) continue;
            // (numbers in place of what it is by itself: on being asked)
            if (!has && (port.Code != null || node.Kind == "Output"))
            {
                if (ui.Button("SET", help: "Numbers in its place; a right click on its name takes them out again")) { var (first, wide) = Numbers(port, null); Put(node, port, first, wide); return; }
                continue;
            }
            var (v, count) = Numbers(port, has ? given : null);
            if (Cells(id, ref v, count, port.Type == GraphType.Color && count > 1)) Put(node, port, v, count);
            if (port.Type == GraphType.Any && OneOf(widths, widths[count - 1], 4) is { } width) { int now = width[0] - '0'; Put(node, port, count == 1 ? new(v.X) : v, now); }
        }
    }
    static readonly string[] widths = ["1", "2", "3", "4"];

    /// <summary>A setting's row; true when the node is another now and the rest waits for the next frame.</summary>
    bool Setting(GraphNode node, GraphNodeKind kind, GraphSetting setting)
    {
        string now = node.Setting(setting.Name), id = $"graph setting {document.Name} {node.Id} {setting.Name}";
        ui.Label(setting.Name + (setting.Help != null ? ": " + setting.Help : ""));
        void Set(string value) { if (value == setting.Default) node.Settings.Remove(setting.Name); else node.Settings[setting.Name] = value; document.Touch(); }
        if (setting.Choices != null) { if (OneOf(setting.Choices, now, setting.Choices.Length > 4 ? 4 : setting.Choices.Length) is { } one) Set(one); return false; }
        switch (kind.Special)
        {
            case GraphSpecial.Parameter:
                foreach (var p in document.File.Parameters)
                    if (ui.Item($"{p.Name} ({p.Type})", p.Name == now, dot: InkOf(p.Type))) Set(p.Name);
                if (document.File.Parameter(now) != null && ui.Button("ITS FIELDS", help: "Name, type, default, range")) { parameter = now; return true; }
                return false;
            case GraphSpecial.Subgraph:
                if (now.Length > 0 && ui.Button("OPEN IT", help: now, enabled: GraphOf(now) != null)) { Open(now); return true; }
                foreach (string name in Names.Union(open.Keys, StringComparer.OrdinalIgnoreCase))
                    if (name != document.Name && GraphOf(name)?.Kind == ShaderGraphKind.Subgraph && ui.Item(Short(name), name == now, help: name) && name != now)
                    {
                        // (what the other does not take goes)
                        foreach (string input in node.Inputs.Keys.ToArray()) if (GraphOf(name).Parameter(input) == null) node.Inputs.Remove(input);
                        Set(name);
                    }
                return false;
            case GraphSpecial.Custom:
                var lines = now.Split('\n').ToList();
                for (int i = 0; i < lines.Count; i++)
                {
                    string line = lines[i];
                    if (ui.Text(id + i, ref line, i == 0 ? "A * 2.0" : "", clears: false)) { lines[i] = line; Set(string.Join('\n', lines)); }
                }
                ui.Columns(2);
                if (ui.Button("+ LINE", help: "Lines end in a return; one without is an expression")) Set(now + "\n");
                if (ui.Button("- LINE", help: "Takes the last out", enabled: lines.Count > 1)) Set(string.Join('\n', lines.SkipLast(1)));
                return false;
            default:
                if (ui.Text(id, ref now, setting.Default, clears: false)) Set(now);
                return false;
        }
    }

    bool CustomPorts(GraphNode node)
    {
        ui.Label("its inputs", EditorUi.Ink);
        for (int i = 0; i < node.Ports.Count; i++)
        {
            var port = node.Ports[i];
            string id = $"graph port {document.Name} {node.Id} {i}", name = ui.TypingIn(id) ? portName : port.Name;
            if (ui.Text(id, ref name, "name", clears: false) && ShaderGraphFile.IsName(name) && !ShaderGraphFile.IsTaken(name) && !node.Ports.Exists(p => p != port && p.Name == name))
            {
                if (node.Inputs.Remove(port.Name, out var given)) node.Inputs[name] = given;
                port.Name = name;
                document.Touch();
            }
            if (ui.TypingIn(id)) portName = name;
            if (OneOf(typeNames, port.Type.ToString(), 6) is { } type) { port.Type = Enum.Parse<GraphType>(type); node.Inputs.Remove(port.Name); document.Touch(); }
            if (ui.Button($"TAKE {port.Name} OUT")) { node.Ports.RemoveAt(i); node.Inputs.Remove(port.Name); document.Touch(); return true; }
        }
        if (!ui.Button("+ INPUT")) return false;
        string fresh = "A";
        for (char c = 'A'; node.Ports.Exists(p => p.Name == fresh); c++) fresh = c < 'Z' ? ((char)(c + 1)).ToString() : "Input" + (node.Ports.Count + 1);
        node.Ports.Add(new() { Name = fresh });
        document.Touch();
        return true;
    }
    /// <summary>What is typed for an input's name, which may not be a name yet.</summary>
    string portName = "";

    bool Stops(GraphNode node)
    {
        var sorted = node.Stops.OrderBy(s => s.X).ToArray();
        var strip = new Color[48];
        for (int i = 0; i < strip.Length && sorted.Length > 0; i++)
        {
            float x = (i + .5f) / strip.Length;
            int next = Array.FindIndex(sorted, s => s.X > x);
            var c = next < 0 ? sorted[^1] : next == 0 ? sorted[0] : N.Vector4.Lerp(sorted[next - 1], sorted[next], (x - sorted[next - 1].X) / Math.Max(1e-5f, sorted[next].X - sorted[next - 1].X));
            strip[i] = Shown(new(c.Y, c.Z, c.W, 1));
        }
        float hit = ui.Strip(strip, "Click: a colour here");
        if (hit >= 0)
        {
            int next = Array.FindIndex(sorted, s => s.X > hit);
            var c = sorted.Length == 0 ? N.Vector4.One : next < 0 ? sorted[^1] : next == 0 ? sorted[0] : N.Vector4.Lerp(sorted[next - 1], sorted[next], (hit - sorted[next - 1].X) / Math.Max(1e-5f, sorted[next].X - sorted[next - 1].X));
            node.Stops.Add(c with { X = hit });
            document.Touch();
            return true;
        }
        for (int i = 0; i < node.Stops.Count; i++)
        {
            var s = node.Stops[i];
            string id = $"graph stop {document.Name} {node.Id} {i}";
            ui.Strip([Shown(new(s.Y, s.Z, s.W, 1))]);
            ui.Columns(5);
            bool any = ui.Number(id + "x", "at", ref s.X, .003f, 0, 1, "0.##");
            any |= ui.Number(id + "r", "R", ref s.Y, .004f, 0, 1000, "0.##");
            any |= ui.Number(id + "g", "G", ref s.Z, .004f, 0, 1000, "0.##");
            any |= ui.Number(id + "b", "B", ref s.W, .004f, 0, 1000, "0.##");
            if (ui.Button("x", help: "Takes it out", enabled: node.Stops.Count > 1)) { node.Stops.RemoveAt(i); document.Touch(); return true; }
            if (any) { node.Stops[i] = s; document.Touch(); }
        }
        return false;
    }
}
