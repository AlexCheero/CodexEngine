using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>Makes an entity a prefab by the name typed; with no name typed it fills in a guess.</summary>
public delegate void PrefabMaker(EntityDocument document, ref string typed);

/// <summary>
/// The project's scenes, in place of the prefabs: the scenes and what the open one has loaded, by file, on the left, the
/// scene in the middle with a camera that flies, the selected entity's components on the right. Several scenes can be shown
/// together, each in its own place in the world: one is the open one, which the keys, the panels and the brushes work on; a click
/// on something of another opens that.
/// </summary>
public sealed class SceneView
{
    static readonly float[] Speeds = [.5f, 1, 2, 4, 8, 16, 32, 64, 128];

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly EditorView view;
    readonly EditorInput input;
    readonly EntityEditor entities;
    readonly TerrainTools ground;
    readonly PlacingTools placing;
    readonly ScenePanels panels;
    readonly BakePanel baking;
    readonly Inspector inspector;
    readonly EntityPicture picture;
    readonly Action<string, bool> say;
    /// <summary>A prefab is open with changes that are not in its file.</summary>
    readonly Func<string, bool> unsavedPrefab;
    readonly PrefabMaker makePrefab;
    readonly Dictionary<string, SceneDocument> open = new(StringComparer.Ordinal);
    /// <summary>The scenes shown together, the open one among them.</summary>
    readonly List<SceneDocument> shown = new();
    SceneDocument document;
    string[] keys;
    string search = "", freshKey = "";
    bool overwrite, confirmReload;
    int speed = 4;
    /// <summary>The drag that began in the view: 1 looking round and flying, 2 sliding.</summary>
    int moving;
    /// <summary>The camera looked through, by its path.</summary>
    string through;

    public string Title => document == null ? "no scene" : document.Key + (document.Dirty ? " *" : "") + (shown.Count > 1 ? $" + {shown.Count - 1}" : "");
    public bool Any => document != null;
    /// <summary>The open scene, or null.</summary>
    public SceneDocument Current => document;
    /// <summary>The mouse is a terrain brush's.</summary>
    public bool OnTerrain => ground.On;
    /// <summary>Keys and clicks elsewhere would disturb what is held.</summary>
    public bool Busy => entities.Busy || ground.Busy || placing.Busy || moving != 0;
    /// <summary>Makes the palette's pictures.</summary>
    public AssetPictures Pictures { set => placing.Pictures = value; }
    /// <summary>A prefab is in the hand.</summary>
    public bool Placing => placing.On && !ground.On;
    /// <summary>What is near the view is still being read.</summary>
    public bool Loading => shown.Exists(d => d.Loading);

    public SceneView(EditorProject project, EditorUi ui, EditorView view, EditorInput input, MeshCache meshes, Inspector inspector, EntityPicture picture,
        Action<string, bool> say, Func<string, bool> unsavedPrefab, PrefabMaker makePrefab, string first, string select, float[] place)
    {
        this.project = project; this.ui = ui; this.view = view; this.input = input; this.inspector = inspector; this.picture = picture;
        this.say = say; this.unsavedPrefab = unsavedPrefab; this.makePrefab = makePrefab;
        entities = new EntityEditor(project, ui, view, input, meshes, say);
        ground = new TerrainTools(project, ui, view, input, say);
        placing = new PlacingTools(project, ui, view, input, entities, say, unsavedPrefab);
        panels = new ScenePanels(project, ui, entities, view, say);
        baking = new BakePanel(project, ui, say);
        entities.Layer = () => panels.Target;
        entities.Together = shown;
        entities.Extensions = inspector.Extensions;
        entities.Enter = Work;
        keys = SceneSource.Keys(project.Scenes);
        (view.Target, view.Yaw, view.Pitch, view.Distance, view.Orthographic) = (default, .6f, .5f, 20, false);

        var taken = new List<string>();
        foreach (var key in SceneSource.Keys(project.UnsavedScenes))
            Try(() =>
            {
                open[key] = new SceneDocument(project, key, SceneDocument.FolderOf(project.UnsavedScenes, key), all: false);
                taken.Add(key);
            });
        if (taken.Count > 0) say($"took up {taken.Count} scenes left unsaved last time (marked): SAVE keeps the changes, RELOAD drops them", true);
        // (a,b: the first one open, the others beside it)
        var named = first?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        foreach (string key in named) if (!keys.Contains(key) && !open.ContainsKey(key)) say($"no scene {key}", true);
        named = named.Where(k => keys.Contains(k) || open.ContainsKey(k)).ToArray();
        first = named.FirstOrDefault();
        first ??= taken.FirstOrDefault() ?? keys.FirstOrDefault();
        if (first != null) Open(first);
        foreach (string key in named.Skip(1)) Beside(key);
        if (document == null) return;
        if (select != null)
        {
            // (in a cell that is not loaded: looked for in the files)
            if (document.Find(select) == 0 && !document.All().Any(id => document.Title(id) == select)
                && document.Find(select, null).Result.Find(h => h.Path == select || h.Title == select) is { } hit) document.LoadFile(hit.File);
            if (document.Find(select) != 0) document.Selected = select;
            else foreach (int id in document.All()) if (document.Title(id) == select) { document.Selected = document.NodeOf(id).Path; break; }
            entities.Reveal(entities.Selected);
        }
        if (place is not { Length: >= 3 }) return;
        if (place.Length > 3) view.Yaw = place[3] * MathF.PI / 180;
        if (place.Length > 4) view.Pitch = place[4] * MathF.PI / 180;
        view.StandAt(new N.Vector3(place[0], place[1], place[2]));
    }

    bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        { say(e.Message, true); return false; }
    }

    SceneDocument Document(string key)
    {
        if (!open.TryGetValue(key, out var d)) open[key] = d = new SceneDocument(project, key, all: false);
        if (d.TerrainProblem is { } wrong) say(wrong, true);
        return d;
    }

    /// <summary>Makes a scene that is shown the open one; the others stay, and so does the view.</summary>
    void Work(SceneDocument d)
    {
        if (d == document) return;
        document?.Settle();
        document = d;
        through = null; view.Through = null;
        overwrite = confirmReload = false;
        entities.Show(d);
        ground.Show(d);
        placing.Show(d);
        panels.Show(d);
    }

    /// <summary>Shows a scene together with the open one.</summary>
    void Beside(string key) => Try(() =>
    {
        var d = Document(key);
        if (shown.Contains(d)) return;
        shown.Add(d);
        say($"{key} is shown beside {document.Key}: a click on something of it opens it", false);
    });

    /// <summary>Takes a scene out of the view. What is not saved of it stays, marked in the list.</summary>
    void PutAway(SceneDocument d)
    {
        if (shown.Count < 2 || !shown.Remove(d)) return;
        d.Settle();
        d.StopStreaming();
        if (d == document) Work(shown[0]);
    }

    /// <summary>Opens a scene: one that is shown as it is, another in place of all that are.</summary>
    void Open(string key) => Try(() =>
    {
        var d = Document(key);
        if (shown.Contains(d)) { Work(d); return; }
        foreach (var old in shown) old.StopStreaming();
        shown.Clear();
        shown.Add(d);
        Work(d);
        if (d.Streams && d.AllCells.Count > 0 && d.Terrain is null or { Streams: true })
        {
            // (one of many cells: the one nearest to the middle of them)
            var middle = new N.Vector2((float)d.AllCells.Average(c => c.X), (float)d.AllCells.Average(c => c.Z));
            var (x, z) = d.AllCells.MinBy(c => N.Vector2.DistanceSquared(new(c.X, c.Z), middle));
            var at = new N.Vector3((x + .5f) * d.CellSize, 0, (z + .5f) * d.CellSize);
            if (d.Terrain?.Has(at.X, at.Z) == true && d.Terrain.Terrain.TryHeight(at.X, at.Z, out float height)) at.Y = height;
            view.Frame((at, d.CellSize * .6f));
        }
        else if (d.World.ChildCount(d.Root) > 0 || d.Terrain != null) view.Frame(entities.Bounds());
        else { view.Target = default; view.Distance = 20; }
    });

    /// <summary>Another mode is shown.</summary>
    public void Leave() { moving = 0; through = null; view.Through = null; entities.Cancel(); placing.Close(); foreach (var d in shown) d.StopStreaming(); if (ground.On) ground.Switch(); }

    // ---------------------------------------------------------------- what happens to prefabs meanwhile
    public void PrefabSaved(string key) { foreach (var d in open.Values) d.Stale = true; }
    /// <summary>The open scenes that use a prefab.</summary>
    public IEnumerable<string> Using(string prefab) => open.Values.Where(d => d.Uses(prefab)).Select(d => d.Key);
    public void PrefabRenamed(string old, string now) { foreach (var d in open.Values) Try(() => d.Renamed(old, now)); }
    public void SettleAll() { foreach (var d in open.Values) d.Settle(); }

    // ---------------------------------------------------------------- the frame
    public void Settle() => document?.Settle();

    /// <summary>The keys, the camera, the mouse and the picture.</summary>
    public void Frame(Rectangle area, bool inView, float dt)
    {
        Try(baking.Update);
        inView &= !baking.Area(area).Contains(input.Mouse.X, input.Mouse.Y);
        foreach (var d in shown)
        {
            if (!d.Stale) continue;
            // (once, also when it fails: then it shows what it had)
            d.Stale = false;
            Try(d.Refresh);
        }
        if (!ui.Typing && document != null)
        {
            if (input.Pressed(Keys.Escape)) { through = null; overwrite = confirmReload = false; if (!ground.On) placing.Back(); }
            // (W, E, S and D fly while the right button is held)
            if (moving == 0 && !ground.Busy && !placing.Busy && input.Mouse.RightButton == ButtonState.Released)
            {
                entities.Shortcuts(SaveKey, edits: !ground.On);
                if (!input.Ctrl && !entities.Busy && !ui.Holding && input.Pressed(Keys.T)) ground.Switch();
            }
        }
        int camera = through != null ? document.Find(through) : 0;
        if (camera == 0 || !document.World.Have<Camera>(camera)) through = null;
        view.Through = through == null ? null : (document.World.Get<Camera>(camera), document.World.Get<WorldTransform>(camera));
        if (through == null) Fly(inView && !entities.Dragging, dt); else moving = 0;
        See();
        view.Begin(area);
        if (document == null) return;
        document.Symmetry = ground.Symmetry;
        // (nothing comes or goes while something is held)
        if (!entities.Busy && !ground.Busy && !placing.Busy && !ui.Holding && !ui.Typing)
            foreach (var d in shown) d.Stream(view.Eye, view.Orthographic || view.Distance < d.Reach * 4 ? view.Target : view.Eye);
        if (Placing) placing.Edit(inView && moving == 0, panels.Target);
        else if (ground.On) ground.Edit(inView && !entities.Dragging && moving == 0, dt);
        else entities.Edit(inView && !entities.Dragging && moving == 0);
        // (a drag may have moved the camera looked through: that shows next frame)
        if (!shown.Exists(d => d.Terrain != null)) view.SceneGrid();
        foreach (var d in shown) { FarCells(d); if (d.CellSize > 0) Cells(d); GroundTrouble(d); }
        if (panels.Baked && document.CellSize > 0) BakedCells();
        entities.Lines(handles: !ground.On && !Placing);
        if (moving == 1) view.Corner($"{Speeds[speed]:0.#} m/s{(input.Shift ? " x4" : "")}   wheel: speed");
        if (Loading) view.Corner("loading cells");
        if (through != null) view.Corner($"through {document.Title(camera)}   Esc: back");
        picture.Draw(document, ground.Overlay, shown);
    }

    /// <summary>
    /// The picture alone, for one that shows the scene otherwise than it is: nothing in it can be taken hold of.
    /// <paramref name="before"/> changes the open scene's entities and says through which camera it is seen (null: the
    /// view's own); <paramref name="after"/> puts back what it changed, whatever happened between.
    /// </summary>
    public void Watch(Rectangle area, bool inView, float dt, Func<SceneDocument, (Camera, WorldTransform)?> before, Action<SceneDocument> after)
    {
        foreach (var d in shown)
        {
            if (d.Stale) { d.Stale = false; Try(d.Refresh); }
            if (!ui.Holding && !ui.Typing) d.Stream(view.Eye, view.Orthographic || view.Distance < d.Reach * 4 ? view.Target : view.Eye);
        }
        if (document == null) { view.Through = null; view.Begin(area); return; }
        try
        {
            view.Through = before(document);
            if (view.Through == null) Fly(inView, dt); else moving = 0;
            See();
            view.Begin(area);
            if (!shown.Exists(d => d.Terrain != null)) view.SceneGrid();
            if (Loading) view.Corner("loading cells");
            picture.Draw(document, null, shown, moved: true);
        }
        finally { after(document); view.Through = null; }
    }

    /// <summary>A scene's cells and how each stands, found anew only when something of that changed: there may be thousands.</summary>
    sealed class CellLooks
    {
        public (int, int, int, int) Of = (-1, 0, 0, 0);
        public readonly List<(int X, int Z, bool Unsaved, bool Bad, bool Loaded)> All = new();
        public string Said;
        public (int X, int Z)? Trouble;
    }
    readonly Dictionary<SceneDocument, CellLooks> cellLooks = new();

    CellLooks LooksOf(SceneDocument document)
    {
        if (!cellLooks.TryGetValue(document, out var looks)) cellLooks[document] = looks = new();
        var now = (document.Revision, document.UnsavedChanges, document.Problems, document.AllCells.Count);
        if (looks.Of == now) return looks;
        looks.Of = now;
        cells.Clear(); looks.All.Clear();
        foreach (var cell in document.AllCells) cells.Add(cell);
        foreach (string file in document.Files().Keys)
            if (file.StartsWith("cells/", StringComparison.Ordinal) && file["cells/".Length..^SceneSource.Extension.Length].Split('_') is var at) cells.Add((int.Parse(at[0]), int.Parse(at[1])));
        int wrong = 0, amber = 0;
        looks.Trouble = null;
        foreach (var (x, z) in cells)
        {
            bool unsaved = document.IsUnsaved(x, z), bad = document.ProblemOf(x, z) != null;
            if (unsaved) amber++;
            if (bad) { wrong++; looks.Trouble ??= (x, z); }
            looks.All.Add((x, z, unsaved, bad, document.IsLoaded(x, z) || document.AllCells.Count == 0));
        }
        looks.Said = amber + wrong == 0 ? null : $"{(amber > 0 ? $"{amber} cells not saved" : "")}{(wrong > 0 ? $"   {wrong} cells could not be read" : "")}";
        return looks;
    }

    /// <summary>The cells' borders: blue loaded, grey not, amber with changes not saved, red when it could not be read. Those of scenes beside the open one are darker.</summary>
    void Cells(SceneDocument document)
    {
        bool beside = document != this.document;
        float size = document.CellSize;
        var looks = LooksOf(document);
        if (looks.Trouble is var (tx, tz) && told != (document, tx, tz)) { told = (document, tx, tz); say(document.ProblemOf(tx, tz), true); }
        // (a few centimetres a cell is no reason to draw a million lines)
        if (looks.All.Count > 20000) return;
        foreach (var (x, z, unsaved, bad, loaded) in looks.All)
        {
            var ink = bad ? EditorUi.Red : unsaved ? EditorUi.Amber : loaded ? new Color(92, 140, 214) : new Color(96, 100, 110);
            // (just inside its border, or neighbours would hide each other's)
            float inset = Math.Min(size * .01f, .5f), x0 = x * size + inset, z0 = z * size + inset, x1 = (x + 1) * size - inset, z1 = (z + 1) * size - inset;
            if (beside) ink = Color.Lerp(ink, EditorView.Ground, .5f);
            Square(document, x0, z0, x1, z1, ink);
        }
        if (looks.Said != null) view.Corner(beside ? document.Key + ": " + looks.Said : looks.Said);
    }

    /// <summary>As far as there is something to see.</summary>
    void See()
    {
        view.Far = 4000;
        foreach (var d in shown) if (d.Far is { } far) view.Far = Math.Max(view.Far, far.Extent + 2000);
    }

    /// <summary>The borders of far cells that are out of date, on the far ground, and in the corner how many are and of how many it is not known.</summary>
    void FarCells(SceneDocument document)
    {
        if (document.FarProblem != null && toldGround.Add(document.FarProblem)) say(document.FarProblem, true);
        if (document.Far is not { } far) return;
        if (far.Problem != null && toldGround.Add(far.Problem)) say(far.Problem, true);
        foreach (var cell in far.Cells)
        {
            if (cell.Age != FarAge.Old) continue;
            float inset = Math.Min(cell.Side * .01f, 2), x0 = cell.X0 + inset, z0 = cell.Z0 + inset, x1 = cell.X0 + cell.Side - inset, z1 = cell.Z0 + cell.Side - inset;
            var ink = Color.Lerp(EditorUi.Amber, EditorView.Ground, document == this.document ? .1f : .5f);
            Side(x0, z0, x1, z0); Side(x1, z0, x1, z1); Side(x1, z1, x0, z1); Side(x0, z1, x0, z0);

            void Side(float ax, float az, float bx, float bz)
            {
                var last = On(ax, az);
                for (int i = 1; i <= 8; i++) { var next = On(ax + (bx - ax) * i / 8, az + (bz - az) * i / 8); view.Line(last, next, ink, onTop: true); last = next; }
            }
        }
        var aged = far.Aged;
        if (!farSaid.TryGetValue(document, out var said) || said.Aged != aged)
            farSaid[document] = said = (aged, aged is (0, 0) ? null : $"far view: {(aged.Old > 0 ? $"{aged.Old} of {far.Cells.Count} cells out of date (amber): BAKE" : "")}{(aged.Unknown > 0 ? $"  {aged.Unknown} of unknown age" : "")}");
        if (said.Line != null) view.Corner(said.Line);

        N.Vector3 On(float x, float z)
        {
            foreach (var ground in far.Grounds) if (ground.TryHeight(x, z, out float height)) return new(x, height + 1, z);
            return new(x, 1, z);
        }
    }
    readonly Dictionary<SceneDocument, ((int Old, int Unknown) Aged, string Line)> farSaid = new();

    /// <summary>What is wrong with tiles of the ground, said once each.</summary>
    void GroundTrouble(SceneDocument document)
    {
        if (document.Terrain is not { Problems.Count: > 0 } ground) return;
        foreach (string wrong in ground.Problems.Values) if (toldGround.Add(wrong)) say(wrong, true);
        view.Corner("tiles of the ground could not be read");
    }
    readonly HashSet<string> toldGround = new();

    /// <summary>A border drawn on the ground. Far from the view, or where no ground is loaded, in one piece a side: a city has a thousand.</summary>
    void Square(SceneDocument document, float x0, float z0, float x1, float z1, Color ink)
    {
        var terrain = document.Terrain?.Terrain;
        float dx = Math.Max(0, Math.Max(x0 - view.Eye.X, view.Eye.X - x1)), dz = Math.Max(0, Math.Max(z0 - view.Eye.Z, view.Eye.Z - z1));
        bool near = terrain != null && MathF.Max(dx, dz) < Math.Max(600, 2 * (x1 - x0)) && terrain.Covers((x0 + x1) / 2, (z0 + z1) / 2);
        Side(x0, z0, x1, z0); Side(x1, z0, x1, z1); Side(x1, z1, x0, z1); Side(x0, z1, x0, z0);

        void Side(float ax, float az, float bx, float bz)
        {
            int pieces = near ? 16 : 1;
            N.Vector3 last = On(ax, az);
            for (int i = 1; i <= pieces; i++)
            {
                float t = (float)i / pieces;
                var next = On(ax + (bx - ax) * t, az + (bz - az) * t);
                view.Line(last, next, ink);
                last = next;
            }
        }
        N.Vector3 On(float x, float z) => new(x, terrain != null && terrain.TryHeight(x, z, out float height) ? height + .1f : .01f, z);
    }

    /// <summary>The cells the stock bake made, read again after each.</summary>
    void BakedCells()
    {
        if (bakedOf != (document, baking.Done)) { bakedOf = (document, baking.Done); bakedCells = SceneBake.CellsIn(project.BakedOf(document.Key)); }
        if (bakedCells is not { CellSize: > 0 } baked) { view.Corner("not baked into cells"); return; }
        if (baked.Cells.Count > 20000) return;
        float size = baked.CellSize, inset = Math.Min(size * .02f, 1);
        foreach (var (x, z) in baked.Cells) Square(document, x * size + inset, z * size + inset, (x + 1) * size - inset, (z + 1) * size - inset, new Color(178, 120, 232));
    }
    (SceneDocument, int) bakedOf;
    (float CellSize, IReadOnlyList<(int X, int Z)> Cells)? bakedCells;

    readonly HashSet<(int X, int Z)> cells = new();
    /// <summary>The cell whose trouble was said last.</summary>
    (SceneDocument, int, int)? told;

    /// <summary>The right button held looks round, and W A S D, Q and E fly; the middle one slides; the wheel goes nearer, or sets the speed while flying.</summary>
    void Fly(bool inView, float dt)
    {
        bool right = input.Mouse.RightButton == ButtonState.Pressed, middle = input.Mouse.MiddleButton == ButtonState.Pressed;
        if (moving == 0 && inView)
            moving = middle && input.LastMouse.MiddleButton == ButtonState.Released ? 2 : right && input.LastMouse.RightButton == ButtonState.Released ? 1 : 0;
        else if (moving == 1 && !right || moving == 2 && !middle) moving = 0;
        int dx = input.Mouse.X - input.LastMouse.X, dy = input.Mouse.Y - input.LastMouse.Y, notches = input.Wheel / 120;
        // (from above it slides: turning would leave the plan)
        if (moving == 2 || moving == 1 && view.Orthographic) view.Target += (view.Up * dy - view.Right * dx) * view.PixelAt(view.Target);
        else if (moving == 1 && (dx != 0 || dy != 0))
        {
            var eye = view.Standing;
            view.Yaw -= dx * .005f;
            view.Pitch = Math.Clamp(view.Pitch + dy * .005f, -1.55f, 1.55f);
            view.StandAt(eye);
        }
        if (moving == 1 && !ui.Typing)
        {
            if (notches != 0) speed = Math.Clamp(speed + notches, 0, Speeds.Length - 1);
            var ahead = view.Orthographic ? view.Up : view.Forward;
            var way = N.Vector3.Zero;
            if (input.Held(Keys.W)) way += ahead;
            if (input.Held(Keys.S)) way -= ahead;
            if (input.Held(Keys.D)) way += view.Right;
            if (input.Held(Keys.A)) way -= view.Right;
            if (!view.Orthographic && input.Held(Keys.E)) way += N.Vector3.UnitY;
            if (!view.Orthographic && input.Held(Keys.Q)) way -= N.Vector3.UnitY;
            if (way != N.Vector3.Zero) view.Target += N.Vector3.Normalize(way) * (Speeds[speed] * (input.Shift ? 4 : 1) * Math.Min(dt, .1f));
        }
        else if (inView && input.Wheel != 0) view.Distance = Math.Clamp(view.Distance * MathF.Pow(.88f, input.Wheel / 120f), .15f, 3000);
    }

    // ---------------------------------------------------------------- commands
    void Save()
    {
        var (done, line) = Save(document, overwrite);
        overwrite = !done;
        confirmReload = false;
        say(line, !done);
    }

    (bool Done, string Line) Save(SceneDocument d, bool over)
    {
        var (done, line) = d.Save(over);
        if (!done) return (false, line);
        Try(() => SceneDocument.DropPending(SceneDocument.FolderOf(project.UnsavedScenes, d.Key)));
        keys = SceneSource.Keys(project.Scenes);
        return (true, line);
    }

    /// <summary>Saves every scene with changes, shown or not. One that changed outside the editor is left for a SAVE of its own.</summary>
    void SaveAll()
    {
        SettleAll();
        var saved = new List<string>(); var left = new List<string>();
        foreach (var d in open.Values.Where(d => d.Dirty).ToArray())
            if (Save(d, false) is (false, var why)) left.Add(why); else saved.Add(d.Key);
        say(left.Count > 0 ? string.Join("; ", left) : saved.Count > 0 ? "saved " + string.Join(", ", saved) : "nothing to save", left.Count > 0);
    }

    void SaveKey() { if (input.Shift) SaveAll(); else Save(); }

    /// <summary>What starts the game after PLAY HERE's bake.</summary>
    public Action<string> Starter { set => baking.Starter = value; }
    /// <summary>The open scene and the place the view stands at, for a game that is started there; null without a scene.</summary>
    public (string Scene, string At)? Here => document == null ? null : (document.Key, Place());

    /// <summary>
    /// A value from the running game onto the entity it was spawned from, as a step to undo: the scene by its number
    /// (<see cref="FromScene.NumberOf"/>), the entity by its stable id. Null when that is not an open scene or not loaded.
    /// </summary>
    public string Keep(int scene, int stable, Action<SceneDocument, int> set)
    {
        foreach (var d in open.Values)
        {
            // (0: a world of one scene, which it does not name)
            if (scene != 0 ? FromScene.NumberOf(d.Key) != scene : d != document) continue;
            if (d.FindStable(stable) is not (> 0 and var id)) continue;
            d.Settle();
            set(d, id);
            d.Settle();
            return $"{d.Key}: {d.Title(id)}";
        }
        return null;
    }

    /// <summary>The open scene, or null.</summary>
    public EntityDocument Edited => document;

    /// <summary>The place the view stands at, as --at takes it.</summary>
    string Place()
    {
        var eye = view.Standing;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{eye.X:0.##},{eye.Y:0.##},{eye.Z:0.##},{view.Yaw * 180 / MathF.PI:0.#},{view.Pitch * 180 / MathF.PI:0.#}");
    }

    void Bake(bool play)
    {
        if (play && document.Dirty)
        {
            Save();
            if (document.Dirty) return;
        }
        Try(() => baking.Start(document, Place(), play));
    }

    void Reload()
    {
        if (document.Dirty && !confirmReload) { confirmReload = true; say("unsaved changes: RELOAD again to drop them (undo brings them back)", true); return; }
        confirmReload = overwrite = false;
        Try(() => say(document.Reload(), false));
    }

    void New()
    {
        if (freshKey.Trim().Length == 0) { say("type its name first", false); return; }
        if (PrefabFiles.KeyOf(freshKey) is not { } key) { say("a scene's name is a folder's: harbour, or islands/harbour", true); return; }
        // (files do not tell capitals apart)
        if (keys.Concat(open.Keys).Any(k => k.Equals(key, StringComparison.OrdinalIgnoreCase))) { say($"{key} is there already", true); return; }
        freshKey = "";
        Open(key);
        say($"{key}: new, written with SAVE. Components on its root set it up: SceneGrid cuts it into cells", false);
    }

    /// <summary>A prefab, or a mesh in an entity of its own, set down where the middle of the view looks.</summary>
    public bool Place(string prefab, string mesh) => document != null && (mesh != null ? entities.AddMesh(mesh) : entities.Add(prefab));

    /// <summary>Writes what is not saved where the next start takes it up.</summary>
    public void KeepUnsaved()
    {
        foreach (var d in open.Values) Try(() => d.KeepPending(SceneDocument.FolderOf(project.UnsavedScenes, d.Key)));
    }

    // ---------------------------------------------------------------- the panels
    public void TopBar(Rectangle at)
    {
        ui.BeginPanel("scene top", at, EditorUi.Edge);
        ui.Columns((ground.On ? 16 : 17) + ground.SymmetryCells);
        bool any = document != null;
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes the changed files of {SceneDocument.FolderOf(project.Scenes, document.Key)} (Ctrl+S)" : null, enabled: any)) Save();
        if (ui.Button("RELOAD", help: "Reads the files again", enabled: any)) Reload();
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Try(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Try(document.Redo);
        if (ground.On) ground.Bar(); else if (Placing) placing.Bar(); else entities.HandleButtons();
        ground.SymmetryButton();
        if (ui.Button("PLAN", view.Orthographic && view.Pitch == MathF.PI / 2, "From above, without perspective (7)")) entities.Plan();
        if (ui.Button("FLAT", view.Orthographic, "Without perspective (5)")) view.Orthographic = !view.Orthographic;
        entities.ViewButtons();
        bool camera = any && document.World.Have<Camera>(entities.Selected);
        if (ui.Button("THROUGH", through != null, "Looks through the selected camera, until Esc", enabled: camera || through != null)) through = through == null ? document.Selected : null;
        if (ui.Button("TERRAIN", ground.On, "Brushes for the ground in place of the handles (T)", enabled: any)) ground.Switch();
        ui.EndPanel();
    }

    public void Panels(Rectangle left, Rectangle right)
    {
        baking.Draw(new Rectangle(left.Right, left.Y, right.X - left.Right, left.Height));
        int list = left.Height * (placing.Open ? 2 : 1) / 4 + (placing.Open ? 0 : TogetherHeight);
        if (placing.Open && document != null) placing.Palette(new Rectangle(left.X, left.Y, left.Width, list));
        else SceneList(new Rectangle(left.X, left.Y, left.Width, list));
        int head = entities.HeadHeight, at = left.Y + list, more = document == null ? 0 : Math.Min(panels.Height, (left.Height - list - head) / 2);
        panels.Draw(new Rectangle(left.X, at, left.Width, more));
        at += more;
        entities.Palette = (placing.Open, placing.Switch);
        entities.TreeHead(new Rectangle(left.X, at, left.Width, head), document == null ? "ENTITIES" : $"ENTITIES OF {document.Key}", false, () => makePrefab(document, ref freshKey));
        entities.Tree(new Rectangle(left.X, at + head, left.Width, left.Bottom - at - head));
        if (!ground.On && inspector.Extensions != null) right = inspector.Extensions.Beside(right);
        ui.BeginPanel("inspector", right);
        if (ground.On) ground.Panel();
        else if (document != null)
        {
            if (document.LayerOf(entities.Selected) is { } layer)
            {
                if (document.IsLocked(layer)) ui.Label($"its layer, {layer}, is locked", EditorUi.Amber);
                else if (document.IsFixed(entities.Selected))
                {
                    ui.Label($"its layer, {layer}, is generated", EditorUi.Amber);
                    if (ui.Button("OVERRIDE HERE", help: ScenePanels.OverrideHelp)) Try(() => document.Override(layer));
                }
            }
            Try(() => inspector.Draw(document, entities.Selected));
        }
        ui.EndPanel();
    }

    void SceneList(Rectangle at)
    {
        int head = ui.Row * 4 + 10;
        ui.BeginPanel("scene search", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label("SCENES", EditorUi.Ink);
        ui.Text("scene search", ref search, "search (* unsaved), Ctrl+click: beside");
        ui.Text("scene new", ref freshKey, "name, for NEW and MAKE IT A PREFAB");
        ui.Columns(3);
        if (ui.Button("NEW", help: $"Makes an empty scene by the name above, a folder under {project.Scenes}")) New();
        if (baking.Buttons(document != null) is not '\0' and var what) Bake(play: what == 'p');
        ui.EndPanel();
        Together(new Rectangle(at.X, at.Y + head, at.Width, TogetherHeight));
        head += TogetherHeight;
        ui.BeginPanel("scenes", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        bool Dirty(string key) => open.TryGetValue(key, out var d) && d.Dirty;
        string chosen = EntityEditor.List(ui, keys.Concat(open.Keys), search.Trim(), document?.Key, Dirty, key => key != document?.Key && shown.Exists(d => d.Key == key));
        if (keys.Length == 0 && open.Count == 0) ui.Label("none yet under " + project.Scenes);
        ui.EndPanel();
        if (chosen == null || chosen == document?.Key) return;
        if (!input.Ctrl || document == null) Open(chosen);
        else if (shown.Find(d => d.Key == chosen) is { } there) PutAway(there);
        else Beside(chosen);
    }

    int TogetherHeight => shown.Count < 2 ? 0 : ui.Row * (Math.Min(shown.Count, 6) + 1) + 14;

    /// <summary>The scenes shown together, when there are several: which is open, and what passes between them.</summary>
    void Together(Rectangle at)
    {
        if (at.Height == 0) return;
        ui.BeginPanel("scenes together", at);
        SceneDocument work = null, away = null, to = null;
        ui.Columns(2);
        ui.Label($"TOGETHER ({shown.Count})", EditorUi.Ink);
        if (ui.Button("SAVE ALL", help: "Saves every scene with changes (Ctrl+Shift+S)", enabled: open.Values.Any(d => d.Dirty))) SaveAll();
        foreach (var d in shown)
        {
            ui.Columns(3);
            if (ui.Button(d.Key + (d.Dirty ? " *" : ""), d == document, $"{d.Key}: the keys, the panels and the brushes work on the one that is lit")) work = d;
            if (ui.Button("MOVE HERE", help: $"What is selected in {document.Key} becomes part of {d.Key}, in the same place", enabled: d != document && document.Selected != document.NodeOf(document.Root).Path)) to = d;
            if (ui.Button("PUT AWAY", help: $"{d.Key} is not shown any more; what is not saved of it stays")) away = d;
        }
        ui.EndPanel();
        if (entities.Busy) return;
        if (work != null) Work(work);
        else if (away != null) PutAway(away);
        else if (to != null) Try(() => { string from = document.Key; int n = document.MoveTo(to); Work(to); say($"{n} moved from {from} to {to.Key}: undo takes them back in each of the two", false); });
    }
}
