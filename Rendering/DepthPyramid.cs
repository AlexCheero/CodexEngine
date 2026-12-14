using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// A depth pyramid (Hi-Z) for occlusion culling on the GPU (<see cref="GpuInstanceCulling.SetOcclusion"/>). <see cref="Build"/>
/// dispatches Shaders/DepthPyramid.slang over a picture's eye depth (the depth along the view axis in the texture's alpha,
/// world units, as <see cref="ScreenSpaceAmbientOcclusion.Surfaces"/> holds it; depth grows away from the eye, and the sky's
/// <see cref="ScreenSpaceAmbientOcclusion.SkyDepth"/> lies beyond everything): the first level is half the picture's size,
/// each next level half the one before, down to one texel, and every texel keeps the farthest depth under it. The pyramid
/// remembers the view and projection the picture was drawn with, so a later frame can test its spheres against it.
/// <para>
/// One dispatch per level, each ending with a full barrier. Build before the frame's first render pass (a dispatch ends the
/// current pass), while the source is not a bound render target. The buffer grows to the largest picture and is kept.
/// Storage binding 12 and texture slot 0 are used during <see cref="Build"/> and left empty after it.
/// </para>
/// </summary>
public sealed class DepthPyramid : IDisposable
{
    /// <summary>The most levels (InstanceCulling.slang's OcclusionLevels): pictures up to 65536 pixels wide.</summary>
    public const int MaxLevels = 16;
    internal const int Binding = 12;
    const int SourceSlot = 0, Threads = 8;

    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly EffectPass fromDepth, fromLevel;
    readonly EffectParameter source, step, size;
    readonly Vector4[] levels = new Vector4[MaxLevels];
    StorageBuffer buffer;
    int levelCount, width, height;
    Matrix view, projection;
    bool valid;

    public DepthPyramid(GraphicsDevice gpu)
    {
        this.gpu = gpu ?? throw new ArgumentNullException(nameof(gpu));
        using (var stream = typeof(DepthPyramid).Assembly.GetManifestResourceStream("CodexEngine.Rendering.DepthPyramid.cfx")
            ?? throw new InvalidOperationException("DepthPyramid.cfx is not embedded in CodexEngine.Rendering"))
        {
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            effect = new Effect(gpu, bytes);
        }
        fromDepth = effect.Techniques["FromDepth"].Passes[0];
        fromLevel = effect.Techniques["FromLevel"].Passes[0];
        source = effect.Parameters["PyramidSource"];
        step = effect.Parameters["PyramidStep"];
        size = effect.Parameters["PyramidSize"];
    }

    /// <summary>Whether a pyramid was built since the last <see cref="Invalidate"/>.</summary>
    public bool Valid => valid && buffer != null;
    /// <summary>The source picture's size in pixels.</summary>
    public int Width => width;
    public int Height => height;
    /// <summary>The number of levels.</summary>
    public int Levels => levelCount;
    /// <summary>Every level, one after another (floats).</summary>
    public StorageBuffer Buffer => buffer;
    /// <summary>The view and projection the source picture was drawn with.</summary>
    public Matrix View => view;
    public Matrix Projection => projection;
    /// <summary>Per level: its first float in <see cref="Buffer"/>, its width and its height (<see cref="Levels"/> of them).</summary>
    public ReadOnlySpan<Vector4> LevelTable => levels.AsSpan(0, levelCount);

    /// <summary>Forgets the pyramid (a cut to another view): nothing is tested against it until the next <see cref="Build"/>.</summary>
    public void Invalidate() => valid = false;

    /// <summary>
    /// Builds the pyramid from <paramref name="eyeDepth"/> (eye depth in alpha), drawn with <paramref name="sourceView"/> and
    /// <paramref name="sourceProjection"/> (the projection without any sub-pixel jitter).
    /// </summary>
    public void Build(Texture2D eyeDepth, in Matrix sourceView, in Matrix sourceProjection)
    {
        ArgumentNullException.ThrowIfNull(eyeDepth);
        int w = eyeDepth.Width, h = eyeDepth.Height;
        int lw = w, lh = h, total = 0, n = 0;
        do
        {
            lw = (lw + 1) / 2; lh = (lh + 1) / 2;
            levels[n++] = new Vector4(total, lw, lh, 0);
            total += lw * lh;
        } while ((lw > 1 || lh > 1) && n < MaxLevels);
        if (buffer == null || buffer.SizeInBytes < total * 4)
        {
            buffer?.Dispose();
            buffer = new StorageBuffer(gpu, Math.Max(total * 4 * 5 / 4, 256), false, false);
        }
        levelCount = n; width = w; height = h;
        view = sourceView; projection = sourceProjection;

        gpu.SetStorageBuffer(Binding, buffer);
        source.SetValue(eyeDepth);
        int sw = w, sh = h, from = 0;
        for (int k = 0; k < n; k++)
        {
            var level = levels[k];
            int dw = (int) level.Y, dh = (int) level.Z;
            step.SetValue(new Vector4(sw, sh, from, level.X));
            size.SetValue(new Vector4(dw, dh, 0, 0));
            (k == 0 ? fromDepth : fromLevel).Dispatch((dw + Threads - 1) / Threads, (dh + Threads - 1) / Threads);
            sw = dw; sh = dh; from = (int) level.X;
        }
        gpu.SetStorageBuffer(Binding, (StorageBuffer) null);
        // The source becomes a render target again later in the frame: no slot keeps it bound.
        gpu.Textures[SourceSlot] = null;
        valid = true;
    }

    public void Dispose()
    {
        effect.Dispose();
        buffer?.Dispose();
    }
}
