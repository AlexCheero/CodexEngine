namespace CodexEngine.Video;

/// <summary>
/// An MPEG-1 film: MPEG-1 video and MP2 sound in an MPEG program stream (.mpg), read from a stream that can be sought in and
/// decoded in managed code. A picture and a piece of sound at a time, on one thread; <see cref="VideoReader"/> does it ahead of time
/// on its own. A port of pl_mpeg (ThirdParty/PlMpeg).
/// </summary>
public sealed class MpegFile : IDisposable
{
    const int VideoPacket = 0xE0, FirstAudioPacket = 0xC0, LastAudioPacket = 0xC3, PrivatePacket = 0xBD, Pack = 0xBA;
    /// <summary>The samples of one piece of sound, for each of its two channels.</summary>
    public const int SoundFrames = MpegAudio.Frames;

    readonly Stream stream;
    readonly MpegSource source;
    readonly MpegPackets pictures, sounds;
    readonly MpegVideo video;
    readonly MpegAudio audio;
    readonly double start;

    public int Width => video.Width;
    public int Height => video.Height;
    /// <summary>The size of the stored brightness; the colours have half of each. Whole blocks of 16, so a little more than the picture.</summary>
    public int StoredWidth => video.LumaWidth;
    public int StoredHeight => video.LumaHeight;
    public double FrameRate => video.FrameRate;
    /// <summary>How wide a stored pixel is against its height; 1 for all but old discs.</summary>
    public float PixelAspect => video.PixelAspect;
    public bool HasSound => audio != null;
    public int SampleRate => audio?.SampleRate ?? 0;
    /// <summary>Seconds; 0 when the file does not tell.</summary>
    public double Duration { get; }

    /// <summary>Owns the stream from here on. Throws <see cref="InvalidDataException"/> for anything that is not such a film.</summary>
    public MpegFile(Stream stream)
    {
        this.stream = stream;
        try
        {
            if (!stream.CanSeek) throw new InvalidDataException("a film's stream has to be one that can be sought in");
            source = new MpegSource(stream);
            source.Seek(0);
            if (source.FindStart(Pack) == -1 || source.Read(4) != 2) throw new InvalidDataException("not an MPEG-1 program stream (ffmpeg: -f mpeg -c:v mpeg1video -c:a mp2)");
            source.Seek(0);
            // What is in it: the first of each, looked for in the first 2 MB.
            start = -1;
            int sound = 0;
            while ((start < 0 || sound == 0) && (start < 0 || source.Tell < 1 << 21) && Next(out var p))
            {
                if (p.Type == VideoPacket) { if (start < 0 && p.Time >= 0) start = p.Time; }
                else if (sound == 0 && p.Type != PrivatePacket) sound = p.Type;
            }
            if (start < 0) throw new InvalidDataException("no video in it");
            soundType = sound;
            pictures = new MpegPackets(this, false);
            Rewind(false);
            video = new MpegVideo(pictures);
            if (sound != 0)
            {
                sounds = new MpegPackets(this, true);
                Rewind(false);
                audio = new MpegAudio(sounds);
                if (!audio.Find()) (audio, sounds, soundType) = (null, null, 0);
            }
            Duration = Last();
            Rewind();
        }
        catch { stream.Dispose(); throw; }
    }

    public static MpegFile Open(string path) => new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1));

    public void Dispose() => stream.Dispose();

    // ---------------------------------------------------------------- packets
    struct Packet { public int Type, At, Length; public double Time; public long Start; }
    readonly int soundType;

    double Clock()
    {
        long clock = (long)source.Read(3) << 30; source.Skip(1);
        clock |= (long)source.Read(15) << 15; source.Skip(1);
        clock |= (long)source.Read(15); source.Skip(1);
        return clock / 90000.0;
    }

    /// <summary>The next packet of pictures or sound, whole in the source's bytes until that reads on.</summary>
    bool Next(out Packet packet)
    {
        packet = default;
        while (true)
        {
            int type = source.NextStart();
            if (type == -1) return false;
            if (type != VideoPacket && type is < FirstAudioPacket or > LastAudioPacket && type != PrivatePacket) continue;
            packet.Start = source.Tell - 4;
            packet.Type = type;
            if (!source.Has(128)) return false;
            int length = source.Read(16);
            length -= source.SkipBytes(0xff);
            if (source.Read(2) == 1) { source.Skip(14); length -= 2; }
            else source.Bit -= 2;
            if (source.Read(2) != 0) continue;
            int marks = source.Read(2);
            if (marks == 3) { packet.Time = Clock(); source.Skip(40); length -= 10; }
            else if (marks == 2) { packet.Time = Clock(); length -= 5; }
            else if (marks == 0) { packet.Time = -1; source.Skip(4); length -= 1; }
            else continue;
            if (length <= 0) continue;
            if (!source.Has(length << 3)) return false;
            packet.At = source.Bit >> 3;
            packet.Length = length;
            source.Bit += length << 3;
            return true;
        }
    }

    bool muteSound;

    /// <summary>Hands packets on until one of the wanted kind came; the others are kept for later.</summary>
    internal void Feed(bool sound)
    {
        while (Next(out var p))
        {
            if (p.Type == VideoPacket) { pictures.Write(source.Bytes, p.At, p.Length); if (!sound) return; }
            else if (p.Type == soundType && !muteSound && sounds != null) { sounds.Write(source.Bytes, p.At, p.Length); if (sound) return; }
        }
        pictures.Ended = true;
        if (sounds != null) sounds.Ended = true;
    }

    // ---------------------------------------------------------------- what is decoded
    /// <summary>Decodes the next picture; false at the end.</summary>
    public bool ReadPicture() => video.Decode();
    /// <summary>When the picture that <see cref="ReadPicture"/> read is seen, in seconds of the film.</summary>
    public double PictureTime => video.Shown;
    /// <summary>When the picture after it would be.</summary>
    public double NextPictureTime => video.Time;
    /// <summary>The picture's planes: brightness, blue and red against it, of <see cref="StoredWidth"/> and half of that. Until the next is read.</summary>
    public void Picture(out ReadOnlySpan<byte> y, out ReadOnlySpan<byte> cb, out ReadOnlySpan<byte> cr) => video.Planes(out y, out cb, out cr);

    /// <summary>Decodes the next <see cref="SoundFrames"/> samples; false at the end.</summary>
    public bool ReadSound() => audio != null && audio.Decode();
    /// <summary>When what <see cref="ReadSound"/> read begins, in seconds of the film.</summary>
    public double SoundTime => audio?.Began ?? 0;
    /// <summary>Left and right in turn; a sound with one channel has it in both.</summary>
    public ReadOnlySpan<short> Sound => audio == null ? default : audio.Samples;

    // ---------------------------------------------------------------- going elsewhere
    public void Rewind() => Rewind(true);

    void Rewind(bool decoders)
    {
        source.Seek(0);
        pictures.Clear(); sounds?.Clear();
        if (!decoders) return;
        video.Restart(0); audio?.Restart(0);
    }

    double Last()
    {
        for (long back = 1 << 16; ; back *= 4)
        {
            source.Seek(source.Size - back);
            double last = -1;
            while (Next(out var p)) if (p.Type == VideoPacket && p.Time >= 0) last = Math.Max(last, p.Time);
            if (last >= start) return last - start + 1 / video.FrameRate;
            if (back >= source.Size) return 0;
        }
    }

    /// <summary>
    /// Goes to a second of the film and decodes the picture seen then (<see cref="PictureTime"/> tells exactly when it begins):
    /// everything since the last picture that is whole by itself, which in a common film is up to half a second of it.
    /// </summary>
    public bool Seek(double time)
    {
        double wanted = Math.Clamp(time, 0, Math.Max(0, Duration - .5 / video.FrameRate)) + start;
        // The last place in the file whose first picture is not too late: halved down to 64 KB.
        long low = 0, high = source.Size;
        while (high - low > 1 << 16)
        {
            long middle = (low + high) / 2;
            source.Seek(middle);
            double at = -1;
            while (at < 0 && Next(out var p)) if (p.Type == VideoPacket) at = p.Time;
            if (at < 0 || at > wanted) high = middle; else low = middle;
        }
        // From there on the last whole picture before it, further back if there is none.
        long found = -1;
        for (long back = 0; found < 0; back = Math.Max(1 << 17, back * 4))
        {
            long from = Math.Max(0, low - back);
            source.Seek(from);
            while (Next(out var p))
            {
                if (p.Type != VideoPacket || p.Time < 0) continue;
                if (p.Time > wanted) { if (source.Tell > high) break; continue; }
                if (Whole(in p)) found = p.Start;
            }
            if (from == 0) break;
        }
        pictures.Clear(); sounds?.Clear();
        muteSound = true;
        try
        {
            source.Seek(Math.Max(0, found));
            if (found >= 0)
            {
                if (!Next(out var first)) return false;
                pictures.Write(source.Bytes, first.At, first.Length);
                video.Restart(first.Time - start);
            }
            else video.Restart(0);
            // (half a picture of tolerance: the marks and the counting do not round alike)
            if (!video.Decode()) return false;
            while (video.Time + start <= wanted + .25 / video.FrameRate && video.Decode()) { }
        }
        finally { muteSound = false; }
        if (audio == null) return true;
        // The sound goes on with the first packet that is not before the picture.
        audio.Restart(video.Shown);
        while (Next(out var p))
        {
            if (p.Type == VideoPacket) pictures.Write(source.Bytes, p.At, p.Length);
            else if (p.Type == soundType && p.Time - start >= video.Shown)
            {
                audio.Restart(p.Time - start);
                sounds.Write(source.Bytes, p.At, p.Length);
                return true;
            }
        }
        pictures.Ended = sounds.Ended = true;
        return true;
    }

    /// <summary>The first picture that begins in a packet does not lean on others.</summary>
    bool Whole(in Packet p)
    {
        var bytes = source.Bytes.AsSpan(p.At, p.Length);
        for (int i = 0; i + 5 < bytes.Length; i++)
            if (bytes[i] == 0 && bytes[i + 1] == 0 && bytes[i + 2] == 1 && bytes[i + 3] == 0) return (bytes[i + 5] & 0x38) == 8;
        return false;
    }
}
