using CodexEngine.Video;

namespace CodexEngine.Tests;

/// <summary>The film decoder on a film made here: grey blocks of 32 by 16, a whole picture, copies of it, and silence as sound.</summary>
static class VideoTests
{
    sealed class Bits
    {
        readonly List<byte> bytes = new();
        int free;
        public void Put(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                if (free == 0) { bytes.Add(0); free = 8; }
                free--;
                bytes[^1] |= (byte)((value >> i & 1) << free);
            }
        }
        /// <summary>Written as it is read: "11110 101000".</summary>
        public void Put(string bits) { foreach (char c in bits) if (c != ' ') Put(c - '0', 1); }
        public void Start(int code) { free = 0; bytes.AddRange([0, 0, 1, (byte)code]); }
        public byte[] Done() { free = 0; return bytes.ToArray(); }
    }

    const int Rate = 25;

    static byte[] Sequence()
    {
        var b = new Bits();
        b.Start(0xB3);
        b.Put(32, 12); b.Put(16, 12); b.Put(1, 4); b.Put(3, 4);
        b.Put(0x3ffff, 18); b.Put(1, 1); b.Put(20, 10); b.Put(0, 1); b.Put(0, 1); b.Put(0, 1);
        return b.Done();
    }

    /// <summary>Two blocks of one brightness, given as what it is above 128 (32 to 63).</summary>
    static byte[] Whole(int above)
    {
        var b = new Bits();
        b.Start(0); b.Put(0, 10); b.Put(1, 3); b.Put(0xffff, 16); b.Put(0, 1);
        b.Start(1); b.Put(8, 5); b.Put(0, 1);
        for (int block = 0; block < 2; block++)
        {
            b.Put("1 1");
            // (six bits of difference, then none: each block leans on the one before)
            if (block == 0) { b.Put("11110"); b.Put(above, 6); } else b.Put("100");
            b.Put("10");
            for (int i = 0; i < 3; i++) b.Put("100 10");
            b.Put("00 10 00 10");
        }
        return b.Done();
    }

    /// <summary>A picture that is the one before, not moved.</summary>
    static byte[] Same()
    {
        var b = new Bits();
        b.Start(0); b.Put(1, 10); b.Put(2, 3); b.Put(0xffff, 16); b.Put(0, 1); b.Put(1, 3); b.Put(0, 1);
        b.Start(1); b.Put(8, 5); b.Put(0, 1);
        for (int block = 0; block < 2; block++) b.Put("1 001 1 1");
        return b.Done();
    }

    /// <summary>1152 samples of silence at 48 kHz, in one channel and 96 bytes.</summary>
    static byte[] Silence()
    {
        var b = new Bits();
        b.Put(0x7ff, 11); b.Put(3, 2); b.Put(2, 2); b.Put(1, 1); b.Put(1, 4); b.Put(1, 2); b.Put(0, 1); b.Put(0, 1); b.Put(3, 2); b.Put(0, 6);
        var bytes = b.Done();
        Array.Resize(ref bytes, 96);
        return bytes;
    }

    static byte[] Packet(int type, double time, byte[] data)
    {
        var b = new Bits();
        b.Start(type); b.Put(data.Length + 5, 16);
        long clock = (long)Math.Round(time * 90000);
        b.Put(2, 4); b.Put((int)(clock >> 30) & 7, 3); b.Put(1, 1); b.Put((int)(clock >> 15) & 0x7fff, 15); b.Put(1, 1); b.Put((int)clock & 0x7fff, 15); b.Put(1, 1);
        return [.. b.Done(), .. data];
    }

    /// <summary>A film with a whole picture every five, each group brighter than the last.</summary>
    static byte[] Film(int pictures, bool sound)
    {
        var film = new List<byte>();
        var pack = new Bits();
        pack.Start(0xBA); pack.Put(2, 4); pack.Put(0, 3); pack.Put(1, 1); pack.Put(0, 15); pack.Put(1, 1); pack.Put(0, 15); pack.Put(1, 1); pack.Put(1, 1); pack.Put(1000, 22); pack.Put(1, 1);
        film.AddRange(pack.Done());
        double heard = 0;
        for (int i = 0; i < pictures; i++)
        {
            byte[] picture = i % 5 == 0 ? Whole(Above(i)) : Same();
            film.AddRange(Packet(0xE0, .5 + i / (double)Rate, i == 0 ? [.. Sequence(), .. picture] : picture));
            for (; sound && heard < (i + 1) / (double)Rate; heard += 1152 / 48000.0) film.AddRange(Packet(0xC0, .5 + heard, Silence()));
        }
        film.AddRange(new byte[] { 0, 0, 1, 0xB9 });
        film.AddRange(new byte[32]);
        return film.ToArray();
    }
    static int Above(int picture) => 32 + picture / 5 * 4;

    static int Grey(MpegFile film)
    {
        film.Picture(out var y, out var cb, out var cr);
        foreach (byte one in y) if (one != y[0]) return -1;
        foreach (byte one in cb) if (one != 128) return -2;
        foreach (byte one in cr) if (one != 128) return -3;
        return y[0];
    }

    [Test]
    public static void PicturesInOrder()
    {
        using var film = new MpegFile(new MemoryStream(Film(20, sound: true)));
        Check.That(film.Width == 32 && film.Height == 16 && film.FrameRate == Rate, $"its size and rate: {film.Width} by {film.Height}, {film.FrameRate}");
        Check.That(film.HasSound && film.SampleRate == 48000, $"its sound: {film.SampleRate}");
        Check.Near((float)film.Duration, 20f / Rate, .001f, "its length");
        int count = 0;
        for (; film.ReadPicture(); count++)
        {
            Check.Near((float)film.PictureTime, count / (float)Rate, .001f, $"when picture {count} is seen");
            Check.That(Grey(film) == 128 + Above(count), $"picture {count}: {Grey(film)}");
        }
        Check.That(count == 20, $"all pictures, the last too: {count}");
        int pieces = 0;
        while (film.ReadSound()) { pieces++; foreach (short s in film.Sound) if (s != 0) Check.That(false, "silence"); }
        Check.That(pieces == (int)Math.Ceiling(20.0 / Rate / (1152 / 48000.0) - 1e-9), $"all of the sound: {pieces}");
    }

    [Test]
    public static void SeeksToAnyPicture()
    {
        using var film = new MpegFile(new MemoryStream(Film(30, sound: true)));
        foreach (int to in new[] { 17, 3, 29, 0, 10 })
        {
            Check.That(film.Seek((to + .5) / Rate), $"to picture {to}");
            Check.Near((float)film.PictureTime, to / (float)Rate, .001f, $"the time of picture {to}");
            Check.That(Grey(film) == 128 + Above(to), $"what is on picture {to}: {Grey(film)}");
            if (to < 25) Check.That(film.ReadSound() && film.SoundTime >= film.PictureTime - 1e-6 && film.SoundTime < film.PictureTime + .1, $"sound goes on there: {film.SoundTime}");
        }
    }

    [Test]
    public static void NoFilmIsRefused()
    {
        foreach (var bytes in new[] { new byte[1000], [], Film(3, false)[..40] })
        {
            bool refused = false;
            try { new MpegFile(new MemoryStream(bytes)).Dispose(); } catch (InvalidDataException) { refused = true; }
            Check.That(refused, $"{bytes.Length} bytes that are no film");
        }
    }

    [Test]
    public static void ALoopHasOneClock()
    {
        using var reader = new VideoReader(new MpegFile(new MemoryStream(Film(10, sound: true)))) { Loop = true };
        var samples = new short[4096];
        long heard = 0;
        for (int i = 0; i < 35; i++)
        {
            double time, film;
            var limit = System.Diagnostics.Stopwatch.StartNew();
            while (!reader.Peek(out time, out film)) { heard += reader.TakeSound(samples); Check.That(limit.Elapsed.TotalSeconds < 10, $"picture {i} comes"); Thread.Yield(); }
            Check.Near((float)time, i / (float)Rate, .001f, $"picture {i} on the clock");
            Check.Near((float)film, i % 10 / (float)Rate, .001f, $"picture {i} in the film");
            reader.Drop();
        }
        Check.That(heard <= 48000 * (35.0 / Rate + 1), $"no more sound than pictures and a second: {heard}");
    }
}
