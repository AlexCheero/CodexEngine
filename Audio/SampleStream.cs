using System;
using Brutal.OpenAlApi;
using CodexEngine.Framework.Audio;
using static Brutal.OpenAlApi.Al.Constants;

namespace CodexEngine.Audio
{
    /// <summary>
    /// Sound made while it plays: 16 bit stereo samples handed over in pieces, played one after the other, with a count of what was
    /// heard, which is the clock for whatever has to keep up with it (a film's pictures). Used from the game's thread. When the pieces
    /// run out it waits, and goes on with the next.
    /// </summary>
    public sealed class SampleStream : IDisposable
    {
        readonly uint source;
        readonly uint[] buffers;
        /// <summary>The queued pieces' lengths, oldest first, going round with <see cref="buffers"/>.</summary>
        readonly int[] lengths;
        readonly int rate;
        int first, count;
        long heard;
        bool playing, disposed;
        float volume = 1, pan;

        /// <summary>Throws <c>NoAudioHardwareException</c> where nothing can be heard.</summary>
        public SampleStream(int rate, int pieces = 6)
        {
            this.rate = rate;
            source = AudioDevice.GenSource();
            buffers = new uint[pieces]; lengths = new int[pieces];
            unsafe { fixed (uint* b = buffers) Al.PInvoke.GenBuffers(pieces, b); }
        }

        /// <summary>1 as it is; a bus's gain goes in here.</summary>
        public float Volume { get => volume; set { if (volume == value || disposed) return; volume = value; Al.PInvoke.Sourcef(source, AL_GAIN, Math.Max(value, 0f)); } }
        /// <summary>-1 left to 1 right.</summary>
        public float Pan { get => pan; set { if (pan == value || disposed) return; pan = value; AudioDevice.SetPan(source, 2, value); } }

        public bool Playing
        {
            get => playing;
            set
            {
                if (playing == value || disposed) return;
                playing = value;
                if (!value) Al.PInvoke.SourcePause(source);
                else if (count > 0) Al.PInvoke.SourcePlay(source);
            }
        }

        /// <summary>Pieces that can be written now.</summary>
        public int Free { get { Collect(); return buffers.Length - count; } }

        /// <summary>Samples heard since it was made or cleared; stands still while there are none.</summary>
        public long Heard
        {
            get
            {
                Collect();
                if (count == 0 || disposed) return heard;
                int into;
                unsafe { Al.PInvoke.GetSourcei(source, AL_SAMPLE_OFFSET, &into); }
                return heard + into;
            }
        }

        /// <summary>Queues samples, left and right in turn; false when <see cref="Free"/> is 0.</summary>
        public bool Write(ReadOnlySpan<short> samples)
        {
            if (disposed || samples.Length < 2 || Free == 0) return false;
            // (a source that ran dry calls whatever is queued on it next already heard, until it is played or rewound)
            if (count == 0) Al.PInvoke.SourceRewind(source);
            int at = (first + count) % buffers.Length;
            uint buffer = buffers[at];
            unsafe
            {
                fixed (short* s = samples) Al.PInvoke.BufferData(buffer, AL_FORMAT_STEREO16, s, samples.Length / 2 * 4, rate);
                Al.PInvoke.SourceQueueBuffers(source, 1, &buffer);
            }
            lengths[at] = samples.Length / 2;
            count++;
            if (playing && !AudioDevice.IsPlaying(source)) Al.PInvoke.SourcePlay(source);
            return true;
        }

        /// <summary>Throws away what is queued and counts from 0 again.</summary>
        public void Clear()
        {
            if (disposed) return;
            Al.PInvoke.SourceStop(source);
            // (all of them at once, heard or not)
            Al.PInvoke.Sourcei(source, AL_BUFFER, 0);
            heard = first = count = 0;
        }

        /// <summary>Takes back the pieces that were heard.</summary>
        void Collect()
        {
            if (count == 0 || disposed) return;
            int done;
            unsafe { Al.PInvoke.GetSourcei(source, AL_BUFFERS_PROCESSED, &done); }
            for (; done > 0 && count > 0; done--)
            {
                uint buffer;
                unsafe { Al.PInvoke.SourceUnqueueBuffers(source, 1, &buffer); }
                heard += lengths[first];
                first = (first + 1) % buffers.Length; count--;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            Clear();
            disposed = true;
            AudioDevice.DeleteSource(source);
            unsafe { fixed (uint* b = buffers) Al.PInvoke.DeleteBuffers(buffers.Length, b); }
        }
    }
}
