using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// The light surfaces throw on each other, one frame late: a sunlit wall tints the pavement under it, a red carpet the wall
/// beside it. <see cref="Gather"/> finds it in the finished picture and its depth (Shaders/BouncedLight.slang), and the next frame's lit
/// shaders add it with the surface's own albedo (<c>BouncedAt</c> in BouncedLight.inc.slang), so light bounces on from frame to
/// frame at no more cost. Only what is on screen throws any. Allocates nothing but when the picture's size changes.
/// </summary>
public sealed class BouncedLight : IDisposable
{
    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly EffectParameter scene, surfaces, small, before, raw, camera, settings, answerTexel, reproject;
    readonly EffectTechnique shrink, gather, even;
    readonly VertexPositionTexture[] triangle =
        [new(new(-1, 1, 0), new(0, 0)), new(new(3, 1, 0), new(2, 0)), new(new(-1, -3, 0), new(0, 2))];
    RenderTarget2D quarter, fresh, shown, next;
    Matrix lastViewProjection;
    bool hasLast;
    int frame;

    /// <summary>How far light is looked for, in metres.</summary>
    public float Reach { get; set; } = 10;
    /// <summary>The brightest a surface counts as: a lamp's lens is a handful of pixels, and would flicker.</summary>
    public float Brightest { get; set; } = 4;
    /// <summary>The new frame's share in the answer: less is steadier and slower to follow.</summary>
    public float Weight { get; set; } = .1f;
    /// <summary>Metres from the eye at which it has faded out.</summary>
    public float Far { get; set; } = 120;

    public BouncedLight(GraphicsDevice gpu)
    {
        this.gpu = gpu;
        using var stream = typeof(BouncedLight).Assembly.GetManifestResourceStream("CodexEngine.Rendering.BouncedLight.cfx");
        var code = new byte[stream.Length];
        stream.ReadExactly(code);
        effect = new Effect(gpu, code);
        var p = effect.Parameters;
        scene = p["Scene"]; surfaces = p["Surfaces"]; small = p["Small"]; before = p["Before"]; raw = p["Raw"];
        camera = p["Camera"]; settings = p["Settings"]; answerTexel = p["AnswerTexel"]; reproject = p["Reproject"];
        shrink = effect.Techniques["Shrink"]; gather = effect.Techniques["Gather"]; even = effect.Techniques["Even"];
    }

    /// <summary>
    /// Where the zero of the views given lies in the world (<c>RenderOrigin</c> of SurfaceInterface.inc.slang; zero: at the world's own). Set
    /// between frames, it takes the last frame's view along: the history holds.
    /// </summary>
    public Vector3 RenderOrigin
    {
        get => origin;
        set
        {
            if (value == origin) return;
            lastViewProjection = Matrix.CreateTranslation(value - origin) * lastViewProjection;
            origin = value;
        }
    }
    Vector3 origin;

    /// <summary>Forgets the frames so far, for a cut to another view.</summary>
    public void Reset() => hasLast = false;

    /// <summary>
    /// After the opaque pass has ended: finds the light in <paramref name="picture"/> (linear radiance, the smoothed frame if
    /// there is one), whose eye depth <paramref name="depth"/> holds in alpha (<see cref="ScreenSpaceAmbientOcclusion.Surfaces"/>).
    /// <paramref name="view"/> and <paramref name="projection"/> are the frame's own, unjittered. Leaves no target bound.
    /// </summary>
    public void Gather(Texture2D picture, Texture2D depth, Matrix view, Matrix projection)
    {
        int w = (depth.Width + 1) / 2, h = (depth.Height + 1) / 2;
        if (shown == null || shown.Width != w || shown.Height != h)
        {
            Release();
            RenderTarget2D Make(int width, int height) => new(gpu, width, height, false, SurfaceFormat.HalfVector4, DepthFormat.None);
            quarter = Make((depth.Width + 3) / 4, (depth.Height + 3) / 4);
            fresh = Make(w, h); shown = Make(w, h); next = Make(w, h);
            hasLast = false;
        }
        var viewProjection = view * projection;
        // (as TemporalAntialiasing.Resolve: a pixel's place on the last frame's screen from its own and its depth)
        float a = projection.M33 / projection.M34, b = projection.M43 - projection.M44 * a;
        var fromDepth = new Matrix(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, a, 1, 0, 0, b, 0);
        reproject.SetValue(fromDepth * Matrix.Invert(viewProjection) * lastViewProjection);
        lastViewProjection = viewProjection;
        frame = (frame + 1) % 64;
        camera.SetValue(new Vector4(1f / depth.Width, 1f / depth.Height, 1 / projection.M11, 1 / projection.M22));
        settings.SetValue(new Vector4(Reach, Brightest, hasLast ? Weight : 1, frame * .618034f % 1));
        answerTexel.SetValue(new Vector2(1f / w, 1f / h));

        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
        gpu.SetVertexBuffer(null);
        scene.SetValue(picture); surfaces.SetValue(depth);
        Draw(quarter, shrink);
        small.SetValue(quarter);
        Draw(fresh, gather);
        raw.SetValue(fresh); before.SetValue(shown);
        Draw(next, even);
        gpu.SetRenderTarget(null);
        (shown, next) = (next, shown);
        hasLast = true;
    }

    void Draw(RenderTarget2D target, EffectTechnique technique)
    {
        gpu.SetRenderTarget(target);
        effect.CurrentTechnique = technique;
        technique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, triangle, 0, 1);
    }

    /// <summary>Gives a lit effect the last frame's answer; <paramref name="share"/> 0, or none yet: no light.</summary>
    public void Bind(Effect lit, float share = 1)
    {
        var p = lit.Parameters;
        var map = p["BouncedMap"];
        if (map == null) return;
        bool on = hasLast && share > 0;
        map.SetValue(on ? shown : (Texture)null);
        p["BouncedShare"].SetValue(new Vector2(on ? share : 0, Far));
        if (on) p["BouncedSize"].SetValue(new Vector4(1f / shown.Width, 1f / shown.Height, shown.Width, shown.Height));
    }

    void Release() { quarter?.Dispose(); fresh?.Dispose(); shown?.Dispose(); next?.Dispose(); }
    public void Dispose() { Release(); effect.Dispose(); }
}
