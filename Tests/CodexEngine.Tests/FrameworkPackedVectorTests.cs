using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics.PackedVector;

namespace CodexEngine.Tests;

/// <summary>The packed vector types: where each channel's bits lie, rounding, clamping and the way back.</summary>
static class FrameworkPackedVectorTests
{
    enum Kind { Fraction, Signed, Whole, WholeSigned, Half }

    /// <summary>A type's channels as (component of the Vector4, first bit, bits), as Direct3D documents its formats.</summary>
    sealed record Format(Type Type, Kind Kind, Vector4 Missing, params (int Part, int Shift, int Bits)[] Channels);

    static readonly Vector4 none = new(0, 0, 0, 1);
    static readonly Format[] formats =
    [
        new(typeof(Alpha8), Kind.Fraction, Vector4.Zero, (3, 0, 8)),
        new(typeof(Bgr565), Kind.Fraction, none, (0, 11, 5), (1, 5, 6), (2, 0, 5)),
        new(typeof(Bgra4444), Kind.Fraction, none, (0, 8, 4), (1, 4, 4), (2, 0, 4), (3, 12, 4)),
        new(typeof(Bgra5551), Kind.Fraction, none, (0, 10, 5), (1, 5, 5), (2, 0, 5), (3, 15, 1)),
        new(typeof(Rg32), Kind.Fraction, none, (0, 0, 16), (1, 16, 16)),
        new(typeof(Rgba1010102), Kind.Fraction, none, (0, 0, 10), (1, 10, 10), (2, 20, 10), (3, 30, 2)),
        new(typeof(Rgba64), Kind.Fraction, none, (0, 0, 16), (1, 16, 16), (2, 32, 16), (3, 48, 16)),
        new(typeof(Color), Kind.Fraction, none, (0, 0, 8), (1, 8, 8), (2, 16, 8), (3, 24, 8)),
        new(typeof(Byte4), Kind.Whole, none, (0, 0, 8), (1, 8, 8), (2, 16, 8), (3, 24, 8)),
        new(typeof(Short2), Kind.WholeSigned, none, (0, 0, 16), (1, 16, 16)),
        new(typeof(Short4), Kind.WholeSigned, none, (0, 0, 16), (1, 16, 16), (2, 32, 16), (3, 48, 16)),
        new(typeof(NormalizedByte2), Kind.Signed, none, (0, 0, 8), (1, 8, 8)),
        new(typeof(NormalizedByte4), Kind.Signed, none, (0, 0, 8), (1, 8, 8), (2, 16, 8), (3, 24, 8)),
        new(typeof(NormalizedShort2), Kind.Signed, none, (0, 0, 16), (1, 16, 16)),
        new(typeof(NormalizedShort4), Kind.Signed, none, (0, 0, 16), (1, 16, 16), (2, 32, 16), (3, 48, 16)),
        new(typeof(HalfSingle), Kind.Half, none, (0, 0, 16)),
        new(typeof(HalfVector2), Kind.Half, none, (0, 0, 16), (1, 16, 16)),
        new(typeof(HalfVector4), Kind.Half, none, (0, 0, 16), (1, 16, 16), (2, 32, 16), (3, 48, 16)),
    ];

    static float Part(Vector4 v, int i) => i == 0 ? v.X : i == 1 ? v.Y : i == 2 ? v.Z : v.W;
    static ulong Bits(IPackedVector packed) => Convert.ToUInt64(packed.GetType().GetProperty("PackedValue").GetValue(packed));

    /// <summary>What a channel holds for a value, worked out in whole numbers.</summary>
    static ulong Encode(Kind kind, int bits, float value)
    {
        ulong mask = (1UL << bits) - 1;
        double top = kind is Kind.Signed or Kind.WholeSigned ? (1 << (bits - 1)) - 1 : mask;
        return kind switch
        {
            Kind.Fraction => (ulong)Math.Round(Math.Clamp((double)value, 0, 1) * top),
            Kind.Signed => (ulong)(long)Math.Round(Math.Clamp((double)value, -1, 1) * top) & mask,
            Kind.Whole => (ulong)Math.Round(Math.Clamp((double)value, 0, top)),
            Kind.WholeSigned => (ulong)(long)Math.Round(Math.Clamp((double)value, -top - 1, top)) & mask,
            _ => BitConverter.HalfToUInt16Bits((Half)value),
        };
    }

    static float Decode(Kind kind, int bits, ulong held)
    {
        long signed = (long)(held << (64 - bits)) >> (64 - bits);
        return kind switch
        {
            Kind.Fraction => held / (float)((1UL << bits) - 1),
            Kind.Signed => signed / (float)((1 << (bits - 1)) - 1),
            Kind.Whole => held,
            Kind.WholeSigned => signed,
            _ => (float)BitConverter.UInt16BitsToHalf((ushort)held),
        };
    }

    [Test]
    public static void ValuesPackIntoTheBitsOfTheirFormat()
    {
        var s = new MathSamples(91);
        foreach (var format in formats)
            for (int i = 0; i < 400; i++)
            {
                // Within the range, a little past it, and far past it.
                float most = format.Kind switch { Kind.Whole => 300, Kind.WholeSigned => 40000, Kind.Half => 60000, _ => 1.3f };
                if (i % 10 == 0 && format.Kind != Kind.Half) most *= 100;
                if (format.Kind == Kind.Half && i % 2 == 0) most = 2;
                var v = s.V4(most);
                var packed = (IPackedVector)Activator.CreateInstance(format.Type);
                packed.PackFromVector4(v);
                foreach (var (part, shift, bits) in format.Channels)
                {
                    ulong expected = Encode(format.Kind, bits, Part(v, part)), got = Bits(packed) >> shift & (1UL << bits) - 1;
                    // (halfway between two steps the float product may fall to either)
                    double scaled = Math.Abs(Part(v, part) * (double)((1UL << (format.Kind == Kind.Signed ? bits - 1 : bits)) - 1));
                    bool half = format.Kind is Kind.Fraction or Kind.Signed && Math.Abs(scaled - Math.Floor(scaled) - .5) < 1e-2;
                    Check.That(got == expected || half, $"{format.Type.Name}: {Part(v, part)} in channel {part} is {got:X}, not {expected:X}");
                }
            }
    }

    [Test]
    public static void BitsUnpackToTheirValues()
    {
        var random = new Random(92);
        foreach (var format in formats)
        {
            var property = format.Type.GetProperty("PackedValue");
            for (int i = 0; i < 400; i++)
            {
                ulong all = (ulong)random.NextInt64(long.MinValue, long.MaxValue);
                // (no infinities or NaN: the format as XNA has it knows none)
                if (format.Kind == Kind.Half) all &= 0xBFFFBFFFBFFFBFFF;
                int size = System.Runtime.InteropServices.Marshal.SizeOf(property.PropertyType) * 8;
                if (size < 64) all &= (1UL << size) - 1;
                object packed = Activator.CreateInstance(format.Type);
                property.SetValue(packed, Convert.ChangeType(all, property.PropertyType));
                var v = ((IPackedVector)packed).ToVector4();
                for (int part = 0; part < 4; part++)
                {
                    float expected = Part(format.Missing, part);
                    foreach (var c in format.Channels) if (c.Part == part) expected = Decode(format.Kind, c.Bits, all >> c.Shift & (1UL << c.Bits) - 1);
                    Check.Near(Part(v, part), expected, MathF.Abs(expected) * 1e-6f, $"{format.Type.Name} {all:X} channel {part}");
                }
                // And packing them again gives the bits back; the lowest signed step is the one that has a twin.
                var again = (IPackedVector)Activator.CreateInstance(format.Type);
                again.PackFromVector4(v);
                bool twin = format.Kind == Kind.Signed && format.Channels.Any(c => (all >> c.Shift & (1UL << c.Bits) - 1) == 1UL << (c.Bits - 1));
                Check.That(Bits(again) == all || twin, $"{format.Type.Name}: {all:X} came back as {Bits(again):X}");
            }
        }
    }

    [Test]
    public static void ConstructorsOwnConversionsAndEquality()
    {
        var s = new MathSamples(93);
        foreach (var format in formats.Where(f => f.Type != typeof(Color)))
            for (int i = 0; i < 20; i++)
            {
                var v = s.V4(.2f) + new Vector4(.6f);
                if (format.Kind is Kind.Whole or Kind.WholeSigned) v *= 100;
                IPackedVector Packed(Vector4 from) { var p = (IPackedVector)Activator.CreateInstance(format.Type); p.PackFromVector4(from); return p; }
                IPackedVector packed = Packed(v), other = Packed(new Vector4(0, v.Y, v.Z, v.W > .5f ? 0 : 1));
                int made = 0;
                foreach (var constructor in format.Type.GetConstructors())
                {
                    var parameters = constructor.GetParameters();
                    object[] args = parameters.Length == 1 && parameters[0].ParameterType != typeof(float)
                        ? [parameters[0].ParameterType == typeof(Vector2) ? new Vector2(v.X, v.Y) : parameters[0].ParameterType == typeof(Vector3) ? new Vector3(v.X, v.Y, v.Z) : v]
                        : [.. parameters.Select((p, k) => (object)(format.Type == typeof(Alpha8) ? v.W : Part(v, k)))];
                    Check.That(constructor.Invoke(args).Equals(packed), $"{format.Type.Name} from {parameters.Length} {parameters[0].ParameterType.Name}");
                    made++;
                }
                Check.That(made >= 1, "it has a constructor");
                foreach (string name in new[] { "ToVector2", "ToVector3", "ToAlpha", "ToSingle" })
                {
                    if (format.Type.GetMethod(name) is not { } method) continue;
                    var whole = packed.ToVector4();
                    object expected = name switch { "ToVector2" => new Vector2(whole.X, whole.Y), "ToVector3" => new Vector3(whole.X, whole.Y, whole.Z), "ToAlpha" => whole.W, _ => whole.X };
                    Check.That(method.Invoke(packed, null).Equals(expected), $"{format.Type.Name}.{name}");
                }
                bool Op(string name, object a, object b) => (bool)format.Type.GetMethod(name).Invoke(null, [a, b]);
                var same = Packed(v);
                Check.That(packed.Equals(same) && packed.GetHashCode() == same.GetHashCode() && Op("op_Equality", packed, same) && !Op("op_Inequality", packed, same), $"{format.Type.Name} equal");
                Check.That(!packed.Equals(other) && !Op("op_Equality", packed, other) && Op("op_Inequality", packed, other) && !packed.Equals("no"), $"{format.Type.Name}: {packed} is not {other}");
                Check.That(packed.ToString() == same.ToString() && packed.ToString().Length > 0, "as text");
            }
    }

    [Test]
    public static void EveryHalfUnpacksAsTheHardwareHasIt()
    {
        for (int i = 0; i < 65536; i++)
        {
            if ((i & 0x7C00) == 0x7C00) continue;
            float expected = (float)BitConverter.UInt16BitsToHalf((ushort)i), got = new HalfSingle { PackedValue = (ushort)i }.ToSingle();
            Check.That(BitConverter.SingleToInt32Bits(got) == BitConverter.SingleToInt32Bits(expected), $"{i:X4} is {got}, not {expected}");
        }
    }

    [Test]
    public static void FloatsRoundToTheNearestHalf()
    {
        void Same(float f)
        {
            ushort expected = BitConverter.HalfToUInt16Bits((Half)f), got = new HalfSingle(f).PackedValue;
            Check.That(got == expected, $"{f:R} ({BitConverter.SingleToInt32Bits(f):X8}) is {got:X4}, not {expected:X4}");
        }
        for (int i = 0; i < 0x7C00; i++)
        {
            // Each half, what is exactly between it and the next (to even), and a hair to either side.
            float low = (float)BitConverter.UInt16BitsToHalf((ushort)i), high = i == 0x7BFF ? 65536 : (float)BitConverter.UInt16BitsToHalf((ushort)(i + 1)), middle = low + (high - low) / 2;
            foreach (float f in new[] { low, middle, MathF.BitDecrement(middle), MathF.BitIncrement(middle) }) { Same(f); Same(-f); }
        }
        var random = new Random(94);
        for (int i = 0; i < 300000; i++)
        {
            float f = BitConverter.Int32BitsToSingle(random.Next(int.MinValue, int.MaxValue));
            if (!float.IsNaN(f)) Same(f);
        }
        Same(float.PositiveInfinity); Same(float.NegativeInfinity); Same(float.Epsilon); Same(float.MaxValue);
        Check.That((new HalfSingle(float.NaN).PackedValue & 0x7C00) == 0x7C00 && (new HalfSingle(float.NaN).PackedValue & 0x3FF) != 0, "not a number stays none");
    }

    [Test]
    public static void EveryHalfUnpacks()
    {
        for (int bits = 0; bits < 65536; bits++)
        {
            float got = new HalfSingle { PackedValue = (ushort)bits }.ToSingle(), expected = (float)BitConverter.UInt16BitsToHalf((ushort)bits);
            Check.That(got.Equals(expected), $"{bits:x4}: {got}, not {expected}");
        }
    }
}
