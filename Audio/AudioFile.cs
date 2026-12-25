using System;
using System.Buffers.Binary;
using System.IO;
using NVorbis;

namespace CodexEngine.Audio
{
    /// <summary>
    /// A sound file read a piece at a time, always as two channels of 16 bits: a WAV (PCM of 8 to 32 bits or floats) or an Ogg
    /// Vorbis. Its loop is the WAV's own (a smpl chunk) or the Ogg's LOOPSTART and LOOPLENGTH (or LOOPEND) comments, in frames;
    /// without them, the whole. For one thread at a time.
    /// </summary>
    public abstract class AudioFile : IDisposable
    {
        public int Rate { get; protected set; }
        /// <summary>The samples of one channel.</summary>
        public long Frames { get; protected set; }
        public long LoopStart { get; set; }
        public long LoopEnd { get; set; }
        /// <summary>The frame that is read next.</summary>
        public long Position { get; private set; }
        public float Seconds => Rate > 0 ? (float)((double)Frames / Rate) : 0;

        public static AudioFile Open(string path)
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
            try { return Open(stream); }
            catch (Exception e) { stream.Dispose(); throw e is InvalidDataException ? new InvalidDataException($"{path}: {e.Message}", e) : e; }
        }

        /// <summary>Reads from a stream that can seek; it goes with the file.</summary>
        public static AudioFile Open(Stream stream)
        {
            Span<byte> head = stackalloc byte[4];
            stream.ReadExactly(head);
            stream.Position = 0;
            AudioFile file = head.SequenceEqual("OggS"u8) ? new Ogg(stream) : head.SequenceEqual("RIFF"u8) ? new Wave(stream) : throw new InvalidDataException("It is neither a WAV nor an Ogg Vorbis.");
            // (some programs name the frame after the loop's last as its end)
            if (file.LoopEnd == file.Frames + 1) file.LoopEnd--;
            if (file.LoopEnd <= file.LoopStart || file.LoopEnd > file.Frames || file.LoopStart < 0) { file.LoopStart = 0; file.LoopEnd = file.Frames; }
            return file;
        }

        /// <summary>
        /// The next frames, left and right by turns, into <paramref name="to"/>; how many there were. <paramref name="loop"/>: from the loop's
        /// end it goes on at its start, without a gap, so it never ends.
        /// </summary>
        public int Read(Span<short> to, bool loop)
        {
            int got = 0, frames = to.Length / 2;
            while (got < frames)
            {
                int want = frames - got;
                if (loop && LoopEnd > LoopStart)
                {
                    if (Position >= LoopEnd) Seek(LoopStart);
                    want = (int)Math.Min(want, LoopEnd - Position);
                }
                int n = Decode(to.Slice(got * 2, want * 2));
                if (n <= 0)
                {
                    // (shorter than its header says)
                    if (!loop || Position <= LoopStart) break;
                    LoopEnd = Position;
                    continue;
                }
                Position += n; got += n;
            }
            return got;
        }

        public void Seek(long frame) { frame = Math.Clamp(frame, 0, Frames); Move(frame); Position = frame; }

        protected abstract int Decode(Span<short> to);
        protected abstract void Move(long frame);
        public abstract void Dispose();

        static short Whole(float v) => (short)(Math.Clamp(v, -1, 1) * short.MaxValue);

        sealed class Ogg : AudioFile
        {
            readonly Stream stream;
            VorbisReader reader;
            readonly int channels;
            readonly float[] decoded;

            public Ogg(Stream stream)
            {
                this.stream = stream;
                try { reader = new VorbisReader(stream, false); }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException) { throw new InvalidDataException("It is not Vorbis: " + e.Message, e); }
                channels = reader.Channels; Rate = reader.SampleRate; Frames = reader.TotalSamples;
                decoded = new float[4096 * channels];
                LoopStart = Tag("LOOPSTART", 0);
                LoopEnd = Tag("LOOPEND", 0);
                if (LoopEnd == 0 && Tag("LOOPLENGTH", 0) is > 0 and var length) LoopEnd = LoopStart + length;
            }

            long Tag(string name, long without) => long.TryParse(reader.Tags.GetTagSingle(name, false), out long v) ? v : without;

            protected override int Decode(Span<short> to)
            {
                int frames = Math.Min(to.Length / 2, decoded.Length / channels);
                int read = reader.ReadSamples(decoded, 0, frames * channels) / channels;
                for (int i = 0; i < read; i++)
                {
                    float left = decoded[i * channels];
                    to[2 * i] = Whole(left);
                    to[2 * i + 1] = channels > 1 ? Whole(decoded[i * channels + 1]) : to[2 * i];
                }
                return read;
            }

            /// <summary>
            /// Decodes from here, or from the start for what is behind. NVorbis' own SeekTo (0.10.5) lands up to hundreds of frames
            /// beside, throws before the first read and with some files never returns. A loop that starts late in a long file costs
            /// that much decoding each time round.
            /// </summary>
            protected override void Move(long frame)
            {
                long at = Position;
                if (frame < at)
                {
                    reader.Dispose();
                    stream.Position = 0;
                    reader = new VorbisReader(stream, false);
                    at = 0;
                }
                while (at < frame)
                {
                    int read = reader.ReadSamples(decoded, 0, (int)Math.Min(decoded.Length, (frame - at) * channels)) / channels;
                    if (read <= 0) break;
                    at += read;
                }
            }

            public override void Dispose() { reader.Dispose(); stream.Dispose(); }
        }

        sealed class Wave : AudioFile
        {
            readonly Stream stream;
            readonly long data;
            readonly int channels, bits, frameSize;
            readonly bool floats;
            readonly byte[] raw = new byte[32 * 1024];
            long at;

            public Wave(Stream stream)
            {
                this.stream = stream;
                Span<byte> head = stackalloc byte[60];
                stream.Position = 8;
                stream.ReadExactly(head[..4]);
                if (!head[..4].SequenceEqual("WAVE"u8)) throw new InvalidDataException("It is not a WAV.");
                long size = 0;
                while (stream.Position + 8 <= stream.Length)
                {
                    stream.ReadExactly(head[..8]);
                    uint length = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
                    long next = stream.Position + length + (length & 1);
                    if (head[..4].SequenceEqual("fmt "u8) && length >= 16)
                    {
                        int n = (int)Math.Min(length, 40);
                        var fmt = head[..n];
                        stream.ReadExactly(fmt);
                        int kind = BinaryPrimitives.ReadUInt16LittleEndian(fmt);
                        channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
                        Rate = BinaryPrimitives.ReadInt32LittleEndian(fmt[4..]);
                        bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..]);
                        if (kind == 0xfffe && n >= 26) kind = BinaryPrimitives.ReadUInt16LittleEndian(fmt[24..]);
                        floats = kind == 3;
                        if (kind is not (1 or 3) || floats && bits != 32 || !floats && bits is not (8 or 16 or 24 or 32)) throw new InvalidDataException($"A WAV of kind {kind} with {bits} bits is not read.");
                    }
                    else if (head[..4].SequenceEqual("data"u8)) { data = stream.Position; size = Math.Min(length, stream.Length - data); }
                    else if (head[..4].SequenceEqual("smpl"u8) && length >= 60)
                    {
                        stream.ReadExactly(head);
                        if (BinaryPrimitives.ReadUInt32LittleEndian(head[28..]) > 0)
                        {
                            LoopStart = BinaryPrimitives.ReadUInt32LittleEndian(head[44..]);
                            LoopEnd = BinaryPrimitives.ReadUInt32LittleEndian(head[48..]) + 1L;
                        }
                    }
                    stream.Position = Math.Min(next, stream.Length);
                }
                if (channels < 1 || Rate <= 0 || data == 0) throw new InvalidDataException("The WAV has no format or no samples.");
                frameSize = channels * bits / 8;
                Frames = size / frameSize;
                stream.Position = data;
            }

            protected override int Decode(Span<short> to)
            {
                int frames = (int)Math.Min(Math.Min(to.Length / 2, raw.Length / frameSize), Frames - at);
                if (frames <= 0) return 0;
                var bytes = raw.AsSpan(0, frames * frameSize);
                stream.ReadExactly(bytes);
                int right = channels > 1 ? bits / 8 : 0;
                for (int i = 0; i < frames; i++) { var f = bytes.Slice(i * frameSize); to[2 * i] = Sample(f); to[2 * i + 1] = Sample(f[right..]); }
                at += frames;
                return frames;
            }

            short Sample(ReadOnlySpan<byte> b) => bits switch
            {
                8 => (short)((b[0] - 128) << 8), 16 => BinaryPrimitives.ReadInt16LittleEndian(b), 24 => (short)(b[1] | b[2] << 8),
                _ => floats ? Whole(BinaryPrimitives.ReadSingleLittleEndian(b)) : (short)(BinaryPrimitives.ReadInt32LittleEndian(b) >> 16)
            };

            protected override void Move(long frame) { at = frame; stream.Position = data + frame * frameSize; }
            public override void Dispose() => stream.Dispose();
        }
    }
}
