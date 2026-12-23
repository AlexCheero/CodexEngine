using CodexEngine.Runtime.Entities;
using CodexEngine.Ui;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Editor;

/// <summary>
/// The screens and components of the game's Gum project, in place of the prefabs: their list and what the open one is made of
/// on the left, it as the game draws it in the middle, the selected instance's variables on the right. What it writes are
/// the Gum tool's own files.
/// </summary>
public sealed class LayoutView : IDisposable
{
    static readonly (string Name, float Shape)[] Shapes = [("PROJECT", 0), ("16:9", 16 / 9f), ("16:10", 1.6f), ("21:9", 21 / 9f), ("4:3", 4 / 3f)];
    /// <summary>The variables by what they are about, in the order the panel has them; the others come after.</summary>
    static readonly (string Title, string[] Names)[] Sections =
    [
        ("PLACE", ["X", "XUnits", "XOrigin", "Y", "YUnits", "YOrigin", "Rotation", "Visible"]),
        ("SIZE", ["Width", "WidthUnits", "Height", "HeightUnits", "MinWidth", "MaxWidth", "MinHeight", "MaxHeight"]),
        ("TEXT", ["Text", "Font", "FontSize", "IsBold", "IsItalic", "HorizontalAlignment", "VerticalAlignment", "OutlineThickness", "FontScale", "LineHeightMultiplier"]),
        ("COLOUR", ["Red", "Green", "Blue", "Alpha", "FillRed", "FillGreen", "FillBlue", "FillAlpha", "StrokeRed", "StrokeGreen", "StrokeBlue", "StrokeAlpha", "StrokeWidth", "IsFilled"]),
        ("CONTENTS", ["ChildrenLayout", "StackSpacing", "ClipsChildren"]),
    ];

    readonly Game game;
    readonly GraphicsDevice gpu;
    readonly EditorProject project;
    readonly EditorUi ui;
    readonly Action<string, bool> say;
    readonly LayoutProject gum;
    readonly UiStage stage;
    readonly Dictionary<string, LayoutDocument> open = new(StringComparer.Ordinal);
    LayoutDocument document;
    /// <summary>What is on the stage: the document at a revision in a state and a shape.</summary>
    (LayoutDocument Document, int Revision, LayoutState State, int Shape) shown;
    RenderTarget2D picture;
    string search = "", asked;
    readonly List<string> under = new();
    readonly HashSet<string> closed = new(StringComparer.Ordinal);
    List<(string Name, string Type)> variables = [];
    (LayoutDocument, string, int) variablesOf;
    int shape;
    float zoom, left, top;
    bool fitted = true, overwrite, bare, adding;
    double clock, looked;
    /// <summary>What a drag began from: where the numbers were, and what it pulls (-1, 0, 1 across and down; both 0: all of it).</summary>
    (float X, float Y, float Width, float Height, UiPlace Around) from;
    Point sliding;

    public string Title => document == null ? "no screen" : document.Name + (document.Dirty ? " *" : "");

    public LayoutView(Game game, EditorProject project, EditorUi ui, Action<string, bool> say, string first)
    {
        this.game = game; this.project = project; this.ui = ui; this.say = say;
        gpu = game.GraphicsDevice;
        if (project.Layouts == null) { say("no Gum project: name it in codex.project.json (\"Ui\": \"Content/UI/Game.gumx\")", true); return; }
        // (nothing of the project can be shown without it, and what Gum throws on a bad file is any exception there is)
        try
        {
            gum = new LayoutProject(project.Layouts, name => open.TryGetValue(Key(false, name), out var d) ? d : null);
            stage = new UiStage(game, gum.File);
        }
        catch (Exception e) { say($"{project.Layouts}: {e.Message}", true); gum = null; return; }
        int taken = 0;
        foreach (bool screen in (ReadOnlySpan<bool>)[true, false])
            foreach (var name in screen ? gum.Screens : gum.Components)
                if (File.Exists(UnsavedOf(screen, name)))
                    Try(() => { document = open[Key(screen, name)] = gum.Open(screen, name, File.ReadAllText(UnsavedOf(screen, name))); stage.Take(screen, name, document.Now()); taken++; });
        if (taken > 0) say($"took up {taken} screens left unsaved last time (marked): SAVE keeps the changes, RELOAD drops them", true);
        if (first != null && !gum.Screens.Contains(first) && !gum.Components.Contains(first)) { say($"no screen or component {first}", true); first = null; }
        if (first != null) Open(gum.Screens.Contains(first), first);
        else if (document == null && gum.Screens.Count + gum.Components.Count > 0) Open(gum.Screens.Count > 0, gum.Screens.Count > 0 ? gum.Screens[0] : gum.Components[0]);
    }

    static string Key(bool screen, string name) => (screen ? "screen " : "component ") + name;
    string UnsavedOf(bool screen, string name) => Path.Combine(project.UnsavedLayouts, screen ? "Screens" : "Components", name.Replace('/', Path.DirectorySeparatorChar) + (screen ? ".gusx" : ".gucx"));

    bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException) { say(e.Message, true); return false; }
    }

    void Open(bool screen, string name) => Try(() =>
    {
        document?.Settle();
        if (!open.TryGetValue(Key(screen, name), out var d)) open[Key(screen, name)] = d = gum.Open(screen, name);
        // (files it is made from may have been saved outside meanwhile)
        gum.Renew();
        document = d;
        asked = null; overwrite = adding = false; fitted = true;
    });

    // ---------------------------------------------------------------- the frame
    public void Settle() => document?.Settle();

    /// <summary>Builds what changed and draws it into the picture. Before the frame's first drawing: it changes the target.</summary>
    public void Update(Rectangle area, float dt)
    {
        if (document == null) return;
        clock += dt;
        if (clock - looked > 1 && !document.Dirty) { looked = clock; Try(() => { if (document.Outdated) { document.Reload(); say($"{document.Name}: read again, it was saved outside", false); } }); }
        var now = (document, document.Revision, document.State, shape);
        // (while something is dragged or typed the stage shows the change alone; built again it is once that ends)
        if (shown != now && !(shown.Document == document && (ui.Holding || ui.Typing)))
        {
            bool changed = shown.Document != document || shown.Revision != document.Revision;
            shown = now;
            // (Gum throws what it likes on a value it cannot use: the document stays, and undo takes it back)
            try
            {
                if (changed) { stage.Take(document.Screen, document.Name, document.Now()); }
                stage.Show(document.Screen, document.Name, Width, gum.Height, document.State.Category, document.State.Name);
            }
            catch (Exception e) { stage.Clear(); say($"Gum cannot show it: {e.Message}", true); }
        }
        if (fitted)
        {
            zoom = Math.Min(area.Width / (Width + 40), area.Height / (gum.Height + 40));
            left = (Width - area.Width / zoom) / 2; top = (gum.Height - area.Height / zoom) / 2;
        }
        if (picture == null || picture.Width != area.Width || picture.Height != area.Height)
        {
            picture?.Dispose();
            picture = new RenderTarget2D(gpu, area.Width, area.Height, false, SurfaceFormat.Color, DepthFormat.Depth24Stencil8, 0, RenderTargetUsage.PreserveContents);
        }
        stage.Draw(picture, left, top, zoom, EditorView.Ground);
    }

    float Width => Shapes[shape].Shape == 0 ? gum.Width : MathF.Round(gum.Height * Shapes[shape].Shape);

    public void Draw(Rectangle leftAt, Rectangle middle, Rectangle rightAt, EditorInput input)
    {
        if (gum == null || document == null)
        {
            ui.BeginPanel("layouts", leftAt); ui.Label("no Gum project with screens"); ui.EndPanel();
            return;
        }
        Canvas(middle, input);
        int list = leftAt.Height * 2 / 5;
        List(new Rectangle(leftAt.X, leftAt.Y, leftAt.Width, list));
        Tree(new Rectangle(leftAt.X, leftAt.Y + list, leftAt.Width, leftAt.Height - list));
        Variables(rightAt);
    }

    // ---------------------------------------------------------------- the picture and what is dragged in it
    Rectangle Pixels(Rectangle area, in UiPlace p)
    {
        int x = area.X + (int)MathF.Round((p.Left - left) * zoom), y = area.Y + (int)MathF.Round((p.Top - top) * zoom);
        return new(x, y, Math.Max(1, (int)MathF.Round(p.Width * zoom)), Math.Max(1, (int)MathF.Round(p.Height * zoom)));
    }

    void Canvas(Rectangle area, EditorInput input)
    {
        if (picture != null) ui.Picture(picture, area);
        ui.BeginPanel("canvas", area, Color.Transparent);
        ui.Outline(Pixels(area, new(0, 0, Width, gum.Height, true, false)), EditorUi.Dim);
        var mouse = ui.Mouse;
        float mx = left + (mouse.X - area.X) / zoom, my = top + (mouse.Y - area.Y) / zoom;
        bool inside = area.Contains(mouse) && !ui.Holding;
        if (inside && input.Wheel != 0)
        {
            fitted = false;
            float next = Math.Clamp(zoom * MathF.Pow(1.15f, input.Wheel / 120f), .05f, 16);
            left = mx - (mouse.X - area.X) / next; top = my - (mouse.Y - area.Y) / next; zoom = next;
        }
        bool slides = input.Mouse.MiddleButton == ButtonState.Pressed || input.Mouse.RightButton == ButtonState.Pressed;
        if (slides && (inside || sliding.X != 0) && sliding != default)
        {
            if (mouse != sliding) { fitted = false; left -= (mouse.X - sliding.X) / zoom; top -= (mouse.Y - sliding.Y) / zoom; }
            sliding = mouse;
        }
        else sliding = slides && inside ? mouse : default;

        if (inside) stage.Pick(mx, my, under);
        if (inside && under.Count > 0 && stage.Place(under[0], out var hover) && !bare) ui.Outline(Pixels(area, hover), EditorUi.Dim);
        if (document.Selected is { } selected && stage.Place(selected, out var place))
        {
            var around = stage.Around(selected);
            var at = Pixels(area, place);
            if (!bare) ui.Outline(Pixels(area, around), new Color(92, 140, 214));
            ui.Outline(at, EditorUi.Amber, 2);
            if (!place.Turned && !around.Turned)
                for (int y = -1; y <= 1; y++)
                    for (int x = -1; x <= 1; x++)
                    {
                        if (x == 0 && y == 0 || !Sizable(selected, x, y)) continue;
                        var handle = new Rectangle(at.X + at.Width * (x + 1) / 2 - 4, at.Y + at.Height * (y + 1) / 2 - 4, 9, 9);
                        ui.Paint(handle, EditorUi.Amber);
                        Pull(ui.Grab($"pull {x} {y}", handle, out var by), x, y, by, place, around, input.Ctrl);
                    }
        }
        // A click takes what is on top, another in the same place what is below that; and what is taken can be dragged on.
        var grip = ui.Grab("canvas", area, out var moved);
        if (grip == EditorUi.Grip.Pressed)
        {
            stage.Pick(mx, my, under);
            Begin();
        }
        else if (grip != EditorUi.Grip.None && Math.Abs(moved.X) + Math.Abs(moved.Y) > 3 | dragging)
        {
            if (!dragging && !under.Contains(document.Selected ?? "")) { document.Selected = under.FirstOrDefault(); Begin(); }
            dragging = true;
            if (document.Selected != null && !stage.Around(document.Selected).Turned) Drag(moved, input.Ctrl, input.Shift);
        }
        if (grip == EditorUi.Grip.Let)
        {
            if (!dragging)
            {
                int now = document.Selected == null ? -1 : under.IndexOf(document.Selected);
                document.Selected = under.Count == 0 ? null : under[(now + 1) % under.Count];
            }
            dragging = false;
        }
        if (document.State.Category.Length > 0) ui.Put($"in the state {document.State}", area.X + 8, area.Y + 6, EditorUi.Amber);
        ui.EndPanel();
    }
    bool dragging;

    float Number(string variable) => gum.Effective(document, document.State, document.Selected, variable)?.Number ?? 0;
    int Whole(string variable) => gum.Effective(document, document.State, document.Selected, variable)?.Whole ?? 0;

    void Begin()
    {
        if (document.Selected == null) return;
        from = (Number("X"), Number("Y"), Number("Width"), Number("Height"), stage.Around(document.Selected));
    }

    /// <summary>A number of the selected one, in the document and on the stage.</summary>
    void Set(string variable, float value) => Set(variable, LayoutValue.Of(value), value);

    void Set(string variable, LayoutValue value, object live)
    {
        document.Set(document.State, document.Selected, variable, value);
        if (live != null) try { stage.Set(document.Selected, variable, live); } catch (Exception e) { say($"Gum: {e.Message}", true); }
    }

    /// <summary>A dragged number: to whole pixels where it counts them, with Ctrl to tens.</summary>
    static float Round(float value, int unit, bool tens) => unit is 2 or 3 ? MathF.Round(value, 2) : tens ? MathF.Round(value / 10) * 10 : MathF.Round(value);

    void Drag(Point by, bool tens, bool straight)
    {
        if (straight) { if (Math.Abs(by.X) > Math.Abs(by.Y)) by.Y = 0; else by.X = 0; }
        int across = Whole("XUnits"), down = Whole("YUnits");
        if (by.X != 0) Set("X", Round(from.X + LayoutUnits.Moved(across, by.X / zoom, from.Around.Width), across, tens));
        if (by.Y != 0) Set("Y", Round(from.Y + LayoutUnits.Moved(down, by.Y / zoom, from.Around.Height), down, tens));
    }

    bool Sizable(string selected, int x, int y) => (x == 0 || !float.IsNaN(LayoutUnits.Grown(Whole("WidthUnits"), 1, 100))) && (y == 0 || !float.IsNaN(LayoutUnits.Grown(Whole("HeightUnits"), 1, 100)));

    /// <summary>A side or corner pulled: the other side stays where it is, whatever the origin.</summary>
    void Pull(EditorUi.Grip grip, int x, int y, Point by, UiPlace place, UiPlace around, bool tens)
    {
        if (grip == EditorUi.Grip.Pressed) { Begin(); return; }
        if (grip != EditorUi.Grip.Held) return;
        Side("X", "Width", x, by.X / zoom, from.X, from.Width, from.Around.Width);
        Side("Y", "Height", y, by.Y / zoom, from.Y, from.Height, from.Around.Height);

        void Side(string position, string size, int side, float moved, float at, float was, float parent)
        {
            if (side == 0 || moved == 0) return;
            int sizeUnit = Whole(size + "Units"), unit = Whole(position + "Units");
            float number = Round(was + LayoutUnits.Grown(sizeUnit, moved * side, parent), sizeUnit == 1 ? 2 : 0, tens);
            // (what the rounded number really adds)
            float grown = (number - was) * (sizeUnit == 1 ? parent / 100 : 1);
            Set(size, number);
            float share = LayoutUnits.Share(Whole(position + "Origin"));
            Set(position, at + LayoutUnits.Moved(unit, side > 0 ? grown * share : -grown * (1 - share), parent));
        }
    }

    // ---------------------------------------------------------------- the lists
    void List(Rectangle at)
    {
        ui.BeginPanel("layout list", at);
        ui.Text("layout search", ref search, "search, * unsaved");
        string wanted = search.Trim();
        (bool, string)? chosen = null;
        void Names(string title, bool screen, IReadOnlyList<string> names)
        {
            if (!ui.Section(title, closed: !screen, open: wanted.Length > 0)) return;
            foreach (var name in names)
            {
                bool dirty = open.TryGetValue(Key(screen, name), out var d) && d.Dirty;
                if (wanted == "*" ? !dirty : wanted.Length > 0 && !name.Contains(wanted, StringComparison.OrdinalIgnoreCase)) continue;
                if (ui.SkipRow()) continue;
                if (ui.Item(name, document.Screen == screen && document.Name == name, dirty, help: gum.PathOf(screen, name))) chosen = (screen, name);
            }
        }
        Names("SCREENS", true, gum.Screens);
        Names("COMPONENTS", false, gum.Components);
        ui.EndPanel();
        if (chosen is var (isScreen, it)) Open(isScreen, it);
    }

    void Tree(Rectangle at)
    {
        ui.BeginPanel("layout tree", at);
        if (adding) { Adding(); ui.EndPanel(); return; }
        ui.Label($"WHAT IS IN {document.Name}", EditorUi.Ink);
        ui.Columns(4);
        if (ui.Button("ADD", help: "Puts something new on the selected one, over the others")) adding = true;
        bool any = document.Selected != null;
        if (ui.Button("DELETE", help: "Deletes the selected instance (Del)", enabled: any)) Delete();
        if (ui.Button("BACK", help: "Under its neighbour, or before it in a stack (Page down)", enabled: any)) document.Move(document.Selected, -1);
        if (ui.Button("FRONT", help: "Over its neighbour, or after it in a stack (Page up)", enabled: any)) document.Move(document.Selected, 1);
        if (ui.Item(document.Name, document.Selected == null, help: "The element itself")) document.Selected = null;
        Below(null, 1);
        ui.EndPanel();
    }

    void Below(string parent, int depth)
    {
        // (a list that hangs on itself would never end)
        if (depth > 32) return;
        foreach (var one in document.Instances.ToArray())
        {
            string its = document.ParentOf(one.Name);
            // (one that hangs on a name that is not there shows where it can be mended)
            if (its != null && !document.Has(its)) its = null;
            if (its != parent) continue;
            bool holds = document.Instances.Any(i => document.ParentOf(i.Name) == one.Name), folded = closed.Contains(document.Name + "/" + one.Name);
            bool visible = gum.Effective(document, document.State, one.Name, "Visible")?.Yes != false;
            var (pressed, toggled) = ui.Branch(one.Name, depth, holds, !folded, document.Selected == one.Name, visible ? EditorUi.Ink : EditorUi.Dim, false, one.BaseType[(one.BaseType.LastIndexOf('/') + 1)..]);
            if (pressed) document.Selected = one.Name;
            if (toggled && !closed.Remove(document.Name + "/" + one.Name)) closed.Add(document.Name + "/" + one.Name);
            if (holds && !folded) Below(one.Name, depth + 1);
        }
    }

    void Adding()
    {
        ui.Label($"CLICK WHAT TO PUT ON {document.Selected ?? document.Name}", EditorUi.Amber);
        if (ui.Button("NOTHING (Esc)")) adding = false;
        string chosen = null;
        foreach (var name in (ReadOnlySpan<string>)["Container", "Text", "Sprite", "NineSlice", "Rectangle", "ColoredRectangle", "Circle"]) if (gum.Base(name) != null && ui.Item(name, false)) chosen = name;
        foreach (var name in gum.Components) if ((document.Screen || name != document.Name) && !ui.SkipRow() && ui.Item(name, false)) chosen = name;
        if (chosen == null) return;
        adding = false;
        if (!document.Screen && Within(chosen, document.Name, 0)) { say($"{chosen} has {document.Name} in it: neither would end", true); return; }
        say($"{document.Add(chosen, document.Selected)}: its name is the Gum tool's to change", false);
    }

    /// <summary>Whether an element has another in it, however deep.</summary>
    bool Within(string holder, string what, int deep)
    {
        if (holder == what) return true;
        if (deep > 16 || string.IsNullOrEmpty(holder) || !gum.Components.Contains(holder) || gum.Base(holder) is not { } made) return false;
        return Within(made.BaseType, what, deep + 1) || made.Instances.Any(i => Within(i.BaseType, what, deep + 1));
    }

    void Delete()
    {
        if (document.Kept(document.Selected) is { } why) { say(why, true); return; }
        document.Delete(document.Selected);
    }

    // ---------------------------------------------------------------- the variables
    void Variables(Rectangle at)
    {
        ui.BeginPanel("layout variables", at);
        if (ui.Fold("layout state", "STATE: " + document.State))
            foreach (var state in document.States()) if (ui.Item("  " + state, state == document.State)) document.State = state;
        string selected = document.Selected, made = document.BaseOf(selected);
        ui.Label(selected == null ? document.Name : $"{selected}: {made}", EditorUi.Ink);
        if (selected == null && document.Screen) { ui.Label("click something of it"); ui.EndPanel(); return; }
        if (variablesOf != (document, selected, document.Revision)) { variablesOf = (document, selected, document.Revision); variables = Known(selected, made); }
        Anchors(selected);
        foreach (var (title, names) in Sections)
        {
            bool any = false;
            foreach (var name in names) any |= variables.Exists(v => v.Name == name);
            if (!any || !ui.Section(title)) continue;
            foreach (var name in names) if (variables.Find(v => v.Name == name) is { Name: not null } v) Variable(selected, made, v.Name, v.Type);
            if (title == "PLACE" && selected != null) Parents(selected);
            if (title == "TEXT" && stage.LacksFont(selected)) ui.Paragraph("no font of this size and style is baked: the game shows its default one until the Gum tool opens the project and bakes it", EditorUi.Red);
        }
        if (ui.Section("ITS OWN AND THE REST", closed: made == null || !made.Contains('/')))
            foreach (var (name, type) in variables) if (!Sections.Any(s => s.Names.Contains(name))) Variable(selected, made, name, type);
        if (document.Others(document.State, selected) is > 0 and var others) ui.Paragraph($"{others} references or lists: the Gum tool shows them, here they are kept. What a reference sets wins over a value set here");
        ui.EndPanel();
    }

    List<(string Name, string Type)> Known(string selected, string made)
    {
        var known = gum.VariablesOf(made);
        // (what the file sets and the base does not name)
        foreach (var name in document.Sets(LayoutState.Default, selected).Concat(document.Sets(document.State, selected)))
            if (name is not ("Parent" or "State") && !known.Exists(k => k.Name == name)) known.Add((name, document.Get(document.State, selected, name)?.Type ?? document.Get(LayoutState.Default, selected, name)?.Type ?? "string"));
        known.RemoveAll(k => k.Name == "Parent" || selected == null && !document.Screen && document.States().Any(s => s.Category + "State" == k.Name));
        return known;
    }

    void Variable(string selected, string made, string name, string type)
    {
        bool set = document.Get(document.State, selected, name) != null;
        var value = gum.Effective(document, document.State, selected, name) ?? new LayoutValue(type, null);
        var ink = set ? EditorUi.Amber : EditorUi.Dim;
        const string Back = "Right click: as it is without this";
        if (set && ui.RightClickNext()) { document.Unset(document.State, selected, name); return; }
        string id = $"{document.Name}#{selected}.{name}";
        switch (type.TrimEnd('?'))
        {
            case "float":
            {
                float number = value.Number;
                if (ui.Number(id, name, ref number, name is "FontScale" or "LineHeightMultiplier" ? .01f : 1, -100000, 100000, "0.##", ink, Back)) Set(name, LayoutValue.Of(number) with { Type = type }, number);
                break;
            }
            case "int":
            {
                float number = value.Number;
                bool byteWide = name.EndsWith("Red") || name.EndsWith("Green") || name.EndsWith("Blue") || name.EndsWith("Alpha");
                if (ui.Number(id, name, ref number, name == "FontSize" ? .2f : 1, byteWide || name == "FontSize" ? 0 : -100000, byteWide ? 255 : 100000, "0", ink, Back)) Set(name, LayoutValue.Of((int)number, type), (int)number);
                if (name.EndsWith("Blue")) Swatch(selected, name[..^4]);
                break;
            }
            case "bool":
                if (ui.Toggle(name, value.Yes, Back, set)) Set(name, LayoutValue.Of(!value.Yes), null);
                break;
            case "string" when !name.EndsWith("State"):
            {
                string text = value.Text ?? "";
                ui.Label(name, ink);
                if (ui.Text(id, ref text, "", clears: false)) Set(name, LayoutValue.Of(text), name == "Text" ? text : null);
                break;
            }
            default:
                var names = LayoutUnits.Names(name, type);
                string now = names == null ? value.Text ?? "" : Array.Find(names, n => n.Value == value.Whole).Name ?? value.Text;
                if (names == null)
                {
                    // (a state of a component: its category's)
                    string category = name.EndsWith("State") ? name[..^5] : type;
                    var states = gum.StatesOf(made, category);
                    if (states.Count == 0) { ui.Label($"{name}: {now}"); break; }
                    if (!ui.Fold(id, $"{(set ? "* " : "")}{category}: {(now.Length > 0 ? now : "none")}")) break;
                    foreach (var state in states) if (ui.Item("  " + state, state == now, help: Back)) Set(name, LayoutValue.Of(state, type == "string" ? "string" : category), null);
                    break;
                }
                if (!ui.Fold(id, $"{(set ? "* " : "")}{name}: {now}")) break;
                foreach (var (one, words) in names) if (ui.Item("  " + words, one == value.Whole, help: Back)) Choose(selected, name, type, one);
                break;
        }
    }

    void Swatch(string selected, string prefix)
    {
        int Part(string name) => Math.Clamp(gum.Effective(document, document.State, selected, prefix + name)?.Whole ?? 255, 0, 255);
        ui.Strip([new Color(Part("Red"), Part("Green"), Part("Blue"))]);
    }

    /// <summary>Another unit or origin: the number with it is worked out anew, so that the thing stays where it is.</summary>
    void Choose(string selected, string name, string type, int value)
    {
        document.Set(document.State, selected, name, LayoutValue.Of(value, type));
        if (selected == null || !stage.Place(selected, out var place)) return;
        var around = stage.Around(selected);
        if (place.Turned || around.Turned) return;
        if (name is "XUnits" or "XOrigin" or "YUnits" or "YOrigin") Stay(name[..1], place, around);
        else if (name is "WidthUnits") Set("Width", LayoutValue.Of(LayoutUnits.SizeFor(value, place.Width, around.Width)), null);
        else if (name is "HeightUnits") Set("Height", LayoutValue.Of(LayoutUnits.SizeFor(value, place.Height, around.Height)), null);
    }

    void Stay(string axis, UiPlace place, UiPlace around)
    {
        // (in a stack or a grid the numbers are distances to neighbours)
        string parent = document.ParentOf(document.Selected);
        if (gum.Effective(document, document.State, parent, "ChildrenLayout")?.Whole is > 0) return;
        bool across = axis == "X";
        float number = across ? LayoutUnits.Position(Whole("XUnits"), Whole("XOrigin"), place.Left - around.Left, place.Width, around.Width)
            : LayoutUnits.Position(Whole("YUnits"), Whole("YOrigin"), place.Top - around.Top, place.Height, around.Height);
        if (!float.IsNaN(number)) Set(axis, LayoutValue.Of(number), null);
    }

    /// <summary>What a thing keeps its distance to when its parent grows: nine buttons, and two that make it grow along.</summary>
    void Anchors(string selected)
    {
        if (selected == null || !ui.Section("HOLDS ON TO", help: "What of its parent it keeps its distance to. It stays where it is now")) return;
        int across = Whole("XUnits") switch { 0 => 0, 6 => 1, 4 => 2, _ => -1 }, down = Whole("YUnits") switch { 1 => 0, 7 => 1, 5 => 2, _ => -1 };
        ReadOnlySpan<string> rows = ["top", "middle", "bottom"], columns = ["left", "middle", "right"];
        for (int y = 0; y < 3; y++)
        {
            ui.Columns(3);
            for (int x = 0; x < 3; x++)
                if (ui.Button(x == 1 && y == 1 ? "middle" : x == 1 ? rows[y] : y == 1 ? columns[x] : $"{rows[y]} {columns[x]}", x == across && y == down)) Anchor(x, y);
        }
        ui.Columns(2);
        if (ui.Button("grows across", Whole("WidthUnits") == 2, "Its width follows its parent's")) Grow("X", "Width", 6);
        if (ui.Button("grows down", Whole("HeightUnits") == 2, "Its height follows its parent's")) Grow("Y", "Height", 7);

        void Anchor(int x, int y)
        {
            Unit("XOrigin", "HorizontalAlignment", x); Unit("XUnits", "PositionUnitType", x switch { 0 => 0, 1 => 6, _ => 4 });
            Unit("YOrigin", "VerticalAlignment", y); Unit("YUnits", "PositionUnitType", y switch { 0 => 1, 1 => 7, _ => 5 });
            if (!stage.Place(selected, out var place) || place.Turned) return;
            Stay("X", place, stage.Around(selected)); Stay("Y", place, stage.Around(selected));
        }
        void Grow(string axis, string size, int middle)
        {
            Choose(selected, size + "Units", "DimensionUnitType", 2);
            Choose(selected, axis + "Origin", axis == "X" ? "HorizontalAlignment" : "VerticalAlignment", 1);
            Choose(selected, axis + "Units", "PositionUnitType", middle);
        }
        void Unit(string name, string type, int value) => document.Set(document.State, selected, name, LayoutValue.Of(value, type));
    }

    void Parents(string selected)
    {
        string now = document.ParentOf(selected);
        if (!ui.Fold($"{document.Name}#{selected}.Parent", "hangs on: " + (now ?? document.Name))) return;
        if (ui.Item("  " + document.Name, now == null)) Hang(null);
        foreach (var one in document.Instances.ToArray())
        {
            // (not on itself or on what hangs on it)
            string at = one.Name;
            for (int i = 0; at != null && at != selected && i < 32; i++) at = document.ParentOf(at);
            if (at == null && ui.Item("  " + one.Name, one.Name == now)) Hang(one.Name);
        }

        void Hang(string on)
        {
            if (on == null) document.Unset(LayoutState.Default, selected, "Parent"); else document.Set(LayoutState.Default, selected, "Parent", LayoutValue.Of(on));
        }
    }

    // ---------------------------------------------------------------- commands
    public void TopBar(Rectangle at)
    {
        ui.BeginPanel("layout top", at, EditorUi.Edge);
        bool any = document != null;
        ui.Columns(12);
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes {document.Path} (Ctrl+S)" : null, enabled: any)) Save();
        if (ui.Button("RELOAD", asked == "reload", "Reads the file again", enabled: any)) Reload();
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Try(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Try(document.Redo);
        if (ui.Button("WHOLE", fitted, "All of the canvas in sight (F)", enabled: any)) fitted = true;
        if (ui.Button("1:1", !fitted && zoom == 1, "A pixel for each unit", enabled: any)) { fitted = false; zoom = 1; }
        if (ui.Button("LINES", !bare, "The outlines of the parent and of what is under the mouse", enabled: any)) bare = !bare;
        for (int i = 0; i < Shapes.Length; i++) if (ui.Button(Shapes[i].Name, shape == i, "The canvas in this shape: how the layout takes to other windows", enabled: any)) shape = i;
        ui.EndPanel();
    }

    void Save()
    {
        foreach (var d in open.Values) if (d != document && d.Dirty && !d.Screen && document.Instances.Any(i => i.BaseType == d.Name)) say($"{d.Name}, which it uses, is not saved", false);
        Try(() =>
        {
            if (!document.Save(overwrite)) { overwrite = true; say($"{document.Name} was changed outside (by the Gum tool?): SAVE again writes over that, RELOAD takes it up", true); return; }
            overwrite = false; asked = null;
            Drop(document);
            say($"wrote {document.Path}", false);
        });
    }

    void Reload()
    {
        if (document.Dirty && asked != "reload") { asked = "reload"; say("unsaved changes: RELOAD again to drop them (undo brings them back)", true); return; }
        asked = null; overwrite = false;
        Try(() => { document.Reload(); Drop(document); say($"read {document.Path} again", false); });
    }

    public void Shortcuts(EditorInput input)
    {
        if (document == null) return;
        if (input.Ctrl)
        {
            if (input.Pressed(Keys.S)) Save();
            if (input.Pressed(Keys.Z)) Try(input.Shift ? document.Redo : document.Undo);
            if (input.Pressed(Keys.Y)) Try(document.Redo);
            return;
        }
        if (input.Pressed(Keys.Escape)) { if (adding) adding = false; else document.Selected = document.Selected == null ? null : document.ParentOf(document.Selected); asked = null; overwrite = false; }
        if (input.Pressed(Keys.F)) fitted = true;
        if (document.Selected == null) return;
        if (input.Pressed(Keys.Delete)) { Delete(); return; }
        if (input.Pressed(Keys.PageUp)) document.Move(document.Selected, 1);
        if (input.Pressed(Keys.PageDown)) document.Move(document.Selected, -1);
        int x = (input.Pressed(Keys.Right) ? 1 : 0) - (input.Pressed(Keys.Left) ? 1 : 0), y = (input.Pressed(Keys.Down) ? 1 : 0) - (input.Pressed(Keys.Up) ? 1 : 0);
        if (x == 0 && y == 0) return;
        Begin();
        float step = input.Shift ? 10 : 1;
        if (x != 0) Set("X", from.X + LayoutUnits.Moved(Whole("XUnits"), x * step, from.Around.Width));
        if (y != 0) Set("Y", from.Y + LayoutUnits.Moved(Whole("YUnits"), y * step, from.Around.Height));
    }

    void Drop(LayoutDocument d)
    {
        var path = UnsavedOf(d.Screen, d.Name);
        if (File.Exists(path)) Try(() => File.Delete(path));
    }

    /// <summary>Writes what is not saved where the next start takes it up.</summary>
    public void KeepUnsaved()
    {
        foreach (var d in open.Values)
            if (d.Pending() is { } text) Try(() => PrefabFile.SaveText(UnsavedOf(d.Screen, d.Name), text));
            else Drop(d);
    }

    public void Dispose() { picture?.Dispose(); stage?.Dispose(); }
}
