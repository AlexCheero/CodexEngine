using CodexNetworking.Serialization;

namespace CodexEngine.Tests;

/// <summary>BitWriter and BitReader: every width at every alignment, the wire layout itself, full buffers and malformed input.</summary>
static class NetBitStreamTests
{
    /// <summary>One value of a random stream: what was written and with which call.</summary>
    struct Item
    {
        public int Kind, Bits;
        public ulong Value;
        public uint Before;
        public byte[] Bytes;
    }

    [Test]
    public static void EveryWidthRoundTripsAtEveryAlignment()
    {
        var buffer = new byte[64];
        for (int offset = 0; offset < 8; offset++)
        {
            for (int bits = 1; bits <= 32; bits++)
            {
                uint mask = bits == 32 ? uint.MaxValue : (1u << bits) - 1;
                foreach (uint value in new[] { 0u, 1u, mask, mask >> 1, 0xA5A5A5A5u & mask, 1u << (bits - 1) })
                {
                    Array.Fill(buffer, (byte)0xFF);
                    var writer = new BitWriter(buffer);
                    if (offset > 0) writer.WriteBits(0x55, offset);
                    // (garbage above the width must not reach the stream)
                    Check.That(writer.WriteBits(value | ~mask, bits), "the write fits");
                    writer.WriteBits(0x2A, 7);
                    Check.That(writer.BitsWritten == offset + bits + 7, "the written bits are counted");
                    Check.That(writer.Flush() == (offset + bits + 7 + 7) / 8 && writer.BytesWritten == (offset + bits + 14) / 8, "the byte count covers the partial byte");
                    var reader = new BitReader(buffer);
                    if (offset > 0) reader.ReadBits(offset, out _);
                    Check.That(reader.ReadBits(bits, out uint back) && back == value, $"{bits} bits at offset {offset}: {back:x} for {value:x}");
                    Check.That(reader.ReadBits(7, out uint after) && after == 0x2A, "the next value is intact");
                    Check.That(reader.BitsRead == writer.BitsWritten, "both sides are at the same bit");
                }
            }
        }
    }

    /// <summary>The layout is the protocol: least significant bit first, little endian, checked against a plain bit list.</summary>
    [Test]
    public static void TheLayoutIsLeastSignificantBitFirst()
    {
        var random = new Random(11);
        for (int round = 0; round < 200; round++)
        {
            var expected = new List<bool>();
            var buffer = new byte[256];
            var writer = new BitWriter(buffer);
            for (int n = random.Next(1, 60); n > 0; n--)
            {
                int bits = random.Next(1, 33);
                uint value = (uint)random.NextInt64(0, 1L << 32);
                writer.WriteBits(value, bits);
                for (int b = 0; b < bits; b++) expected.Add((value >> b & 1) != 0);
            }
            int bytes = writer.Flush();
            Check.That(bytes == (expected.Count + 7) / 8, "byte count");
            for (int i = 0; i < bytes * 8; i++)
                Check.That((buffer[i >> 3] >> (i & 7) & 1) != 0 == (i < expected.Count && expected[i]), $"bit {i}");
        }
        var fixedBytes = new byte[8];
        var fixedWriter = new BitWriter(fixedBytes);
        fixedWriter.WriteBits(0b101, 3);
        fixedWriter.WriteUInt16(0xBEEF);
        fixedWriter.WriteBool(true);
        fixedWriter.Flush();
        Check.That(fixedBytes[0] == 0x7D && fixedBytes[1] == 0xF7 && fixedBytes[2] == 0x0D, "golden bytes " + Convert.ToHexString(fixedBytes));
    }

    [Test]
    public static void SignedValuesKeepTheirSignInEveryWidth()
    {
        var buffer = new byte[16];
        for (int bits = 2; bits <= 32; bits++)
        {
            long low = -(1L << (bits - 1)), high = (1L << (bits - 1)) - 1;
            foreach (long value in new[] { low, low + 1, -1, 0, 1, high - 1, high })
            {
                var writer = new BitWriter(buffer);
                writer.WriteBool(true);
                writer.WriteSignedBits((int)value, bits);
                writer.Flush();
                var reader = new BitReader(buffer);
                reader.ReadBool(out _);
                Check.That(reader.ReadSignedBits(bits, out int back) && back == value, $"{value} in {bits} bits came back {back}");
            }
        }
        for (int v = -300; v <= 300; v++) Check.That(BitReader.UnZigZag(BitWriter.ZigZag(v)) == v, "zigzag");
        foreach (int v in new[] { int.MinValue, int.MaxValue }) Check.That(BitReader.UnZigZag(BitWriter.ZigZag(v)) == v, "zigzag at the ends");
        Check.That(BitWriter.ZigZag(0) == 0 && BitWriter.ZigZag(-1) == 1 && BitWriter.ZigZag(1) == 2 && BitWriter.ZigZag(-2) == 3, "small magnitudes stay small");
    }

    static Item RandomItem(Random random)
    {
        var item = new Item { Kind = random.Next(13), Value = (ulong)random.NextInt64(long.MinValue, long.MaxValue) >> random.Next(64), Before = (uint)random.NextInt64(1L << 32) };
        switch (item.Kind)
        {
            case 0: item.Bits = random.Next(1, 33); item.Value &= item.Bits == 32 ? uint.MaxValue : (1u << item.Bits) - 1; break;
            case 1: item.Value &= 1; break;
            case 2: item.Value &= 0xFF; break;
            case 3: item.Value &= 0xFFFF; break;
            case 4: case 5: item.Value &= 0xFFFFFFFF; break;
            case 8: item.Bits = random.Next(4) switch { 0 => 4, 1 => 8, 2 => 16, _ => 32 }; item.Value &= (1UL << item.Bits) - 1; break;
            case 9:
                item.Bits = random.Next(1, 33);
                ulong mask = (1UL << item.Bits) - 1;
                item.Before &= (uint)mask;
                item.Value = random.Next(2) == 0 ? item.Value & mask : (ulong)Math.Clamp((long)item.Before + random.Next(-5000, 5000), 0, (long)mask);
                break;
            case 10: item.Bytes = new byte[random.Next(0, 20)]; random.NextBytes(item.Bytes); break;
            case 12:
                double time = random.Next(3) switch { 0 => random.Next(-100000, 100000) * (1.0 / 60), 1 => random.NextDouble() * 1e6, _ => random.Next(4) switch { 0 => double.NaN, 1 => -0.0, 2 => double.NegativeInfinity, _ => 1e300 } };
                item.Value = (ulong)BitConverter.DoubleToInt64Bits(time);
                break;
        }
        return item;
    }

    static bool Write(ref BitWriter writer, in Item item) => item.Kind switch
    {
        0 => writer.WriteBits((uint)item.Value, item.Bits),
        1 => writer.WriteBool(item.Value != 0),
        2 => writer.WriteByte((byte)item.Value),
        3 => writer.WriteUInt16((ushort)item.Value),
        4 => writer.WriteUInt32((uint)item.Value),
        5 => writer.WriteInt32((int)(uint)item.Value),
        6 => writer.WriteUInt64(item.Value),
        7 => writer.WriteInt64((long)item.Value),
        8 => writer.WriteVar((uint)item.Value, item.Bits),
        9 => writer.WriteRelative((uint)item.Value, item.Before, item.Bits),
        10 => writer.WriteBytes(item.Bytes),
        11 => writer.Align(),
        _ => writer.WriteTickTime(BitConverter.Int64BitsToDouble((long)item.Value), 1.0 / 60),
    };

    static bool ReadBack(ref BitReader reader, in Item item)
    {
        switch (item.Kind)
        {
            case 0: return reader.ReadBits(item.Bits, out uint bits) && bits == item.Value;
            case 1: return reader.ReadBool(out bool flag) && flag == (item.Value != 0);
            case 2: return reader.ReadByte(out byte b) && b == item.Value;
            case 3: return reader.ReadUInt16(out ushort u16) && u16 == item.Value;
            case 4: return reader.ReadUInt32(out uint u32) && u32 == item.Value;
            case 5: return reader.ReadInt32(out int i32) && i32 == (int)(uint)item.Value;
            case 6: return reader.ReadUInt64(out ulong u64) && u64 == item.Value;
            case 7: return reader.ReadInt64(out long i64) && i64 == (long)item.Value;
            case 8: return reader.ReadVar(item.Bits, out uint var) && var == item.Value;
            case 9: return reader.ReadRelative(item.Before, item.Bits, out uint relative) && relative == item.Value;
            case 10:
                var bytes = new byte[item.Bytes.Length];
                return reader.ReadBytes(bytes) && bytes.AsSpan().SequenceEqual(item.Bytes);
            case 11: return reader.Align() && reader.IsAligned;
            default: return reader.ReadTickTime(1.0 / 60, out double time) && (ulong)BitConverter.DoubleToInt64Bits(time) == item.Value;
        }
    }

    /// <summary>Random streams of every kind of value come back exactly, and every truncation of them fails without throwing.</summary>
    [Test]
    public static void RandomMixedStreamsRoundTripAndEveryTruncationFails()
    {
        var random = new Random(77);
        var buffer = new byte[4096];
        for (int round = 0; round < 1500; round++)
        {
            var items = new Item[random.Next(1, 40)];
            for (int i = 0; i < items.Length; i++) items[i] = RandomItem(random);
            var writer = new BitWriter(buffer);
            for (int i = 0; i < items.Length; i++) Check.That(Write(ref writer, items[i]), "it fits");
            int bits = writer.BitsWritten, length = writer.Flush();
            Check.That(!writer.Overflowed && writer.IsAligned == (bits % 8 == 0) && writer.BitsRemaining == buffer.Length * 8 - bits, "the writer's counts");
            var reader = new BitReader(buffer.AsSpan(0, length));
            for (int i = 0; i < items.Length; i++) Check.That(ReadBack(ref reader, items[i]), $"round {round} item {i} of kind {items[i].Kind} ({items[i].Bits} bits, {items[i].Value:x})");
            Check.That(reader.BitsRead == bits && !reader.Overflowed, "the reader ends where the writer did");

            if (length == 0) continue;
            var cut = new BitReader(buffer.AsSpan(0, random.Next(0, length)));
            bool all = true;
            for (int i = 0; i < items.Length && all; i++) all = ReadBack(ref cut, items[i]);
            Check.That(!all && cut.BitsRemaining >= 0, "a truncated stream does not read to the end");
        }
    }

    [Test]
    public static void SmallValuesCostFewBits()
    {
        static int Var(uint value, int natural) { var w = new BitWriter(new byte[16]); w.WriteVar(value, natural); return w.BitsWritten; }
        static int Relative(uint now, uint before, int bits) { var w = new BitWriter(new byte[16]); w.WriteRelative(now, before, bits); return w.BitsWritten; }
        static int Time(double value, double step) { var w = new BitWriter(new byte[16]); w.WriteTickTime(value, step); return w.BitsWritten; }
        Check.That(Var(15, 32) == 5 && Var(16, 32) == 10 && Var(255, 32) == 10 && Var(256, 32) == 19 && Var(65536, 32) == 35, "the 32-bit buckets");
        Check.That(Var(15, 16) == 5 && Var(255, 16) == 10 && Var(256, 16) == 18, "a 16-bit value skips the bucket of its own width");
        Check.That(Var(200, 8) == 9 && Var(9, 4) == 4, "narrow values");
        Check.That(Relative(1000, 1000, 24) == 7 && Relative(1031, 1000, 24) == 7 && Relative(1032, 1000, 24) == 14 && Relative(968, 1000, 24) == 7, "a change of up to 32 steps down, 31 up in 7 bits");
        Check.That(Relative(1 << 20, 0, 24) == 27 && Relative(9, 3, 8) == 8, "a far change in full after the prefix, a narrow value plain");
        Check.That(Time(3600 * 60 * (1.0 / 60), 1.0 / 60) == 36 && Time(1.0 / 60, 1.0 / 60) == 6 && Time(0.123, 1.0 / 60) == 65, "tick times");
    }

    [Test]
    public static void RangesUseTheFewestBits()
    {
        var random = new Random(5);
        var buffer = new byte[16];
        var ranges = new List<(int Min, int Max)> { (0, 0), (-5, -5), (0, 1), (0, 7), (0, 8), (-100, 100), (int.MinValue, int.MaxValue), (int.MinValue, 0), (-1, int.MaxValue) };
        for (int i = 0; i < 100; i++) { int a = random.Next(int.MinValue, int.MaxValue), b = random.Next(int.MinValue, int.MaxValue); ranges.Add((Math.Min(a, b), Math.Max(a, b))); }
        foreach (var (min, max) in ranges)
        {
            int bits = 0;
            while (bits < 32 && (long)max - min >= 1L << bits) bits++;
            foreach (long candidate in new[] { min, (long)min + 1, ((long)min + max) / 2, (long)max - 1, max })
            {
                int value = (int)Math.Clamp(candidate, min, max);
                var writer = new BitWriter(buffer);
                Check.That(writer.WriteRange(value, min, max) && writer.BitsWritten == bits, $"[{min}, {max}] takes {bits} bits, not {writer.BitsWritten}");
                writer.Flush();
                var reader = new BitReader(buffer);
                Check.That(reader.ReadRange(min, max, out int back) && back == value, $"{value} in [{min}, {max}] came back {back}");
            }
        }
        // 5 bits hold up to 31: what a [0, 20] range never writes is refused and clamps to the minimum.
        var bad = new BitWriter(buffer);
        bad.WriteBits(31, 5);
        bad.Flush();
        var badReader = new BitReader(buffer);
        Check.That(!badReader.ReadRange(0, 20, out int refused) && refused == 0, "a value out of range is malformed");
        for (uint v = 0; v < 70000; v += 7) Check.That(BitWriter.BitsRequired(v) == (v == 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount(v)), "BitsRequired");
        Check.That(BitWriter.BitsRequired(uint.MaxValue) == 32, "BitsRequired of everything");
    }

    [Test]
    public static void AFullBufferRefusesTheWriteAndKeepsWhatIsThere()
    {
        var buffer = new byte[3];
        var writer = new BitWriter(buffer);
        writer.WriteBits(0x1FFFFF, 21);
        Check.That(!writer.WriteBits(0, 4) && writer.Overflowed && writer.BitsWritten == 21, "a write that does not fit leaves the stream as it was");
        Check.That(!writer.WriteUInt64(1) && !writer.WriteBytes(new byte[1]) && writer.BitsWritten == 21, "so do the wide ones");
        Check.That(writer.WriteBits(0b101, 3) && writer.BitsRemaining == 0 && writer.Overflowed, "a smaller write still fits; the flag stays");
        Check.That(writer.Flush() == 3 && buffer[2] == 0xBF, "the bytes");
        writer.Rewind(5);
        Check.That(!writer.Overflowed && writer.BitsWritten == 5 && writer.Flush() == 1 && buffer[0] == 0x1F, "a rewind clears the flag and the bits after it");

        var empty = new BitWriter(Span<byte>.Empty);
        Check.That(!empty.WriteBool(true) && empty.Overflowed && empty.Flush() == 0 && empty.Align(), "an empty buffer");
        var reader = new BitReader(new byte[2]);
        reader.ReadBits(10, out _);
        Check.That(!reader.ReadBits(7, out uint value) && value == 0 && reader.Overflowed && reader.BitsRemaining == 6, "reading past the end yields zero");
        Check.That(!reader.ReadUInt64(out ulong wide) && wide == 0 && !reader.ReadBytes(new byte[1]) && !reader.ReadInt64(out long signed) && signed == 0, "and so do the wide reads");
        Check.That(!reader.ReadSignedBits(12, out int small) && small == 0 && !reader.ReadUInt16(out _) && !reader.ReadByte(out _) && !reader.ReadInt32(out _) && !reader.ReadUInt32(out _), "and the rest");
        Check.That(reader.ReadBits(6, out _) && reader.BitsRemaining == 0, "what is left can still be read");
    }

    [Test]
    public static void AlignmentPaddingMustBeZero()
    {
        var reader = new BitReader(new byte[] { 0b0000_0101, 0x42 });
        reader.ReadBits(3, out _);
        Check.That(!reader.IsAligned && reader.Align() && reader.ReadByte(out byte next) && next == 0x42, "zero padding is skipped");
        var bad = new BitReader(new byte[] { 0b0100_0101, 0x42 });
        bad.ReadBits(3, out _);
        Check.That(!bad.Align(), "padding with a bit set is malformed");
    }

    /// <summary>Seek patches a value written earlier: everything around it survives, whatever the alignment of the patch.</summary>
    [Test]
    public static void SeekingBackPatchesOnlyThePatchedBits()
    {
        var random = new Random(3);
        var buffer = new byte[40];
        for (int round = 0; round < 3000; round++)
        {
            Array.Fill(buffer, (byte)0xEE);
            int before = random.Next(0, 40), width = random.Next(1, 33), after = random.Next(0, 40);
            var head = new bool[before];
            var tail = new bool[after];
            var writer = new BitWriter(buffer);
            for (int i = 0; i < before; i++) writer.WriteBool(head[i] = random.Next(2) == 0);
            int at = writer.BitsWritten;
            writer.WriteBits((uint)random.NextInt64(1L << 32), width);
            for (int i = 0; i < after; i++) writer.WriteBool(tail[i] = random.Next(2) == 0);
            int end = writer.BitsWritten;
            uint patch = (uint)(random.NextInt64(1L << 32) & ((1L << width) - 1));
            writer.Seek(at);
            writer.WriteBits(patch, width);
            writer.Seek(end);
            writer.WriteBits(5, 3);
            int length = writer.Flush();
            var reader = new BitReader(buffer.AsSpan(0, length));
            for (int i = 0; i < before; i++) Check.That(reader.ReadBool(out bool b) && b == head[i], "before the patch");
            Check.That(reader.ReadBits(width, out uint back) && back == patch, "the patch");
            for (int i = 0; i < after; i++) Check.That(reader.ReadBool(out bool b) && b == tail[i], $"bit {i} after a {width}-bit patch at {at}");
            Check.That(reader.ReadBits(3, out uint more) && more == 5, "written after the patch");
            int spare = length * 8 - end - 3;
            Check.That(spare == 0 || reader.ReadBits(spare, out uint zero) && zero == 0, "the spare bits of the last byte are zero");
        }
    }

    [Test]
    public static void WrongArgumentsThrow()
    {
        static bool Throws(int which)
        {
            var writer = new BitWriter(new byte[8]);
            var reader = new BitReader(new byte[8]);
            try
            {
                switch (which)
                {
                    case 0: writer.WriteBits(0, 0); break;
                    case 1: writer.WriteBits(0, 33); break;
                    case 2: writer.WriteSignedBits(0, 1); break;
                    case 3: writer.WriteRange(5, 6, 7); break;
                    case 4: writer.WriteRange(5, 7, 3); break;
                    case 5: writer.Rewind(1); break;
                    case 6: writer.Seek(-1); break;
                    case 7: writer.Seek(65); break;
                    case 8: reader.ReadBits(0, out _); break;
                    case 9: reader.ReadBits(33, out _); break;
                    case 10: reader.ReadSignedBits(1, out _); break;
                    case 11: reader.ReadRange(2, 1, out _); break;
                }
            }
            catch (ArgumentException) { return true; }
            return false;
        }
        for (int i = 0; i < 12; i++) Check.That(Throws(i), $"case {i} throws");
    }

    /// <summary>A reader over random bytes never throws, whatever is asked of it.</summary>
    [Test]
    public static void RandomBytesNeverThrow()
    {
        var random = new Random(9);
        for (int round = 0; round < 5000; round++)
        {
            var bytes = new byte[random.Next(0, 40)];
            random.NextBytes(bytes);
            var reader = new BitReader(bytes);
            for (int i = 0; i < 30; i++)
            {
                var item = RandomItem(random);
                int before = reader.BitsRead;
                ReadBack(ref reader, item);
                reader.ReadRange(-3, random.Next(-3, 1000), out int ranged);
                Check.That(ranged >= -3 && ranged <= 1000 && reader.BitsRead >= before && reader.BitsRemaining >= 0, "the reader stays inside its buffer");
            }
        }
    }

    /// <summary>A number of several parts goes whole or not at all: after a refusal smaller things may follow and are read back.</summary>
    [Test]
    public static void ARefusedNumberLeavesNoPart()
    {
        for (int room = 0; room <= 66; room++)
            for (int which = 0; which < 4; which++)
            {
                var bytes = new byte[12];
                var w = new BitWriter(bytes);
                for (int i = 0; i < 96 - room; i++) w.WriteBool(i % 3 == 0);
                int before = w.BitsWritten;
                bool fits = which switch { 0 => w.WriteVar(70000, 32), 1 => w.WriteRelative(900000, 3, 24), 2 => w.WriteTickTime(1.5, .5), _ => w.WriteTickTime(Math.PI, .5) };
                if (fits) continue;
                Check.That(w.BitsWritten == before && w.Overflowed, $"{which} with {room} bits left wrote {w.BitsWritten - before}");
                for (int i = 0; i < room; i++) Check.That(w.WriteBool(i % 2 == 0), "there is room yet");
                w.Flush();
                var r = new BitReader(bytes);
                for (int i = 0; i < 96; i++) Check.That(r.ReadBool(out bool bit) && bit == (i < before ? i % 3 == 0 : (i - before) % 2 == 0), $"bit {i}");
            }
    }
}
