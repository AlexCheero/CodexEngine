using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace CodexNetworking.Serialization
{
    /// <summary>
    /// Packs values of arbitrary bit width into a byte span, least significant bit first. Never
    /// throws on a full buffer: a write that does not fit returns false, leaves the stream unchanged
    /// and sets <see cref="Overflowed"/>, so a packet builder can stop and send what fits. Call
    /// <see cref="Flush"/> before using the bytes; it writes the pending partial byte and returns the
    /// byte count. The layout is the protocol: <see cref="BitReader"/> mirrors it exactly.
    /// </summary>
    public ref struct BitWriter
    {
        private readonly Span<byte> _buffer;
        private ulong _scratch;
        private int _scratchBits;
        private int _byteIndex;
        private bool _overflowed;

        public BitWriter(Span<byte> buffer)
        {
            _buffer = buffer;
            _scratch = 0;
            _scratchBits = 0;
            _byteIndex = 0;
            _overflowed = false;
        }

        public int CapacityBits => _buffer.Length * 8;

        public int BitsWritten => _byteIndex * 8 + _scratchBits;

        public int BitsRemaining => CapacityBits - BitsWritten;

        /// <summary>Bytes needed to hold everything written so far, partial byte included.</summary>
        public int BytesWritten => (BitsWritten + 7) >> 3;

        public bool Overflowed => _overflowed;

        public bool IsAligned => _scratchBits == 0;

        /// <summary>Writes the low <paramref name="bits"/> bits of <paramref name="value"/> (1..32).</summary>
        public bool WriteBits(uint value, int bits)
        {
            if (bits < 1 || bits > 32)
                throw new ArgumentOutOfRangeException(nameof(bits));
            if (BitsRemaining < bits)
            {
                _overflowed = true;
                return false;
            }
            if (bits < 32)
                value &= (1u << bits) - 1;
            _scratch |= (ulong)value << _scratchBits;
            _scratchBits += bits;
            if (_scratchBits >= 32)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(_buffer.Slice(_byteIndex), (uint)_scratch);
                _byteIndex += 4;
                _scratch >>= 32;
                _scratchBits -= 32;
            }
            while (_scratchBits >= 8)
            {
                _buffer[_byteIndex++] = (byte)_scratch;
                _scratch >>= 8;
                _scratchBits -= 8;
            }
            return true;
        }

        /// <summary>Writes a two's complement value in <paramref name="bits"/> bits (2..32); the range is [-2^(bits-1), 2^(bits-1)-1].</summary>
        public bool WriteSignedBits(int value, int bits)
        {
            if (bits < 2)
                throw new ArgumentOutOfRangeException(nameof(bits));
            return WriteBits((uint)value, bits);
        }

        public bool WriteBool(bool value) => WriteBits(value ? 1u : 0u, 1);

        public bool WriteByte(byte value) => WriteBits(value, 8);

        public bool WriteUInt16(ushort value) => WriteBits(value, 16);

        public bool WriteUInt32(uint value) => WriteBits(value, 32);

        public bool WriteInt32(int value) => WriteBits((uint)value, 32);

        public bool WriteUInt64(ulong value)
        {
            if (BitsRemaining < 64)
            {
                _overflowed = true;
                return false;
            }
            WriteBits((uint)value, 32);
            WriteBits((uint)(value >> 32), 32);
            return true;
        }

        public bool WriteInt64(long value) => WriteUInt64((ulong)value);

        /// <summary>Writes an integer known to lie in [min, max] using the fewest bits for that range.</summary>
        public bool WriteRange(int value, int min, int max)
        {
            if (min > max)
                throw new ArgumentException("min must not exceed max");
            if (value < min || value > max)
                throw new ArgumentOutOfRangeException(nameof(value));
            int bits = BitsRequired((uint)(max - min));
            return bits == 0 || WriteBits((uint)(value - min), bits);
        }

        /// <summary>An integer as zigzag (small magnitudes of either sign small): 0, -1, 1, -2 ... to 0, 1, 2, 3 ...</summary>
        public static uint ZigZag(int value) => (uint)((value << 1) ^ (value >> 31));

        /// <summary>
        /// An unsigned integer in as few bits as its size needs: a unary prefix, then 4, 8 or 16 bits, or all
        /// <paramref name="naturalBits"/> (a bucket at least as wide as that is skipped). Small counts, revisions and
        /// tick stamps cost 5 to 18 bits instead of 32. Read with <see cref="BitReader.ReadVar"/> and the same width.
        /// </summary>
        public bool WriteVar(uint value, int naturalBits)
        {
            int start = BitsWritten;
            return VarParts(value, naturalBits) || Undo(start);
        }

        // A value of several parts goes whole or not at all: takes back the parts that did fit. Always false.
        private bool Undo(int start)
        {
            Seek(start);
            return false;
        }

        private bool VarParts(uint value, int naturalBits)
        {
            if (naturalBits > 4 && value < 1u << 4)
                return WriteBool(false) && WriteBits(value, 4);
            if (naturalBits > 4)
                WriteBool(true);
            if (naturalBits > 8 && value < 1u << 8)
                return WriteBool(false) && WriteBits(value, 8);
            if (naturalBits > 8)
                WriteBool(true);
            if (naturalBits > 16 && value < 1u << 16)
                return WriteBool(false) && WriteBits(value, 16);
            if (naturalBits > 16)
                WriteBool(true);
            return WriteBits(value, naturalBits);
        }

        /// <summary>
        /// A quantized value of <paramref name="bits"/> bits as its change from <paramref name="before"/> (the value the
        /// receiver holds), when that is smaller: a unary prefix, then the zigzag change in 6, 12 or 18 bits, or the value
        /// itself. A walker's position a few ticks on costs about 14 bits an axis instead of 24. Values of 8 bits or fewer
        /// go as they are. Read with <see cref="BitReader.ReadRelative"/> and the same <paramref name="before"/>.
        /// </summary>
        public bool WriteRelative(uint now, uint before, int bits)
        {
            int start = BitsWritten;
            return RelativeParts(now, before, bits) || Undo(start);
        }

        private bool RelativeParts(uint now, uint before, int bits)
        {
            if (bits <= 8)
                return WriteBits(now, bits);
            long change = (long)now - before;
            ulong zig = (ulong)((change << 1) ^ (change >> 63));
            for (int width = 6; width < bits && width <= 18; width += 6)
            {
                if (zig < 1UL << width)
                    return WriteBool(false) && WriteBits((uint)zig, width);
                WriteBool(true);
            }
            return WriteBits(now, bits);
        }

        /// <summary>
        /// A double that is a whole number of <paramref name="step"/>s (a time made as <c>tick * step</c>) as that number,
        /// zigzag and <see cref="WriteVar"/>: about 20 bits for a time in a long session instead of 64; anything else in
        /// full after a 0 bit. Read with <see cref="BitReader.ReadTickTime"/> and the same step; comes back bit for bit.
        /// </summary>
        public bool WriteTickTime(double value, double step)
        {
            int start = BitsWritten;
            double k = Math.Round(value / step);
            if (Math.Abs(k) < 1 << 30 && BitConverter.DoubleToInt64Bits((int)k * step) == BitConverter.DoubleToInt64Bits(value))
                return WriteBool(true) && WriteVar(ZigZag((int)k), 32) || Undo(start);
            return WriteBool(false) && WriteInt64(BitConverter.DoubleToInt64Bits(value)) || Undo(start);
        }

        /// <summary>Pads with zero bits up to the next byte boundary.</summary>
        public bool Align()
        {
            if (_scratchBits == 0)
                return true;
            return WriteBits(0, 8 - _scratchBits);
        }

        /// <summary>Writes raw bytes; bulk copies when aligned, bit-packs otherwise.</summary>
        public bool WriteBytes(ReadOnlySpan<byte> bytes)
        {
            if (BitsRemaining < bytes.Length * 8)
            {
                _overflowed = true;
                return false;
            }
            if (_scratchBits == 0)
            {
                bytes.CopyTo(_buffer.Slice(_byteIndex));
                _byteIndex += bytes.Length;
                return true;
            }
            for (int i = 0; i < bytes.Length; i++)
                WriteBits(bytes[i], 8);
            return true;
        }

        /// <summary>
        /// Writes the pending partial byte into the buffer and returns the number of bytes used.
        /// Writing may continue afterwards; the partial byte is rewritten as it fills.
        /// </summary>
        public int Flush()
        {
            if (_scratchBits > 0)
                _buffer[_byteIndex] = (byte)_scratch;
            return BytesWritten;
        }

        /// <summary>
        /// Moves the write position back to an earlier <see cref="BitsWritten"/> value and clears the
        /// overflow flag, discarding everything written after it. Lets a packet builder drop the last
        /// record when it did not fit.
        /// </summary>
        public void Rewind(int bitsWritten)
        {
            if (bitsWritten > BitsWritten)
                throw new ArgumentOutOfRangeException(nameof(bitsWritten));
            Seek(bitsWritten);
            _overflowed = false;
        }

        /// <summary>
        /// Moves the write position to any bit offset inside the buffer, keeping the bytes already
        /// there and the overflow flag. Used to patch a value written earlier (seek back, write, seek
        /// to the end again). Writes after a forward seek assume the bytes in between were written
        /// before. A failed write only reports failure for that call: later, smaller writes may still
        /// fit, which is why <see cref="Overflowed"/> stays set until a <see cref="Rewind"/>.
        /// </summary>
        public void Seek(int bitPosition)
        {
            if (bitPosition < 0 || bitPosition > CapacityBits)
                throw new ArgumentOutOfRangeException(nameof(bitPosition));
            // The pending partial byte goes in beside the bits already there: after a patch they are what was written behind it.
            if (_scratchBits > 0)
                _buffer[_byteIndex] = (byte)(_scratch | (_buffer[_byteIndex] & (0xFFu << _scratchBits)));
            _byteIndex = bitPosition >> 3;
            _scratchBits = bitPosition & 7;
            _scratch = _scratchBits == 0 ? 0UL : (ulong)(_buffer[_byteIndex] & ((1 << _scratchBits) - 1));
        }

        /// <summary>Bits needed to represent any value in [0, maxValue]; 0 for maxValue 0.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int BitsRequired(uint maxValue)
        {
            return 32 - BitOperations.LeadingZeroCount(maxValue);
        }
    }
}
