using CodexEngine.Accessibility;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// The last pass of a frame, for players who tell colours apart badly: it takes the finished picture with the interface on it
/// and moves its colours to where they can be told apart. While <see cref="Needed"/> is false a frame is drawn as without it.
/// <code>
/// var picture = assist.Needed ? assist.Begin() : null;   // draw the world and the interface into it (null: the back buffer)
/// ...
/// if (picture != null) assist.End();
/// </code>
/// Whatever binds the back buffer itself in between has to bind <c>picture</c> instead.
/// </summary>
public sealed class ColorAssist : IDisposable
{
    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly AccessibilitySettings settings;
    readonly VertexPositionTexture[] triangle = [new(new(-1, 1, 0), new(0, 0)), new(new(3, 1, 0), new(2, 0)), new(new(-1, -3, 0), new(0, 2))];
    RenderTarget2D target;

    /// <param name="effectPath">Content/ColorAssist.cfx.</param>
    public ColorAssist(GraphicsDevice gpu, string effectPath, AccessibilitySettings settings)
    {
        this.gpu = gpu; this.settings = settings;
        effect = new Effect(gpu, File.ReadAllBytes(effectPath));
    }

    /// <summary>For whoever makes the game: shows the picture as such a player sees it, instead of helping.</summary>
    public bool Simulate { get; set; }
    /// <summary>1 leaves the contrast; <see cref="AccessibilitySettings.HighContrast"/> does not set it, as that is for the interface.</summary>
    public float Contrast { get; set; } = 1;
    public bool Needed => settings.ColorVision != ColorVision.Normal && (Simulate || settings.ColorStrength > 0) || Contrast != 1;

    /// <summary>The picture to draw the frame into, of the back buffer's size, bound and not cleared.</summary>
    public RenderTarget2D Begin()
    {
        var back = gpu.PresentationParameters;
        if (target == null || target.Width != back.BackBufferWidth || target.Height != back.BackBufferHeight)
        {
            target?.Dispose();
            // (kept over a change of target in the middle of the frame)
            target = new RenderTarget2D(gpu, back.BackBufferWidth, back.BackBufferHeight, false, SurfaceFormat.Color, back.DepthStencilFormat, 0, RenderTargetUsage.PreserveContents);
        }
        gpu.SetRenderTarget(target);
        return target;
    }

    /// <summary>Draws the picture to the back buffer, or to <paramref name="destination"/>.</summary>
    public void End(RenderTarget2D destination = null)
    {
        Rows(out var red, out var green, out var blue);
        effect.Parameters["ToRed"].SetValue(red); effect.Parameters["ToGreen"].SetValue(green); effect.Parameters["ToBlue"].SetValue(blue);
        effect.Parameters["Contrast"].SetValue(Contrast);
        gpu.SetRenderTarget(destination);
        if (destination == null) gpu.Viewport = new(0, 0, gpu.PresentationParameters.BackBufferWidth, gpu.PresentationParameters.BackBufferHeight);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
        gpu.SetVertexBuffer(null);
        effect.Parameters["Picture"].SetValue(target);
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, triangle, 0, 1);
    }

    void Rows(out Vector3 red, out Vector3 green, out Vector3 blue)
    {
        System.Numerics.Vector3 r, g, b;
        if (Simulate) ColorAdaptation.Simulate(settings.ColorVision, out r, out g, out b); else ColorAdaptation.Adapt(settings.ColorVision, settings.ColorStrength, out r, out g, out b);
        (red, green, blue) = (new(r.X, r.Y, r.Z), new(g.X, g.Y, g.Z), new(b.X, b.Y, b.Z));
    }

    public void Dispose() { effect.Dispose(); target?.Dispose(); }
}
