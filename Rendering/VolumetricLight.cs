using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// Light the air scatters toward the eye: sun shafts, the glow round lamps. <see cref="Draw"/> gathers it at half the scene's
/// size and adds it over the scene, weighed by depth. The game's effect holds the two passes, built on
/// Shaders/VolumetricLight.inc.slang, because only the game knows its lights and its haze. The effect declares <c>SurfaceMap</c>
/// (the surface target, point sampled), <c>VolumeMap</c> (the half-size light), <c>ViewForward</c> and <c>VolumeParams</c>
/// (<see cref="Strength"/>, <see cref="Reach"/>, <see cref="Forward"/>, <see cref="Lamps"/>). Allocates nothing but when the
/// scene's size changes.
/// </summary>
public sealed class VolumetricLight : IDisposable
{
    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly EffectParameter surfaceMap, volumeMap, viewForward, settings;
    readonly EffectTechnique gather, add;
    readonly int surfaceSlot, volumeSlot;
    readonly VertexPositionTexture[] triangle =
        [new(new(-1, 1, 0), new(0, 0)), new(new(3, 1, 0), new(2, 0)), new(new(-1, -3, 0), new(0, 2))];
    static readonly BlendState AddLight = new()
    {
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.One, AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One,
        ColorWriteChannels = ColorWriteChannels.Red | ColorWriteChannels.Green | ColorWriteChannels.Blue,
    };
    RenderTarget2D half;

    /// <summary>How strong it is, times the haze's density (0: not drawn).</summary>
    public float Strength { get; set; } = 3;
    /// <summary>How far along the view it is gathered, in metres.</summary>
    public float Reach { get; set; } = 250;
    /// <summary>How much of the sun's light goes on forward (0 evenly, toward 1 only near the sun).</summary>
    public float Forward { get; set; } = .6f;
    /// <summary>How strong the lamps' share is beside the sun's.</summary>
    public float Lamps { get; set; } = 25;

    /// <summary>The effect's techniques by name; the texture slots its two maps are bound to (their bindings less 16), let go after drawing.</summary>
    public VolumetricLight(GraphicsDevice gpu, Effect effect, int surfaceSlot, int volumeSlot, string gather = "VolumeLight", string add = "VolumeAdd")
    {
        this.gpu = gpu; this.effect = effect;
        this.surfaceSlot = surfaceSlot; this.volumeSlot = volumeSlot;
        var p = effect.Parameters;
        surfaceMap = p["SurfaceMap"]; volumeMap = p["VolumeMap"]; viewForward = p["ViewForward"]; settings = p["VolumeParams"];
        this.gather = effect.Techniques[gather]; this.add = effect.Techniques[add];
    }

    /// <summary>
    /// After the opaque pass has ended: <paramref name="scene"/> is what it was drawn to (its contents are kept),
    /// <paramref name="surfaces"/> holds its eye depth in alpha (<see cref="ScreenSpaceAmbientOcclusion.Surfaces"/>), <paramref name="forward"/>
    /// is the view's direction. Leaves the scene bound and the device's states as they were.
    /// </summary>
    public void Draw(RenderTarget2D scene, Texture2D surfaces, Vector3 forward)
    {
        if (Strength <= 0) return;
        int w = Math.Max(1, scene.Width / 2), h = Math.Max(1, scene.Height / 2);
        if (half == null || half.Width != w || half.Height != h)
        {
            half?.Dispose();
            half = new RenderTarget2D(gpu, w, h, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        }
        var blend = gpu.BlendState; var depth = gpu.DepthStencilState; var raster = gpu.RasterizerState;
        gpu.SetRenderTarget(half);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
        gpu.SetVertexBuffer(null);
        viewForward.SetValue(forward);
        settings.SetValue(new Vector4(Strength, Reach, Forward, Lamps));
        surfaceMap.SetValue(surfaces);
        Fill(gather);
        // (the surface target stays bound: the widening weighs by depth, and only the scene is drawn to now)
        gpu.SetRenderTarget(scene);
        gpu.BlendState = AddLight;
        volumeMap.SetValue(half);
        Fill(add);
        volumeMap.SetValue((Texture)null); surfaceMap.SetValue((Texture)null);
        gpu.Textures[surfaceSlot] = null; gpu.Textures[volumeSlot] = null;
        gpu.BlendState = blend; gpu.DepthStencilState = depth; gpu.RasterizerState = raster;
    }

    void Fill(EffectTechnique technique)
    {
        effect.CurrentTechnique = technique;
        technique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, triangle, 0, 1);
    }

    public void Dispose() => half?.Dispose();
}
