namespace CodexEngine.Video;

/// <summary>MPEG-1 video, a picture at a time (pl_mpeg's plm_video).</summary>
sealed unsafe class MpegVideo
{
    const int Whole = 1, Predicted = 2, Both = 3;
    const int StartPicture = 0, FirstSlice = 1, LastSlice = 0xAF, UserData = 0xB2, StartSequence = 0xB3, Extension = 0xB5;

    struct Vector { public bool Full, Set; public int Size, H, V; }

    readonly MpegBits bits;
    readonly byte[] intraQuant = new byte[64], otherQuant = new byte[64];
    /// <summary>Pinned: the three pictures being worked with, each brightness, then blue, then red.</summary>
    readonly byte[] memory;
    readonly int[] coefficients = GC.AllocateArray<int>(64, pinned: true);
    readonly int[] dc = new int[3];
    readonly int across, down, blocks, chromaWidth, pictureSize;
    byte* current, forward, backward, shown;
    int start, kind, scale, address, row, column, references;
    bool beginsSlice, intra;
    Vector ahead, behind;
    long decoded;

    public readonly int Width, Height, LumaWidth, LumaHeight;
    public readonly double FrameRate;
    public readonly float PixelAspect;
    /// <summary>When the last picture is seen, and the next.</summary>
    public double Shown { get; private set; }
    public double Time => decoded / FrameRate;

    public MpegVideo(MpegBits bits)
    {
        this.bits = bits;
        if (bits.FindStart(StartSequence) == -1 || !bits.Has(64)) throw new InvalidDataException("no MPEG-1 video in it");
        Width = bits.Read(12); Height = bits.Read(12);
        PixelAspect = MpegTables.PixelAspect[Math.Clamp(bits.Read(4) - 1, 0, MpegTables.PixelAspect.Length - 1)];
        FrameRate = MpegTables.PictureRate[bits.Read(4)];
        if (Width == 0 || Height == 0 || FrameRate == 0) throw new InvalidDataException("its video has no size or no rate");
        bits.Skip(18 + 1 + 10 + 1);
        Quant(intraQuant, MpegTables.IntraQuant); Quant(otherQuant, MpegTables.OtherQuant);
        across = (Width + 15) >> 4; down = (Height + 15) >> 4; blocks = across * down;
        LumaWidth = across << 4; LumaHeight = down << 4; chromaWidth = across << 3;
        // (a row more behind each: half a pixel further is read at the edge)
        pictureSize = LumaWidth * LumaHeight * 3 / 2 + LumaWidth + 16;
        memory = GC.AllocateArray<byte>(pictureSize * 3, pinned: true);
        current = (byte*)System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(memory, 0);
        forward = current + pictureSize; backward = forward + pictureSize; shown = current;
        start = -1;

        void Quant(byte[] to, byte[] usual)
        {
            if (bits.Read(1) == 0) { usual.CopyTo(to, 0); return; }
            for (int i = 0; i < 64; i++) to[MpegTables.ZigZag[i]] = (byte)bits.Read(8);
        }
    }

    /// <summary>What comes next begins with a whole picture, seen at that time.</summary>
    public void Restart(double time) { decoded = (long)Math.Round(time * FrameRate); references = 0; start = -1; kind = 0; }

    public void Planes(out ReadOnlySpan<byte> y, out ReadOnlySpan<byte> cb, out ReadOnlySpan<byte> cr)
    {
        int luma = LumaWidth * LumaHeight;
        y = new(shown, luma); cb = new(shown + luma, luma / 4); cr = new(shown + luma + luma / 4, luma / 4);
    }

    /// <summary>Pictures come in the order they are needed in: one others lean on is seen once the next of its sort was read.</summary>
    public bool Decode()
    {
        while (true)
        {
            if (start != StartPicture)
            {
                start = bits.FindStart(StartPicture);
                if (start == -1)
                {
                    if (references == 0) return false;
                    references = 0;
                    shown = backward;
                    break;
                }
            }
            // (all of it has to be there: it is when the next has begun, or nothing more comes)
            bits.HasStart(StartPicture);
            Picture();
            if (kind == Both) { if (references < 2) continue; shown = current; break; }
            if (kind is not (Whole or Predicted)) continue;
            if (++references < 2) continue;
            references = 2;
            shown = forward;
            break;
        }
        Shown = Time;
        decoded++;
        return true;
    }

    void Picture()
    {
        start = -1;
        bits.Skip(10);
        kind = bits.Read(3);
        bits.Skip(16);
        if (kind is < Whole or > Both) { kind = 0; return; }
        if (kind != Whole && !Reach(ref ahead) || kind == Both && !Reach(ref behind)) { kind = 0; return; }
        var last = forward;
        if (kind != Both) forward = backward;
        do start = bits.NextStart(); while (start is Extension or UserData);
        while (start is >= FirstSlice and <= LastSlice)
        {
            Slice(start);
            if (address >= blocks - 1) break;
            start = bits.NextStart();
        }
        if (start is >= FirstSlice and <= LastSlice) start = -1;
        if (kind != Both) { backward = current; current = last; }
    }

    bool Reach(ref Vector vector)
    {
        vector.Full = bits.Read(1) != 0;
        int code = bits.Read(3);
        vector.Size = code - 1;
        return code != 0;
    }

    void Slice(int slice)
    {
        beginsSlice = true;
        address = (slice - 1) * across - 1;
        ahead.H = ahead.V = behind.H = behind.V = 0;
        dc[0] = dc[1] = dc[2] = 128;
        scale = bits.Read(5);
        while (bits.Read(1) != 0) bits.Skip(8);
        do if (!Block()) return; while (address < blocks - 1 && bits.AnyOf(23));
    }

    /// <summary>One block of 16 by 16. False when it makes no sense: the rest of the slice is left as it is.</summary>
    bool Block()
    {
        int step = 0, code = bits.Code(MpegTables.AddressIncrement);
        while (code == 34) code = bits.Code(MpegTables.AddressIncrement);
        while (code == 35) { step += 33; code = bits.Code(MpegTables.AddressIncrement); }
        step += code;
        if (step <= 0) return false;
        if (beginsSlice)
        {
            // (from the row before, not from the last block)
            beginsSlice = false;
            address += step;
        }
        else
        {
            if (address + step >= blocks) return false;
            if (step > 1)
            {
                dc[0] = dc[1] = dc[2] = 128;
                if (kind == Predicted) ahead.H = ahead.V = 0;
            }
            for (; step > 1; step--) { address++; row = address / across; column = address % across; Predict(); }
            address++;
        }
        row = address / across; column = address % across;
        if (row >= down) return false;

        int type = bits.Code(kind == Whole ? MpegTables.TypeIntra : kind == Predicted ? MpegTables.TypePredictive : MpegTables.TypeBoth);
        intra = (type & 1) != 0;
        ahead.Set = (type & 8) != 0; behind.Set = (type & 4) != 0;
        if ((type & 16) != 0) scale = bits.Read(5);
        if (intra) ahead.H = ahead.V = behind.H = behind.V = 0;
        else
        {
            dc[0] = dc[1] = dc[2] = 128;
            if (ahead.Set) { ahead.H = Moved(ahead.Size, ahead.H); ahead.V = Moved(ahead.Size, ahead.V); }
            else if (kind == Predicted) ahead.H = ahead.V = 0;
            if (behind.Set) { behind.H = Moved(behind.Size, behind.H); behind.V = Moved(behind.Size, behind.V); }
            Predict();
        }
        int pattern = (type & 2) != 0 ? bits.Code(MpegTables.BlockPattern) : intra ? 0x3f : 0;
        for (int i = 0; i < 6; i++) if ((pattern & 0x20 >> i) != 0) Detail(i);
        return true;
    }

    int Moved(int size, int from)
    {
        int reach = 1 << size, code = bits.Code(MpegTables.Motion), by = code;
        if (code != 0 && reach != 1)
        {
            by = (Math.Abs(code) - 1 << size) + bits.Read(size) + 1;
            if (code < 0) by = -by;
        }
        from += by;
        if (from > (reach << 4) - 1) from -= reach << 5;
        else if (from < -reach << 4) from += reach << 5;
        return from;
    }

    void Predict()
    {
        int h = ahead.H, v = ahead.V;
        if (ahead.Full) { h <<= 1; v <<= 1; }
        if (kind != Both) { Copy(forward, h, v, false); return; }
        int h2 = behind.H, v2 = behind.V;
        if (behind.Full) { h2 <<= 1; v2 <<= 1; }
        if (!ahead.Set) { Copy(backward, h2, v2, false); return; }
        Copy(forward, h, v, false);
        if (behind.Set) Copy(backward, h2, v2, true);
    }

    void Copy(byte* from, int h, int v, bool mix)
    {
        int luma = LumaWidth * LumaHeight;
        Copy(from, current, h, v, 16, mix);
        Copy(from + luma, current + luma, h / 2, v / 2, 8, mix);
        Copy(from + luma + luma / 4, current + luma + luma / 4, h / 2, v / 2, 8, mix);
    }

    /// <summary>Takes a block of one plane from where it was in another picture, to half a pixel, or mixes that with what is there.</summary>
    void Copy(byte* s, byte* d, int h, int v, int size, bool mix)
    {
        int width = across * size;
        int from = (row * size + (v >> 1)) * width + column * size + (h >> 1), to = (row * width + column) * size;
        int most = width * (down * size - size + 1) - size;
        if ((uint)from > (uint)most || (uint)to > (uint)most) return;
        s += from; d += to;
        int right = h & 1, under = (v & 1) * width;
        for (int y = 0; y < size; y++, s += width, d += width)
        {
            if (right == 0 && under == 0)
            {
                if (!mix) Buffer.MemoryCopy(s, d, size, size);
                else for (int x = 0; x < size; x++) d[x] = (byte)(d[x] + s[x] + 1 >> 1);
            }
            else if (right != 0 && under != 0)
            {
                if (!mix) for (int x = 0; x < size; x++) d[x] = (byte)(s[x] + s[x + 1] + s[x + under] + s[x + under + 1] + 2 >> 2);
                else for (int x = 0; x < size; x++) d[x] = (byte)(d[x] + (s[x] + s[x + 1] + s[x + under] + s[x + under + 1] + 2 >> 2) + 1 >> 1);
            }
            else
            {
                int next = right + under;
                if (!mix) for (int x = 0; x < size; x++) d[x] = (byte)(s[x] + s[x + next] + 1 >> 1);
                else for (int x = 0; x < size; x++) d[x] = (byte)(d[x] + (s[x] + s[x + next] + 1 >> 1) + 1 >> 1);
            }
        }
    }

    static byte Byte(int n) => (byte)(n > 255 ? 255 : n < 0 ? 0 : n);

    /// <summary>What a block of 8 by 8 has beyond what was predicted.</summary>
    void Detail(int block)
    {
        int n = 0;
        var quant = otherQuant;
        if (intra)
        {
            int plane = block > 3 ? block - 3 : 0, size = bits.Code(plane == 0 ? MpegTables.SizeLuma : MpegTables.SizeChroma);
            if (size > 0)
            {
                int by = bits.Read(size);
                dc[plane] += (by & 1 << size - 1) != 0 ? by : -(1 << size) | by + 1;
            }
            coefficients[0] = dc[plane] << 3 + 5;
            quant = intraQuant;
            n = 1;
        }
        while (true)
        {
            int run, level, code = bits.Code(MpegTables.Coefficients);
            if (code == 1 && n > 0 && bits.Read(1) == 0) break;
            if (code == 0xffff)
            {
                run = bits.Read(6);
                level = bits.Read(8);
                if (level == 0) level = bits.Read(8);
                else if (level == 128) level = bits.Read(8) - 256;
                else if (level > 128) level -= 256;
            }
            else
            {
                run = code >> 8;
                level = code & 0xff;
                if (bits.Read(1) != 0) level = -level;
            }
            n += run;
            if (n >= 64) { Array.Clear(coefficients); return; }
            int at = MpegTables.ZigZag[n++];
            level <<= 1;
            if (!intra) level += level < 0 ? -1 : 1;
            level = level * scale * quant[at] >> 4;
            if ((level & 1) == 0) level -= level > 0 ? 1 : -1;
            coefficients[at] = Math.Clamp(level, -2048, 2047) * MpegTables.Premultiplier[at];
        }

        int luma = LumaWidth * LumaHeight, width = LumaWidth;
        byte* d = current;
        if (block < 4) d += (row * LumaWidth + column << 4) + (block & 1) * 8 + (block >> 1) * LumaWidth * 8;
        else { d += luma + (block - 4) * (luma / 4) + row * chromaWidth * 8 + column * 8; width = chromaWidth; }
        fixed (int* s = coefficients)
        {
            if (n == 1)
            {
                int value = s[0] + 128 >> 8;
                s[0] = 0;
                if (intra) { byte flat = Byte(value); for (int y = 0; y < 8; y++, d += width) new Span<byte>(d, 8).Fill(flat); }
                else for (int y = 0; y < 8; y++, d += width) for (int x = 0; x < 8; x++) d[x] = Byte(d[x] + value);
                return;
            }
            Waves(s);
            var from = s;
            if (intra) for (int y = 0; y < 8; y++, d += width, from += 8) for (int x = 0; x < 8; x++) d[x] = Byte(from[x]);
            else for (int y = 0; y < 8; y++, d += width, from += 8) for (int x = 0; x < 8; x++) d[x] = Byte(d[x] + from[x]);
            new Span<int>(s, 64).Clear();
        }
    }

    /// <summary>The inverse cosine transform, of coefficients that <see cref="MpegTables.Premultiplier"/> scaled.</summary>
    static void Waves(int* block)
    {
        int
            b1, b3, b4, b6, b7, tmp1, tmp2, m0,
            x0, x1, x2, x3, x4, y3, y4, y5, y6, y7;

        // Transform columns
        for (int i = 0; i < 8; ++i)
        {
            b1 = block[4 * 8 + i];
            b3 = block[2 * 8 + i] + block[6 * 8 + i];
            b4 = block[5 * 8 + i] - block[3 * 8 + i];
            tmp1 = block[1 * 8 + i] + block[7 * 8 + i];
            tmp2 = block[3 * 8 + i] + block[5 * 8 + i];
            b6 = block[1 * 8 + i] - block[7 * 8 + i];
            b7 = tmp1 + tmp2;
            m0 = block[0 * 8 + i];
            x4 = ((b6 * 473 - b4 * 196 + 128) >> 8) - b7;
            x0 = x4 - (((tmp1 - tmp2) * 362 + 128) >> 8);
            x1 = m0 - b1;
            x2 = (((block[2 * 8 + i] - block[6 * 8 + i]) * 362 + 128) >> 8) - b3;
            x3 = m0 + b1;
            y3 = x1 + x2;
            y4 = x3 + b3;
            y5 = x1 - x2;
            y6 = x3 - b3;
            y7 = -x0 - ((b4 * 473 + b6 * 196 + 128) >> 8);
            block[0 * 8 + i] = b7 + y4;
            block[1 * 8 + i] = x4 + y3;
            block[2 * 8 + i] = y5 - x0;
            block[3 * 8 + i] = y6 - y7;
            block[4 * 8 + i] = y6 + y7;
            block[5 * 8 + i] = x0 + y5;
            block[6 * 8 + i] = y3 - x4;
            block[7 * 8 + i] = y4 - b7;
        }

        // Transform rows
        for (int i = 0; i < 64; i += 8)
        {
            b1 = block[4 + i];
            b3 = block[2 + i] + block[6 + i];
            b4 = block[5 + i] - block[3 + i];
            tmp1 = block[1 + i] + block[7 + i];
            tmp2 = block[3 + i] + block[5 + i];
            b6 = block[1 + i] - block[7 + i];
            b7 = tmp1 + tmp2;
            m0 = block[0 + i];
            x4 = ((b6 * 473 - b4 * 196 + 128) >> 8) - b7;
            x0 = x4 - (((tmp1 - tmp2) * 362 + 128) >> 8);
            x1 = m0 - b1;
            x2 = (((block[2 + i] - block[6 + i]) * 362 + 128) >> 8) - b3;
            x3 = m0 + b1;
            y3 = x1 + x2;
            y4 = x3 + b3;
            y5 = x1 - x2;
            y6 = x3 - b3;
            y7 = -x0 - ((b4 * 473 + b6 * 196 + 128) >> 8);
            block[0 + i] = (b7 + y4 + 128) >> 8;
            block[1 + i] = (x4 + y3 + 128) >> 8;
            block[2 + i] = (y5 - x0 + 128) >> 8;
            block[3 + i] = (y6 - y7 + 128) >> 8;
            block[4 + i] = (y6 + y7 + 128) >> 8;
            block[5 + i] = (x0 + y5 + 128) >> 8;
            block[6 + i] = (y3 - x4 + 128) >> 8;
            block[7 + i] = (y4 - b7 + 128) >> 8;
        }
    }
}
