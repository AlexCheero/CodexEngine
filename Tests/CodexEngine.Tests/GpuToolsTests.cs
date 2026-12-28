using System.Reflection;
using CodexEngine.Commands;
using CodexEngine.Diagnostics;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Streaming;
using CodexEngine.Typography;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using PngImage = CodexEngine.Runtime.PngImage;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>What is drawn over a frame or measures it: debug lines, words, the console, recorded frames, timers; and textures and films on their way in.</summary>
static class GpuToolsTests
{
    /// <summary>A private helper of another test class (the smallest font and film there are).</summary>
    static byte[] Made(Type tests, string name, params object[] with) => (byte[]) tests.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, with);

    static Color[] Drawn(int width, int height, Action act)
    {
        using var target = GpuLab.Target(width, height);
        GpuLab.Current.SetRenderTarget(target);
        GpuLab.Current.Clear(Color.Black);
        act();
        return GpuLab.Pixels(target);
    }

    static int Lit(IEnumerable<Color> pixels) => pixels.Count(p => p.Light() > .2f);

    // ---------------------------------------------------------------- lines and words
    [Test(Gpu = true)]
    public static void DebugLinesAreHiddenUnlessTheyLieOnTop()
    {
        var gpu = GpuLab.Device;
        using var debug = new DebugDraw(gpu);
        var shapes = new DebugShapes();
        var view = Matrix.CreateLookAt(new(0, 0, 5), Vector3.Zero, Vector3.Up);
        var projection = Matrix.CreateOrthographic(4, 4, .1f, 10);
        // A wall over the left half, before the lines.
        void Wall() { GpuLab.DrawFlat(GpuLab.Quad(-1, -1, 0, 1, .1f, Color.Blue)); }
        Color[] Draw(bool tested = true, float seconds = 1) => Drawn(64, 64, () => { gpu.DepthStencilState = DepthStencilState.Default; gpu.RasterizerState = RasterizerState.CullNone; Wall(); debug.Draw(shapes, view, projection, seconds, tested); });
        // (between two rows of pixels a line is drawn in one of them)
        bool Row(Color[] p, float x, float y, Color c)
        {
            int px = (int) ((x + 2) * 16), py = (int) ((2 - y) * 16);
            for (int d = -1; d <= 1; d++) if (Math.Abs(p[(py + d) * 64 + px].R - c.R) < 30 && Math.Abs(p[(py + d) * 64 + px].G - c.G) < 30 && Math.Abs(p[(py + d) * 64 + px].B - c.B) < 30) return true;
            return false;
        }
        shapes.AddLine(new(-1.9f, 1, 0), new(1.9f, 1, 0), new(255, 0, 0));
        shapes.AddLine(new(-1.9f, -1, 0), new(1.9f, -1, 0), new(0, 255, 0), onTop: true);
        shapes.AddLine(new(-1.9f, 0, 0), new(1.9f, 0, 0), new(255, 255, 255), seconds: 1.5f);
        var picture = Draw();
        Check.That(Row(picture, 1, 1, Color.Red) && !Row(picture, -1, 1, Color.Red), "behind the wall it is not seen");
        Check.That(Row(picture, 1, -1, Color.Lime) && Row(picture, -1, -1, Color.Lime), "on top it is");
        picture = Draw();
        Check.That(!Row(picture, 1, 1, Color.Red) && Row(picture, 1, 0, Color.White), "one frame, or as long as it says");
        Draw();
        Check.That(shapes.Lines.Length == 0 && Lit(Draw().Where((_, i) => i % 64 > 32)) == 0, "then all are gone");
        shapes.AddLine(new(-1.9f, 1, 0), new(1.9f, 1, 0), new(255, 0, 0));
        Check.That(Row(Draw(tested: false), -1, 1, Color.Red), "where there is no depth all lie on top");
        for (int i = 0; i < 3000; i++) shapes.AddLine(new(-1.9f, 1, 0), new(1.9f, 1, 0), new(255, 0, 0));
        Check.That(Row(Draw(), 1, 1, Color.Red), "more than there was room for");
        shapes.AddText(new(1, 0, 0), "WWW", new(255, 255, 0));
        shapes.AddText(new(0, 0, 50), "behind", new(255, 255, 0));
        picture = Draw();
        Check.That(picture.Count(p => p.R > 150 && p.G > 150 && p.B < 60) > 20, "words at a place");
    }

    [Test(Gpu = true)]
    public static void TheGridFontStepsEvenly()
    {
        var gpu = GpuLab.Device;
        using var font = new GridFont(gpu);
        using var batch = new SpriteBatch(gpu);
        float end = 0;
        int Ink(string text, int from, int to, bool shadow = false)
        {
            var p = Drawn(96, 32, () => { batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied); end = font.Draw(batch, text, 0, 4, 19, Color.White, shadow); batch.End(); });
            return Lit(p.Where((_, i) => i % 96 >= from && i % 96 < to));
        }
        Check.That(Ink("HH", 0, 9) > 10 && Ink("HH", 9, 18) > 10 && Ink("HH", 21, 96) == 0, "two letters, 9 pixels each");
        Check.That(end == 18 && font.Width("HH", 19) == 18 && font.Width(4, 38) == 72, $"and the pen after them: {end}");
        Check.That(Ink(" \u00e9\u0001", 0, 96) == 0 && end == 27, "what the face lacks leaves its place empty");
    }

    [Test(Gpu = true)]
    public static void TextIsWrappedAndAligned()
    {
        var gpu = GpuLab.Device;
        // (a font with one letter: A, 8 pixels square at this size, 9.6 wide with its room)
        using var font = new TextFont(gpu, [new TrueTypeFont(Made(typeof(TypographyTests), "SquareFont"))], 16);
        using var batch = new SpriteBatch(gpu);
        var one = font.Measure("A"); var three = font.Measure("AAA");
        Check.That(one.X is > 9 and < 11 && MathF.Abs(three.X - one.X * 3) < 1 && one.Y == font.LineHeight, $"{one}, {three}");
        Check.That(font.Measure("A\nA").Y == font.LineHeight * 2 && font.Measure("A\n").Y == font.LineHeight * 2 && font.Measure("") == Vector2.Zero, "lines");
        Check.That(font.Measure("A A A", 25).Y > font.LineHeight && font.Measure("A A A", 25).X <= 25, "wrapped");
        (int Left, int Right, int Top, int Bottom, int Ink) Box(TextAlign align, float scale = 1, string text = "A", Color? color = null)
        {
            var p = Drawn(64, 48, () => { batch.Begin(); font.Draw(batch, text, new(0, 0), color ?? Color.White, 64, align, scale); batch.End(); });
            var at = Enumerable.Range(0, p.Length).Where(i => p[i].R > 100).ToArray();
            return at.Length == 0 ? default : (at.Min(i => i % 64), at.Max(i => i % 64), at.Min(i => i / 64), at.Max(i => i / 64), at.Length);
        }
        var start = Box(TextAlign.Start); var centre = Box(TextAlign.Center); var end = Box(TextAlign.End);
        Check.That(start.Left < 2 && start.Right - start.Left == 7 && start.Ink is > 30 and < 64, $"a square with a hole: {start}");
        Check.That(centre.Left is > 25 and < 30 && end.Right is > 58 and < 64 && centre.Top == start.Top, $"{centre}, {end}");
        var big = Box(TextAlign.Start, 2);
        Check.That(big.Right - big.Left is >= 14 and <= 17, $"twice the size: {big}");
        Check.That(Box(TextAlign.Start, 1, "A\nA").Bottom - start.Bottom == font.LineHeight, "the second line under the first");
        Check.That(Box(TextAlign.Start, color: Color.Transparent).Ink == 0, "its colour");
        using var outlined = new TextFont(gpu, [new TrueTypeFont(Made(typeof(TypographyTests), "SquareFont"))], 16, outline: 2);
        var ringed = Drawn(32, 32, () => { gpu.Clear(Color.Red); batch.Begin(); outlined.Draw(batch, "A", new(8, 4), Color.White); batch.End(); });
        Check.That(ringed.Any(c => c.R < 40) && ringed.Any(c => c.G > 200), "white in a black border");
    }

    [Test(Gpu = true)]
    public static void TheConsoleOpensTypesAndShows()
    {
        var gpu = GpuLab.Device;
        var session = new ConsoleSession(new ConsoleCommands(), "hello");
        using var view = new ConsoleView(gpu, session);
        var none = new KeyboardState();
        static KeyboardState Key(Keys k) => new(k);
        Color[] Draw() => Drawn(160, 120, () => { gpu.Clear(Color.Blue); view.Draw(.9f); });
        Check.That(Draw().All(c => c == Color.Blue) && !view.Update(none, none), "shut");
        Check.That(view.Update(Key(Keys.F10), none) && view.Open && view.Update(Key(Keys.F10), Key(Keys.F10)) && view.Open, "a key opens it, held it stays");
        var open = Draw();
        Check.That(open[5 * 160 + 155].B < 90 && open[100 * 160 + 80] == Color.Blue && Lit(open.Take(160 * 54).Where(c => c.R > 120)) > 20, "over the upper part, with its greeting");
        session.Type('a'); session.Type('b');
        int ink = Lit(Draw().Where(c => c.R > 120));
        Check.That(ink > Lit(open.Where(c => c.R > 120)), "what is typed");
        view.Update(Key(Keys.Enter), none);
        Check.That(session.Line == "" && session.Output.Count > 1, "said");
        for (int i = 0; i < 40; i++) session.Say(new string('x', 200));
        view.Update(Key(Keys.PageUp), none);
        Check.That(session.Scroll == 8 && Lit(Draw().Where(c => c.R > 120)) > 200, "long lines wrap, and it scrolls");
        view.Update(Key(Keys.PageDown), none); view.Update(Key(Keys.Up), none); view.Update(Key(Keys.Down), none); view.Update(Key(Keys.Tab), none);
        Check.That(session.Scroll == 0, "and back");
        Check.That(view.Update(Key(Keys.Escape), none) && !view.Open, "shut again");
        // The mouse: the wheel, the line pointed at, a double click.
        int ran = 0;
        session.Commands.Add("go", "go", "goes", (_, o) => o.Add("went " + ++ran));
        static MouseState At(int y, int wheel = 0, bool left = false) => new(20, y, wheel, left ? ButtonState.Pressed : ButtonState.Released, default, default, default, default);
        view.Update(none, none, At(30, 600));
        Check.That(view.ForGame(At(30, 600, true)).ScrollWheelValue == 600 && view.ForGame(At(30, 600, true)).LeftButton == ButtonState.Pressed, "shut, the mouse is the game's");
        view.Update(Key(Keys.F10), none, At(30, 600));
        view.Update(none, none, At(30, 720)); Check.That(session.Scroll == 3 && view.ForGame(At(30, 720, true)) is { ScrollWheelValue: 600, LeftButton: ButtonState.Released }, "a notch up, not for the game");
        view.Update(none, none, At(30, 680)); Check.That(session.Scroll == 2, "a finer wheel");
        view.Update(none, none, At(30, 600)); Check.That(session.Scroll == 0, "and down");
        view.Update(none, none, At(30, 600000)); Draw();
        int oldest = session.Scroll; view.Update(none, none, At(30, 700000)); Check.That(session.Scroll == oldest && oldest > session.Output.Count, "to the oldest row, however the lines wrap");
        session.Run("clear"); session.Run("help go"); view.Update(none, none, At(30, 0)); Draw();
        // (the newest line is right over the one typed)
        int y = Enumerable.Range(0, 50).Last(v => { view.Update(none, none, At(v)); return Draw()[v * 160 + 159].R > 40; });
        void Press() { view.Update(none, none, At(y, 0, true)); view.Update(none, none, At(y)); }
        Press(); Check.That(ran == 0, "one click is none");
        Press(); Check.That(ran == 1 && session.Output[^1] == "went 1", "two run it");
        session.Run("clear"); session.Run("help go"); Draw(); view.DoubleClick = -1; Press(); Press(); Check.That(ran == 1, "not two far apart");
        view.Update(none, none, At(y, 0, true)); view.Update(Key(Keys.Escape), none, At(y, 0, true));
        view.Update(none, none, At(y, 0, true)); Check.That(!view.Open && view.ForGame(At(y, 0, true)).LeftButton == ButtonState.Released, "a button pressed there is its own till it is let go");
        view.Update(none, none, At(y)); Check.That(view.ForGame(At(y, 0, true)).LeftButton == ButtonState.Pressed, "then the game's");
        bool on = false; int asked = 0;
        view.Readouts.Add(new(() => on, () => { asked++; return "FPS"; }, Color.Yellow, Mark: true));
        Check.That(Draw().All(c => c == Color.Blue) && asked == 0, "a readout that is off");
        on = true;
        for (int i = 0; i < 10; i++) Draw();
        var read = Draw();
        Check.That(asked == 1 && read.Count(c => c.R > 180 && c.G > 180 && c.B < 100) > 15 && new[] { 58, 59, 60 }.Any(y => read[y * 160 + 80].R > 150), $"on: asked {asked} times in 11 frames, a cross in the middle");
    }

    // ---------------------------------------------------------------- measuring and recording
    [Test(Gpu = true)]
    public static void AFrameIsRecordedAsItIsShown() => GpuSceneExtrasTests.InFolder(folder =>
    {
        var gpu = GpuLab.Device;
        int w = gpu.PresentationParameters.BackBufferWidth, h = gpu.PresentationParameters.BackBufferHeight;
        using (var recorder = new FrameRecorder(2))
            for (int i = 0; i < 6; i++)
            {
                gpu.Clear(new Color(i * 40, 0, 255 - i * 40));
                GpuLab.DrawFlat(GpuLab.Quad(-1, 0, 0, 1, .5f, Color.White));
                recorder.Capture(gpu, Path.Combine(folder, i + ".png"));
            }
        for (int i = 0; i < 6; i++)
        {
            var image = PngImage.Load(Path.Combine(folder, i + ".png"));
            Check.That(image.Width == w && image.Height == h && image.Channels == 3, "its size");
            int last = image.Data.Length - 3;
            Check.That(image.Data[0] == 255 && image.Data[1] == 255 && image.Data[last] == i * 40 && image.Data[last + 2] == 255 - i * 40, $"frame {i}, the right way up");
        }
    });

    [Test(Gpu = true)]
    public static void TimersReportWhatWasDrawn()
    {
        var gpu = GpuLab.Device;
        var sections = new SectionClock("a", "b");
        using var clock = new GpuClock(sections, warm: 2, count: 3);
        Check.That(sections.On, "the sections run");
        for (int i = 0; i < 5; i++) { Check.That(!clock.Done, $"not after {i}"); clock.Before(gpu); GpuLab.DrawQuad(Color.Red); clock.After(1, gpu); }
        Check.That(clock.Done, "two to warm up, three counted");
        using var passes = new GpuPassTimes(gpu);
        void Frames(int n) { for (int i = 0; i < n; i++) { passes.Begin("quad"); passes.Begin("inner"); GpuLab.DrawQuad(Color.Red); passes.End(); passes.End(); GpuLab.Pixels(Texel); passes.Frame(); } }
        var report = new ProfileReport();
        Frames(4); passes.Report(report, 4);
        Check.That(report.Spans.Count == 0, "off, nothing");
        passes.Switch(true); Frames(4); passes.Report(report, 4);
        if (!GpuTimer.IsSupported(gpu)) { GpuLab.Skip("GPU timestamps"); return; }
        Check.That(report.Spans.Select(s => s.Name).Order().SequenceEqual(["inner", "quad"]) && report.Spans.All(s => s.Of == "GPU" && s.Ms >= 0), "each by its name");
        report.Spans.Clear(); passes.Report(report, 4);
        Check.That(report.Spans.Count == 0, "what was told is not told again");
        passes.End();
    }
    static Texture2D texel;
    static Texture2D Texel => texel ??= GpuLab.Solid(Color.White);

    // ---------------------------------------------------------------- on their way in
    [Test(Gpu = true)]
    public static void ALargeTextureComesInPieces()
    {
        var gpu = GpuLab.Device;
        const int size = 1024;
        var pixels = new byte[size * size * 4];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte) (i * 7 + i / 4096);
        var prepared = TexturePreparation.Build(pixels, size, size, TextureUse.Data);
        var budget = new UploadBudget { FrameBytes = 1 << 20, FrameMilliseconds = 1e6 };
        var upload = new TextureUpload(prepared, int.MaxValue);
        Texture2D whole = null;
        int frames = 0;
        while (whole == null) { budget.BeginFrame(); whole = upload.Step(gpu, budget); frames++; Check.That(frames < 20, "it ends"); }
        Check.That(frames is >= 5 and <= 7, $"5.3 MB at a megabyte a frame: {frames} frames");
        var back = new byte[pixels.Length];
        whole.GetData(back);
        Check.That(back.SequenceEqual(prepared.Levels[0]), "every row in its place");
        var last = new byte[4]; whole.GetData(10, null, last, 0, 4);
        Check.That(last.SequenceEqual(prepared.Levels[10]), "to the last level");
        whole.Dispose();
        budget.Lift();
        using var small = new TextureUpload(prepared, 256).Step(gpu, budget);
        Check.That(small.Width == 256 && small.LevelCount == 9, "no larger than asked");
        budget.BeginFrame();
        var dropped = new TextureUpload(prepared, int.MaxValue);
        Check.That(dropped.Step(gpu, budget) == null, "under way");
        dropped.Drop(); dropped.Drop();
    }

    [Test(Gpu = true)]
    public static void AnImageIsLoadedThroughItsCache() => GpuSceneExtrasTests.InFolder(folder =>
    {
        var gpu = GpuLab.Device;
        string source = Path.Combine(folder, "a.png"), cache = Path.Combine(folder, "cache");
        GpuSceneExtrasTests.Png(source, 16, 16, (x, y) => new Color(x * 16, y * 16, 40));
        Vector4 Seen(Texture2D t)
        {
            using var batch = new SpriteBatch(gpu);
            return Drawn(16, 16, () => { batch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, null, null); batch.Draw(t, new Rectangle(0, 0, 16, 16), Color.White); batch.End(); })[5 * 16 + 11].ToVector4();
        }
        using var first = TexturePreparation.Load(gpu, source, TextureUse.Colour, cache);
        using var second = TexturePreparation.Load(gpu, source, TextureUse.Colour, cache);
        Check.That(first.Format == SurfaceFormat.Bc7EXT && second.Width == 16 && second.LevelCount == 5 && Directory.GetFiles(cache).Length == 1, "made, then read");
        var expected = new Vector4(176, 80, 40, 255) / 255;
        Check.That(Vector4.Distance(Seen(first), expected) < .05f && Seen(first) == Seen(second), $"the picture through BC7: {Seen(first)}, expected {expected}");
        using var small = TexturePreparation.Load(gpu, source, TextureUse.Colour, cache, 4);
        Check.That(small.Width == 4 && small.LevelCount == 3, "without its larger levels");
        string file = Directory.GetFiles(cache)[0];
        File.WriteAllBytes(file, File.ReadAllBytes(file)[..60]);
        using var again = TexturePreparation.Load(gpu, source, TextureUse.Colour, cache);
        Check.That(Seen(again) == Seen(first), "a broken file is made anew");
        using var plain = TexturePreparation.Load(gpu, source, TextureUse.Data, null);
        Check.That(plain.Format == SurfaceFormat.Color, "numbers without a cache");
    });

    [Test(Gpu = true)]
    public static void AFilmShowsItsPicturesInTurn()
    {
        var gpu = GpuLab.Device;
        using var film = new VideoPlayer(gpu, new MemoryStream(Made(typeof(VideoTests), "Film", 20, false)));
        Check.That(film.Width == 32 && film.Height == 16 && !film.HasSound && !film.Ready && film.Fit(new(0, 0, 100, 100)) == new Rectangle(0, 25, 100, 50), "its size and place");
        bool Next(float dt)
        {
            // (the decoder is on a thread of its own: it is waited for, not timed)
            for (int i = 0; i < 5000; i++) { if (film.Update(dt)) return true; if (film.Ended) return false; Thread.Sleep(1); dt = 1e-4f; }
            throw new TestFailure("no picture came");
        }
        film.Play();
        Check.That(Next(0) && film.Ready && film.Position == 0, "the first at once");
        int first = GpuLab.Pixels(film.Texture)[40].G;
        var all = GpuLab.Pixels(film.Texture);
        Check.That(all.All(c => Math.Abs(c.R - first) <= 1 && Math.Abs(c.G - c.B) <= 1 && c.A == 255), "grey all over");
        int shown = 1; double before = 0;
        float step = (float) film.Duration / 20;
        while (Next(step)) { Check.That(film.Position > before, "onward"); before = film.Position; shown++; Check.That(shown <= 20, "no more than there are"); }
        Check.That(film.Ended && !film.Playing && film.Failed == null && before > film.Duration * .85, $"to its end: {shown} shown, the last at {before:F2} of {film.Duration:F2}");
        Check.That(GpuLab.Pixels(film.Texture)[40].G > first + 5, "the last group is brighter");
        film.Seek(0);
        Check.That(Next(0) && Math.Abs(GpuLab.Pixels(film.Texture)[40].G - first) <= 1, "back at the first");
    }

    // ---------------------------------------------------------------- many in one call
    [Test(Gpu = true)]
    public static void DrawsOfManyTexturesGoAsOne()
    {
        var gpu = GpuLab.Device;
        if (GpuLabShader.Parts is not { } effect) return;
        var merged = new MergedDraws(gpu, effect, 3);
        if (!merged.Supported) { GpuLab.Skip("no texture table: no merged draws"); return; }
        using var stock = new Effect(gpu, File.ReadAllBytes(Path.Combine(GpuScene.Content, "Surface.cfx")));
        Check.That(!new MergedDraws(gpu, stock, 3).Supported && new MergedDraws(gpu, stock, 3).PackOf(new()) == (0, 0), "an effect without such techniques cannot");
        using var red = GpuLab.Solid(Color.Red); using var green = GpuLab.Solid(new Color((byte) 0, (byte) 255, (byte) 0, (byte) 100)); using var blue = GpuLab.Solid(Color.Blue);
        // Four squares side by side, a draw each.
        VertexPositionColorTexture P(float x, float y) => new(new(x, y, .5f), Color.White, new(.5f, .5f));
        using var vertices = new VertexBuffer(gpu, VertexPositionColorTexture.VertexDeclaration, 16, BufferUsage.None);
        vertices.SetData(Enumerable.Range(0, 4).SelectMany(i => { float x = i * .5f - 1; return new[] { P(x, 1), P(x + .5f, 1), P(x + .5f, -1), P(x, -1) }; }).ToArray());
        using var indices = new IndexBuffer(gpu, IndexElementSize.SixteenBits, 6, BufferUsage.None);
        indices.SetData(new short[] { 0, 1, 2, 0, 2, 3 });
        StorageBuffer arguments = null, materials = null;
        try
        {
            MergedDraws.Fit(gpu, ref arguments, 4 * GraphicsDevice.IndexedIndirectStride, true); MergedDraws.Fit(gpu, ref materials, 64, false);
            var kept = arguments;
            MergedDraws.Fit(gpu, ref arguments, 100, true);
            Check.That(ReferenceEquals(kept, arguments) && materials.SizeInBytes >= 64, "kept while it is large enough");
            arguments.SetData<MergedDraws.Command>([.. Enumerable.Range(0, 4).Select(i => new MergedDraws.Command { Indices = 6, Instances = 1, VertexOffset = i * 4 })]);
            materials.SetData<MergedDraws.Material>([new() { Texture = merged.PlaceOf(red) }, new() { Texture = merged.PlaceOf(green), Cutoff = .5f }, new() { Texture = merged.PlaceOf(green), Cutoff = .3f }, new() { Texture = merged.PlaceOf(blue) }]);
            Color[] Draw(int first, int count) => [.. Drawn(16, 4, () =>
            {
                gpu.RasterizerState = RasterizerState.CullNone; gpu.DepthStencilState = DepthStencilState.None; gpu.BlendState = BlendState.Opaque;
                gpu.SetVertexBuffer(vertices); gpu.Indices = indices;
                merged.Draw(effect, merged.Of(effect.Techniques["Cards"]), arguments, materials, first, count);
            }).Skip(16).Take(16).Where((_, i) => i % 4 == 2).Select(c => new Color((int) c.R, c.G, c.B))];
            Check.That(Draw(0, 4).SequenceEqual([Color.Red, Color.Black, Color.Lime, Color.Blue]), $"each its texture and cutoff: {string.Join(" ", Draw(0, 4))}");
            Check.That(Draw(2, 2).SequenceEqual([Color.Black, Color.Black, Color.Lime, Color.Blue]), "a run from the middle has its own materials");
            using var relief = GpuLab.Solid(Color.White, 8);
            var (maps, numbers) = merged.PackOf(new MaterialMaps { Relief = relief, Metalness = 1 });
            Check.That(maps == merged.PlaceOf(relief) + 1 && numbers >> 24 == 3 && merged.PackOf(null) == (0, 0), "material maps by their places");
        }
        finally { arguments?.Dispose(); materials?.Dispose(); }
    }

    [Test(Gpu = true)]
    public static void AChangedAssetIsDrawnAnew() => GpuSceneExtrasTests.InFolder(folder =>
    {
        void Picture(int size, Color c) { using var file = File.Create(Path.Combine(folder, "p.btex")); TexturePreparation.Build([.. Enumerable.Repeat(new[] { c.R, c.G, c.B, c.A }, size * size).SelectMany(x => x)], size, size, TextureUse.Colour).Write(file); }
        Picture(8, Color.Red);
        var gpu = GpuLab.Device;
        using var frame = new FrameContext(gpu, GpuScene.Content, folder);
        int made = 0;
        frame.Library = new MeshLibrary(_ => { made++; return frame.Meshes.CreateBatch([(GpuScene.Shape([([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], Vector3.UnitZ)], uint.MaxValue, "p"), Matrix.Identity)]); });
        Color Seen()
        {
            frame.Library.TryGet("card.brm", out var batch, out _);
            return Drawn(8, 8, () => { frame.Meshes.Camera(Matrix.Identity, Matrix.CreateOrthographic(2, 2, -1, 1), Vector3.UnitZ); frame.Meshes.Draw(batch, Matrix.Identity, frame.Meshes.Material.Techniques["StaticYard"]); })[36];
        }
        Check.That(Seen() is { R: > 40, B: 0 } && Seen().R > 40 && made == 1, $"red, made once: {Seen()}");
        Picture(8, Color.Blue);
        Check.That(AssetReload.Apply(frame, "p.btex") && Seen() is { R: 0, B: > 40 } && made == 1, "into the same texture");
        Picture(16, Color.Lime);
        Check.That(AssetReload.Apply(frame, "p.btex") && Seen() is { G: > 40, B: 0 } && made == 2, "of another size: the mesh is made again");
        Check.That(AssetReload.Apply(frame, "card.brm") && Seen().G > 40 && made == 3, "a mesh");
        Check.That(!AssetReload.Apply(frame, "sound.ogg"), "not the frame's");
        Check.That(AssetReload.Apply(frame, "") && Seen().G > 40 && made == 4, "everything");
    });

    [Test(Gpu = true)]
    public static void ACellsGroundIsDrawnByBlocks()
    {
        var gpu = GpuLab.Device;
        const int quads = 4;
        var ground = new CellGround(quads, 2);
        var weights = new byte[(quads + 1) * (quads + 1) * 4];
        using var view = new CellGroundView(gpu, ground);
        using var mesh = new CellGroundMesh(ground, new(0, 0), 1, new float[(quads + 1) * (quads + 1)], weights, 1, true);
        mesh.Upload(gpu);
        Check.That(mesh.Lowest <= 0 && mesh.Highest >= 0, "its heights");
        using var effect = new BasicEffect(gpu) { DiffuseColor = Vector3.One, World = Matrix.Identity, View = Matrix.CreateLookAt(new(2, 5, 2), new(2, 0, 2), -Vector3.UnitZ), Projection = Matrix.CreateOrthographic(4, 4, .1f, 20) };
        // Seen from above: x to the right, z down.
        string Draw(Action act)
        {
            var p = Drawn(16, 16, () => { gpu.RasterizerState = RasterizerState.CullNone; act(); });
            return string.Concat(new[] { (4, 4), (12, 4), (4, 12), (12, 12) }.Select(a => p[a.Item2 * 16 + a.Item1].R > 128 ? '#' : '.'));
        }
        var pass = effect.CurrentTechnique.Passes[0];
        Check.That(Draw(() => view.Draw(mesh, pass)) == "####", "whole");
        Check.That(Draw(() => view.DrawBlocks(mesh, 1, 1, pass)) == ".#.." && Draw(() => view.DrawBlocks(mesh, 2, 2, pass)) == "..##", "by blocks, z * across + x");
    }
}
