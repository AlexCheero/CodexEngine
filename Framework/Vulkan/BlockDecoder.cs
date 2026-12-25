using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Framework.Vulkan;

/// <summary>
/// Unpacks BC1, BC2, BC3 and BC7 blocks to RGBA8, for a GPU without those formats (<see cref="VulkanDevice.decodesBlocks"/>).
/// Gives the same bytes as a GPU that has them, to within one for BC1 to BC3, where the formats leave the rounding open.
/// </summary>
internal static unsafe class BlockDecoder
{
    /// <summary>
    /// Unpacks <paramref name="depth"/> pictures of <paramref name="width"/> x <paramref name="height"/> texels, each of whole
    /// blocks row by row, into rows of texels without gaps.
    /// </summary>
    public static void Decode(SurfaceFormat format, byte* blocks, int length, int width, int height, int depth, byte* texels)
    {
        int size = Texture.GetFormatSizeEXT(format), across = (width + 3) / 4, down = (height + 3) / 4;
        if (length < (long) across * down * depth * size) throw new ArgumentException($"{length} bytes hold no {width} x {height} x {depth} texels of {format}.");
        // (addresses, as a lambda may hold no pointers)
        nint from = (nint) blocks, to = (nint) texels;
        int rows = down * depth;
        if (rows * across < 1024) for (int row = 0; row < rows; row++) Row(row);
        else Parallel.For(0, rows, Row);

        void Row(int row)
        {
            int slice = row / down, top = row % down * 4;
            byte* picture = (byte*) to + (long) slice * width * height * 4, block = (byte*) from + (long) row * across * size;
            uint* texel = stackalloc uint[16];
            for (int column = 0; column < across; column++, block += size)
            {
                switch (format)
                {
                    case SurfaceFormat.Dxt1: Colours(block, texel, clear: true); break;
                    case SurfaceFormat.Dxt3: Colours(block + 8, texel, clear: false); SharpAlpha(block, texel); break;
                    case SurfaceFormat.Dxt5 or SurfaceFormat.Dxt5SrgbEXT: Colours(block + 8, texel, clear: false); SmoothAlpha(block, texel); break;
                    case SurfaceFormat.Bc7EXT or SurfaceFormat.Bc7SrgbEXT: Bc7(block, texel); break;
                    default: throw new NotSupportedException("Blocks of " + format);
                }
                int left = column * 4, wide = Math.Min(4, width - left), high = Math.Min(4, height - top);
                for (int y = 0; y < high; y++)
                    new ReadOnlySpan<uint>(texel + y * 4, wide).CopyTo(MemoryMarshal.Cast<byte, uint>(new Span<byte>(picture + ((long) (top + y) * width + left) * 4, wide * 4)));
            }
        }
    }

    static uint Rgba(int r, int g, int b, int a) => (uint) (r | g << 8 | b << 16 | a << 24);

    /// <summary>BC1, and the colours of BC2 and BC3, which have no clear texels.</summary>
    static void Colours(byte* block, uint* texel, bool clear)
    {
        int first = block[0] | block[1] << 8, second = block[2] | block[3] << 8;
        static (int, int, int) Wide(int c) => ((c >> 11) * 255 / 31, (c >> 5 & 63) * 255 / 63, (c & 31) * 255 / 31);
        var (r0, g0, b0) = Wide(first);
        var (r1, g1, b1) = Wide(second);
        uint* colour = stackalloc uint[4];
        colour[0] = Rgba(r0, g0, b0, 255);
        colour[1] = Rgba(r1, g1, b1, 255);
        if (first > second || !clear)
        {
            colour[2] = Rgba((2 * r0 + r1) / 3, (2 * g0 + g1) / 3, (2 * b0 + b1) / 3, 255);
            colour[3] = Rgba((r0 + 2 * r1) / 3, (g0 + 2 * g1) / 3, (b0 + 2 * b1) / 3, 255);
        }
        else
        {
            colour[2] = Rgba((r0 + r1) / 2, (g0 + g1) / 2, (b0 + b1) / 2, 255);
            colour[3] = 0;
        }
        for (int i = 0; i < 16; i++) texel[i] = colour[block[4 + i / 4] >> i % 4 * 2 & 3];
    }

    static void SharpAlpha(byte* block, uint* texel)
    {
        for (int i = 0; i < 16; i++) texel[i] = texel[i] & 0xFFFFFF | (uint) ((block[i / 2] >> i % 2 * 4 & 15) * 17) << 24;
    }

    static void SmoothAlpha(byte* block, uint* texel)
    {
        int a = block[0], b = block[1];
        ulong places = *(ulong*) block >> 16;
        for (int i = 0; i < 16; i++, places >>= 3)
        {
            int place = (int) (places & 7);
            int alpha = place switch
            {
                0 => a,
                1 => b,
                _ when a > b => ((8 - place) * a + (place - 1) * b) / 7,
                6 => 0,
                7 => 255,
                _ => ((6 - place) * a + (place - 1) * b) / 5,
            };
            texel[i] = texel[i] & 0xFFFFFF | (uint) alpha << 24;
        }
    }

    // ---------------------------------------------------------------- BC7

    /// <summary>What a mode of BC7 spends its bits on.</summary>
    readonly record struct Mode(int Subsets, int Partition, int Rotation, int Choice, int Colour, int Alpha, bool OwnParity, bool SharedParity, int Index, int Second);

    static readonly Mode[] Modes =
    [
        new(3, 4, 0, 0, 4, 0, true, false, 3, 0),
        new(2, 6, 0, 0, 6, 0, false, true, 3, 0),
        new(3, 6, 0, 0, 5, 0, false, false, 2, 0),
        new(2, 6, 0, 0, 7, 0, true, false, 2, 0),
        new(1, 0, 2, 1, 5, 6, false, false, 2, 3),
        new(1, 0, 2, 0, 7, 8, false, false, 2, 2),
        new(1, 0, 0, 0, 7, 7, true, false, 4, 0),
        new(2, 6, 0, 0, 5, 5, true, false, 2, 0),
    ];

    static ReadOnlySpan<byte> Weights(int bits) => bits switch
    {
        2 => [0, 21, 43, 64],
        3 => [0, 9, 18, 27, 37, 46, 55, 64],
        _ => [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64],
    };

    ref struct Bits(UInt128 left)
    {
        UInt128 left = left;

        public int Take(int count)
        {
            int value = (int) (uint) left & (1 << count) - 1;
            left >>= count;
            return value;
        }
    }

    static void Bc7(byte* block, uint* texel)
    {
        int kind = System.Numerics.BitOperations.TrailingZeroCount(block[0] | 0x100);
        if (kind == 8)
        {
            // No mode: the format has such a block read as clear black.
            new Span<uint>(texel, 16).Clear();
            return;
        }
        var mode = Modes[kind];
        var bits = new Bits(*(UInt128*) block);
        bits.Take(kind + 1);
        int partition = bits.Take(mode.Partition), rotation = bits.Take(mode.Rotation), choice = bits.Take(mode.Choice), ends = mode.Subsets * 2;

        // [end * 4 + channel]
        int* end = stackalloc int[24];
        for (int channel = 0; channel < 3; channel++) for (int e = 0; e < ends; e++) end[e * 4 + channel] = bits.Take(mode.Colour);
        for (int e = 0; e < ends; e++) end[e * 4 + 3] = mode.Alpha > 0 ? bits.Take(mode.Alpha) : 255;
        int colour = mode.Colour, alpha = mode.Alpha;
        if (mode.OwnParity || mode.SharedParity)
        {
            int parity = 0;
            for (int e = 0; e < ends; e++)
            {
                if (mode.OwnParity || e % 2 == 0) parity = bits.Take(1);
                for (int channel = 0; channel < (alpha > 0 ? 4 : 3); channel++) end[e * 4 + channel] = end[e * 4 + channel] << 1 | parity;
            }
            colour++;
            if (alpha > 0) alpha++;
        }
        for (int e = 0; e < ends; e++)
        {
            for (int channel = 0; channel < 3; channel++) end[e * 4 + channel] = Widen(end[e * 4 + channel], colour);
            if (alpha > 0) end[e * 4 + 3] = Widen(end[e * 4 + 3], alpha);
        }

        uint subsets = mode.Subsets == 1 ? 0 : mode.Subsets == 2 ? Halves[partition] : Thirds[partition];
        int anchor1 = mode.Subsets == 1 ? 0 : mode.Subsets == 2 ? HalvesAnchor[partition] : ThirdsAnchor1[partition];
        int anchor2 = mode.Subsets == 3 ? ThirdsAnchor2[partition] : 0;
        int* first = stackalloc int[16], second = stackalloc int[16];
        for (int i = 0; i < 16; i++) first[i] = bits.Take(i == 0 || i == anchor1 || i == anchor2 ? mode.Index - 1 : mode.Index);
        for (int i = 0; i < 16; i++) second[i] = mode.Second > 0 ? bits.Take(i == 0 ? mode.Second - 1 : mode.Second) : first[i];

        var weights = Weights(mode.Index);
        var weights2 = mode.Second > 0 ? Weights(mode.Second) : weights;
        for (int i = 0; i < 16; i++)
        {
            int* e = end + (subsets >> i * 2 & 3) * 8;
            int w = weights[first[i]], wa = weights2[second[i]];
            if (choice == 1) (w, wa) = (wa, w);
            int r = Mix(e[0], e[4], w), g = Mix(e[1], e[5], w), b = Mix(e[2], e[6], w), a = Mix(e[3], e[7], wa);
            texel[i] = rotation switch { 1 => Rgba(a, g, b, r), 2 => Rgba(r, a, b, g), 3 => Rgba(r, g, a, b), _ => Rgba(r, g, b, a) };
        }

        static int Widen(int value, int bits) => value << 8 - bits | value >> 2 * bits - 8;
        static int Mix(int a, int b, int weight) => a * (64 - weight) + b * weight + 32 >> 6;
    }

    // Which part of the block's two or three each texel is in, two bits a texel from the first up, and the texel of the second and
    // third part whose index is a bit short. From the format's definition (Khronos Data Format Specification, BPTC).
    static ReadOnlySpan<uint> Halves =>
    [
        0x50505050, 0x40404040, 0x54545454, 0x54505040, 0x50404000, 0x55545450, 0x55545040, 0x54504000,
        0x50400000, 0x55555450, 0x55544000, 0x54400000, 0x55555440, 0x55550000, 0x55555500, 0x55000000,
        0x55150100, 0x00004054, 0x15010000, 0x00405054, 0x00004050, 0x15050100, 0x05010000, 0x40505054,
        0x00404050, 0x05010100, 0x14141414, 0x05141450, 0x01155440, 0x00555500, 0x15014054, 0x05414150,
        0x44444444, 0x55005500, 0x11441144, 0x05055050, 0x05500550, 0x11114444, 0x41144114, 0x44111144,
        0x15055054, 0x01055040, 0x05041050, 0x05455150, 0x14414114, 0x50050550, 0x41411414, 0x00141400,
        0x00041504, 0x00105410, 0x10541000, 0x04150400, 0x50410514, 0x41051450, 0x05415014, 0x14054150,
        0x41050514, 0x41505014, 0x40011554, 0x54150140, 0x50505500, 0x00555050, 0x15151010, 0x54540404,
    ];
    static ReadOnlySpan<uint> Thirds =>
    [
        0xAA685050, 0x6A5A5040, 0x5A5A4200, 0x5450A0A8, 0xA5A50000, 0xA0A05050, 0x5555A0A0, 0x5A5A5050,
        0xAA550000, 0xAA555500, 0xAAAA5500, 0x90909090, 0x94949494, 0xA4A4A4A4, 0xA9A59450, 0x2A0A4250,
        0xA5945040, 0x0A425054, 0xA5A5A500, 0x55A0A0A0, 0xA8A85454, 0x6A6A4040, 0xA4A45000, 0x1A1A0500,
        0x0050A4A4, 0xAAA59090, 0x14696914, 0x69691400, 0xA08585A0, 0xAA821414, 0x50A4A450, 0x6A5A0200,
        0xA9A58000, 0x5090A0A8, 0xA8A09050, 0x24242424, 0x00AA5500, 0x24924924, 0x24499224, 0x50A50A50,
        0x500AA550, 0xAAAA4444, 0x66660000, 0xA5A0A5A0, 0x50A050A0, 0x69286928, 0x44AAAA44, 0x66666600,
        0xAA444444, 0x54A854A8, 0x95809580, 0x96969600, 0xA85454A8, 0x80959580, 0xAA141414, 0x96960000,
        0xAAAA1414, 0xA05050A0, 0xA0A5A5A0, 0x96000000, 0x40804080, 0xA9A8A9A8, 0xAAAAAA44, 0x2A4A5254,
    ];
    static ReadOnlySpan<byte> HalvesAnchor =>
    [
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
        15, 2, 8, 2, 2, 8, 8, 15, 2, 8, 2, 2, 8, 8, 2, 2,
        15, 15, 6, 8, 2, 8, 15, 15, 2, 8, 2, 2, 2, 15, 15, 6,
        6, 2, 6, 8, 15, 15, 2, 2, 15, 15, 15, 15, 15, 2, 2, 15,
    ];
    static ReadOnlySpan<byte> ThirdsAnchor1 =>
    [
        3, 3, 15, 15, 8, 3, 15, 15, 8, 8, 6, 6, 6, 5, 3, 3,
        3, 3, 8, 15, 3, 3, 6, 10, 5, 8, 8, 6, 8, 5, 15, 15,
        8, 15, 3, 5, 6, 10, 8, 15, 15, 3, 15, 5, 15, 15, 15, 15,
        3, 15, 5, 5, 5, 8, 5, 10, 5, 10, 8, 13, 15, 12, 3, 3,
    ];
    static ReadOnlySpan<byte> ThirdsAnchor2 =>
    [
        15, 8, 8, 3, 15, 15, 3, 8, 15, 15, 15, 15, 15, 15, 15, 8,
        15, 8, 15, 3, 15, 8, 15, 8, 3, 15, 6, 10, 15, 15, 10, 8,
        15, 3, 15, 10, 10, 8, 9, 10, 6, 15, 8, 15, 3, 6, 6, 8,
        15, 3, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 3, 15, 15, 8,
    ];
}
