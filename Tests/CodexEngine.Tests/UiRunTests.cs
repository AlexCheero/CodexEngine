using System.Diagnostics;
using System.Reflection;
using CodexEngine.Accessibility;
using CodexEngine.Ui;
using Gum.DataTypes;
using Gum.Forms.Controls;
using Gum.GueDeriving;
using Gum.Wireframe;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Tests;

/// <summary>
/// The user interface with a window, a device and a game loop: Gum's runtime through <see cref="UiHost"/>, <see cref="UiStage"/> and
/// the preview. Gum is one for a process, so each part runs in a process of its own (<see cref="TheOtherProcess"/>).
/// </summary>
static class UiRunTests
{
    const string Head = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n";
    const string Spaces = "xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";
    static string Value(string type, string name, string value) => $"<Variable Type=\"{type}\" Name=\"{name}\" SetsValue=\"true\"><Value xsi:type=\"xsd:{(type == "bool" ? "boolean" : type)}\">{value}</Value></Variable>\n";
    static string Standard(string name, string values) => Head + $"<StandardElementSave {Spaces}><Name>{name}</Name><State><Name>Default</Name>\n{values}</State></StandardElementSave>";

    /// <summary>A menu: a red panel at 20, 10 of 100 x 40 with a green one half in it, and a line of text.</summary>
    static string Menu(int red = 255) => Head + $"<ScreenSave {Spaces}><Name>Menu</Name><State><Name>Default</Name>\n"
        + Value("float", "Panel.X", "20") + Value("float", "Panel.Y", "10") + Value("float", "Panel.Width", "100") + Value("float", "Panel.Height", "40")
        + Value("int", "Panel.Red", $"{red}") + Value("int", "Panel.Green", "0") + Value("int", "Panel.Blue", "0")
        + Value("float", "Mark.X", "50") + Value("float", "Mark.Y", "0") + Value("float", "Mark.Width", "50") + Value("float", "Mark.Height", "20") + Value("string", "Mark.Parent", "Panel")
        + Value("int", "Mark.Red", "0") + Value("int", "Mark.Green", "255") + Value("int", "Mark.Blue", "0")
        + Value("string", "Title.Text", "Paused") + Value("float", "Title.X", "20") + Value("float", "Title.Y", "120")
        + "</State>\n<Category><Name>HighContrast</Name><State><Name>On</Name>" + Value("int", "Panel.Blue", "255") + "</State><State><Name>Off</Name>" + Value("int", "Panel.Blue", "0") + "</State></Category>\n"
        + "<Instance Name=\"Panel\" BaseType=\"ColoredRectangle\" /><Instance Name=\"Mark\" BaseType=\"ColoredRectangle\" /><Instance Name=\"Title\" BaseType=\"Text\" /></ScreenSave>";

    static string Write(string folder)
    {
        void File(string path, string text) { path = Path.Combine(folder, path); Directory.CreateDirectory(Path.GetDirectoryName(path)); System.IO.File.WriteAllText(path, text); }
        File("Game.gumx", Head + $"<GumProjectSave {Spaces}><Version>7</Version><DefaultCanvasWidth>320</DefaultCanvasWidth><DefaultCanvasHeight>180</DefaultCanvasHeight>"
            + string.Concat(new[] { ("ScreenReference", "Menu", "Screen"), ("StandardElementReference", "ColoredRectangle", "Standard"), ("StandardElementReference", "Container", "Standard"), ("StandardElementReference", "Text", "Standard") }
                .Select(r => $"<{r.Item1} Name=\"{r.Item2}\" ElementType=\"{r.Item3}\" />")) + "</GumProjectSave>");
        File("Screens/Menu.gusx", Menu());
        File("Standards/ColoredRectangle.gutx", Standard("ColoredRectangle", Value("float", "Width", "50") + Value("float", "Height", "50") + Value("int", "Alpha", "255") + Value("bool", "Visible", "true")));
        File("Standards/Container.gutx", Standard("Container", Value("float", "Width", "150") + Value("float", "Height", "150") + Value("bool", "Visible", "true")));
        File("Standards/Text.gutx", Standard("Text", Value("string", "Text", "Hello") + Value("bool", "Visible", "true")));
        return Path.Combine(folder, "Game.gumx");
    }

    static bool Is(Color c, int r, int g, int b) => Math.Abs(c.R - r) < 4 && Math.Abs(c.G - g) < 4 && Math.Abs(c.B - b) < 4;

    // ---------------------------------------------------------------- the process of its own

    [Test(Gpu = true)]
    public static void TheOtherProcess()
    {
        if (Environment.GetEnvironmentVariable("CODEX_UI_RUN") is not { } name) return;
        typeof(UiRunTests).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static).CreateDelegate<Action<string>>()(Environment.GetEnvironmentVariable("CODEX_UI_FOLDER"));
        Console.WriteLine("DONE");
    }

    static string Apart(Action<string> body, string folder)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") start.ArgumentList.Add(typeof(UiRunTests).Assembly.Location);
        start.ArgumentList.Add("UiRunTests.TheOtherProcess"); start.ArgumentList.Add("--gpu");
        start.Environment["CODEX_UI_RUN"] = body.Method.Name; start.Environment["CODEX_UI_FOLDER"] = folder; start.Environment["CODEX_PIPELINE_CACHE"] = "0";
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DISPLAY") == null && Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") == null) start.Environment["SDL_VIDEO_DRIVER"] = "offscreen";
        using var other = Process.Start(start);
        var errors = other.StandardError.ReadToEndAsync();
        string said = other.StandardOutput.ReadToEnd();
        if (!other.WaitForExit(60_000)) { other.Kill(); throw new TestFailure("it does not end: " + said); }
        Check.That(other.ExitCode == 0 && said.Contains("DONE"), $"{body.Method.Name}: {said}{errors.Result}");
        return said;
    }

    static void InAFolder(Action<string> test)
    {
        string folder = Directory.CreateTempSubdirectory("codex-ui").FullName;
        try { test(folder); } finally { Directory.Delete(folder, true); }
    }

    // ---------------------------------------------------------------- the preview

    [Test(Gpu = true)]
    public static void ThePreviewDrawsAScreen() => InAFolder(folder =>
    {
        string said = Apart(Preview, folder);
        Check.That(said.Contains("Captured") && said.Contains("320x180"), said);
    });

    static void Preview(string folder)
    {
        string shot = Path.Combine(folder, "out", "menu.png");
        var options = UiPreview.Parse(["--ui", "Menu", "--size", "320x180", "--project", Write(folder), "--background", "10,20,30", "--set", "Mark.Width=30", "--markers", "--capture", shot, "--capture-at", "4"],
            new UiOptions { DesignHeight = 180, MinZoom = .1f });
        Check.That(UiPreview.Run(options) == 0, "it ends well");
        var (pixels, w, h) = Pixels(shot);
        Check.That(w == 320 && h == 180, $"{w} x {h}");
        Color At(int x, int y) => pixels[y * w + x];
        Check.That(Is(At(5, 5), 10, 20, 30), $"the background: {At(5, 5)}");
        Check.That(Is(At(30, 20), 255, 0, 0) && Is(At(110, 40), 255, 0, 0), $"the panel: {At(30, 20)}");
        Check.That(Is(At(75, 15), 0, 255, 0) && Is(At(110, 15), 255, 0, 0), $"the mark in it, as wide as --set says: {At(75, 15)} {At(110, 15)}");
        Check.That(Is(At(300, 90), 96, 176, 232) && Is(At(160, 5), 226, 204, 92), "the markers under and over it");
    }

    static (Color[], int, int) Pixels(string png)
    {
        var image = CodexEngine.Runtime.PngImage.Load(png);
        var pixels = new Color[image.Width * image.Height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color(image.Data[i * image.Channels], image.Data[i * image.Channels + 1], image.Data[i * image.Channels + 2]);
        return (pixels, image.Width, image.Height);
    }

    // ---------------------------------------------------------------- the host

    /// <summary>Runs its steps one a frame: what a step does, the next one sees.</summary>
    sealed class Steps(Func<UiHost, UiScreen, GraphicsDevice, IEnumerator<int>> steps) : UiDemo
    {
        IEnumerator<int> run;
        public bool Done;
        public override IReadOnlyList<string> Names => ["steps"];
        public override void Begin(UiHost host, UiScreen screen, string name, GraphicsDevice device) => run = steps(host, screen, device);
        public override void Frame(int frame, double seconds) => Done |= !run.MoveNext();
    }

    static string RunSteps(string folder, Func<UiHost, UiScreen, GraphicsDevice, IEnumerator<int>> steps, params string[] more)
    {
        string shot = Path.Combine(folder, "steps.png");
        var demo = new Steps(steps);
        var options = UiPreview.Parse([.. more, "--size", "320x180", "--project", Write(folder), "--demo", "steps", "--background", "0,0,0", "--capture", shot, "--capture-at", "90"], new UiOptions { DesignHeight = 180, MinZoom = .1f }, demo);
        Check.That(UiPreview.Run(options) == 0 && demo.Done, "every step was made");
        return shot;
    }

    [Test(Gpu = true)]
    public static void AHostShowsScreensAndHearsInput() => InAFolder(folder =>
    {
        string said = Apart(Host, folder);
        Check.That(said.Contains("click:140,75") && said.Contains("pointer over"), "the script is told: " + said);
    });

    static void Host(string folder)
    {
        int clicks = 0, rebound = 0, reloaded = 0;
        IEnumerator<int> Go(UiHost host, UiScreen screen, GraphicsDevice gpu)
        {
            Check.That(host.Shown.Single() == screen && screen is { Name: "Menu", Modal: false } && !host.HasModal && host.Zoom == 1, "the screen is up");
            var panel = screen.Visual<ColoredRectangleRuntime>("Panel");
            Check.That(ReferenceEquals(panel, screen.Visual<ColoredRectangleRuntime>("Panel")) && screen.Has("Panel") && screen.Has("Mark") && !screen.Has("Moon"), "found by name");
            Check.That(screen.Region("Panel") is { Visible: true } region && region.Pixels == new Rectangle(20, 10, 100, 40), $"its place: {screen.Region("Panel")}");
            Refuses<KeyNotFoundException>(() => screen.Visual<GraphicalUiElement>("Moon"), "Moon"); Refuses<InvalidCastException>(() => screen.Visual<TextRuntime>("Panel"), "Panel");
            Refuses<KeyNotFoundException>(() => screen.Control<Button>("Moon"), "Moon"); Refuses<InvalidCastException>(() => screen.Control<Button>("Panel"), "Panel");
            Refuses<ArgumentException>(() => host.Show("Moon"), "Moon");

            // A button made in code, pressed by the script: over it, down, up. Then the same with the interface deaf.
            var button = new Button { Text = "Go" }; button.Visual.Name = "Go"; button.X = 130; button.Y = 60; button.Width = 60; button.Height = 30;
            button.Click += (_, _) => clicks++;
            button.AddToRoot();
            for (int i = 0; i < 15; i++) yield return 0;
            Check.That(clicks == 1, $"clicked once: {clicks}");
            Check.That(host.PointerOverUi && host.HoveredName != null, "the pointer is over it");
            for (int i = 0; i < 10; i++) yield return 0;
            Check.That(clicks == 1 && !host.InputEnabled && !host.PointerOverUi, "a deaf interface hears no click");
            button.RemoveFromRoot();

            // Another over it that takes all input
            var modal = host.Show("Menu", modal: true);
            Check.That(host.HasModal && host.Shown.Count == 2, "a modal screen");
            yield return 0;
            host.Hide(modal); host.Hide(modal);
            Check.That(!host.HasModal && host.Shown.Count == 1, "hidden");

            // Built again, turned round, and as the settings want it
            screen.Rebound += () => rebound++; host.Reloaded += () => reloaded++;
            host.Rebuild();
            Check.That(rebound == 1 && reloaded == 1 && !ReferenceEquals(panel, screen.Visual<ColoredRectangleRuntime>("Panel")), "every reference is new");
            yield return 0;
            host.Mirrored = true; host.Rebuild();
            Check.That(screen.Region("Panel").Pixels.X == 320 - 20 - 100, $"turned round: {screen.Region("Panel").Pixels}");
            host.Mirrored = false; host.Rebuild();
            var settings = new AccessibilitySettings { HighContrast = true };
            host.Follow(settings);
            Check.That(screen.Visual<ColoredRectangleRuntime>("Panel").Blue == 255, "high contrast");
            settings.HighContrast = false; settings.TextScale = 1.5f; settings.Touch();
            yield return 0;
            Check.That(screen.Visual<ColoredRectangleRuntime>("Panel").Blue == 0 && host.Zoom == 1.5f && screen.Region("Panel").Pixels.Width == 150, $"larger: {host.Zoom}");

            // What has the focus is told
            var told = new List<string>();
            host.Narrated += (words, kind) => told.Add($"{kind} {words}");
            settings.Narration = true; settings.TextScale = 1; settings.Touch();
            var box = new TextBox { Text = "Name" }; box.AddToRoot(); box.IsFocused = true;
            for (int i = 0; i < 3; i++) yield return 0;
            Check.That(told.Count == 1 && told[0].StartsWith("TextBox") && host.KeyboardCaptured && host.FocusedName == box.Visual.Name, string.Join(", ", told));
            box.IsFocused = false; box.RemoveFromRoot();
            yield return 0;
            Check.That(!host.KeyboardCaptured, "the keys are the game's again");
            host.Follow(null);
        }
        // (the button's middle; a step lasts one frame)
        RunSteps(folder, Go, "--ui", "Menu", "--input", "3:move:140,75;6:click:140,75;16:deaf;20:click:140,75;22:key:Tab;24:pad:A;60:hear");
    }

    static void Refuses<T>(Action what, string named) where T : Exception
    {
        try { what(); } catch (T e) { Check.That(e.Message.Contains(named), e.Message); return; }
        throw new TestFailure($"{named} is not refused");
    }

    [Test(Gpu = true)]
    public static void SubtitlesAndPaintedFontsAreDrawn() => InAFolder(folder => Apart(Words, folder));

    static void Words(string folder)
    {
        string file = Path.Combine(folder, "square.ttf");
        File.WriteAllBytes(file, (byte[])typeof(TypographyTests).GetMethod("SquareFont", BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public).Invoke(null, null));
        IEnumerator<int> Go(UiHost host, UiScreen screen, GraphicsDevice gpu)
        {
            using var fonts = new UiFonts(gpu).Add("Square", file).Fallback(file).Install();
            var world = new CodexECS.EcsWorld(); var board = new SubtitleBoard(); var settings = new AccessibilitySettings { SubtitleBackground = 1 };
            world.SetService(board); world.SetService(settings);
            var system = new SubtitleSystem(world);
            var subtitles = new UiSubtitles(board, settings, font: "Square", fontSize: 20, bottom: 10);
            Subtitles.Say(world, "AAAA", "A", 100);
            for (int i = 0; i < 80; i++) { system.Tick(world); subtitles.Update(); yield return 0; }
            Check.That(board.Count == 1, "a line is up");
            var text = Texts(host).Single(t => t.Visible && t.AbsoluteVisible && t.Text.Contains("AAAA"));
            Check.That(text.Text == "A: AAAA" && text.Font == "Square" && text.BitmapFont.Textures.Length > 0 && text.GetAbsoluteWidth() > 40, $"{text.Text} in {text.Font}, {text.GetAbsoluteWidth()} wide");
            settings.SpeakerNames = false; settings.HighContrast = true; settings.Touch(); subtitles.Update();
            Check.That(text.Text == "AAAA" && text.Blue == 0, "without the name, in yellow");
            while (true) yield return 0;
        }
        string shot = Path.Combine(folder, "steps.png");
        var demo = new Steps(Go);
        Check.That(UiPreview.Run(UiPreview.Parse(["--size", "320x180", "--project", Write(folder), "--demo", "steps", "--background", "60,60,60", "--capture", shot, "--capture-at", "90"], new UiOptions { DesignHeight = 180, MinZoom = .1f }, demo)) == 0, "it ends well");
        var (pixels, w, h) = Pixels(shot);
        var low = pixels.AsSpan(w * (h / 2));
        int yellow = 0, black = 0, higher = 0;
        foreach (var c in low) { if (c.R > 200 && c.G > 200 && c.B < 60) yellow++; if (Is(c, 0, 0, 0)) black++; }
        foreach (var c in pixels.AsSpan(0, w * (h / 2))) if (!Is(c, 60, 60, 60)) higher++;
        Check.That(yellow > 50 && black > 50 && higher == 0, $"yellow letters ({yellow}) on black ({black}) at the foot of the picture, nothing above ({higher})");
    }

    static IEnumerable<TextRuntime> Texts(UiHost host)
    {
        static IEnumerable<GraphicalUiElement> All(GraphicalUiElement e) => (e.Children ?? []).OfType<GraphicalUiElement>().SelectMany(c => All(c).Prepend(c));
        return All(UiHost.Service.Root).OfType<TextRuntime>();
    }

    // ---------------------------------------------------------------- the stage of an editor

    [Test(Gpu = true)]
    public static void AStageShowsWhatIsEdited() => InAFolder(folder => Apart(Stage, folder));

    sealed class StageGame(Action<Game> test) : Game
    {
        // (the manager is a service of the game: the constructor is all it needs)
        public readonly List<GraphicsDeviceManager> Manager = [];
        public Exception Failed;
        protected override void Draw(GameTime time) { try { test(this); } catch (Exception e) { Failed = e; } Exit(); }
    }

    static void Stage(string folder)
    {
        string project = Write(folder);
        using var game = new StageGame(game =>
        {
            var gpu = game.GraphicsDevice;
            using var stage = new UiStage(game, project);
            stage.Show(true, "Menu", 320, 180);
            Check.That(stage.Place("Panel", out var panel) && panel == new UiPlace(20, 10, 100, 40, true, false), $"{panel}");
            Check.That(stage.Place("Mark", out var mark) && mark.Left == 70 && mark.Top == 10 && !stage.Place("Moon", out _), $"{mark}");
            Check.That(stage.Around("Mark") == panel && stage.Around("Panel") is { Width: 320, Height: 180 }, "what a place counts from");
            var under = new List<string>(); stage.Pick(75, 15, under);
            Check.That(under.SequenceEqual(["Mark", "Panel"]), "the inner one first: " + string.Join(" ", under));
            stage.Pick(300, 170, under); Check.That(under.Count == 0, "nothing there");
            Check.That(stage.LacksFont("Title") && !stage.LacksFont("Panel"), "a text without its font");

            using var target = new RenderTarget2D(gpu, 160, 90);
            Color[] Drawn(float left, float top, float zoom) { stage.Draw(target, left, top, zoom, Color.Black); var p = new Color[160 * 90]; target.GetData(p); return p; }
            var half = Drawn(0, 0, .5f);
            Check.That(Is(half[10 * 160 + 15], 255, 0, 0) && Is(half[7 * 160 + 40], 0, 255, 0) && Is(half[2], 0, 0, 0), "at half the size");
            Check.That(Is(Drawn(20, 10, 1)[0], 255, 0, 0), "from a point of the canvas");

            stage.Set("Panel", "X", 60f); stage.Place("Panel", out panel); Check.That(panel.Left == 60, "dragged");
            stage.Take(true, "Menu", Menu(red: 100));
            stage.Show(true, "Menu", 320, 180);
            stage.Place("Panel", out panel); Check.That(panel.Left == 20 && Is(Drawn(20, 10, 1)[0], 100, 0, 0), "its new text, the drag forgotten");
            stage.Show(true, "Menu", 320, 180, "HighContrast", "On");
            Check.That(Is(Drawn(20, 10, 1)[0], 100, 0, 255), "in a state");
            Refuses<InvalidDataException>(() => stage.Show(false, "Moon", 1, 1), "Moon");
            Check.That(Drawn(0, 0, 1).All(c => Is(c, 0, 0, 0)), "nothing is left on the stage");
        });
        game.Manager.Add(new GraphicsDeviceManager(game) { PreferredBackBufferWidth = 320, PreferredBackBufferHeight = 180 });
        game.Run();
        if (game.Failed != null) throw new TestFailure(game.Failed.ToString());
    }
}
