using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>
/// The one device the GPU tests share. It needs no display: SDL's offscreen video driver gives the window a headless Vulkan
/// surface (VK_EXT_headless_surface, which Mesa's llvmpipe has). SDL_VIDEO_DRIVER set outside wins, so the tests also run in a window.
/// CODEX_VULKAN_VALIDATION=1 turns on the validation layer, whose messages go to the output.
/// </summary>
static class GpuLab
{
    [DllImport("SDL3", EntryPoint = "SDL_SetHint", CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool SetHint([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    static Game game;
    static GraphicsDevice device;
    static Exception failure;

    /// <summary>The device, at rest: for the start of a test.</summary>
    public static GraphicsDevice Device => Rested(Current);

    /// <summary>The device as it is, whatever is bound.</summary>
    public static GraphicsDevice Current
    {
        get
        {
            if (failure != null) throw new InvalidOperationException("No device: " + failure.Message, failure);
            if (device != null) return device;
            try { device = Open(); }
            catch (Exception e) { failure = e; throw; }
            return device;
        }
    }

    public static GraphicsDevice Open(int width = 64, int height = 48)
    {
        // Nothing of a test run is kept on disk (a test that is about the pipeline cache names a folder of its own).
        if (Environment.GetEnvironmentVariable("CODEX_PIPELINE_CACHE") == null) Environment.SetEnvironmentVariable("CODEX_PIPELINE_CACHE", "0");
        if (Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER") == null && Environment.GetEnvironmentVariable("SDL_VIDEODRIVER") == null)
            SetHint("SDL_VIDEO_DRIVER", "offscreen");
        game ??= new Game();
        return new GraphicsDevice(GraphicsAdapter.DefaultAdapter, GraphicsProfile.HiDef, new PresentationParameters
        {
            DeviceWindowHandle = game.Window.Handle,
            BackBufferWidth = width, BackBufferHeight = height,
            BackBufferFormat = SurfaceFormat.Color,
            DepthStencilFormat = DepthFormat.Depth24Stencil8,
            PresentationInterval = PresentInterval.Immediate,
            IsFullScreen = false,
        });
    }

    /// <summary>The device as a fresh one starts, whatever the test before (or its failure) left bound.</summary>
    static GraphicsDevice Rested(GraphicsDevice d)
    {
        d.SetRenderTarget(null);
        d.Viewport = new Viewport(d.PresentationParameters.Bounds);
        d.ScissorRectangle = d.PresentationParameters.Bounds;
        d.BlendState = BlendState.Opaque;
        d.DepthStencilState = DepthStencilState.Default;
        d.RasterizerState = RasterizerState.CullCounterClockwise;
        for (int i = 0; i < 32; i++) { d.Textures[i] = null; d.SamplerStates[i] = SamplerState.LinearWrap; }
        for (int i = 0; i < 4; i++) { d.VertexTextures[i] = null; d.VertexSamplerStates[i] = SamplerState.LinearWrap; }
        for (int i = 1; i < 16; i++) d.SetStorageBuffer(i, (StorageBuffer) null);
        d.SetVertexBuffer(null);
        d.Indices = null;
        return d;
    }

    /// <summary>A part this device cannot do: said in the output, not passed over in silence.</summary>
    public static void Skip(string why) => Console.WriteLine("SKIP (part of the next test): " + why);

    public static RenderTarget2D Target(int width = 64, int height = 64, SurfaceFormat format = SurfaceFormat.Color,
        DepthFormat depth = DepthFormat.Depth24Stencil8, int samples = 0, bool mips = false) =>
        new(Current, width, height, mips, format, depth, samples, RenderTargetUsage.PreserveContents);

    public static Color[] Pixels(Texture2D texture)
    {
        texture.GraphicsDevice.SetRenderTarget(null);
        var pixels = new Color[texture.Width * texture.Height];
        texture.GetData(pixels);
        return pixels;
    }

    /// <summary>A target of any colour format, as numbers.</summary>
    public static Vector4[] Values(Texture2D texture)
    {
        texture.GraphicsDevice.SetRenderTarget(null);
        int n = texture.Width * texture.Height;
        switch (texture.Format)
        {
            case SurfaceFormat.Vector4: { var v = new Vector4[n]; texture.GetData(v); return v; }
            case SurfaceFormat.HalfVector4 or SurfaceFormat.HdrBlendable:
            {
                var v = new Microsoft.Xna.Framework.Graphics.PackedVector.HalfVector4[n];
                texture.GetData(v);
                return Array.ConvertAll(v, x => x.ToVector4());
            }
            case SurfaceFormat.Single: { var v = new float[n]; texture.GetData(v); return Array.ConvertAll(v, x => new Vector4(x, 0, 0, 1)); }
            case SurfaceFormat.HalfSingle: { var v = new Half[n]; texture.GetData(v); return Array.ConvertAll(v, x => new Vector4((float) x, 0, 0, 1)); }
            case SurfaceFormat.HalfVector2:
            {
                var v = new Microsoft.Xna.Framework.Graphics.PackedVector.HalfVector2[n];
                texture.GetData(v);
                return Array.ConvertAll(v, x => new Vector4(x.ToVector2(), 0, 1));
            }
            case SurfaceFormat.Color or SurfaceFormat.ColorSrgbEXT: return Array.ConvertAll(Pixels(texture), c => c.ToVector4());
            default: throw new NotSupportedException(texture.Format.ToString());
        }
    }

    public static float Light(this Color c) => (c.R * .2126f + c.G * .7152f + c.B * .0722f) / 255f;
    public static float Light(this Vector4 c) => c.X * .2126f + c.Y * .7152f + c.Z * .0722f;

    /// <summary>The mean of a square of pixels round a point given in parts of the picture.</summary>
    public static Vector4 Around(Vector4[] pixels, int width, float x, float y, int reach = 2)
    {
        int height = pixels.Length / width, cx = (int) (x * width), cy = (int) (y * height), n = 0;
        var sum = Vector4.Zero;
        for (int j = Math.Max(0, cy - reach); j <= Math.Min(height - 1, cy + reach); j++)
            for (int i = Math.Max(0, cx - reach); i <= Math.Min(width - 1, cx + reach); i++) { sum += pixels[j * width + i]; n++; }
        return sum / n;
    }

    public static Texture2D Solid(Color color, int size = 1) => Picture(size, size, (_, _) => color);

    public static Texture2D Picture(int width, int height, Func<int, int, Color> at)
    {
        var data = new Color[width * height];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) data[y * width + x] = at(x, y);
        var texture = new Texture2D(Current, width, height);
        texture.SetData(data);
        return texture;
    }

    public static void Same(Color actual, Color expected, string what, int tolerance = 1) =>
        Check.That(Math.Abs(actual.R - expected.R) <= tolerance && Math.Abs(actual.G - expected.G) <= tolerance
            && Math.Abs(actual.B - expected.B) <= tolerance && Math.Abs(actual.A - expected.A) <= tolerance,
            $"{what}: {actual} (expected {expected} ± {tolerance})");

    /// <summary>A rectangle of one colour and depth through BasicEffect, in clip space (y up).</summary>
    public static VertexPositionColor[] Quad(float x0, float y0, float x1, float y1, float z, Color color) =>
    [
        new(new(x0, y1, z), color), new(new(x1, y1, z), color), new(new(x0, y0, z), color),
        new(new(x0, y0, z), color), new(new(x1, y1, z), color), new(new(x1, y0, z), color),
    ];

    static BasicEffect flat;
    public static BasicEffect Flat => flat ??= new BasicEffect(Current) { VertexColorEnabled = true };

    public static void DrawFlat(params VertexPositionColor[] triangles)
    {
        var effect = Flat;
        effect.World = effect.View = effect.Projection = Matrix.Identity;
        effect.CurrentTechnique.Passes[0].Apply();
        effect.GraphicsDevice.DrawUserPrimitives(PrimitiveType.TriangleList, triangles, 0, triangles.Length / 3);
    }

    public static void DrawQuad(Color color, float z = .5f) => DrawFlat(Quad(-1, -1, 1, 1, z, color));
}
