using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Lighting;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>The mouse and the keys of a frame and of the one before.</summary>
public sealed class EditorInput
{
    public MouseState Mouse, LastMouse;
    public KeyboardState Keys, LastKeys;

    public bool Pressed(Keys k) => Keys.IsKeyDown(k) && !LastKeys.IsKeyDown(k);
    public bool Held(Keys k) => Keys.IsKeyDown(k);
    public bool Ctrl => Held(Microsoft.Xna.Framework.Input.Keys.LeftControl) || Held(Microsoft.Xna.Framework.Input.Keys.RightControl);
    public bool Shift => Held(Microsoft.Xna.Framework.Input.Keys.LeftShift) || Held(Microsoft.Xna.Framework.Input.Keys.RightShift);
    public bool Alt => Held(Microsoft.Xna.Framework.Input.Keys.LeftAlt) || Held(Microsoft.Xna.Framework.Input.Keys.RightAlt);
    public bool LeftDown => Mouse.LeftButton == ButtonState.Pressed;
    public bool LeftPressed => LeftDown && LastMouse.LeftButton == ButtonState.Released;
    public int Wheel => Mouse.ScrollWheelValue - LastMouse.ScrollWheelValue;
}

/// <summary>
/// The tree and the view of an open document, prefab or scene, and what the mouse and the keys do to its entities there:
/// picking, the handles, the commands on what is selected. A scene differs where it says so: a click takes a nested prefab
/// as a whole first, and the tree is cut up by file.
/// </summary>
public sealed class EntityEditor
{
    readonly EditorProject project;
    readonly EditorUi ui;
    readonly EditorView view;
    readonly EditorInput input;
    readonly MeshCache meshes;
    readonly Action<string, bool> say;
    /// <summary>Fields drawn as spheres, boxes and lines.</summary>
    readonly FieldShapes shapes;
    /// <summary>The entities folded or opened by hand: "key#path".</summary>
    readonly HashSet<string> toggled = new(StringComparer.Ordinal);
    readonly List<(float From, int Id)> near = new();

    EntityDocument document;
    /// <summary>What the gizmo holds, as it was when the drag began.</summary>
    List<(int Id, WorldTransform At)> grabbed = new();
    /// <summary>An entity pressed in the tree, where, and whether it is being dragged to a new parent, with the others selected.</summary>
    string pressed;
    int pressedY;
    /// <summary>The one pressed is one of several selected: they stay so for a drag; let go without one, it alone is.</summary>
    bool pressedOfMany;
    /// <summary>The entity the mouse was over in the tree last frame, shown as the place of a drag.</summary>
    int lastTarget;

    public readonly EditorGizmo Gizmo = new();
    public bool Markers = true;
    /// <summary>The next prefab clicked in the list becomes part of the document.</summary>
    public bool Nesting;
    /// <summary>An entity is being dragged in the tree.</summary>
    public bool Dragging { get; private set; }
    /// <summary>Something is held that a click, a key or a change of what is shown must not disturb.</summary>
    public bool Busy => Gizmo.Dragging || Dragging || shapes.Dragging;

    public EntityEditor(EditorProject project, EditorUi ui, EditorView view, EditorInput input, MeshCache meshes, Action<string, bool> say)
    {
        this.project = project; this.ui = ui; this.view = view; this.input = input; this.meshes = meshes; this.say = say;
        shapes = new FieldShapes(project.Components);
    }

    bool OfScene => document is SceneDocument;
    /// <summary>The scene's ground, or null.</summary>
    Runtime.Terrains.Terrain Ground => (document as SceneDocument)?.Terrain?.Terrain;
    /// <summary>Scenes shown beside the open one: the mouse meets what is in them too.</summary>
    public IReadOnlyList<SceneDocument> Together = [];
    /// <summary>A click took something of another scene: that one becomes the open one.</summary>
    public Action<SceneDocument> Enter;
    public int Selected => document?.Find(document.Selected) ?? 0;

    public void Show(EntityDocument shown)
    {
        document = shown;
        Nesting = Dragging = false;
        pressed = null;
        Cancel();
    }

    /// <summary>Lets go of the handles.</summary>
    public void Cancel() { Gizmo.Cancel(); shapes.Cancel(); }

    void Say(string line, bool bad = false) => say(line, bad);

    void Try(Action what)
    {
        try { what(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or System.Text.Json.JsonException) { Say(e.Message, true); }
    }

    /// <summary>A ball round some entities and what is below them; null: all of the document.</summary>
    public (N.Vector3 Center, float Radius) Bounds(IEnumerable<int> from = null)
    {
        var world = document.World;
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
        if (from == null && Ground is { } ground)
            foreach (var tile in ground.Tiles)
            {
                // (by a few of its heights: a frame is no place for all of them)
                float size = ground.Settings.TileSize;
                for (int i = 0; i < tile.Heights.Length; i += Math.Max(1, tile.Heights.Length / 64))
                {
                    var at = new N.Vector3(tile.X * size, ground.Settings.HeightOf(tile.Heights[i]), tile.Z * size);
                    least = N.Vector3.Min(least, at); most = N.Vector3.Max(most, at + new N.Vector3(size, 0, size));
                }
            }
        // (tiles that are not loaded: where they are, as high as the others)
        if (from == null && document is SceneDocument { Terrain: { Streams: true } streamed })
            foreach (var (x, z) in streamed.AllTiles)
            {
                float size = streamed.Settings.TileSize, y = least.Y <= most.Y ? least.Y : 0;
                least = N.Vector3.Min(least, new(x * size, y, z * size)); most = N.Vector3.Max(most, new((x + 1) * size, y, (z + 1) * size));
            }
        if (from == null && document is SceneDocument { CellSize: > 0 } cells)
            // (those not loaded too, as far as it is known where they are)
            foreach (var (x, z) in cells.AllCells) { least = N.Vector3.Min(least, new(x * cells.CellSize, 0, z * cells.CellSize)); most = N.Vector3.Max(most, new((x + 1) * cells.CellSize, 0, (z + 1) * cells.CellSize)); }
        foreach (int top in from ?? [document.Root])
        {
            // (a scene's root is only its origin: what stands far from there is not framed with it)
            if (!OfScene || top != document.Root || world.ChildCount(top) == 0 && Ground == null && least.X > most.X) Add(top);
            foreach (int id in world.DescendantsOf(top)) Add(id);
        }
        return ((least + most) / 2, Math.Max(.25f, N.Vector3.Distance(least, most) / 2));
    }

    // ---------------------------------------------------------------- the keys
    /// <param name="edits">The keys that change entities are on too; else only those to save, undo and look.</param>
    public void Shortcuts(Action save, bool edits = true)
    {
        if (Busy || ui.Holding) return;
        if (input.Ctrl)
        {
            if (input.Pressed(Keys.S)) save();
            if (input.Pressed(Keys.Z)) { if (input.Shift) Try(document.Redo); else Try(document.Undo); }
            if (input.Pressed(Keys.Y)) Try(document.Redo);
            if (edits && input.Pressed(Keys.D)) Duplicate();
        }
        else
        {
            if (input.Pressed(Keys.F)) view.Frame(input.Shift ? Bounds() : Bounds(document.Tops()));
            if (input.Pressed(Keys.Escape)) Nesting = false;
            if (edits)
            {
                if (input.Pressed(Keys.Delete)) Delete();
                if (input.Pressed(Keys.W)) Gizmo.Use(GizmoMode.Move);
                if (input.Pressed(Keys.E)) Gizmo.Use(GizmoMode.Turn);
                if (input.Pressed(Keys.R)) Gizmo.Use(GizmoMode.Size);
                if (input.Pressed(Keys.X)) Gizmo.UseOwn(!Gizmo.Own);
            }
            if (input.Pressed(Keys.D1)) Look(MathF.PI, 0);
            if (input.Pressed(Keys.D2)) Look(MathF.PI / 2, 0);
            if (input.Pressed(Keys.D3)) Look(0, MathF.PI / 2);
            if (input.Pressed(Keys.D4)) Look(0, 0);
            if (input.Pressed(Keys.D5)) view.Orthographic = !view.Orthographic;
            if (input.Pressed(Keys.D7)) Plan();
        }
        if (!edits) return;
        // The arrows and Page Up / Down nudge the selected entities: in a prefab 5 mm, with Shift 1 mm, with Ctrl 5 cm;
        // in a scene 10 cm, 1 cm and 1 m.
        var step = N.Vector3.Zero;
        if (input.Pressed(Keys.Left)) step.X--;
        if (input.Pressed(Keys.Right)) step.X++;
        if (input.Pressed(Keys.Up)) step.Z--;
        if (input.Pressed(Keys.Down)) step.Z++;
        if (input.Pressed(Keys.PageUp)) step.Y++;
        if (input.Pressed(Keys.PageDown)) step.Y--;
        if (step != N.Vector3.Zero) MoveTo(PlaceOf(Selected) + step * (OfScene ? input.Shift ? .01f : input.Ctrl ? 1 : .1f : input.Shift ? .001f : input.Ctrl ? .05f : .005f));
    }

    public void Look(float yaw, float pitch) { view.Yaw = yaw; view.Pitch = pitch; }
    /// <summary>From above without perspective, north up; again: back to perspective.</summary>
    public void Plan()
    {
        bool there = view.Orthographic && view.Pitch == MathF.PI / 2;
        view.Orthographic = !there;
        if (there) Look(view.Yaw, .6f); else Look(0, MathF.PI / 2);
    }

    /// <summary>Moves what is selected so that the last one picked comes to a place.</summary>
    void MoveTo(N.Vector3 place) => Try(() => document.Carry(document.Grab(), PlaceOf(Selected), place, N.Quaternion.Identity, 1));

    N.Vector3 PlaceOf(int id) => document.World.Get<WorldTransform>(id).Position;

    // ---------------------------------------------------------------- commands
    public void Delete() { Try(() => { if (!document.Delete()) Say(Fixed("the root stays")); }); }
    public void Duplicate() { Try(() => { if (!document.Duplicate()) Say(Fixed("there is one root")); }); }

    /// <summary>Why something selected cannot be taken out of the tree or copied in it.</summary>
    string Fixed(string root) => document.Tops().Contains(document.Root) ? root
        : document is SceneDocument scene && document.Tops().Exists(id => scene.IsOverridable(id)) ? "part of a generated layer: it can be changed and deleted here, not copied or hung elsewhere"
        : (document.Selection.Count > 1 ? "nothing done, one of them is " : "") + "part of a nested prefab: open that one to change its tree";

    /// <summary>
    /// A new entity, or a prefab: in a prefab under the selected entity; in a scene beside it, on what the middle of the view
    /// looks at.
    /// </summary>
    public bool Add(string prefab = null)
    {
        bool done = false;
        Try(() =>
        {
            int parent = Selected;
            if (document is SceneDocument scene)
            {
                parent = parent == document.Root ? parent : document.World.ParentOf(Whole(parent));
                var at = new WorldTransform { Position = Ahead(), Rotation = N.Quaternion.Identity, Scale = 1 };
                scene.PlaceNew(prefab, in at, parent, parent == document.Root ? Layer?.Invoke() : null);
            }
            else document.AddChild(parent, prefab);
            Reveal(Selected);
            done = true;
        });
        return done;
    }

    /// <summary>A new entity that shows a mesh, where <see cref="Add"/> puts one.</summary>
    /// <param name="mesh">A .brm from the content folder.</param>
    public bool AddMesh(string mesh)
    {
        if (!Add()) return false;
        Try(() =>
        {
            var components = project.Components;
            document.Set(Selected, components.Find(nameof(Name)), new Name { Value = Path.GetFileNameWithoutExtension(mesh) });
            var shown = (MeshRef)components.Find(nameof(MeshRef)).Default();
            shown.Mesh = mesh;
            document.Set(Selected, components.Find(nameof(MeshRef)), shown);
        });
        return true;
    }

    /// <summary>In a scene: the layer new entities go to, or null.</summary>
    public Func<string> Layer;

    /// <summary>What is under a pixel, the ground or a mesh, or else the plane at height 0; null when the mouse is over the sky.</summary>
    public N.Vector3? Surface(int x, int y, List<int> past)
    {
        if (Under(x, y, past).At is { } hit) return hit;
        var (from, way) = view.Ray(x, y);
        float far = way.Y < -1e-3f ? -from.Y / way.Y : -1;
        return far is > 0 and < 4000 ? from + way * far : null;
    }

    /// <summary>Where the middle of the view meets a mesh, the terrain or the plane at height 0.</summary>
    N.Vector3 Ahead()
    {
        int x = view.Area.Center.X, y = view.Area.Center.Y;
        if (Under(x, y, []).At is { } hit) return hit;
        var (from, way) = view.Ray(x, y);
        float far = way.Y < -1e-3f ? -from.Y / way.Y : -1;
        return far is > 0 and < 500 ? from + way * far : view.Target;
    }

    // ---------------------------------------------------------------- the mouse in the view
    /// <summary>The gizmo drags the selected entities, a click takes another (with Ctrl one more), Alt and a click puts them on the surface there.</summary>
    public void Edit(bool inView)
    {
        int mx = input.Mouse.X, my = input.Mouse.Y;
        bool click = inView && input.LeftPressed;
        int chosen = Selected;
        if (click && input.Shift && !input.Ctrl && PathOf(chosen) is not 0 and var path)
        {
            if (Surface(mx, my, []) is { } end)
                Try(() =>
                {
                    document.AddChild(path);
                    document.Carry(document.Grab(), PlaceOf(Selected), end, N.Quaternion.Identity, 1);
                    Reveal(Selected);
                });
            return;
        }
        if (click && input.Alt)
        {
            if (Under(mx, my, document.Tops()).At is { } hit) MoveTo(hit);
            else Say("nothing under the mouse to put it on");
            return;
        }
        bool gripped = false;
        if (!Gizmo.Dragging && (inView || shapes.Dragging)) Try(() => gripped = shapes.Edit(view, document, chosen, mx, my, click, input.LeftDown, input.Ctrl));
        if (gripped) return;
        if (inView || Gizmo.Dragging)
        {
            var step = Gizmo.Update(view, PlaceOf(chosen), document.World.Get<WorldTransform>(chosen).Rotation, mx, my, click, input.LeftDown, input.Ctrl);
            if (step == GizmoStep.Grabbed)
                try { grabbed = document.Grab(); }
                catch (InvalidOperationException e) { Say(e.Message, true); Gizmo.Cancel(); return; }
            else if (step == GizmoStep.Dragged) document.Carry(grabbed, Gizmo.Pivot, Gizmo.Place, Gizmo.Turn, Gizmo.Size);
        }
        if (!click || Gizmo.Dragging) return;
        int id = Markers ? Near() : 0;
        if (id == 0)
        {
            (id, _, var of) = Under(mx, my, []);
            if (id != 0 && of != document)
            {
                // (it alone: what is selected there from before is not seen here)
                Enter((SceneDocument)of);
                document.Selected = document.NodeOf(Whole(id)).Path;
                Reveal(Selected);
                return;
            }
        }
        if (id == 0) return;
        // In a scene a nested prefab as a whole; what is inside it when that is selected already.
        if (OfScene && Whole(id) is var whole && (input.Ctrl || !document.World.IsWithin(chosen, whole))) id = whole;
        Pick(document.NodeOf(id).Path);
        Reveal(id);
    }

    /// <summary>The path an entity is or is a point of; 0 for neither.</summary>
    int PathOf(int id) => shapes.IsPath(document.World, id) ? id : id != document.Root && document.World.ParentOf(id) is not 0 and var up && shapes.IsPath(document.World, up) ? up : 0;

    /// <summary>The document's own entity that one is, or that it came with.</summary>
    int Whole(int id)
    {
        while (document.IsPart(id)) id = document.World.ParentOf(id);
        return id;
    }

    /// <summary>A click on an entity: it alone, or with Ctrl one more or one less.</summary>
    void Pick(string path)
    {
        if (input.Ctrl) document.Pick(path); else document.Selected = path;
        Cancel();
    }

    bool HasMesh(int id) => document.World.Have<MeshRef>(id) && meshes.Get(document.World.Get<MeshRef>(id).Mesh) != null;

    /// <summary>It has a marker: no mesh to click on. In a scene not what is inside nested prefabs, but for the one selected (<see cref="Open"/>).</summary>
    bool Shows(int id, int open) => !HasMesh(id) && (open == 0 || !document.IsPart(id) || open > 0 && document.World.IsWithin(id, open));
    /// <summary>The nested prefab whose insides have markers: -1 none, 0 all (a prefab's document).</summary>
    int Open() => !OfScene ? 0 : Whole(Selected) is var whole && whole != document.Root ? whole : -1;

    /// <summary>The marker under the mouse.</summary>
    int Near()
    {
        int best = 0, open = Open(); float nearest = 10;
        foreach (int id in document.Shown(pick: true))
            if (Shows(id, open) && view.Project(PlaceOf(id), out var at))
            {
                float d = Vector2.Distance(at, new Vector2(input.Mouse.X, input.Mouse.Y));
                if (d < nearest) { nearest = d; best = id; }
            }
        return best;
    }

    /// <summary>
    /// The surface under a pixel, in any scene that is shown: whose mesh (0: a terrain), where, or null for none, and in which
    /// document. Entities being placed, with what is below them, are seen past.
    /// </summary>
    (int Id, N.Vector3? At, EntityDocument Of) Under(int x, int y, List<int> past)
    {
        var (from, direction) = view.Ray(x, y);
        float nearest = float.MaxValue;
        int best = 0;
        EntityDocument of = null;
        Meet(document, past);
        if (OfScene) foreach (var other in Together) if (other != document) Meet(other, null);
        return (best, of == null ? null : from + direction * nearest, of);

        void Meet(EntityDocument d, List<int> seenPast)
        {
            if (Cast(d, from, direction, seenPast, ref nearest) is not { } hit) return;
            best = hit; of = d;
        }
    }

    /// <summary>What of one document a ray meets nearer than <paramref name="nearest"/>: a mesh's entity, 0 for its terrain, or null.</summary>
    int? Cast(EntityDocument document, N.Vector3 from, N.Vector3 direction, List<int> past, ref float nearest)
    {
        // The balls round the meshes first; then the triangles of those the ray goes through, the nearest ball first.
        near.Clear();
        foreach (int id in document.Shown(pick: true))
        {
            if (!HasMesh(id)) continue;
            ref readonly var at = ref document.World.Get<WorldTransform>(id);
            var mesh = meshes.Get(document.World.Get<MeshRef>(id).Mesh);
            var middle = at.Position + N.Vector3.Transform(mesh.Center * at.Scale, at.Rotation) - from;
            float radius = mesh.Radius * MathF.Abs(at.Scale), along = N.Vector3.Dot(middle, direction), off = middle.LengthSquared() - along * along;
            if (off > radius * radius || along < -radius) continue;
            if (past != null && past.Exists(p => document.World.IsWithin(id, p))) continue;
            near.Add((along - MathF.Sqrt(radius * radius - Math.Max(0, off)), id));
        }
        near.Sort();
        int? best = null;
        foreach (var (begins, id) in near)
        {
            if (begins > nearest) break;
            if (meshes.Get(document.World.Get<MeshRef>(id).Mesh).Raycast(in document.World.Get<WorldTransform>(id), from, direction) is { } t && t < nearest) { nearest = t; best = id; }
        }
        if ((document as SceneDocument)?.TryGround(from, direction, Math.Min(nearest, 8000), out var ground) == true && N.Vector3.Distance(from, ground) < nearest)
        {
            nearest = N.Vector3.Distance(from, ground);
            best = 0;
        }
        return best;
    }

    // ---------------------------------------------------------------- over the picture
    /// <summary>Draws the gizmos of extensions too, or null.</summary>
    public ExtensionHost Extensions;
    static readonly Color Ink = new(120, 200, 235);

    /// <summary>Gathers the lines, dots and names over the document; its meshes are the picture's.</summary>
    /// <param name="handles">The mouse is the entities': the gizmo shows, and names under the mouse.</param>
    public void Lines(bool handles = true)
    {
        var world = document.World;
        bool hovers = view.Area.Contains(input.Mouse.X, input.Mouse.Y) && !Gizmo.Dragging && !Gizmo.Over && Markers && handles;
        int chosen = Selected, under = hovers ? Near() : 0, open = Open();
        var picked = document.Picked().ToHashSet();
        foreach (int id in document.Shown())
        {
            bool mine = picked.Contains(id), marked = Markers && Shows(id, open);
            if (mine || marked)
            {
                var at = PlaceOf(id);
                // (the white rim: the last one picked, where the gizmo is)
                if (id == chosen) view.Dot(at, 13, Color.White);
                view.Dot(at, id == under ? 11 : 8, mine ? EditorUi.Amber : Ink);
                if (mine && (picked.Count <= 12 || id == chosen) || id == under) view.Word(at, document.Title(id), mine ? EditorUi.Amber : Ink);
            }
            if (mine || Markers)
            {
                if (mine || open == 0 || !document.IsPart(id) || open > 0 && world.IsWithin(id, open)) shapes.Lines(view, world, id, mine ? EditorUi.Amber : Ink, onTop: mine, grips: handles && id == chosen);
                if (world.Have<Camera>(id) && view.Through == null) Frustum(in world.Get<Camera>(id), in world.Get<WorldTransform>(id), mine ? EditorUi.Amber : Ink);
                if (world.Have<SunLight>(id)) Arrow(in world.Get<WorldTransform>(id), mine ? EditorUi.Amber : new Color(250, 220, 120));
            }
        }
        Extensions?.Gizmos(view, document, picked, Markers);
        if (view.Through != null || !handles) return;
        // Which way the selected entity is turned: its own axes, short.
        var turn = world.Get<WorldTransform>(chosen).Rotation;
        var place = PlaceOf(chosen);
        float length = view.PixelAt(place) * 40;
        view.Line(place, place + N.Vector3.Transform(N.Vector3.UnitX, turn) * length, new Color(232, 84, 76), onTop: true);
        view.Line(place, place + N.Vector3.Transform(N.Vector3.UnitY, turn) * length, new Color(112, 206, 92), onTop: true);
        view.Line(place, place + N.Vector3.Transform(-N.Vector3.UnitZ, turn) * length, Color.White, onTop: true);
        Gizmo.Draw(view, place, turn);
    }

    /// <summary>What a camera sees, as far as a few metres, on a screen 16 by 9.</summary>
    void Frustum(in Camera camera, in WorldTransform at, Color color)
    {
        N.Vector3 right = N.Vector3.Transform(N.Vector3.UnitX, at.Rotation), up = N.Vector3.Transform(N.Vector3.UnitY, at.Rotation), ahead = N.Vector3.Transform(-N.Vector3.UnitZ, at.Rotation);
        float depth = Math.Clamp(camera.Far, camera.Near, 3);
        bool flat = camera.OrthographicHeight > 0;
        Span<N.Vector3> corners = stackalloc N.Vector3[8];
        for (int c = 0; c < 8; c++)
        {
            float far = c < 4 ? camera.Near : depth, high = flat ? camera.OrthographicHeight / 2 : MathF.Tan(camera.FieldOfView / 2) * far, wide = high * 16 / 9;
            corners[c] = at.Position + ahead * far + right * ((c & 3) is 1 or 2 ? wide : -wide) + up * ((c & 3) >= 2 ? high : -high);
        }
        for (int i = 0; i < 4; i++)
        {
            view.Line(corners[i], corners[(i + 1) % 4], color);
            view.Line(corners[4 + i], corners[4 + (i + 1) % 4], color);
            view.Line(corners[i], corners[4 + i], color);
        }
        // (which way is up)
        var top = (corners[6] + corners[7]) / 2; var half = (corners[6] - corners[7]) * .15f;
        view.Line(top - half, top + up * half.Length() * 1.5f, color); view.Line(top + half, top + up * half.Length() * 1.5f, color);
    }

    /// <summary>Which way a sun shines: an arrow of one size on the screen.</summary>
    void Arrow(in WorldTransform at, Color color)
    {
        float unit = view.PixelAt(at.Position);
        N.Vector3 right = N.Vector3.Transform(N.Vector3.UnitX, at.Rotation), up = N.Vector3.Transform(N.Vector3.UnitY, at.Rotation), ahead = N.Vector3.Transform(-N.Vector3.UnitZ, at.Rotation);
        var tip = at.Position + ahead * (90 * unit);
        view.Circle(at.Position, right, up, 14 * unit, color, onTop: true);
        for (int i = 0; i < 4; i++)
        {
            var side = i switch { 0 => right, 1 => up, 2 => -right, _ => -up };
            view.Line(at.Position + side * (14 * unit), at.Position + side * (14 * unit) + ahead * (40 * unit), color, onTop: true);
            view.Line(tip, tip - ahead * (16 * unit) + side * (7 * unit), color, onTop: true);
        }
        view.Line(at.Position, tip, color, onTop: true);
    }

    // ---------------------------------------------------------------- the tree
    string Fold(int id) => document.Key + "#" + document.NodeOf(id).Path;
    // (a scene's nested prefabs are folded until asked for: there may be thousands)
    bool IsOpen(int id) => toggled.Contains(Fold(id)) == (OfScene && document.NodeOf(id).Prefab != null);
    void Toggle(int id) { if (!toggled.Remove(Fold(id))) toggled.Add(Fold(id)); }

    /// <summary>The entity the tree is to come to when it is next drawn, or 0.</summary>
    int revealed;

    /// <summary>Opens what the entity is in, so the tree shows it.</summary>
    public void Reveal(int id)
    {
        revealed = id;
        for (int up = document.World.ParentOf(id); up != 0; up = document.World.ParentOf(up)) if (!IsOpen(up)) Toggle(up);
    }

    /// <summary>The buttons over the tree. <paramref name="make"/>: the selected entity becomes a prefab.</summary>
    public void TreeHead(Rectangle at, string title, bool making, Action make)
    {
        ui.BeginPanel("tree head", at);
        ui.Label(title, EditorUi.Ink);
        if (document == null) { ui.EndPanel(); return; }
        ui.Columns(4);
        string where = OfScene ? "beside the selected one, where the view looks" : "under the selected one";
        if (ui.Button("+ ENTITY", help: "A new entity " + where)) Add();
        if (Palette is { } palette) { if (ui.Button("+ PREFAB", palette.Shown, "Takes a prefab from the list above into the hand, to set down in the view")) palette.Switch(); }
        else if (ui.Button("+ PREFAB", Nesting, $"A prefab {where}: click it in the list above")) Nesting = !Nesting;
        if (ui.Button("COPY", help: "A copy of the selected entities and all below them (Ctrl+D)")) Duplicate();
        if (ui.Button("DELETE", help: "The selected entities and all below them (Del)")) Delete();
        if (ui.Button("MAKE IT A PREFAB", making, "The selected entity and all below it become a prefab by the name typed under the search, nested here in their place")) make();
        ui.EndPanel();
    }

    /// <summary>In a scene, what + PREFAB does instead: whether the palette shows, and the switch.</summary>
    public (bool Shown, Action Switch)? Palette;

    public int HeadHeight => ui.Row * 3 + 10;

    public void Tree(Rectangle at)
    {
        if (document == null) { ui.BeginPanel("tree", at); ui.EndPanel(); return; }
        bool held = input.LeftDown;
        if (pressed != null && held && Math.Abs(input.Mouse.Y - pressedY) > ui.Row / 2) Dragging = true;
        int target = 0;
        var picked = document.Picked().ToHashSet();
        ui.BeginPanel("tree", at);
        void Line(int id, int depth, bool alone = false)
        {
            bool children = !alone && document.World.ChildCount(id) > 0, shown = children && IsOpen(id);
            if (id == revealed) { ui.ScrollHere(); revealed = 0; }
            // (those scrolled away only take their place)
            if (!ui.SkipRow())
            {
                var node = document.NodeOf(id);
                var ink = node.Prefab != null ? new Color(130, 180, 250) : document.IsPart(id) ? EditorUi.Dim : document.World.Have<PrefabOnly>(id) ? new Color(170, 190, 150) : EditorUi.Ink;
                bool over = Dragging && lastTarget == id;
                var (press, toggle) = ui.Branch(document.Title(id) + (node.Prefab != null ? "  <" + node.Prefab + ">" : ""), depth, children, shown, picked.Contains(id), ink, over);
                if (ui.OnRow) target = id;
                if (toggle) Toggle(id);
                if (press)
                {
                    pressedOfMany = !input.Ctrl && document.Selection.Count > 1 && document.Selection.Contains(node.Path);
                    if (!pressedOfMany) Pick(node.Path);
                    pressed = input.Ctrl ? null : node.Path; pressedY = input.Mouse.Y;
                }
            }
            if (shown) foreach (int child in document.World.ChildrenOf(id)) Line(child, depth + 1);
        }
        if (document is SceneDocument scene)
        {
            Line(scene.Root, 0, alone: true);
            foreach (var (file, tops) in scene.Files())
            {
                bool changed = scene.Unsaved.Contains(file), cell = scene.Streams && file.StartsWith("cells/", StringComparison.Ordinal);
                // (those of cells that come and go are folded until looked into, or until something in them is clicked in the view)
                bool show = revealed != 0 && tops.Exists(id => scene.World.IsWithin(revealed, id));
                if (!ui.Section(file[..^(file == Runtime.Scenes.SceneSource.MainFile ? ".json" : Runtime.Scenes.SceneSource.Extension).Length], changed ? EditorUi.Amber : null,
                    $"{file}: {tops.Count} entities right under the root{(changed ? ", not saved" : "")}", closed: cell, open: show)) continue;
                foreach (int id in tops) Line(id, 1);
            }
        }
        else Line(document.Root, 0);
        ui.EndPanel();
        revealed = 0;
        lastTarget = target;
        if (held) return;
        if (Dragging && target != 0 && document.Find(pressed) is var moved && moved != 0 && moved != target) Try(() =>
        {
            if (document.Reparent(target)) { foreach (int id in document.Tops()) Reveal(id); }
            else if (!document.Tops().TrueForAll(document.CanLeave)) Say(Fixed("the root stays"));
            else Say(document.Tops().Exists(id => document.World.IsWithin(target, id)) ? "nothing can hang under itself" : "that is where it hangs");
        });
        else if (!Dragging && pressed != null && pressedOfMany) { document.Selected = pressed; Cancel(); }
        pressed = null; Dragging = pressedOfMany = false;
    }

    // ---------------------------------------------------------------- shared buttons and lists
    /// <summary>MOVE, TURN, SIZE and LOCAL.</summary>
    public void HandleButtons()
    {
        if (ui.Button("MOVE", Gizmo.Mode == GizmoMode.Move, "Arrows on the selected entity (W); Ctrl while dragging: whole centimetres")) Gizmo.Use(GizmoMode.Move);
        if (ui.Button("TURN", Gizmo.Mode == GizmoMode.Turn, "Rings round the selected entity (E); Ctrl while dragging: 5 degree steps")) Gizmo.Use(GizmoMode.Turn);
        if (ui.Button("SIZE", Gizmo.Mode == GizmoMode.Size, "One handle: the transform has one scale (R); Ctrl while dragging: tenths")) Gizmo.Use(GizmoMode.Size);
        if (ui.Button("LOCAL", Gizmo.Own, "Arrows and rings along the axes of the entity picked last, not the document's (X)")) Gizmo.UseOwn(!Gizmo.Own);
    }

    /// <summary>MARKERS, FRAME and ALL.</summary>
    public void ViewButtons()
    {
        if (ui.Button("MARKERS", Markers, "Dots at the entities without a mesh, their spheres, cameras and suns")) Markers = !Markers;
        if (ui.Button("LIGHTS", view.LocalLights, "The local lights, with their shadows")) view.LocalLights = !view.LocalLights;
        if (ui.Button("MATERIAL", view.Materials, "The meshes' material files; off: their own textures and colours alone")) view.Materials = !view.Materials;
        if (ui.Button("FRAME", help: "What is selected in view (F)", enabled: document != null)) view.Frame(Bounds(document.Tops()));
        if (ui.Button("ALL", help: "The whole of it in view (Shift+F)", enabled: document != null)) view.Frame(Bounds());
    }

    /// <summary>Keys as a list by folder; the one clicked, or null. "*" finds those with unsaved changes.</summary>
    public static string List(EditorUi ui, IEnumerable<string> keys, string wanted, string chosen, Func<string, bool> dirty, Func<string, bool> beside = null)
    {
        string clicked = null;
        foreach (var (folder, inside) in ByFolder(keys))
        {
            var found = wanted.Length == 0 ? inside : Array.FindAll(inside, k => wanted == "*" ? dirty(k) : k.Contains(wanted, StringComparison.OrdinalIgnoreCase));
            if (found.Length == 0 || !ui.Section($"{(folder == "" ? "(top)" : folder)} ({found.Length})")) continue;
            var (first, end) = ui.Rows(found.Length);
            for (int i = first; i < end; i++)
                if (found[i] is var k && ui.Item(k[(k.LastIndexOf('/') + 1)..], k == chosen, dirty(k), beside?.Invoke(k) == true ? Ink : null, k)) clicked = k;
            ui.RowsAfter(found.Length - end);
        }
        return clicked;
    }

    /// <summary>The lists sorted into folders before, by what is in them: thousands of keys are not sorted anew each frame.</summary>
    static readonly Dictionary<(int Count, int Hash), (string Folder, string[] Keys)[]> sorted = new();

    static (string Folder, string[] Keys)[] ByFolder(IEnumerable<string> keys)
    {
        var hash = new HashCode();
        int count = 0;
        foreach (string k in keys) { hash.Add(k); count++; }
        var name = (count, hash.ToHashCode());
        if (sorted.TryGetValue(name, out var known)) return known;
        if (sorted.Count > 16) sorted.Clear();
        return sorted[name] = keys.Distinct().Order(StringComparer.Ordinal).GroupBy(k => k.LastIndexOf('/') is >= 0 and var i ? k[..i] : "").Select(g => (g.Key, g.ToArray())).ToArray();
    }
}
