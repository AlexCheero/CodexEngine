using System.Diagnostics;
using CodexEngine.Editor;
using CodexEngine.Tools;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Hub;

/// <summary>
/// The window: the games of the shared folder at the left; of the one chosen what is new, what was changed, and the few things to do with it.
/// All work is done by <see cref="ArtistGame"/> on another thread, one thing at a time; the window only shows it.
/// </summary>
sealed class HubApp : Game
{
    /// <summary>How often it looks for changes while nothing is done (seconds).</summary>
    const double Look = 5;

    sealed record Shown(BundleInfo Bundle, ArtistGame Game, ArtistStatus Status, bool There, bool Newest);

    readonly string shared, home, capture;
    readonly List<(string Line, bool Bad)> log = [];
    EditorUi ui;
    MouseState mouse, lastMouse;
    KeyboardState keys, lastKeys;
    volatile Shown[] games = [];
    volatile string trouble;
    string chosen, note = "", page;
    Task work = Task.CompletedTask;
    string doing;
    double looked = double.NegativeInfinity;
    int frames;

    public HubApp(string shared, string home, int width, int height, string capture)
    {
        this.shared = shared; this.home = home; this.capture = capture;
        _ = new GraphicsDeviceManager(this) { PreferredBackBufferWidth = width, PreferredBackBufferHeight = height, SynchronizeWithVerticalRetrace = true, IsFullScreen = false };
        Window.AllowUserResizing = true;
        Window.Title = "Codex Hub";
        IsMouseVisible = true;
        IsFixedTimeStep = false;
    }

    protected override void LoadContent() => ui = new EditorUi(GraphicsDevice, Path.Combine(AppContext.BaseDirectory, "Fonts"));

    protected override void Update(GameTime time)
    {
        lastMouse = mouse; lastKeys = keys;
        mouse = Mouse.GetState(); keys = Keyboard.GetState();
        // (a click that brings the window to the front is not one on a button)
        if (!IsActive) { mouse = new MouseState(mouse.X, mouse.Y, lastMouse.ScrollWheelValue, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released); keys = default; }
        if (work.IsCompleted)
        {
            doing = null;
            if ((IsActive || capture != null) && time.TotalGameTime.TotalSeconds - looked > Look) { looked = time.TotalGameTime.TotalSeconds; work = Task.Run(Refresh); }
        }
        base.Update(time);
    }

    // ---------------------------------------------------------------- work, on another thread
    void Say(string line, bool bad = false) { foreach (string one in line.Split('\n')) lock (log) { log.Add((one.TrimEnd(), bad)); if (log.Count > 500) log.RemoveRange(0, 100); } }

    void Refresh()
    {
        try
        {
            string open = chosen;
            games = [.. BundleInfo.All(shared).Select(b =>
            {
                var game = new ArtistGame(b, shared, home, line => Say(line));
                // (git is asked only about the game that is looked at)
                var before = games.FirstOrDefault(g => g.Bundle.Name == b.Name);
                return new Shown(b, game, b.Name == open && game.IsThere ? game.Status() : before?.Status, game.IsThere, game.IsNewest);
            })];
            trouble = games.Length == 0 ? $"No games in {shared} yet" : null;
        }
        catch (Exception e) when (Expected(e)) { trouble = e.Message; }
    }

    static bool Expected(Exception e) => e is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException;

    void Do(string what, Action action)
    {
        if (doing != null) return;
        doing = what;
        var before = work;
        work = Task.Run(() =>
        {
            before.Wait();
            try { action(); }
            catch (Exception e) when (Expected(e)) { Say(e.Message, bad: true); }
            Refresh();
        });
    }

    // ---------------------------------------------------------------- the window
    protected override void Draw(GameTime time)
    {
        var screen = GraphicsDevice.Viewport.Bounds;
        int left = Math.Min(screen.Width / 3, ui.Letter * 30), foot = ui.Row * 8;
        GraphicsDevice.Clear(EditorUi.Edge);
        ui.Begin(mouse, lastMouse, keys, lastKeys);
        var all = games;
        chosen ??= all.FirstOrDefault()?.Bundle.Name;
        var game = all.FirstOrDefault(g => g.Bundle.Name == chosen);

        ui.BeginPanel("games", new Rectangle(0, 0, left - 1, screen.Height - foot));
        ui.Label("GAMES", EditorUi.Amber);
        foreach (var one in all)
            if (ui.Entry(one.Bundle.Name, one == game, EditorUi.Ink, !one.There ? "not here" : one.Newest ? "" : "new", one.There ? EditorUi.Amber : EditorUi.Dim) && one != game) { chosen = one.Bundle.Name; page = null; note = ""; looked = double.NegativeInfinity; }
        if (trouble is { } bad) ui.Paragraph(bad, EditorUi.Red);
        ui.EndPanel();

        ui.BeginPanel("game", new Rectangle(left, 0, screen.Width - left, screen.Height - foot));
        if (game != null) DrawGame(game);
        else if (trouble == null) ui.Label("Looking for games ...");
        ui.EndPanel();

        ui.BeginPanel("log", new Rectangle(0, screen.Height - foot + 1, screen.Width, foot - 1), EditorUi.Well);
        lock (log)
        {
            for (int i = Math.Max(0, log.Count - 40); i < log.Count; i++) ui.Paragraph(log[i].Line, log[i].Bad ? EditorUi.Red : EditorUi.Dim);
            if (log.Count != logged) { logged = log.Count; ui.ScrollHere(); }
        }
        ui.EndPanel();
        base.Draw(time);
        // (a picture shows the games once they were looked at)
        if (capture != null && work.IsCompleted && all.Length > 0 && (game?.Status != null || game is { There: false }) && ++frames == 5) { Capture(); Exit(); }
    }
    int logged;

    void DrawGame(Shown game)
    {
        bool free = doing == null;
        var status = game.Status;
        ui.Label(game.Bundle.Name.ToUpperInvariant(), EditorUi.Ink);
        ui.Label($"version of {game.Bundle.Made.ToLocalTime():d MMMM, HH:mm}");
        if (!string.IsNullOrWhiteSpace(game.Bundle.Note)) ui.Paragraph(game.Bundle.Note);
        ui.Space();
        if (doing != null) ui.Label(doing + " ...", EditorUi.Amber);
        else if (!game.There) ui.Label("This game is not on this PC yet: the first button gets all it needs and opens it", EditorUi.Amber);
        else if (!game.Newest) ui.Label("There is a new version", EditorUi.Amber);
        else ui.Label("You have the newest version");
        ui.Space();
        if (!game.There)
        {
            if (ui.Button("SET UP AND OPEN THE EDITOR", on: free, help: "Gets the game and the editor, and git if this PC has none, then opens the editor", enabled: free)) Do("Setting up", () => { game.Game.Latest(); game.Game.OpenEditor(); });
            ui.Label("The first time takes some minutes");
            return;
        }
        if (ui.Button("GET THE LATEST", on: free && !game.Newest, help: "The team's newest art, the editor and the game. Your own changes stay", enabled: free)) Do("Getting the latest", game.Game.Latest);
        ui.Columns(2);
        if (ui.Button("OPEN THE EDITOR", enabled: free)) Do("Opening the editor", game.Game.OpenEditor);
        if (ui.Button("PLAY", enabled: free)) Do("Starting the game", game.Game.PlayGame);
        ui.Columns(2);
        if (ui.Button("SHOW THE ART FOLDER")) Show(ArtOf(game.Game.Root));
        if (ui.Button("SHOW THE GAME'S FOLDER")) Show(game.Game.Root);
        if (status == null) return;

        ui.Space(12);
        ui.Label("SEND YOUR WORK", EditorUi.Amber);
        bool some = status.Changed.Length + status.Unsent > 0;
        if (!some) ui.Label("Nothing changed since you last sent it");
        else
        {
            ui.Text("note", ref note, "What did you change? Click here and type", clears: false);
            if (ui.Button("SEND", on: free && note.Trim().Length > 0 && status.Taken.Length == 0, help: "Goes to the team, who look at it and put it into the game", enabled: free && note.Trim().Length > 0))
            {
                string words = note;
                Do("Sending", () => { page = game.Game.Submit(words); note = ""; });
            }
            if (status.Unsent > 0) ui.Label("Earlier changes are waiting to be sent too");
            foreach (string file in status.Changed)
            {
                if (ui.SkipRow()) continue;
                string owner = status.Taken.FirstOrDefault(t => t.File == file).Owner;
                ui.Label((File.Exists(Path.Combine(game.Game.Root, file)) ? "  " : "  deleted: ") + file + (owner != null ? $"   {owner} is working on it: ask them first" : ""), owner != null ? EditorUi.Red : EditorUi.Ink);
            }
        }
        if (status.Note != null) ui.Paragraph(status.Note, EditorUi.Amber);
        if (page is { } sent && ui.Button("OPEN THE PAGE FOR THE TEAM", help: "GitHub: ask there for your work to be taken into the game")) Show(sent);
    }

    static string ArtOf(string root)
    {
        try { return GameFolder.Load(root).Sources.Select(s => Path.Combine(root, s)).FirstOrDefault(Directory.Exists) ?? root; }
        catch (InvalidDataException) { return root; }
    }

    void Show(string what)
    {
        try { using var _ = Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { Say(e.Message, bad: true); }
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

    protected override void UnloadContent() { ui?.Dispose(); base.UnloadContent(); }
}
