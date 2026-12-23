using System.Numerics;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// A surface's material maps beside its colour, as <c>MaterialMaps.inc.slang</c> reads them: a relief map (normal, roughness,
/// ambient occlusion) and, only where metalness varies or the surface has depth, a detail map (metalness, height). A game keeps
/// one of these per material and hands the shader the packed words (<see cref="Pack"/>).
/// </summary>
public sealed class MaterialMaps
{
    public Texture2D Relief { get; init; }
    /// <summary>Null: <see cref="Metalness"/> holds for the whole surface and it has no depth.</summary>
    public Texture2D Detail { get; init; }
    /// <summary>Scales the detail map's metalness, or stands for it.</summary>
    public float Metalness { get; init; }
    /// <summary>Metres between the height map's top and bottom (parallax); 0 draws the surface flat.</summary>
    public float Depth { get; init; }
    /// <summary>How strongly the normal map bends the surface's normal: 1 as authored.</summary>
    public float Strength { get; init; } = 1;

    /// <summary>The deepest <see cref="Depth"/> the packed word holds (m).</summary>
    public const float MaxDepth = .1f;

    /// <summary>
    /// The two words a shader takes per material: the maps' places in the texture table (relief in the low half, detail in the high
    /// one, each plus one: 0 none), and metalness, strength (to 2), depth (to <see cref="MaxDepth"/>) and the relief's longer side as
    /// a power of two, a byte each.
    /// </summary>
    public (uint Places, uint Numbers) Pack(int reliefPlace, int detailPlace)
    {
        static uint Byte(float v) => (uint)Math.Clamp((int)(v * 255 + .5f), 0, 255);
        uint places = (uint)(reliefPlace + 1) | (uint)(detailPlace + 1) << 16;
        uint side = (uint)BitOperations.Log2((uint)Math.Max(Relief?.Width ?? 1, Relief?.Height ?? 1));
        return (places, Byte(Metalness) | Byte(Strength * .5f) << 8 | Byte(Depth / MaxDepth) << 16 | side << 24);
    }

    /// <summary><see cref="Pack"/>'s words bit for bit in an effect parameter's floats (<c>asuint</c> gives them back): for draws
    /// that set their material one at a time.</summary>
    public static Microsoft.Xna.Framework.Vector4 Bits(uint places, uint numbers) =>
        new(BitConverter.UInt32BitsToSingle(places), BitConverter.UInt32BitsToSingle(numbers), 0, 0);

    /// <summary>
    /// A relief map's levels from its RGBA8 pixels (r normal along v, g roughness, b occlusion, a normal along u), block-compressed.
    /// Each smaller level averages the normals and adds the spread it loses to the roughness, so a bumpy surface seen from afar is a
    /// rough one, not a shimmering or a polished one. Safe on any thread.
    /// </summary>
    public static PreparedTexture PrepareRelief(byte[] rgba, int width, int height)
    {
        int count = BitOperations.Log2((uint)Math.Max(width, height)) + 1;
        var levels = new byte[count][];
        levels[0] = rgba;
        // Per texel: the mean normal's three parts, the occlusion and the squared GGX width (alpha²).
        var from = new float[width * height * 5];
        for (int i = 0, o = 0; i < rgba.Length; i += 4, o += 5)
        {
            float y = rgba[i] / 127.5f - 1, x = rgba[i + 3] / 127.5f - 1, rough = rgba[i + 1] / 255f;
            from[o] = x; from[o + 1] = y; from[o + 2] = MathF.Sqrt(Math.Max(0, 1 - x * x - y * y));
            from[o + 3] = rgba[i + 2] / 255f; from[o + 4] = rough * rough * rough * rough;
        }
        int w = width, h = height;
        for (int level = 1; level < count; level++)
        {
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var to = new float[nw * nh * 5];
            var bytes = new byte[nw * nh * 4];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Math.Min(2 * x, w - 1), x1 = Math.Min(2 * x + 1, w - 1), y0 = Math.Min(2 * y, h - 1) * w, y1 = Math.Min(2 * y + 1, h - 1) * w;
                    int a = (y0 + x0) * 5, b = (y0 + x1) * 5, c = (y1 + x0) * 5, d = (y1 + x1) * 5, o = (y * nw + x) * 5;
                    for (int k = 0; k < 5; k++) to[o + k] = (from[a + k] + from[b + k] + from[c + k] + from[d + k]) * .25f;
                    // (the unnormalized mean goes on to the next level, so its length keeps telling the whole spread)
                    var n = new Vector3(to[o], to[o + 1], to[o + 2]);
                    float length = Math.Clamp(n.Length(), 1e-3f, 1), spread = Math.Min((1 - length) / length, .5f);
                    float wide = MathF.Pow(Math.Clamp(to[o + 4] + spread, 0, 1), .25f);
                    n /= length;
                    int at = (y * nw + x) * 4;
                    bytes[at] = Signed(n.Y); bytes[at + 1] = Unsigned(wide); bytes[at + 2] = Unsigned(to[o + 3]); bytes[at + 3] = Signed(n.X);
                }
            levels[level] = bytes; from = to; w = nw; h = nh;
        }
        return TexturePreparation.Compress(new PreparedTexture { Width = width, Height = height, Format = SurfaceFormat.Color, Levels = levels });
        static byte Unsigned(float v) => (byte)Math.Clamp((int)(v * 255 + .5f), 0, 255);
        static byte Signed(float v) => Unsigned(v * .5f + .5f);
    }

    /// <summary><see cref="PrepareRelief(byte[], int, int)"/> of an image file.</summary>
    public static PreparedTexture PrepareRelief(string path)
    {
        // (uncompressed: its first level is the picture's own pixels)
        var source = TexturePreparation.Prepare(path, TextureUse.Data);
        return PrepareRelief(source.Levels[0], source.Width, source.Height);
    }

    /// <summary>A detail map (metalness, height) of an image file, block-compressed.</summary>
    public static PreparedTexture PrepareDetail(string path) => TexturePreparation.Compress(TexturePreparation.Prepare(path, TextureUse.Data));
}
