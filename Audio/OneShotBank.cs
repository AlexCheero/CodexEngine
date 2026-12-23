using System;
using System.Collections.Generic;
using System.IO;
using Brutal.OpenAlApi;
using CodexEngine.Framework.Audio;
using Microsoft.Xna.Framework.Audio;
using static Brutal.OpenAlApi.Al.Constants;

namespace CodexEngine.Audio
{
    /// <summary>Preloaded clips and reusable OpenAL sources. Owned by the playback thread.</summary>
    public sealed class OneShotBank : IDisposable
    {
        /// <summary>One playing clip: its source and the play that started it (a reused source is a new play).</summary>
        public readonly struct Voice
        {
            internal readonly object Pool;
            internal readonly int Index, Serial;
            internal Voice(object pool, int index, int serial) { Pool = pool; Index = index; Serial = serial; }
            public bool IsValid => Pool != null;
        }

        /// <summary>
        /// A ring of sources. Sources play any format, so one ring serves the bank; it holds
        /// <c>voicesPerFormat</c> sources for each distinct clip format loaded, the same count the old FAudio pools had.
        /// </summary>
        private sealed class VoicePool : IDisposable
        {
            private readonly List<uint> sources = new List<uint>();
            private readonly List<int> serials = new List<int>();
            // What each source's play is on: its channels (for a pan) and whether it was given a sound of its own (Shape).
            private readonly List<int> channels = new List<int>();
            private readonly List<bool> shaped = new List<bool>();
            private int serial, next;
            private readonly OneShotBank bank;

            internal VoicePool(OneShotBank bank) { this.bank = bank; }

            internal void Grow(int count)
            {
                for (int i = 0; i < count; i++)
                {
                    uint source = AudioDevice.GenSource();
                    sources.Add(source);
                    serials.Add(0);
                    channels.Add(1);
                    shaped.Add(false);
                    bank.ApplyFilter(source);
                }
            }

            internal IEnumerable<uint> Sources => sources;

            internal bool Owns(in Voice voice) => voice.Pool == this && serials[voice.Index] == voice.Serial;

            internal void Set(in Voice voice, float volume, float speed, float pan)
            {
                if (!Owns(voice)) return;
                uint source = sources[voice.Index];
                AudioDevice.SetPan(source, channels[voice.Index], pan);
                Al.PInvoke.Sourcef(source, AL_GAIN, volume);
                Al.PInvoke.Sourcef(source, AL_PITCH, speed);
            }

            internal void Pause(in Voice voice, bool value)
            {
                if (!Owns(voice)) return;
                uint source = sources[voice.Index];
                int state = AudioDevice.State(source);
                if (value && state == AL_PLAYING) Al.PInvoke.SourcePause(source);
                else if (!value && state == AL_PAUSED) Al.PInvoke.SourcePlay(source);
            }

            internal void Shape(in Voice voice, float cutoffHz, uint slot)
            {
                if (!Owns(voice)) return;
                AudioDevice.Shape(sources[voice.Index], cutoffHz, slot);
                shaped[voice.Index] = true;
            }

            // (a paused play keeps its source)
            private bool IsFree(int index) => AudioDevice.State(sources[index]) is not (AL_PLAYING or AL_PAUSED);

            internal bool IsPlaying(in Voice voice) => Owns(voice) && AudioDevice.IsPlaying(sources[voice.Index]);

            internal void SetVolume(in Voice voice, float volume)
            {
                if (Owns(voice)) Al.PInvoke.Sourcef(sources[voice.Index], AL_GAIN, volume);
            }

            internal void Stop(in Voice voice)
            {
                if (!Owns(voice)) return;
                Al.PInvoke.SourceStop(sources[voice.Index]);
                serials[voice.Index] = ++serial;
            }

            internal Voice Play(SoundEffect effect, float volume, float speed, float pan)
            {
                // Start searching after the last source used. Take that ring's next source if all are busy.
                int index = next;
                do
                {
                    if (IsFree(index)) break;
                    index = (index + 1) % sources.Count;
                    if (index == next)
                    {
                        Al.PInvoke.SourceStop(sources[index]);
                        break;
                    }
                } while (true);
                next = (index + 1) % sources.Count;
                uint source = sources[index];
                Al.PInvoke.SourceStop(source);
                Al.PInvoke.Sourcei(source, AL_BUFFER, (int)effect.buffer);
                Al.PInvoke.Sourcei(source, AL_LOOPING, AL_FALSE);
                AudioDevice.SetPan(source, effect.channels, pan);
                channels[index] = effect.channels;
                if (shaped[index]) { AudioDevice.Shape(source, AudioBus.Open, 0); bank.ApplyFilter(source); shaped[index] = false; }
                Al.PInvoke.Sourcef(source, AL_GAIN, volume);
                Al.PInvoke.Sourcef(source, AL_PITCH, speed);
                Al.PInvoke.SourcePlay(source);
                serials[index] = ++serial;
                return new Voice(this, index, serials[index]);
            }

            public void Dispose()
            {
                foreach (var source in sources) AudioDevice.DeleteSource(source);
                sources.Clear();
            }
        }

        private readonly string directory;
        private readonly int voicesPerFormat;
        private readonly VoicePool pool;
        private readonly HashSet<(int Channels, uint Rate)> formats = new HashSet<(int, uint)>();
        private readonly Dictionary<string, SoundEffect> clips = new Dictionary<string, SoundEffect>(StringComparer.OrdinalIgnoreCase);
        private float cutoff = float.MaxValue;
        private uint filter;

        public OneShotBank(string directory, int voicesPerFormat)
        {
            if (voicesPerFormat < 1) throw new ArgumentOutOfRangeException(nameof(voicesPerFormat));
            this.directory = directory;
            this.voicesPerFormat = voicesPerFormat;
            AudioDevice.Ensure();
            pool = new VoicePool(this);
        }

        /// <summary>Cuts the highs of everything the bank plays above <paramref name="cutoffHz"/>.</summary>
        public void SetLowPass(float cutoffHz)
        {
            cutoff = cutoffHz;
            foreach (var source in pool.Sources) ApplyFilter(source);
        }

        private void ApplyFilter(uint source) => AudioDevice.SetLowPass(source, ref filter, cutoff, 48000f);

        public static void SetLowPass(SoundEffectInstance instance, float cutoffHz) => instance.SetLowPass(cutoffHz);

        public void Load(string name)
        {
            if (clips.ContainsKey(name)) return;
            SoundEffect effect;
            using (var stream = File.OpenRead(Path.Combine(directory, name))) effect = SoundEffect.FromStream(stream);
            clips.Add(name, effect);
            if (formats.Add((effect.channels, effect.sampleRate))) pool.Grow(voicesPerFormat);
        }

        /// <summary>Starts a clip on a free source, or on the oldest when all are busy, and returns the play.</summary>
        public Voice Play(string name, float volume, float speed, float pan) =>
            pool.Play(clips[name], Math.Clamp(volume, 0f, 1f), Math.Clamp(speed, .5f, 2f), Math.Clamp(pan, -1f, 1f));

        /// <summary>The clip's length in seconds at its own rate.</summary>
        public float Length(string name) => (float)clips[name].Duration.TotalSeconds;

        /// <summary>Whether the play is still sounding (its source was neither reused nor stopped).</summary>
        public bool IsPlaying(in Voice voice) => voice.Pool is VoicePool p && p.IsPlaying(voice);

        /// <summary>Sets the play's volume (0 to 1) while it lasts.</summary>
        public void SetVolume(in Voice voice, float volume)
        {
            if (voice.Pool is VoicePool p) p.SetVolume(voice, Math.Clamp(volume, 0f, 1f));
        }

        /// <summary>Moves a play that lasts: volume 0 to 1, speed .5 to 2, pan -1 to 1.</summary>
        public void Set(in Voice voice, float volume, float speed, float pan)
        {
            if (voice.Pool is VoicePool p) p.Set(voice, Math.Clamp(volume, 0f, 1f), Math.Clamp(speed, .5f, 2f), Math.Clamp(pan, -1f, 1f));
        }

        /// <summary>Holds a play where it is, or lets it go on from there. A held one is not <see cref="IsPlaying"/>, and keeps its source.</summary>
        public void Pause(in Voice voice, bool value)
        {
            if (voice.Pool is VoicePool p) p.Pause(voice, value);
        }

        /// <summary>The room plays are heard in when <see cref="Shape"/> says so; null for none.</summary>
        public AudioReverb Reverb { get; set; }

        /// <summary>Cuts this play's highs above a frequency (in place of the bank's <see cref="SetLowPass(float)"/>) and puts it in the room or out of it.</summary>
        public void Shape(in Voice voice, float cutoffHz, bool inRoom)
        {
            if (voice.Pool is VoicePool p) p.Shape(voice, Math.Min(cutoffHz, cutoff), inRoom && Reverb != null ? Reverb.Slot : 0);
        }

        /// <summary>Whether a clip of this name was loaded.</summary>
        public bool Has(string name) => clips.ContainsKey(name);

        /// <summary>Ends the play at once and frees its source.</summary>
        public void Stop(in Voice voice)
        {
            if (voice.Pool is VoicePool p) p.Stop(voice);
        }

        public void Dispose()
        {
            pool.Dispose();
            foreach (var clip in clips.Values) clip.Dispose();
            clips.Clear();
            AudioDevice.DeleteFilter(filter);
            filter = 0;
        }
    }
}
