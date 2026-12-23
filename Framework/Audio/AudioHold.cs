using System;
using Brutal.OpenAlApi;

namespace CodexEngine.Audio;

/// <summary>
/// Holds every sound where it is while a game is paused, and lets it go on from there: the OpenAL device stops mixing
/// (ALC_SOFT_pause_device), so each source keeps its place, its loops and its gain. A menu's sounds are held too: for a pause that keeps some voices going, pause the others one by one.
/// </summary>
public static class AudioHold
{
    public static bool Held { get; private set; }

    /// <summary>Holds or releases the sound device; false when it cannot (no device open, or a driver without the extension).</summary>
    public static bool Set(bool hold)
    {
        if (hold == Held) return true;
        try
        {
            var context = Alc.PInvoke.GetCurrentContext();
            if (context.Equals(AlcContext.Null)) return false;
            var device = Alc.PInvoke.GetContextsDevice(context);
            if (hold) Alc.PInvoke.DevicePauseSOFT(device); else Alc.PInvoke.DeviceResumeSOFT(device);
            Held = hold;
            return true;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("The sound device cannot be paused: " + e.Message);
            return false;
        }
    }
}
