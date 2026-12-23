using System.Buffers.Binary;
using System.IO.Compression;

namespace CodexEngine.Runtime;

/// <summary>
/// A PNG read and written with no device, for data kept as images (terrain layers and weights) as well as pictures. It knows
/// 8 and 16 bits a channel: grey, grey with alpha, RGB and RGBA, not interlaced, with no palette and no transparent colour.
/// </summary>
public sealed class PngImage
{
    static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public int Width, Height;
    /// <summary>1 grey, 2 grey with alpha, 3 RGB, 4 RGBA.</summary>
    public int Channels = 1;
    /// <summary>8 or 16.</summary>
    public int BitDepth = 8;
    /// <summary>The rows from the top, with nothing between them. 16-bit values have their high byte first.</summary>
    public byte[] Data;

    /// <summary>Reads a file, or throws an <see cref="InvalidDataException"/> that names it.</summary>
    /// <param name="into">Where its bytes go, if they are just as many; null, or one of another length: a new array.</param>
    public static PngImage Load(string path, byte[] into = null)
    {
        try
        {
            return TryDecode(File.ReadAllBytes(path), out var image, into) ? image
                : throw new InvalidDataException("not a PNG of 8 or 16 bits a channel without palette, transparent colour or interlacing");
        }
        catch (InvalidDataException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    /// <summary>False when it is no PNG, or one of a kind this does not read. A damaged one throws an <see cref="InvalidDataException"/>.</summary>
    public static bool TryDecode(byte[] file, out PngImage image, byte[] into = null)
    {
        image = null;
        if (file.Length < 33 || !file.AsSpan(0, 8).SequenceEqual(Signature)) return false;
        int width = 0, height = 0, channels = 0, depth = 0;
        using var packed = new MemoryStream();
        for (int at = 8; at + 12 <= file.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            if (length < 0 || length > file.Length - at - 12) throw new InvalidDataException("the PNG is cut short");
            var type = file.AsSpan(at + 4, 4);
            if (type.SequenceEqual("IHDR"u8))
            {
                if (length < 13) throw new InvalidDataException("the PNG's header is damaged");
                width = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at + 8));
                height = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at + 12));
                depth = file[at + 16];
                channels = file[at + 17] switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
                if (channels == 0 || depth != 8 && depth != 16 || file[at + 20] != 0) return false;
                if (width <= 0 || height <= 0 || (decimal)width * channels * (depth / 8) * height > Array.MaxLength) throw new InvalidDataException("the PNG's size is wrong");
            }
            // (a colour key makes one value transparent, which this does not apply)
            else if (type.SequenceEqual("tRNS"u8)) return false;
            else if (type.SequenceEqual("IDAT"u8)) packed.Write(file, at + 8, length);
            else if (type.SequenceEqual("IEND"u8)) break;
            at += 12 + length;
        }
        if (channels == 0) return false;

        int pixel = channels * depth / 8, stride = width * pixel;
        var data = into?.Length == stride * height ? into : new byte[stride * height];
        packed.Position = 0;
        using var inflate = new ZLibStream(packed, CompressionMode.Decompress);
        ReadOnlySpan<byte> above = new byte[stride];
        try
        {
            for (int y = 0; y < height; y++)
            {
                int filter = inflate.ReadByte();
                if (filter < 0) throw new EndOfStreamException();
                var row = data.AsSpan(y * stride, stride);
                inflate.ReadExactly(row);
                Unfilter(filter, row, above, pixel);
                above = row;
            }
        }
        catch (EndOfStreamException e) { throw new InvalidDataException("the PNG is cut short", e); }
        image = new PngImage { Width = width, Height = height, Channels = channels, BitDepth = depth, Data = data };
        return true;
    }

    /// <summary>Each byte was stored as its difference from a prediction made of the byte one pixel to the left, the one above and the one above-left.</summary>
    static void Unfilter(int filter, Span<byte> row, ReadOnlySpan<byte> above, int pixel)
    {
        switch (filter)
        {
            case 0: break;
            case 1: for (int i = pixel; i < row.Length; i++) row[i] += row[i - pixel]; break;
            case 2: for (int i = 0; i < row.Length; i++) row[i] += above[i]; break;
            case 3: for (int i = 0; i < row.Length; i++) row[i] += (byte)(((i >= pixel ? row[i - pixel] : 0) + above[i]) >> 1); break;
            case 4:
                for (int i = 0; i < row.Length; i++)
                {
                    int a = i >= pixel ? row[i - pixel] : 0, b = above[i], c = i >= pixel ? above[i - pixel] : 0;
                    int p = a + b - c, da = Math.Abs(p - a), db = Math.Abs(p - b), dc = Math.Abs(p - c);
                    row[i] += (byte)(da <= db && da <= dc ? a : db <= dc ? b : c);
                }
                break;
            default: throw new InvalidDataException("the PNG has an unknown filter");
        }
    }

    public void Save(string path) => File.WriteAllBytes(path, Encode());

    /// <summary>The file's bytes.</summary>
    public byte[] Encode()
    {
        int pixel = Channels * BitDepth / 8, stride = Width * pixel;
        if (Width <= 0 || Height <= 0 || Channels is < 1 or > 4 || BitDepth is not (8 or 16) || Data?.Length != stride * Height)
            throw new InvalidOperationException($"{Data?.Length ?? 0} bytes are no image of {Width} x {Height}, {Channels} channels of {BitDepth} bits");
        using var png = new MemoryStream();
        png.Write(Signature);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, Width); BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Height);
        header[8] = (byte)BitDepth; header[9] = (byte)(Channels switch { 1 => 0, 2 => 4, 3 => 2, _ => 6 });
        Chunk(png, "IHDR"u8, header);
        using (var data = new MemoryStream())
        {
            using (var deflate = new ZLibStream(data, CompressionLevel.Optimal, true))
            {
                // (each byte less the same channel's of the pixel before it)
                var line = new byte[stride + 1];
                line[0] = 1;
                for (int y = 0; y < Height; y++)
                {
                    var row = Data.AsSpan(y * stride, stride);
                    for (int i = 0; i < stride; i++) line[i + 1] = (byte)(row[i] - (i >= pixel ? row[i - pixel] : 0));
                    deflate.Write(line);
                }
            }
            Chunk(png, "IDAT"u8, data.GetBuffer().AsSpan(0, (int)data.Length));
        }
        Chunk(png, "IEND"u8, default);
        return png.ToArray();
    }

    static void Chunk(Stream to, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length); to.Write(word);
        to.Write(type); to.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(word, ~Crc(Crc(uint.MaxValue, type), data)); to.Write(word);
    }

    static uint Crc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    static readonly uint[] CrcTable = MakeCrcTable();
    static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
