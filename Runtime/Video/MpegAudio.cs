namespace CodexEngine.Video;

/// <summary>MP2 sound (MPEG-1 layer II), 1152 samples at a time (pl_mpeg's plm_audio).</summary>
sealed unsafe class MpegAudio
{
    public const int Frames = 1152;
    const int Joint = 1, Mono = 3;

    readonly MpegBits bits;
    readonly short[] samples = new short[Frames * 2];
    /// <summary>For each channel and band: the quantizer (one more than its row; 0 none), how scales are shared, three scales, three samples.</summary>
    readonly int[] quantizers = new int[64], shared = new int[64], scales = new int[64 * 3], bands = new int[64 * 3];
    readonly float[] window = new float[1024], waves = new float[2048], sums = new float[32];
    int rate = 3, bitRate, mode, bound, at;
    bool header;
    long decoded;

    public int SampleRate => MpegTables.SampleRate[rate];
    /// <summary>When the last piece begins.</summary>
    public double Began { get; private set; }
    public ReadOnlySpan<short> Samples => samples;

    public MpegAudio(MpegBits bits)
    {
        this.bits = bits;
        MpegTables.Window.CopyTo(window, 0); MpegTables.Window.CopyTo(window, 512);
    }

    /// <summary>Reads on to the first piece, for its rate.</summary>
    public bool Find() { while (bits.Has(48)) if (Header() > 0) return true; return false; }

    public void Restart(double time) { decoded = (long)Math.Round(time * SampleRate); Array.Clear(waves); at = 0; }

    public bool Decode()
    {
        while (bits.Has(48))
        {
            int size = Header();
            // (not the beginning of one, whatever it looked like: on to the next)
            if (size <= 0) continue;
            if (!bits.Has(size << 3)) return false;
            int end = bits.Bit + (size << 3);
            Piece();
            // (what may follow in it is no sound)
            bits.Bit = Math.Min(Math.Max(bits.Bit, end), bits.Length << 3);
            Began = decoded / (double)SampleRate;
            decoded += Frames;
            return true;
        }
        return false;
    }

    bool Sync()
    {
        int i = bits.Bit >> 3;
        for (; i < bits.Length - 1; i++)
            if (bits.Bytes[i] == 0xff && (bits.Bytes[i + 1] & 0xfe) == 0xfc) { bits.Bit = (i + 1 << 3) + 3; return true; }
        // (the last byte may be the first of the two)
        bits.Bit = Math.Max(bits.Bit, Math.Max(0, bits.Length - 1) << 3);
        if (bits.Bit >> 3 == bits.Length - 1 && bits.Bytes[bits.Length - 1] != 0xff) bits.Bit = bits.Length << 3;
        return false;
    }

    /// <summary>The bytes that follow the head of a piece, or 0 when there is none here. Always goes on by some bits.</summary>
    int Header()
    {
        bits.SkipBytes(0);
        if (bits.Read(11) != 0x7ff && !Sync()) return 0;
        int version = bits.Read(2), layer = bits.Read(2);
        bool check = bits.Read(1) == 0;
        if (version != 3 || layer != 2) return 0;
        int newBits = bits.Read(4) - 1, newRate = bits.Read(2);
        if (newBits is < 0 or > 13 || newRate == 3) return 0;
        int padding = bits.Read(1);
        bits.Skip(1);
        int newMode = bits.Read(2);
        // (one that differs from those before is no head but something that looks like one)
        if (header && (newBits != bitRate || newRate != rate || newMode != mode)) return 0;
        (bitRate, rate, mode, header) = (newBits, newRate, newMode, true);
        int extension = bits.Read(2);
        bound = mode == Joint ? extension + 1 << 2 : mode == Mono ? 0 : 32;
        bits.Skip(4);
        if (check) bits.Skip(16);
        return 144000 * MpegTables.BitRate[bitRate] / SampleRate + padding - (check ? 6 : 4);
    }

    void Piece()
    {
        int table = MpegTables.Quant2[MpegTables.Quant1[(mode == Mono ? 0 : 16) + bitRate] * 3 + rate], limit = table & 63, channels = mode == Mono ? 1 : 2;
        table >>= 6;
        bound = Math.Min(bound, limit);
        for (int band = 0; band < limit; band++)
        {
            quantizers[band] = Allocation(table, band);
            quantizers[32 + band] = band < bound ? Allocation(table, band) : quantizers[band];
        }
        for (int band = 0; band < limit; band++)
            for (int c = 0; c < channels; c++) if (quantizers[c * 32 + band] != 0) shared[c * 32 + band] = bits.Read(2);
        for (int band = 0; band < limit; band++)
        {
            for (int c = 0; c < channels; c++)
            {
                if (quantizers[c * 32 + band] == 0) continue;
                int i = (c * 32 + band) * 3, how = shared[c * 32 + band];
                scales[i] = bits.Read(6);
                scales[i + 1] = how is 1 or 2 ? scales[i] : bits.Read(6);
                scales[i + 2] = how is 2 or 3 ? scales[i + 1] : bits.Read(6);
            }
            if (mode == Mono) Array.Copy(scales, band * 3, scales, (32 + band) * 3, 3);
        }
        int put = 0;
        for (int part = 0; part < 3; part++)
            for (int turn = 0; turn < 4; turn++)
            {
                for (int band = 0; band < limit; band++)
                {
                    Three(0, band, part);
                    if (band < bound) Three(1, band, part); else Array.Copy(bands, band * 3, bands, (32 + band) * 3, 3);
                }
                for (int c = 0; c < 2; c++) Array.Clear(bands, (c * 32 + limit) * 3, (32 - limit) * 3);
                for (int p = 0; p < 3; p++, put += 32)
                {
                    at = at - 64 & 1023;
                    for (int c = 0; c < 2; c++) Channel(c, p, put);
                }
            }
        bits.Align();
    }

    void Channel(int c, int p, int put)
    {
        fixed (int* b = &bands[c * 96])
        fixed (float* wave = &waves[c * 1024], w = window, sum = sums)
        {
            Waves(b, p, wave, at);
            new Span<float>(sum, 32).Clear();
            int d = 512 - (at >> 1), v = at % 128 >> 1;
            for (; v < 1024; v += 128 - 32, d += 64 - 32) for (int i = 0; i < 32; i++) sum[i] += w[d++] * wave[v++];
            d -= 512 - 32;
            v = 128 - 32 + 1024 - v;
            for (; v < 1024; v += 128 - 32, d += 64 - 32) for (int i = 0; i < 32; i++) sum[i] += w[d++] * wave[v++];
            for (int i = 0; i < 32; i++) samples[(put + i) * 2 + c] = (short)Math.Clamp(sum[i] * (32767f / -1090519040f), -32768f, 32767f);
        }
    }

    int Allocation(int table, int band)
    {
        int entry = MpegTables.Quant3[table * 32 + band];
        return MpegTables.Quant4[(entry & 15) * 16 + bits.Read(entry >> 4)];
    }

    /// <summary>Three samples of a band, scaled.</summary>
    void Three(int c, int band, int part)
    {
        int i = (c * 32 + band) * 3, q = quantizers[c * 32 + band];
        if (q == 0) { bands[i] = bands[i + 1] = bands[i + 2] = 0; return; }
        int levels = MpegTables.Quantizers[(q - 1) * 3], count = MpegTables.Quantizers[(q - 1) * 3 + 2], scale = scales[i + part];
        if (scale == 63) scale = 0;
        else { int shift = scale / 3; scale = MpegTables.ScaleBase[scale % 3] + (1 << shift >> 1) >> shift; }
        if (MpegTables.Quantizers[(q - 1) * 3 + 1] != 0)
        {
            int all = bits.Read(count);
            bands[i] = all % levels; all /= levels;
            bands[i + 1] = all % levels; bands[i + 2] = all / levels;
        }
        else for (int k = 0; k < 3; k++) bands[i + k] = bits.Read(count);
        int by = 65536 / (levels + 1), middle = (levels + 1 >> 1) - 1;
        for (int k = 0; k < 3; k++) { int value = (middle - bands[i + k]) * by; bands[i + k] = value * (scale >> 12) + (value * (scale & 4095) + 2048 >> 12) >> 12; }
    }

    /// <summary>The cosine transform from 32 bands to the 64 values the window is laid over.</summary>
    static void Waves(int* s, int ss, float* d, int dp)
    {
        float t01, t02, t03, t04, t05, t06, t07, t08, t09, t10, t11, t12,
            t13, t14, t15, t16, t17, t18, t19, t20, t21, t22, t23, t24,
            t25, t26, t27, t28, t29, t30, t31, t32, t33;

        t01 = (float)(s[0 + ss] + s[93 + ss]); t02 = (float)(s[0 + ss] - s[93 + ss]) * 0.500602998235f;
        t03 = (float)(s[3 + ss] + s[90 + ss]); t04 = (float)(s[3 + ss] - s[90 + ss]) * 0.505470959898f;
        t05 = (float)(s[6 + ss] + s[87 + ss]); t06 = (float)(s[6 + ss] - s[87 + ss]) * 0.515447309923f;
        t07 = (float)(s[9 + ss] + s[84 + ss]); t08 = (float)(s[9 + ss] - s[84 + ss]) * 0.53104259109f;
        t09 = (float)(s[12 + ss] + s[81 + ss]); t10 = (float)(s[12 + ss] - s[81 + ss]) * 0.553103896034f;
        t11 = (float)(s[15 + ss] + s[78 + ss]); t12 = (float)(s[15 + ss] - s[78 + ss]) * 0.582934968206f;
        t13 = (float)(s[18 + ss] + s[75 + ss]); t14 = (float)(s[18 + ss] - s[75 + ss]) * 0.622504123036f;
        t15 = (float)(s[21 + ss] + s[72 + ss]); t16 = (float)(s[21 + ss] - s[72 + ss]) * 0.674808341455f;
        t17 = (float)(s[24 + ss] + s[69 + ss]); t18 = (float)(s[24 + ss] - s[69 + ss]) * 0.744536271002f;
        t19 = (float)(s[27 + ss] + s[66 + ss]); t20 = (float)(s[27 + ss] - s[66 + ss]) * 0.839349645416f;
        t21 = (float)(s[30 + ss] + s[63 + ss]); t22 = (float)(s[30 + ss] - s[63 + ss]) * 0.972568237862f;
        t23 = (float)(s[33 + ss] + s[60 + ss]); t24 = (float)(s[33 + ss] - s[60 + ss]) * 1.16943993343f;
        t25 = (float)(s[36 + ss] + s[57 + ss]); t26 = (float)(s[36 + ss] - s[57 + ss]) * 1.48416461631f;
        t27 = (float)(s[39 + ss] + s[54 + ss]); t28 = (float)(s[39 + ss] - s[54 + ss]) * 2.05778100995f;
        t29 = (float)(s[42 + ss] + s[51 + ss]); t30 = (float)(s[42 + ss] - s[51 + ss]) * 3.40760841847f;
        t31 = (float)(s[45 + ss] + s[48 + ss]); t32 = (float)(s[45 + ss] - s[48 + ss]) * 10.1900081235f;

        t33 = t01 + t31; t31 = (t01 - t31) * 0.502419286188f;
        t01 = t03 + t29; t29 = (t03 - t29) * 0.52249861494f;
        t03 = t05 + t27; t27 = (t05 - t27) * 0.566944034816f;
        t05 = t07 + t25; t25 = (t07 - t25) * 0.64682178336f;
        t07 = t09 + t23; t23 = (t09 - t23) * 0.788154623451f;
        t09 = t11 + t21; t21 = (t11 - t21) * 1.06067768599f;
        t11 = t13 + t19; t19 = (t13 - t19) * 1.72244709824f;
        t13 = t15 + t17; t17 = (t15 - t17) * 5.10114861869f;
        t15 = t33 + t13; t13 = (t33 - t13) * 0.509795579104f;
        t33 = t01 + t11; t01 = (t01 - t11) * 0.601344886935f;
        t11 = t03 + t09; t09 = (t03 - t09) * 0.899976223136f;
        t03 = t05 + t07; t07 = (t05 - t07) * 2.56291544774f;
        t05 = t15 + t03; t15 = (t15 - t03) * 0.541196100146f;
        t03 = t33 + t11; t11 = (t33 - t11) * 1.30656296488f;
        t33 = t05 + t03; t05 = (t05 - t03) * 0.707106781187f;
        t03 = t15 + t11; t15 = (t15 - t11) * 0.707106781187f;
        t03 += t15;
        t11 = t13 + t07; t13 = (t13 - t07) * 0.541196100146f;
        t07 = t01 + t09; t09 = (t01 - t09) * 1.30656296488f;
        t01 = t11 + t07; t07 = (t11 - t07) * 0.707106781187f;
        t11 = t13 + t09; t13 = (t13 - t09) * 0.707106781187f;
        t11 += t13; t01 += t11;
        t11 += t07; t07 += t13;
        t09 = t31 + t17; t31 = (t31 - t17) * 0.509795579104f;
        t17 = t29 + t19; t29 = (t29 - t19) * 0.601344886935f;
        t19 = t27 + t21; t21 = (t27 - t21) * 0.899976223136f;
        t27 = t25 + t23; t23 = (t25 - t23) * 2.56291544774f;
        t25 = t09 + t27; t09 = (t09 - t27) * 0.541196100146f;
        t27 = t17 + t19; t19 = (t17 - t19) * 1.30656296488f;
        t17 = t25 + t27; t27 = (t25 - t27) * 0.707106781187f;
        t25 = t09 + t19; t19 = (t09 - t19) * 0.707106781187f;
        t25 += t19;
        t09 = t31 + t23; t31 = (t31 - t23) * 0.541196100146f;
        t23 = t29 + t21; t21 = (t29 - t21) * 1.30656296488f;
        t29 = t09 + t23; t23 = (t09 - t23) * 0.707106781187f;
        t09 = t31 + t21; t31 = (t31 - t21) * 0.707106781187f;
        t09 += t31;    t29 += t09;    t09 += t23;    t23 += t31;
        t17 += t29;    t29 += t25;    t25 += t09;    t09 += t27;
        t27 += t23;    t23 += t19; t19 += t31;
        t21 = t02 + t32; t02 = (t02 - t32) * 0.502419286188f;
        t32 = t04 + t30; t04 = (t04 - t30) * 0.52249861494f;
        t30 = t06 + t28; t28 = (t06 - t28) * 0.566944034816f;
        t06 = t08 + t26; t08 = (t08 - t26) * 0.64682178336f;
        t26 = t10 + t24; t10 = (t10 - t24) * 0.788154623451f;
        t24 = t12 + t22; t22 = (t12 - t22) * 1.06067768599f;
        t12 = t14 + t20; t20 = (t14 - t20) * 1.72244709824f;
        t14 = t16 + t18; t16 = (t16 - t18) * 5.10114861869f;
        t18 = t21 + t14; t14 = (t21 - t14) * 0.509795579104f;
        t21 = t32 + t12; t32 = (t32 - t12) * 0.601344886935f;
        t12 = t30 + t24; t24 = (t30 - t24) * 0.899976223136f;
        t30 = t06 + t26; t26 = (t06 - t26) * 2.56291544774f;
        t06 = t18 + t30; t18 = (t18 - t30) * 0.541196100146f;
        t30 = t21 + t12; t12 = (t21 - t12) * 1.30656296488f;
        t21 = t06 + t30; t30 = (t06 - t30) * 0.707106781187f;
        t06 = t18 + t12; t12 = (t18 - t12) * 0.707106781187f;
        t06 += t12;
        t18 = t14 + t26; t26 = (t14 - t26) * 0.541196100146f;
        t14 = t32 + t24; t24 = (t32 - t24) * 1.30656296488f;
        t32 = t18 + t14; t14 = (t18 - t14) * 0.707106781187f;
        t18 = t26 + t24; t24 = (t26 - t24) * 0.707106781187f;
        t18 += t24; t32 += t18;
        t18 += t14; t26 = t14 + t24;
        t14 = t02 + t16; t02 = (t02 - t16) * 0.509795579104f;
        t16 = t04 + t20; t04 = (t04 - t20) * 0.601344886935f;
        t20 = t28 + t22; t22 = (t28 - t22) * 0.899976223136f;
        t28 = t08 + t10; t10 = (t08 - t10) * 2.56291544774f;
        t08 = t14 + t28; t14 = (t14 - t28) * 0.541196100146f;
        t28 = t16 + t20; t20 = (t16 - t20) * 1.30656296488f;
        t16 = t08 + t28; t28 = (t08 - t28) * 0.707106781187f;
        t08 = t14 + t20; t20 = (t14 - t20) * 0.707106781187f;
        t08 += t20;
        t14 = t02 + t10; t02 = (t02 - t10) * 0.541196100146f;
        t10 = t04 + t22; t22 = (t04 - t22) * 1.30656296488f;
        t04 = t14 + t10; t10 = (t14 - t10) * 0.707106781187f;
        t14 = t02 + t22; t02 = (t02 - t22) * 0.707106781187f;
        t14 += t02;    t04 += t14;    t14 += t10;    t10 += t02;
        t16 += t04;    t04 += t08;    t08 += t14;    t14 += t28;
        t28 += t10;    t10 += t20;    t20 += t02;    t21 += t16;
        t16 += t32;    t32 += t04;    t04 += t06;    t06 += t08;
        t08 += t18;    t18 += t14;    t14 += t30;    t30 += t28;
        t28 += t26;    t26 += t10;    t10 += t12;    t12 += t20;
        t20 += t24;    t24 += t02;

        d[dp + 48] = -t33;
        d[dp + 49] = d[dp + 47] = -t21;
        d[dp + 50] = d[dp + 46] = -t17;
        d[dp + 51] = d[dp + 45] = -t16;
        d[dp + 52] = d[dp + 44] = -t01;
        d[dp + 53] = d[dp + 43] = -t32;
        d[dp + 54] = d[dp + 42] = -t29;
        d[dp + 55] = d[dp + 41] = -t04;
        d[dp + 56] = d[dp + 40] = -t03;
        d[dp + 57] = d[dp + 39] = -t06;
        d[dp + 58] = d[dp + 38] = -t25;
        d[dp + 59] = d[dp + 37] = -t08;
        d[dp + 60] = d[dp + 36] = -t11;
        d[dp + 61] = d[dp + 35] = -t18;
        d[dp + 62] = d[dp + 34] = -t09;
        d[dp + 63] = d[dp + 33] = -t14;
        d[dp + 32] = -t05;
        d[dp + 0] = t05; d[dp + 31] = -t30;
        d[dp + 1] = t30; d[dp + 30] = -t27;
        d[dp + 2] = t27; d[dp + 29] = -t28;
        d[dp + 3] = t28; d[dp + 28] = -t07;
        d[dp + 4] = t07; d[dp + 27] = -t26;
        d[dp + 5] = t26; d[dp + 26] = -t23;
        d[dp + 6] = t23; d[dp + 25] = -t10;
        d[dp + 7] = t10; d[dp + 24] = -t15;
        d[dp + 8] = t15; d[dp + 23] = -t12;
        d[dp + 9] = t12; d[dp + 22] = -t19;
        d[dp + 10] = t19; d[dp + 21] = -t20;
        d[dp + 11] = t20; d[dp + 20] = -t13;
        d[dp + 12] = t13; d[dp + 19] = -t24;
        d[dp + 13] = t24; d[dp + 18] = -t31;
        d[dp + 14] = t31; d[dp + 17] = -t02;
        d[dp + 15] = t02; d[dp + 16] = 0;
    }
}
