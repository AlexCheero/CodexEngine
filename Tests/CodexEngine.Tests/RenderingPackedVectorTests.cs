using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics.PackedVector;

namespace CodexEngine.Tests;

/// <summary>The packed vectors: what goes in comes out within a step of the format, and the bits lie as Direct3D has them.</summary>
static class RenderingPackedVectorTests
{
    static void Both(IPackedVector packed, Vector4 value, Vector4 expected, float step)
    {
        packed.PackFromVector4(value);
        var back = packed.ToVector4();
        var off = back - expected;
        Check.That(Math.Abs(off.X) <= step && Math.Abs(off.Y) <= step && Math.Abs(off.Z) <= step && Math.Abs(off.W) <= step, $"{packed.GetType().Name} of {value}: {back} (expected {expected} ± {step})");
    }

    [Test]
    public static void SignedFormatsKeepNegativeNumbers()
    {
        foreach (var v in new[] { new Vector4(-1, 1, -.5f, .25f), new Vector4(-.01f, .5f, 0, -1), new Vector4(0, 0, 0, 0) })
        {
            Both(new NormalizedByte4(), v, v, .5f / 127);
            Both(new NormalizedByte2(), v, new Vector4(v.X, v.Y, 0, 1), .5f / 127);
            Both(new NormalizedShort4(), v, v, .5f / 32767);
            Both(new NormalizedShort2(), v, new Vector4(v.X, v.Y, 0, 1), .5f / 32767);
            var wide = v * 1000;
            Both(new Short4(), wide, wide, .5f);
            Both(new Short2(), wide, new Vector4(wide.X, wide.Y, 0, 1), .5f);
            Both(new HalfVector4(), wide, wide, .26f);
            Both(new HalfVector2(), wide, new Vector4(wide.X, wide.Y, 0, 1), .26f);
            Both(new HalfSingle(), wide, new Vector4(wide.X, 0, 0, 1), .26f);
        }
    }

    [Test]
    public static void UnsignedFormatsRoundWithinAStepAndClampOutside()
    {
        var v = new Vector4(.1f, .45f, .8f, .6f);
        Both(new Alpha8(), v, new Vector4(0, 0, 0, .6f), .5f / 255);
        Both(new Bgr565(), v, new Vector4(v.X, v.Y, v.Z, 1), .5f / 31);
        Both(new Bgra4444(), v, v, .5f / 15 + 1e-4f);
        Both(new Bgra5551(), v, new Vector4(v.X, v.Y, v.Z, 1), .5f / 31 + 1e-4f);
        Both(new Rgba1010102(), v, new Vector4(v.X, v.Y, v.Z, 2 / 3f), .5f / 1023);
        Both(new Rg32(), v, new Vector4(v.X, v.Y, 0, 1), .5f / 65535 + 1e-6f);
        Both(new Rgba64(), v, v, .5f / 65535 + 1e-6f);
        Both(new Byte4(), v * 255, v * 255, .5f);
        var outside = new Vector4(-3, 7, .5f, 2);
        Both(new Bgra4444(), outside, new Vector4(0, 1, .5f, 1), .04f);
        Both(new Rgba64(), outside, new Vector4(0, 1, .5f, 1), 1e-4f);
        Both(new NormalizedByte4(), outside, new Vector4(-1, 1, .5f, 1), .01f);
        Both(new NormalizedShort4(), outside, new Vector4(-1, 1, .5f, 1), 1e-4f);
        Both(new Byte4(), new Vector4(-5, 300, 1, 2), new Vector4(0, 255, 1, 2), 0);
    }

    [Test]
    public static void TheirBitsLieAsTheFormatsSay()
    {
        Check.That(new NormalizedByte4(-1, 1, 0, 0).PackedValue == 0x7F81, "signed bytes from the lowest");
        Check.That(new NormalizedShort4(0, -1, 0, 0).PackedValue == 0x8001_0000, "signed shorts");
        Check.That(new Bgr565(1, 0, 0).PackedValue == 0xF800 && new Bgr565(0, 0, 1).PackedValue == 0x1F, "565 has red on top");
        Check.That(new Bgra4444(1, 0, 0, 0).PackedValue == 0x0F00 && new Bgra4444(0, 0, 0, 1).PackedValue == 0xF000, "4444 has alpha on top, then red");
        Check.That(new Bgra5551(0, 0, 0, 1).PackedValue == 0x8000, "5551 too");
        Check.That(new Rgba1010102(1, 0, 0, 0).PackedValue == 0x3FF, "1010102 has red lowest");
        Check.That(new HalfSingle(1).PackedValue == 0x3C00 && new HalfSingle(-2).PackedValue == 0xC000, "halves");
        Check.That(new NormalizedByte4(-1, 0, 0, 0) == new NormalizedByte4(-1, 0, 0, 0) && new NormalizedByte4(-1, 0, 0, 0) != new NormalizedByte4(1, 0, 0, 0), "equal by their bits");
    }
}
