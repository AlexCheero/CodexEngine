using CodexEngine.Runtime.Animation;
using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>The state machine's side of the view: its parts in lists, a layer's states and the lines between them, and what is selected.</summary>
public sealed partial class AnimationView
{
    enum Part { None, Parameter, Layer, State, Transition, Mask, Limb, Look }
    /// <summary>What is selected: its kind and its place in its list. Checked where it is used: a step back may have taken it away.</summary>
    Part part;
    int item, layerAt;
    /// <summary>The state a transition is being drawn from: * for any.</summary>
    string linking;
    N.Vector2 pan = new(40, 90);

    AnimatorProgram program;
    string error;
    bool stale;
    ParameterValues parameters;
    LayerStates layers;
    readonly Pose[] kept = new Pose[AnimatorProgram.MaxLayers];
    readonly AnimatorRun run = new();
    /// <summary>What the parameters were set to and the layers were in, by name: kept while the machine is changed under them.</summary>
    readonly Dictionary<string, float> values = new();
    readonly (string State, float Phase)[] were = new (string, float)[AnimatorProgram.MaxLayers];

    AnimatorFile Its => Machine.File;
    AnimatorLayer Layer => layerAt >= 0 && layerAt < Its.Layers.Count ? Its.Layers[layerAt] : null;
    AnimatorStateData State => part == Part.State && Layer is { } l && item >= 0 && item < l.States.Count ? l.States[item] : null;
    AnimatorTransition Transition => part == Part.Transition && Layer is { } l && item >= 0 && item < l.Transitions.Count ? l.Transitions[item] : null;

    /// <summary>Another machine: nothing of the last one's stays.</summary>
    void Forget()
    {
        program = null; values.Clear(); Array.Clear(were); linking = null;
        part = Part.None; item = layerAt = 0;
        pan = new(40, 90);
    }

    void Capture()
    {
        if (program == null) return;
        values.Clear();
        for (int i = 0; i < program.Parameters.Length; i++) values[program.Parameters[i]] = parameters[i];
        for (int l = 0; l < program.LayerCount; l++) were[l] = (program.StateName(l, layers[l].State), layers[l].Phase);
    }

    /// <summary>The machine as it is now, running on from where the one before it was. One that is not whole yet says why and plays nothing.</summary>
    void Rebuild()
    {
        Capture();
        program = null; error = null;
        try
        {
            program = new AnimatorProgram(Path.GetFileName(Machine.Key), Its, SetOf(Its.Set));
            AnimatorRun.Start(program, ref parameters, ref layers);
            foreach (var (name, v) in values) if (program.Parameter(name) is >= 0 and var i) parameters[i] = v;
            for (int l = 0; l < program.LayerCount; l++)
            {
                if (were[l].State is { } state && program.StateOf(l, state) is >= 0 and var s) AnimatorRun.Play(ref layers[l], s, offset: were[l].Phase);
                if (kept[l]?.Count != program.Skeleton.Count) kept[l] = new Pose(program.Skeleton);
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException) { error = e.Message; program = null; }
    }

    /// <summary>What each layer is in, in the view's corner.</summary>
    void Playing()
    {
        if (program == null) return;
        for (int l = 0; l < program.LayerCount; l++)
        {
            ref var at = ref layers[l];
            var clips = string.Join(", ", AnimatorRun.Playing(program, ref parameters, at, l).Select(c => $"{c.Clip} {c.Weight:0.00}"));
            string from = at.From >= 0 ? $"{program.StateName(l, at.From)} > " : at.Changing ? "(cut short) > " : "";
            view.Corner($"{program.File.Layers[l].Name}: {from}{program.StateName(l, at.State)} {at.Phase:0.00}   {clips}");
        }
    }

    void Pick(Part what, int at) { Commit(); part = what; item = at; }

    void DeleteChosen()
    {
        Commit();
        var f = Its;
        switch (part)
        {
            case Part.State when State is { } s: Machine.DeleteState(Layer, s); break;
            case Part.Transition when Transition is { } t: Layer.Transitions.Remove(t); break;
            case Part.Parameter when item < f.Parameters.Count: f.Parameters.RemoveAt(item); break;
            case Part.Layer when Layer is { } l: f.Layers.Remove(l); layerAt = Math.Max(0, layerAt - 1); Displaced(); break;
            case Part.Mask when item < f.Masks.Count: f.Masks.RemoveAt(item); break;
            case Part.Limb when item < f.Limbs.Count: f.Limbs.RemoveAt(item); break;
            case Part.Look: f.Look = null; break;
            default: return;
        }
        part = Part.None;
        Touched();
    }

    // ---------------------------------------------------------------- the lists
    static readonly (char, string)[] adds = [('+', "Adds one")];

    void Parts(Rectangle at)
    {
        ui.BeginPanel("machine parts", at);
        var f = Its;
        if (ui.Section("PARAMETERS", null, "What the game sets; here by hand, to see what the machine does", adds, out char sign))
            for (int i = 0; i < f.Parameters.Count; i++)
            {
                var p = f.Parameters[i];
                ui.Columns(2);
                if (ui.Entry(p.Name, part == Part.Parameter && item == i, EditorUi.Ink, help: p.Kind.ToString())) Pick(Part.Parameter, i);
                int n = program?.Parameter(p.Name) ?? -1;
                if (n < 0) { ui.Label("-"); continue; }
                ref float v = ref parameters[n];
                switch (p.Kind)
                {
                    case ParameterKind.Bool: if (ui.Toggle(v != 0 ? "yes" : "no", v != 0)) v = v != 0 ? 0 : 1; break;
                    case ParameterKind.Trigger: if (ui.Button("FIRE", v != 0, "Set until a transition uses it up")) v = 1; break;
                    case ParameterKind.Int:
                        ui.Number("now " + i, "", ref v, .1f, -1e6f, 1e6f, "0.#");
                        if (!ui.Holding) v = MathF.Round(v);
                        break;
                    default: ui.Number("now " + i, "", ref v, .01f, -1e6f, 1e6f, "0.00"); break;
                }
            }
        if (sign == '+')
        {
            f.Parameters.Add(new() { Name = MachineDocument.FreeName("Parameter", n => f.Parameters.Exists(p => p.Name == n)) });
            Pick(Part.Parameter, f.Parameters.Count - 1); Touched();
        }

        if (ui.Section("LAYERS", null, "Each over those before it, on the bones of its mask", adds, out sign))
            for (int i = 0; i < f.Layers.Count; i++)
                if (ui.Entry(f.Layers[i].Name, layerAt == i, part == Part.Layer && layerAt == i ? EditorUi.Amber : EditorUi.Ink, i == 0 ? "" : f.Layers[i].Blend.ToString())) { Pick(Part.Layer, i); layerAt = i; linking = null; }
        if (sign == '+')
        {
            var layer = new AnimatorLayer { Name = MachineDocument.FreeName("Layer", n => f.Layers.Exists(l => l.Name == n)) };
            layer.States.Add(new() { Name = "Nothing" });
            f.Layers.Add(layer);
            layerAt = f.Layers.Count - 1;
            Pick(Part.Layer, layerAt); Touched();
        }

        if (ui.Section("MASKS", null, "Bones that layers move", adds, out sign))
            for (int i = 0; i < f.Masks.Count; i++) if (ui.Entry(f.Masks[i].Name, part == Part.Mask && item == i, EditorUi.Ink)) Pick(Part.Mask, i);
        if (sign == '+')
        {
            f.Masks.Add(new() { Name = MachineDocument.FreeName("Mask", n => f.Masks.Exists(m => m.Name == n)) });
            Pick(Part.Mask, f.Masks.Count - 1); Touched();
        }

        if (ui.Section("LIMBS", null, "Two bones and an end that the game may put somewhere (AnimatorIk)", adds, out sign))
            for (int i = 0; i < f.Limbs.Count; i++) if (ui.Entry(f.Limbs[i].Name, part == Part.Limb && item == i, EditorUi.Ink)) Pick(Part.Limb, i);
        if (sign == '+')
        {
            f.Limbs.Add(new() { Name = MachineDocument.FreeName("Limb", n => f.Limbs.Exists(l => l.Name == n)) });
            Pick(Part.Limb, f.Limbs.Count - 1); Touched();
        }
        ui.Space();
        if (ui.Entry(f.Look == null ? "no bones look at things: click to choose some" : "Look at", part == Part.Look, f.Look == null ? EditorUi.Dim : EditorUi.Ink))
        {
            if (f.Look == null) { f.Look = new(); Touched(); }
            Pick(Part.Look, 0);
        }
        ui.EndPanel();
    }

    // ---------------------------------------------------------------- the states and the lines between them
    int Wide => ui.Letter * 18;
    int High => ui.Row + 10;

    /// <summary>Where a state stands; those never put anywhere stand in rows.</summary>
    N.Vector2 PlaceOf(AnimatorLayer layer, int state) =>
        layer.States[state].At != N.Vector2.Zero || state == 0 ? layer.States[state].At : new(state % 4 * (Wide + 60), state / 4 * (High * 2 + 30));
    static readonly N.Vector2 anyPlace = new(0, -70);

    void Graph(Rectangle at)
    {
        ui.BeginPanel("machine states", at, EditorUi.Edge);
        ui.Columns(Math.Max(4, Its.Layers.Count + 4));
        for (int i = 0; i < Its.Layers.Count; i++) if (ui.Button(Its.Layers[i].Name, i == layerAt, "The layer shown")) { Commit(); layerAt = i; part = Part.None; linking = null; }
        var layer = Layer;
        if (ui.Button("ADD STATE", enabled: layer != null))
        {
            Commit();
            var middle = new N.Vector2(at.Width / 2 - Wide / 2, at.Height / 2) - pan;
            Machine.AddState(layer, "State", "", middle);
            Pick(Part.State, layer.States.Count - 1); Touched();
        }
        if (ui.Button("LINK FROM", linking != null, "Then click the state it goes to (or right click a state, then the other). Esc: not after all", enabled: State != null || linking != null)) linking = linking == null ? State.Name : null;
        if (ui.Button("PLAY STATE", help: "Puts the layer into the selected state at once", enabled: State != null && program != null && layerAt < program.LayerCount) && program.StateOf(layerAt, State.Name) is >= 0 and var go) AnimatorRun.Play(ref layers[layerAt], go, .15f);
        if (ui.Button("DELETE", help: "Del", enabled: State != null || Transition != null)) { DeleteChosen(); layer = Layer; }
        if (layer == null) { ui.EndPanel(); return; }

        var field = ui.Rest();
        Rectangle Of(N.Vector2 p) => new(field.X + (int)(p.X + pan.X), field.Y + (int)(p.Y + pan.Y), Wide, High);
        int count = layer.States.Count;
        var boxes = new Rectangle[count + 1];
        for (int i = 0; i < count; i++) boxes[i] = Of(PlaceOf(layer, i));
        boxes[count] = Of(anyPlace);
        int Box(string name) => name == "*" ? count : layer.States.FindIndex(s => s.Name == name);

        // The lines, each beside those that join the same two; taken by the head at their middle.
        int taken = -1;
        for (int i = 0; i < layer.Transitions.Count; i++)
        {
            var t = layer.Transitions[i];
            int from = Box(t.From), to = Box(t.To);
            if (from < 0 || to < 0) continue;
            int among = 0;
            for (int k = 0; k < i; k++) if (layer.Transitions[k].From == t.From && layer.Transitions[k].To == t.To) among++;
            Vector2 a = V(boxes[from].Center), b = V(boxes[to].Center);
            if (from == to) { a = new(boxes[from].Right - 30 - among * 24, boxes[from].Y - 14); b = a + new Vector2(20, 0); }
            else
            {
                var along = Vector2.Normalize(b - a + new Vector2(.01f, 0));
                var beside = new Vector2(-along.Y, along.X) * (9 + among * 14);
                a += beside; b += beside;
            }
            bool on = part == Part.Transition && item == i;
            bool goes = program != null && layerAt < program.LayerCount && layers[layerAt].From >= 0 && program.StateName(layerAt, layers[layerAt].From) == t.From && program.StateName(layerAt, layers[layerAt].State) == t.To;
            var middle = (a + b) / 2;
            bool over = ui.Hovers(new Rectangle((int)middle.X - 9, (int)middle.Y - 9, 18, 18), $"{t.From} to {t.To}: {Says(t)}");
            ui.Arrow(a, b, on ? EditorUi.Amber : goes ? new Color(120, 210, 110) : over ? EditorUi.Ink : EditorUi.Dim, on || goes ? 3 : 2);
            if (over) taken = i;
        }

        for (int i = 0; i <= count; i++)
        {
            var box = boxes[i];
            bool any = i == count, on = !any && part == Part.State && item == i;
            string name = any ? "ANY STATE" : layer.States[i].Name;
            bool current = !any && program != null && layerAt < program.LayerCount && program.StateName(layerAt, layers[layerAt].State) == name;
            bool over = ui.Hovers(box, any ? "Right click, then a state: a transition from whichever it is in" : "drag: move it   right click, then another: a transition to that one");
            if (over) taken = -1;
            if (over && ui.RightPressed) { Commit(); linking = any ? "*" : name; }
            var (pressed, held) = ui.Drag("state " + i, over);
            if (pressed)
            {
                if (linking != null && !any)
                {
                    Commit();
                    var made = Machine.AddTransition(layer, linking, name);
                    linking = null;
                    Pick(Part.Transition, layer.Transitions.IndexOf(made)); Touched();
                }
                else if (!any) Pick(Part.State, i);
            }
            else if (held && !any && ui.PointerMoved != Point.Zero)
            {
                layer.States[i].At = PlaceOf(layer, i) + new N.Vector2(ui.PointerMoved.X, ui.PointerMoved.Y);
                document.Touch();
            }
            ui.Box(box, on ? EditorUi.On : over ? EditorUi.Over : EditorUi.Bar);
            if (current)
            {
                float phase = layers[layerAt].Phase;
                ui.Box(new(box.X, box.Bottom - 4, (int)(box.Width * Math.Clamp(phase - MathF.Floor(phase), 0, 1)), 4), new Color(120, 210, 110));
            }
            bool first = !any && (layer.Default == name || layer.Default.Length == 0 && i == 0);
            ui.Frame(box, linking == (any ? "*" : name) ? EditorUi.Red : first ? EditorUi.Amber : EditorUi.Over, first ? 2 : 1);
            ui.Words(name, box.X + 8, box.Y + 6, any ? EditorUi.Dim : EditorUi.Ink, box.Width - 12);
        }
        if (linking != null && Box(linking) is >= 0 and var source) ui.Stroke(V(boxes[source].Center), V(ui.Pointer), EditorUi.Red);
        var (empty, sliding) = ui.Drag("states", ui.Hovers(field));
        if (empty)
        {
            if (taken >= 0) Pick(Part.Transition, taken); else Pick(Part.None, 0);
            linking = null;
        }
        else if (sliding) pan += new N.Vector2(ui.PointerMoved.X, ui.PointerMoved.Y);
        ui.EndPanel();
    }

    static Vector2 V(Point p) => new(p.X, p.Y);

    static string Says(AnimatorTransition t)
    {
        var all = t.When.Select(w => w.Is switch
        {
            TestKind.True => w.Parameter, TestKind.False => "not " + w.Parameter,
            _ => $"{w.Parameter} {w.Is switch { TestKind.Greater => ">", TestKind.Less => "<", TestKind.Equal => "=", _ => "is not" }} {w.Value:0.##}",
        }).ToList();
        if (t.ExitTime >= 0) all.Insert(0, $"at {t.ExitTime:0.##} of it");
        return all.Count == 0 ? "never: it needs a condition or an exit time" : string.Join(" and ", all);
    }

    // ---------------------------------------------------------------- what is selected
    void MachineFields()
    {
        if (error != null) ui.Paragraph(error, EditorUi.Red);
        var f = Its;
        switch (part)
        {
            case Part.Parameter when item < f.Parameters.Count: ParameterFields(f.Parameters[item]); break;
            case Part.Layer when Layer != null: LayerFields(Layer); break;
            case Part.State when State is { } s: StateFields(Layer, s); break;
            case Part.Transition when Transition is { } t: TransitionFields(Layer, t); break;
            case Part.Mask when item < f.Masks.Count: MaskFields(f.Masks[item]); break;
            case Part.Limb when item < f.Limbs.Count: LimbFields(f.Limbs[item]); break;
            case Part.Look when f.Look != null: LookFields(f.Look); break;
            default: FileFields(f); break;
        }
    }

    IEnumerable<string> ParameterNames(bool numbers = false) => Its.Parameters.Where(p => !numbers || p.Kind is ParameterKind.Float or ParameterKind.Int).Select(p => p.Name);
    IEnumerable<string> Bones => program?.Skeleton.Names.ToArray() ?? (TrySet()?.Skeleton.Names.ToArray() ?? []);
    /// <summary>The machine's set, also while the machine itself is not whole.</summary>
    AnimationSet TrySet() { try { return SetOf(Its.Set); } catch (Exception e) when (e is IOException or InvalidDataException) { return null; } }

    void FileFields(AnimatorFile f)
    {
        ui.Label("MACHINE", EditorUi.Ink);
        if (Pick("set", "Set", ref f.Set, project.Assets(AnimationSet.Extension).Select(s => s[..^AnimationSet.Extension.Length]))) { Undress(); Touched(); }
        ui.Label("Note");
        if (ui.Text("machine note", ref f.Note, "what it is for", clears: false)) Touched();
        MeshChoice();
        ui.Space();
        ui.Paragraph("Click a state or the head of a line below the picture, or a part on the left. Set the parameters on the left and see what the machine does.");
    }

    void ParameterFields(AnimatorParameter p)
    {
        ui.Label("PARAMETER", EditorUi.Ink);
        Name("parameter name " + item, p.Name, n => Its.Parameters.Exists(o => o != p && o.Name == n), to => { Rename(p.Name, to); Machine.RenameParameter(p, to); Touched(); });
        if (Choose("parameter kind", "Kind", ref p.Kind)) Touched();
        if (p.Kind == ParameterKind.Bool) { if (ui.Toggle("On at the start", p.Value != 0)) { p.Value = p.Value != 0 ? 0 : 1; Touched(); } }
        else if (p.Kind != ParameterKind.Trigger && ui.Number("parameter start", "At the start", ref p.Value, .01f, -1e6f, 1e6f)) Touched();
        if (ui.Button("DELETE", help: "Del")) DeleteChosen();
    }
    /// <summary>The value set by hand goes along with the name.</summary>
    void Rename(string was, string to) { Capture(); program = null; if (values.Remove(was, out float v)) values[to] = v; }

    void LayerFields(AnimatorLayer l)
    {
        ui.Label("LAYER", EditorUi.Ink);
        Name("layer name " + layerAt, l.Name, n => Its.Layers.Exists(o => o != l && o.Name == n), to => { l.Name = to; Touched(); });
        if (layerAt > 0)
        {
            if (Choose("layer blend", "Blend", ref l.Blend, "Override: in place of what is under it; Additive: its difference on top (additive clips)")) Touched();
            if (Pick("layer mask", "Mask", ref l.Mask, Its.Masks.Select(m => m.Name), "the whole body")) Touched();
        }
        if (ui.Number("layer weight", "Weight", ref l.Weight, .005f, 0, 1)) Touched();
        if (Pick("layer weight by", "Times parameter", ref l.WeightParameter, ParameterNames(), "none")) Touched();
        if (Pick("layer default", "Starts in", ref l.Default, l.States.Select(s => s.Name), "the first state")) Touched();
        ui.Columns(3);
        if (ui.Button("UP", help: "Before the one above it", enabled: layerAt > 0)) MoveLayer(-1);
        if (ui.Button("DOWN", help: "Over the one below it", enabled: layerAt + 1 < Its.Layers.Count)) MoveLayer(1);
        if (ui.Button("DELETE", help: "Del", enabled: Its.Layers.Count > 1)) DeleteChosen();
    }

    void MoveLayer(int by)
    {
        var l = Layer;
        Its.Layers.RemoveAt(layerAt);
        Its.Layers.Insert(layerAt += by, l);
        Displaced();
        Touched();
    }
    /// <summary>What a layer was in is known by its place: with those changed, all start again.</summary>
    void Displaced() { Capture(); program = null; Array.Clear(were); }

    void StateFields(AnimatorLayer l, AnimatorStateData s)
    {
        ui.Label("STATE", EditorUi.Ink);
        Name($"state name {layerAt} {item}", s.Name, n => n == "*" || l.States.Exists(o => o != s && o.Name == n), to => { Capture(); program = null; if (layerAt < were.Length && were[layerAt].State == s.Name) were[layerAt].State = to; Machine.RenameState(l, s, to); Touched(); });
        if (ui.Number("state speed", "Speed", ref s.Speed, .005f, -10, 10)) Touched();
        if (Pick("state speed by", "Times parameter", ref s.SpeedParameter, ParameterNames(true), "none")) Touched();
        bool first = l.Default == s.Name || l.Default.Length == 0 && l.States[0] == s;
        ui.Columns(2);
        if (ui.Button("START HERE", first, "The layer starts in this state")) { l.Default = s.Name; Touched(); }
        if (ui.Button("DELETE", help: "With its transitions (Del)")) { DeleteChosen(); return; }
        if (ui.Section("WHAT IT PLAYS")) Motion("m", "", s.Motion, l);
        if (!ui.Section("TRANSITIONS FROM IT")) return;
        for (int i = 0; i < l.Transitions.Count; i++)
            if (l.Transitions[i].From == s.Name && ui.Entry("to " + l.Transitions[i].To, false, EditorUi.Ink, help: Says(l.Transitions[i]))) { Pick(Part.Transition, i); return; }
    }

    /// <summary>What a state plays, or a child of a blend: a clip, or a blend of more.</summary>
    void Motion(string id, string path, AnimatorMotion m, AnimatorLayer layer)
    {
        if (Choose(id + ".kind", "Kind", ref m.Kind, "Clip: one; Blend1D: by a number; Blend2D, Directional2D: by two; Direct: each by its own parameter")) Touched();
        if (m.Kind == MotionKind.Clip)
        {
            var clips = TrySet()?.Clips.Where(c => c.Additive == (layer.Blend == LayerBlend.Additive)).Select(c => c.Name) ?? [];
            if (Pick(id + ".clip", "Clip", ref m.Clip, clips, "none: what is under the layer shows")) Touched();
            return;
        }
        bool flat = m.Kind is MotionKind.Blend2D or MotionKind.Directional2D;
        if (m.Kind != MotionKind.Direct && Pick(id + ".x", flat ? "Across by" : "By", ref m.X, ParameterNames(true))) Touched();
        if (flat && Pick(id + ".y", "Up by", ref m.Y, ParameterNames(true))) Touched();
        if (flat) Plane(id, m);
        else if (m.Kind == MotionKind.Blend1D) Line(id, m);
        if (ui.Button("ADD A CHILD"))
        {
            float far = m.Children.Count == 0 ? 0 : m.Children.Max(c => c.At.X) + 1;
            m.Children.Add(new() { At = new(far, 0) });
            Touched();
        }
        for (int i = 0; i < m.Children.Count; i++)
        {
            var c = m.Children[i];
            string its = $"{path}{i + 1}", at = $"{id}.{i}";
            bool shows = ui.Section($"CHILD {its}", null, c.Motion.Kind == MotionKind.Clip ? c.Motion.Clip : c.Motion.Kind.ToString(), [('x', "Takes it out")], out char sign);
            if (sign == 'x') { m.Children.RemoveAt(i--); Touched(); continue; }
            if (!shows) continue;
            if (m.Kind == MotionKind.Direct) { if (Pick(at + ".by", "Weight by", ref c.Parameter, ParameterNames(true))) Touched(); }
            else if (ui.Number(at + ".x", "At", ref c.At.X, .01f, -1e5f, 1e5f)) Touched();
            if (flat && ui.Number(at + ".y", "Up", ref c.At.Y, .01f, -1e5f, 1e5f)) Touched();
            if (ui.Number(at + ".speed", "Speed", ref c.Speed, .005f, .01f, 10, help: "Of this child alone; all are played in step")) Touched();
            Motion(at, its + ".", c.Motion, layer);
        }
    }

    /// <summary>The value a blend is taken at now, to be set by dragging in its picture.</summary>
    ref float Now(string parameter, ref float none)
    {
        if (program?.Parameter(parameter) is >= 0 and var i) return ref parameters[i];
        return ref none;
    }

    void Line(string id, AnimatorMotion m)
    {
        if (m.Children.Count == 0) return;
        var field = ui.Field(ui.Row * 2);
        float least = m.Children.Min(c => c.At.X), most = Math.Max(m.Children.Max(c => c.At.X), least + 1e-3f), none = 0;
        float X(float v) => field.X + 12 + (field.Width - 24) * (v - least) / (most - least);
        ref float now = ref Now(m.X, ref none);
        foreach (var c in m.Children) ui.Box(new((int)X(c.At.X) - 3, field.Y + 6, 6, field.Height - 12), EditorUi.Dim);
        if (ui.Drag(id + ".line", ui.Hovers(field, "drag: sets the parameter")).Held) now = least + Math.Clamp((ui.Pointer.X - field.X - 12f) / (field.Width - 24), 0, 1) * (most - least);
        ui.Box(new((int)X(Math.Clamp(now, least, most)) - 1, field.Y, 3, field.Height), EditorUi.Amber);
    }

    void Plane(string id, AnimatorMotion m)
    {
        if (m.Children.Count == 0) return;
        var field = ui.Field(ui.Row * 9);
        // (round the middle, so that it does not slide about while a child is dragged: the reach is a whole step)
        float reach = 1, none = 0, nil = 0;
        foreach (var c in m.Children) reach = Math.Max(reach, Math.Max(Math.Abs(c.At.X), Math.Abs(c.At.Y)));
        reach = MathF.Ceiling(reach * 1.1f);
        float unit = (Math.Min(field.Width, field.Height) - 24) / (2 * reach);
        var middle = V(field.Center);
        Vector2 At(N.Vector2 p) => middle + new Vector2(p.X, -p.Y) * unit;
        N.Vector2 Of(Point p) => new((p.X - middle.X) / unit, -(p.Y - middle.Y) / unit);
        ui.Box(new((int)middle.X, field.Y, 1, field.Height), EditorUi.Bar);
        ui.Box(new(field.X, (int)middle.Y, field.Width, 1), EditorUi.Bar);
        for (int i = 0; i < m.Children.Count; i++)
        {
            var c = m.Children[i];
            var p = At(c.At);
            var box = new Rectangle((int)p.X - 6, (int)p.Y - 6, 12, 12);
            bool over = ui.Hovers(box, $"{i + 1}: {c.Motion.Clip}: drag it");
            var (pressed, held) = ui.Drag($"{id}.{i}.dot", over);
            if (held && !pressed && ui.PointerMoved != Point.Zero)
            {
                var to = Of(ui.Pointer);
                c.At = new(Math.Clamp(to.X, -reach, reach), Math.Clamp(to.Y, -reach, reach));
                Touched();
            }
            ui.Box(box, over || held ? EditorUi.Ink : EditorUi.On);
            ui.Words((i + 1).ToString(), box.Right + 2, box.Y - 2, EditorUi.Dim, ui.Letter * 3);
        }
        ref float x = ref Now(m.X, ref none);
        ref float y = ref Now(m.Y, ref nil);
        if (ui.Drag(id + ".plane", ui.Hovers(field, "drag: sets the two parameters")).Held)
        {
            var to = Of(ui.Pointer);
            x = Math.Clamp(to.X, -reach, reach); y = Math.Clamp(to.Y, -reach, reach);
        }
        var here = At(new(x, y));
        ui.Frame(new((int)here.X - 5, (int)here.Y - 5, 11, 11), EditorUi.Amber, 2);
    }

    void TransitionFields(AnimatorLayer l, AnimatorTransition t)
    {
        ui.Label("TRANSITION", EditorUi.Ink);
        ui.Paragraph($"{(t.From == "*" ? "any state" : t.From)} to {t.To}: {Says(t)}");
        var states = l.States.Select(s => s.Name);
        if (Pick("transition from", "From", ref t.From, states.Prepend("*"))) Touched();
        if (Pick("transition to", "To", ref t.To, states)) Touched();
        if (ui.Number("transition time", "Blended over", ref t.Duration, .002f, 0, 10, help: "Seconds")) Touched();
        if (ui.Toggle("Only at a share of the state", t.ExitTime >= 0, "Else at any time its conditions hold")) { t.ExitTime = t.ExitTime >= 0 ? -1 : 1; Touched(); }
        if (t.ExitTime >= 0 && ui.Number("transition exit", "At", ref t.ExitTime, .005f, 0, 100, help: "1: as the state is through once")) Touched();
        if (ui.Number("transition offset", "Starts the new one at", ref t.Offset, .005f, 0, 1, help: "The share of the new state it begins at")) Touched();
        if (Choose("transition interrupt", "Cut short by", ref t.Interrupt, "Whose transitions may cut this one short: the state left, the one gone to, both")) Touched();
        if (ui.Section("CONDITIONS, ALL OF THEM", null, null, adds, out char sign))
            for (int i = 0; i < t.When.Count; i++)
            {
                var w = t.When[i];
                if (Pick($"when {i}", "When", ref w.Parameter, ParameterNames()))
                {
                    var kind = Its.Parameters.Find(p => p.Name == w.Parameter)?.Kind;
                    if (kind is ParameterKind.Bool or ParameterKind.Trigger) { w.Is = TestKind.True; w.Value = 0; } else if (w.Is is TestKind.True or TestKind.False) w.Is = TestKind.Greater;
                    Touched();
                }
                if (Choose($"when {i} is", "Is", ref w.Is)) Touched();
                if (w.Is is not (TestKind.True or TestKind.False) && ui.Number($"when {i} than", "Than", ref w.Value, .01f, -1e6f, 1e6f)) Touched();
                if (ui.Button("TAKE IT OUT")) { t.When.RemoveAt(i--); Touched(); }
                ui.Space();
            }
        if (sign == '+')
        {
            var p = Its.Parameters.FirstOrDefault();
            t.When.Add(new() { Parameter = p?.Name ?? "", Is = p?.Kind is ParameterKind.Bool or ParameterKind.Trigger ? TestKind.True : TestKind.Greater });
            Touched();
        }
        if (ui.Button("DELETE", help: "Del")) DeleteChosen();
    }

    void MaskFields(AnimatorMask m)
    {
        ui.Label("MASK", EditorUi.Ink);
        Name("mask name " + item, m.Name, n => Its.Masks.Exists(o => o != m && o.Name == n), to => { Machine.RenameMask(m, to); Touched(); });
        ui.Paragraph("Each branch is a bone and all that hangs under it. A later one within an earlier one's takes its place.");
        if (ui.Section("BRANCHES", null, null, adds, out char sign))
            for (int i = 0; i < m.Branches.Count; i++)
            {
                var b = m.Branches[i];
                if (Pick($"branch {i}", "From bone", ref b.Bone, Bones)) Touched();
                if (ui.Number($"branch {i} weight", "Weight", ref b.Weight, .005f, 0, 1)) Touched();
                if (ui.Button("TAKE IT OUT")) { m.Branches.RemoveAt(i--); Touched(); }
                ui.Space();
            }
        if (sign == '+') { m.Branches.Add(new() { Bone = Bones.FirstOrDefault() ?? "" }); Touched(); }
        if (ui.Button("DELETE", help: "Del")) DeleteChosen();
    }

    void LimbFields(AnimatorLimb l)
    {
        ui.Label("LIMB", EditorUi.Ink);
        Name("limb name " + item, l.Name, n => Its.Limbs.Exists(o => o != l && o.Name == n), to => { l.Name = to; Touched(); });
        if (Pick("limb upper", "Upper", ref l.Upper, Bones)) Touched();
        if (Pick("limb lower", "Lower", ref l.Lower, Bones)) Touched();
        if (Pick("limb end", "End", ref l.End, Bones)) Touched();
        Vector("limb pole", "The way it bends (0: as the animation has it)", ref l.Pole);
        if (ui.Button("DELETE", help: "Del")) DeleteChosen();
    }

    void LookFields(AnimatorLook l)
    {
        ui.Label("LOOK AT", EditorUi.Ink);
        ui.Paragraph("The bones that turn to a point the game gives, from the lowest up: each takes its share of what is left.");
        if (ui.Number("look limit", "Degrees at most", ref l.Limit, .2f, 0, 180)) Touched();
        Vector("look forward", "Where the last bone looks at rest", ref l.Forward);
        if (ui.Section("BONES", null, null, adds, out char sign))
            for (int i = 0; i < l.Bones.Count; i++)
            {
                var b = l.Bones[i];
                if (Pick($"look {i}", "Bone", ref b.Bone, Bones)) Touched();
                if (ui.Number($"look {i} share", "Share", ref b.Share, .005f, 0, 1)) Touched();
                if (ui.Button("TAKE IT OUT")) { l.Bones.RemoveAt(i--); Touched(); }
                ui.Space();
            }
        if (sign == '+') { l.Bones.Add(new() { Bone = Bones.FirstOrDefault() ?? "" }); Touched(); }
        if (ui.Button("DELETE", help: "Del")) DeleteChosen();
    }

    void Vector(string id, string label, ref N.Vector3 v)
    {
        ui.Label(label);
        ui.Columns(3);
        if (ui.Number(id + ".x", "X", ref v.X, .01f, -1, 1)) Touched();
        if (ui.Number(id + ".y", "Y", ref v.Y, .01f, -1, 1)) Touched();
        if (ui.Number(id + ".z", "Z", ref v.Z, .01f, -1, 1)) Touched();
    }
}
