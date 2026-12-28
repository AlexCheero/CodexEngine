using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Commands;
using CodexEngine.Devices;
using CodexEngine.DevLink;
using CodexEngine.Diagnostics;
using CodexEngine.InputActions;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexGame.Client;

/// <summary>Reads the devices into the player's input, runs the ticks that are due, and draws the world with the engine's stock frame.</summary>
sealed class GameClient : Game
{
    readonly string content, scene;
    readonly System.Numerics.Vector3? at;
    readonly float yaw;
    readonly PlayControl play = new();
    readonly DeviceInput devices = new();
    readonly InputFrame controls = new();

    GameSession session;
    FrameContext frame;
    PipelineHost picture;
    CameraTarget target;
    InputPlayer input;
    ConsoleSession console;
    ConsoleView consoleView;
    DevLinkServer link;
    GpuPassTimes gpuTimes;
    KeyboardState lastKeys;
    int camera, move, look, jump, quit;

    public GameClient(string content, string scene, System.Numerics.Vector3? at, float yaw)
    {
        this.content = content; this.scene = scene; this.at = at; this.yaw = yaw;
        _ = new GraphicsDeviceManager(this) { PreferredBackBufferWidth = 1280, PreferredBackBufferHeight = 720, SynchronizeWithVerticalRetrace = true, PreferredDepthStencilFormat = DepthFormat.Depth24Stencil8 };
        Window.AllowUserResizing = true;
        Window.Title = "CodexGame";
        // (PlayControl counts the ticks; the picture comes as fast as the screen)
        IsFixedTimeStep = false;
    }

    protected override void LoadContent()
    {
        session = new GameSession(content, scene);
        if (at is { } place) session.PutPlayer(place, yaw);

        var actions = InputActionSet.Load(Path.Combine(content, "Input", "actions.json"));
        input = new InputPlayer(actions);
        move = actions.Id("Play/Move"); look = actions.Id("Play/Look"); jump = actions.Id("Play/Jump"); quit = actions.Id("Play/Quit");

        MakePicture(session.World);

        var commands = new ConsoleCommands();
        commands.Add("restart", "restart", "the player back to the start", (_, _) => session.PutPlayer());
        console = new ConsoleSession(commands);
        consoleView = new ConsoleView(GraphicsDevice, console);
        ConnectEditor();
    }

    /// <summary>The engine's stock frame over the simulation's world, as a second pipeline. Its extras (decals, water, particles) are in the engine's Docs/Rendering.md.</summary>
    void MakePicture(EcsWorld world)
    {
        frame = new FrameContext(GraphicsDevice, Path.Combine(AppContext.BaseDirectory, "Content"), Path.Combine(content, "Textures")) { Backdrop = new(.42f, .52f, .66f) };
        frame.Library = new MeshLibrary(frame.Meshes, content);
        frame.Materials = new MaterialLibrary(frame, content);
        frame.Stack.Tonemap = 2;
        frame.LightWorlds.Add(world);
        world.SetService(frame);
        world.SetService(target = new CameraTarget());

        camera = world.Create();
        world.Add(camera, new LocalTransform { Rotation = System.Numerics.Quaternion.Identity, Scale = 1 });
        world.Add(camera, new Camera { FieldOfView = 1.15f, Near = .08f, Far = 400 });
        world.Add<ActiveCamera>(camera);

        var asset = StockFrame.Default();
        asset[ESystemCategory.LateUpdate].Insert(0, new() { Name = typeof(TransformSystem).FullName });
        picture = new PipelineHost(world, asset);
        StockFrame.Apply(picture, RenderQuality.High);
        frame.MakeShadows(radius: 45, casterDepth: 40);
        StockFrame.Check(picture);
        picture.Start();
    }

    /// <summary>What the editor's PLAY, LIVE and PROFILER need. Without the editor, and in an exported game, there is no link.</summary>
    void ConnectEditor()
    {
        link = DevLinkServer.FromEditor("CodexGame", play);
        if (link == null) return;
        link.Add("game", session.World, session.Components, session.Prefabs);
        link.Console = console;
        link.Profiler.Add("game", session.Host.Pipeline);
        link.Profiler.Add("picture", picture.Pipeline);
        link.Profiler.Add(gpuTimes = new GpuPassTimes(GraphicsDevice));
        gpuTimes.Watch(picture.Pipeline);
        var carry = new WorldCarry(session.World, session.Components, session.Prefabs);
        link.SaveState = to => carry.Save(to);
        link.LoadState = carry.Load;
        link.AssetChanged = path => AssetReload.Apply(frame, path);
        link.TakeUpState();
    }

    protected override void Update(GameTime time)
    {
        float seconds = Math.Min(.25f, (float)time.ElapsedGameTime.TotalSeconds);
        link?.Pump();
        var keys = Keyboard.GetState();
        var mouse = Mouse.GetState();
        bool typing = IsActive && consoleView.Update(keys, lastKeys, mouse);
        lastKeys = keys;
        devices.Read(controls, consoleView.ForGame(mouse));
        if (typing || !IsActive) input.Clear(); else input.Update(controls, seconds);
        bool pointer = consoleView.Open || play.Paused;
        Mouse.IsRelativeMouseModeEXT = IsActive && !pointer;
        IsMouseVisible = pointer;
        if (play.Quit || input.Pressed(quit)) { Exit(); return; }

        var world = session.World;
        if (session.Player is not 0 and var looking)
        {
            // The view turns with the frame, not with the tick.
            ref var who = ref world.Get<Player>(looking);
            var turn = input.Stick(look) * (MathF.PI / 180);
            who.Yaw = MathF.IEEERemainder(who.Yaw - turn.X, MathF.Tau);
            who.Pitch = Math.Clamp(who.Pitch + turn.Y, -1.5f, 1.5f);
        }
        for (int n = play.Due(seconds, GameSession.TickSeconds); n > 0; n--)
        {
            // (Take: a press is neither lost between two ticks nor counted in both)
            if (session.Player is not 0 and var player) world.Get<PlayerInput>(player) = new() { Move = input.Stick(move), Jump = input.Take(jump) };
            session.Tick();
            console.AfterTick();
        }
        frame.Delta = play.Paused ? 0 : seconds * play.Scale;
        frame.Seconds += frame.Delta;
        base.Update(time);
    }

    protected override void Draw(GameTime time)
    {
        target.Width = GraphicsDevice.PresentationParameters.BackBufferWidth; target.Height = GraphicsDevice.PresentationParameters.BackBufferHeight;
        Look(session.World);
        picture.Tick(ESystemCategory.Update);
        picture.Tick(ESystemCategory.LateUpdate);
        picture.Tick(ESystemCategory.Draw);
        consoleView.Draw((float)time.TotalGameTime.TotalSeconds);
        link?.AnswerPicture(GraphicsDevice);
        base.Draw(time);
    }

    /// <summary>The camera at the player's eyes, between the last two ticks.</summary>
    void Look(EcsWorld world)
    {
        if (session.Player is not (not 0 and var player) || !world.Have<PlayerBody>(player)) return;
        ref readonly var who = ref world.Get<Player>(player);
        var feet = System.Numerics.Vector3.Lerp(world.Get<PlayerBody>(player).Was, world.Get<LocalTransform>(player).Position, play.Alpha);
        var place = new LocalTransform
        {
            Position = feet + new System.Numerics.Vector3(0, who.EyeHeight, 0), Rotation = System.Numerics.Quaternion.CreateFromYawPitchRoll(who.Yaw, who.Pitch, 0), Scale = 1,
        };
        Transforms.Set(world, camera, in place);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            link?.Dispose(); gpuTimes?.Dispose(); consoleView?.Dispose();
            session?.Dispose(); picture?.Dispose(); frame?.Dispose();
        }
        base.Dispose(disposing);
    }
}
