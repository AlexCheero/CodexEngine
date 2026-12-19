using System.Reflection;
using CodexECS;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

public sealed record EditorOptions(int Width, int Height, string Open, string Select, string Capture, bool Pipelines = false, string Pipeline = null, bool Particles = false, string Particle = null,
    float[] At = null, bool OnCpu = false);

/// <summary>
/// The editor's window: the project's prefabs and the open one's tree of entities on the left, the entities in 3D in the
/// middle, the selected one's components on the right; or in their place the project's pipelines (<see cref="PipelineView"/>)
/// or its particle effects (<see cref="ParticleView"/>).
/// A tool: it allocates where that is simpler.
/// </summary>
public sealed class EditorApp : Game
{
    readonly EditorProject project;
    readonly EditorOptions options;
    readonly Dictionary<string, PrefabDocument> open = new(StringComparer.Ordinal);
    PrefabDocument document;
    EditorUi ui;
    EditorView view;
    Inspector inspector;
    MeshCache meshes;
    readonly EditorGizmo gizmo = new();
    /// <summary>The pipelines, read when first looked at; whether they are shown in place of the prefabs.</summary>
    PipelineView pipelines;
    bool showPipelines;
    /// <summary>The particle effects, read when first looked at.</summary>
    ParticleView particles;
    bool showParticles;
    readonly HashSet<string> closed = new(StringComparer.Ordinal);   // folded entities: "key#path"
    /// <summary>The fields drawn as spheres, by component.</summary>
    readonly List<(ComponentType Type, FieldInfo Field)> spheres = new();

    MouseState mouse, lastMouse;
    KeyboardState keys, lastKeys;
    /// <summary>The name typed for a new, renamed or copied prefab.</summary>
    string search = "", freshKey = "", status = "";
    string[] prefabs;
    bool statusBad, overwrite, confirmReload, nesting, markers = true;
    /// <summary>What a second click would do now (<see cref="Sure"/>).</summary>
    string asked;
    /// <summary>Prefabs a message named, kept as a list to open them from; null when there is none.</summary>
    (string Title, List<string> Keys)? named;
    /// <summary>What the gizmo holds, as it was when the drag began.</summary>
    List<(int Id, WorldTransform At)> grabbed = new();
    /// <summary>The camera's drag began in the view: 1 turning, 2 sliding.</summary>
    int moving;
    /// <summary>An entity pressed in the tree, where, and whether it is being dragged to a new parent, with the others selected.</summary>
    string pressed;
    int pressedY, frames, shots;
    bool dragging;
    /// <summary>The one pressed is one of several selected: they stay so for a drag; let go without one, it alone is.</summary>
    bool pressedOfMany;

    int Selected => document?.Find(document.Selected) ?? 0;

    public EditorApp(EditorProject project, EditorOptions options)
    {
        this.project = project; this.options = options;
        _ = new GraphicsDeviceManager(this)
        {
            PreferredBackBufferWidth = options.Width, PreferredBackBufferHeight = options.Height,
            SynchronizeWithVerticalRetrace = true, PreferredDepthStencilFormat = DepthFormat.Depth24Stencil8, IsFullScreen = false,
        };
        Window.AllowUserResizing = true;
        Window.Title = project.Name + ": loading";
        IsMouseVisible = true;
        IsFixedTimeStep = false;
    }

    protected override void LoadContent()
    {
        ui = new EditorUi(GraphicsDevice, Path.Combine(AppContext.BaseDirectory, "Fonts"));
        view = new EditorView(GraphicsDevice);
        inspector = new Inspector(project, ui);
        meshes = new MeshCache(GraphicsDevice, project);
        foreach (var type in project.Components.Types)
            foreach (var f in ComponentJson.FieldsOf(type.Type))
                if (f.FieldType == typeof(float) && f.IsDefined(typeof(SphereAttribute))) spheres.Add((type, f));
        prefabs = project.Prefabs.Keys();
        TakeUpUnsaved();
        if (options.Open != null)
        {
            if (project.Prefabs.Has(options.Open)) Open(options.Open);
            else Say($"no prefab {options.Open}", bad: true);
        }
        else if (document == null && prefabs.Length > 0) Open(prefabs[0]);
        if (options.Select != null && document != null)
            foreach (int id in All()) if (document.Title(id) == options.Select) { document.Selected = document.NodeOf(id).Path; break; }
        if (options.Pipelines) SwitchPipelines();
        if (options.Particles) SwitchParticles();
    }

    /// <summary>From the prefabs to the pipelines and back.</summary>
    void SwitchPipelines()
    {
        showPipelines = !showPipelines;
        if (showPipelines && showParticles) SwitchParticles();
        moving = 0;
        if (showPipelines) pipelines ??= new PipelineView(project, ui, (line, bad) => Say(line, bad), options.Pipeline);
    }

    /// <summary>From the prefabs to the particle effects and back. Each has its own place for the camera.</summary>
    void SwitchParticles()
    {
        showParticles = !showParticles;
        if (showParticles) showPipelines = false;
        moving = 0;
        gizmo.Cancel();
        (other, var mine) = ((view.Target, view.Yaw, view.Pitch, view.Distance), other);
        if (mine is var (target, yaw, pitch, distance) && distance > 0) { view.Target = target; view.Yaw = yaw; view.Pitch = pitch; view.Distance = distance; }
        if (showParticles) particles ??= new ParticleView(GraphicsDevice, project, ui, view, (line, bad) => Say(line, bad), options.Particle, options.OnCpu ? CodexEngine.Rendering.ParticleMode.Cpu : CodexEngine.Rendering.ParticleMode.Gpu);
    }
    /// <summary>The camera of the one not shown, prefabs or particles.</summary>
    (N.Vector3 Target, float Yaw, float Pitch, float Distance) other;

    void TakeUpUnsaved()
    {
        if (!Directory.Exists(project.Unsaved)) return;
        var left = new PrefabLibrary(project.Unsaved, project.Components);
        int taken = 0;
        foreach (var key in left.Keys())
            Try(() =>
            {
                document = open[key] = new PrefabDocument(project, key, File.ReadAllText(left.PathOf(key)));
                view.Frame(Bounds());
                taken++;
            });
        if (taken > 0) Say($"took up {taken} prefabs left unsaved last time (marked): SAVE keeps the changes, RELOAD drops them", bad: true);
    }

    /// <summary>Does something that can fail on what files say; the failure goes to the status line.</summary>
    bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        { Say(e.Message, bad: true); return false; }
    }

    void Open(string key) => Try(() =>
    {
        document?.Settle();
        if (!open.TryGetValue(key, out var d)) open[key] = d = new PrefabDocument(project, key);
        document = d;
        nesting = overwrite = confirmReload = false;
        asked = null;
        gizmo.Cancel();
        view.Frame(Bounds());
    });

    void Say(string line, bool bad = false)
    {
        status = line; statusBad = bad;
        Console.WriteLine("editor: " + line);
    }

    /// <summary>Asks for a second click on what cannot be undone.</summary>
    bool Sure(string what, string say)
    {
        bool sure = asked == what;
        asked = sure ? null : what;
        if (!sure) Say(say, bad: true);
        return sure;
    }

    IEnumerable<int> All()
    {
        if (document == null) yield break;
        yield return document.Root;
        foreach (int id in document.World.DescendantsOf(document.Root)) yield return id;
    }

    /// <summary>A ball round an entity and what is below it, or round the whole prefab.</summary>
    (N.Vector3 Center, float Radius) Bounds(int from = 0)
    {
        var world = document.World;
        if (from == 0) from = document.Root;
        N.Vector3 least = new(float.MaxValue), most = new(float.MinValue);
        void Add(int id)
        {
            var at = world.Get<WorldTransform>(id);
            if (world.Have<MeshRef>(id) && meshes.Get(world.Get<MeshRef>(id).Mesh) is { } mesh)
                for (int c = 0; c < 8; c++)
                {
                    var corner = new N.Vector3((c & 1) != 0 ? mesh.Max.X : mesh.Min.X, (c & 2) != 0 ? mesh.Max.Y : mesh.Min.Y, (c & 4) != 0 ? mesh.Max.Z : mesh.Min.Z);
                    corner = at.Position + N.Vector3.Transform(corner * at.Scale, at.Rotation);
                    least = N.Vector3.Min(least, corner); most = N.Vector3.Max(most, corner);
                }
            else { least = N.Vector3.Min(least, at.Position); most = N.Vector3.Max(most, at.Position); }
        }
        Add(from);
        foreach (int id in world.DescendantsOf(from)) Add(id);
        return ((least + most) / 2, Math.Max(.25f, N.Vector3.Distance(least, most) / 2));
    }

    // ---------------------------------------------------------------- the frame
    protected override void Draw(GameTime gameTime)
    {
        lastMouse = mouse; lastKeys = keys;
        mouse = Mouse.GetState(); keys = Keyboard.GetState();
        // (another window is in front: no buttons or keys)
        if (!IsActive || options.Capture != null)
        {
            mouse = new MouseState(mouse.X, mouse.Y, lastMouse.ScrollWheelValue, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
            keys = default;
        }
        var screen = GraphicsDevice.Viewport.Bounds;
        int left = Math.Min(screen.Width / 4, ui.Letter * 38), right = Math.Min(screen.Width / 3, ui.Letter * 44), bar = ui.Row + 12;
        var area = new Rectangle(left, bar, Math.Max(16, screen.Width - left - right), Math.Max(16, screen.Height - bar * 2));

        ui.Begin(mouse, lastMouse, keys, lastKeys);
        if (!ui.Typing && !Ctrl && Pressed(Keys.P) && !gizmo.Dragging && !ui.Holding && !dragging) SwitchPipelines();
        if (!ui.Typing && !Ctrl && Pressed(Keys.O) && !gizmo.Dragging && !ui.Holding && !dragging) SwitchParticles();
        if (showPipelines) DrawPipelines(screen, area, bar);
        else if (showParticles) DrawParticles(screen, area, bar, (float)gameTime.ElapsedGameTime.TotalSeconds);
        else DrawPrefabs(screen, area, bar);

        // A change is one step of undo once the hand lets go.
        if (document != null && !ui.Holding && !ui.Typing && !gizmo.Dragging) document.Settle();
        if (!ui.Holding && !ui.Typing) particles?.Settle();
        var title = $"{project.Name}: {(showPipelines ? pipelines.Title : showParticles ? particles.Title : (document?.Key ?? "no prefab") + (document?.Dirty == true ? " *" : ""))} - Codex Editor";
        if (Window.Title != title) Window.Title = title;
        base.Draw(gameTime);
        if (options.Capture == null) return;
        frames++;
        if (!showParticles || options.At == null) { if (frames == 5) { Capture(options.Capture); Exit(); } return; }
        // Pictures of an effect at moments of its life, the same ones each run: a frame is 1/60 s.
        while (shots < options.At.Length && frames >= Math.Max(2, (int)MathF.Round(options.At[shots] * 60)))
        {
            Capture(options.At.Length == 1 ? options.Capture : Path.ChangeExtension(options.Capture, null) + $"_{shots + 1}" + Path.GetExtension(options.Capture));
            shots++;
        }
        if (shots == options.At.Length) Exit();
    }

    void DrawPipelines(Rectangle screen, Rectangle area, int bar)
    {
        GraphicsDevice.Clear(EditorUi.Edge);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        // (a thin line between the panels)
        pipelines.Draw(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.X + 2, bar, area.Width - 4, area.Height), new Rectangle(area.Right, bar, screen.Width - area.Right, area.Height));
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void DrawParticles(Rectangle screen, Rectangle area, int bar, float dt)
    {
        bool inView = area.Contains(mouse.X, mouse.Y) && !ui.Holding;
        if (!ui.Typing && !ui.Holding) particles.Shortcuts(Pressed, Ctrl, Shift);
        Camera(inView);
        view.Begin(area);
        // (dispatches: before the frame's first drawing)
        particles.Update(options.Capture != null ? 1f / 60 : dt);
        GraphicsDevice.Clear(EditorUi.Edge);
        var whole = GraphicsDevice.Viewport;
        GraphicsDevice.Viewport = new Viewport(view.Area);
        GraphicsDevice.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, new Color(48, 51, 58), 1, 0);
        particles.Scene();
        GraphicsDevice.Viewport = whole;
        ui.Words(view.Labels, view.Area);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        particles.Draw(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.Right, bar, screen.Width - area.Right, area.Height));
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void DrawPrefabs(Rectangle screen, Rectangle area, int bar)
    {
        int left = area.X, right = screen.Width - area.Right;
        bool inView = area.Contains(mouse.X, mouse.Y) && !ui.Holding && !dragging;
        if (!ui.Typing && document != null) Shortcuts();
        Camera(inView);
        view.Begin(area);
        if (document != null) Edit(inView);

        GraphicsDevice.Clear(EditorUi.Edge);
        var whole = GraphicsDevice.Viewport;
        GraphicsDevice.Viewport = new Viewport(view.Area);
        GraphicsDevice.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, new Color(48, 51, 58), 1, 0);
        if (document != null) Scene();
        view.DrawLines();
        GraphicsDevice.Viewport = whole;

        ui.Words(view.Labels, view.Area);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        int height = screen.Height - bar * 2, list = height * 2 / 5;
        PrefabList(new Rectangle(0, bar, left, list));
        Tree(new Rectangle(0, bar + list, left, height - list));
        ui.BeginPanel("inspector", new Rectangle(screen.Width - right, bar, right, height));
        if (document != null) Try(() => inspector.Draw(document, Selected));
        ui.EndPanel();
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    bool Pressed(Keys k) => keys.IsKeyDown(k) && !lastKeys.IsKeyDown(k);
    bool Ctrl => keys.IsKeyDown(Keys.LeftControl) || keys.IsKeyDown(Keys.RightControl);
    bool Shift => keys.IsKeyDown(Keys.LeftShift) || keys.IsKeyDown(Keys.RightShift);
    bool Alt => keys.IsKeyDown(Keys.LeftAlt) || keys.IsKeyDown(Keys.RightAlt);

    void Shortcuts()
    {
        if (gizmo.Dragging || ui.Holding || dragging) return;
        if (Ctrl)
        {
            if (Pressed(Keys.S)) Save();
            if (Pressed(Keys.Z)) { if (Shift) Try(document.Redo); else Try(document.Undo); }
            if (Pressed(Keys.Y)) Try(document.Redo);
            if (Pressed(Keys.D)) Duplicate();
        }
        else
        {
            if (Pressed(Keys.F)) view.Frame(Bounds(Shift ? Selected : 0));
            if (Pressed(Keys.Delete)) Delete();
            if (Pressed(Keys.Escape)) { nesting = false; asked = null; }
            if (Pressed(Keys.W)) gizmo.Use(GizmoMode.Move);
            if (Pressed(Keys.E)) gizmo.Use(GizmoMode.Turn);
            if (Pressed(Keys.R)) gizmo.Use(GizmoMode.Size);
            if (Pressed(Keys.X)) gizmo.UseOwn(!gizmo.Own);
            if (Pressed(Keys.D1)) Look(MathF.PI, 0);
            if (Pressed(Keys.D2)) Look(MathF.PI / 2, 0);
            if (Pressed(Keys.D3)) Look(0, MathF.PI / 2);
            if (Pressed(Keys.D4)) Look(0, 0);
            if (Pressed(Keys.D5)) view.Orthographic = !view.Orthographic;
        }
        // The arrows and Page Up / Down nudge the selected entities: 5 mm, with Shift 1 mm, with Ctrl 5 cm.
        var step = N.Vector3.Zero;
        if (Pressed(Keys.Left)) step.X--;
        if (Pressed(Keys.Right)) step.X++;
        if (Pressed(Keys.Up)) step.Z--;
        if (Pressed(Keys.Down)) step.Z++;
        if (Pressed(Keys.PageUp)) step.Y++;
        if (Pressed(Keys.PageDown)) step.Y--;
        if (step != N.Vector3.Zero) MoveTo(PlaceOf(Selected) + step * (Shift ? .001f : Ctrl ? .05f : .005f));
    }

    /// <summary>Moves what is selected so that the last one picked comes to a place.</summary>
    void MoveTo(N.Vector3 place) => document.Carry(document.Grab(), PlaceOf(Selected), place, N.Quaternion.Identity, 1);

    N.Vector3 PlaceOf(int id) => document.World.Get<WorldTransform>(id).Position;
    void Look(float yaw, float pitch) { view.Yaw = yaw; view.Pitch = pitch; }

    void Camera(bool inView)
    {
        bool rightDown = mouse.RightButton == ButtonState.Pressed, middleDown = mouse.MiddleButton == ButtonState.Pressed;
        if (moving == 0 && inView)
            moving = middleDown && lastMouse.MiddleButton == ButtonState.Released || rightDown && lastMouse.RightButton == ButtonState.Released && Shift ? 2
                : rightDown && lastMouse.RightButton == ButtonState.Released ? 1 : 0;
        else if (!rightDown && !middleDown) moving = 0;
        int dx = mouse.X - lastMouse.X, dy = mouse.Y - lastMouse.Y;
        if (moving == 1)
        {
            view.Yaw -= dx * .008f;
            view.Pitch = Math.Clamp(view.Pitch + dy * .008f, -MathF.PI / 2, MathF.PI / 2);
        }
        else if (moving == 2)
        {
            float unit = view.PixelAt(view.Target);
            view.Target += (view.Up * dy - view.Right * dx) * unit;
        }
        int wheel = mouse.ScrollWheelValue - lastMouse.ScrollWheelValue;
        if (inView && wheel != 0) view.Distance = Math.Clamp(view.Distance * MathF.Pow(.88f, wheel / 120f), .15f, 120);
    }

    /// <summary>The mouse in the view: the gizmo drags the selected entities, a click takes another (with Ctrl one more), Alt and a click puts them on the surface there.</summary>
    void Edit(bool inView)
    {
        bool down = mouse.LeftButton == ButtonState.Pressed, pressed = inView && down && lastMouse.LeftButton == ButtonState.Released;
        int chosen = Selected;
        if (pressed && Alt)
        {
            if (Under(document.Tops()) is { Id: not 0 } hit) MoveTo(hit.At);
            else Say("nothing under the mouse to put it on");
            return;
        }
        if (inView || gizmo.Dragging)
        {
            var step = gizmo.Update(view, PlaceOf(chosen), document.World.Get<WorldTransform>(chosen).Rotation, mouse.X, mouse.Y, pressed, down, Ctrl);
            if (step == GizmoStep.Grabbed) grabbed = document.Grab();
            else if (step == GizmoStep.Dragged) document.Carry(grabbed, gizmo.Pivot, gizmo.Place, gizmo.Turn, gizmo.Size);
        }
        if (!pressed || gizmo.Dragging) return;
        int near = markers ? Near() : 0;
        if (near == 0) near = Under([]).Id;
        if (near != 0) { Pick(document.NodeOf(near).Path); Reveal(near); }
    }

    /// <summary>A click on an entity: it alone, or with Ctrl one more or one less.</summary>
    void Pick(string path)
    {
        if (Ctrl) document.Pick(path); else document.Selected = path;
        gizmo.Cancel();
    }

    /// <summary>The marker under the mouse.</summary>
    int Near()
    {
        int best = 0; float nearest = 10;
        foreach (int id in All())
            if (!HasMesh(id) && view.Project(PlaceOf(id), out var at))
            {
                float d = Vector2.Distance(at, new Vector2(mouse.X, mouse.Y));
                if (d < nearest) { nearest = d; best = id; }
            }
        return best;
    }

    bool HasMesh(int id) => document.World.Have<MeshRef>(id) && meshes.Get(document.World.Get<MeshRef>(id).Mesh) != null;

    /// <summary>The mesh under the mouse: whose, and where. Entities being placed, with what is below them, are seen past.</summary>
    (int Id, N.Vector3 At) Under(List<int> past)
    {
        var (from, direction) = view.Ray(mouse.X, mouse.Y);
        int best = 0; float nearest = float.MaxValue;
        foreach (int id in All())
        {
            if (!HasMesh(id) || past.Exists(p => document.World.IsWithin(id, p))) continue;
            ref var mesh = ref document.World.Get<MeshRef>(id);
            if (meshes.Get(mesh.Mesh).Raycast(in document.World.Get<WorldTransform>(id), from, direction) is { } t && t < nearest) { nearest = t; best = id; }
        }
        return (best, from + direction * nearest);
    }

    void Scene()
    {
        var gpu = GraphicsDevice;
        var world = document.World;
        view.Grid(Bounds().Radius + 1);
        // What is seen through goes over what is not.
        for (int pass = 0; pass < 2; pass++)
        {
            gpu.BlendState = pass == 0 ? BlendState.Opaque : BlendState.AlphaBlend;
            gpu.DepthStencilState = pass == 0 ? DepthStencilState.Default : DepthStencilState.DepthRead;
            foreach (int id in All())
            {
                if (!HasMesh(id)) continue;
                ref var mesh = ref world.Get<MeshRef>(id);
                if (mesh.Opacity < 1 == (pass == 1)) meshes.Get(mesh.Mesh).Draw(view, in world.Get<WorldTransform>(id), mesh.Tint, mesh.Opacity);
            }
        }
        gpu.DepthStencilState = DepthStencilState.Default;

        int chosen = Selected, near = view.Area.Contains(mouse.X, mouse.Y) && !gizmo.Dragging && !gizmo.Over && markers ? Near() : 0;
        var ink = new Color(120, 200, 235);
        var picked = document.Picked();
        foreach (int id in All())
        {
            var at = PlaceOf(id);
            bool mine = picked.Contains(id);
            // (the white rim: the last one picked, where the gizmo is)
            if (id == chosen) view.Dot(at, 13, Color.White);
            if (mine || markers && !HasMesh(id)) view.Dot(at, id == near ? 11 : 8, mine ? EditorUi.Amber : ink);
            if (mine || id == near) view.Word(at, document.Title(id), mine ? EditorUi.Amber : ink);
            if (mine || markers)
                foreach (var (type, field) in spheres)
                    if (type.Have(world, id) && field.GetValue(type.Get(world, id)) is float r && r > 0)
                        view.Ball(at, r * world.Get<WorldTransform>(id).Scale, (mine ? EditorUi.Amber : ink) * .8f, onTop: mine);
        }
        // Which way the selected entity is turned: its own axes, short.
        var turn = world.Get<WorldTransform>(chosen).Rotation;
        var place = PlaceOf(chosen);
        float length = view.PixelAt(place) * 40;
        view.Line(place, place + N.Vector3.Transform(N.Vector3.UnitX, turn) * length, new Color(232, 84, 76), onTop: true);
        view.Line(place, place + N.Vector3.Transform(N.Vector3.UnitY, turn) * length, new Color(112, 206, 92), onTop: true);
        view.Line(place, place + N.Vector3.Transform(-N.Vector3.UnitZ, turn) * length, Color.White, onTop: true);
        gizmo.Draw(view, place, turn);
    }

    // ---------------------------------------------------------------- commands
    void Save()
    {
        var (done, say) = document.Save(overwrite);
        overwrite = !done;
        confirmReload = false;
        asked = null;
        Say(say, bad: !done);
        if (!done) return;
        Drop(document.Key);
        if (!prefabs.Contains(document.Key)) prefabs = project.Prefabs.Keys();
        // Those open that have it inside show it as it is now.
        foreach (var d in open.Values) if (d != document && d.Nests) Try(d.Refresh);
    }

    /// <summary>Deletes a prefab's unsaved copy from the last time.</summary>
    void Drop(string key)
    {
        var path = new PrefabLibrary(project.Unsaved, project.Components).PathOf(key);
        if (File.Exists(path)) Try(() => File.Delete(path));
    }

    void Reload()
    {
        // (unsaved changes: a second click; undo has them still)
        if (document.Dirty && !confirmReload) { confirmReload = true; Say("unsaved changes: RELOAD again to drop them (undo brings them back)", bad: true); return; }
        confirmReload = overwrite = false;
        Try(() => Say(document.Reload()));
    }

    void Delete() { if (!document.Delete()) Say(Fixed("the root stays")); }
    void Duplicate() { if (!document.Duplicate()) Say(Fixed("a prefab has one root")); }
    /// <summary>Why something selected cannot be taken out of the tree or copied in it.</summary>
    string Fixed(string root) => document.Tops().Contains(document.Root) ? root
        : (document.Selection.Count > 1 ? "nothing done, one of them is " : "") + "part of a nested prefab: open that one to change its tree";

    // ---------------------------------------------------------------- the prefab files
    const string Outside = "The game's own data and code may name it too: the editor does not look there";

    /// <summary>The key typed for a prefab that is to be made, or null with the reason said. An empty box is filled with a first guess.</summary>
    string TypedKey(string guess, string button)
    {
        if (freshKey.Trim().Length == 0)
        {
            freshKey = guess;
            Say($"its new name is in the box under the search: change it, then {button} again");
            return null;
        }
        if (PrefabFiles.KeyOf(freshKey) is not { } key) { Say("type its name first, with folders: Props/crate", bad: true); return null; }
        // (files do not tell capitals apart)
        if (project.Prefabs.Has(key) || open.Keys.Any(k => k.Equals(key, StringComparison.OrdinalIgnoreCase))) { Say($"{key} is there already", bad: true); return null; }
        return key;
    }

    static string Folder(string key) => key[..(key.LastIndexOf('/') + 1)];

    void New()
    {
        if (freshKey.Trim().Length == 0) { Say("type its name first, with folders: Props/crate"); return; }
        if (TypedKey("", "NEW") is not { } key) return;
        freshKey = "";
        Open(key);
        Say($"{key}: new, written with SAVE");
    }

    void CopyPrefab()
    {
        if (TypedKey(document.Key + "_copy", "COPY") is not { } key) return;
        Try(() =>
        {
            PrefabFile.Parse(document.Now()).Save(project.Prefabs.PathOf(key));
            prefabs = project.Prefabs.Keys();
            freshKey = "";
            Open(key);
            Say($"{key}: written, a copy as the other stood in the editor");
        });
    }

    void RenamePrefab()
    {
        if (TypedKey(document.Key, "RENAME") is not { } key) return;
        var old = document.Key;
        Try(() =>
        {
            foreach (var d in open.Values) d.Settle();
            // (one never saved has no file, and none can use it)
            int users = File.Exists(project.Prefabs.PathOf(old)) ? PrefabFiles.Rename(project.Prefabs, old, key) : 0;
            prefabs = project.Prefabs.Keys();
            open.Remove(old);
            open[key] = document;
            freshKey = "";
            named = null; asked = null;
            foreach (var d in open.Values) Try(() => d.Renamed(old, key));
            // (what waits for the next start names prefabs too)
            Drop(old);
            KeepUnsaved();
            Say($"{old} is {key} now, also in the {users} prefabs that use it. {Outside}", bad: true);
        });
    }

    void DeletePrefab()
    {
        var key = document.Key;
        Try(() =>
        {
            var users = PrefabFiles.UsersOf(project.Prefabs, key).Union(open.Values.Where(d => d.Uses(key)).Select(d => d.Key)).Order(StringComparer.Ordinal).ToList();
            if (users.Count > 0)
            {
                asked = null;
                named = ($"USE {key}", users);
                Say($"not deleted, {users.Count} prefabs use {key} (listed above the others): {string.Join(", ", users)}", bad: true);
                return;
            }
            if (!Sure("delete " + key, $"DELETE again to delete {key}{(document.Dirty ? ", unsaved changes too" : "")}. {Outside}")) return;
            string file = project.Prefabs.PathOf(key), kept = new PrefabLibrary(project.Deleted, project.Components).PathOf(key);
            if (File.Exists(file))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(kept));
                File.Move(file, kept, true);
            }
            open.Remove(key);
            Drop(key);
            document = null;
            nesting = false;
            named = null;
            gizmo.Cancel();
            prefabs = project.Prefabs.Keys();
            if (prefabs.Length > 0) Open(prefabs[0]);
            Say($"deleted {key}; its file is in {project.Deleted}");
        });
    }

    /// <summary>The selected entity and all below it become a prefab of their own, nested here in their place.</summary>
    void MakePrefab()
    {
        int id = Selected;
        if (document.Selection.Count > 1) { Say("select one entity: it and what is below it become the prefab"); return; }
        if (!document.CanLeave(id)) { Say(id == document.Root ? "the root is this prefab: COPY beside its name copies it" : "part of a nested prefab: open that one"); return; }
        var title = string.Concat(document.Title(id).Split([.. Path.GetInvalidFileNameChars(), '.'])).Trim();
        if (TypedKey(Folder(document.Key) + (title.Length > 0 ? title : "part"), "MAKE IT A PREFAB") is not { } key) return;
        Try(() =>
        {
            // What other prefabs changed on the entities below it, they changed by their place in this file.
            var changers = PrefabFiles.ChangersOf(project.Prefabs, document.Key, document.Below(id));
            if (changers.Count > 0)
            {
                named = ($"CHANGE WHAT IS BELOW {document.Title(id)}", changers);
                if (!Sure($"make {document.Key}#{document.Selected} {key}",
                    $"{changers.Count} prefabs (listed above the others) change entities below it: that would be lost, and one that hangs its own on them would not open. MAKE IT A PREFAB again to do it")) return;
            }
            asked = null;
            document.MakePrefab(id, key);
            gizmo.Cancel();
            prefabs = project.Prefabs.Keys();
            freshKey = "";
            named = null;
            Say($"{key}: written, and nested here in place of the entity (undo puts the entity back and leaves the file)");
        });
    }

    // ---------------------------------------------------------------- the panels
    void TopBar(Rectangle at)
    {
        // (its own width: the word is longer than a column of the others)
        int first = ui.Letter * 24;
        ui.BeginPanel("top first", new Rectangle(at.X, at.Y, first, at.Height), EditorUi.Edge);
        ui.Columns(2);
        if (ui.Button("PIPELINES", showPipelines, showPipelines ? "Back to the prefabs (P)" : "The game's systems in the order they tick, in place of the prefabs (P)")) SwitchPipelines();
        if (ui.Button("PARTICLES", showParticles, showParticles ? "Back to the prefabs (O)" : "The game's particle effects, in place of the prefabs (O)")) SwitchParticles();
        ui.EndPanel();
        if (showParticles) { particles.TopBar(new Rectangle(at.X + first, at.Y, at.Width - first, at.Height)); return; }
        ui.BeginPanel("top", new Rectangle(at.X + first, at.Y, at.Width - first, at.Height), EditorUi.Edge);
        if (showPipelines) { ui.EndPanel(); return; }
        ui.Columns(16);
        bool any = document != null;
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes {project.Prefabs.PathOf(document.Key)} (Ctrl+S)" : null, enabled: any)) Save();
        if (ui.Button("RELOAD", help: "Reads the file again", enabled: any)) Reload();
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Try(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Try(document.Redo);
        if (ui.Button("MOVE", gizmo.Mode == GizmoMode.Move, "Arrows on the selected entity (W); Ctrl while dragging: whole centimetres")) gizmo.Use(GizmoMode.Move);
        if (ui.Button("TURN", gizmo.Mode == GizmoMode.Turn, "Rings round the selected entity (E); Ctrl while dragging: 5 degree steps")) gizmo.Use(GizmoMode.Turn);
        if (ui.Button("SIZE", gizmo.Mode == GizmoMode.Size, "One handle: the transform has one scale (R); Ctrl while dragging: tenths")) gizmo.Use(GizmoMode.Size);
        if (ui.Button("OWN AXES", gizmo.Own, "Arrows and rings along the axes of the entity picked last, not the prefab's (X)")) gizmo.UseOwn(!gizmo.Own);
        if (ui.Button("FRONT", help: "1")) Look(MathF.PI, 0);
        if (ui.Button("SIDE", help: "2")) Look(MathF.PI / 2, 0);
        if (ui.Button("TOP", help: "3")) Look(0, MathF.PI / 2);
        if (ui.Button("BACK", help: "4")) Look(0, 0);
        if (ui.Button("FLAT", view.Orthographic, "Without perspective (5)")) view.Orthographic = !view.Orthographic;
        if (ui.Button("MARKERS", markers, "Dots at the entities without a mesh, and their spheres")) markers = !markers;
        if (ui.Button("FRAME", help: "The whole of it in view (F)", enabled: any)) view.Frame(Bounds());
        if (ui.Button("CLOSE UP", help: "The selected entity (Shift+F)", enabled: any)) view.Frame(Bounds(Selected));
        ui.EndPanel();
    }

    void PrefabList(Rectangle at)
    {
        // The search stays put over the list that scrolls.
        int head = ui.Row * 4 + 10;
        ui.BeginPanel("search", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label(nesting ? $"CLICK A PREFAB TO HANG IT UNDER {document.Title(Selected)}" : "PREFABS", nesting ? EditorUi.Amber : EditorUi.Ink);
        ui.Text("search", ref search, "search, * unsaved");
        ui.Text("new", ref freshKey, "Folder/name, for the buttons below");
        ui.Columns(4);
        bool any = document != null;
        if (ui.Button("NEW", help: "Makes an empty prefab by the name above")) New();
        if (ui.Button("RENAME", help: "Gives the open prefab the name above, in the prefabs that use it too", enabled: any)) RenamePrefab();
        if (ui.Button("COPY", help: "Writes a copy of the open prefab by the name above", enabled: any)) CopyPrefab();
        if (ui.Button("DELETE", asked == "delete " + document?.Key, "Deletes the open prefab, when no other uses it", enabled: document != null)) DeletePrefab();
        ui.EndPanel();
        ui.BeginPanel("prefabs", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        string chosen = null, wanted = search.Trim();
        if (named is { } list)
        {
            if (ui.Section(list.Title, EditorUi.Amber, "Prefabs the last message named", [('x', "Close the list")], out char sign))
                foreach (var k in list.Keys) if (ui.Item(k, k == document?.Key, help: k)) chosen = k;
            if (sign == 'x') named = null;
        }
        bool Dirty(string key) => open.TryGetValue(key, out var d) && d.Dirty;
        foreach (var folder in prefabs.Concat(open.Keys).Distinct().Order(StringComparer.Ordinal).GroupBy(k => k.LastIndexOf('/') is >= 0 and var i ? k[..i] : ""))
        {
            var found = folder.Where(k => wanted.Length == 0 || (wanted == "*" ? Dirty(k) : k.Contains(wanted, StringComparison.OrdinalIgnoreCase))).ToList();
            if (found.Count == 0 || !ui.Section($"{(folder.Key == "" ? "(top)" : folder.Key)} ({found.Count})")) continue;
            foreach (var k in found) if (ui.Item(k[(k.LastIndexOf('/') + 1)..], k == document?.Key, Dirty(k), help: k)) chosen = k;
        }
        if (prefabs.Length == 0) ui.Label("none yet under " + project.Prefabs.Folder);
        ui.EndPanel();
        if (chosen == null) return;
        if (nesting)
        {
            if (Dirty(chosen)) Say($"{chosen} has unsaved changes: save it first", bad: true);
            else if (Try(() => document.AddChild(Selected, chosen))) nesting = false;
        }
        else if (chosen != document?.Key) Open(chosen);
    }

    bool IsOpen(int id) => !closed.Contains(document.Key + "#" + document.NodeOf(id).Path);

    /// <summary>Opens what the entity is in, so the tree shows it.</summary>
    void Reveal(int id)
    {
        for (int up = document.World.ParentOf(id); up != 0; up = document.World.ParentOf(up)) closed.Remove(document.Key + "#" + document.NodeOf(up).Path);
    }

    void Tree(Rectangle at)
    {
        int head = ui.Row * 3 + 10;
        ui.BeginPanel("tree head", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label(document == null ? "ENTITIES" : $"ENTITIES OF {document.Key}", EditorUi.Ink);
        if (document == null) { ui.EndPanel(); return; }
        ui.Columns(4);
        if (ui.Button("+ ENTITY", help: "A new entity under the selected one")) Try(() => document.AddChild(Selected));
        if (ui.Button("+ PREFAB", nesting, "Another prefab under the selected entity: click it in the list above")) nesting = !nesting;
        if (ui.Button("COPY", help: "A copy of the selected entities and all below them (Ctrl+D)")) Duplicate();
        if (ui.Button("DELETE", help: "The selected entities and all below them (Del)")) Delete();
        if (ui.Button("MAKE IT A PREFAB", asked?.StartsWith("make ") == true, "The selected entity and all below it become a prefab by the name typed under the search, nested here in their place")) MakePrefab();
        ui.EndPanel();

        bool held = mouse.LeftButton == ButtonState.Pressed;
        if (pressed != null && held && Math.Abs(mouse.Y - pressedY) > ui.Row / 2) dragging = true;
        int target = 0;
        var picked = document.Picked();
        ui.BeginPanel("tree", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        void Line(int id, int depth)
        {
            var node = document.NodeOf(id);
            bool children = document.World.ChildCount(id) > 0, shown = children && IsOpen(id);
            var ink = node.Prefab != null ? new Color(130, 180, 250) : node.Inside ? EditorUi.Dim : document.World.Have<PrefabOnly>(id) ? new Color(170, 190, 150) : EditorUi.Ink;
            bool over = dragging && lastTarget == id;
            var (press, toggle) = ui.Branch(document.Title(id) + (node.Prefab != null ? "  <" + node.Prefab + ">" : ""), depth, children, shown, picked.Contains(id), ink, over);
            if (ui.OnRow) target = id;
            if (toggle && !closed.Remove(document.Key + "#" + node.Path)) closed.Add(document.Key + "#" + node.Path);
            if (press)
            {
                pressedOfMany = !Ctrl && document.Selection.Count > 1 && document.Selection.Contains(node.Path);
                if (!pressedOfMany) Pick(node.Path);
                pressed = Ctrl ? null : node.Path; pressedY = mouse.Y;
            }
            if (shown) foreach (int child in document.World.ChildrenOf(id)) Line(child, depth + 1);
        }
        Line(document.Root, 0);
        ui.EndPanel();
        lastTarget = target;
        if (held) return;
        if (dragging && target != 0 && document.Find(pressed) is var moved && moved != 0 && moved != target)
        {
            if (document.Reparent(target)) { foreach (int id in document.Tops()) Reveal(id); }
            else if (!document.Tops().TrueForAll(document.CanLeave)) Say(Fixed("the root stays"));
            else Say(document.Tops().Exists(id => document.World.IsWithin(target, id)) ? "nothing can hang under itself" : "that is where it hangs");
        }
        else if (!dragging && pressed != null && pressedOfMany) { document.Selected = pressed; gizmo.Cancel(); }
        pressed = null; dragging = pressedOfMany = false;
    }
    /// <summary>The entity the mouse was over in the tree last frame, shown as the place of a drag.</summary>
    int lastTarget;

    void StatusBar(Rectangle at)
    {
        ui.BeginPanel("status", at, EditorUi.Edge);
        if (!string.IsNullOrEmpty(ui.Tip)) ui.Label(ui.Tip, EditorUi.Ink);
        else if (status.Length > 0) ui.Label(status, statusBad ? EditorUi.Red : EditorUi.Dim);
        else if (showPipelines) ui.Label("P: back to the prefabs   click a system: what it does   click a component: marks its systems   coloured bar: batch systems run as one parallel group");
        else if (showParticles) ui.Label("O: back to the prefabs   space: pause   R: restart   F: frame   up, down: emitters   right click on a number: its default   drag a number (Shift slower, Ctrl faster) or click and type   right drag: look round   wheel: nearer");
        else ui.Label("W E R: move, turn, size (Ctrl: in steps)   X: own axes   Ctrl+click: select several   Alt+click: put on the surface   arrows, PgUp, PgDn: nudge   right drag: look round   middle or Shift+right: slide   wheel: nearer   drag in the tree: new parent");
        ui.EndPanel();
    }

    void Capture(string path)
    {
        int w = GraphicsDevice.PresentationParameters.BackBufferWidth, h = GraphicsDevice.PresentationParameters.BackBufferHeight;
        var pixels = new Color[w * h];
        GraphicsDevice.GetBackBufferData(pixels);
        // (what is blended leaves its alpha there, which a window does not show and a picture would)
        for (int i = 0; i < pixels.Length; i++) pixels[i].A = 255;
        using var texture = new Texture2D(GraphicsDevice, w, h);
        texture.SetData(pixels);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        using var file = File.Create(path);
        texture.SaveAsPng(file, w, h);
        Console.WriteLine($"Captured {path}");
    }

    protected override void OnExiting(object sender, EventArgs args)
    {
        // (a picture only: it leaves the files as they are)
        if (options.Capture == null) KeepUnsaved();
        base.OnExiting(sender, args);
    }

    /// <summary>Writes what is not saved where the next start takes it up.</summary>
    void KeepUnsaved()
    {
        var left = new PrefabLibrary(project.Unsaved, project.Components);
        foreach (var d in open.Values)
            if (d.Pending() is { } text) Try(() => PrefabFile.Parse(text).Save(left.PathOf(d.Key)));
            else Drop(d.Key);
        particles?.KeepUnsaved();
    }

    protected override void UnloadContent()
    {
        particles?.Dispose(); meshes?.Dispose(); view?.Dispose(); ui?.Dispose();
        base.UnloadContent();
    }
}
