using System;
using Brutal.OpenAlApi;
using CodexEngine.Framework.Audio;

namespace CodexEngine.Audio
{
    /// <summary>The sound device as a whole.</summary>
    public static class AudioOutput
    {
        static bool paused;

        /// <summary>
        /// Every sound held where it is, and going on from there: the device stops mixing. For a pause of the whole
        /// game; one bus is paused by <see cref="AudioBus.Paused"/>. Stays off without a device, or with one that cannot.
        /// </summary>
        public static bool Paused
        {
            get => paused;
            set
            {
                if (value == paused || !AudioDevice.CanPause) return;
                AudioDevice.Pause(value);
                paused = value;
            }
        }

        /// <summary>Whether there is a device; opens it.</summary>
        public static bool IsThere
        {
            get
            {
                try { AudioDevice.Ensure(); return true; }
                catch (Microsoft.Xna.Framework.Audio.NoAudioHardwareException) { return false; }
            }
        }
    }

    /// <summary>How a room answers: what <see cref="AudioReverb"/> is given. All of it blends from one room to another.</summary>
    public struct ReverbSettings
    {
        /// <summary>How loud the room is beside the sound itself; 0: no room.</summary>
        public float Wet;
        /// <summary>Seconds until the echo has died away, and how much sooner the highs do (a share).</summary>
        public float Decay, DecayHighs;
        /// <summary>What the walls leave of the highs.</summary>
        public float Highs;
        /// <summary>0 separate echoes to 1 an even tail; 0 a hollow pipe to 1 a wide room.</summary>
        public float Diffusion, Density;
        /// <summary>The first echoes and the tail behind them: how loud, and after how many seconds.</summary>
        public float EarlyGain, EarlyDelay, LateGain, LateDelay;

        /// <summary>Part of the way from one to another. From or to no room it only grows quiet, and keeps the other's sound.</summary>
        public static ReverbSettings Lerp(in ReverbSettings a, in ReverbSettings b, float t)
        {
            if (t <= 0) return a;
            if (t >= 1) return b;
            if (a.Wet <= 0) return b with { Wet = b.Wet * t };
            if (b.Wet <= 0) return a with { Wet = a.Wet * (1 - t) };
            float L(float x, float y) => x + (y - x) * t;
            return new ReverbSettings
            {
                Wet = L(a.Wet, b.Wet), Decay = L(a.Decay, b.Decay), DecayHighs = L(a.DecayHighs, b.DecayHighs), Highs = L(a.Highs, b.Highs), Diffusion = L(a.Diffusion, b.Diffusion),
                Density = L(a.Density, b.Density), EarlyGain = L(a.EarlyGain, b.EarlyGain), EarlyDelay = L(a.EarlyDelay, b.EarlyDelay), LateGain = L(a.LateGain, b.LateGain),
                LateDelay = L(a.LateDelay, b.LateDelay)
            };
        }
    }

    /// <summary>
    /// The room the listener is in, on the sound device (OpenAL's EFX reverb). Banks given it (<see cref="OneShotBank.Reverb"/>,
    /// <see cref="LoopBank.Reverb"/>) sound in it. Without EFX it does nothing.
    /// </summary>
    public sealed class AudioReverb : IDisposable
    {
        internal uint Slot;
        uint effect;
        ReverbSettings now;
        bool set;

        /// <summary>Whether the device can.</summary>
        public bool Works => Slot != 0;

        public AudioReverb()
        {
            AudioDevice.Ensure();
            AudioDevice.MakeReverb(out Slot, out effect);
        }

        /// <summary>Makes the room this one. Costs nothing while it stays the same.</summary>
        public void Set(in ReverbSettings to)
        {
            if (Slot == 0 || set && Near(in to, in now)) return;
            now = to; set = true;
            AudioDevice.SetReverb(Slot, effect, in to);
        }

        static bool Near(in ReverbSettings a, in ReverbSettings b) =>
            Same(a.Wet, b.Wet) && Same(a.Decay, b.Decay) && Same(a.DecayHighs, b.DecayHighs) && Same(a.Highs, b.Highs) && Same(a.Diffusion, b.Diffusion) && Same(a.Density, b.Density)
            && Same(a.EarlyGain, b.EarlyGain) && Same(a.EarlyDelay, b.EarlyDelay) && Same(a.LateGain, b.LateGain) && Same(a.LateDelay, b.LateDelay);
        static bool Same(float a, float b) => MathF.Abs(a - b) < .002f;

        /// <summary>Dispose the banks that have it first.</summary>
        public void Dispose() { AudioDevice.DeleteReverb(Slot, effect); Slot = 0; }
    }
}
