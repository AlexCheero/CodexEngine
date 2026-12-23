using CodexECS;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

public sealed record EditorOptions(int Width, int Height, string Open, string Select, string Capture, bool Pipelines = false, string Pipeline = null, bool Particles = false, string Particle = null,
    float[] At = null, bool OnCpu = false, bool Scenes = false, string Scene = null, float[] Place = null, bool Assets = false, string Profile = null, bool Animations = false, string Animation = null,
    bool Layouts = false, string Layout = null, bool Timelines = false, string Timeline = null, bool Materials = false, string Material = null, bool Tools = false,
    bool Graphs = false, string Graph = null);

/// <summary>What the window shows.</summary>
enum EditorMode { Prefabs, Scenes, Particles, Pipelines, Materials, Assets, Animations, Layouts, Timelines, Graphs, Live, Profiler, Tools }

/// <summary>
/// The editor's window: the project's prefabs and the open one's tree of entities on the left, the entities in 3D in the
/// middle, the selected one's components on the right; or in their place the project's scenes (<see cref="SceneView"/>), its
/// pipelines (<see cref="PipelineView"/>), its particle effects (<see cref="ParticleView"/>), its materials (<see cref="MaterialView"/>), its shader graphs (<see cref="ShaderGraphView"/>), its animation
/// (<see cref="AnimationView"/>), its timelines (<see cref="TimelineView"/>), its interface's screens
/// (<see cref="LayoutView"/>) or its files (<see cref="AssetBrowser"/>).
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
    /// <summary>Draws the open prefab's or scene's meshes, made when one is first shown.</summary>
    EntityPicture picture;
    EntityEditor entities;
    EditorMode mode;
    /// <summary>The others, read when first looked at.</summary>
    SceneView scenes;
    PipelineView pipelines;
    ParticleView particles;
    AnimationView animations;
    MaterialView materials;
    ShaderGraphView graphs;
    /// <summary>There from the start: it imports while anything else is shown.</summary>
    AssetBrowser assets;
    AssetPictures assetPictures;
    /// <summary>Exporting, and what extensions bring.</summary>
    ToolsView tools;
    /// <summary>The game started from here, and the views into it.</summary>
    PlayTools play;
    /// <summary>The scenes were edited last, not the prefabs: where an asset is placed.</summary>
    bool scenesLast;
    LayoutView layouts;
    TimelineView timelines;
    /// <summary>Where the camera was left in each of those that have one.</summary>
    readonly Dictionary<EditorMode, (N.Vector3 Target, float Yaw, float Pitch, float Distance, bool Flat)> cameras = new();

    readonly EditorInput input = new();
    /// <summary>The name typed for a new, renamed or copied prefab.</summary>
    string search = "", freshKey = "", status = "";
    string[] prefabs;
    bool statusBad, overwrite, confirmReload;
    /// <summary>What a second click would do now (<see cref="Sure"/>).</summary>
    string asked;
    /// <summary>Prefabs a message named, kept as a list to open them from; null when there is none.</summary>
    (string Title, List<string> Keys)? named;
    /// <summary>The camera's drag began in the view: 1 turning, 2 sliding.</summary>
    int moving;
    int frames, shots;

    public EditorApp(EditorProject project, EditorOptions options)
    {
        this.project = project; this.options = options;
        var device = new GraphicsDeviceManager(this)
        {
            PreferredBackBufferWidth = options.Width, PreferredBackBufferHeight = options.Height,
            SynchronizeWithVerticalRetrace = true, PreferredDepthStencilFormat = DepthFormat.Depth24Stencil8, IsFullScreen = false,
        };
        // (the picture goes into a part of the window and leaves the rest)
        device.PreparingDeviceSettings += (_, e) => e.GraphicsDeviceInformation.PresentationParameters.RenderTargetUsage = RenderTargetUsage.PreserveContents;
        Window.AllowUserResizing = true;
        Window.Title = project.Name + ": loading";
        IsMouseVisible = true;
        IsFixedTimeStep = false;
    }

    protected override void LoadContent()
    {
        ui = new EditorUi(GraphicsDevice, Path.Combine(AppContext.BaseDirectory, "Fonts"));
        view = new EditorView(GraphicsDevice);
        inspector = new Inspector(project, ui, (line, bad) => Say(line, bad), OpenMaterial, MaterialsChanged);
        meshes = new MeshCache(GraphicsDevice, project);
        entities = new EntityEditor(project, ui, view, input, meshes, (line, bad) => Say(line, bad));
        tools = new ToolsView(project, ui, (line, bad) => Say(line, bad), () => scenesLast || mode == EditorMode.Scenes ? scenes?.Current : document, key => { if (mode != EditorMode.Prefabs) Switch(EditorMode.Prefabs); Open(key); });
        entities.Extensions = inspector.Extensions = tools.Extensions;
        prefabs = project.Prefabs.Keys();
        assetPictures = new AssetPictures(GraphicsDevice, project);
        assets = new AssetBrowser(project, ui, assetPictures, importing: options.Capture == null, (line, bad) => Say(line, bad), key => { Switch(EditorMode.Prefabs); Open(key); },
            key => { Switch(EditorMode.Particles); particles.Open(key); }, key => { Switch(EditorMode.Animations); animations.Open(key); }, OpenMaterial, OpenGraph, PlaceAsset);
        assets.Changed += Reimported;
        play = new PlayTools(GraphicsDevice, project, ui, inspector, (line, bad) => Say(line, bad), Keep) { Here = () => scenes?.Here };
        TakeUpUnsaved();
        if (options.Open != null)
        {
            if (project.Prefabs.Has(options.Open)) Open(options.Open);
            else Say($"no prefab {options.Open}", bad: true);
        }
        else if (document == null && prefabs.Length > 0) Open(prefabs[0]);
        if (options.Select != null && document != null)
            foreach (int id in document.All()) if (document.Title(id) == options.Select) { document.Selected = document.NodeOf(id).Path; break; }
        if (options.Pipelines) Switch(EditorMode.Pipelines);
        else if (options.Particles) Switch(EditorMode.Particles);
        else if (options.Layouts) Switch(EditorMode.Layouts);
        else if (options.Timelines) Switch(EditorMode.Timelines);
        else if (options.Scenes) Switch(EditorMode.Scenes);
        else if (options.Animations) Switch(EditorMode.Animations);
        else if (options.Materials) Switch(EditorMode.Materials);
        else if (options.Graphs) Switch(EditorMode.Graphs);
        else if (options.Assets) Switch(EditorMode.Assets);
        else if (options.Tools) Switch(EditorMode.Tools);
    }

    /// <summary>Imports wrote files: what is shown is made from them anew.</summary>
    void Reimported(IReadOnlyList<string> changed)
    {
        meshes.Forget(changed);
        play?.Wrote(changed);
        picture?.Forget(changed);
        materials?.Reimported(changed);
        graphs?.Reimported(changed);
        inspector.Forget();
        animations?.Changed(changed);
        var keys = changed.Where(p => p.EndsWith(PrefabFile.Extension, StringComparison.OrdinalIgnoreCase))
            .Select(p => Path.GetRelativePath(project.Prefabs.Folder, Path.Combine(project.Content, p)).Replace('\\', '/')).Where(p => !p.StartsWith("../")).Select(p => p[..^PrefabFile.Extension.Length]).ToArray();
        if (keys.Length == 0) return;
        prefabs = project.Prefabs.Keys();
        foreach (string key in keys)
        {
            if (open.TryGetValue(key, out var its) && !its.Dirty && project.Prefabs.Has(key)) Try(() => its.Reload());
            scenes?.PrefabSaved(key);
        }
        foreach (var d in open.Values) if (d.Nests) Try(d.Refresh);
    }

    /// <summary>A prefab or a mesh out of the asset browser into the prefab or scene edited last, which is then shown.</summary>
    void PlaceAsset(string prefab, string mesh)
    {
        if (prefab != null && open.TryGetValue(prefab, out var its) && its.Dirty) { Say($"{prefab} has unsaved changes: save it first", bad: true); return; }
        if (scenesLast ? scenes?.Any != true : document == null) { Say("open a prefab or a scene first", bad: true); return; }
        Switch(scenesLast ? EditorMode.Scenes : EditorMode.Prefabs);
        if (scenesLast ? scenes.Place(prefab, mesh) : mesh != null ? entities.AddMesh(mesh) : entities.Add(prefab)) Say($"placed {prefab ?? mesh}");
    }

    void OpenMaterial(string name) { if (mode != EditorMode.Materials) Switch(EditorMode.Materials); materials.Open(name); }

    void OpenGraph(string name) { if (mode != EditorMode.Graphs) Switch(EditorMode.Graphs); graphs.Open(name); }

    /// <summary>A graph or what was made of it was written or taken away: from the content folder.</summary>
    void GraphsChanged(string file)
    {
        if (file.EndsWith(CodexEngine.Runtime.ShaderGraphs.ShaderGraphFile.Extension, StringComparison.OrdinalIgnoreCase)) { assets.LookAgain(); return; }
        MaterialsChanged(file);
        play.Wrote([file]);
    }

    /// <summary>A material was written or taken away, or which of them a mesh has: a file from the content folder.</summary>
    void MaterialsChanged(string file)
    {
        picture?.ReloadMaterial(file);
        materials?.Reimported([file]);
        inspector.Forget();
        assets.LookAgain();
    }

    EntityPicture Picture => picture ??= new EntityPicture(GraphicsDevice, view, meshes, project.Content);

    /// <summary>To the scenes, the pipelines or the particle effects, and from the one shown back to the prefabs. Each has its own place for the camera.</summary>
    void Switch(EditorMode to)
    {
        if (to == mode) to = EditorMode.Prefabs;
        cameras[mode] = (view.Target, view.Yaw, view.Pitch, view.Distance, view.Orthographic);
        if (mode is EditorMode.Scenes or EditorMode.Timelines) scenes.Leave();
        // (a timeline is seen in the scene, from where that is)
        if (mode is EditorMode.Scenes or EditorMode.Timelines) cameras[mode == EditorMode.Scenes ? EditorMode.Timelines : EditorMode.Scenes] = cameras[mode];
        if (mode is EditorMode.Scenes or EditorMode.Prefabs) scenesLast = mode == EditorMode.Scenes;
        mode = to;
        moving = 0;
        entities.Cancel();
        entities.Nesting = false;
        view.Wide = to is EditorMode.Scenes or EditorMode.Timelines;
        if (cameras.TryGetValue(to, out var at)) (view.Target, view.Yaw, view.Pitch, view.Distance, view.Orthographic) = at;
        switch (to)
        {
            case EditorMode.Scenes:
            case EditorMode.Timelines:
                scenes ??= new SceneView(project, ui, view, input, meshes, inspector, Picture, (line, bad) => Say(line, bad),
                    key => open.TryGetValue(key, out var d) && d.Dirty, MakePrefab, options.Scene, options.Select, options.Place) { Starter = play.Start, Pictures = assetPictures };
                if (to == EditorMode.Timelines) timelines ??= new TimelineView(project, ui, view, input, scenes, (line, bad) => Say(line, bad), options.Timeline);
                break;
            case EditorMode.Pipelines:
                pipelines ??= new PipelineView(project, ui, (line, bad) => Say(line, bad), options.Pipeline, options.Select, options.Profile);
                break;
            case EditorMode.Particles:
                view.Orthographic = false;
                particles ??= new ParticleView(GraphicsDevice, project, ui, view, (line, bad) => Say(line, bad), options.Particle, options.OnCpu ? CodexEngine.Rendering.ParticleMode.Cpu : CodexEngine.Rendering.ParticleMode.Gpu);
                break;
            case EditorMode.Animations:
                view.Orthographic = false;
                animations ??= new AnimationView(GraphicsDevice, project, ui, view, (line, bad) => Say(line, bad), options.Animation);
                break;
            case EditorMode.Layouts:
                layouts ??= new LayoutView(this, project, ui, (line, bad) => Say(line, bad), options.Layout);
                break;
            case EditorMode.Materials:
                view.Orthographic = false;
                materials ??= new MaterialView(GraphicsDevice, project, ui, view, meshes, assetPictures, (line, bad) => Say(line, bad),
                    key => { if (mode != EditorMode.Prefabs) Switch(EditorMode.Prefabs); Open(key); }, MaterialsChanged, assets.SourceOf, OpenGraph, options.Material);
                break;
            case EditorMode.Graphs:
                view.Orthographic = false;
                graphs ??= new ShaderGraphView(GraphicsDevice, project, ui, view, meshes, assetPictures, (line, bad) => Say(line, bad), GraphsChanged, OpenMaterial, options.Graph);
                break;
        }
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
                entities.Show(document);
                view.Frame(entities.Bounds());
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
        overwrite = confirmReload = false;
        asked = null;
        entities.Show(d);
        view.Frame(entities.Bounds());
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

    // ---------------------------------------------------------------- the frame
    protected override void Draw(GameTime gameTime)
    {
        input.LastMouse = input.Mouse; input.LastKeys = input.Keys;
        input.Mouse = Mouse.GetState(); input.Keys = Keyboard.GetState();
        // (another window is in front: no buttons or keys)
        if (!IsActive || options.Capture != null)
        {
            input.Mouse = new MouseState(input.Mouse.X, input.Mouse.Y, input.LastMouse.ScrollWheelValue, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
            input.Keys = default;
        }
        if (next is { } to) { next = null; Switch(to); }
        assetPictures.Update();
        assets.Update();
        play.Update(mode == EditorMode.Profiler);
        var screen = GraphicsDevice.Viewport.Bounds;
        int left = Math.Min(screen.Width / 4, ui.Letter * 38), right = Math.Min(screen.Width / 3, ui.Letter * 44), bar = ui.Row + 12;
        var area = new Rectangle(left, bar, Math.Max(16, screen.Width - left - right), Math.Max(16, screen.Height - bar * 2));

        ui.Begin(input.Mouse, input.LastMouse, input.Keys, input.LastKeys);
        float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
        if (!ui.Typing && !ui.Holding && !input.Ctrl && !entities.Busy && scenes?.Busy != true)
        {
            if (input.Pressed(Keys.P)) Switch(EditorMode.Pipelines);
            if (input.Pressed(Keys.O)) Switch(EditorMode.Particles);
            if (input.Pressed(Keys.N)) Switch(EditorMode.Scenes);
            if (input.Pressed(Keys.B)) Switch(EditorMode.Assets);
            if (input.Pressed(Keys.M)) Switch(EditorMode.Animations);
            if (input.Pressed(Keys.U)) Switch(EditorMode.Layouts);
            if (input.Pressed(Keys.L)) Switch(EditorMode.Timelines);
            if (input.Pressed(Keys.I)) Switch(EditorMode.Materials);
            if (input.Pressed(Keys.J)) Switch(EditorMode.Tools);
            if (input.Pressed(Keys.G)) Switch(EditorMode.Graphs);
        }
        LiveKeys();
        switch (mode)
        {
            case EditorMode.Live: case EditorMode.Profiler: DrawLive(screen, area, bar); break;
            case EditorMode.Pipelines: DrawPipelines(screen, area, bar); break;
            case EditorMode.Particles: DrawParticles(screen, area, bar, dt); break;
            case EditorMode.Layouts: DrawLayouts(screen, area, bar, dt); break;
            case EditorMode.Timelines: DrawTimelines(screen, area, bar, dt); break;
            case EditorMode.Scenes: DrawScenes(screen, area, bar, dt); break;
            case EditorMode.Assets: DrawAssets(screen, area, bar); break;
            case EditorMode.Tools: DrawTools(screen, area, bar); break;
            case EditorMode.Animations: DrawAnimations(screen, area, bar, dt); break;
            case EditorMode.Materials: DrawMaterials(screen, area, bar, dt); break;
            case EditorMode.Graphs: DrawGraphs(screen, area, bar, dt); break;
            default: DrawPrefabs(screen, area, bar); break;
        }

        // A change is one step of undo once the hand lets go.
        if (document != null && !ui.Holding && !ui.Typing && !entities.Busy) document.Settle();
        if (!ui.Holding && !ui.Typing) { if (scenes?.Busy != true) scenes?.Settle(); particles?.Settle(); animations?.Settle(); pipelines?.Settle(); layouts?.Settle(); timelines?.Settle(); materials?.Settle(); graphs?.Settle(); }
        var shown = mode switch
        {
            EditorMode.Pipelines => pipelines.Title, EditorMode.Particles => particles.Title, EditorMode.Scenes => scenes.Title, EditorMode.Assets => assets.Title, EditorMode.Animations => animations.Title,
            EditorMode.Materials => materials.Title, EditorMode.Graphs => graphs.Title, EditorMode.Layouts => layouts.Title, EditorMode.Timelines => timelines.Title, EditorMode.Tools => "tools",
            EditorMode.Live => play.Live.Title, EditorMode.Profiler => play.Profiler.Title,
            _ => (document?.Key ?? "no prefab") + (document?.Dirty == true ? " *" : ""),
        };
        var title = $"{project.Name}: {shown} - Codex Editor";
        if (Window.Title != title) Window.Title = title;
        base.Draw(gameTime);
        if (options.Capture == null) return;
        // (a scene is there once the cells near the view are)
        if (mode is EditorMode.Scenes or EditorMode.Timelines && scenes.Loading) return;
        if (mode == EditorMode.Assets && frames >= 2 && assets.Loading) return;
        // (and materials once their textures are)
        if (mode == EditorMode.Materials && (frames >= 2 && materials.Loading || assetPictures.Waiting) || mode == EditorMode.Graphs && frames >= 2 && graphs.Loading || mode is EditorMode.Prefabs or EditorMode.Scenes && picture?.Loading == true) return;
        frames++;
        if (mode != EditorMode.Particles || options.At == null) { if (frames == 5) { Capture(options.Capture); Exit(); } return; }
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
        if (!ui.Typing && !ui.Holding) pipelines.Shortcuts(input.Pressed, input.Ctrl, input.Shift, input.Alt);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        // (a thin line between the panels)
        pipelines.Draw(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.X + 2, bar, area.Width - 4, area.Height), new Rectangle(area.Right, bar, screen.Width - area.Right, area.Height), input.Ctrl, input.Shift);
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void LiveKeys()
    {
        if (mode == EditorMode.Live) play.Live.Keyed(input.Pressed);
        if (ui.Holding || entities.Busy || scenes?.Busy == true) return;
        if (play.Shortcuts(input) is not '\0' and var to) Switch(to == 'l' ? EditorMode.Live : EditorMode.Profiler);
    }

    void DrawLive(Rectangle screen, Rectangle area, int bar)
    {
        GraphicsDevice.Clear(EditorUi.Edge);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        Rectangle left = new(0, bar, area.X, area.Height), middle = new(area.X + 2, bar, area.Width - 4, area.Height), right = new(area.Right, bar, screen.Width - area.Right, area.Height);
        if (mode == EditorMode.Live) play.Live.Draw(left, middle, right); else play.Profiler.Draw(left, middle, right);
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    /// <summary>
    /// A component's value in the running game kept: in the open scene its entity came from ('s'), in its prefab ('p'), which is opened, or
    /// on what is selected in the scene or prefab edited last ('c'). One step of undo there; written with SAVE.
    /// </summary>
    void Keep(System.Text.Json.Nodes.JsonObject from, ComponentType type, object value, char where) => Try(() =>
    {
        bool top = from["parent"] == null;
        // (the game may have put the top of a scene's tree under nothing: its place there is the world's)
        void Set(EntityDocument d, int id)
        {
            if (top && type.Type == typeof(LocalTransform) && d is SceneDocument) { var at = (LocalTransform)value; d.Place(id, new WorldTransform { Position = at.Position, Rotation = at.Rotation, Scale = at.Scale }); }
            else d.Set(id, type, value);
        }
        if (where == 's')
        {
            var kept = scenes?.Keep(from["scene"].GetValue<int>(), from["stable"].GetValue<int>(), Set);
            Say(kept != null ? $"{type.Name} kept in {kept}: SAVE there writes it" : "the scene it came from is not open here, or that part of it is not loaded", bad: kept == null);
            return;
        }
        EntityDocument document;
        int id;
        if (where == 'p')
        {
            string key = from["prefab"].GetValue<string>();
            if (!open.TryGetValue(key, out var its)) open[key] = its = new PrefabDocument(project, key);
            (document, id) = (its, its.Find(from["path"].GetValue<string>()));
            if (id == 0) { Say($"{key} has no such entity any more", bad: true); return; }
        }
        else
        {
            document = scenesLast ? scenes?.Edited : this.document;
            if (document == null || (id = document.Find(document.Selected)) == 0) { Say("select an entity in a scene or prefab first", bad: true); return; }
        }
        document.Settle();
        Set(document, id);
        document.Settle();
        Say($"{type.Name} kept in {document.Key}, {document.Title(id)}: SAVE there writes it");
    });

    void DrawAssets(Rectangle screen, Rectangle area, int bar)
    {
        GraphicsDevice.Clear(EditorUi.Edge);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        assets.Draw(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.X, bar, area.Width, area.Height), new Rectangle(area.Right, bar, screen.Width - area.Right, area.Height));
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void DrawTools(Rectangle screen, Rectangle area, int bar)
    {
        GraphicsDevice.Clear(EditorUi.Edge);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        tools.Draw(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.X, bar, screen.Width - area.X, area.Height));
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void DrawLayouts(Rectangle screen, Rectangle area, int bar, float dt)
    {
        if (!ui.Typing && !ui.Holding) layouts.Shortcuts(input);
        // (into a picture of its own: before the frame's first drawing)
        layouts.Update(area, dt);
        GraphicsDevice.Clear(EditorUi.Edge);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        layouts.Draw(new Rectangle(0, bar, area.X, area.Height), area, new Rectangle(area.Right, bar, screen.Width - area.Right, area.Height), input);
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void DrawTimelines(Rectangle screen, Rectangle area, int bar, float dt)
    {
        int strip = TimelineView.StripHeight(area);
        var picture = new Rectangle(area.X, area.Y, area.Width, area.Height - strip);
        if (!ui.Typing && !ui.Holding) timelines.Shortcuts();
        GraphicsDevice.Clear(EditorUi.Edge);
        timelines.Frame(picture, picture.Contains(input.Mouse.X, input.Mouse.Y) && !ui.Holding, dt);
        Over(scenes.Any);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        timelines.Panels(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.X, picture.Bottom, area.Width, strip), new Rectangle(area.Right, bar, screen.Width - area.Right, area.Height));
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void DrawParticles(Rectangle screen, Rectangle area, int bar, float dt)
    {
        bool inView = area.Contains(input.Mouse.X, input.Mouse.Y) && !ui.Holding;
        if (!ui.Typing && !ui.Holding) particles.Shortcuts(input.Pressed, input.Ctrl, input.Shift);
        Camera(inView);
        view.Begin(area);
        // (dispatches: before the frame's first drawing)
        particles.Update(options.Capture != null ? 1f / 60 : dt);
        GraphicsDevice.Clear(EditorUi.Edge);
        var whole = GraphicsDevice.Viewport;
        GraphicsDevice.Viewport = new Viewport(view.Area);
        GraphicsDevice.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, EditorView.Ground, 1, 0);
        particles.Scene();
        GraphicsDevice.Viewport = whole;
        ui.Words(view.Labels, view.Area);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        particles.Draw(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.Right, bar, screen.Width - area.Right, area.Height));
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void DrawAnimations(Rectangle screen, Rectangle area, int bar, float dt)
    {
        int under = animations.Low(area);
        var picture = new Rectangle(area.X, area.Y, area.Width, Math.Max(16, area.Height - under));
        if (!ui.Typing && !ui.Holding) animations.Shortcuts(input.Pressed, input.Ctrl, input.Shift);
        Camera(picture.Contains(input.Mouse.X, input.Mouse.Y) && !ui.Holding);
        view.Begin(picture);
        animations.Update(options.Capture != null ? 1f / 60 : dt);
        GraphicsDevice.Clear(EditorUi.Edge);
        var whole = GraphicsDevice.Viewport;
        GraphicsDevice.Viewport = new Viewport(view.Area);
        GraphicsDevice.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, EditorView.Ground, 1, 0);
        animations.Scene();
        GraphicsDevice.Viewport = whole;
        ui.Words(view.Labels, view.Area);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        animations.Draw(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.X, picture.Bottom, area.Width, area.Height - picture.Height), new Rectangle(area.Right, bar, screen.Width - area.Right, area.Height));
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void DrawMaterials(Rectangle screen, Rectangle area, int bar, float dt)
    {
        bool inView = area.Contains(input.Mouse.X, input.Mouse.Y) && !ui.Holding;
        if (!ui.Typing && !ui.Holding) materials.Shortcuts(input.Pressed, input.Ctrl, input.Shift);
        Camera(inView);
        materials.Turn(input, inView);
        view.Begin(area);
        GraphicsDevice.Clear(EditorUi.Edge);
        materials.Scene(options.Capture != null ? 1f / 60 : dt);
        Over(true);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        materials.Draw(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.Right, bar, screen.Width - area.Right, area.Height));
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void DrawGraphs(Rectangle screen, Rectangle area, int bar, float dt)
    {
        // (the picture over what is selected, at the right: the nodes take the middle)
        int wide = screen.Width - area.Right;
        var picture = new Rectangle(area.Right, bar, wide, Math.Min(wide, area.Height * 2 / 5));
        bool inView = picture.Contains(input.Mouse.X, input.Mouse.Y) && !ui.Holding;
        if (!ui.Typing && !ui.Holding) graphs.Shortcuts(input);
        Camera(inView);
        graphs.Turn(input, inView);
        graphs.Update(dt);
        view.Begin(picture);
        GraphicsDevice.Clear(EditorUi.Edge);
        graphs.Scene(options.Capture != null ? 1f / 60 : dt);
        Over(true);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        graphs.Draw(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.X + 2, bar, area.Width - 4, area.Height), new Rectangle(area.Right, picture.Bottom, wide, area.Height - picture.Height), input);
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void DrawScenes(Rectangle screen, Rectangle area, int bar, float dt)
    {
        GraphicsDevice.Clear(EditorUi.Edge);
        scenes.Frame(area, area.Contains(input.Mouse.X, input.Mouse.Y) && !ui.Holding, dt);
        Over(scenes.Any);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        scenes.Panels(new Rectangle(0, bar, area.X, area.Height), new Rectangle(area.Right, bar, screen.Width - area.Right, area.Height));
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    /// <summary>What lies over the picture, or an empty view in place of one.</summary>
    void Over(bool any)
    {
        var whole = GraphicsDevice.Viewport;
        GraphicsDevice.Viewport = new Viewport(view.Area);
        if (any) view.DrawOver(); else GraphicsDevice.Clear(ClearOptions.Target, EditorView.Ground, 1, 0);
        GraphicsDevice.Viewport = whole;
        ui.Words(view.Labels, view.Area);
    }

    void DrawPrefabs(Rectangle screen, Rectangle area, int bar)
    {
        int left = area.X, right = screen.Width - area.Right;
        bool inView = area.Contains(input.Mouse.X, input.Mouse.Y) && !ui.Holding && !entities.Dragging;
        if (!ui.Typing && document != null)
        {
            if (input.Pressed(Keys.Escape)) asked = null;
            entities.Shortcuts(Save);
        }
        Camera(inView);
        view.Begin(area);
        GraphicsDevice.Clear(EditorUi.Edge);
        if (document != null)
        {
            entities.Edit(inView);
            view.Grid(entities.Bounds().Radius + 1);
            entities.Lines();
            Picture.Draw(document);
        }
        Over(document != null);
        TopBar(new Rectangle(0, 0, screen.Width, bar));
        int height = screen.Height - bar * 2, list = height * 2 / 5;
        PrefabList(new Rectangle(0, bar, left, list));
        int head = entities.HeadHeight;
        entities.TreeHead(new Rectangle(0, bar + list, left, head), document == null ? "ENTITIES" : $"ENTITIES OF {document.Key}", asked?.StartsWith("make ") == true, () => MakePrefab(document, ref freshKey));
        entities.Tree(new Rectangle(0, bar + list + head, left, height - list - head));
        ui.BeginPanel("inspector", tools.Extensions.Beside(new Rectangle(screen.Width - right, bar, right, height)));
        if (document != null) Try(() => inspector.Draw(document, entities.Selected));
        ui.EndPanel();
        StatusBar(new Rectangle(0, screen.Height - bar, screen.Width, bar));
    }

    void Camera(bool inView)
    {
        var (mouse, lastMouse) = (input.Mouse, input.LastMouse);
        bool rightDown = mouse.RightButton == ButtonState.Pressed, middleDown = mouse.MiddleButton == ButtonState.Pressed;
        if (moving == 0 && inView)
            moving = middleDown && lastMouse.MiddleButton == ButtonState.Released || rightDown && lastMouse.RightButton == ButtonState.Released && input.Shift ? 2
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
        if (inView && input.Wheel != 0) view.Distance = Math.Clamp(view.Distance * MathF.Pow(.88f, input.Wheel / 120f), .15f, 120);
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
        play.Wrote([Path.GetRelativePath(project.Content, project.Prefabs.PathOf(document.Key))]);
        if (!prefabs.Contains(document.Key)) prefabs = project.Prefabs.Keys();
        // Those open that have it inside show it as it is now.
        foreach (var d in open.Values) if (d != document && d.Nests) Try(d.Refresh);
        scenes?.PrefabSaved(document.Key);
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

    // ---------------------------------------------------------------- the prefab files
    const string Outside = "The game's own data and code may name it too: the editor does not look there";

    /// <summary>The key typed for a prefab that is to be made, or null with the reason said. An empty box is filled with a first guess.</summary>
    string TypedKey(ref string typed, string guess, string button)
    {
        if (typed.Trim().Length == 0)
        {
            typed = guess;
            Say($"its new name is in the box under the search: change it, then {button} again");
            return null;
        }
        if (PrefabFiles.KeyOf(typed) is not { } key) { Say("type its name first, with folders: Props/crate", bad: true); return null; }
        // (files do not tell capitals apart)
        if (project.Prefabs.Has(key) || open.Keys.Any(k => k.Equals(key, StringComparison.OrdinalIgnoreCase))) { Say($"{key} is there already", bad: true); return null; }
        return key;
    }

    static string Folder(string key) => key[..(key.LastIndexOf('/') + 1)];

    void New()
    {
        if (freshKey.Trim().Length == 0) { Say("type its name first, with folders: Props/crate"); return; }
        if (TypedKey(ref freshKey, "", "NEW") is not { } key) return;
        freshKey = "";
        Open(key);
        Say($"{key}: new, written with SAVE");
    }

    void CopyPrefab()
    {
        if (TypedKey(ref freshKey, document.Key + "_copy", "COPY") is not { } key) return;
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
        if (TypedKey(ref freshKey, document.Key, "RENAME") is not { } key) return;
        var old = document.Key;
        Try(() =>
        {
            foreach (var d in open.Values) d.Settle();
            scenes?.SettleAll();
            // (one never saved has no file, and none can use it)
            int users = File.Exists(project.Prefabs.PathOf(old)) ? PrefabFiles.Rename(project.Prefabs, old, key, SceneFiles()) : 0;
            prefabs = project.Prefabs.Keys();
            open.Remove(old);
            open[key] = document;
            freshKey = "";
            named = null; asked = null;
            foreach (var d in open.Values) Try(() => d.Renamed(old, key));
            scenes?.PrefabRenamed(old, key);
            // (what waits for the next start names prefabs too)
            Drop(old);
            KeepUnsaved();
            Say($"{old} is {key} now, also in the {users} files of prefabs and scenes that use it. {Outside}", bad: true);
        });
    }

    /// <summary>The scenes' files, with those that wait unsaved for the next start.</summary>
    List<(string Name, string Path)> SceneFiles() => PrefabFiles.SceneFiles(project.Scenes, project.UnsavedScenes);

    void DeletePrefab()
    {
        var key = document.Key;
        Try(() =>
        {
            var users = PrefabFiles.UsersOf(project.Prefabs, key).Union(open.Values.Where(d => d.Uses(key)).Select(d => d.Key)).Order(StringComparer.Ordinal).ToList();
            var inScenes = PrefabFiles.UsersOf(SceneFiles(), key).Union(scenes?.Using(key) ?? []).Distinct().ToList();
            if (users.Count + inScenes.Count > 0)
            {
                asked = null;
                named = users.Count > 0 ? ($"USE {key}", users) : null;
                Say($"not deleted, {key} is used by {users.Count} prefabs (listed above the others) and in {inScenes.Count} files of scenes: {string.Join(", ", users.Concat(inScenes))}", bad: true);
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
            named = null;
            entities.Show(null);
            prefabs = project.Prefabs.Keys();
            if (prefabs.Length > 0) Open(prefabs[0]);
            Say($"deleted {key}; its file is in {project.Deleted}");
        });
    }

    /// <summary>The selected entity of a prefab or scene and all below it become a prefab of their own, nested there in their place.</summary>
    void MakePrefab(EntityDocument document, ref string typed)
    {
        int id = document.Find(document.Selected);
        bool scene = document is SceneDocument;
        if (document.Selection.Count > 1) { Say("select one entity: it and what is below it become the prefab"); return; }
        if (!document.CanLeave(id)) { Say(id != document.Root ? "part of a nested prefab: open that one" : scene ? "the root is the scene itself" : "the root is this prefab: COPY beside its name copies it"); return; }
        var title = string.Concat(document.Title(id).Split([.. Path.GetInvalidFileNameChars(), '.'])).Trim();
        if (TypedKey(ref typed, (scene ? "" : Folder(document.Key)) + (title.Length > 0 ? title : "part"), "MAKE IT A PREFAB") is not { } key) return;
        bool done = Try(() =>
        {
            // What other prefabs and scenes changed on the entities below it, they changed by their place in this file.
            var (changers, inScenes) = scene ? ([], []) : PrefabFiles.ChangersOf(project.Prefabs, document.Key, document.Below(id), SceneFiles());
            if (changers.Count + inScenes.Count > 0)
            {
                if (changers.Count > 0) named = ($"CHANGE WHAT IS BELOW {document.Title(id)}", changers);
                if (!Sure($"make {document.Key}#{document.Selected} {key}",
                    $"{changers.Count} prefabs (listed above the others) and {inScenes.Count} files of scenes change entities below it: that would be lost, and one that hangs its own on them would not open. MAKE IT A PREFAB again to do it")) return;
            }
            asked = null;
            document.MakePrefab(id, key);
            entities.Cancel();
            prefabs = project.Prefabs.Keys();
            named = null;
            Say($"{key}: written, and nested here in place of the entity (undo puts the entity back and leaves the file)");
        });
        if (done && project.Prefabs.Has(key)) typed = "";
    }

    // ---------------------------------------------------------------- the panels
    void TopBar(Rectangle at)
    {
        // (its own width: the word is longer than a column of the others)
        int first = ui.Letter * 105;
        ui.BeginPanel("top first", new Rectangle(at.X, at.Y, first, at.Height), EditorUi.Edge);
        ui.Columns(10);
        EditorMode? to = null;
        void Choice(string label, EditorMode its, string key, string what)
        {
            if (ui.Button(label, mode == its, mode == its ? $"Back to the prefabs ({key})" : $"{what}, in place of the prefabs ({key})")) to = its;
        }
        Choice("SCENES", EditorMode.Scenes, "N", "The game's scenes");
        Choice("PARTICLES", EditorMode.Particles, "O", "The game's particle effects");
        Choice("ANIMATION", EditorMode.Animations, "M", "The game's sets of clips and state machines");
        Choice("PIPELINES", EditorMode.Pipelines, "P", "The game's systems in the order they tick");
        Choice("MATERIALS", EditorMode.Materials, "I", "The project's materials");
        Choice("GRAPHS", EditorMode.Graphs, "G", "The project's shader graphs");
        Choice("ASSETS", EditorMode.Assets, "B", "The project's files and what they are imported from");
        Choice("TIMELINES", EditorMode.Timelines, "L", "The game's cutscenes, in the open scene");
        Choice("LAYOUTS", EditorMode.Layouts, "U", "The screens and components of the game's interface");
        Choice("TOOLS", EditorMode.Tools, "J", "Exporting the game, and what extensions bring");
        ui.EndPanel();
        var rest = new Rectangle(at.X + first, at.Y, at.Width - first, at.Height);
        switch (mode)
        {
            case EditorMode.Scenes: scenes.TopBar(rest); break;
            case EditorMode.Particles: particles.TopBar(rest); break;
            case EditorMode.Pipelines: pipelines.TopBar(rest); break;
            case EditorMode.Assets: assets.TopBar(rest); break;
            case EditorMode.Animations: animations.TopBar(rest); break;
            case EditorMode.Tools: tools.TopBar(rest); break;
            case EditorMode.Live: play.Live.TopBar(rest, project.Play != null, play.Watch, play.Reload); break;
            case EditorMode.Profiler: play.Profiler.TopBar(rest); break;
            case EditorMode.Layouts: layouts.TopBar(rest); break;
            case EditorMode.Timelines: timelines.TopBar(rest); break;
            case EditorMode.Materials: materials.TopBar(rest); break;
            case EditorMode.Graphs: graphs.TopBar(rest); break;
            default: PrefabBar(rest); break;
        }
        // (last: what is drawn after it belongs to what was shown)
        if (to is { } other) next = other;
    }
    /// <summary>The one clicked in the top bar, shown from the next frame on.</summary>
    EditorMode? next;

    void PrefabBar(Rectangle at)
    {
        ui.BeginPanel("top", at, EditorUi.Edge);
        ui.Columns(18);
        bool any = document != null;
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes {project.Prefabs.PathOf(document.Key)} (Ctrl+S)" : null, enabled: any)) Save();
        if (ui.Button("RELOAD", help: "Reads the file again", enabled: any)) Reload();
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Try(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Try(document.Redo);
        entities.HandleButtons();
        if (ui.Button("FRONT", help: "1")) entities.Look(MathF.PI, 0);
        if (ui.Button("SIDE", help: "2")) entities.Look(MathF.PI / 2, 0);
        if (ui.Button("TOP", help: "3")) entities.Look(0, MathF.PI / 2);
        if (ui.Button("BACK", help: "4")) entities.Look(0, 0);
        if (ui.Button("FLAT", view.Orthographic, "Without perspective (5)")) view.Orthographic = !view.Orthographic;
        entities.ViewButtons();
        ui.EndPanel();
    }

    void PrefabList(Rectangle at)
    {
        // The search stays put over the list that scrolls.
        int head = ui.Row * 4 + 10;
        ui.BeginPanel("search", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label(entities.Nesting ? $"CLICK A PREFAB TO HANG IT UNDER {document.Title(entities.Selected)}" : "PREFABS", entities.Nesting ? EditorUi.Amber : EditorUi.Ink);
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
        chosen = EntityEditor.List(ui, prefabs.Concat(open.Keys), wanted, document?.Key, Dirty) ?? chosen;
        if (prefabs.Length == 0) ui.Label("none yet under " + project.Prefabs.Folder);
        ui.EndPanel();
        if (chosen == null) return;
        if (entities.Nesting)
        {
            if (Dirty(chosen)) Say($"{chosen} has unsaved changes: save it first", bad: true);
            else if (entities.Add(chosen)) entities.Nesting = false;
        }
        else if (chosen != document?.Key) Open(chosen);
    }

    void StatusBar(Rectangle at)
    {
        int wide = Math.Min(at.Width / 2, play.Width);
        if (play.Buttons(new Rectangle(at.Right - wide, at.Y, wide, at.Height), mode == EditorMode.Live, mode == EditorMode.Profiler) is not '\0' and var to) next = to == 'l' ? EditorMode.Live : EditorMode.Profiler;
        at.Width -= wide;
        ui.BeginPanel("status", at, EditorUi.Edge);
        if (!string.IsNullOrEmpty(ui.Tip)) ui.Label(ui.Tip, EditorUi.Ink);
        else if (status.Length > 0) ui.Label(status, statusBad ? EditorUi.Red : EditorUi.Dim);
        else if (mode == EditorMode.Live) ui.Label("F7: back to the prefabs   F5: play   F6: pause   F10: step   Ctrl+F5: build and reload   s p c on a component: keep its values in the scene, the prefab, the selected entity");
        else if (mode == EditorMode.Profiler) ui.Label("F8: back to the prefabs   click in the graph: that report   amber bar: on the critical path   HOLD: stop measuring   SAVE: a file to open again");
        else if (mode == EditorMode.Pipelines) ui.Label("P: back to the prefabs   click a component: marks its systems   bar: one parallel group   Ctrl, Shift+click: several   drag, Alt+up, down: move   Del: delete");
        else if (mode == EditorMode.Animations) ui.Label("M: back to the prefabs   space: pause   R: restart   F: frame   left, right: a frame   up, down: clips   E: an event here   Del: delete   right click a state, then another: a transition   right drag: look round   middle: slide   wheel: nearer");
        else if (mode == EditorMode.Tools) ui.Label("J: back to the prefabs   on the left: exporting, the commands and panels of extensions, and what is wrong with them");
        else if (mode == EditorMode.Assets) ui.Label("B: back to the prefabs   click: what it is and how it is imported   twice: open a prefab, an effect, a material, a graph or an animation, place a mesh   right click on a setting: as the folder has it");
        else if (mode == EditorMode.Timelines) ui.Label("L: back to the prefabs   space: play   drag the ruler: the time   drag keys and clips (Shift: freely)   K: key here   Ctrl+D: copy here   Del: delete   wheel on the ruler or with Ctrl: nearer   arrows, Home, End: the time   right drag in the picture: look round, with WASD QE: fly");
        else if (mode == EditorMode.Layouts) ui.Label("U: back to the prefabs   click: select, again: what is below   drag: move (Shift: one way, Ctrl: tens)   corners and sides: size   arrows: nudge   Esc: what it hangs on   middle or right drag: slide   wheel: nearer   F: all   right click on a value: take it out");
        else if (mode == EditorMode.Scenes && scenes.OnTerrain) ui.Label("T: back to the entities   left drag: the brush   [ ]: its size   right drag: look round, with WASD QE: fly   middle: slide   wheel: nearer   7: plan   Ctrl+Z: undo a stroke");
        else if (mode == EditorMode.Scenes && scenes.Placing) ui.Label("click: one   drag: a row   Ctrl: on the grid   [ ]: turn it   Esc: out of the hand   right drag: look round, with WASD QE: fly   middle: slide   wheel: nearer   Ctrl+Z: undo");
        else if (mode == EditorMode.Scenes) ui.Label("right drag: look round, with WASD QE: fly   middle: slide   wheel: nearer   F: frame   7: plan   W E R: move, turn, size   click: a prefab, again: inside it   T: terrain   Ctrl+click: several   Alt+click: put on the surface");
        else if (mode == EditorMode.Materials) ui.Label("I: back to the prefabs   left drag: turn the sun   K: lamp   F: frame   right drag: look round   wheel: nearer   right click on a field: as the parent has it   drag a number (Shift slower, Ctrl faster) or click and type   Ctrl+Z: undo");
        else if (mode == EditorMode.Graphs) ui.Label("G: back to the prefabs   A: add a node   drag from pin to pin: a link   right click on an input: cuts it   right or middle drag, wheel: move   Ctrl+wheel, Z: half the size   F: all   C: comment   Ctrl+C, X, V, D   Del   Ctrl+Z: undo");
        else if (mode == EditorMode.Particles) ui.Label("O: back to the prefabs   space: pause   R: restart   F: frame   up, down: emitters   right click on a number: its default   drag a number (Shift slower, Ctrl faster) or click and type   right drag: look round   wheel: nearer");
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
        scenes?.KeepUnsaved();
        particles?.KeepUnsaved();
        animations?.KeepUnsaved();
        pipelines?.KeepUnsaved();
        layouts?.KeepUnsaved();
        timelines?.KeepUnsaved();
        materials?.KeepUnsaved();
        graphs?.KeepUnsaved();
    }

    protected override void UnloadContent()
    {
        play?.Dispose(); tools?.Dispose(); assets?.Dispose(); assetPictures?.Dispose(); picture?.Dispose(); particles?.Dispose(); animations?.Dispose(); materials?.Dispose(); graphs?.Dispose(); layouts?.Dispose(); meshes?.Dispose(); view?.Dispose(); ui?.Dispose();
        base.UnloadContent();
    }
}
