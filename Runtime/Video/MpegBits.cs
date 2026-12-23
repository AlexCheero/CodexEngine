namespace CodexEngine.Video;

/// <summary>Reads bits from a growing piece of a stream: loads more when it runs out, and forgets what was read when it does.</summary>
abstract class MpegBits
{
    public byte[] Bytes;
    /// <summary>How much of <see cref="Bytes"/> is filled.</summary>
    public int Length;
    /// <summary>The next bit.</summary>
    public int Bit;
    /// <summary>Nothing more will come than what is here.</summary>
    public bool Ended;
    /// <summary>Off while someone looks ahead and means to come back.</summary>
    protected bool Forget = true;

    protected MpegBits(int size) => Bytes = new byte[size];

    /// <summary>Adds some more, or sets <see cref="Ended"/>.</summary>
    protected abstract void Load();

    public bool Has(int count)
    {
        while (((long)Length << 3) - Bit < count) { if (Ended) return false; Load(); }
        return true;
    }

    protected void Discard()
    {
        int read = Math.Min(Bit >> 3, Length);
        if (read == 0) return;
        Buffer.BlockCopy(Bytes, read, Bytes, 0, Length - read);
        Length -= read;
        Bit -= read << 3;
    }

    /// <summary>Makes room for some bytes behind what is there.</summary>
    protected void Room(int count)
    {
        if (Forget) Discard();
        if (Length + count <= Bytes.Length) return;
        // (a picture never is that long: the file has none of the marks it should)
        if (Length + count > 1 << 27) throw new InvalidDataException("no MPEG-1 video: a picture without an end");
        Array.Resize(ref Bytes, Math.Max(Bytes.Length * 2, Length + count));
    }

    public void Clear() { Length = Bit = 0; Ended = false; }

    public int Read(int count)
    {
        if (!Has(count)) return 0;
        int value = 0;
        while (count > 0)
        {
            int left = 8 - (Bit & 7), take = Math.Min(left, count);
            value = value << take | Bytes[Bit >> 3] >> (left - take) & 0xff >> (8 - take);
            Bit += take; count -= take;
        }
        return value;
    }

    public void Skip(int count) { if (Has(count)) Bit += count; }
    public void Align() => Bit = Bit + 7 & ~7;

    public int SkipBytes(byte value)
    {
        Align();
        int skipped = 0;
        while (Has(8) && Bytes[Bit >> 3] == value) { Bit += 8; skipped++; }
        return skipped;
    }

    /// <summary>Goes behind the next 00 00 01 xx and returns xx, or -1 at the end.</summary>
    public int NextStart()
    {
        Align();
        while (Has(40))
        {
            int at = Bit >> 3;
            if (Bytes[at] == 0 && Bytes[at + 1] == 0 && Bytes[at + 2] == 1) { Bit = (at + 4) << 3; return Bytes[at + 3]; }
            Bit += 8;
        }
        return -1;
    }

    public int FindStart(int code)
    {
        int found;
        do found = NextStart(); while (found != code && found != -1);
        return found;
    }

    /// <summary>Whether that mark is still to come, without going there.</summary>
    public bool HasStart(int code)
    {
        int back = Bit;
        Forget = false;
        bool found = FindStart(code) != -1;
        Bit = back; Forget = true;
        return found;
    }

    /// <summary>Whether one of the next bits is set, or of as many as there still are.</summary>
    public bool AnyOf(int count)
    {
        if (!Has(count)) count = Math.Max(0, (Length << 3) - Bit);
        int value = Read(count);
        Bit -= count;
        return value != 0;
    }

    /// <summary>A code of varying length from one of the tables.</summary>
    public int Code(int[] table)
    {
        int at = 0;
        do
        {
            int bit = 0;
            if (Bit >> 3 < Length || Has(1)) { bit = Bytes[Bit >> 3] >> (7 - (Bit & 7)) & 1; Bit++; }
            int entry = (at + bit) * 2;
            at = table[entry];
            if (at <= 0) return table[entry + 1];
        }
        while (true);
    }
}

/// <summary>The file: a stream that can be sought in, read a piece at a time.</summary>
sealed class MpegSource(Stream stream) : MpegBits(1 << 17)
{
    public readonly long Size = stream.Length;

    protected override void Load()
    {
        // (a packet is at most 64 KB, so half of the buffer always suffices)
        if (Forget) Discard();
        if (Length == Bytes.Length) Room(Bytes.Length);
        int read = stream.Read(Bytes, Length, Bytes.Length - Length);
        if (read == 0) Ended = true;
        Length += read;
    }

    public long Tell => stream.Position - Length + (Bit >> 3);
    public void Seek(long at) { Clear(); stream.Position = Math.Clamp(at, 0, Size); }
}

/// <summary>What the packets of one kind carry, put together again; the file hands on the next ones when it runs out.</summary>
sealed class MpegPackets(MpegFile file, bool sound) : MpegBits(1 << 17)
{
    protected override void Load() => file.Feed(sound);
    public void Write(byte[] from, int at, int count)
    {
        Room(count);
        Buffer.BlockCopy(from, at, Bytes, Length, count);
        Length += count;
    }
}
