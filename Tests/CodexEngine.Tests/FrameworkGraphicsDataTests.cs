using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>What the graphics API keeps in memory only: vertex layouts, viewports, state objects, block decoding, profiles.</summary>
static class FrameworkGraphicsDataTests
{
    static readonly Assembly framework = typeof(Vector3).Assembly;
    static Type Hidden(string name) => framework.GetType("Microsoft.Xna.Framework.Graphics." + name, true);

    static Exception Thrown(Action call)
    {
        try { call(); return null; }
        catch (TargetInvocationException e) { return e.InnerException; }
        catch (Exception e) { return e; }
    }

    // ---------------------------------------------------------------- vertices
    struct NoDeclaration : IVertexType { public float X; public readonly VertexDeclaration VertexDeclaration => null; }
    struct WrongStride : IVertexType { public float X; public readonly VertexDeclaration VertexDeclaration => new(8, new VertexElement(0, VertexElementFormat.Single, VertexElementUsage.Position, 0)); }

    [Test]
    public static void AVertexDeclarationWorksOutItsStride()
    {
        var sizes = new Dictionary<VertexElementFormat, int>
        {
            [VertexElementFormat.Single] = 4, [VertexElementFormat.Vector2] = 8, [VertexElementFormat.Vector3] = 12, [VertexElementFormat.Vector4] = 16,
            [VertexElementFormat.Color] = 4, [VertexElementFormat.Byte4] = 4, [VertexElementFormat.Short2] = 4, [VertexElementFormat.Short4] = 8,
            [VertexElementFormat.NormalizedShort2] = 4, [VertexElementFormat.NormalizedShort4] = 8, [VertexElementFormat.HalfVector2] = 4, [VertexElementFormat.HalfVector4] = 8,
        };
        foreach (var format in Enum.GetValues<VertexElementFormat>())
        {
            using var one = new VertexDeclaration(new VertexElement(4, format, VertexElementUsage.Position, 0));
            Check.That(one.VertexStride == 4 + sizes[format], $"{format} takes {sizes[format]} bytes");
        }
        using var unordered = new VertexDeclaration(new VertexElement(12, VertexElementFormat.Color, VertexElementUsage.Color, 0), new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0));
        Check.That(unordered.VertexStride == 16, "the end of the last one, whichever is listed last");
        using var told = new VertexDeclaration(32, new VertexElement(0, VertexElementFormat.Color, VertexElementUsage.Color, 0));
        Check.That(told.VertexStride == 32, "or what it is told");
        var elements = unordered.GetVertexElements();
        elements[0].Offset = 99;
        Check.That(unordered.GetVertexElements()[0].Offset == 12, "what it hands out is a copy");
        Check.That(Thrown(() => new VertexDeclaration(4)) is ArgumentNullException && Thrown(() => new VertexDeclaration(4, null)) is ArgumentNullException, "a vertex has something in it");
        // The refused ones are still finalized: that must not take the process down.
        GC.Collect(); GC.WaitForPendingFinalizers();
    }

    [Test]
    public static void VertexElementsCompare()
    {
        var a = new VertexElement(4, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 1);
        Check.That(a == new VertexElement(4, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 1) && a.Equals((object)a) && a.GetHashCode() == new VertexElement(4, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 1).GetHashCode(), "equal");
        foreach (var b in new[] { new VertexElement(8, a.VertexElementFormat, a.VertexElementUsage, 1), new VertexElement(4, VertexElementFormat.Vector3, a.VertexElementUsage, 1), new VertexElement(4, a.VertexElementFormat, VertexElementUsage.Normal, 1), new VertexElement(4, a.VertexElementFormat, a.VertexElementUsage, 0) })
            Check.That(a != b && !a.Equals(b), $"{a} is not {b}");
        Check.That(!a.Equals("a") && a.ToString().Contains("TextureCoordinate"), "as text");
    }

    static void Vertex<T>(int stride, params VertexElementUsage[] usages) where T : struct, IVertexType
    {
        var declaration = default(T).VertexDeclaration;
        Check.That(declaration.VertexStride == stride && Marshal.SizeOf<T>() == stride, $"{typeof(T).Name} is {stride} bytes");
        var elements = declaration.GetVertexElements();
        Check.That(elements.Select(e => e.VertexElementUsage).SequenceEqual(usages), $"{typeof(T).Name} has its parts");
        var fields = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance);
        foreach (var (field, element) in fields.Zip(elements)) Check.That((int)Marshal.OffsetOf<T>(field.Name) == element.Offset, $"{typeof(T).Name}.{field.Name} lies where it is declared");
        // Each field counts for equality.
        var samples = new MathSamples(101);
        object Sample(Type t) => t == typeof(Color) ? new Color(samples.V4(1)) : samples.Of(t);
        object a = default(T);
        foreach (var f in fields) f.SetValue(a, Sample(f.FieldType));
        object same = (T)a;
        bool Op(string name, object x, object y) => (bool)typeof(T).GetMethod(name).Invoke(null, [x, y]);
        Check.That(a.Equals(same) && Op("op_Equality", a, same) && !Op("op_Inequality", a, same) && a.GetHashCode() == same.GetHashCode() && a.ToString() == same.ToString() && !a.Equals("a"), $"{typeof(T).Name} equals its copy");
        foreach (var f in fields)
        {
            object other = (T)a;
            f.SetValue(other, Sample(f.FieldType));
            Check.That(!a.Equals(other) && Op("op_Inequality", a, other), $"{typeof(T).Name}.{f.Name} counts");
        }
        var constructor = typeof(T).GetConstructors().Single();
        Check.That(constructor.Invoke([.. fields.Select(f => f.GetValue(a))]).Equals(a), $"{typeof(T).Name}'s constructor sets them in order");
        // Bound without its declaration, by its type.
        var cached = Hidden("VertexDeclarationCache`1").MakeGenericType(typeof(T)).GetProperty("VertexDeclaration", BindingFlags.Static | BindingFlags.Public);
        Check.That(ReferenceEquals(cached.GetValue(null), declaration) && ReferenceEquals(cached.GetValue(null), declaration), "the type's declaration is found and kept");
    }

    [Test]
    public static void TheStockVerticesAreLaidOutAsDeclared()
    {
        Vertex<VertexPositionColor>(16, VertexElementUsage.Position, VertexElementUsage.Color);
        Vertex<VertexPositionTexture>(20, VertexElementUsage.Position, VertexElementUsage.TextureCoordinate);
        Vertex<VertexPositionColorTexture>(24, VertexElementUsage.Position, VertexElementUsage.Color, VertexElementUsage.TextureCoordinate);
        Vertex<VertexPositionNormalTexture>(32, VertexElementUsage.Position, VertexElementUsage.Normal, VertexElementUsage.TextureCoordinate);
    }

    [Test]
    public static void AVertexTypeWithoutAFittingDeclarationIsRefused()
    {
        var from = typeof(VertexDeclaration).GetMethod("FromType", BindingFlags.Static | BindingFlags.NonPublic);
        Exception Of(Type type) => Thrown(() => from.Invoke(null, [type]));
        Check.That(Of(null) is ArgumentNullException, "no type");
        Check.That(Of(typeof(string)) is ArgumentException, "a class");
        Check.That(Of(typeof(int)) is ArgumentException, "a struct that is no vertex");
        Check.That(Of(typeof(NoDeclaration)) is InvalidOperationException, "a vertex without a declaration");
        Check.That(Of(typeof(WrongStride)) is InvalidOperationException, "a vertex of another size than it says");
        Check.That(Of(typeof(VertexPositionColor)) is null, "a good one");
    }

    // ---------------------------------------------------------------- viewport
    [Test]
    public static void AViewportProjectsToPixelsAndBack()
    {
        var s = new MathSamples(102);
        for (int i = 0; i < 200; i++)
        {
            var port = new Viewport(s.Whole(0, 100), s.Whole(0, 100), s.Whole(200, 2000), s.Whole(200, 2000)) { MinDepth = .1f, MaxDepth = .9f };
            Matrix world = Matrix.CreateTranslation(s.V3(2)), view = Matrix.CreateLookAt(new Vector3(0, 0, 20), s.V3(1), Vector3.Up), projection = Matrix.CreatePerspectiveFieldOfView(1, port.AspectRatio, 1, 100);
            if (i % 5 == 0) projection = Matrix.CreateOrthographic(20, 20, 1, 100);
            var p = s.V3(4);
            var h = Vector4.Transform(p, world * view * projection);
            var pixel = port.Project(p, projection, view, world);
            Check.Near(pixel.X, port.X + (h.X / h.W + 1) / 2 * port.Width, .05f, "x");
            Check.Near(pixel.Y, port.Y + (1 - h.Y / h.W) / 2 * port.Height, .05f, "y, down");
            Check.Near(pixel.Z, .1f + h.Z / h.W * .8f, 1e-4f, "depth within its range");
            Check.That((port.Unproject(pixel, projection, view, world) - p).Length() < .05f, "and back");
        }
    }

    [Test]
    public static void AViewportsBoundsAndShape()
    {
        var port = new Viewport(new Rectangle(1, 2, 300, 100));
        Check.That(port.Bounds == new Rectangle(1, 2, 300, 100) && port.TitleSafeArea == port.Bounds && port.AspectRatio == 3 && port.MinDepth == 0 && port.MaxDepth == 1, "from a rectangle");
        port.Bounds = new Rectangle(5, 6, 7, 8);
        Check.That(port.X == 5 && port.Y == 6 && port.Width == 7 && port.Height == 8, "set by a rectangle");
        port.X = 1; port.Y = 2; port.Width = 3; port.Height = 0;
        Check.That(port.Bounds == new Rectangle(1, 2, 3, 0) && port.AspectRatio == 0, "one by one; no height, no shape");
        Check.That(port.ToString() == "{X:1 Y:2 Width:3 Height:0 MinDepth:0 MaxDepth:1}", "as text");
    }

    // ---------------------------------------------------------------- blocks
    static byte[] Decode(int kind, byte[] data, int width, int height) =>
        (byte[])Hidden("DxtUtil").GetMethod("DecompressDxt" + kind, BindingFlags.Static | BindingFlags.NonPublic, [typeof(byte[]), typeof(int), typeof(int)]).Invoke(null, [data, width, height]);

    static (int R, int G, int B) Wide(ushort c) => ((int)MathF.Round((c >> 11) * 255 / 31f), (int)MathF.Round((c >> 5 & 63) * 255 / 63f), (int)MathF.Round((c & 31) * 255 / 31f));

    /// <summary>The colour half of a block, as the format is described: two ends and what lies between them.</summary>
    static (int R, int G, int B, int A)[] Colours(byte[] block, int at, bool alwaysFour)
    {
        ushort a = BitConverter.ToUInt16(block, at), b = BitConverter.ToUInt16(block, at + 2);
        var (x, y) = (Wide(a), Wide(b));
        (int, int, int, int) Mix(int p, int q) => ((x.R * p + y.R * q) / (p + q), (x.G * p + y.G * q) / (p + q), (x.B * p + y.B * q) / (p + q), 255);
        (int, int, int, int)[] table = [Mix(1, 0), Mix(0, 1), a > b || alwaysFour ? Mix(2, 1) : Mix(1, 1), a > b || alwaysFour ? Mix(1, 2) : (0, 0, 0, 0)];
        uint picks = BitConverter.ToUInt32(block, at + 4);
        return [.. Enumerable.Range(0, 16).Select(i => table[picks >> 2 * i & 3])];
    }

    static int[] Alphas(int kind, byte[] block)
    {
        ulong bits = BitConverter.ToUInt64(block, 0);
        if (kind == 3) return [.. Enumerable.Range(0, 16).Select(i => (int)(bits >> 4 * i & 15) * 17)];
        int a = block[0], b = block[1];
        return [.. Enumerable.Range(0, 16).Select(i => (int)(bits >> 16 + 3 * i & 7) switch { 0 => a, 1 => b, var k when a > b => ((8 - k) * a + (k - 1) * b) / 7, 6 => 0, 7 => 255, var k => ((6 - k) * a + (k - 1) * b) / 5 })];
    }

    [Test]
    public static void CompressedBlocksDecode()
    {
        var random = new Random(103);
        foreach (int kind in new[] { 1, 3, 5 })
            foreach (var (width, height) in new[] { (4, 4), (8, 12), (5, 7), (1, 1), (16, 2) })
                for (int round = 0; round < 20; round++)
                {
                    int across = (width + 3) / 4, down = (height + 3) / 4, size = kind == 1 ? 8 : 16;
                    var data = new byte[across * down * size];
                    random.NextBytes(data);
                    var got = Decode(kind, data, width, height);
                    Check.That(got.Length == width * height * 4, "four bytes a pixel");
                    for (int y = 0; y < height; y++)
                        for (int x = 0; x < width; x++)
                        {
                            var block = data.AsSpan((y / 4 * across + x / 4) * size, size).ToArray();
                            int at = y % 4 * 4 + x % 4, to = (y * width + x) * 4;
                            var c = Colours(block, size - 8, kind != 1)[at];
                            if (kind != 1) c.A = Alphas(kind, block)[at];
                            // (five bits widen to eight within one step: decoders differ in how they round)
                            Check.That(Math.Abs(got[to] - c.R) <= 1 && Math.Abs(got[to + 1] - c.G) <= 1 && Math.Abs(got[to + 2] - c.B) <= 1 && got[to + 3] == c.A, $"DXT{kind} {width}x{height} pixel {x},{y}: {got[to]},{got[to + 1]},{got[to + 2]},{got[to + 3]}, not {c}");
                        }
                }
    }

    [Test]
    public static void BlocksMadeByHand()
    {
        // Pure red to pure blue; the four picks in the first row, the first colour below.
        byte[] four = [0x00, 0xF8, 0x1F, 0x00, 0b11100100, 0, 0, 0];
        var got = Decode(1, four, 4, 4);
        Check.That(got.Take(16).SequenceEqual(new byte[] { 255, 0, 0, 255, 0, 0, 255, 255, 170, 0, 85, 255, 85, 0, 170, 255 }), "four colours");
        // The ends the other way round: three colours and nothing.
        byte[] three = [0x1F, 0x00, 0x00, 0xF8, 0b11100100, 0, 0, 0];
        got = Decode(1, three, 4, 4);
        Check.That(got.Take(16).SequenceEqual(new byte[] { 0, 0, 255, 255, 255, 0, 0, 255, 127, 0, 127, 255, 0, 0, 0, 0 }), "three colours and a hole");
    }

    [Test]
    public static void ConsoleTexturesAreTurnedRound()
    {
        var util = Hidden("X360TexUtil");
        var data = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        byte[] Swap(string name, params object[] rest)
        {
            Type[] types = [typeof(byte[]), .. rest.Select(r => r.GetType())];
            return (byte[])util.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic, types).Invoke(null, [data, .. rest]);
        }
        Check.That(Swap("SwapColor").SequenceEqual(data.Chunk(4).SelectMany(c => c.Reverse())), "a colour's four bytes");
        var pairs = data.Chunk(2).SelectMany(c => c.Reverse()).ToArray();
        Check.That(Swap("SwapDxt1", 8, 16).SequenceEqual(pairs), "DXT1: every two bytes");
        Check.That(Swap("SwapDxt3", 8, 8).SequenceEqual(pairs) && Swap("SwapDxt5", 7, 5).SequenceEqual(pairs), "DXT3 and DXT5 too");
    }

    // ---------------------------------------------------------------- profiles, modes, states
    [Test]
    public static void ProfilesKnowTheirLimits()
    {
        var type = Hidden("ProfileCapabilities");
        var instance = type.GetMethod("GetInstance", BindingFlags.Static | BindingFlags.NonPublic);
        T Field<T>(object of, string name) => (T)type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(of);
        object reach = instance.Invoke(null, [GraphicsProfile.Reach]), hidef = instance.Invoke(null, [GraphicsProfile.HiDef]);
        Check.That(Field<GraphicsProfile>(reach, "Profile") == GraphicsProfile.Reach && Field<GraphicsProfile>(hidef, "Profile") == GraphicsProfile.HiDef, "each its own");
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
        {
            object low = field.GetValue(reach), high = field.GetValue(hidef);
            if (low is int a) Check.That(a <= (int)high, $"{field.Name}: the higher profile allows as much");
            if (low is bool b) Check.That(!b || (bool)high, $"{field.Name}: the higher profile has it too");
            if (low is List<SurfaceFormat> formats && field.Name.StartsWith("Valid")) Check.That(formats.All(((List<SurfaceFormat>)high).Contains), $"{field.Name}: the higher profile takes them all");
            if (low is List<VertexElementFormat> vertices) Check.That(vertices.All(((List<VertexElementFormat>)high).Contains), "vertex formats too");
        }
        Check.That(Thrown(() => instance.Invoke(null, [(GraphicsProfile)9])) is ArgumentOutOfRangeException, "there is no third");
        var refuse = type.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic).Where(m => m.Name == "ThrowNotSupportedException").OrderBy(m => m.GetParameters().Length).ToArray();
        Check.That(Thrown(() => refuse[0].Invoke(reach, ["no"])) is NotSupportedException { Message: "no" }, "refused");
        Check.That(Thrown(() => refuse[1].Invoke(reach, ["{0} has no {1}", "x"])) is NotSupportedException { Message: "Reach has no x" }, "naming the profile");
        Check.That(Thrown(() => refuse[2].Invoke(hidef, ["{0} {1} {2}", 1, 2])) is NotSupportedException { Message: "HiDef 1 2" }, "and two things");
    }

    [Test]
    public static void DisplayModesAreFoundByFormat()
    {
        DisplayMode Mode(int w, int h, SurfaceFormat f) => (DisplayMode)Activator.CreateInstance(typeof(DisplayMode), BindingFlags.Instance | BindingFlags.NonPublic, null, [w, h, f], null);
        List<DisplayMode> all = [Mode(1920, 1080, SurfaceFormat.Color), Mode(640, 480, SurfaceFormat.Bgr565), Mode(800, 0, SurfaceFormat.Color)];
        var modes = (DisplayModeCollection)Activator.CreateInstance(typeof(DisplayModeCollection), BindingFlags.Instance | BindingFlags.NonPublic, null, [all], null);
        Check.That(modes.SequenceEqual(all) && modes[SurfaceFormat.Color].Count() == 2 && modes[SurfaceFormat.Bgr565].Single() == all[1] && !modes[SurfaceFormat.Dxt1].Any(), "by format");
        Check.That(((System.Collections.IEnumerable)modes).Cast<object>().Count() == 3, "listed");
        Check.Near(all[0].AspectRatio, 16 / 9f, 1e-5f, "shape");
        Check.That(all[2].AspectRatio == 0 && all[0].TitleSafeArea == new Rectangle(0, 0, 1920, 1080) && all[0].ToString().Contains("1920"), "no height, no shape");
    }

    /// <summary>Each property that can be set holds what it is given, and none of the others changes with it.</summary>
    static void PropertiesHold<T>(Func<T> make) where T : class
    {
        var properties = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(p => p.CanWrite && p.SetMethod.IsPublic).ToArray();
        Check.That(properties.Length > 3, $"{typeof(T).Name} has properties");
        foreach (var p in properties)
        {
            var it = make();
            object[] values = p.PropertyType.IsEnum ? [.. Enum.GetValues(p.PropertyType)] : p.PropertyType == typeof(bool) ? [true, false] : p.PropertyType == typeof(float) ? [1.5f, -2f] : p.PropertyType == typeof(int) ? [3, 77] : p.PropertyType == typeof(Color) ? [Color.Red] : [];
            var before = properties.ToDictionary(o => o, o => o.GetValue(it));
            foreach (var value in values)
            {
                p.SetValue(it, value);
                foreach (var other in properties) Check.That(Equals(other.GetValue(it), other == p ? value : before[other]), $"{typeof(T).Name}.{p.Name} = {value} is what {other.Name} shows");
            }
        }
    }

    [Test]
    public static void StateObjectsHoldWhatTheyAreGiven()
    {
        PropertiesHold(() => new BlendState());
        PropertiesHold(() => new DepthStencilState());
        PropertiesHold(() => new RasterizerState());
        PropertiesHold(() => new SamplerState());
    }

    [Test]
    public static void TheStockStates()
    {
        BlendState blend = new();
        Check.That(blend.ColorSourceBlend == Blend.One && blend.ColorDestinationBlend == Blend.Zero && blend.ColorWriteChannels == ColorWriteChannels.All && blend.BlendFactor == Color.White && blend.MultiSampleMask == -1, "a new one is opaque");
        Check.That(BlendState.AlphaBlend.ColorSourceBlend == Blend.One && BlendState.AlphaBlend.ColorDestinationBlend == Blend.InverseSourceAlpha, "premultiplied alpha");
        Check.That(BlendState.NonPremultiplied.ColorSourceBlend == Blend.SourceAlpha && BlendState.NonPremultiplied.AlphaDestinationBlend == Blend.InverseSourceAlpha, "plain alpha");
        Check.That(BlendState.Additive.ColorDestinationBlend == Blend.One && BlendState.Opaque.ColorDestinationBlend == Blend.Zero, "additive and opaque");
        Check.That(DepthStencilState.Default is { DepthBufferEnable: true, DepthBufferWriteEnable: true, DepthBufferFunction: CompareFunction.LessEqual, StencilEnable: false } && DepthStencilState.DepthRead is { DepthBufferEnable: true, DepthBufferWriteEnable: false } && !DepthStencilState.None.DepthBufferEnable, "depth");
        Check.That(RasterizerState.CullNone.CullMode == CullMode.None && RasterizerState.CullClockwise.CullMode == CullMode.CullClockwiseFace && RasterizerState.CullCounterClockwise.CullMode == new RasterizerState().CullMode, "culling");
        foreach (var (state, filter, address) in new[]
        {
            (SamplerState.PointClamp, TextureFilter.Point, TextureAddressMode.Clamp), (SamplerState.PointWrap, TextureFilter.Point, TextureAddressMode.Wrap), (SamplerState.LinearClamp, TextureFilter.Linear, TextureAddressMode.Clamp),
            (SamplerState.LinearWrap, TextureFilter.Linear, TextureAddressMode.Wrap), (SamplerState.AnisotropicClamp, TextureFilter.Anisotropic, TextureAddressMode.Clamp), (SamplerState.AnisotropicWrap, TextureFilter.Anisotropic, TextureAddressMode.Wrap),
        })
            Check.That(state.Filter == filter && state.AddressU == address && state.AddressV == address && state.AddressW == address && state.MaxAnisotropy == 4 && state.ToString() == state.Name && state.Name.StartsWith("SamplerState."), $"{state}");
    }

    [Test]
    public static void AResourceWithoutADeviceDisposesOnce()
    {
        var state = new BlendState { Name = "mine", Tag = 5 };
        int told = 0;
        state.Disposing += (_, _) => told++;
        Check.That(!state.IsDisposed && state.GraphicsDevice == null && state.ToString() == "mine" && (int)state.Tag == 5, "as made");
        state.Dispose(); state.Dispose();
        Check.That(state.IsDisposed && told == 1, "disposed once");
        Check.That(new BlendState().ToString().Contains("BlendState"), "nameless, its type");
    }

    [Test]
    public static void CopyRangesAreChecked()
    {
        var check = typeof(GraphicsResource).GetMethod("ValidateCopyParameters", BindingFlags.Static | BindingFlags.NonPublic);
        Exception Of(int length, int at, int count) => Thrown(() => check.Invoke(null, [length, at, count]));
        Check.That(Of(10, 0, 10) is null && Of(10, 9, 1) is null, "within");
        foreach (var (length, at, count) in new[] { (10, 10, 1), (10, -1, 1), (10, 0, 11), (10, 5, 6), (10, 0, 0), (10, 0, -1), (0, 0, 1) })
            Check.That(Of(length, at, count) is ArgumentOutOfRangeException, $"{count} from {at} of {length}");
    }

    [Test]
    public static void AVertexLayoutOfNothingIsRefused()
    {
        foreach (var none in new VertexElement[][] { null, [] })
        {
            Exception thrown = null;
            try { _ = new VertexDeclaration(none); } catch (Exception e) { thrown = e; }
            Check.That(thrown is ArgumentNullException, $"{thrown?.GetType().Name}");
        }
    }
}
