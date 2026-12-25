using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// Heights made from up to three colour images, in the red, green and blue of one texture (a ground's detail layers): each image's
/// luminance blurred a little, for images that have their light and shade painted in. Sixteen bits a channel: the shader takes the
/// normal from differences between neighbouring texels, which eight bits would band. One texture and one sampler for all three. Its
/// levels are box-filtered averages. Built once, at load; the images tile.
/// </summary>
public static class ReliefTexture
{
    /// <summary>The heights texture, or null (with a line to <paramref name="report"/>, but for a missing file) when an image is missing, they
    /// differ in size, a side is no power of two, or the device has no 16-bit RGBA textures.</summary>
    /// <param name="paths">One to three image files (PNG and what else the framework reads).</param>
    public static Texture2D FromColours(GraphicsDevice gpu, string[] paths, Action<string> report = null)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(paths.Length, 3);
        int width = 0, height = 0;
        var layers = new float[paths.Length][];
        for (int l = 0; l < paths.Length; l++)
        {
            string path = paths[l];
            if (!File.Exists(path)) return null;
            byte[] pixels;
            int w, h;
            using (var stream = File.OpenRead(path)) Texture2D.TextureDataFromStreamEXT(stream, out w, out h, out pixels);
            if (l == 0) { width = w; height = h; }
            else if (w != width || h != height) { report?.Invoke($"{Path.GetFileNameWithoutExtension(path)} is {w} x {h}, not {width} x {height} as the first layer: no relief."); return null; }
            var luminance = new float[w * h];
            for (int i = 0; i < luminance.Length; i++)
                luminance[i] = (.2126f * pixels[i * 4] + .7152f * pixels[i * 4 + 1] + .0722f * pixels[i * 4 + 2]) / 255f;
            layers[l] = Blur(luminance, w, h, Math.Max(1, (int)MathF.Round(1.2f * MathF.Max(w, h) / 512f)));
        }
        if (width == 0) return null;
        if ((width & (width - 1)) != 0 || (height & (height - 1)) != 0) { report?.Invoke($"{Path.GetFileNameWithoutExtension(paths[0])} is {width} x {height}, no powers of two: no relief."); return null; }
        Texture2D texture;
        try { texture = new Texture2D(gpu, width, height, true, SurfaceFormat.Rgba64); }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            report?.Invoke("the device has no 16-bit RGBA textures: no relief. " + e.Message);
            return null;
        }
        int lw = width, lh = height;
        for (int level = 0; level < texture.LevelCount; level++)
        {
            var data = new ushort[lw * lh * 4];
            for (int i = 0; i < lw * lh; i++)
            {
                for (int l = 0; l < 3; l++) data[i * 4 + l] = l < layers.Length ? (ushort)(Math.Clamp(layers[l][i], 0, 1) * 65535 + .5f) : (ushort)0;
                data[i * 4 + 3] = 65535;
            }
            texture.SetData(level, null, data, 0, data.Length);
            if (lw == 1 && lh == 1) break;
            int nw = Math.Max(1, lw / 2), nh = Math.Max(1, lh / 2);
            for (int l = 0; l < layers.Length; l++) layers[l] = Halve(layers[l], lw, lh, nw, nh);
            lw = nw; lh = nh;
        }
        return texture;
    }

    /// <summary>A box blur of the given radius applied three times (close to a Gaussian), edges wrapped as the images tile.</summary>
    private static float[] Blur(float[] a, int w, int h, int radius)
    {
        var scratch = new float[a.Length];
        float scale = 1f / (2 * radius + 1);
        for (int pass = 0; pass < 3; pass++)
        {
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float sum = 0;
                    for (int d = -radius; d <= radius; d++) sum += a[y * w + ((x + d) % w + w) % w];
                    scratch[y * w + x] = sum * scale;
                }
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float sum = 0;
                    for (int d = -radius; d <= radius; d++) sum += scratch[((y + d) % h + h) % h * w + x];
                    a[y * w + x] = sum * scale;
                }
        }
        return a;
    }

    private static float[] Halve(float[] a, int w, int h, int nw, int nh)
    {
        var o = new float[nw * nh];
        for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++)
            {
                int x0 = Math.Min(x * 2, w - 1), x1 = Math.Min(x * 2 + 1, w - 1), y0 = Math.Min(y * 2, h - 1), y1 = Math.Min(y * 2 + 1, h - 1);
                o[y * nw + x] = (a[y0 * w + x0] + a[y0 * w + x1] + a[y1 * w + x0] + a[y1 * w + x1]) * .25f;
            }
        return o;
    }
}
