using System;
using Brutal.OpenAlApi;
using Microsoft.Xna.Framework.Audio;
using static Brutal.OpenAlApi.Al.Constants;

namespace CodexEngine.Framework.Audio;

/// <summary>
/// The OpenAL device and context every sound plays on (OpenAL Soft through Brutal.OpenAl), opened on first use. Sounds
/// are 2D: sources sit relative to the listener with no distance attenuation, and pan places a mono source around it.
/// </summary>
internal static unsafe class AudioDevice
{
    static readonly object sync = new();
    static Device device;
    static Context context;
    static bool failed;
    static float masterVolume = 1f;

    /// <summary>AL_STOP_SOURCES_ON_DISCONNECT_SOFT, which the bindings do not name.</summary>
    const int StopSourcesOnDisconnect = 0x19AB;

    public const int MonoMsAdpcm = 0x1302, StereoMsAdpcm = 0x1303, UnpackBlockAlignment = 0x200C;

    public static bool HasEfx { get; private set; }
    public static bool HasStereoAngles { get; private set; }
    public static bool HasLoopPoints { get; private set; }

    /// <summary>Opens the device the first time; throws <see cref="NoAudioHardwareException"/> when there is none.</summary>
    public static void Ensure()
    {
        if (context != null) return;
        lock (sync)
        {
            if (context != null) return;
            if (failed) throw new NoAudioHardwareException();
            try
            {
                device = Alc.OpenDevice();
                context = device.CreateContext();
                context.MakeCurrent();
            }
            catch (Exception)
            {
                failed = true;
                context?.Dispose();
                device?.Dispose();
                context = null;
                device = null;
                throw new NoAudioHardwareException();
            }
            Al.PInvoke.DistanceModel(AL_NONE);
            HasEfx = device.IsExtensionPresent("ALC_EXT_EFX");
            HasStereoAngles = IsPresent("AL_EXT_STEREO_ANGLES");
            HasLoopPoints = IsPresent("AL_SOFT_loop_points");
            Al.PInvoke.Listenerf(AL_GAIN, masterVolume);
            // (what plays when its output is taken away goes on at the next one, rather than being stopped)
            if (IsPresent("AL_SOFTX_hold_on_disconnect")) Al.PInvoke.Disable(StopSourcesOnDisconnect);
            AudioFollower.Start(device);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
        }
    }

    static bool IsPresent(string name)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = bytes) return Al.PInvoke.IsExtensionPresent(p);
    }

    public static float MasterVolume
    {
        get => masterVolume;
        set
        {
            masterVolume = value;
            if (context != null) Al.PInvoke.Listenerf(AL_GAIN, value);
        }
    }

    public static uint GenSource()
    {
        Ensure();
        uint source;
        Al.PInvoke.GenSources(1, &source);
        Al.PInvoke.Sourcei(source, AL_SOURCE_RELATIVE, AL_TRUE);
        Al.PInvoke.Sourcef(source, AL_ROLLOFF_FACTOR, 0f);
        return source;
    }

    public static void DeleteSource(uint source)
    {
        if (context == null || source == 0) return;
        Al.PInvoke.SourceStop(source);
        Al.PInvoke.Sourcei(source, AL_BUFFER, 0);
        Al.PInvoke.DeleteSources(1, &source);
    }

    public static void DeleteBuffers(uint* buffers, int count) { if (context != null) Al.PInvoke.DeleteBuffers(count, buffers); }

    public static bool IsPlaying(uint source)
    {
        int state;
        Al.PInvoke.GetSourcei(source, AL_SOURCE_STATE, &state);
        return state == AL_PLAYING;
    }

    public static int State(uint source)
    {
        int state;
        Al.PInvoke.GetSourcei(source, AL_SOURCE_STATE, &state);
        return state;
    }

    /// <summary>Places a source for a pan of -1 (left) to 1 (right): mono around the listener, stereo by its speaker angles.</summary>
    public static void SetPan(uint source, int channels, float pan)
    {
        pan = Math.Clamp(pan, -1f, 1f);
        if (channels == 1)
        {
            Al.PInvoke.Source3f(source, AL_POSITION, pan, 0f, -MathF.Sqrt(1f - pan * pan));
        }
        else if (HasStereoAngles)
        {
            // OpenAL's angles turn counterclockwise (to the left); the default pair is ±30°.
            float shift = -pan * MathF.PI / 3f;
            var angles = stackalloc float[2];
            angles[0] = Math.Clamp(MathF.PI / 6f + shift, -MathF.PI / 2f, MathF.PI / 2f);
            angles[1] = Math.Clamp(-MathF.PI / 6f + shift, -MathF.PI / 2f, MathF.PI / 2f);
            Al.PInvoke.Sourcefv(source, AL_STEREO_ANGLES, angles);
        }
    }

    /// <summary>A low-pass filter object for <paramref name="cutoffHz"/>, or 0 for none (no EFX, or a cutoff high enough to pass all).</summary>
    public static void SetLowPass(uint source, ref uint filter, float cutoffHz, float sampleRate)
    {
        if (!HasEfx) return;
        if (cutoffHz >= sampleRate / 6f)
        {
            Al.PInvoke.Sourcei(source, AL_DIRECT_FILTER, 0);
            return;
        }
        if (filter == 0)
        {
            uint f;
            Al.PInvoke.GenFilters(1, &f);
            Al.PInvoke.Filteri(f, AL_FILTER_TYPE, AL_FILTER_LOWPASS);
            filter = f;
        }
        // OpenAL Soft's low-pass shelf sits at 5 kHz: scale its high-frequency gain by how far below that the cutoff is.
        Al.PInvoke.Filterf(filter, AL_LOWPASS_GAIN, 1f);
        Al.PInvoke.Filterf(filter, AL_LOWPASS_GAINHF, Math.Clamp(cutoffHz / 5000f, 0.01f, 1f));
        Al.PInvoke.Sourcei(source, AL_DIRECT_FILTER, (int) filter);
    }

    static uint shaper;

    /// <summary>
    /// What a source passes on: its highs up to <paramref name="cutoffHz"/>, to the listener and to the reverb slot
    /// <paramref name="slot"/> (0: none). The source keeps a copy, so one filter serves them all.
    /// </summary>
    public static void Shape(uint source, float cutoffHz, uint slot)
    {
        if (!HasEfx) return;
        int filter = 0;
        if (cutoffHz < 20000f)
        {
            if (shaper == 0)
            {
                uint f;
                Al.PInvoke.GenFilters(1, &f);
                Al.PInvoke.Filteri(f, AL_FILTER_TYPE, AL_FILTER_LOWPASS);
                shaper = f;
            }
            Al.PInvoke.Filterf(shaper, AL_LOWPASS_GAIN, 1f);
            Al.PInvoke.Filterf(shaper, AL_LOWPASS_GAINHF, Math.Clamp(cutoffHz / 5000f, 0.01f, 1f));
            filter = (int) shaper;
        }
        Al.PInvoke.Sourcei(source, AL_DIRECT_FILTER, filter);
        Al.PInvoke.Source3i(source, AL_AUXILIARY_SEND_FILTER, (int) slot, 0, filter);
    }

    public static void MakeReverb(out uint slot, out uint effect)
    {
        slot = effect = 0;
        if (!HasEfx) return;
        uint s = 0, e = 0;
        Al.PInvoke.GetError();
        Al.PInvoke.GenAuxiliaryEffectSlots(1, &s);
        Al.PInvoke.GenEffects(1, &e);
        if (Al.PInvoke.GetError() != 0 || s == 0 || e == 0) return;
        Al.PInvoke.Effecti(e, AL_EFFECT_TYPE, AL_EFFECT_EAXREVERB);
        // (a device without the fuller kind has none of its parameters either: no reverb then)
        if (Al.PInvoke.GetError() != 0) { DeleteReverb(s, e); return; }
        slot = s; effect = e;
    }

    public static void SetReverb(uint slot, uint effect, in CodexEngine.Audio.ReverbSettings to)
    {
        Al.PInvoke.AuxiliaryEffectSlotf(slot, AL_EFFECTSLOT_GAIN, Math.Clamp(to.Wet, 0f, 1f));
        if (to.Wet <= 0f) return;
        Al.PInvoke.Effectf(effect, AL_EAXREVERB_GAIN, 1f);
        Al.PInvoke.Effectf(effect, AL_EAXREVERB_GAINHF, Math.Clamp(to.Highs, 0f, 1f));
        Al.PInvoke.Effectf(effect, AL_EAXREVERB_DENSITY, Math.Clamp(to.Density, 0f, 1f));
        Al.PInvoke.Effectf(effect, AL_EAXREVERB_DIFFUSION, Math.Clamp(to.Diffusion, 0f, 1f));
        Al.PInvoke.Effectf(effect, AL_EAXREVERB_DECAY_TIME, Math.Clamp(to.Decay, 0.1f, 20f));
        Al.PInvoke.Effectf(effect, AL_EAXREVERB_DECAY_HFRATIO, Math.Clamp(to.DecayHighs, 0.1f, 2f));
        Al.PInvoke.Effectf(effect, AL_EAXREVERB_REFLECTIONS_GAIN, Math.Clamp(to.EarlyGain, 0f, 3.16f));
        Al.PInvoke.Effectf(effect, AL_EAXREVERB_REFLECTIONS_DELAY, Math.Clamp(to.EarlyDelay, 0f, 0.3f));
        Al.PInvoke.Effectf(effect, AL_EAXREVERB_LATE_REVERB_GAIN, Math.Clamp(to.LateGain, 0f, 10f));
        Al.PInvoke.Effectf(effect, AL_EAXREVERB_LATE_REVERB_DELAY, Math.Clamp(to.LateDelay, 0f, 0.1f));
        // (the slot copies the effect when it is given it)
        Al.PInvoke.AuxiliaryEffectSloti(slot, AL_EFFECTSLOT_EFFECT, (int) effect);
    }

    public static void DeleteReverb(uint slot, uint effect)
    {
        if (context == null) return;
        if (slot != 0) Al.PInvoke.DeleteAuxiliaryEffectSlots(1, &slot);
        if (effect != 0) Al.PInvoke.DeleteEffects(1, &effect);
    }

    /// <summary>A device is open and can hold its whole mix (ALC_SOFT_pause_device).</summary>
    public static bool CanPause => context != null && device.IsExtensionPresent("ALC_SOFT_pause_device");

    static volatile bool held;

    /// <summary>The output is still there.</summary>
    public static bool Connected { get { lock (sync) return context == null || device.Connected; } }

    /// <summary>Moves the device, with all that is on it, to the output the system plays to now. False: it cannot be opened, or not yet.</summary>
    public static bool Reopen()
    {
        lock (sync)
        {
            if (context == null || !Alc.PInvoke.ReopenDeviceSOFT(device.Handle, null, null)) return false;
            // (a lost device does not go on when it is told to)
            if (!held && device.IsExtensionPresent("ALC_SOFT_pause_device")) Alc.PInvoke.DeviceResumeSOFT(device.Handle);
            return true;
        }
    }

    public static void Pause(bool hold)
    {
        held = hold;
        var open = Alc.PInvoke.GetContextsDevice(Alc.PInvoke.GetCurrentContext());
        if (hold) Alc.PInvoke.DevicePauseSOFT(open); else Alc.PInvoke.DeviceResumeSOFT(open);
    }

    public static void DeleteFilter(uint filter)
    {
        if (filter != 0 && context != null) Al.PInvoke.DeleteFilters(1, &filter);
    }

    /// <summary>The device is about to go: threads that use it stop.</summary>
    public static event Action Closing;

    static void Shutdown()
    {
        Closing?.Invoke();
        AudioFollower.Stop();
        lock (sync)
        {
            if (context == null) return;
            Context.MakeCurrent(null);
            context.Dispose();
            device.Dispose();
            context = null;
            device = null;
        }
    }
}
