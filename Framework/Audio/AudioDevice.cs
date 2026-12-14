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

    public static void DeleteFilter(uint filter)
    {
        if (filter != 0 && context != null) Al.PInvoke.DeleteFilters(1, &filter);
    }

    static void Shutdown()
    {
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
