using System.Reflection;
using CodexECS;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

public sealed record EditorOptions(int Width, int Height, string Open, string Select, string Capture);

/// <summary>
/// The editor's window: the project's prefabs and the open one's tree of entities on the left, the entities in 3D in the
/// middle, the selected one's components on the right. A tool: it allocates where that is simpler.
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
    readonly HashSet<string> closed = new(StringComparer.Ordinal);   // folded entities: "key#path"
    /// <summary>The fields drawn as spheres, by component.</summary>
    readonly List<(ComponentType Type, FieldInfo Field)> spheres = new();

    MouseState mouse, lastMouse;
    KeyboardState keys, lastKeys;
    string search = "", freshKey = "", status = "";
    string[] prefabs;
    bool statusBad, overwrite, confirmReload, nesting, markers = true;
    /// <summary>The camera's drag began in the view: 1 turning, 2 sliding.</summary>
    int moving;
    /// <summary>An entity pressed in the tree, where, and whether it is being dragged to a new parent.</summary>
    string pressed;
    int pressedY, frames;
    bool dragging;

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
    }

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
        gizmo.Cancel();
        view.Frame(Bounds());
    });

    void Say(string line, bool bad = false)
    {
        status = line; statusBad = bad;
        Console.WriteLine("editor: " + line);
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

        // A change is one step of undo once the hand lets go.
        if (document != null && !ui.Holding && !ui.Typing && !gizmo.Dragging) document.Settle();
        var title = $"{project.Name}: {document?.Key ?? "no prefab"}{(document?.Dirty == true ? " *" : "")} - Codex Editor";
        if (Window.Title != title) Window.Title = title;
        base.Draw(gameTime);
        if (options.Capture != null && ++frames == 5) { Capture(options.Capture); Exit(); }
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
            if (Pressed(Keys.Escape)) nesting = false;
            if (Pressed(Keys.D1)) Look(MathF.PI, 0);
            if (Pressed(Keys.D2)) Look(MathF.PI / 2, 0);
            if (Pressed(Keys.D3)) Look(0, MathF.PI / 2);
            if (Pressed(Keys.D4)) Look(0, 0);
            if (Pressed(Keys.D5)) view.Orthographic = !view.Orthographic;
        }
        // The arrows and Page Up / Down nudge the selected entity: 5 mm, with Shift 1 mm, with Ctrl 5 cm.
        var step = N.Vector3.Zero;
        if (Pressed(Keys.Left)) step.X--;
        if (Pressed(Keys.Right)) step.X++;
        if (Pressed(Keys.Up)) step.Z--;
        if (Pressed(Keys.Down)) step.Z++;
        if (Pressed(Keys.PageUp)) step.Y++;
        if (Pressed(Keys.PageDown)) step.Y--;
        if (step != N.Vector3.Zero) document.MoveTo(Selected, PlaceOf(Selected) + step * (Shift ? .001f : Ctrl ? .05f : .005f));
    }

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

    /// <summary>The mouse in the view: the gizmo drags the selected entity, a click takes another, Alt and a click puts it on the surface there.</summary>
    void Edit(bool inView)
    {
        bool down = mouse.LeftButton == ButtonState.Pressed, pressed = inView && down && lastMouse.LeftButton == ButtonState.Released;
        int chosen = Selected;
        if (pressed && Alt)
        {
            if (Under(except: chosen) is { Id: not 0 } hit) document.MoveTo(chosen, hit.At);
            else Say("nothing under the mouse to put it on");
            return;
        }
        if (inView || gizmo.Dragging)
        {
            var at = PlaceOf(chosen);
            if (gizmo.Update(view, ref at, mouse.X, mouse.Y, pressed, down, Ctrl)) document.MoveTo(chosen, at);
        }
        if (!pressed || gizmo.Dragging) return;
        int near = markers ? Near() : 0;
        if (near == 0) near = Under(0).Id;
        if (near != 0) { document.Selected = document.NodeOf(near).Path; gizmo.Cancel(); Reveal(near); }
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

    /// <summary>The mesh under the mouse: whose, and where. An entity being placed, with what is below it, is seen past.</summary>
    (int Id, N.Vector3 At) Under(int except)
    {
        var (from, direction) = view.Ray(mouse.X, mouse.Y);
        int best = 0; float nearest = float.MaxValue;
        foreach (int id in All())
        {
            if (!HasMesh(id) || except != 0 && document.World.IsWithin(id, except)) continue;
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
        foreach (int id in All())
        {
            var at = PlaceOf(id);
            if (id == chosen) view.Dot(at, 13, Color.White);
            if (id == chosen || markers && !HasMesh(id)) view.Dot(at, id == near ? 11 : 8, id == chosen ? EditorUi.Amber : ink);
            if (id == chosen || id == near) view.Word(at, document.Title(id), id == chosen ? EditorUi.Amber : ink);
            if (id == chosen || markers)
                foreach (var (type, field) in spheres)
                    if (type.Have(world, id) && field.GetValue(type.Get(world, id)) is float r && r > 0)
                        view.Ball(at, r * world.Get<WorldTransform>(id).Scale, (id == chosen ? EditorUi.Amber : ink) * .8f, onTop: id == chosen);
        }
        // Which way the selected entity is turned: its own axes, short.
        var turn = world.Get<WorldTransform>(chosen).Rotation;
        var place = PlaceOf(chosen);
        float length = view.PixelAt(place) * 40;
        view.Line(place, place + N.Vector3.Transform(N.Vector3.UnitX, turn) * length, new Color(232, 84, 76), onTop: true);
        view.Line(place, place + N.Vector3.Transform(N.Vector3.UnitY, turn) * length, new Color(112, 206, 92), onTop: true);
        view.Line(place, place + N.Vector3.Transform(-N.Vector3.UnitZ, turn) * length, Color.White, onTop: true);
        gizmo.Draw(view, place);
    }

    // ---------------------------------------------------------------- commands
    void Save()
    {
        var (done, say) = document.Save(overwrite);
        overwrite = !done;
        confirmReload = false;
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

    void Delete() { if (!document.Delete(Selected)) Say(Selected == document.Root ? "the root stays" : "part of a nested prefab: open that one to change its tree"); }
    void Duplicate() { if (!document.Duplicate(Selected)) Say(Selected == document.Root ? "a prefab has one root" : "part of a nested prefab: open that one to change its tree"); }

    void New()
    {
        var key = freshKey.Trim().Replace('\\', '/').Trim('/');
        if (key.Length == 0 || key.Split('/').Any(p => p.Length == 0 || p.StartsWith('.') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) { Say("type its name first, with folders: Props/crate"); return; }
        if (project.Prefabs.Has(key) || open.ContainsKey(key)) Say($"{key} is there already");
        else Say($"{key}: new, written with SAVE");
        freshKey = "";
        Open(key);
    }

    // ---------------------------------------------------------------- the panels
    void TopBar(Rectangle at)
    {
        ui.BeginPanel("top", at, EditorUi.Edge);
        ui.Columns(12);
        bool any = document != null;
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes {project.Prefabs.PathOf(document.Key)} (Ctrl+S)" : null, enabled: any)) Save();
        if (ui.Button("RELOAD", help: "Reads the file again", enabled: any)) Reload();
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Try(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Try(document.Redo);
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
        int head = ui.Row * 3 + 10;
        ui.BeginPanel("search", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label(nesting ? $"CLICK A PREFAB TO HANG IT UNDER {document.Title(Selected)}" : "PREFABS", nesting ? EditorUi.Amber : EditorUi.Ink);
        ui.Text("search", ref search, "search, * unsaved");
        ui.Columns(2);
        ui.Text("new", ref freshKey, "Folder/name");
        if (ui.Button("NEW PREFAB", help: "Makes a prefab by the name on the left")) New();
        ui.EndPanel();
        ui.BeginPanel("prefabs", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        string chosen = null, wanted = search.Trim();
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
        int head = ui.Row * 2 + 10;
        ui.BeginPanel("tree head", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label(document == null ? "ENTITIES" : $"ENTITIES OF {document.Key}", EditorUi.Ink);
        if (document == null) { ui.EndPanel(); return; }
        ui.Columns(4);
        if (ui.Button("+ ENTITY", help: "A new entity under the selected one")) Try(() => document.AddChild(Selected));
        if (ui.Button("+ PREFAB", nesting, "Another prefab under the selected entity: click it in the list above")) nesting = !nesting;
        if (ui.Button("COPY", help: "A copy of the selected entity and all below it (Ctrl+D)")) Duplicate();
        if (ui.Button("DELETE", help: "The selected entity and all below it (Del)")) Delete();
        ui.EndPanel();

        bool held = mouse.LeftButton == ButtonState.Pressed;
        if (pressed != null && held && Math.Abs(mouse.Y - pressedY) > ui.Row / 2) dragging = true;
        int target = 0;
        ui.BeginPanel("tree", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        void Line(int id, int depth)
        {
            var node = document.NodeOf(id);
            bool children = document.World.ChildCount(id) > 0, shown = children && IsOpen(id);
            var ink = node.Prefab != null ? new Color(130, 180, 250) : node.Inside ? EditorUi.Dim : document.World.Have<PrefabOnly>(id) ? new Color(170, 190, 150) : EditorUi.Ink;
            bool over = dragging && lastTarget == id;
            var (press, toggle) = ui.Branch(document.Title(id) + (node.Prefab != null ? "  <" + node.Prefab + ">" : ""), depth, children, shown, id == Selected, ink, over);
            if (ui.OnRow) target = id;
            if (toggle && !closed.Remove(document.Key + "#" + node.Path)) closed.Add(document.Key + "#" + node.Path);
            if (press) { document.Selected = node.Path; gizmo.Cancel(); pressed = node.Path; pressedY = mouse.Y; }
            if (shown) foreach (int child in document.World.ChildrenOf(id)) Line(child, depth + 1);
        }
        Line(document.Root, 0);
        ui.EndPanel();
        lastTarget = target;
        if (held) return;
        if (dragging && target != 0 && document.Find(pressed) is var moved && moved != 0 && moved != target)
        {
            if (document.Reparent(moved, target)) Reveal(moved);
            else Say(document.NodeOf(moved).Inside ? "part of a nested prefab: open that one to change its tree" : "it cannot hang there");
        }
        pressed = null; dragging = false;
    }
    /// <summary>The entity the mouse was over in the tree last frame, shown as the place of a drag.</summary>
    int lastTarget;

    void StatusBar(Rectangle at)
    {
        ui.BeginPanel("status", at, EditorUi.Edge);
        if (!string.IsNullOrEmpty(ui.Tip)) ui.Label(ui.Tip, EditorUi.Ink);
        else if (status.Length > 0) ui.Label(status, statusBad ? EditorUi.Red : EditorUi.Dim);
        else ui.Label("right drag: turn   middle or Shift+right: slide   wheel: nearer   Alt+click: put the entity on the surface   Ctrl while dragging: whole cm   arrows, PgUp, PgDn: nudge   drag in the tree: new parent");
        ui.EndPanel();
    }

    void Capture(string path)
    {
        int w = GraphicsDevice.PresentationParameters.BackBufferWidth, h = GraphicsDevice.PresentationParameters.BackBufferHeight;
        var pixels = new Color[w * h];
        GraphicsDevice.GetBackBufferData(pixels);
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
        if (options.Capture == null)
        {
            var left = new PrefabLibrary(project.Unsaved, project.Components);
            foreach (var d in open.Values)
                if (d.Pending() is { } text) Try(() => PrefabFile.Parse(text).Save(left.PathOf(d.Key)));
                else Drop(d.Key);
        }
        base.OnExiting(sender, args);
    }

    protected override void UnloadContent()
    {
        meshes?.Dispose(); view?.Dispose(); ui?.Dispose();
        base.UnloadContent();
    }
}
