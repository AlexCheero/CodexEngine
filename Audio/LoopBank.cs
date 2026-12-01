using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework.Audio;

namespace CodexEngine.Audio
{
    /// <summary>
    /// Looped clips on FAudio source voices made at load, a fixed number per clip: the real voices of a <see cref="LoopBudget"/>.
    /// Unlike a <see cref="SoundEffectInstance"/>, a voice can start partway into its clip (the buffer's PlayBegin), so a
    /// virtual emitter made real again resumes where it was. The loop region is the clip's own (a WAV's smpl chunk) or the
    /// whole clip. Owned by the playback thread.
    /// </summary>
    public sealed class LoopBank : ILoopVoices, IDisposable
    {
        private sealed class Clip
        {
            public SoundEffect Effect;
            public IntPtr[] Voices;
            /// <summary>FAudio's own matrix for the clip's channels (no pan), as a SoundEffectInstance plays.</summary>
            public float[] Center;
            public uint Samples, LoopBegin, LoopLength, Channels;
            public float Seconds;
            public bool Pcm;
        }

        private readonly List<Clip> clips = new List<Clip>();
        private readonly IntPtr master;
        private readonly uint outputChannels;
        private readonly float[] matrix;

        public LoopBank()
        {
            var device = SoundEffect.Device();
            master = device.MasterVoice;
            outputChannels = device.DeviceDetails.OutputFormat.Format.nChannels;
            matrix = new float[2 * outputChannels];
        }

        /// <summary>Clips loaded so far (their indices are 0 up to this).</summary>
        public int Count => clips.Count;

        /// <summary>Loads a WAV with <paramref name="voices"/> real voices and returns its clip index.</summary>
        public unsafe int Load(string path, int voices)
        {
            if (voices < 1) throw new ArgumentOutOfRangeException(nameof(voices));
            SoundEffect effect;
            using (var stream = File.OpenRead(path)) effect = SoundEffect.FromStream(stream);
            var clip = new Clip { Effect = effect, Voices = new IntPtr[voices], Channels = effect.channels };
            try
            {
                var format = (FAudio.FAudioWaveFormatEx*)effect.formatPtr;
                if (effect.channels > 2) throw new NotSupportedException($"{path}: {effect.channels} channels (loops are mono or stereo)");
                clip.Pcm = format->wFormatTag == 1;
                clip.Samples = effect.handle.PlayLength;
                clip.Seconds = (float)effect.Duration.TotalSeconds;
                clip.LoopBegin = effect.loopStart < clip.Samples ? effect.loopStart : 0;
                clip.LoopLength = effect.loopLength > 0 && clip.LoopBegin + effect.loopLength <= clip.Samples
                    ? effect.loopLength : clip.Samples - clip.LoopBegin;
                var device = SoundEffect.Device();
                for (int i = 0; i < voices; i++)
                    Check(FAudio.FAudio_CreateSourceVoice(device.Handle, out clip.Voices[i], effect.formatPtr, 0,
                        FAudio.FAUDIO_DEFAULT_FREQ_RATIO, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));
                clip.Center = new float[clip.Channels * outputChannels];
                FAudio.FAudioVoice_GetOutputMatrix(clip.Voices[0], master, clip.Channels, outputChannels, clip.Center);
            }
            catch
            {
                Destroy(clip);
                throw;
            }
            clips.Add(clip);
            return clips.Count - 1;
        }

        public int Voices(int clip) => clips[clip].Voices.Length;
        public float Length(int clip) => clips[clip].Seconds;

        public void Start(int clip, int voice, float offset, float volume, float speed, float pan)
        {
            var c = clips[clip];
            IntPtr v = c.Voices[voice];
            Check(FAudio.FAudioSourceVoice_Stop(v, 0, 0));
            Check(FAudio.FAudioSourceVoice_FlushSourceBuffers(v));
            var buffer = c.Effect.handle;
            // Only PCM can start at an arbitrary sample; inside the loop region so the region stays within the play region.
            uint at = 0;
            if (c.Pcm && c.Samples > 0 && offset > 0)
            {
                at = (uint)Math.Min(c.Samples - 1, (double)offset % c.Seconds / c.Seconds * c.Samples);
                uint loopEnd = c.LoopBegin + c.LoopLength;
                if (at >= loopEnd) at = c.LoopBegin + (at - c.LoopBegin) % c.LoopLength;
            }
            buffer.PlayBegin = at;
            buffer.PlayLength = c.Samples - at;
            buffer.LoopBegin = c.LoopBegin;
            buffer.LoopLength = c.LoopLength;
            buffer.LoopCount = FAudio.FAUDIO_LOOP_INFINITE;
            Apply(c, v, volume, speed, pan);
            Check(FAudio.FAudioSourceVoice_SubmitSourceBuffer(v, ref buffer, IntPtr.Zero));
            Check(FAudio.FAudioSourceVoice_Start(v, 0, 0));
        }

        public void Set(int clip, int voice, float volume, float speed, float pan)
        {
            var c = clips[clip];
            Apply(c, c.Voices[voice], volume, speed, pan);
        }

        public void Stop(int clip, int voice)
        {
            IntPtr v = clips[clip].Voices[voice];
            Check(FAudio.FAudioSourceVoice_Stop(v, 0, 0));
            Check(FAudio.FAudioSourceVoice_FlushSourceBuffers(v));
        }

        /// <summary>Whether the voice has its looped buffer queued (for checks).</summary>
        public bool Sounding(int clip, int voice)
        {
            FAudio.FAudioSourceVoice_GetState(clips[clip].Voices[voice], out var state, FAudio.FAUDIO_VOICE_NOSAMPLESPLAYED);
            return state.BuffersQueued != 0;
        }

        private unsafe void Apply(Clip c, IntPtr v, float volume, float speed, float pan)
        {
            pan = Math.Clamp(pan, -1f, 1f);
            fixed (float* m = pan == 0f ? c.Center : matrix)
            {
                if (pan != 0f) SoundEffectInstance.SetPanMatrixCoefficients(pan, c.Channels, outputChannels, m);
                Check(FAudio.FAudioVoice_SetOutputMatrix(v, master, c.Channels, outputChannels, (IntPtr)m, 0));
            }
            Check(FAudio.FAudioVoice_SetVolume(v, Math.Clamp(volume, 0f, 1f), 0));
            Check(FAudio.FAudioSourceVoice_SetFrequencyRatio(v, Math.Clamp(speed, .5f, FAudio.FAUDIO_DEFAULT_FREQ_RATIO), 0));
        }

        private static void Destroy(Clip clip)
        {
            foreach (var v in clip.Voices)
                if (v != IntPtr.Zero) FAudio.FAudioVoice_DestroyVoice(v);
            clip.Effect.Dispose();
        }

        private static void Check(uint result)
        {
            if (result != 0) throw new InvalidOperationException($"FAudio loop voice operation failed (0x{result:X8}).");
        }

        public void Dispose()
        {
            foreach (var clip in clips) Destroy(clip);
            clips.Clear();
        }
    }
}
