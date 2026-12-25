using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering.Frame;

/// <summary>The techniques and parameters of Surface.slang the stock passes draw with, looked up once.</summary>
internal sealed class StockSurface
{
    public readonly StaticMeshRenderer Meshes;
    public readonly EffectTechnique Lit, LitMoving, Glass, Shadow;
    readonly EffectParameter sunDirection, sunColor, skyColor, tint, opacity, shadowMetrics, number, fade, ditherShift;

    public StockSurface(StaticMeshRenderer meshes)
    {
        Meshes = meshes;
        var effect = meshes.Material;
        LitMoving = effect.Techniques["StaticLitMoving"]; number = effect.Parameters["ObjectNumber"];
        Lit = effect.Techniques["StaticLit"]; Glass = effect.Techniques["StaticGlass"]; Shadow = effect.Techniques["StaticShadow"];
        sunDirection = effect.Parameters["SunDirection"]; shadowMetrics = effect.Parameters["ShadowMetrics"];
        sunColor = effect.Parameters["SunColor"]; skyColor = effect.Parameters["SkyColor"];
        fade = effect.Parameters["DitherFade"]; ditherShift = effect.Parameters["DitherShift"];
        tint = effect.Parameters["Tint"]; opacity = effect.Parameters["Opacity"];
    }

    public bool Complete => Lit != null && LitMoving != null && number != null && Glass != null && Shadow != null && sunDirection != null && shadowMetrics != null
        && sunColor != null && skyColor != null && tint != null && opacity != null;

    /// <summary>The frame's light and view, for what is drawn into the scene next. A shadow map whose pass did not run is left out.</summary>
    public void Light(FrameContext frame)
    {
        var effect = Meshes.Material;
        if (frame.SunShadows != null) frame.SunShadows.BindReceiver(effect, frame.SunShadowsReady);
        else { sunDirection.SetValue(frame.SunDirection); shadowMetrics.SetValue(Vector4.Zero); }
        frame.Lights.Bind(effect);
        if (frame.LocalShadowsReady) frame.LocalShadows.BindReceiver(effect);
        else LocalShadowAtlas.BindNone(effect, Meshes.Texture(""));
        sunColor.SetValue(frame.SunColor); skyColor.SetValue(frame.SkyColor);
        ditherShift?.SetValue(frame.DitherShift);
        Meshes.Camera(frame.View, frame.Jittered, frame.Eye);
    }

    public void Paint(in DrawItem item) { tint.SetValue(item.Tint); opacity.SetValue(item.Opacity); number.SetValue((float)item.Motion); fade?.SetValue(item.Fade); }
}
