using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>The game's containers and components, and the framework's small helpers.</summary>
static class FrameworkGameTests
{
    static Exception Thrown(Action call)
    {
        try { call(); return null; }
        catch (TargetInvocationException e) { return e.InnerException; }
        catch (Exception e) { return e; }
    }

    sealed class PaintedInside : Game
    {
        static readonly MethodInfo Paint = typeof(Game).GetMethod("RedrawWindow", BindingFlags.Instance | BindingFlags.NonPublic);
        public int Draws, Deepest;
        int depth;
        public void PaintNow() => Paint.Invoke(this, null);
        protected override void Update(GameTime time) => PaintNow();
        protected override void Draw(GameTime time)
        {
            Draws++; Deepest = Math.Max(Deepest, ++depth);
            if (depth < 3) PaintNow();
            depth--;
        }
    }

    [Test(Gpu = true)]
    public static void APaintInsideAFrameDrawsNoFrameOfItsOwn()
    {
        _ = GpuLab.Device;   // (the display driver of the tests)
        using var game = new PaintedInside { IsFixedTimeStep = false };
        game.RunOneFrame(); game.RunOneFrame();
        Check.That(game.Draws == 2 && game.Deepest == 1, $"one draw a tick, none inside another: {game.Draws}, {game.Deepest} deep");
        game.PaintNow();
        Check.That(game.Draws == 3, "between frames a paint draws");
    }

    [Test]
    public static void ServicesByTheirType()
    {
        var services = new GameServiceContainer();
        services.AddService(typeof(IDisposable), new MemoryStream());
        Check.That(services.GetService(typeof(IDisposable)) is MemoryStream && services.GetService(typeof(Stream)) == null, "by the type it was added as");
        Check.That(Thrown(() => services.AddService(typeof(IDisposable), new MemoryStream())) is ArgumentException, "one of a type");
        Check.That(Thrown(() => services.AddService(typeof(string), 5)) is ArgumentException, "a service is of its type");
        Check.That(Thrown(() => services.AddService(null, 5)) is ArgumentNullException && Thrown(() => services.AddService(typeof(int), null)) is ArgumentNullException && Thrown(() => services.GetService(null)) is ArgumentNullException && Thrown(() => services.RemoveService(null)) is ArgumentNullException, "null is refused");
        services.RemoveService(typeof(IDisposable)); services.RemoveService(typeof(IDisposable));
        Check.That(services.GetService(typeof(IDisposable)) == null, "removed");
    }

    [Test]
    public static void ComponentsTellWhenTheyComeAndGo()
    {
        var all = new GameComponentCollection();
        var log = new List<string>();
        GameComponent a = new(null), b = new(null), c = new(null);
        string Name(IGameComponent x) => x == a ? "a" : x == b ? "b" : "c";
        all.ComponentAdded += (_, e) => log.Add("+" + Name(e.GameComponent));
        all.ComponentRemoved += (_, e) => log.Add("-" + Name(e.GameComponent));
        all.Add(a); all.Insert(0, b); all.Add(c);
        Check.That(all[0] == b && log.SequenceEqual(["+a", "+b", "+c"]), "added");
        Check.That(Thrown(() => all.Add(a)) is ArgumentException && all.Count == 3 && log.Count == 3, "none twice");
        Check.That(Thrown(() => all[0] = a) is NotSupportedException, "none in the place of another");
        all.Remove(a); all.RemoveAt(0);
        Check.That(log.TakeLast(2).SequenceEqual(["-a", "-b"]), "removed");
        all.Add(a); log.Clear(); all.Clear();
        Check.That(all.Count == 0 && log.SequenceEqual(["-c", "-a"]), "cleared");
    }

    [Test]
    public static void AComponentTellsWhatChangesOnIt()
    {
        var log = new List<string>();
        var it = new DrawableGameComponent(null);
        it.EnabledChanged += (_, _) => log.Add("enabled"); it.UpdateOrderChanged += (_, _) => log.Add("update"); it.Disposed += (_, _) => log.Add("disposed");
        it.VisibleChanged += (_, _) => log.Add("visible"); it.DrawOrderChanged += (_, _) => log.Add("draw");
        Check.That(it is { Enabled: true, Visible: true, UpdateOrder: 0, DrawOrder: 0 }, "on, unless told");
        it.Enabled = true; it.Visible = true; it.UpdateOrder = 0; it.DrawOrder = 0;
        Check.That(log.Count == 0, "the same again is no change");
        it.Enabled = false; it.Visible = false; it.UpdateOrder = 2; it.DrawOrder = 3;
        it.Update(new GameTime()); it.Draw(new GameTime());
        Check.That(log.SequenceEqual(["enabled", "visible", "update", "draw"]) && !it.Enabled && !it.Visible && it.UpdateOrder == 2 && it.DrawOrder == 3, "each once");
        it.Dispose();
        Check.That(log[^1] == "disposed", "disposed");
    }

    [Test]
    public static void GameTimeHoldsItsTimes()
    {
        var none = new GameTime();
        Check.That(none.TotalGameTime == TimeSpan.Zero && none.ElapsedGameTime == TimeSpan.Zero && !none.IsRunningSlowly, "none yet");
        var some = new GameTime(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));
        var slow = new GameTime(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), true);
        Check.That(some.TotalGameTime.TotalSeconds == 5 && some.ElapsedGameTime.TotalSeconds == 1 && !some.IsRunningSlowly && slow.IsRunningSlowly && slow.TotalGameTime == some.TotalGameTime, "as given");
    }

    [Test]
    public static void LaunchParametersAreTheCommandLines()
    {
        var read = new LaunchParameters();
        foreach (string arg in Environment.GetCommandLineArgs().Skip(1).Select(a => a.TrimStart('/', '-')).Where(a => a.Length > 0))
            Check.That(read.ContainsKey(arg.Split(':')[0]), $"{arg} is among them");
        Check.That(read.Count <= Environment.GetCommandLineArgs().Length - 1, "and nothing else");
    }

    static object Helper(string type, string method, params object[] args) =>
        typeof(Game).Assembly.GetType(type, true).GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, args);

    [Test]
    public static void RelativePathsAreResolved()
    {
        string Of(string from, string to) => ((string)Helper("MonoGame.Utilities.FileHelpers", "ResolveRelativePath", from, to)).Replace('\\', '/');
        Check.That(Of("a/b/c", "d") == "a/b/d", "beside it");
        Check.That(Of("a\\b\\c", "../d") == "a/d", "above it");
        Check.That(Of("a//b/c", "../../x/y") == "x/y", "from the top");
        Check.That(Of("/a/b", "c") == "/a/c", "an absolute one stays so");
        Check.That(Of("a dir/b#1", "c d") == "a dir/c d", "blanks");
        Check.That((string)Helper("MonoGame.Utilities.FileHelpers", "NormalizeFilePathSeparators", "a/b\\c") == Path.Combine("a", "b", "c"), "slashes of this system");
    }

    [Test]
    public static void StreamsGiveTheirBufferWhereTheyMay()
    {
        object[] open = [new MemoryStream(new byte[] { 1, 2 }, 0, 2, true, true), null], closed = [new MemoryStream(new byte[] { 1, 2 }), null];
        Check.That((bool)Helper("Microsoft.Xna.Framework.FNAInternalExtensions", "TryGetBuffer", open) && ((byte[])open[1]).Length == 2, "an open one");
        Check.That(!(bool)Helper("Microsoft.Xna.Framework.FNAInternalExtensions", "TryGetBuffer", closed) && closed[1] == null, "not one that hides it");
        Check.That((string)Helper("MonoGame.Utilities.AssemblyHelper", "GetDefaultWindowTitle") is { Length: > 0 }, "a window's title");
    }

    [Test]
    public static void PresentationParametersHoldAndCopy()
    {
        Headless.Ready();
        var p = new PresentationParameters { BackBufferWidth = 640, BackBufferHeight = 480, BackBufferFormat = SurfaceFormat.Bgr565, DepthStencilFormat = DepthFormat.Depth24, MultiSampleCount = 4, IsFullScreen = false, PresentationInterval = PresentInterval.Two, RenderTargetUsage = RenderTargetUsage.PreserveContents, DisplayOrientation = DisplayOrientation.Portrait };
        var copy = p.Clone();
        p.BackBufferWidth = 1; p.IsFullScreen = true;
        Check.That(copy.Bounds == new Rectangle(0, 0, 640, 480) && copy is { BackBufferFormat: SurfaceFormat.Bgr565, DepthStencilFormat: DepthFormat.Depth24, MultiSampleCount: 4, IsFullScreen: false, PresentationInterval: PresentInterval.Two, RenderTargetUsage: RenderTargetUsage.PreserveContents, DisplayOrientation: DisplayOrientation.Portrait } && copy.DeviceWindowHandle == IntPtr.Zero, "a copy keeps its own");
    }
}
