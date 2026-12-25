using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>What the device does on a phone: compressed textures for a GPU without them, and a window whose surface goes away.</summary>
static class GpuPhoneTests
{
    /// <summary>The texture drawn one texel to a pixel.</summary>
    static Color[] Drawn(GraphicsDevice gpu, Texture2D texture)
    {
        using var target = new RenderTarget2D(gpu, texture.Width, texture.Height, false, SurfaceFormat.Color, DepthFormat.None);
        gpu.SetRenderTarget(target);
        gpu.BlendState = BlendState.Opaque;
        gpu.SamplerStates[0] = SamplerState.PointClamp;
        using var effect = new BasicEffect(gpu) { TextureEnabled = true, Texture = texture };
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 1, 1), 0, 2);
        return GpuLab.Pixels(target);
    }

    static byte[] Noise(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    static readonly string[] Formats = [nameof(SurfaceFormat.Dxt1), nameof(SurfaceFormat.Dxt3), nameof(SurfaceFormat.Dxt5), nameof(SurfaceFormat.Dxt5SrgbEXT), nameof(SurfaceFormat.Bc7EXT), nameof(SurfaceFormat.Bc7SrgbEXT)];

    /// <summary>Blocks of every kind the format has: for BC7 as many of each of its eight modes.</summary>
    static Texture2D Blocks(GraphicsDevice gpu, SurfaceFormat format)
    {
        const int side = 256;
        var data = Noise(side / 4 * (side / 4) * Texture.GetFormatSizeEXT(format), 7);
        if (format is SurfaceFormat.Bc7EXT or SurfaceFormat.Bc7SrgbEXT)
            for (int block = 0; block < data.Length / 16; block++) { int mode = block % 8; data[block * 16] = (byte) ((data[block * 16] | 1) << mode); }
        var texture = new Texture2D(gpu, side, side, false, format);
        texture.SetData(data);
        return texture;
    }

    /// <summary>As the driver of Android's emulator: draws take ordinary descriptor sets.</summary>
    [Test(Gpu = true)]
    public static void ADriverWithoutPushDescriptorsDraws()
    {
        if (GpuLifetimeTests.IsChild)
        {
            var gpu = GpuLab.Open();
            // Two textures by turns, more draws in one frame than a pool has sets.
            using var red = new Texture2D(gpu, 1, 1);
            using var blue = new Texture2D(gpu, 1, 1);
            red.SetData([Color.Red]);
            blue.SetData([Color.Blue]);
            using var target = new RenderTarget2D(gpu, 64, 48, false, SurfaceFormat.Color, DepthFormat.None);
            using var effect = new BasicEffect(gpu) { TextureEnabled = true };
            for (int frame = 0; frame < 4; frame++)
            {
                gpu.SetRenderTarget(target);
                gpu.Clear(Color.Black);
                for (int i = 0; i < 64 * 48; i++)
                {
                    float x = i % 64 / 32f - 1, y = 1 - i / 64 / 24f;
                    effect.Texture = (i + i / 64 + frame) % 2 == 0 ? red : blue;
                    effect.CurrentTechnique.Passes[0].Apply();
                    gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(x, y - 1 / 24f, x + 1 / 32f, y), 0, 2);
                }
                var seen = GpuLab.Pixels(target);
                for (int i = 0; i < seen.Length; i++) Check.That(seen[i] == ((i + i / 64 + frame) % 2 == 0 ? Color.Red : Color.Blue), $"frame {frame}, pixel {i}: {seen[i]}");
                gpu.SetRenderTarget(null);
                gpu.Present();
            }
            gpu.Dispose();
            return;
        }
        GpuLifetimeTests.Run(typeof(GpuPhoneTests), nameof(ADriverWithoutPushDescriptorsDraws), ("CODEX_PUSH_DESCRIPTORS", "0"));
    }

    [Test(Gpu = true)]
    public static void AGpuWithoutBlocksShowsTheSamePicture()
    {
        if (GpuLifetimeTests.IsChild)
        {
            string folder = Environment.GetEnvironmentVariable("CODEX_TEST_FOLDER");
            var gpu = GpuLab.Open();
            foreach (string name in Formats)
            {
                using var texture = Blocks(gpu, Enum.Parse<SurfaceFormat>(name));
                Check.That(texture.Format.ToString() == name, "the game sees the format it asked for");
                File.WriteAllBytes(Path.Combine(folder, name), Drawn(gpu, texture).SelectMany(c => new[] { c.R, c.G, c.B, c.A }).ToArray());
            }
            // Smaller than a block, and a part in its place.
            using var small = new Texture2D(gpu, 8, 8, true, SurfaceFormat.Dxt1);
            byte[] red = [0x00, 0xF8, 0, 0, 0, 0, 0, 0], blue = [0x1F, 0, 0, 0, 0, 0, 0, 0];
            small.SetData(0, null, [.. red, .. red, .. red, .. red], 0, 32);
            for (int level = 1; level < 4; level++) small.SetData(level, null, red, 0, 8);
            small.SetData(0, new Rectangle(4, 0, 4, 4), blue, 0, 8);
            var seen = Drawn(gpu, small);
            Check.That(seen[0] == Color.Red && seen[4] == Color.Blue && seen[7] == Color.Blue && seen[3] == Color.Red && seen[63] == Color.Red, "a part of the texture");
            GpuDeviceTests.Throws<NotSupportedException>(() => small.GetData(0, null, new byte[32], 0, 32), "blocks that are no more");
            gpu.Dispose();
            return;
        }
        RenderingTextureTests.InFolder(folder =>
        {
            GpuLifetimeTests.Run(typeof(GpuPhoneTests), nameof(AGpuWithoutBlocksShowsTheSamePicture), ("CODEX_DECODE_TEXTURES", "1"), ("CODEX_TEST_FOLDER", folder));
            foreach (string name in Formats)
            {
                using var texture = Blocks(GpuLab.Device, Enum.Parse<SurfaceFormat>(name));
                var gpus = Drawn(GpuLab.Current, texture);
                var ours = File.ReadAllBytes(Path.Combine(folder, name));
                int worst = 0;
                for (int i = 0; i < gpus.Length; i++)
                {
                    var c = gpus[i];
                    int off = Math.Max(Math.Max(Math.Abs(c.R - ours[i * 4]), Math.Abs(c.G - ours[i * 4 + 1])), Math.Max(Math.Abs(c.B - ours[i * 4 + 2]), Math.Abs(c.A - ours[i * 4 + 3])));
                    worst = Math.Max(worst, off);
                }
                // (BC7 is exact, but for the way through linear light; how BC1 to BC3 round is left to the GPU, and what is off grows where sRGB is steep)
                Check.That(worst <= (name == "Bc7EXT" ? 0 : name == "Bc7SrgbEXT" ? 1 : name.Contains("Srgb") ? 4 : 2), $"{name}: up to {worst} of 255 off");
            }
        });
    }

    [Test(Gpu = true)]
    public static void ALostSurfaceIsMadeAnew()
    {
        if (GpuLifetimeTests.IsChild)
        {
            var gpu = GpuLab.Open();
            var lose = typeof(GraphicsDevice).Assembly.GetType("CodexEngine.Framework.Vulkan.Gpu").GetMethod("LoseSurface", BindingFlags.Static | BindingFlags.Public);
            for (int frame = 0; frame < 8; frame++)
            {
                // (in the middle of a frame, twice in a row, and with frames between)
                gpu.Clear(Color.Orange);
                if (frame is 2 or 3 or 6) lose.Invoke(null, null);
                gpu.Clear(Color.Green);
                gpu.Present();
            }
            gpu.Clear(Color.Orange);
            var p = new Color[64 * 48];
            gpu.GetBackBufferData(p);
            Check.That(p[70] == Color.Orange, "the picture goes on");
            gpu.Dispose();
            return;
        }
        string said = GpuLifetimeTests.Run(typeof(GpuPhoneTests), nameof(ALostSurfaceIsMadeAnew), ("CODEX_VULKAN_VALIDATION", "1"));
        Check.That(!said.Contains("VUID") && !said.Contains("Validation Error"), "the validation layer objects: " + said[..Math.Min(said.Length, 4000)]);
    }

    [DllImport("SDL3", EntryPoint = "SDL_PushEvent", CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool Push(byte[] happened);

    /// <summary>A game that is sent away and called back by the system, as on a phone.</summary>
    sealed class Away : Game
    {
        const int DidEnterBackground = 0x104, DidEnterForeground = 0x106;
        public readonly List<bool> Drew = [];
        int updates;
        bool drew;

        public Away() { _ = new GraphicsDeviceManager(this) { PreferredBackBufferWidth = 64, PreferredBackBufferHeight = 48 }; IsFixedTimeStep = false; InactiveSleepTime = TimeSpan.Zero; }

        static void Send(int type)
        {
            // (an SDL_Event is 128 bytes, its type the first four)
            var happened = new byte[128];
            BitConverter.TryWriteBytes(happened, type);
            Check.That(Push(happened), "the event is taken");
        }

        protected override void Update(GameTime time)
        {
            if (updates > 0) Drew.Add(drew);
            drew = false;
            updates++;
            if (updates is 4 or 12) Send(DidEnterBackground);
            if (updates is 8 or 16) Send(DidEnterForeground);
            if (updates == 20) Exit();
        }

        protected override void Draw(GameTime time) { drew = true; GraphicsDevice.Clear(Color.Orange); }
    }

    [Test(Gpu = true)]
    public static void AGameInTheBackgroundDoesNotDraw()
    {
        if (GpuLifetimeTests.IsChild)
        {
            using var game = new Away();
            game.Run();
            // (by update, from the first: sent away in the 4th and called back in the 8th, and once more)
            string drew = string.Concat(game.Drew.Select(d => d ? 'x' : '-'));
            Check.That(drew == "xxxx----xxxx----xxx", drew);
            return;
        }
        string said = GpuLifetimeTests.Run(typeof(GpuPhoneTests), nameof(AGameInTheBackgroundDoesNotDraw), ("CODEX_VULKAN_VALIDATION", "1"), ("SDL_VIDEO_DRIVER", Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER") ?? "offscreen"));
        Check.That(!said.Contains("VUID") && !said.Contains("Validation Error"), "the validation layer objects: " + said[..Math.Min(said.Length, 4000)]);
    }
}
