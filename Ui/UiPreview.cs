using System.Globalization;
using Gum.Wireframe;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Ui;

/// <summary>
/// A game's hook into the preview (<c>--demo name</c>): fills a screen with canned values each frame and may draw the
/// code-drawn content the screen leaves room for. Each game's exe forwards <c>--ui</c> to <see cref="UiPreview.Run"/>.
/// </summary>
public abstract class UiDemo
{
    /// <summary>The demo names this game offers (listed when <c>--demo</c> names none of them).</summary>
    public abstract IReadOnlyList<string> Names { get; }
    /// <summary>After the screen is shown and before the first frame. Takes its references here and on <see cref="UiScreen.Rebound"/>.</summary>
    public abstract void Begin(UiHost host, UiScreen screen, string name, GraphicsDevice device);
    /// <summary>Once a frame before the UI updates. Should allocate nothing once warm.</summary>
    public abstract void Frame(int frame, double seconds);
    /// <summary>Content under the UI (a minimap into its region), on the backbuffer.</summary>
    public virtual void DrawUnder(SpriteBatch batch) { }
    /// <summary>Content over the UI (a crosshair).</summary>
    public virtual void DrawOver(SpriteBatch batch) { }
}

/// <summary>
/// A window that shows one screen of the game's Gum project and nothing else, and can save a picture of it (no game
/// world needed). Arguments (Design/Ui.md 4.6 of the game):
/// <c>--ui Screen [--size 1920x1080] [--background r,g,b | --background picture.png] [--set Path.Property=value ...]
/// [--demo name] [--project file.gumx] [--markers] [--modal] [--capture out.png --capture-at 30 [--watch]] [--frames N --alloc]</c>.
/// <c>--ui none</c> shows no screen. No audio device is opened.
/// <c>--input "60:key:Tab;90:pad:A;120:click:Resume;150:deaf"</c> drives the UI from a script, frame by frame, through Gum's
/// own cursor, keyboard and a virtual gamepad: <c>key:Name[+Name]</c> and <c>pad:Button</c> press for one frame,
/// <c>move:x,y</c> and <c>click:x,y</c> take backbuffer pixels, <c>hover:Path</c> and <c>click:Path</c> the centre of an
/// element of the shown screen, <c>deaf</c> and <c>hear</c> turn the host's input off and on. It prints every change of
/// focus and of the element under the pointer.
/// </summary>
public static class UiPreview
{
    public sealed class Options
    {
        public UiOptions Ui = new();
        public string Screen;
        public bool Modal;
        public int Width = 1920, Height = 1080;
        public Color Background = new(40, 60, 80);
        public string BackgroundPicture;
        public readonly List<(string Path, string Value)> Sets = new();
        public string Demo;
        public UiDemo DemoHook;
        public string Language;
        public string Capture;
        public int CaptureAt = 30;
        public int Frames;
        public bool Alloc;
        /// <summary>Draws a rectangle before the UI and one after it, to show the device state is put back.</summary>
        public bool Markers;
        /// <summary>Watch the project even in a capture run (to check hot reload from a script); vsync on.</summary>
        public bool Watch;
        /// <summary><c>--input</c>: scripted input, <c>frame:action;frame:action</c> (see <see cref="UiPreview"/>).</summary>
        public string Input;
    }

    /// <summary>Reads the preview's arguments; <paramref name="ui"/> carries the game's project and scaling.</summary>
    public static Options Parse(string[] args, UiOptions ui, UiDemo demo = null)
    {
        string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var o = new Options { Ui = ui, Screen = Arg("--ui"), Capture = Arg("--capture"), Demo = Arg("--demo"), Language = Arg("--lang") };
        o.DemoHook = o.Demo != null ? demo : null;   // the game's hook runs only when a demo is named
        if (o.Screen == "none") o.Screen = null;
        if (Arg("--project") is string project) o.Ui.Project = Path.GetFullPath(project);
        if (Arg("--size") is string size) { var p = size.Split('x'); o.Width = int.Parse(p[0]); o.Height = int.Parse(p[1]); }
        if (Arg("--capture-at") is string at) o.CaptureAt = int.Parse(at);
        if (Arg("--frames") is string frames) o.Frames = int.Parse(frames);
        o.Alloc = args.Contains("--alloc");
        o.Markers = args.Contains("--markers");
        o.Modal = args.Contains("--modal");
        o.Watch = args.Contains("--watch");
        o.Input = Arg("--input");
        if (Arg("--background") is string bg)
        {
            var parts = bg.Split(',');
            if (parts.Length == 3 && parts.All(x => int.TryParse(x, out _)))
                o.Background = new Color(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]));
            else o.BackgroundPicture = Path.GetFullPath(bg);
        }
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == "--set")
            {
                int eq = args[i + 1].IndexOf('=');
                if (eq <= 0) throw new ArgumentException($"--set takes Path.Property=value, not '{args[i + 1]}'");
                o.Sets.Add((args[i + 1][..eq], args[i + 1][(eq + 1)..]));
            }
        return o;
    }

    public static int Run(Options options)
    {
        if (options.Language != null)
        {
            Console.WriteLine("--lang: the preview has no text table yet (Design/Ui.md package U6)");
            return 1;
        }
        if (options.Demo != null && (options.DemoHook == null || !options.DemoHook.Names.Contains(options.Demo)))
        {
            Console.WriteLine($"--demo {options.Demo}: no such demo. This game has: " +
                (options.DemoHook == null ? "none" : string.Join(", ", options.DemoHook.Names)));
            return 1;
        }
        using var game = new PreviewGame(options);
        game.Run();
        return game.ExitCode;
    }

    sealed class PreviewGame : Game
    {
        readonly Options options;
        UiHost host;
        UiScreen screen;
        SpriteBatch batch;
        Texture2D white, picture;
        int frames;
        static readonly bool trace = Environment.GetEnvironmentVariable("CODEX_UI_ALLOC_TRACE") == "1";
        long demoBytes, gumBytes, measured, updateBytes, drawBytes, updateTicks, drawTicks, activeFrames;
        public int ExitCode = 1;

        public PreviewGame(Options options)
        {
            this.options = options;
            new GraphicsDeviceManager(this)
            {
                PreferredBackBufferWidth = options.Width, PreferredBackBufferHeight = options.Height,
                SynchronizeWithVerticalRetrace = (options.Capture == null || options.Watch) && !options.Alloc, IsFullScreen = false,
            };
            IsFixedTimeStep = false;
            IsMouseVisible = true;
            Window.AllowUserResizing = true;
            Window.Title = "UI preview: " + (options.Screen ?? "none") + (options.Demo != null ? " / " + options.Demo : "");
        }

        protected override void Initialize()
        {
            base.Initialize();
            // A person editing the project sees the change without a restart; a capture or a measurement does not watch.
            options.Ui.HotReload = (options.Capture == null || options.Watch) && !options.Alloc && options.Ui.Project != null;
            host = new UiHost(this, options.Ui);
            ParseScript();
            batch = new SpriteBatch(GraphicsDevice);
            white = new Texture2D(GraphicsDevice, 1, 1);
            white.SetData(new[] { Color.White });
            if (options.BackgroundPicture != null)
                using (var stream = File.OpenRead(options.BackgroundPicture)) picture = Texture2D.FromStream(GraphicsDevice, stream);
            if (options.Screen != null)
            {
                screen = host.Show(options.Screen, options.Modal);
                ApplySets();
                screen.Rebound += ApplySets;
            }
            options.DemoHook?.Begin(host, screen, options.Demo, GraphicsDevice);
        }

        void ApplySets()
        {
            foreach (var (path, value) in options.Sets)
            {
                int dot = path.LastIndexOf('.');
                if (dot <= 0) throw new ArgumentException($"--set {path}: name an element and a property, Element.Property");
                var element = screen.Visual<GraphicalUiElement>(path[..dot]);
                Set(element, path[(dot + 1)..], value);
            }
        }

        /// <summary>A property by name, the value converted to the property's own type.</summary>
        static void Set(GraphicalUiElement element, string property, string value)
        {
            var info = element.GetType().GetProperty(property);
            if (info != null && info.CanWrite)
            {
                var t = Nullable.GetUnderlyingType(info.PropertyType) ?? info.PropertyType;
                object v = t == typeof(string) ? value
                    : t.IsEnum ? Enum.Parse(t, value, true)
                    : t == typeof(Color) ? ParseColor(value)
                    : Convert.ChangeType(value, t, CultureInfo.InvariantCulture);
                info.SetValue(element, v);
                return;
            }
            element.SetProperty(property, bool.TryParse(value, out var b) ? b
                : float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : value);
        }

        static Color ParseColor(string value)
        {
            var p = value.Split(',').Select(int.Parse).ToArray();
            return new Color(p[0], p[1], p[2], p.Length > 3 ? p[3] : 255);
        }

        readonly List<(int Frame, string Action)> script = new();
        int pointerX, pointerY;
        bool scriptDeaf;
        string lastFocus, lastHover;

        void ParseScript()
        {
            if (options.Input == null) return;
            foreach (var step in options.Input.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int colon = step.IndexOf(':');
                script.Add((int.Parse(step[..colon]), step[(colon + 1)..]));
            }
        }

        /// <summary>Applies this frame's steps; a key, pad button or click lasts one frame and is let go the next.</summary>
        void RunScript()
        {
            host.StopSimulating();
            host.SimulateMouse(pointerX, pointerY, false);
            foreach (var (at, action) in script)
            {
                if (at != frames) continue;
                Console.WriteLine($"  frame {frames}: {action}");
                int colon = action.IndexOf(':');
                string verb = colon < 0 ? action : action[..colon], arg = colon < 0 ? "" : action[(colon + 1)..];
                switch (verb)
                {
                    case "key": host.SimulateKeys(arg.Split('+').Select(k => Enum.Parse<Microsoft.Xna.Framework.Input.Keys>(k, true)).ToArray()); break;
                    case "pad": host.SimulatePad(arg.Split('+').Select(b => Enum.Parse<Gum.Input.GamepadButton>(b, true)).ToArray()); break;
                    case "move": case "hover": Point(arg); host.SimulateMouse(pointerX, pointerY, false); break;
                    case "click": Point(arg); host.SimulateMouse(pointerX, pointerY, true); break;
                    case "deaf": scriptDeaf = true; break;
                    case "hear": scriptDeaf = false; break;
                    default: throw new ArgumentException($"--input: unknown step '{action}'");
                }
            }
        }

        void Point(string arg)
        {
            var parts = arg.Split(',');
            if (parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y)) { pointerX = x; pointerY = y; return; }
            var e = screen.Visual<GraphicalUiElement>(arg);
            var r = host.ToPixels(e.AbsoluteLeft, e.AbsoluteTop, e.AbsoluteWidth, e.AbsoluteHeight);
            pointerX = r.Center.X; pointerY = r.Center.Y;
        }

        protected override void Update(GameTime gameTime)
        {
            if (options.Input != null) RunScript();
            host.InputEnabled = options.Input != null ? !scriptDeaf : IsActive && options.Capture == null;
            bool measure = options.Alloc && frames >= 60;
            long before = GC.GetAllocatedBytesForCurrentThread();
            options.DemoHook?.Frame(frames, gameTime.TotalGameTime.TotalSeconds);
            long mid = GC.GetAllocatedBytesForCurrentThread();
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            host.Update(gameTime);
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            long after = GC.GetAllocatedBytesForCurrentThread();
            if (measure) { demoBytes += mid - before; gumBytes += after - mid; updateBytes += after - mid; updateTicks += t1 - t0; if (IsActive) activeFrames++; }
            if (options.Input != null)
            {
                if (!IsActive && frames == 1) Console.WriteLine("  the window is not focused: Gum handles no input then (FormsUtilities.Update), so this run proves nothing");
                if (host.FocusedName != lastFocus) { lastFocus = host.FocusedName; Console.WriteLine($"  frame {frames}: focus {lastFocus ?? "none"}"); }
                if (host.HoveredName != lastHover) { lastHover = host.HoveredName; Console.WriteLine($"  frame {frames}: pointer over {lastHover ?? "nothing"}"); }
            }
            // CODEX_UI_ALLOC_TRACE=1 prints each frame whose demo step or Gum update allocated, and how much.
            if (measure && trace && mid - before > 0) Console.WriteLine($"  frame {frames}: demo allocated {mid - before} B");
            if (measure && trace && after - mid > 0) Console.WriteLine($"  frame {frames}: Gum's Update allocated {after - mid} B (window {Window.ClientBounds.Width}x{Window.ClientBounds.Height}, focused {IsActive})");
            base.Update(gameTime);
        }

        protected override void Draw(GameTime gameTime)
        {
            var device = GraphicsDevice;
            int w = device.PresentationParameters.BackBufferWidth, h = device.PresentationParameters.BackBufferHeight;
            device.Clear(options.Background);
            long before = GC.GetAllocatedBytesForCurrentThread();
            if (picture != null || options.Markers || options.DemoHook != null)
            {
                batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
                if (picture != null) batch.Draw(picture, new Rectangle(0, 0, w, h), Color.White);
                // Under the UI: a wide bar across the middle (the UI must be drawn over it).
                if (options.Markers) batch.Draw(white, new Rectangle(0, h / 2 - 20, w, 40), new Color(96, 176, 232));
                batch.End();
                options.DemoHook?.DrawUnder(batch);
            }
            long mid = GC.GetAllocatedBytesForCurrentThread();
            long d0 = System.Diagnostics.Stopwatch.GetTimestamp();
            host.Draw();
            long d1 = System.Diagnostics.Stopwatch.GetTimestamp();
            long after = GC.GetAllocatedBytesForCurrentThread();
            if (options.Markers || options.DemoHook != null)
            {
                options.DemoHook?.DrawOver(batch);
                // Over the UI, drawn with the state the device was left in (no Begin arguments): it shows only when
                // the host put the state back.
                if (options.Markers)
                {
                    batch.Begin();
                    batch.Draw(white, new Rectangle(w / 2 - 20, 0, 40, h), new Color(226, 204, 92));
                    batch.End();
                }
            }
            long end = GC.GetAllocatedBytesForCurrentThread();
            if (options.Alloc && frames >= 60) { demoBytes += (mid - before) + (end - after); gumBytes += after - mid; drawBytes += after - mid; drawTicks += d1 - d0; measured++; }
            base.Draw(gameTime);
            frames++;
            if (options.Alloc && measured > 0 && measured == options.Frames)
            {
                Console.WriteLine($"UI alloc over {measured} frames after 60 warm-up: demo {demoBytes / measured} B/frame, Gum {gumBytes / measured} B/frame " +
                    $"(totals {demoBytes} and {gumBytes} B); Gum's Update {updateBytes / measured} B and {Ms(updateTicks):0.000} ms, " +
                    $"Draw {drawBytes / measured} B and {Ms(drawTicks):0.000} ms per frame (CPU time on this thread); window focused {activeFrames} of {measured} frames");
                ExitCode = 0;
                if (options.Capture == null) Exit();
            }
            if (options.Capture != null && frames == options.CaptureAt)
            {
                Save(options.Capture);
                if (!options.Alloc || measured >= options.Frames) { ExitCode = 0; Exit(); }
            }
            else if (options.Capture == null && !options.Alloc) ExitCode = 0;
        }

        double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, measured);

        void Save(string path)
        {
            int w = GraphicsDevice.PresentationParameters.BackBufferWidth, h = GraphicsDevice.PresentationParameters.BackBufferHeight;
            var pixels = new Color[w * h];
            GraphicsDevice.GetBackBufferData(pixels);
            using var texture = new Texture2D(GraphicsDevice, w, h);
            texture.SetData(pixels);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            using var file = File.Create(path);
            texture.SaveAsPng(file, w, h);
            Console.WriteLine($"Captured {path}: {Window.Title} at {w}x{h}, zoom {host.Zoom:0.###}");
        }

        protected override void UnloadContent()
        {
            host?.Dispose();
            batch?.Dispose();
            white?.Dispose();
            picture?.Dispose();
        }
    }
}
