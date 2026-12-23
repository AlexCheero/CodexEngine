using System.Reflection;
using CodexEngine.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// The project's particle effects, in place of the prefabs: the effects and the open one's emitters on the left, the effect
/// playing in the middle (on the GPU, by the same <see cref="ParticleSystem"/> the game has), the selected emitter's fields on
/// the right. A change shows at once, on the particles already flying too.
/// </summary>
public sealed class ParticleView : IDisposable
{
    /// <summary>A field as the panel shows it.</summary>
    sealed record Row(FieldInfo Field, ParticleFieldAttribute Says);

    static Row[] RowsOf(Type type) => type.GetFields(BindingFlags.Public | BindingFlags.Instance)
        .Select(f => new Row(f, f.GetCustomAttribute<ParticleFieldAttribute>())).Where(r => r.Says != null).ToArray();
    static readonly Row[] emitterRows = RowsOf(typeof(ParticleEmitter)), previewRows = RowsOf(typeof(ParticlePreview));
    static readonly ParticleEmitter plainEmitter = new();
    static readonly ParticlePreview plainPreview = new();
    /// <summary>The name the open effect has in <see cref="library"/>, whatever its key.</summary>
    const string Playing = "open";

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly EditorView view;
    readonly Action<string, bool> say;
    readonly ParticleLibrary library = new();
    readonly ParticleSystem system;
    readonly Dictionary<string, ParticleDocument> open = new(StringComparer.Ordinal);
    ParticleDocument document;
    string[] keys;
    string search = "", freshKey = "", asked;
    /// <summary>The emitter whose fields were copied.</summary>
    ParticleEmitter copied;
    int effect;
    bool paused, stale, alone, ground = true, circling, sorted;
    float pace = 1, sincePlay, clock;

    public string Title => document == null ? "no effect" : document.Key + (document.Dirty ? " *" : "");
    /// <summary>The unsaved changes are there.</summary>
    public bool Any => document != null;

    /// <param name="mode">Where the particles are moved at first.</param>
    public ParticleView(GraphicsDevice gpu, EditorProject project, EditorUi ui, EditorView view, Action<string, bool> say, string first, ParticleMode mode)
    {
        this.project = project; this.ui = ui; this.view = view; this.say = say;
        system = new ParticleSystem(gpu, library, 32768, name => Texture(gpu, name)) { Mode = mode };
        keys = ParticleLibrary.Keys(project.Particles);
        int taken = 0;
        foreach (var key in ParticleLibrary.Keys(project.UnsavedParticles))
            Try(() =>
            {
                document = open[key] = new ParticleDocument(project.Particles, key, File.ReadAllText(ParticleLibrary.PathOf(project.UnsavedParticles, key)));
                taken++;
            });
        if (taken > 0) say($"took up {taken} effects left unsaved last time (marked): SAVE keeps the changes, RELOAD drops them", true);
        if (first != null && !keys.Contains(first) && !open.ContainsKey(first)) { say($"no particle effect {first}", true); first = null; }
        first ??= document?.Key ?? keys.FirstOrDefault();
        if (first != null) Open(first);
    }

    string PathOf(string texture) => Path.Combine(project.Particles, texture.Trim());

    /// <summary>The texture an emitter names, for as long as the editor runs; null, and said, when it does not read.</summary>
    Texture2D Texture(GraphicsDevice gpu, string name)
    {
        Texture2D texture = null;
        Try(() => texture = TexturePreparation.Load(gpu, PathOf(name), TextureUse.Colour, null));
        return texture;
    }

    bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        { say(e.Message, true); return false; }
    }

    public void Open(string key) => Try(() =>
    {
        document?.Settle();
        if (!open.TryGetValue(key, out var d)) open[key] = d = new ParticleDocument(project.Particles, key);
        document = d;
        asked = null;
        Restart();
        Frame();
    });

    public void Frame()
    {
        if (document == null) return;
        var p = document.Effect.Preview;
        float reach = 1;
        foreach (var e in document.Effect.Emitters)
        {
            // (about how far its particles get, and how big)
            float life = e.Life.Max * p.Life, drag = Math.Max(e.Drag, .01f);
            float speed = (e.Speed.Max + e.Scatter.Max + Math.Abs(e.Rise.Max) + e.Outward.Max) * p.Speed + p.Velocity.Length() * Math.Abs(e.Inherit);
            reach = Math.Max(reach, (e.Extent * p.Extent).Length() + e.Offset.Length() + speed * (1 - MathF.Exp(-drag * life)) / drag * .6f + e.Size.Max * p.Size);
        }
        view.Frame((new N.Vector3(p.Position.X, p.Position.Y + reach * .3f, p.Position.Z), Math.Min(reach, 25)));
    }

    /// <summary>Takes what flies away and plays the effect anew.</summary>
    public void Restart()
    {
        system.Clear();
        sincePlay = float.MaxValue;
        stale = true;
    }

    // ---------------------------------------------------------------- the frame
    /// <summary>Moves the effect on. Before the frame's first drawing: it dispatches.</summary>
    public void Update(float dt)
    {
        if (document == null) return;
        if (stale)
        {
            stale = false;
            Try(() => effect = library.Set(Playing, Shown()));
        }
        float step = paused ? 0 : Math.Min(dt, .1f) * pace;
        clock += step;
        if (!paused)
        {
            var spawn = Spawn();
            var every = document.Effect.Preview.Every;
            sincePlay += step;
            if (sincePlay == float.MaxValue || sincePlay > 1e6f || every > 0 && sincePlay >= every) { sincePlay = 0; system.Play(effect, spawn); }
            if (step > 0) system.Stream(effect, spawn, step);
        }
        system.Update(step);
        if (sorted) system.Sort(view.ViewMatrix * view.Projection);
    }

    /// <summary>The effect as it plays: whole, or the selected emitter alone.</summary>
    ParticleEffect Shown()
    {
        // (a texture's name half typed is no texture yet, and would take a place among the library's)
        bool Missing(ParticleEmitter e) => e.Texture.Length > 0 && !File.Exists(PathOf(e.Texture));
        ParticleEmitter Ready(ParticleEmitter e)
        {
            if (!Missing(e)) return e;
            e = ParticleJson.Copy(e);
            e.Texture = "";
            return e;
        }
        bool one = alone && document.Emitter != null;
        if (!one && !document.Effect.Emitters.Exists(Missing)) return document.Effect;
        var only = new ParticleEffect { Cpu = document.Effect.Cpu };
        if (one) only.Emitters.Add(Ready(document.Emitter)); else only.Emitters.AddRange(document.Effect.Emitters.Select(Ready));
        return only;
    }

    ParticleSpawn Spawn()
    {
        var spawn = document.Effect.Preview.Spawn(ground ? 0 : float.NegativeInfinity);
        if (circling)
        {
            // Round a circle 4 m across at 3 m/s, as something that moves carries it.
            float a = clock * 1.5f;
            spawn.Position += new Vector3(MathF.Cos(a), 0, MathF.Sin(a)) * 2;
            spawn.Velocity += new Vector3(-MathF.Sin(a), 0, MathF.Cos(a)) * 3;
        }
        return spawn;
    }

    /// <summary>The view's contents, into its viewport.</summary>
    public void Scene()
    {
        view.Grid(4);
        if (document != null)
        {
            var p = Spawn().Position;
            var at = new N.Vector3(p.X, p.Y, p.Z);
            view.Dot(at, 6, EditorUi.Amber);
            var way = Spawn().Direction;
            view.Line(at, at + new N.Vector3(way.X, way.Y, way.Z) * (view.PixelAt(at) * 40), EditorUi.Amber, onTop: true);
            // As tall as a person, to tell sizes by.
            Color person = new(96, 101, 112);
            N.Vector3 feet = new(1.6f, 0, 0);
            view.Line(feet, feet + new N.Vector3(0, 1.5f, 0), person);
            view.Circle(feet + new N.Vector3(0, 1.65f, 0), N.Vector3.UnitX, N.Vector3.UnitY, .15f, person);
            view.Line(feet + new N.Vector3(-.25f, 1.4f, 0), feet + new N.Vector3(.25f, 1.4f, 0), person);
        }
        view.DrawLines();
        if (document != null) system.DrawPlain(view.ViewMatrix * view.Projection, new Vector3(view.Eye.X, view.Eye.Y, view.Eye.Z), view.Area.Height);
        view.Gpu.BlendState = BlendState.Opaque;
        view.Gpu.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>A change is one step of undo once the hand lets go.</summary>
    public void Settle() => document?.Settle();

    public void Shortcuts(Func<Keys, bool> pressed, bool ctrl, bool shift)
    {
        if (document == null) return;
        if (ctrl)
        {
            if (pressed(Keys.S)) Save();
            if (pressed(Keys.Z)) Change(shift ? document.Redo : document.Undo);
            if (pressed(Keys.Y)) Change(document.Redo);
            if (pressed(Keys.D)) Change(document.Duplicate);
            return;
        }
        if (pressed(Keys.Space)) paused = !paused;
        if (pressed(Keys.R)) Restart();
        if (pressed(Keys.F)) Frame();
        if (pressed(Keys.Delete)) Change(document.Delete);
        if (pressed(Keys.Up)) Select(document.Selected - 1);
        if (pressed(Keys.Down)) Select(document.Selected + 1);
    }

    void Select(int emitter)
    {
        if (emitter < 0 || emitter >= document.Effect.Emitters.Count) return;
        document.Selected = emitter;
        if (alone) stale = true;
    }

    /// <summary>Changes the document as a whole (its emitters, a step back).</summary>
    void Change(Action what) { if (Try(what)) stale = true; }

    // ---------------------------------------------------------------- files
    void Save() => Try(() =>
    {
        document.Save();
        Drop(document.Key);
        if (!keys.Contains(document.Key)) keys = ParticleLibrary.Keys(project.Particles);
        say($"saved {document.Path}", false);
    });

    void Drop(string key)
    {
        var path = ParticleLibrary.PathOf(project.UnsavedParticles, key);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Writes what is not saved where the next start takes it up.</summary>
    public void KeepUnsaved()
    {
        foreach (var d in open.Values)
            Try(() =>
            {
                if (d.Pending() is not { } text) { Drop(d.Key); return; }
                var path = ParticleLibrary.PathOf(project.UnsavedParticles, d.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, text);
            });
    }

    /// <summary>The key typed for an effect that is to be made, or null with the reason said.</summary>
    string TypedKey(string guess, string button)
    {
        if (freshKey.Trim().Length == 0)
        {
            freshKey = guess;
            say(guess.Length > 0 ? $"its new name is in the box under the search: change it, then {button} again" : "type its name first, with folders: Fire/torch", false);
            return null;
        }
        if (PrefabFiles.KeyOf(freshKey) is not { } key) { say("type its name first, with folders: Fire/torch", true); return null; }
        if (keys.Concat(open.Keys).Any(k => k.Equals(key, StringComparison.OrdinalIgnoreCase))) { say($"{key} is there already", true); return null; }
        freshKey = "";
        return key;
    }

    void New()
    {
        if (TypedKey("", "NEW") is not { } key) return;
        Open(key);
        say($"{key}: new, written with SAVE", false);
    }

    void CopyEffect()
    {
        if (TypedKey(document.Key + "_copy", "COPY") is not { } key) return;
        Try(() =>
        {
            open[key] = new ParticleDocument(project.Particles, key, document.Now());
            Open(key);
            say($"{key}: a copy, written with SAVE", false);
        });
    }

    void DeleteEffect()
    {
        var key = document.Key;
        if (asked != key) { asked = key; say($"DELETE again to delete {key}{(document.Dirty ? ", unsaved changes too" : "")}. The game's code names effects: the editor does not look there", true); return; }
        Try(() =>
        {
            asked = null;
            var kept = ParticleLibrary.PathOf(Path.Combine(project.Deleted, "Particles"), key);
            if (File.Exists(document.Path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(kept));
                File.Move(document.Path, kept, true);
            }
            open.Remove(key);
            Drop(key);
            document = null;
            system.Clear();
            keys = ParticleLibrary.Keys(project.Particles);
            if (keys.Length > 0) Open(keys[0]);
            say($"deleted {key}; its file is in {project.Deleted}", false);
        });
    }

    // ---------------------------------------------------------------- the panels
    public void TopBar(Rectangle at)
    {
        ui.BeginPanel("top particles", at, EditorUi.Edge);
        ui.Columns(17);
        bool any = document != null;
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes {document.Path} (Ctrl+S)" : null, enabled: any)) Save();
        if (ui.Button("RELOAD", help: "Reads the file again (undo brings the changes back)", enabled: any)) Change(document.Reload);
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Change(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Change(document.Redo);
        if (ui.Button(paused ? "PLAY" : "PAUSE", paused, "Space")) paused = !paused;
        if (ui.Button("RESTART", help: "From the start (R)", enabled: any)) Restart();
        if (ui.Button("x 1", pace == 1, "At its own pace")) pace = 1;
        if (ui.Button("x 1/4", pace == .25f, "Four times slower")) pace = .25f;
        if (ui.Button("x 1/16", pace == .0625f, "Sixteen times slower")) pace = .0625f;
        if (ui.Button("ALONE", alone, "The selected emitter only")) { alone = !alone; Restart(); }
        if (ui.Button("GROUND", ground, "The grid is ground to fall on; off: there is none")) ground = !ground;
        if (ui.Button("MOVE", circling, "Played by something that goes round at 3 m/s")) circling = !circling;
        if (ui.Button("ON CPU", system.Mode == ParticleMode.Cpu, "Moves every effect on the CPU, as the game's CPU switch does; off: on the GPU")) { system.Mode = system.Mode == ParticleMode.Cpu ? ParticleMode.Gpu : ParticleMode.Cpu; Restart(); }
        if (ui.Button("SORTED", sorted, "Alpha particles from the back to the front, as a game draws them that sorts; off: each look oldest first")) sorted = !sorted;
        if (ui.Button("FRAME", help: "The whole of it in view (F)", enabled: any)) Frame();
        ui.Label(system.AliveOnGpu > 0 ? $"up to {system.Alive} alive" : $"{system.Alive} alive");
        ui.EndPanel();
    }

    public void Draw(Rectangle leftSide, Rectangle rightSide)
    {
        int list = leftSide.Height * 3 / 5;
        EffectList(new Rectangle(leftSide.X, leftSide.Y, leftSide.Width, list));
        EmitterList(new Rectangle(leftSide.X, leftSide.Y + list, leftSide.Width, leftSide.Height - list));
        Fields(rightSide);
    }

    void EffectList(Rectangle at)
    {
        int head = ui.Row * 4 + 10;
        ui.BeginPanel("particle search", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label("PARTICLE EFFECTS", EditorUi.Ink);
        ui.Text("particle search", ref search, "search, * unsaved");
        ui.Text("particle new", ref freshKey, "Folder/name, for the buttons below");
        ui.Columns(3);
        if (ui.Button("NEW", help: "Makes an effect by the name above")) New();
        if (ui.Button("COPY", help: "Makes a copy of the open effect by the name above", enabled: document != null)) CopyEffect();
        if (ui.Button("DELETE", document != null && asked == document.Key, "Deletes the open effect", enabled: document != null)) DeleteEffect();
        ui.EndPanel();
        ui.BeginPanel("particle effects", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        string chosen = null, wanted = search.Trim();
        bool Dirty(string key) => open.TryGetValue(key, out var d) && d.Dirty;
        foreach (var folder in keys.Concat(open.Keys).Distinct().Order(StringComparer.Ordinal).GroupBy(k => k.LastIndexOf('/') is >= 0 and var i ? k[..i] : ""))
        {
            var found = folder.Where(k => wanted.Length == 0 || (wanted == "*" ? Dirty(k) : k.Contains(wanted, StringComparison.OrdinalIgnoreCase))).ToList();
            if (found.Count == 0 || !ui.Section($"{(folder.Key == "" ? "(top)" : folder.Key)} ({found.Count})")) continue;
            foreach (var k in found) if (ui.Item(k[(k.LastIndexOf('/') + 1)..], k == document?.Key, Dirty(k), help: k)) chosen = k;
        }
        if (keys.Length == 0) ui.Label("none yet under " + project.Particles);
        ui.EndPanel();
        if (chosen != null && chosen != document?.Key) Open(chosen);
    }

    void EmitterList(Rectangle at)
    {
        ui.BeginPanel("emitters", at);
        ui.Label(document == null ? "EMITTERS" : $"EMITTERS OF {document.Key}", EditorUi.Ink);
        if (document == null) { ui.EndPanel(); return; }
        bool any = document.Emitter != null;
        ui.Columns(5);
        if (ui.Button("+ NEW", help: "A new emitter")) Change(document.Add);
        if (ui.Button("COPY", help: "A copy of the selected emitter (Ctrl+D)", enabled: any)) Change(document.Duplicate);
        if (ui.Button("DELETE", help: "The selected emitter (Del)", enabled: any)) Change(document.Delete);
        if (ui.Button("UP", help: "Earlier in the list", enabled: any)) Change(() => document.Move(-1));
        if (ui.Button("DOWN", help: "Later in the list", enabled: any)) Change(() => document.Move(1));
        ui.Columns(2);
        if (ui.Button("COPY FIELDS", help: "Remembers the selected emitter, for another effect too", enabled: any)) { copied = ParticleJson.Copy(document.Emitter); say($"{copied.Name}: copied", false); }
        if (ui.Button("PASTE AS NEW", help: copied == null ? "Nothing copied yet" : $"Adds {copied.Name} to this effect", enabled: copied != null))
            Change(() => { document.Effect.Emitters.Add(ParticleJson.Copy(copied)); document.Selected = document.Effect.Emitters.Count - 1; document.Touch(); });
        ui.Space();
        for (int i = 0; i < document.Effect.Emitters.Count; i++)
        {
            var e = document.Effect.Emitters[i];
            string how = e.Rate > 0 ? $"{e.Rate:0.#}/s" : e.Count.Max > 0 ? $"x{e.Count.Max:0}" : "none";
            if (ui.Entry(e.Name, i == document.Selected, e.Enabled ? EditorUi.Ink : EditorUi.Dim, how, bar: Color.Lerp(e.Color, e.Color2, .5f), help: $"{e.Look}, {e.Blend}")) Select(i);
        }
        ui.Space();
        string note = document.Effect.Note;
        if (ui.Text("effect note", ref note, "a note: what plays it", clears: false)) { document.Effect.Note = note; document.Touch(); }
        if (note.Length > 0) ui.Paragraph(note);
        if (ui.Toggle("always on the CPU", document.Effect.Cpu, "So the game can read where its particles land. For effects of few particles", document.Effect.Cpu))
        {
            document.Effect.Cpu = !document.Effect.Cpu;
            document.Touch();
            Restart();
        }
        ui.EndPanel();
    }

    void Fields(Rectangle at)
    {
        ui.BeginPanel("particle fields", at);
        if (document == null) { ui.EndPanel(); return; }
        bool changed = false;
        if (document.Emitter is { } e)
        {
            string id = document.Key + "#" + document.Selected;
            if (ui.Text(id + " name", ref e.Name, "its name", clears: false)) changed = true;
            if (ui.Toggle("plays", e.Enabled, "Off: kept in the file, makes nothing")) { e.Enabled = !e.Enabled; changed = true; }
            changed |= Show(e, plainEmitter, emitterRows, id);
        }
        else ui.Label("no emitter: + NEW makes one");
        changed |= Show(document.Effect.Preview, plainPreview, previewRows, document.Key + "#preview");
        ui.EndPanel();
        if (!changed) return;
        document.Touch();
        stale = true;
    }

    bool Show(object of, object plain, Row[] rows, string id)
    {
        bool changed = false, shown = true;
        string group = null;
        foreach (var row in rows)
        {
            if (row.Says.Group != group)
            {
                group = row.Says.Group;
                shown = ui.Section(group, group == "PREVIEW" ? EditorUi.Amber : null, group == "PREVIEW" ? "How the editor plays it (saved with the effect; the game gives its own)" : null);
            }
            if (shown) changed |= Field(of, plain, row, id + " " + row.Field.Name);
        }
        return changed;
    }

    static string Words(string name) => string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    /// <summary>One field's controls. A right click puts its default back.</summary>
    bool Field(object of, object plain, Row row, string id)
    {
        var (field, says) = (row.Field, row.Says);
        object value = field.GetValue(of), usual = field.GetValue(plain);
        string label = Words(field.Name);
        bool Number(string part, string name, ref float v, bool same) =>
            ui.Number(id + part, name, ref v, says.Step, says.Min, says.Max, "0.###", same ? EditorUi.Dim : EditorUi.Amber, says.Help);
        bool reset = value is float or ParticleRange or Vector3 or bool && ui.RightClickNext();
        if (reset && !value.Equals(usual)) { field.SetValue(of, usual); return true; }
        bool changed = false;
        switch (value)
        {
            case float v:
                if (Number("", label, ref v, v == (float)usual)) { value = v; changed = true; }
                break;
            case string s:
                ui.Label(s.Length == 0 || File.Exists(PathOf(s)) ? label : label + ": no such file among the effects");
                if (ui.Text(id, ref s, "Folder/name.png", clears: false)) { value = s; changed = true; }
                break;
            case bool b:
                if (ui.Toggle(label, b, says.Help, b != (bool)usual)) { value = !b; changed = true; }
                break;
            case ParticleRange r:
            {
                var was = (ParticleRange)usual;
                ui.Columns(2);
                bool low = Number(" min", label, ref r.Min, r.Min == was.Min), high = Number(" max", "to", ref r.Max, r.Max == was.Max);
                // (the ends stay in order: the one moved pushes the other)
                if (low && r.Max < r.Min) r.Max = r.Min;
                if (high && r.Min > r.Max) r.Min = r.Max;
                if (low || high) { value = r; changed = true; }
                break;
            }
            case Vector3 v:
            {
                var was = (Vector3)usual;
                ui.Columns(3);
                changed = Number(" x", label + " x", ref v.X, v.X == was.X) | Number(" y", "y", ref v.Y, v.Y == was.Y) | Number(" z", "z", ref v.Z, v.Z == was.Z);
                value = v;
                break;
            }
            case Color c:
                changed = PickColor(id, label, ref c, says.Help);
                value = c;
                break;
            case Enum one:
            {
                var all = Enum.GetValues(field.FieldType);
                ui.Columns(all.Length);
                foreach (Enum o in all) if (ui.Button(o.ToString().ToUpperInvariant(), o.Equals(one), $"{label}. {says.Help}") && !o.Equals(one)) { value = o; changed = true; }
                break;
            }
            case List<ParticleSizeKey> keys: return SizeKeys(id, label, keys, (ParticleEmitter)of, says.Help);
            case List<ParticleColorKey> keys: return ColorKeys(id, label, keys, (ParticleEmitter)of, says.Help);
        }
        if (changed) field.SetValue(of, value);
        return changed;
    }

    bool PickColor(string id, string label, ref Color c, string help)
    {
        ui.Columns(2);
        ui.Label(label);
        ui.Strip([c], help);
        ui.Columns(5);
        float r = c.R, g = c.G, b = c.B, a = c.A;
        bool changed = ui.Number(id + " r", "r", ref r, 1, 0, 255, "0", new Color(226, 120, 110), help) | ui.Number(id + " g", "g", ref g, 1, 0, 255, "0", new Color(130, 206, 110), help)
            | ui.Number(id + " b", "b", ref b, 1, 0, 255, "0", new Color(120, 160, 240), help) | ui.Number(id + " a", "a", ref a, 1, 0, 255, "0", help: "How solid it is: " + help);
        if (changed) c = new Color((byte)MathF.Round(r), (byte)MathF.Round(g), (byte)MathF.Round(b), (byte)MathF.Round(a));
        // (as hex: typed or pasted from another tool letter by letter, taken when it is a colour)
        string hex = hexId == id ? hexText : ParticleJson.Hex(c);
        if (ui.Text(id + " hex", ref hex, "#rrggbb", clears: false))
        {
            hexId = id; hexText = hex;
            if (ParticleJson.ColorOf(hex) is { } typed) { c = typed; changed = true; }
        }
        else if (!ui.Typing && hexId == id) hexId = null;
        return changed;
    }
    /// <summary>The colour whose hex is being typed, and the text so far.</summary>
    string hexId, hexText;

    /// <summary>A key's place, kept between its neighbours.</summary>
    static (float Min, float Max) Between(int i, int count, Func<int, float> at) => (i == 0 ? 0 : at(i - 1), i == count - 1 ? 1 : at(i + 1));

    bool SizeKeys(string id, string label, List<ParticleSizeKey> keys, ParticleEmitter e, string help)
    {
        bool changed = false;
        ui.Label(label, keys.Count > 0 ? EditorUi.Amber : null);
        Span<float> shown = stackalloc float[48];
        for (int i = 0; i < shown.Length; i++) shown[i] = e.SizeAt(i / (float)(shown.Length - 1));
        float at = ui.Graph(shown, 2, EditorUi.On, help + ". A click adds a point there");
        if (at >= 0)
        {
            if (keys.Count == 0) { keys.Add(new() { At = 0, Value = 1 }); keys.Add(new() { At = 1, Value = 1 }); }
            float value = e.SizeAt(at);
            int place = keys.FindIndex(k => k.At > at);
            keys.Insert(place < 0 ? keys.Count : place, new() { At = at, Value = value });
            changed = true;
        }
        int gone = -1;
        for (int i = 0; i < keys.Count; i++)
        {
            var k = keys[i];
            var (min, max) = Between(i, keys.Count, n => keys[n].At);
            ui.Columns(3);
            bool moved = ui.Number($"{id} at {i}", "at", ref k.At, .005f, min, max, "0.##", help: "When in its life: 0 birth, 1 end");
            moved |= ui.Number($"{id} value {i}", "x", ref k.Value, .01f, 0, 1000, "0.##", help: "What the size at birth is multiplied by then");
            if (moved) { keys[i] = k; changed = true; }
            if (ui.Button("REMOVE", help: "Takes the point out")) gone = i;
        }
        if (gone >= 0) { keys.RemoveAt(gone); changed = true; }
        return changed;
    }

    bool ColorKeys(string id, string label, List<ParticleColorKey> keys, ParticleEmitter e, string help)
    {
        bool changed = false;
        ui.Label(label, keys.Count > 0 ? EditorUi.Amber : null);
        Span<Color> shown = stackalloc Color[48];
        var middle = Vector4.Lerp(e.Color.ToVector4(), e.Color2.ToVector4(), .5f);
        for (int i = 0; i < shown.Length; i++) shown[i] = new Color(e.ColorAt(i / (float)(shown.Length - 1)) * middle);
        float at = ui.Strip(shown, help + ". A click adds a point there");
        if (at >= 0)
        {
            if (keys.Count == 0) { keys.Add(new() { At = 0, Color = Color.White }); keys.Add(new() { At = 1, Color = Color.White }); }
            var color = new Color(e.ColorAt(at));
            int place = keys.FindIndex(k => k.At > at);
            keys.Insert(place < 0 ? keys.Count : place, new() { At = at, Color = color });
            changed = true;
        }
        int gone = -1;
        for (int i = 0; i < keys.Count; i++)
        {
            var k = keys[i];
            var (min, max) = Between(i, keys.Count, n => keys[n].At);
            ui.Columns(2);
            bool moved = ui.Number($"{id} at {i}", "at", ref k.At, .005f, min, max, "0.##", help: "When in its life: 0 birth, 1 end");
            if (ui.Button("REMOVE", help: "Takes the point out")) gone = i;
            moved |= PickColor($"{id} color {i}", "colour", ref k.Color, "The colour is multiplied by this then");
            if (moved) { keys[i] = k; changed = true; }
        }
        if (gone >= 0) { keys.RemoveAt(gone); changed = true; }
        return changed;
    }

    public void Dispose() => system.Dispose();
}
