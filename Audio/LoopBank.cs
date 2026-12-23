using System;
using System.Collections.Generic;
using System.IO;
using Brutal.OpenAlApi;
using CodexEngine.Framework.Audio;
using Microsoft.Xna.Framework.Audio;
using static Brutal.OpenAlApi.Al.Constants;

namespace CodexEngine.Audio
{
    /// <summary>
    /// Looped clips on OpenAL sources made at load, a fixed number per clip: the real voices of a <see cref="LoopBudget"/>.
    /// A voice can start partway into its clip, so a virtual emitter made real again resumes where it was. The loop
    /// region is the clip's own (a WAV's smpl chunk, through AL_SOFT_loop_points) or the whole clip. Owned by the playback
    /// thread.
    /// </summary>
    public sealed class LoopBank : ILoopVoices, IDisposable
    {
        private sealed class Clip
        {
            public SoundEffect Effect;
            public uint[] Voices;
            public uint Samples, LoopBegin, LoopLength;
            public int Channels;
            public float Seconds;
            public bool Pcm;
        }

        private readonly List<Clip> clips = new List<Clip>();

        /// <summary>The fastest a loop plays. 1 unless the game raises it (a siren's Doppler): up to 2.</summary>
        public float MaxSpeed { get; set; } = 1;
        /// <summary>The room loops are heard in when <see cref="Shape"/> says so; null for none.</summary>
        public AudioReverb Reverb { get; set; }

        public void Shape(int clip, int voice, float cutoffHz, bool inRoom) =>
            AudioDevice.Shape(clips[clip].Voices[voice], cutoffHz, inRoom && Reverb != null ? Reverb.Slot : 0);

        public LoopBank() => AudioDevice.Ensure();

        /// <summary>Clips loaded so far (their indices are 0 up to this).</summary>
        public int Count => clips.Count;

        /// <summary>Loads a WAV with <paramref name="voices"/> real voices and returns its clip index.</summary>
        public int Load(string path, int voices)
        {
            if (voices < 1) throw new ArgumentOutOfRangeException(nameof(voices));
            SoundEffect effect;
            using (var stream = File.OpenRead(path)) effect = SoundEffect.FromStream(stream);
            var clip = new Clip { Effect = effect, Voices = new uint[voices], Channels = effect.channels };
            try
            {
                if (effect.channels > 2) throw new NotSupportedException($"{path}: {effect.channels} channels (loops are mono or stereo)");
                clip.Pcm = effect.pcm;
                clip.Samples = effect.frames;
                clip.Seconds = (float)effect.Duration.TotalSeconds;
                clip.LoopBegin = effect.loopStart < clip.Samples ? effect.loopStart : 0;
                clip.LoopLength = effect.loopLength > 0 && clip.LoopBegin + effect.loopLength <= clip.Samples
                    ? effect.loopLength : clip.Samples - clip.LoopBegin;
                for (int i = 0; i < voices; i++)
                {
                    clip.Voices[i] = AudioDevice.GenSource();
                    Al.PInvoke.Sourcei(clip.Voices[i], AL_BUFFER, (int)effect.buffer);
                    Al.PInvoke.Sourcei(clip.Voices[i], AL_LOOPING, AL_TRUE);
                }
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
            uint v = c.Voices[voice];
            Al.PInvoke.SourceStop(v);
            // Only PCM can start at an arbitrary sample; inside the loop region so playing on stays in the loop.
            int at = 0;
            if (c.Pcm && c.Samples > 0 && offset > 0)
            {
                uint sample = (uint)Math.Min(c.Samples - 1, (double)offset % c.Seconds / c.Seconds * c.Samples);
                uint loopEnd = c.LoopBegin + c.LoopLength;
                if (sample >= loopEnd) sample = c.LoopBegin + (sample - c.LoopBegin) % c.LoopLength;
                at = (int)sample;
            }
            Apply(c, v, volume, speed, pan);
            Al.PInvoke.Sourcei(v, AL_SAMPLE_OFFSET, at);
            Al.PInvoke.SourcePlay(v);
        }

        public void Set(int clip, int voice, float volume, float speed, float pan)
        {
            var c = clips[clip];
            Apply(c, c.Voices[voice], volume, speed, pan);
        }

        public void Stop(int clip, int voice) => Al.PInvoke.SourceStop(clips[clip].Voices[voice]);

        /// <summary>Whether the voice is playing its loop (for checks).</summary>
        public bool Sounding(int clip, int voice) => AudioDevice.IsPlaying(clips[clip].Voices[voice]);

        private void Apply(Clip c, uint v, float volume, float speed, float pan)
        {
            AudioDevice.SetPan(v, c.Channels, Math.Clamp(pan, -1f, 1f));
            Al.PInvoke.Sourcef(v, AL_GAIN, Math.Clamp(volume, 0f, 1f));
            Al.PInvoke.Sourcef(v, AL_PITCH, Math.Clamp(speed, .5f, Math.Clamp(MaxSpeed, .5f, 2f)));
        }

        private static void Destroy(Clip clip)
        {
            foreach (var v in clip.Voices) AudioDevice.DeleteSource(v);
            clip.Effect.Dispose();
        }

        public void Dispose()
        {
            foreach (var clip in clips) Destroy(clip);
            clips.Clear();
        }
    }
}
