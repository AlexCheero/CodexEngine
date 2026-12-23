using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// A clear sky's colours for any height of the sun, from how air and haze scatter its light: blue overhead, pale at the
/// horizon, red round a low sun and blue across from it, the dark blue of twilight. <see cref="Update"/> draws them into a small map
/// (Shaders/ScatteredSky.slang), again only once the sun has moved; effects read it with <c>ScatteredSkyAt</c>
/// (ScatteredSky.inc.slang), one texture read a look. Clouds, stars and the sun's disc are the game's.
/// </summary>
public sealed class ScatteredSky : IDisposable
{
    const int Width = 128, Height = 64;
    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly EffectParameter sunAt, amount;
    readonly RenderTarget2D map;
    readonly VertexPositionTexture[] triangle =
        [new(new(-1, 1, 0), new(0, 0)), new(new(3, 1, 0), new(2, 0)), new(new(-1, -3, 0), new(0, 2))];
    Vector4 drawnSun, drawnAmount;
    bool drawn;

    /// <summary>The sun's light outside the air, in the scene's radiance.</summary>
    public float Strength { get; set; } = 20;
    /// <summary>How much the brightest parts are held back (0: not at all): the true horizon is several times as bright as the zenith.</summary>
    public float Hold { get; set; } = .45f;
    /// <summary>How hazy the air is; 1 is a clean day.</summary>
    public float Haze { get; set; } = 1;
    /// <summary>How far forward the haze throws the light (0 to 1): higher is a tighter glow round the sun.</summary>
    public float Forward { get; set; } = .76f;

    public ScatteredSky(GraphicsDevice gpu)
    {
        this.gpu = gpu;
        using var stream = typeof(ScatteredSky).Assembly.GetManifestResourceStream("CodexEngine.Rendering.ScatteredSky.cfx");
        var code = new byte[stream.Length];
        stream.ReadExactly(code);
        effect = new Effect(gpu, code);
        sunAt = effect.Parameters["Sun"]; amount = effect.Parameters["Amount"];
        map = new RenderTarget2D(gpu, Width, Height, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
    }

    /// <summary>Draws the map for a sun toward <paramref name="sun"/> (unit, below the horizon too) if it has moved. Outside a pass; leaves the map as the target.</summary>
    public void Update(Vector3 sun)
    {
        var at = new Vector4(sun, Haze);
        var much = new Vector4(Strength, Hold, Forward, 0);
        // (a twentieth of a degree: the map's own texels are coarser)
        if (drawn && much == drawnAmount && Vector4.DistanceSquared(at, drawnSun) < 8e-7f) return;
        drawn = true; drawnSun = at; drawnAmount = much;
        sunAt.SetValue(at); amount.SetValue(much);
        gpu.SetVertexBuffer(null);
        gpu.SetRenderTarget(map);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, triangle, 0, 1);
    }

    /// <summary>Gives an effect the map; <paramref name="share"/> multiplies it (0: off, and nothing is bound).</summary>
    public void Bind(Effect lit, float share)
    {
        bool on = drawn && share > 0;
        var flat = new Vector2(drawnSun.X, drawnSun.Z);
        flat = flat.LengthSquared() > 1e-6f ? Vector2.Normalize(flat) : Vector2.UnitX;
        lit.Parameters["ScatteredSkySun"].SetValue(new Vector4(flat.X, flat.Y, on ? share : 0, 0));
        lit.Parameters["ScatteredSkyMap"].SetValue(on ? map : (Texture)null);
    }

    public void Dispose() { map.Dispose(); effect.Dispose(); }
}
