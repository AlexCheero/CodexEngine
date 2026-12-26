using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>The sky's state for <see cref="VolumetricClouds"/>: the deck's drift (m), how much of the sky it covers and how thick it is (0 to 1).</summary>
public readonly record struct CloudWeather(Vector2 Drift, float Cover, float Thickness);

/// <summary>
/// A volumetric cloud deck to look up at, fly through and look down on, with its shadow on the ground
/// (Shaders/VolumetricClouds.inc.slang). A slab from <see cref="CloudSettings.Base"/> up, its density from a tiling noise map
/// baked here (no content file) and a height profile in the shader. Round the eye the cloud thins to nothing within
/// <see cref="CloudSettings.Bubble"/>; inside the slab the near cloud comes back as murk, as far as the eye is in it. The game's
/// effect holds the passes <c>CloudsSky</c> and <c>CloudsNear</c>, as only it knows its sky and haze. Allocates nothing a frame.
/// </summary>
public sealed class VolumetricClouds : IDisposable
{
    /// <summary>The noise map's size (texels; it tiles). The shader's levels go by it too.</summary>
    const int Size = 256;

    public CloudSettings Settings = new();
    /// <summary>This frame: the slab's base and top (m), how far in it the eye is (0..1), whether the near pass runs.</summary>
    public float BaseY, TopY, Inside;
    public bool Near;

    /// <summary>
    /// Where the places the shaders ask about count from (<c>RenderOrigin</c> of SurfaceInterface.inc.slang; zero: the world's own): the deck
    /// stays where it is in the world. Set it before the binds.
    /// </summary>
    public Vector3 RenderOrigin { get; set; }

    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly Texture2D map;
    readonly EffectTechnique skyTechnique, nearTechnique;
    readonly VertexPositionTexture[] triangle =
        [new(new(-1, 1, 0), new(0, 0)), new(new(3, 1, 0), new(2, 0)), new(new(-1, -3, 0), new(0, 2))];

    /// <summary>Over what was drawn: premultiplied (the march returns colour times cover), the target's alpha kept.</summary>
    static readonly BlendState Over = new()
    {
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One,
    };

    public VolumetricClouds(GraphicsDevice gpu, Effect effect)
    {
        this.gpu = gpu; this.effect = effect;
        skyTechnique = effect.Techniques["CloudsSky"]; nearTechnique = effect.Techniques["CloudsNear"];
        map = Bake(gpu);
    }

    /// <summary>Sets the slab's terms for this frame, before the sky if its shader asks <c>CloudSlab.y</c> whether there are clouds. <paramref name="on"/> false: none.</summary>
    public void Bind(in CloudWeather weather, Vector3 eye, bool on = true)
    {
        var s = Settings;
        BaseY = s.Base;
        TopY = s.Base + MathHelper.Lerp(s.ThinMetres, s.ThickMetres, Math.Clamp(weather.Thickness, 0, 1));
        // How far in the slab the eye is: 0 at its faces, 1 InsideRamp metres in.
        float depth = Math.Min(eye.Y - BaseY, TopY - eye.Y);
        float x = Math.Clamp(depth / Math.Max(1, s.InsideRamp), 0, 1);
        Inside = x * x * (3 - 2 * x);
        // Well below the slab only the sky's pixels can see it: the cheap pass at the far depth.
        Near = eye.Y > BaseY - s.Bubble;
        effect.Parameters["CloudSlab"]?.SetValue(on ? new Vector4(BaseY, TopY - BaseY, s.Bubble, Inside) : Vector4.Zero);
        BindDeck(effect.Parameters, weather);
    }

    /// <summary>Gives a lit effect the deck's shadow, <paramref name="dark"/> (0 to 1) under its thickest parts; the shader calls <c>SunThroughClouds</c>.</summary>
    public void BindShadow(Effect lit, in CloudWeather weather, float dark)
    {
        var p = lit.Parameters;
        p["CloudShade"].SetValue(new Vector4(dark, Settings.Base + Settings.ThinMetres * .4f, 0, 0));
        if (dark > 0) BindDeck(p, weather);
    }

    void BindDeck(EffectParameterCollection p, in CloudWeather weather)
    {
        p["CloudShape"]?.SetValue(new Vector4(Settings.ShapeTile, Settings.DetailTile, Settings.Extinction, Settings.NearStart));
        p["CloudCover"]?.SetValue(new Vector4(weather.Drift, weather.Cover, weather.Thickness));
        p["CloudOrigin"]?.SetValue(new Vector4(Within(RenderOrigin.X, Settings.ShapeTile), Within(RenderOrigin.Z, Settings.ShapeTile),
            Within(RenderOrigin.X, Settings.DetailTile), Within(RenderOrigin.Z, Settings.DetailTile)));
        p["CloudMap"]?.SetValue(map);

        static float Within(double at, double tile) => (float)(at - tile * Math.Floor(at / tile));
    }

    /// <summary>Draws the clouds over the frame, after the opaque world and before what is blended over it. Leaves the opaque states set.</summary>
    public void Draw()
    {
        gpu.BlendState = Over;
        gpu.DepthStencilState = DepthStencilState.DepthRead;
        gpu.RasterizerState = RasterizerState.CullNone;
        effect.CurrentTechnique = Near ? nearTechnique : skyTechnique;
        gpu.SetVertexBuffer(null);
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, triangle, 0, 1);
        gpu.BlendState = BlendState.Opaque;
        gpu.DepthStencilState = DepthStencilState.Default;
    }

    // ---------------------------------------------------------------- the noise map
    /// <summary>The tiling map with its mips: r large shapes (value-noise fbm, 4 cells across), g medium (12 cells),
    /// b fine billows (inverted cellular, 16 cells), a fine fbm (24 cells).</summary>
    static Texture2D Bake(GraphicsDevice gpu)
    {
        var level = new float[Size * Size * 4];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                float u = x / (float)Size, v = y / (float)Size;
                int i = (y * Size + x) * 4;
                level[i] = Fbm(u, v, 4, 5, 11);
                level[i + 1] = Fbm(u, v, 12, 4, 23);
                level[i + 2] = 1 - Cellular(u, v, 16, 37);
                level[i + 3] = Fbm(u, v, 24, 3, 51);
            }
        // Stretch each channel to 0..1 (fbm bunches up round the middle).
        for (int c = 0; c < 4; c++)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = c; i < level.Length; i += 4) { lo = Math.Min(lo, level[i]); hi = Math.Max(hi, level[i]); }
            for (int i = c; i < level.Length; i += 4) level[i] = (level[i] - lo) / Math.Max(1e-5f, hi - lo);
        }
        var texture = new Texture2D(gpu, Size, Size, true, SurfaceFormat.Color);
        int size = Size;
        for (int mip = 0; mip < texture.LevelCount; mip++)
        {
            var bytes = new Color[size * size];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = new Color(level[i * 4], level[i * 4 + 1], level[i * 4 + 2], level[i * 4 + 3]);
            texture.SetData(mip, null, bytes, 0, bytes.Length);
            if (size == 1) break;
            int half = size / 2;
            var next = new float[half * half * 4];
            for (int y = 0; y < half; y++)
                for (int x = 0; x < half; x++)
                    for (int c = 0; c < 4; c++)
                        next[(y * half + x) * 4 + c] = .25f * (level[((2 * y) * size + 2 * x) * 4 + c] + level[((2 * y) * size + 2 * x + 1) * 4 + c]
                            + level[((2 * y + 1) * size + 2 * x) * 4 + c] + level[((2 * y + 1) * size + 2 * x + 1) * 4 + c]);
            level = next; size = half;
        }
        return texture;
    }

    static float Hash(int x, int y, int seed)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + seed * 982451653);
        h = (h ^ (h >> 13)) * 1274126177u;
        return (h ^ (h >> 16)) / (float)uint.MaxValue;
    }

    /// <summary>Value noise tiling every <paramref name="period"/> cells over the unit square.</summary>
    static float Value(float u, float v, int period, int seed)
    {
        float x = u * period, y = v * period;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        int Wrap(int a) => ((a % period) + period) % period;
        int xa = Wrap(x0), xb = Wrap(x0 + 1), ya = Wrap(y0), yb = Wrap(y0 + 1);
        float a = Hash(xa, ya, seed), b = Hash(xb, ya, seed), c = Hash(xa, yb, seed), d = Hash(xb, yb, seed);
        return MathHelper.Lerp(MathHelper.Lerp(a, b, fx), MathHelper.Lerp(c, d, fx), fy);
    }

    static float Fbm(float u, float v, int period, int octaves, int seed)
    {
        float sum = 0, amplitude = .5f, total = 0;
        for (int o = 0; o < octaves; o++)
        {
            sum += Value(u, v, period << o, seed + o * 7) * amplitude;
            total += amplitude; amplitude *= .5f;
        }
        return sum / total;
    }

    /// <summary>Distance to the nearest of one jittered point per cell (tiling), about 0..1.</summary>
    static float Cellular(float u, float v, int period, int seed)
    {
        float x = u * period, y = v * period;
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        float best = 9;
        for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
            {
                int gx = cx + i, gy = cy + j;
                int wx = ((gx % period) + period) % period, wy = ((gy % period) + period) % period;
                float px = gx + Hash(wx, wy, seed), py = gy + Hash(wx, wy, seed + 1);
                float d = (px - x) * (px - x) + (py - y) * (py - y);
                if (d < best) best = d;
            }
        return Math.Min(1, MathF.Sqrt(best));
    }

    public void Dispose() => map.Dispose();
}

/// <summary>The cloud deck's numbers. Heights and lengths in metres.</summary>
public sealed class CloudSettings
{
    /// <summary>The slab's base over the sea.</summary>
    public float Base { get; set; } = 900;
    /// <summary>Its thickness in a thin sky and in a thick one (the weather's <c>Thickness</c> between them).</summary>
    public float ThinMetres { get; set; } = 260;
    public float ThickMetres { get; set; } = 650;
    /// <summary>The clear bubble round the eye: cloud nearer than this thins to nothing (from 35 % of it in).</summary>
    public float Bubble { get; set; } = 260;
    /// <summary>How deep in the slab the eye has to be for the murk to close round it fully.</summary>
    public float InsideRamp { get; set; } = 90;
    /// <summary>Where the march starts in front of the eye (what is nearer is never clouded: the aircraft, its rotor).</summary>
    public float NearStart { get; set; } = 25;
    /// <summary>The noise map's tiles over the ground: the shapes', the detail's.</summary>
    public float ShapeTile { get; set; } = 16000;
    public float DetailTile { get; set; } = 1800;
    /// <summary>How fast the cloud dims light (per metre at full density).</summary>
    public float Extinction { get; set; } = .012f;
}
