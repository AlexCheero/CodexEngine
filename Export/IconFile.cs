using CodexEngine.Runtime;

namespace CodexEngine.Export;

/// <summary>Makes the icons of the platforms of a picture.</summary>
public static class IconFile
{
    static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

    static PngImage Square(byte[] png)
    {
        if (!PngImage.TryDecode(png, out var image)) throw new InvalidDataException("the icon is no PNG that can be read");
        if (image.Width != image.Height) throw new InvalidDataException($"the icon is {image.Width}x{image.Height}: it has to be square");
        if (image.Width < 16) throw new InvalidDataException("the icon is smaller than 16x16");
        return image;
    }

    /// <summary>The picture as a PNG of a size.</summary>
    /// <param name="opaque">White behind it: Apple's stores take no icon one can see through.</param>
    public static byte[] Sized(byte[] png, int size, bool opaque = false)
    {
        var image = Square(png);
        float[] whole = Read(image);
        if (opaque) for (int i = 0; i < whole.Length; i += 4) { for (int c = 0; c < 3; c++) whole[i + c] += 1 - whole[i + 3]; whole[i + 3] = 1; }
        return Png(Scale(whole, image.Width, size), size);
    }

    /// <summary>An icon of macOS (.icns): PNGs under Apple's names for their sizes. None is larger than the picture.</summary>
    public static byte[] ToIcns(byte[] png)
    {
        var image = Square(png);
        float[] whole = Read(image);
        var parts = new (string Name, int Size)[] { ("icp4", 16), ("icp5", 32), ("ic11", 32), ("ic12", 64), ("ic07", 128), ("ic08", 256), ("ic13", 256), ("ic09", 512), ("ic14", 512), ("ic10", 1024) }
            .Where(p => p.Size <= image.Width).Select(p => (p.Name, Data: Png(Scale(whole, image.Width, p.Size), p.Size))).ToArray();
        var made = new byte[8 + parts.Sum(p => 8 + p.Data.Length)];
        int at = 0;
        void Head(string name, int size) { System.Text.Encoding.ASCII.GetBytes(name, made.AsSpan(at)); System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(made.AsSpan(at + 4), size); at += 8; }
        Head("icns", made.Length);
        foreach (var (name, data) in parts) { Head(name, 8 + data.Length); data.CopyTo(made, at); at += data.Length; }
        return made;
    }

    /// <summary>A Windows icon: the sizes the shell asks for, the small ones as bitmaps, 256 as a PNG inside.</summary>
    public static byte[] FromPng(byte[] png)
    {
        var image = Square(png);
        float[] whole = Read(image);
        // (nothing is made larger than the picture: Windows does that itself)
        var sizes = Sizes.Where(s => s <= image.Width).ToArray();
        var pictures = sizes.Select(s => s == 256 ? Png(Scale(whole, image.Width, s), s) : Bitmap(Scale(whole, image.Width, s), s)).ToArray();
        var made = new MemoryStream();
        var to = new BinaryWriter(made);
        to.Write((ushort)0); to.Write((ushort)1); to.Write((ushort)sizes.Length);
        int at = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            byte side = (byte)(sizes[i] == 256 ? 0 : sizes[i]);
            to.Write(side); to.Write(side); to.Write((ushort)0);
            to.Write((ushort)1); to.Write((ushort)32); to.Write(pictures[i].Length); to.Write(at);
            at += pictures[i].Length;
        }
        foreach (var picture in pictures) to.Write(picture);
        return made.ToArray();
    }

    /// <summary>Red, green, blue and alpha from 0 to 1, the colours multiplied by alpha, so that averages have no dark rims.</summary>
    static float[] Read(PngImage image)
    {
        int n = image.Width * image.Height, bytes = image.BitDepth / 8;
        var made = new float[n * 4];
        for (int i = 0; i < n; i++)
        {
            // (of 16 bits the high byte, which comes first)
            float Of(int channel) => image.Data[(i * image.Channels + channel) * bytes] / 255f;
            bool grey = image.Channels < 3;
            float a = image.Channels is 2 or 4 ? Of(image.Channels - 1) : 1;
            for (int c = 0; c < 3; c++) made[i * 4 + c] = Of(grey ? 0 : c) * a;
            made[i * 4 + 3] = a;
        }
        return made;
    }

    /// <summary>The picture at a size, each pixel the mean of what it covers.</summary>
    static byte[] Scale(float[] from, int side, int size)
    {
        var made = new byte[size * size * 4];
        double step = side / (double)size;
        Span<double> sum = stackalloc double[4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                sum.Clear();
                double x0 = x * step, x1 = x0 + step, y0 = y * step, y1 = y0 + step, area = 0;
                for (int v = (int)y0; v < Math.Min(side, Math.Ceiling(y1 - 1e-9)); v++)
                    for (int u = (int)x0; u < Math.Min(side, Math.Ceiling(x1 - 1e-9)); u++)
                    {
                        double part = (Math.Min(u + 1, x1) - Math.Max(u, x0)) * (Math.Min(v + 1, y1) - Math.Max(v, y0));
                        for (int c = 0; c < 4; c++) sum[c] += from[(v * side + u) * 4 + c] * part;
                        area += part;
                    }
                double a = sum[3] / area;
                for (int c = 0; c < 3; c++) made[(y * size + x) * 4 + c] = Byte(a > 0 ? sum[c] / area / a : 0);
                made[(y * size + x) * 4 + 3] = Byte(a);
            }
        return made;
        static byte Byte(double v) => (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
    }

    static byte[] Png(byte[] rgba, int size) => new PngImage { Width = size, Height = size, Channels = 4, BitDepth = 8, Data = rgba }.Encode();

    /// <summary>A bitmap as icons hold them: no file header, the rows from the bottom, blue first, and a mask of one bit a pixel after it.</summary>
    static byte[] Bitmap(byte[] rgba, int size)
    {
        int maskRow = (size + 31) / 32 * 4;
        var made = new MemoryStream();
        var to = new BinaryWriter(made);
        to.Write(40); to.Write(size); to.Write(size * 2); to.Write((ushort)1); to.Write((ushort)32);
        to.Write(0); to.Write(size * size * 4 + maskRow * size); to.Write(0L); to.Write(0L);
        for (int y = size - 1; y >= 0; y--)
            for (int x = 0; x < size; x++)
            {
                int i = (y * size + x) * 4;
                to.Write(rgba[i + 2]); to.Write(rgba[i + 1]); to.Write(rgba[i]); to.Write(rgba[i + 3]);
            }
        var row = new byte[maskRow];
        for (int y = size - 1; y >= 0; y--)
        {
            Array.Clear(row);
            for (int x = 0; x < size; x++) if (rgba[(y * size + x) * 4 + 3] == 0) row[x / 8] |= (byte)(0x80 >> x % 8);
            to.Write(row);
        }
        return made.ToArray();
    }
}
