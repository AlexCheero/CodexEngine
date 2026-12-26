using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// Wind waves for a sea or a lake: a tile of many waves running mostly downwind, each at the speed deep water gives its length, summed
/// on the GPU into a small map each frame (Shaders/WaterWaves.slang). Water shaders read it with <c>WaterAt</c>
/// (WaterSurface.inc.slang). They lean the surface's normal and do not move it: the long swell things float on is the game's. The
/// same seconds always give the same water. Allocates nothing after it is made.
/// </summary>
public sealed class WaterWaves : IDisposable
{
    const int Count = 48, Size = 256;
    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly EffectParameter phases;
    readonly RenderTarget2D map;
    readonly Vector4[] phase = new Vector4[Count / 4];
    readonly double[] speed = new double[Count], start = new double[Count];
    readonly VertexPositionTexture[] triangle =
        [new(new(-1, 1, 0), new(0, 0)), new(new(3, 1, 0), new(2, 0)), new(new(-1, -3, 0), new(0, 2))];
    readonly Vector2 downwind;
    double shown;
    bool drawn;

    /// <summary>
    /// Where the places given to <c>WaterAt</c> count from (<c>RenderOrigin</c> of SurfaceInterface.inc.slang; zero: the world's own): the waves
    /// stay where they are in the world. Set it before <see cref="Bind"/>.
    /// </summary>
    public Vector3 RenderOrigin { get; set; }

    /// <summary>The tile's side in metres.</summary>
    public float Tile { get; }

    /// <param name="wind">The way the waves run, over the ground (x, z).</param>
    public WaterWaves(GraphicsDevice gpu, Vector2 wind, float tile = 61, int seed = 1)
    {
        this.gpu = gpu;
        Tile = tile; downwind = Vector2.Normalize(wind);
        using var stream = typeof(WaterWaves).Assembly.GetManifestResourceStream("CodexEngine.Rendering.WaterWaves.cfx");
        var code = new byte[stream.Length];
        stream.ReadExactly(code);
        effect = new Effect(gpu, code);
        phases = effect.Parameters["Phases"];
        // Lengths spread evenly from about a third of the tile down to a metre, all as steep, the short ones less bound to the wind.
        var random = new Random(seed);
        var waves = new Vector4[Count];
        double ahead = Math.Atan2(downwind.Y, downwind.X);
        for (int i = 0; i < Count; i++)
        {
            double share = (i + random.NextDouble()) / Count, times = 3 * Math.Pow(18, share);
            double angle = ahead + (random.NextDouble() + random.NextDouble() - 1) * (.9 + .9 * share);
            double x = Math.Round(Math.Cos(angle) * times), z = Math.Round(Math.Sin(angle) * times);
            if (x == 0 && z == 0) x = 1;
            double k = Math.Tau * Math.Sqrt(x * x + z * z) / tile, slope = Math.Sqrt(2.0 / Count);
            waves[i] = new Vector4((float)x, (float)z, (float)slope, (float)(slope / k));
            speed[i] = Math.Sqrt(9.81 * k); start[i] = random.NextDouble() * Math.Tau;
        }
        effect.Parameters["Waves"].SetValue(waves);
        map = new RenderTarget2D(gpu, Size, Size, true, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
    }

    /// <summary>Draws the waves as they are at <paramref name="seconds"/>. Outside a pass; leaves the map as the target (its smaller levels are made when the next is set).</summary>
    public void Update(double seconds)
    {
        if (drawn && seconds == shown) return;
        drawn = true; shown = seconds;
        for (int i = 0; i < Count; i += 4) phase[i / 4] = new Vector4(At(i), At(i + 1), At(i + 2), At(i + 3));
        phases.SetValue(phase);
        gpu.SetVertexBuffer(null);
        gpu.SetRenderTarget(map);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, triangle, 0, 1);

        float At(int i) => (float)((speed[i] * seconds + start[i]) % Math.Tau);
    }

    /// <summary>Gives a water effect the waves; <paramref name="slope"/> is the root of their mean square slope (<see cref="SlopeFor"/>), 0 for none.</summary>
    public void Bind(Effect water, float slope)
    {
        bool on = drawn && slope > 0;
        // The finer layer is the tile shrunk, so its waves run too slowly for their length: the rest of the way it drifts, in its own turned frame.
        double wrap = Tile / 7.3, way = shown * .55 % (wrap * 1000);
        double ox = RenderOrigin.X, oz = RenderOrigin.Z;
        float x = downwind.X * .819f - downwind.Y * .574f, z = downwind.X * .574f + downwind.Y * .819f;
        water.Parameters["WaterWavesTile"].SetValue(new Vector4(1 / Tile, on ? slope : 0, (float)((way * x - (ox * .819 - oz * .574)) % wrap), (float)((way * z - (ox * .574 + oz * .819)) % wrap)));
        water.Parameters["WaterWavesOrigin"]?.SetValue(new Vector4((float)(ox / Tile % 1), (float)(oz / Tile % 1), 0, 0));
        water.Parameters["WaterWavesMap"].SetValue(on ? map : (Texture)null);
    }

    /// <summary>The waves' slope a wind of <paramref name="metres"/> a second raises on open water (Cox and Munk).</summary>
    public static float SlopeFor(float metres) => MathF.Sqrt(.003f + .00512f * MathF.Max(metres, 0));

    public void Dispose() { map.Dispose(); effect.Dispose(); }
}
