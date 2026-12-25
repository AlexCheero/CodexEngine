using CodexECS;
using CodexNetworking.FixedPoint;
using CodexNetworking.Serialization;
using System.Runtime.InteropServices;

namespace CodexEngine.Tests;

/// <summary>Quantize, BlitSerializer, the inline buffers, entity fields and the replication attributes.</summary>
static class NetQuantizeTests
{
    /// <summary>A float comes back within half a step (plus the float grid), its bits are monotonic, and the ends are exact.</summary>
    [Test]
    public static void FloatsComeBackWithinTheStep()
    {
        var random = new Random(21);
        foreach (var (min, max, step) in new[] { (-1f, 1f, 0.001f), (0f, 100f, 0.01f), (-512f, 512f, 1 / 256f), (-3.2f, 3.2f, 0.0001f), (0f, 1f, 1f), (-20000f, 20000f, 0.01f), (5f, 6f, 0.3f) })
        {
            int bits = Quantize.BitsForPrecision(min, max, step);
            double grid = ((double)max - min) / ((1L << bits) - 1);
            Check.That(grid <= step * 1.0000001 && (bits == 1 || ((double)max - min) / ((1L << (bits - 1)) - 1) > step * 0.999), $"[{min}, {max}] at {step}: {bits} bits is the fewest that keep the step");
            Check.That(Quantize.BitsToFloat(Quantize.FloatToBits(min, min, max, bits), min, max, bits) == min, "the minimum is exact");
            Check.That(Quantize.BitsToFloat(Quantize.FloatToBits(max, min, max, bits), min, max, bits) == max, "the maximum is exact");
            Check.That(Quantize.FloatToBits(min - 10, min, max, bits) == 0 && Quantize.FloatToBits(float.PositiveInfinity, min, max, bits) == (1u << bits) - 1, "outside the range clamps");
            uint previous = 0;
            for (int i = 0; i <= 2000; i++)
            {
                float value = i == 2000 ? max : min + (max - min) * i / 2000f;
                uint q = Quantize.FloatToBits(value, min, max, bits);
                Check.That(q >= previous, "larger values have larger bits");
                previous = q;
                value = min + (float)random.NextDouble() * (max - min);
                float back = Quantize.BitsToFloat(Quantize.FloatToBits(value, min, max, bits), min, max, bits);
                Check.That(Math.Abs((double)back - value) <= grid * 0.5 + MathF.BitIncrement(MathF.Max(MathF.Abs(min), MathF.Abs(max))) - MathF.Max(MathF.Abs(min), MathF.Abs(max)), $"{value} came back {back} (step {grid})");
                Check.That(Quantize.FloatToBits(back, min, max, bits) == Quantize.FloatToBits(value, min, max, bits), "quantizing twice changes nothing");
            }
        }
        Check.That(Quantize.BitsForPrecision(0, 1e12f, 1e-6f) == 32, "a range too fine is capped at 32 bits");
        uint full = Quantize.FloatToBits(0.25f, 0, 1, 32);
        Check.That(Quantize.BitsToFloat(full, 0, 1, 32) == 0.25f, "32 bits");
    }

    [Test]
    public static void DoublesKeepThePrecisionAFloatWouldLose()
    {
        const double min = 0, max = 100_000;
        int bits = Quantize.BitsForPrecision((float)min, (float)max, 0.001f);
        var random = new Random(2);
        bool floatWorse = false;
        for (int i = 0; i < 5000; i++)
        {
            double value = random.NextDouble() * max;
            double back = Quantize.BitsToDouble(Quantize.DoubleToBits(value, min, max, bits), min, max, bits);
            Check.That(Math.Abs(back - value) <= 0.0005001, $"{value} came back {back}");
            if (Math.Abs((double)(float)value - value) > 0.0005001) floatWorse = true;
        }
        Check.That(floatWorse, "the same value through a float would not have kept it");
        Check.That(Quantize.DoubleToBits(-1, min, max, bits) == 0 && Quantize.BitsToDouble(Quantize.DoubleToBits(1e9, min, max, bits), min, max, bits) == max, "outside the range clamps");
    }

    [Test]
    public static void FixedPointKeepsItsFractionBitsExactly()
    {
        var random = new Random(4);
        Fix64 min = Fix64.FromInt(-300), max = Fix64.FromInt(500);
        for (int fraction = 0; fraction <= 16; fraction++)
        {
            int bits = Quantize.FixedBits(min, max, fraction);
            Check.That(bits == BitWriter.BitsRequired((uint)(800 << fraction)), "bits for the range");
            for (int i = 0; i < 500; i++)
            {
                Fix64 value = Fix64.FromRaw(random.NextInt64(min.Raw, max.Raw + 1));
                uint q = Quantize.FixedToBits(value, min, max, fraction);
                Fix64 back = Quantize.BitsToFixed(q, min, fraction);
                long step = 1L << (16 - fraction);
                Check.That(q <= (ulong)((1L << bits) - 1) && back.Raw <= value.Raw && value.Raw - back.Raw < step, $"{value} came back {back} at {fraction} bits");
                Check.That(Quantize.FixedToBits(back, min, max, fraction) == q, "stable");
            }
            Check.That(Quantize.FixedToBits(max + Fix64.One, min, max, fraction) == Quantize.FixedToBits(max, min, max, fraction), "above clamps");
            Check.That(Quantize.FixedToBits(min - Fix64.One, min, max, fraction) == 0, "below clamps");
        }
        Check.That(Throws(() => Quantize.FixedBits(max, min, 4)) && Throws(() => Quantize.FixedBits(Fix64.FromInt(-100000), Fix64.FromInt(100000), 16)) && Throws(() => Quantize.FixedBits(min, max, 17)), "bad ranges throw");
        Check.That(Throws(() => Quantize.BitsForPrecision(1, 1, 0.1f)) && Throws(() => Quantize.BitsForPrecision(0, 1, 0)) && Throws(() => Quantize.FloatToBits(0, 0, 1, 0)) && Throws(() => Quantize.BitsToFloat(0, 0, 1, 33)), "bad precisions throw");
    }

    [Test]
    public static void QuaternionsSurviveSmallestThree()
    {
        var random = new Random(8);
        foreach (int bits in new[] { 2, 9, 10, 15, 20 })
        {
            // The kept components are off by half a step each; the angle between the two rotations stays within a few of them.
            double step = Math.Sqrt(2) / ((1 << bits) - 1), worst = 0;
            for (int i = 0; i < 3000; i++)
            {
                double[] q = [random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1];
                if (i < 8) { q = [0, 0, 0, 0]; q[i % 4] = i < 4 ? 1 : -1; }
                double length = Math.Sqrt(q.Sum(c => c * c));
                if (length < 0.1) continue;
                float scale = i < 8 ? 1 : (float)(random.NextDouble() * 5 + 0.1);
                ulong packed = Quantize.QuaternionToBits((float)q[0] * scale, (float)q[1] * scale, (float)q[2] * scale, (float)q[3] * scale, bits);
                Check.That(packed >> Quantize.QuaternionBits(bits) == 0, "it fits in the bits it says");
                Quantize.BitsToQuaternion(packed, bits, out float x, out float y, out float z, out float w);
                double dot = Math.Abs(q[0] * x + q[1] * y + q[2] * z + q[3] * w) / length;
                if (bits > 2) Check.That(Math.Abs(Math.Sqrt((double)x * x + (double)y * y + (double)z * z + (double)w * w) - 1) < 1e-3, "unit length");
                worst = Math.Max(worst, Math.Acos(Math.Min(1, dot)));
            }
            Check.That(worst < step * 1.8 + 6e-4, $"{bits} bits: the worst angle is {worst} (step {step})");
        }
        Quantize.BitsToQuaternion(Quantize.QuaternionToBits(0, 0, 0, 0, 10), 10, out _, out _, out _, out float identity);
        Check.That(identity > 0.99f, "a zero quaternion is the identity");
        Check.That(Throws(() => Quantize.QuaternionToBits(0, 0, 0, 1, 1)) && Throws(() => Quantize.QuaternionToBits(0, 0, 0, 1, 21)) && Throws(() => Quantize.BitsToQuaternion(0, 21, out _, out _, out _, out _)), "unsupported widths throw");
        for (float v = -1; v <= 1; v += 0.01f) Check.Near(Quantize.BitsToUnit(Quantize.UnitToBits(v, 12), 12), v, 0.0003f, "unit component");
    }

    static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Odd : IComponent { public int A; public short B; public byte C; public long D; public byte E; }

    struct Wide : IComponent { public Inline16<long> Cells; }

    static void BlitRoundTrip<T>(Random random, Func<T> make, int fewestWords) where T : unmanaged
    {
        var serializer = BlitSerializer<T>.Default;
        var buffer = new byte[BlitSerializer<T>.Size * 2 + 64];
        for (int i = 0; i < 400; i++)
        {
            T value = make(), baseline = i % 5 == 0 ? value : make();
            if (i % 5 == 1)
            {
                baseline = value;
                MemoryMarshal.AsBytes(new Span<T>(ref baseline))[random.Next(BlitSerializer<T>.Size)] ^= 1; // one word apart
            }
            var writer = new BitWriter(buffer);
            writer.WriteBool(true);
            serializer.Write(ref writer, value, null);
            int fullBits = writer.BitsWritten - 1;
            serializer.WriteDelta(ref writer, baseline, value, null);
            int deltaBits = writer.BitsWritten - 1 - fullBits;
            Check.That(fullBits == BlitSerializer<T>.Size * 8, "the full form is the bytes");
            if (i % 5 == 0) Check.That(deltaBits == BlitSerializer<T>.WordCount, "an unchanged value costs its mask");
            if (i % 5 == 1) Check.That(deltaBits <= BlitSerializer<T>.WordCount + 32, "one changed word costs one word");
            int length = writer.Flush();
            var reader = new BitReader(buffer.AsSpan(0, length));
            reader.ReadBool(out _);
            Check.That(serializer.Read(ref reader, out T full, null) && Same(full, value), "full");
            Check.That(serializer.ReadDelta(ref reader, baseline, out T delta, null) && Same(delta, value), "delta");
            var cut = new BitReader(buffer.AsSpan(0, random.Next(0, BlitSerializer<T>.Size)));
            Check.That(!serializer.Read(ref cut, out _, null), "a cut stream fails");
        }
        Check.That(BlitSerializer<T>.WordCount == fewestWords, "word count");
    }

    static bool Same<T>(T a, T b) where T : unmanaged => MemoryMarshal.AsBytes(new ReadOnlySpan<T>(ref a)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(ref b)));

    [Test]
    public static void BlitRoundTripsAnyStruct()
    {
        var random = new Random(6);
        T Any<T>() where T : unmanaged { T v = default; random.NextBytes(MemoryMarshal.AsBytes(new Span<T>(ref v))); return v; }
        BlitRoundTrip(random, Any<Odd>, 4);
        BlitRoundTrip(random, Any<Wide>, 32);
        BlitRoundTrip(random, Any<byte>, 1);
        BlitRoundTrip(random, Any<Int128>, 4);
        Check.That(ReferenceEquals(NetSerializer<Odd>.Instance, BlitSerializer<Odd>.Default), "blit is the default serializer");
        bool threw = false;
        try { NetSerializer<Odd>.Instance = null; } catch (ArgumentNullException) { threw = true; }
        Check.That(threw, "a null serializer is refused");
    }

    /// <summary>Compares every buffer size against a List over the same random adds, removes and clears.</summary>
    [Test]
    public static void InlineBuffersBehaveAsLists()
    {
        var random = new Random(13);
        void Run(int capacity, Func<int, bool> add, Action<int> removeAt, Action clear, Func<int[]> live, Func<int[]> all, Func<int> count)
        {
            var model = new List<int>();
            for (int i = 0; i < 2000; i++)
            {
                int roll = random.Next(100);
                if (roll < 60)
                {
                    int value = random.Next(1, 1000);
                    Check.That(add(value) == model.Count < capacity, $"capacity {capacity}: add says whether it fitted");
                    if (model.Count < capacity) model.Add(value);
                }
                else if (roll < 97 && model.Count > 0) { int at = random.Next(model.Count); removeAt(at); model.RemoveAt(at); }
                else if (roll >= 99) { clear(); model.Clear(); }
                Check.That(count() == model.Count && live().SequenceEqual(model), $"capacity {capacity}: the live items");
                var slots = all();
                Check.That(slots.Length == capacity && slots.Skip(model.Count).All(v => v == 0), $"capacity {capacity}: free slots are zero, so equal contents hash equal");
            }
        }
        Buffer2<int> b2 = default; Run(2, v => b2.Add(v), i => b2.RemoveAt(i), () => b2.Clear(), () => b2.Live().ToArray(), () => b2.All().ToArray(), () => b2.Count);
        Buffer4<int> b4 = default; Run(4, v => b4.Add(v), i => b4.RemoveAt(i), () => b4.Clear(), () => b4.Live().ToArray(), () => b4.All().ToArray(), () => b4.Count);
        Buffer6<int> b6 = default; Run(6, v => b6.Add(v), i => b6.RemoveAt(i), () => b6.Clear(), () => b6.Live().ToArray(), () => b6.All().ToArray(), () => b6.Count);
        Buffer8<int> b8 = default; Run(8, v => b8.Add(v), i => b8.RemoveAt(i), () => b8.Clear(), () => b8.Live().ToArray(), () => b8.All().ToArray(), () => b8.Count);
        Buffer16<int> b16 = default; Run(16, v => b16.Add(v), i => b16.RemoveAt(i), () => b16.Clear(), () => b16.Live().ToArray(), () => b16.All().ToArray(), () => b16.Count);
        Buffer24<int> b24 = default; Run(24, v => b24.Add(v), i => b24.RemoveAt(i), () => b24.Clear(), () => b24.Live().ToArray(), () => b24.All().ToArray(), () => b24.Count);
        Buffer40<int> b40 = default; Run(40, v => b40.Add(v), i => b40.RemoveAt(i), () => b40.Clear(), () => b40.Live().ToArray(), () => b40.All().ToArray(), () => b40.Count);
        Buffer64<int> b64 = default; Run(64, v => b64.Add(v), i => b64.RemoveAt(i), () => b64.Clear(), () => b64.Live().ToArray(), () => b64.All().ToArray(), () => b64.Count);
        Buffer96<int> b96 = default; Run(96, v => b96.Add(v), i => b96.RemoveAt(i), () => b96.Clear(), () => b96.Live().ToArray(), () => b96.All().ToArray(), () => b96.Count);
        b8.Clear(); b8.Add(4); b8.Live()[0] = 9;
        Check.That(b8.Items[0] == 9, "Live is a view, not a copy");
    }

    sealed class TableMap : INetEntityMap
    {
        public Dictionary<uint, Entity> Local = new();
        public bool TryToNet(Entity entity, out uint netId) { foreach (var pair in Local) if (pair.Value.Val == entity.Val) { netId = pair.Key; return true; } netId = 0; return false; }
        public bool TryToLocal(uint netId, out Entity entity) => Local.TryGetValue(netId, out entity);
    }

    [Test]
    public static void EntityFieldsTravelAsNetworkIds()
    {
        var server = new TableMap { Local = { [7] = new Entity(5L << 32 | 100), [9] = new Entity(200) } };
        var client = new TableMap { Local = { [7] = new Entity(33) } };
        var buffer = new byte[64];
        (bool Ok, Entity Got, int Bits) Send(Entity entity, INetEntityMap from, INetEntityMap to)
        {
            var writer = new BitWriter(buffer);
            EntitySerialization.WriteEntity(ref writer, entity, from);
            int bits = writer.BitsWritten;
            var reader = new BitReader(buffer.AsSpan(0, writer.Flush()));
            return (EntitySerialization.ReadEntity(ref reader, to, out var got), got, bits);
        }
        Check.That(Send(new Entity(5L << 32 | 100), server, client) is { Ok: true, Got.Val: 33, Bits: 33 }, "a known entity arrives as the local one");
        Check.That(Send(new Entity(200), server, client) is { Ok: true, Got.Val: 0 }, "one unknown to the receiver reads as null");
        Check.That(Send(new Entity(100), server, client) is { Ok: true, Got.Val: 0, Bits: 1 }, "one unknown to the sender (another version) is sent as absent");
        Check.That(Send(default, server, client) is { Ok: true, Got.Val: 0, Bits: 1 } && Send(new Entity(200), null, null).Got.Val == 0, "null, and no map at all");
        Check.That(Send(new Entity(77), IdentityEntityMap.Instance, IdentityEntityMap.Instance).Got.Val == 77, "lockstep peers share slots");
        var empty = new BitReader(ReadOnlySpan<byte>.Empty);
        Check.That(!EntitySerialization.ReadEntity(ref empty, client, out _), "an empty stream fails");
        var cut = new BitReader(new byte[] { 1 });
        Check.That(!EntitySerialization.ReadEntity(ref cut, client, out _), "a stream cut after the presence bit fails");
    }

    [Test]
    public static void AttributesHoldWhatTheyWereGiven()
    {
        var quantize = new QuantizeAttribute(-1, 2, 0.5f);
        var others = new QuantizeForOthersAttribute(-3, 4, 0.25f);
        var range = new NetRangeAttribute(-7, 9);
        Check.That(quantize is { Min: -1, Max: 2, Precision: 0.5f } && others is { Min: -3, Max: 4, Precision: 0.25f } && range is { Min: -7, Max: 9 }, "ranges");
        Check.That(new NetBitsAttribute(5).Bits == 5 && new NetCountAttribute("Count").CountField == "Count", "bits and count");
        Check.That(new CodexNetworking.Serialization.ReplicatedAttribute().Flags == ReplicationFlags.None && new CodexNetworking.Serialization.ReplicatedAttribute(ReplicationFlags.Predicted | ReplicationFlags.OwnerOnly).Flags == (ReplicationFlags)5, "flags");
        Check.That(new NetEntityAttribute() is Attribute && new NetSkipAttribute() is Attribute && new NetOwnerAttribute() is Attribute, "markers");
    }
}
