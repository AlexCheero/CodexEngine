using System.Numerics;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>What a source image holds. It decides how the smaller levels are averaged and whether the image is compressed.</summary>
public enum TextureUse
{
    /// <summary>
    /// Display-encoded colour with optional coverage in alpha. Levels average linear light, and a power-of-two
    /// image is stored as BC7: a quarter of the memory and of the bytes each sample pulls in. A PNG keeps the
    /// colour it holds under zero alpha, which filtering blends into the rim of a cutout.
    /// </summary>
    Colour,
    /// <summary>A number per channel: normals, masks, blend weights. Levels average the stored values.</summary>
    Data,
    /// <summary>RGBM radiance (rgb × alpha × 8), as baked lightmaps store it. Levels average the decoded light.</summary>
    Radiance,
    /// <summary>A tangent-space normal map. Levels average the directions and give each its full length again.</summary>
    Normal
}

/// <summary>How a content step wants a texture made (<see cref="TexturePreparation.Build(byte[], int, int, in TextureOptions)"/>).</summary>
public struct TextureOptions
{
    public TextureUse Use;
    /// <summary>The longest side; larger images are halved until they fit. 0: no limit.</summary>
    public int MaxSize;
    /// <summary>Smaller levels down to one texel.</summary>
    public bool Mips;
    /// <summary>BC7. An image whose sides are no powers of two is first resized to the nearest ones.</summary>
    public bool Compress;
    /// <summary>1 to 4: this channel alone, red to alpha, is kept, in red, green and blue. 0: all as they are.</summary>
    public int Channel;
    /// <summary>For a normal map with y down the picture (DirectX): turns green round.</summary>
    public bool FlipGreen;
    /// <summary>Above 0: alpha is a cutout tested against this, and each smaller level keeps the share that passes, so foliage does not thin out far away.</summary>
    public float KeepCoverage;

    public TextureOptions(TextureUse use) { Use = use; Mips = Compress = true; }
}

/// <summary>An image decoded and filtered off the game thread, ready for <see cref="Create"/>.</summary>
public sealed class PreparedTexture
{
    public int Width { get; init; }
    public int Height { get; init; }
    public SurfaceFormat Format { get; init; }
    /// <summary>The full chain, largest first.</summary>
    public byte[][] Levels { get; init; }

    /// <summary>
    /// Uploads the levels no longer than <paramref name="maxSize"/> on their longest side, and always the last one.
    /// Call on the thread that owns the device.
    /// </summary>
    public Texture2D Create(GraphicsDevice gpu, int maxSize = int.MaxValue)
    {
        int first = 0;
        while (first < Levels.Length - 1 && Math.Max(Width, Height) >> first > maxSize) first++;
        var texture = new Texture2D(gpu, Math.Max(1, Width >> first), Math.Max(1, Height >> first), Levels.Length - first > 1, Format);
        try { for (int i = first; i < Levels.Length; i++) texture.SetData(i - first, null, Levels[i], 0, Levels[i].Length); }
        catch { texture.Dispose(); throw; }
        return texture;
    }

    /// <summary>
    /// Writes the engine's .btex: width, height, format (1, 3 and 5: DXT; 7: BC7; 0: RGBA8, not compressed), level count, then each
    /// level's length and bytes.
    /// </summary>
    public void Write(Stream to)
    {
        using var w = new BinaryWriter(to, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(Width); w.Write(Height);
        w.Write(Format switch { SurfaceFormat.Color => 0, SurfaceFormat.Dxt1 => 1, SurfaceFormat.Dxt3 => 3, SurfaceFormat.Dxt5 => 5, SurfaceFormat.Bc7EXT => 7, _ => throw new InvalidOperationException($"a .btex holds no {Format}") });
        w.Write(Levels.Length);
        foreach (var level in Levels) { w.Write(level.Length); w.Write(level); }
    }

    /// <summary>Reads a .btex, leaving out the levels longer than <paramref name="maxSize"/> while smaller ones follow. Safe on any thread.</summary>
    public static PreparedTexture Read(string path, int maxSize = int.MaxValue)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        try
        {
            int width = r.ReadInt32(), height = r.ReadInt32();
            var format = FormatOf(r.ReadInt32(), path);
            int count = r.ReadInt32();
            if (width < 1 || height < 1 || count is < 1 or > 32) throw new InvalidDataException("Not a texture: " + path);
            int first = 0;
            while (first < count - 1 && Math.Max(width, height) >> first > maxSize) first++;
            var levels = new byte[count - first][];
            for (int i = 0; i < count; i++)
            {
                int length = r.ReadInt32();
                if (length < 0 || length > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException("Incomplete texture: " + path);
                if (i < first) r.BaseStream.Seek(length, SeekOrigin.Current);
                else r.BaseStream.ReadExactly(levels[i - first] = new byte[length]);
            }
            return new PreparedTexture { Width = Math.Max(1, width >> first), Height = Math.Max(1, height >> first), Format = format, Levels = levels };
        }
        catch (EndOfStreamException e) { throw new InvalidDataException("Incomplete texture: " + path, e); }
    }

    /// <summary>The format a .btex's third number stands for.</summary>
    internal static SurfaceFormat FormatOf(int code, string name) => code switch
    {
        0 => SurfaceFormat.Color, 1 => SurfaceFormat.Dxt1, 3 => SurfaceFormat.Dxt3, 5 => SurfaceFormat.Dxt5, 7 => SurfaceFormat.Bc7EXT,
        _ => throw new InvalidDataException("Not a texture this reads: " + name)
    };
}

/// <summary>
/// Turns PNG and JPEG sources into GPU textures without a content step: decode, build the levels in the space
/// that averages correctly, compress colour maps and keep the compressed result on disk for the next run.
/// Every method is safe to call from asset workers.
/// </summary>
public static class TexturePreparation
{
    // Part of every cache name. Raise it when the level filter or the encoder changes its output.
    const int Version = 6;

    /// <summary>
    /// Prepares <paramref name="path"/>. With a <paramref name="cacheDirectory"/>, a compressed image is read from
    /// there when its source is unchanged (same name, size and write time) and written there otherwise.
    /// </summary>
    public static PreparedTexture Prepare(string path, TextureUse use, string cacheDirectory = null)
    {
        string cached = null;
        if (cacheDirectory != null && use == TextureUse.Colour)
        {
            cached = CachePath(path, cacheDirectory);
            if (File.Exists(cached))
            {
                // A file another process is still writing, or one cut short, is simply prepared again.
                try { return Read(cached); }
                catch (Exception e) when (e is IOException or InvalidDataException) { }
            }
        }
        int width, height; byte[] pixels;
        if (!Png.TryRead(path, out width, out height, out pixels))
            using (var stream = File.OpenRead(path)) Texture2D.TextureDataFromStreamEXT(stream, out width, out height, out pixels);
        var texture = Build(pixels, width, height, use);
        if (cached != null && texture.Format == SurfaceFormat.Bc7EXT)
        {
            try { Write(cached, texture); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return texture;
    }

    /// <summary>
    /// <see cref="Prepare"/> and <see cref="PreparedTexture.Create"/> in one step, for the thread that owns the device: a compressed
    /// image found in <paramref name="cacheDirectory"/> is uploaded level by level from scratch rented from the shared array pool, and
    /// the levels larger than <paramref name="maxSize"/> are skipped unread, so loading a texture mid-game leaves no level arrays for
    /// the collector. Otherwise it is prepared and created as before (and written to the cache).
    /// </summary>
    public static Texture2D Load(GraphicsDevice gpu, string path, TextureUse use, string cacheDirectory, int maxSize = int.MaxValue)
    {
        if (cacheDirectory != null && use == TextureUse.Colour)
        {
            string cached = CachePath(path, cacheDirectory);
            if (File.Exists(cached))
            {
                try { return Upload(gpu, cached, maxSize); }
                catch (Exception e) when (e is IOException or InvalidDataException) { }
            }
        }
        return Prepare(path, use, cacheDirectory).Create(gpu, maxSize);
    }

    static string CachePath(string path, string cacheDirectory)
    {
        var info = new FileInfo(path);
        return Path.Combine(cacheDirectory, $"{info.Name.Replace('.', '-')}-{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}-{Version}.btex");
    }

    // Read and Create of a cached .btex without the level arrays: the same levels uploaded, through pooled scratch.
    static Texture2D Upload(GraphicsDevice gpu, string path, int maxSize)
    {
        // No stream buffer: each level is read whole, straight into the scratch.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        using var r = new BinaryReader(stream);
        int width = r.ReadInt32(), height = r.ReadInt32();
        if (r.ReadInt32() != 7) throw new InvalidDataException("Not a BC7 texture: " + path);
        int count = r.ReadInt32();
        if (count != BitOperations.Log2((uint)Math.Max(width, height)) + 1) throw new InvalidDataException("Incomplete texture: " + path);
        int first = 0;
        while (first < count - 1 && Math.Max(width, height) >> first > maxSize) first++;
        var texture = new Texture2D(gpu, Math.Max(1, width >> first), Math.Max(1, height >> first), count - first > 1, SurfaceFormat.Bc7EXT);
        var pool = System.Buffers.ArrayPool<byte>.Shared;
        byte[] scratch = null;
        try
        {
            for (int i = 0; i < count; i++)
            {
                int length = r.ReadInt32();
                if (length < 0) throw new InvalidDataException("Incomplete texture: " + path);
                if (i < first) { stream.Seek(length, SeekOrigin.Current); continue; }
                if (scratch == null || scratch.Length < length) { if (scratch != null) pool.Return(scratch); scratch = pool.Rent(Math.Max(1, length)); }
                try { stream.ReadExactly(scratch, 0, length); }
                catch (EndOfStreamException) { throw new InvalidDataException("Incomplete texture: " + path); }
                texture.SetData(i - first, null, scratch, 0, length);
            }
        }
        catch { texture.Dispose(); throw; }
        finally { if (scratch != null) pool.Return(scratch); }
        return texture;
    }

    /// <summary>Builds the level chain for RGBA8 pixels. The array becomes the first level of an uncompressed result.</summary>
    public static PreparedTexture Build(byte[] rgba, int width, int height, TextureUse use)
    {
        int count = BitOperations.Log2((uint)Math.Max(width, height)) + 1;
        bool compress = use == TextureUse.Colour && width >= 4 && height >= 4 &&
            BitOperations.IsPow2(width) && BitOperations.IsPow2(height);
        var levels = new byte[count][];
        levels[0] = compress ? Bc7.Encode(rgba, width, height) : rgba;
        float[] light = null;
        int w = width, h = height;
        for (int level = 1; level < count; level++)
        {
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            light = light == null ? HalveSource(rgba, w, h, nw, nh, use) : Halve(light, w, h, nw, nh);
            w = nw; h = nh;
            var stored = Store(light, w * h, use);
            levels[level] = compress ? Bc7.Encode(stored, w, h) : stored;
        }
        return new PreparedTexture { Width = width, Height = height, Format = compress ? SurfaceFormat.Bc7EXT : SurfaceFormat.Color, Levels = levels };
    }

    /// <summary>
    /// The same levels stored as BC7: for an uncompressed RGBA8 chain (a <see cref="TextureUse.Data"/> map, whose levels were
    /// averaged as stored values) with power-of-two sides of at least 4. A quarter of the memory; mode 5 and 6 blocks fit
    /// smooth data such as normals and masks closely. Anything else comes back unchanged.
    /// </summary>
    public static PreparedTexture Compress(PreparedTexture texture)
    {
        if (texture.Format != SurfaceFormat.Color || texture.Width < 4 || texture.Height < 4 ||
            !BitOperations.IsPow2(texture.Width) || !BitOperations.IsPow2(texture.Height))
            return texture;
        var levels = new byte[texture.Levels.Length][];
        for (int i = 0; i < levels.Length; i++)
            levels[i] = Bc7.Encode(texture.Levels[i], Math.Max(1, texture.Width >> i), Math.Max(1, texture.Height >> i));
        return new PreparedTexture { Width = texture.Width, Height = texture.Height, Format = SurfaceFormat.Bc7EXT, Levels = levels };
    }

    /// <summary>
    /// The same with everything a content step can ask for: a size limit, one channel, compression of any use, levels or none. The
    /// pixels are RGBA8; the array may be changed. Safe on any thread.
    /// </summary>
    public static PreparedTexture Build(byte[] rgba, int width, int height, in TextureOptions options)
    {
        var use = options.Use;
        if (options.Channel is >= 1 and <= 4)
            for (int i = 0, from = options.Channel - 1; i < rgba.Length; i += 4)
            {
                byte v = rgba[i + from];
                rgba[i] = rgba[i + 1] = rgba[i + 2] = v; rgba[i + 3] = 255;
            }
        if (options.FlipGreen) for (int i = 1; i < rgba.Length; i += 4) rgba[i] = (byte)(255 - rgba[i]);
        if (options.Compress && (!BitOperations.IsPow2(width) || !BitOperations.IsPow2(height) || width < 4 || height < 4))
        {
            int w = Nearest(width), h = Nearest(height);
            rgba = Store(Resize(rgba, width, height, w, h, use), w * h, use);
            (width, height) = (w, h);
        }
        while (options.MaxSize > 0 && Math.Max(width, height) > options.MaxSize && Math.Max(width, height) > 1)
        {
            int w = Math.Max(1, width / 2), h = Math.Max(1, height / 2);
            // (a compressed image keeps whole blocks)
            if (options.Compress && Math.Min(w, h) < 4) break;
            rgba = Store(HalveSource(rgba, width, height, w, h, use), w * h, use);
            (width, height) = (w, h);
        }

        int count = options.Mips ? BitOperations.Log2((uint)Math.Max(width, height)) + 1 : 1;
        var levels = new byte[count][];
        levels[0] = options.Compress ? Bc7.Encode(rgba, width, height) : rgba;
        float covered = options.KeepCoverage > 0 ? Coverage(rgba, options.KeepCoverage, 1) : 0;
        float[] light = null;
        for (int level = 1, w = width, h = height; level < count; level++)
        {
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            light = light == null ? HalveSource(rgba, w, h, nw, nh, use) : Halve(light, w, h, nw, nh);
            w = nw; h = nh;
            var stored = Store(light, w * h, use);
            // (the stored level only: the next one averages what was there)
            if (covered > 0) KeepCovered(stored, options.KeepCoverage, covered);
            levels[level] = options.Compress ? Bc7.Encode(stored, w, h) : stored;
        }
        return new PreparedTexture { Width = width, Height = height, Format = options.Compress ? SurfaceFormat.Bc7EXT : SurfaceFormat.Color, Levels = levels };
    }

    /// <summary>The power of two nearest to a side, at least 4.</summary>
    static int Nearest(int side)
    {
        int below = 1 << BitOperations.Log2((uint)side);
        return Math.Max(4, side - below < below * 2 - side ? below : below * 2);
    }

    /// <summary>The share of texels whose alpha, scaled, passes a cutoff.</summary>
    static float Coverage(byte[] rgba, float cutoff, float scale)
    {
        int passed = 0;
        for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] / 255f * scale >= cutoff) passed++;
        return passed / (rgba.Length / 4f);
    }

    /// <summary>Scales a level's alpha until the wanted share passes.</summary>
    static void KeepCovered(byte[] rgba, float cutoff, float wanted)
    {
        float low = 0, high = 8;
        for (int i = 0; i < 12; i++) { float middle = (low + high) / 2; if (Coverage(rgba, cutoff, middle) < wanted) low = middle; else high = middle; }
        for (int i = 3; i < rgba.Length; i += 4) rgba[i] = (byte)Math.Min(255, rgba[i] * high + .5f);
    }

    /// <summary>
    /// RGBA8 pixels at another size, in the space their use averages in: each new texel is the mean of those it covers, or lies between
    /// the nearest two where the image grows.
    /// </summary>
    static float[] Resize(byte[] rgba, int w, int h, int nw, int nh, TextureUse use)
    {
        var colour = use == TextureUse.Colour ? DisplayToLinear : Unit;
        var across = new float[nw * h * 4];
        for (int x = 0; x < nw; x++)
        {
            var (first, last, from, to) = Covered(x, w, nw);
            for (int s = first; s <= last; s++)
            {
                float share = Share(s, first, last, from, to, w >= nw);
                if (share == 0) continue;
                int column = Math.Clamp(s, 0, w - 1);
                for (int y = 0; y < h; y++)
                {
                    int i = (y * w + column) * 4, o = (y * nw + x) * 4;
                    float a = Unit[rgba[i + 3]], scale = use == TextureUse.Radiance ? a * 8 : 1;
                    across[o] += colour[rgba[i]] * scale * share; across[o + 1] += colour[rgba[i + 1]] * scale * share;
                    across[o + 2] += colour[rgba[i + 2]] * scale * share; across[o + 3] += (use == TextureUse.Radiance ? 1 : a) * share;
                }
            }
        }
        if (h == nh) return across;
        var result = new float[nw * nh * 4];
        for (int y = 0; y < nh; y++)
        {
            var (first, last, from, to) = Covered(y, h, nh);
            for (int s = first; s <= last; s++)
            {
                float share = Share(s, first, last, from, to, h >= nh);
                if (share == 0) continue;
                int i = Math.Clamp(s, 0, h - 1) * nw * 4, o = y * nw * 4;
                for (int k = 0; k < nw * 4; k++) result[o + k] += across[i + k] * share;
            }
        }
        return result;

        // Shrinking: the source texels under the new one. Growing: the two whose middles lie round its middle.
        static (int First, int Last, float From, float To) Covered(int at, int size, int wanted)
        {
            float step = (float)size / wanted;
            if (size >= wanted) { float from = at * step, to = from + step; return ((int)from, Math.Min(size, (int)MathF.Ceiling(to - 1e-4f)) - 1, from, to); }
            float middle = (at + .5f) * step - .5f;
            int first = (int)MathF.Floor(middle);
            return (first, first + 1, middle, step);
        }
        static float Share(int s, int first, int last, float from, float to, bool shrinks)
        {
            if (shrinks) return Math.Max(0, (Math.Min(s + 1, to) - Math.Max(s, from)) / (to - from));
            float t = from - first;
            return s == first ? 1 - t : t;
        }
    }

    /// <summary>
    /// An image file's pixels as RGBA8: PNG of 8 or 16 bits a channel with the colour under zero alpha as it is, and what the
    /// framework's decoder reads (JPEG, TGA, BMP, PNG with a palette). Safe on any thread.
    /// </summary>
    public static byte[] Decode(byte[] file, out int width, out int height)
    {
        if (CodexEngine.Runtime.PngImage.TryDecode(file, out var image))
        {
            (width, height) = (image.Width, image.Height);
            if (image.Channels == 4 && image.BitDepth == 8) return image.Data;
            var rgba = new byte[width * height * 4];
            int size = image.BitDepth / 8, pixel = image.Channels * size;
            // (16 bits: the high byte, which is stored first)
            for (int from = 0, to = 0; to < rgba.Length; from += pixel, to += 4)
            {
                bool grey = image.Channels < 3;
                rgba[to] = image.Data[from]; rgba[to + 1] = image.Data[grey ? from : from + size]; rgba[to + 2] = image.Data[grey ? from : from + 2 * size];
                rgba[to + 3] = image.Channels switch { 2 => image.Data[from + size], 4 => image.Data[from + 3 * size], _ => 255 };
            }
            return rgba;
        }
        using var stream = new MemoryStream(file);
        Texture2D.TextureDataFromStreamEXT(stream, out width, out height, out var pixels);
        return pixels;
    }

    static readonly float[] DisplayToLinear = Table(c => c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f));
    static readonly float[] Unit = Table(c => c);
    static float[] Table(Func<float, float> f) { var t = new float[256]; for (int i = 0; i < 256; i++) t[i] = f(i / 255f); return t; }

    // The first halving reads the source bytes, so the largest level never exists as floats.
    static float[] HalveSource(byte[] rgba, int w, int h, int nw, int nh, TextureUse use)
    {
        var result = new float[nw * nh * 4];
        var colour = use == TextureUse.Colour ? DisplayToLinear : Unit;
        Span<float> texel = stackalloc float[16];
        for (int y = 0; y < nh; y++)
        {
            int row0 = Math.Min(2 * y, h - 1) * w, row1 = Math.Min(2 * y + 1, h - 1) * w;
            for (int x = 0; x < nw; x++)
            {
                int x0 = Math.Min(2 * x, w - 1), x1 = Math.Min(2 * x + 1, w - 1);
                for (int k = 0; k < 4; k++)
                {
                    int s = ((k < 2 ? row0 : row1) + ((k & 1) == 0 ? x0 : x1)) * 4;
                    float a = Unit[rgba[s + 3]];
                    // Radiance leaves its multiplier here and averages as plain light with full weight.
                    float scale = use == TextureUse.Radiance ? a * 8 : 1;
                    texel[k * 4] = colour[rgba[s]] * scale; texel[k * 4 + 1] = colour[rgba[s + 1]] * scale;
                    texel[k * 4 + 2] = colour[rgba[s + 2]] * scale; texel[k * 4 + 3] = use == TextureUse.Radiance ? 1 : a;
                }
                Average(texel, result.AsSpan((y * nw + x) * 4, 4));
            }
        }
        return result;
    }

    static float[] Halve(float[] source, int w, int h, int nw, int nh)
    {
        var result = new float[nw * nh * 4];
        Span<float> texel = stackalloc float[16];
        for (int y = 0; y < nh; y++)
        {
            int row0 = Math.Min(2 * y, h - 1) * w, row1 = Math.Min(2 * y + 1, h - 1) * w;
            for (int x = 0; x < nw; x++)
            {
                int x0 = Math.Min(2 * x, w - 1), x1 = Math.Min(2 * x + 1, w - 1);
                source.AsSpan((row0 + x0) * 4, 4).CopyTo(texel); source.AsSpan((row0 + x1) * 4, 4).CopyTo(texel[4..]);
                source.AsSpan((row1 + x0) * 4, 4).CopyTo(texel[8..]); source.AsSpan((row1 + x1) * 4, 4).CopyTo(texel[12..]);
                Average(texel, result.AsSpan((y * nw + x) * 4, 4));
            }
        }
        return result;
    }

    // A plain box: colour under zero alpha takes part like any other.
    static void Average(ReadOnlySpan<float> texel, Span<float> result)
    {
        for (int c = 0; c < 4; c++) result[c] = (texel[c] + texel[4 + c] + texel[8 + c] + texel[12 + c]) * .25f;
    }

    static byte[] Store(float[] light, int texels, TextureUse use)
    {
        var bytes = new byte[texels * 4];
        static byte Byte(float v) => (byte)Math.Clamp((int)(v * 255 + .5f), 0, 255);
        static float Display(float c) => c <= .0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - .055f;
        for (int i = 0; i < texels * 4; i += 4)
        {
            float r = light[i], g = light[i + 1], b = light[i + 2];
            if (use == TextureUse.Colour) { bytes[i] = Byte(Display(r)); bytes[i + 1] = Byte(Display(g)); bytes[i + 2] = Byte(Display(b)); bytes[i + 3] = Byte(light[i + 3]); }
            else if (use == TextureUse.Normal)
            {
                var n = new System.Numerics.Vector3(r * 2 - 1, g * 2 - 1, b * 2 - 1);
                float length = n.Length();
                n = length > 1e-4f ? n / length : System.Numerics.Vector3.UnitZ;
                bytes[i] = Byte(n.X * .5f + .5f); bytes[i + 1] = Byte(n.Y * .5f + .5f); bytes[i + 2] = Byte(n.Z * .5f + .5f); bytes[i + 3] = Byte(light[i + 3]);
            }
            else if (use == TextureUse.Data) { bytes[i] = Byte(r); bytes[i + 1] = Byte(g); bytes[i + 2] = Byte(b); bytes[i + 3] = Byte(light[i + 3]); }
            else
            {
                // The multiplier rounds up so the colour it scales stays within one.
                int m = Math.Clamp((int)MathF.Ceiling(MathF.Max(r, MathF.Max(g, b)) / 8 * 255), 1, 255);
                float inverse = 255f / (m * 8);
                bytes[i] = Byte(r * inverse); bytes[i + 1] = Byte(g * inverse); bytes[i + 2] = Byte(b * inverse); bytes[i + 3] = (byte)m;
            }
        }
        return bytes;
    }

    // The engine's .btex layout: width, height, block format (7 is BC7), level count, then each level's length and bytes.
    static PreparedTexture Read(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        int width = r.ReadInt32(), height = r.ReadInt32();
        if (r.ReadInt32() != 7) throw new InvalidDataException("Not a BC7 texture: " + path);
        var levels = new byte[r.ReadInt32()][];
        if (levels.Length != BitOperations.Log2((uint)Math.Max(width, height)) + 1) throw new InvalidDataException("Incomplete texture: " + path);
        for (int i = 0; i < levels.Length; i++)
        {
            levels[i] = new byte[r.ReadInt32()];
            try { r.BaseStream.ReadExactly(levels[i]); }
            catch (EndOfStreamException) { throw new InvalidDataException("Incomplete texture: " + path); }
        }
        return new PreparedTexture { Width = width, Height = height, Format = SurfaceFormat.Bc7EXT, Levels = levels };
    }

    static void Write(string path, PreparedTexture texture)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        // Workers of two processes may prepare the same image. Each writes its own file and moves it into place whole.
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temporary)) texture.Write(file);
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
}

/// <summary>
/// A BC7 encoder for the two one-subset modes. Mode 6 fits one line through a 4×4 block's RGBA values, with 7-bit
/// endpoints and a 4-bit weight per texel. Mode 5 fits colour and alpha apart, each with a 2-bit weight, and wins
/// where the two vary independently: the rim of a cutout, or a mask kept in alpha. A block costs about a
/// microsecond; images whose blocks hold unrelated colour pairs would want the partitioned modes on top.
/// </summary>
static class Bc7
{
    static ReadOnlySpan<byte> Weights => [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];
    static ReadOnlySpan<byte> CoarseWeights => [0, 21, 43, 64];

    public static byte[] Encode(byte[] rgba, int width, int height)
    {
        int across = Math.Max(1, (width + 3) / 4), down = Math.Max(1, (height + 3) / 4);
        var output = new byte[across * down * 16];
        Span<float> block = stackalloc float[64];
        for (int by = 0; by < down; by++)
        for (int bx = 0; bx < across; bx++)
        {
            // Levels smaller than a block repeat their edge texels.
            for (int y = 0; y < 4; y++)
            {
                int row = Math.Min(by * 4 + y, height - 1) * width;
                for (int x = 0; x < 4; x++)
                {
                    int s = (row + Math.Min(bx * 4 + x, width - 1)) * 4, d = (y * 4 + x) * 4;
                    block[d] = rgba[s]; block[d + 1] = rgba[s + 1]; block[d + 2] = rgba[s + 2]; block[d + 3] = rgba[s + 3];
                }
            }
            EncodeBlock(block, output.AsSpan((by * across + bx) * 16, 16));
        }
        return output;
    }

    static void EncodeBlock(Span<float> p, Span<byte> output)
    {
        Span<float> mean = stackalloc float[4], axis = stackalloc float[4], next = stackalloc float[4];
        Span<float> first = stackalloc float[4], second = stackalloc float[4];
        Span<float> covariance = stackalloc float[16];
        for (int i = 0; i < 64; i += 4) { mean[0] += p[i]; mean[1] += p[i + 1]; mean[2] += p[i + 2]; mean[3] += p[i + 3]; }
        for (int c = 0; c < 4; c++) mean[c] *= 1f / 16;
        for (int i = 0; i < 64; i += 4)
            for (int a = 0; a < 4; a++)
            {
                float da = p[i + a] - mean[a];
                for (int b = a; b < 4; b++) covariance[a * 4 + b] += da * (p[i + b] - mean[b]);
            }
        for (int a = 1; a < 4; a++) for (int b = 0; b < a; b++) covariance[a * 4 + b] = covariance[b * 4 + a];

        Span<int> e0 = stackalloc int[4], e1 = stackalloc int[4], t0 = stackalloc int[4], t1 = stackalloc int[4];
        Span<int> index = stackalloc int[16], trial = stackalloc int[16];
        ulong lower = 0, upper = 0; int position = 0;
        int widest = 0;
        for (int c = 1; c < 4; c++) if (covariance[c * 5] > covariance[widest * 5]) widest = c;
        if (covariance[widest * 5] < .5f)
        {
            // One colour: both endpoints hold it and every weight is zero.
            Quantize(mean, e0, 4); e0.CopyTo(e1); index.Clear();
        }
        else
        {
            float error = Fit(p, mean, covariance, 4, Weights, e0, e1, index, t0, t1, trial, axis, next, first, second);
            if (covariance[15] >= .5f)
            {
                // Alpha varies, so try colour and alpha on separate lines and keep whichever leaves less error.
                Span<int> c0 = stackalloc int[4], c1 = stackalloc int[4], colourIndex = stackalloc int[16], alphaIndex = stackalloc int[16];
                float apart = covariance[0] + covariance[5] + covariance[10] < .5f ? Flat(p, mean, c0, c1, colourIndex)
                    : Fit(p, mean, covariance, 3, CoarseWeights, c0, c1, colourIndex, t0, t1, trial, axis, next, first, second);
                int a0 = 255, a1 = 0;
                for (int i = 3; i < 64; i += 4) { a0 = Math.Min(a0, (int)p[i]); a1 = Math.Max(a1, (int)p[i]); }
                for (int i = 0; i < 16; i++)
                {
                    int k = Math.Clamp((int)((p[i * 4 + 3] - a0) * 3 / (a1 - a0) + .5f), 0, 3), w = CoarseWeights[k];
                    float delta = ((a0 * (64 - w) + a1 * w + 32) >> 6) - p[i * 4 + 3];
                    alphaIndex[i] = k; apart += delta * delta;
                }
                if (apart < error)
                {
                    // Each set of weights keeps its first texel in the lower half, as below.
                    if (colourIndex[0] >= 2)
                    {
                        for (int c = 0; c < 3; c++) (c0[c], c1[c]) = (c1[c], c0[c]);
                        for (int i = 0; i < 16; i++) colourIndex[i] = 3 - colourIndex[i];
                    }
                    if (alphaIndex[0] >= 2)
                    {
                        (a0, a1) = (a1, a0);
                        for (int i = 0; i < 16; i++) alphaIndex[i] = 3 - alphaIndex[i];
                    }
                    Put(ref lower, ref upper, ref position, 0x20, 6);
                    Put(ref lower, ref upper, ref position, 0, 2);
                    for (int c = 0; c < 3; c++)
                    {
                        Put(ref lower, ref upper, ref position, (uint)(c0[c] >> 1), 7);
                        Put(ref lower, ref upper, ref position, (uint)(c1[c] >> 1), 7);
                    }
                    Put(ref lower, ref upper, ref position, (uint)a0, 8);
                    Put(ref lower, ref upper, ref position, (uint)a1, 8);
                    Put(ref lower, ref upper, ref position, (uint)colourIndex[0], 1);
                    for (int i = 1; i < 16; i++) Put(ref lower, ref upper, ref position, (uint)colourIndex[i], 2);
                    Put(ref lower, ref upper, ref position, (uint)alphaIndex[0], 1);
                    for (int i = 1; i < 16; i++) Put(ref lower, ref upper, ref position, (uint)alphaIndex[i], 2);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(output, lower);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(output[8..], upper);
                    return;
                }
            }
        }

        // The first texel's weight is stored without its top bit, so it must sit in the lower half.
        if (index[0] >= 8)
        {
            for (int c = 0; c < 4; c++) (e0[c], e1[c]) = (e1[c], e0[c]);
            for (int i = 0; i < 16; i++) index[i] = 15 - index[i];
        }
        Put(ref lower, ref upper, ref position, 0x40, 7);
        for (int c = 0; c < 4; c++)
        {
            Put(ref lower, ref upper, ref position, (uint)(e0[c] >> 1), 7);
            Put(ref lower, ref upper, ref position, (uint)(e1[c] >> 1), 7);
        }
        Put(ref lower, ref upper, ref position, (uint)(e0[0] & 1), 1);
        Put(ref lower, ref upper, ref position, (uint)(e1[0] & 1), 1);
        Put(ref lower, ref upper, ref position, (uint)index[0], 3);
        for (int i = 1; i < 16; i++) Put(ref lower, ref upper, ref position, (uint)index[i], 4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(output, lower);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(output[8..], upper);
    }

    // Fits one line through the block's first `channels` channels: endpoints along its longest direction, a weight
    // per texel, then one least-squares pass over the endpoints. Returns the squared error the decoder will leave.
    static float Fit(ReadOnlySpan<float> p, ReadOnlySpan<float> mean, ReadOnlySpan<float> covariance, int channels, ReadOnlySpan<byte> weights,
        Span<int> e0, Span<int> e1, Span<int> index, Span<int> t0, Span<int> t1, Span<int> trial,
        Span<float> axis, Span<float> next, Span<float> first, Span<float> second)
    {
        // The longest direction, by power iteration from the widest channel's row.
        int widest = 0;
        for (int c = 1; c < channels; c++) if (covariance[c * 5] > covariance[widest * 5]) widest = c;
        for (int c = 0; c < channels; c++) axis[c] = covariance[widest * 4 + c];
        for (int iteration = 0; iteration < 4; iteration++)
        {
            float largest = 0;
            for (int a = 0; a < channels; a++)
            {
                float sum = 0;
                for (int b = 0; b < channels; b++) sum += covariance[a * 4 + b] * axis[b];
                next[a] = sum; largest = MathF.Max(largest, MathF.Abs(sum));
            }
            if (largest < 1e-12f) break;
            for (int a = 0; a < channels; a++) axis[a] = next[a] / largest;
        }
        float length = 0;
        for (int c = 0; c < channels; c++) length += axis[c] * axis[c];
        length = MathF.Sqrt(length);
        float low = float.MaxValue, high = float.MinValue;
        for (int i = 0; i < 64; i += 4)
        {
            float t = 0;
            for (int c = 0; c < channels; c++) t += (p[i + c] - mean[c]) * axis[c];
            t /= length; low = MathF.Min(low, t); high = MathF.Max(high, t);
        }
        for (int c = 0; c < channels; c++) { first[c] = mean[c] + axis[c] / length * low; second[c] = mean[c] + axis[c] / length * high; }
        Quantize(first, e0, channels); Quantize(second, e1, channels);
        float error = Assign(p, e0, e1, index, channels, weights);

        // With the weights chosen, the endpoints that best explain the block follow from least squares.
        float aa = 0, ab = 0, bb = 0;
        for (int c = 0; c < channels; c++) first[c] = second[c] = 0;
        for (int i = 0; i < 16; i++)
        {
            float w = weights[index[i]] * (1f / 64), u = 1 - w;
            aa += u * u; ab += u * w; bb += w * w;
            for (int c = 0; c < channels; c++) { first[c] += u * p[i * 4 + c]; second[c] += w * p[i * 4 + c]; }
        }
        float determinant = aa * bb - ab * ab;
        if (determinant > 1e-4f)
        {
            for (int c = 0; c < channels; c++)
            {
                float x = first[c], y = second[c];
                first[c] = (bb * x - ab * y) / determinant; second[c] = (aa * y - ab * x) / determinant;
            }
            Quantize(first, t0, channels); Quantize(second, t1, channels);
            float refined = Assign(p, t0, t1, trial, channels, weights);
            if (refined < error) { error = refined; t0[..channels].CopyTo(e0); t1[..channels].CopyTo(e1); trial.CopyTo(index); }
        }
        return error;
    }

    // A block of one colour under varying alpha.
    static float Flat(ReadOnlySpan<float> p, ReadOnlySpan<float> mean, Span<int> e0, Span<int> e1, Span<int> index)
    {
        Quantize(mean, e0, 3); e0[..3].CopyTo(e1);
        return Assign(p, e0, e1, index, 3, CoarseWeights);
    }

    // Four channels store seven bits each plus one low bit shared by the endpoint, and the better of the two bits
    // is taken. Three channels store seven bits and repeat the top one as the eighth.
    static void Quantize(ReadOnlySpan<float> colour, Span<int> stored, int channels)
    {
        if (channels == 3)
        {
            for (int c = 0; c < 3; c++)
            {
                int q = Math.Clamp((int)MathF.Round(colour[c] * (127f / 255)), 0, 127);
                stored[c] = q << 1 | q >> 6;
            }
            return;
        }
        float best = float.MaxValue; int shared = 0;
        for (int bit = 0; bit < 2; bit++)
        {
            float error = 0;
            for (int c = 0; c < 4; c++)
            {
                int value = Math.Clamp((int)MathF.Round((colour[c] - bit) * .5f), 0, 127) * 2 + bit;
                error += (value - colour[c]) * (value - colour[c]);
            }
            if (error < best) { best = error; shared = bit; }
        }
        for (int c = 0; c < 4; c++) stored[c] = Math.Clamp((int)MathF.Round((colour[c] - shared) * .5f), 0, 127) * 2 + shared;
    }

    // Nearest weight for each texel along the endpoint line, and the squared error the decoder's arithmetic leaves.
    static float Assign(ReadOnlySpan<float> p, ReadOnlySpan<int> e0, ReadOnlySpan<int> e1, Span<int> index, int channels, ReadOnlySpan<byte> weights)
    {
        float span = 0, error = 0;
        for (int c = 0; c < channels; c++) span += (e1[c] - e0[c]) * (float)(e1[c] - e0[c]);
        int last = weights.Length - 1;
        float scale = span > 0 ? last / span : 0;
        for (int i = 0; i < 16; i++)
        {
            int o = i * 4;
            float t = 0;
            for (int c = 0; c < channels; c++) t += (p[o + c] - e0[c]) * (e1[c] - e0[c]);
            int k = Math.Clamp((int)(t * scale + .5f), 0, last), w = weights[k];
            index[i] = k;
            for (int c = 0; c < channels; c++)
            {
                float delta = ((e0[c] * (64 - w) + e1[c] * w + 32) >> 6) - p[o + c];
                error += delta * delta;
            }
        }
        return error;
    }

    static void Put(ref ulong lower, ref ulong upper, ref int position, uint value, int bits)
    {
        if (position < 64)
        {
            lower |= (ulong)value << position;
            if (position + bits > 64) upper |= (ulong)value >> (64 - position);
        }
        else upper |= (ulong)value << (position - 64);
        position += bits;
    }
}

/// <summary>
/// Reads the PNGs content pipelines write (8 bits a channel, RGB or RGBA, not interlaced) into RGBA8. Unlike
/// FNA's decoder it leaves the colour under zero alpha alone: an atlas fills that area with colour spread from
/// the shapes beside it, and filtering reads it at every cutout's rim.
/// </summary>
static class Png
{
    public static bool TryRead(string path, out int width, out int height, out byte[] rgba)
    {
        width = height = 0; rgba = null;
        if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return false;
        if (!CodexEngine.Runtime.PngImage.TryDecode(File.ReadAllBytes(path), out var image) || image.BitDepth != 8 || image.Channels < 3) return false;
        width = image.Width; height = image.Height;
        if (image.Channels == 4) { rgba = image.Data; return true; }
        rgba = new byte[width * height * 4];
        for (int from = 0, to = 0; to < rgba.Length; from += 3, to += 4)
        {
            rgba[to] = image.Data[from]; rgba[to + 1] = image.Data[from + 1]; rgba[to + 2] = image.Data[from + 2]; rgba[to + 3] = 255;
        }
        return true;
    }
}
