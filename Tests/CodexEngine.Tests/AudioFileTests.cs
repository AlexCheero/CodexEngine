using System.Buffers.Binary;
using System.Text;
using CodexEngine.Audio;

namespace CodexEngine.Tests;

/// <summary>Sound files made by hand, for the tests that read them.</summary>
static class Wav
{
    public static byte[] Chunk(string name, byte[] data, bool pad = true) =>
        [.. Encoding.ASCII.GetBytes(name), .. BitConverter.GetBytes(data.Length), .. data, .. new byte[pad ? data.Length & 1 : 0]];

    public static byte[] Riff(params byte[][] chunks)
    {
        byte[] body = [.. "WAVE"u8, .. chunks.SelectMany(c => c)];
        return [.. "RIFF"u8, .. BitConverter.GetBytes(body.Length), .. body];
    }

    public static byte[] Format(int kind, int channels, int rate, int bits, bool extensible = false)
    {
        int frame = channels * bits / 8;
        byte[] fmt = [.. BitConverter.GetBytes((short)(extensible ? 0xfffe : kind)), .. BitConverter.GetBytes((short)channels), .. BitConverter.GetBytes(rate), .. BitConverter.GetBytes(rate * frame), .. BitConverter.GetBytes((short)frame), .. BitConverter.GetBytes((short)bits)];
        if (extensible) fmt = [.. fmt, 22, 0, (byte)bits, 0, 3, 0, 0, 0, (byte)kind, 0, .. new byte[14]];
        return Chunk("fmt ", fmt);
    }

    public static byte[] Loop(int start, int last)
    {
        var data = new byte[60];
        data[28] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(44), start); BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(48), last);
        return Chunk("smpl", data);
    }

    /// <summary>Seconds of nothing, eight bits, one side.</summary>
    public static byte[] Silence(float seconds, int rate = 8000)
    {
        var data = new byte[(int)(seconds * rate)];
        Array.Fill(data, (byte)128);
        return Riff(Format(1, 1, rate, 8), Chunk("data", data));
    }
}

/// <summary>The music's reader, on files made by hand.</summary>
static class AudioFileTests
{
    static Exception Thrown(Action call) { try { call(); return null; } catch (Exception e) { return e; } }

    static short[] Read(byte[] file, out AudioFile open)
    {
        open = AudioFile.Open(new MemoryStream(file));
        var to = new short[open.Frames * 2 + 10];
        Check.That(open.Read(to, false) == open.Frames, "every frame");
        return to[..^10];
    }

    /// <summary>Each kind of sample, on one side, two and three, as sixteen bits on two.</summary>
    [Test]
    public static void EveryKindOfSampleBecomesSixteenBits()
    {
        var random = new Random(7);
        foreach (var (kind, bits) in new[] { (1, 8), (1, 16), (1, 24), (1, 32), (3, 32) })
            for (int channels = 1; channels <= 3; channels++)
                foreach (bool extensible in new[] { false, true })
                {
                    // More than one of the reader's pieces of 32 KB.
                    int frames = 12345;
                    var data = new byte[frames * channels * bits / 8];
                    random.NextBytes(data);
                    if (kind == 3) for (int i = 0; i < data.Length; i += 4) BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i), random.NextSingle() * 3 - 1.5f);
                    short Of(int frame, int channel)
                    {
                        var b = data.AsSpan((frame * channels + channel) * bits / 8);
                        return bits switch { 8 => (short)((b[0] - 128) * 256), 16 => BitConverter.ToInt16(b), 24 => (short)((b[0] | b[1] << 8 | (sbyte)b[2] << 16) >> 8), _ => kind == 1 ? (short)(BitConverter.ToInt32(b) >> 16) : (short)(Math.Clamp(BitConverter.ToSingle(b), -1, 1) * 32767) };
                    }
                    var got = Read(Wav.Riff(Wav.Format(kind, channels, 22050, bits, extensible), Wav.Chunk("data", data)), out var file);
                    Check.That(file.Rate == 22050 && file.Frames == frames && MathF.Abs(file.Seconds - frames / 22050f) < 1e-4f && file.LoopStart == 0 && file.LoopEnd == frames, "its measures");
                    for (int i = 0; i < frames; i++)
                        Check.That(got[2 * i] == Of(i, 0) && got[2 * i + 1] == Of(i, channels > 1 ? 1 : 0), $"kind {kind}, {bits} bits, {channels} channels: frame {i}");
                    file.Dispose();
                }
    }

    [Test]
    public static void ChunksItDoesNotKnowAreSteppedOver()
    {
        byte[] samples = [1, 0, 2, 0, 3, 0];
        byte[] odd = Wav.Chunk("LIST", [1, 2, 3]), format = Wav.Format(1, 1, 8000, 16), data = Wav.Chunk("data", samples);
        var got = Read(Wav.Riff(odd, format, odd, data, odd, Wav.Loop(1, 2)), out var file);
        Check.That(got.SequenceEqual(new short[] { 1, 1, 2, 2, 3, 3 }) && file.LoopStart == 1 && file.LoopEnd == 3, "odd ones and the padding after them");
        got = Read(Wav.Riff(format, data)[..^2], out file);
        Check.That(file.Frames == 2 && got[2] == 2, "one cut short has what is there");
        Read(Wav.Riff(format, data, Wav.Loop(2, 9)), out file);
        Check.That(file.LoopStart == 0 && file.LoopEnd == 3, "a loop past the end is all of it");
        file.Seek(99); Check.That(file.Position == 3, "no farther than its end"); file.Seek(-4); Check.That(file.Position == 0, "nor before its start");
    }

    [Test]
    public static void WhatIsNoSoundIsRefused()
    {
        byte[] data = Wav.Chunk("data", new byte[8]);
        Exception Of(byte[] file) => Thrown(() => AudioFile.Open(new MemoryStream(file)));
        Check.That(Of("MThd and so on"u8.ToArray()) is InvalidDataException, "another file");
        Check.That(Of([.. "RIFF"u8, 4, 0, 0, 0, .. "AVI "u8]) is InvalidDataException, "another RIFF");
        Check.That(Of(Wav.Riff(data)) is InvalidDataException && Of(Wav.Riff(Wav.Format(1, 1, 8000, 16))) is InvalidDataException, "without a format, without samples");
        Check.That(Of(Wav.Riff(Wav.Format(2, 1, 8000, 4), data)) is InvalidDataException && Of(Wav.Riff(Wav.Format(3, 1, 8000, 64), data)) is InvalidDataException && Of(Wav.Riff(Wav.Format(1, 1, 8000, 12), data)) is InvalidDataException, "a kind it does not read");
        Check.That(Of(Wav.Riff(Wav.Format(1, 0, 8000, 16), data)) is InvalidDataException && Of(Wav.Riff(Wav.Format(1, 1, 0, 16), data)) is InvalidDataException, "no channels, no rate");
        string path = Path.Combine(Path.GetTempPath(), "codex-audio-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            File.WriteAllBytes(path, Wav.Riff(data));
            Check.That(Thrown(() => AudioFile.Open(path)) is InvalidDataException e && e.Message.Contains(path), "which file it was");
            File.WriteAllBytes(path, Wav.Silence(.1f));
            using var file = AudioFile.Open(path);
            Check.That(file.Frames == 800, "and one from the disk");
        }
        finally { File.Delete(path); }
    }

    /// <summary>Half a second at 8 kHz, rising from 200 Hz, with a loop in its tags.</summary>
    const string Vorbis = 
        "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" +
        "q/oLAAA=";

    [Test]
    public static void VorbisIsReadAndLoops()
    {
        var bytes = new MemoryStream();
        using (var packed = new System.IO.Compression.GZipStream(new MemoryStream(Convert.FromBase64String(Vorbis)), System.IO.Compression.CompressionMode.Decompress)) packed.CopyTo(bytes);
        bytes.Position = 0;
        using var file = AudioFile.Open(bytes);
        Check.That(file.Rate == 8000 && file.Frames == 4000 && file.LoopStart == 1000 && file.LoopEnd == 3000, $"its measures and its loop: {file.Rate}, {file.Frames}, {file.LoopStart} to {file.LoopEnd}");
        var all = new short[8000];
        Check.That(file.Read(all, false) == 4000, "all of it");
        int crossings = 0;
        for (int i = 1; i < 4000; i++) { if (all[2 * i] >= 0 != all[2 * i - 2] >= 0) crossings++; Check.That(all[2 * i] == all[2 * i + 1], "one side is both"); }
        Check.That(Math.Abs(crossings - 700) <= 4, $"350 waves cross nothing 700 times: {crossings}");
        file.Seek(2900);
        var part = new short[400];
        Check.That(file.Read(part, true) == 200, "round its end");
        for (int i = 0; i < 200; i++) Check.That(part[2 * i] == all[2 * (i < 100 ? 2900 + i : 900 + i)], $"frame {i}");
        using var other = AudioFile.Open(new MemoryStream(bytes.ToArray()));
        foreach (int at in new[] { 1500, 0, 1, 100, 3900, 2000, 700, 4000 })
        {
            other.Seek(at);
            int got = other.Read(part, false);
            Check.That(got == Math.Min(200, 4000 - at) && part.AsSpan(0, got * 2).SequenceEqual(all.AsSpan(at * 2, got * 2)), $"from {at}, the first before anything was read");
        }
    }
}
