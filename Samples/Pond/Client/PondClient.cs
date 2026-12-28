using CodexECS;
using CodexEngine.Audio;
using CodexEngine.Cameras;
using CodexEngine.Commands;
using CodexEngine.Decals;
using CodexEngine.Devices;
using CodexEngine.InputActions;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.DevLink;
using CodexEngine.Diagnostics;
using CodexEngine.Runtime.Entities;
using CodexEngine.Sound;
using CodexEngine.Waters;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace PondSample.Client;

/// <summary>
/// The window over a <see cref="PondSession"/>: reads the devices into the walker's input, runs the ticks that are due, and draws
/// the same world with the engine's stock frame, a second pipeline whose systems are the picture's alone.
/// </summary>
sealed class PondClient : Game
{
    readonly string content;
    readonly PondOptions options;
    readonly PlayControl play = new();
    readonly DeviceInput devices = new();
    readonly InputFrame controls = new();
    /// <summary>Where the player's own files are: bindings, volumes, the save.</summary>
    readonly string mine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexPond");

    PondSession session;
    FrameContext frame;
    PipelineHost picture;
    PondView view;
    CameraTarget target;
    SoundLibrary sounds;
    AudioMixer mixer;
    InputActionSet actions;
    InputPlayer input;
    KeysMenu menu;
    Hud hud;
    ConsoleSession console;
    ConsoleView consoleView;
    DevLinkServer link;
    GpuPassTimes gpuTimes;
    KeyboardState lastKeys;
    int move, look, jump, use, toss, save, load, keys;

    public PondClient(string content, PondOptions options)
    {
        this.content = content; this.options = options;
        _ = new GraphicsDeviceManager(this)
        {
            PreferredBackBufferWidth = 1280, PreferredBackBufferHeight = 720, SynchronizeWithVerticalRetrace = true, PreferredDepthStencilFormat = DepthFormat.Depth24Stencil8,
        };
        Window.AllowUserResizing = true;
        Window.Title = "Codex Pond";
        // (the ticks are counted by PlayControl; the picture comes as fast as the screen)
        IsFixedTimeStep = false;
    }

    protected override void LoadContent()
    {
        session = new PondSession(content, options.Scene);
        if (options.At is { } at) session.PutWalker(at, options.Yaw);
        var world = session.World;

        actions = InputActionSet.Load(Path.Combine(content, "Input", "actions.json"));
        actions.LoadChanges(Path.Combine(mine, "keys.json"));
        input = new InputPlayer(actions);
        move = actions.Id("Play/Move"); look = actions.Id("Play/Look"); jump = actions.Id("Play/Jump"); use = actions.Id("Play/Use");
        toss = actions.Id("Play/Throw"); save = actions.Id("Play/Save"); load = actions.Id("Play/Load"); keys = actions.Id("Play/Keys");

        mixer = AudioMixer.Load(Path.Combine(content, "Audio", "mixer.json"));
        PlayerFiles.LoadVolumes(mixer, Path.Combine(mine, "sound.json"));
        if (AudioOutput.IsThere) world.SetService(sounds = new SoundLibrary(Path.Combine(content, "Sounds"), mixer));

        MakePicture(world);

        var commands = new PondCommands(session, Save, Load, SetTier, mixer);
        console = new ConsoleSession(commands);
        consoleView = new ConsoleView(GraphicsDevice, console);
        menu = new KeysMenu(actions, mixer, mine);
        hud = new Hud(GraphicsDevice, session, actions, menu);

        ConnectEditor(world);
    }

    /// <summary>The stock frame with decals, water and particles, and before it what this game's picture needs.</summary>
    void MakePicture(EcsWorld world)
    {
        frame = new FrameContext(GraphicsDevice, Path.Combine(AppContext.BaseDirectory, "Content"), Path.Combine(content, "Textures"))
        {
            SkyColor = new(.34f, .40f, .52f), Backdrop = new(.42f, .52f, .66f), SmallestDrawn = 1,
        };
        frame.Library = new MeshLibrary(frame.Meshes, content);
        frame.Materials = new MaterialLibrary(frame, content);
        frame.Stack.Tonemap = 2;
        frame.Stack.Bloom[0] = .25f;
        frame.LightWorlds.Add(world);
        world.SetService(frame);
        world.SetService(target = new CameraTarget());
        world.SetService(view = new PondView());
        world.SetService(new DecalPool(256));
        StockFrame.Extend(frame, FrameExtras.All, content);

        int camera = world.Create();
        world.Add(camera, new LocalTransform { Rotation = System.Numerics.Quaternion.Identity, Scale = 1 });
        world.Add(camera, new Camera { FieldOfView = 1.15f, Near = .08f, Far = 400 });
        world.Add<ActiveCamera>(camera);
        world.Add(camera, new SoundListener { Volume = 1 });
        world.Add<PondEyes>(camera);

        var asset = StockFrame.Default(FrameExtras.All).Add<CueSystem>(ESystemCategory.Update);
        if (sounds != null) asset.Add<SoundSystem>(ESystemCategory.Update);
        asset[ESystemCategory.LateUpdate].InsertRange(0, [new() { Name = typeof(PondViewSystem).FullName }, new() { Name = typeof(TransformSystem).FullName }]);
        picture = new PipelineHost(world, asset);
        SetTier(options.Tier);
        StockFrame.Check(picture);
        picture.Start();
    }

    void SetTier(int tier)
    {
        StockFrame.Apply(picture, RenderQuality.Tier(tier));
        frame.MakeShadows(45, 40);
    }

    /// <summary>What the editor's PLAY, LIVE and PROFILER need (Docs/PlayInEditor.md). Without the editor, and in every exported game, there is no link.</summary>
    void ConnectEditor(EcsWorld world)
    {
        link = DevLinkServer.FromEditor("Codex Pond", play);
        if (link == null) return;
        link.Add("pond", world, session.Components, session.Prefabs);
        link.Console = console;
        link.Profiler.Add("game", session.Host.Pipeline);
        link.Profiler.Add("picture", picture.Pipeline);
        link.Profiler.Add(gpuTimes = new GpuPassTimes(GraphicsDevice));
        gpuTimes.Watch(picture.Pipeline);
        var carry = new WorldCarry(world, session.Components, session.Prefabs);
        link.SaveState = to => carry.Save(to);
        link.LoadState = from => { string said = carry.Load(from); session.BodiesFollow(); return said; };
        link.AssetChanged = path => AssetReload.Apply(frame, path);
        link.TakeUpState();
    }

    protected override void Update(GameTime time)
    {
        float seconds = Math.Min(.25f, (float)time.ElapsedGameTime.TotalSeconds);
        link?.Pump();
        if (play.Quit) { Exit(); return; }

        var pressed = Keyboard.GetState();
        var mouse = Mouse.GetState();
        bool typing = IsActive && consoleView.Update(pressed, lastKeys, mouse);
        lastKeys = pressed;
        devices.Read(controls, consoleView.ForGame(mouse));
        // (while a new key is waited for, the player's own input holds nothing: the press must not work here too)
        if (typing || !IsActive || menu.Takes(controls)) input.Clear();
        else input.Update(controls, seconds);
        bool pointer = consoleView.Open || menu.Open || play.Paused;
        Mouse.IsRelativeMouseModeEXT = IsActive && !pointer;
        IsMouseVisible = pointer;

        if (input.Pressed(keys)) menu.Show(input);
        else if (menu.Open) menu.Update(input);
        if (input.Pressed(save)) hud.Say(Save());
        if (input.Pressed(load)) hud.Say(Load());

        int walker = session.Walker;
        if (walker != 0)
        {
            // The view turns with the frame, not with the tick: a mouse that lags is felt at once.
            ref var who = ref session.World.Get<Walker>(walker);
            var turn = input.Stick(look) * (MathF.PI / 180);
            who.Yaw = MathF.IEEERemainder(who.Yaw - turn.X, MathF.Tau);
            who.Pitch = Math.Clamp(who.Pitch + turn.Y, -1.5f, 1.5f);
        }
        for (int n = play.Due(seconds, PondSession.TickSeconds); n > 0; n--)
        {
            walker = session.Walker;
            if (walker != 0)
                session.World.Get<WalkerInput>(walker) = new() { Move = input.Stick(move), Jump = input.Take(jump), Use = input.Take(use), Throw = input.Take(toss) };
            session.Tick();
            console.AfterTick();
        }
        view.Alpha = play.Alpha;
        frame.Delta = play.Paused ? 0 : seconds * play.Scale;
        hud.Update(seconds, input.Device);
        base.Update(time);
    }

    protected override void Draw(GameTime time)
    {
        var size = GraphicsDevice.PresentationParameters;
        target.Width = size.BackBufferWidth; target.Height = size.BackBufferHeight;
        // (the picture's water is where the things that float feel it: a part of a tick before the simulation's)
        frame.Seconds = (float)(session.World.Service<WaterField>().Seconds - (1 - view.Alpha) * PondSession.TickSeconds);
        picture.Tick(ESystemCategory.Update);
        picture.Tick(ESystemCategory.LateUpdate);
        picture.Tick(ESystemCategory.Draw);
        hud.Draw();
        consoleView.Draw((float)time.TotalGameTime.TotalSeconds);
        link?.AnswerPicture(GraphicsDevice);
        base.Draw(time);
    }

    string Save()
    {
        try { session.Save(Path.Combine(mine, "pond.save")); return "Saved"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "Not saved: " + e.Message; }
    }

    string Load() => session.Load(Path.Combine(mine, "pond.save")) is { } why ? "Not loaded: " + why : "Loaded";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            link?.Dispose(); gpuTimes?.Dispose();
            consoleView?.Dispose(); hud?.Dispose();
            // (the sounds end with the world's entities, so the library goes after them)
            session?.Dispose();
            picture?.Dispose(); frame?.Dispose(); sounds?.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>The player's settings as files beside the save.</summary>
static class PlayerFiles
{
    public static void LoadVolumes(AudioMixer mixer, string path)
    {
        try { if (File.Exists(path)) mixer.LoadUser(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) as System.Text.Json.Nodes.JsonObject); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { Console.Error.WriteLine($"{path}: {e.Message}"); }
    }

    public static void SaveVolumes(AudioMixer mixer, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        CodexEngine.Saves.SaveSlot.Write(path, System.Text.Encoding.UTF8.GetBytes(mixer.SaveUser().ToJsonString()), backup: false);
    }
}
