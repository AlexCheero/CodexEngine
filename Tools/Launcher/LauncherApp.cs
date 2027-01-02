using System.Collections.Concurrent;
using System.Diagnostics;
using CodexEngine.Editor;
using CodexEngine.Platform;
using CodexEngine.Tools;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Launcher;

/// <summary>The window: the projects at the left; of the one chosen where it is, and the buttons that open it; what a build says below.</summary>
sealed class LauncherApp : Game
{
    const int MostLines = 400;

    /// <param name="Trouble">Why it cannot be opened, or null.</param>
    sealed record Shown(ListedProject Project, string Name, string Engine, bool Built, string Trouble);

    readonly ProjectList list;
    readonly string engine, capture;
    readonly List<(string Line, bool Bad)> log = [];
    /// <summary>What the folder dialog gave, from its thread.</summary>
    readonly ConcurrentQueue<(string Folder, string Error)> answers = new();
    readonly List<(string Name, ProjectCommand Run)> editors = [];
    EditorUi ui;
    MouseState mouse, lastMouse;
    KeyboardState keys, lastKeys;
    Shown[] projects = [];
    string chosen, trouble;
    bool choosing, active;
    ProjectCommand build;
    Shown building;
    long began;
    int logged, frames;

    public LauncherApp(ProjectList list, string engine, int width, int height, string capture)
    {
        this.list = list; this.engine = engine; this.capture = capture;
        _ = new GraphicsDeviceManager(this) { PreferredBackBufferWidth = width, PreferredBackBufferHeight = height, SynchronizeWithVerticalRetrace = true, IsFullScreen = false };
        Window.AllowUserResizing = true;
        Window.Title = "Codex Launcher";
        IsMouseVisible = true;
        IsFixedTimeStep = false;
    }

    protected override void LoadContent() { ui = new EditorUi(GraphicsDevice, Path.Combine(AppContext.BaseDirectory, "Fonts")); Look(); }

    static bool Expected(Exception e) => e is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException;

    void Say(string line, bool bad = false) { foreach (string one in line.Split('\n')) log.Add((one.TrimEnd().Replace('\t', ' '), bad)); if (log.Count > MostLines) log.RemoveRange(0, log.Count - MostLines); }

    bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception e) when (Expected(e)) { Say(e.Message, bad: true); return false; }
    }

    /// <summary>Reads the list and the projects' files again.</summary>
    void Look()
    {
        try { projects = [.. list.All().Select(Read)]; trouble = null; }
        catch (Exception e) when (Expected(e)) { projects = []; trouble = e.Message; }
        if (!projects.Any(p => p.Project.Root == chosen)) chosen = projects.FirstOrDefault()?.Project.Root;
    }

    Shown Read(ListedProject project)
    {
        string name = Path.GetFileName(project.Root), its = null;
        try
        {
            var game = GameFolder.Load(project.Root);
            name = game.Name;
            // (one that was cloned without its engine gets it when it is opened)
            its = ProjectEditor.FetchLine(game, engine) != null ? game.OwnEngine : ProjectEditor.EngineOf(game, engine);
            return new(project, name, its, ProjectEditor.IsBuilt(project.Root), null);
        }
        catch (Exception e) when (Expected(e)) { return new(project, name, its, false, e.Message); }
    }

    protected override void Update(GameTime time)
    {
        lastMouse = mouse; lastKeys = keys;
        mouse = Mouse.GetState(); keys = Keyboard.GetState();
        // (a click that brings the window to the front is not one on a button)
        if (!IsActive) { mouse = new MouseState(mouse.X, mouse.Y, lastMouse.ScrollWheelValue, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released); keys = default; }
        // (files may have changed while another program was in front)
        if (IsActive && !active) Look();
        active = IsActive;
        while (answers.TryDequeue(out var answer))
        {
            choosing = false;
            if (answer.Error != null) Say("no dialog to choose a folder in: " + answer.Error, bad: true);
            else if (answer.Folder != null && Try(() => chosen = list.Add(answer.Folder))) Look();
        }
        if (build is { Running: false }) Built();
        for (int i = editors.Count - 1; i >= 0; i--)
        {
            var (name, run) = editors[i];
            if (run.Running) continue;
            // (0: closed by its user)
            if (!run.Succeeded) { foreach (string line in run.Lines.TakeLast(30)) Say(line, bad: true); Say($"the editor of {name} ended with {run.ExitCode}", bad: true); }
            run.Dispose();
            editors.RemoveAt(i);
        }
        base.Update(time);
    }

    // ---------------------------------------------------------------- opening
    void Build(Shown project) => Try(() =>
    {
        if (ProjectEditor.IsOpen(project.Project.Root)) throw new InvalidDataException($"the editor of {project.Name} is open: close it first, so that it can be built anew");
        var game = GameFolder.Load(project.Project.Root);
        string fetch = ProjectEditor.FetchLine(game, engine);
        build = ProjectCommand.Start(ProjectEditor.BuildLine(game, project.Engine), game.Root, read: true, first: fetch == null ? null : (fetch, null));
        building = project;
        began = Stopwatch.GetTimestamp();
        Say($"building {project.Name} and the editor with {project.Engine}");
    });

    void Built()
    {
        var (run, project) = (build, building);
        (build, building) = (null, null);
        foreach (string line in run.Lines.TakeLast(MostLines / 2)) Say(line, bad: !run.Succeeded);
        if (run.Succeeded) Open(project); else Say($"{project.Name} did not build, so it was not opened", bad: true);
        run.Dispose();
        Look();
    }

    void Open(Shown project) => Try(() =>
    {
        // (its output is read, so that no console opens and it is seen why one does not start)
        editors.Add((project.Name, ProjectCommand.Start(ProjectEditor.OpenLine(project.Project.Root), project.Project.Root, read: true)));
        Say($"opened {project.Name}");
        list.Opened(project.Project.Root);
        Look();
    });

    // ---------------------------------------------------------------- the window
    protected override void Draw(GameTime time)
    {
        var screen = GraphicsDevice.Viewport.Bounds;
        int left = Math.Min(screen.Width / 3, ui.Letter * 34), foot = Math.Min(screen.Height / 2, ui.Row * 12);
        GraphicsDevice.Clear(EditorUi.Edge);
        ui.Begin(mouse, lastMouse, keys, lastKeys);

        ui.BeginPanel("projects", new Rectangle(0, 0, left - 1, screen.Height - foot));
        ui.Label("PROJECTS", EditorUi.Amber);
        if (ui.Button("ADD A PROJECT ...", on: projects.Length == 0, enabled: !choosing))
        {
            choosing = true;
            FolderDialog.Show(Window.Handle, folder => answers.Enqueue((folder, null)), error => answers.Enqueue((null, error)));
        }
        ui.Space();
        foreach (var one in projects)
            if (ui.Entry(one.Name, one.Project.Root == chosen, one.Trouble != null ? EditorUi.Dim : EditorUi.Ink, one.Trouble != null ? "!" : "", EditorUi.Red)) chosen = one.Project.Root;
        ui.EndPanel();

        ui.BeginPanel("project", new Rectangle(left, 0, screen.Width - left, screen.Height - foot));
        if (trouble != null) ui.Paragraph(trouble, EditorUi.Red);
        else if (projects.FirstOrDefault(p => p.Project.Root == chosen) is { } project) DrawProject(project);
        else ui.Paragraph($"No projects yet. ADD A PROJECT asks for a game's folder: the one with {GameFolder.FileName} in it.");
        ui.EndPanel();

        ui.BeginPanel("log", new Rectangle(0, screen.Height - foot + 1, screen.Width, foot - 1), EditorUi.Well);
        foreach (var (line, bad) in log) ui.Paragraph(line, bad ? EditorUi.Red : EditorUi.Dim);
        if (build != null) foreach (string line in build.Lines.TakeLast(MostLines / 2)) ui.Paragraph(line.Replace('\t', ' '));
        int said = log.Count + (build?.Said ?? 0);
        if (said != logged) { logged = said; ui.ScrollHere(); }
        ui.EndPanel();
        base.Draw(time);
        if (capture != null && ++frames == 5) { Capture(); Exit(); }
    }

    void DrawProject(Shown project)
    {
        string root = project.Project.Root;
        ui.Label(project.Name.ToUpperInvariant(), EditorUi.Ink);
        ui.Paragraph(root);
        if (project.Engine != null) ui.Paragraph("engine  " + project.Engine);
        ui.Label("opened  " + (project.Project.Opened is { } opened ? opened.ToLocalTime().ToString("d MMMM yyyy, HH:mm") : "not from here yet"));
        ui.Space();
        if (project.Trouble != null) ui.Paragraph(project.Trouble, EditorUi.Red);
        bool free = build == null && project.Trouble == null;
        if (ui.Button("OPEN IN THE EDITOR", on: free, enabled: free)) Build(project);
        ui.Paragraph("Gets what is missing (the engine, .NET), builds what changed in the game and the engine, and opens it");
        ui.Space();
        if (ui.Button("OPEN WITHOUT BUILDING", enabled: free && project.Built)) Open(project);
        ui.Label(project.Built ? "At once, with the code as it was last built" : "Once it has been built here");
        ui.Space(12);
        ui.Columns(2);
        if (ui.Button("SHOW THE FOLDER", enabled: Directory.Exists(root))) Try(() => Show(root));
        if (ui.Button("TAKE OFF THE LIST", enabled: project.Project.Own)) { Try(() => list.Remove(root)); Look(); }
        ui.Label(project.Project.Own ? "Its files stay" : "On the list of \"codex games\": \"codex games remove\" takes it off");
        // (last, so that no button moves under the mouse)
        if (build != null)
        {
            ui.Space(12);
            ui.Label($"Building {building.Name} ... {Stopwatch.GetElapsedTime(began).TotalSeconds:0} s", EditorUi.Amber);
            ui.Label("The first time takes some minutes");
            if (ui.Button("STOP")) build.Stop();
        }
    }

    static void Show(string folder)
    {
        try { using var _ = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception e) { throw new InvalidOperationException($"{folder}: {e.Message}", e); }
    }

    void Capture()
    {
        int w = GraphicsDevice.PresentationParameters.BackBufferWidth, h = GraphicsDevice.PresentationParameters.BackBufferHeight;
        var pixels = new Color[w * h];
        GraphicsDevice.GetBackBufferData(pixels);
        for (int i = 0; i < pixels.Length; i++) pixels[i].A = 255;
        using var texture = new Texture2D(GraphicsDevice, w, h);
        texture.SetData(pixels);
        using var file = File.Create(capture);
        texture.SaveAsPng(file, w, h);
    }

    protected override void UnloadContent()
    {
        // (a build without its window would open nothing; editors go on)
        build?.Stop();
        ui?.Dispose();
        base.UnloadContent();
    }
}
