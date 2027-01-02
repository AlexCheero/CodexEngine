using System;
using System.Threading;
using Brutal.OpenAlApi;

namespace CodexEngine.Framework.Audio;

/// <summary>
/// Keeps the sound on the output the system plays to: headphones that are connected or taken off while the game runs, or another default chosen in
/// the system's settings. OpenAL stays on the output it was opened on, so a thread reopens the device on the new one. Contexts, sources and
/// buffers stay, and what plays goes on.
/// </summary>
internal static class AudioFollower
{
    /// <summary>The system tells of one change several times, and a Bluetooth output is there a little after it is the default.</summary>
    const int Settle = 300;
    /// <summary>How often a lost output is looked for, which no event tells of on some systems (ms).</summary>
    const int Look = 1000;
    /// <summary>A change is tried this often before the output that still plays is left as it is.</summary>
    const int Tries = 5;

    static readonly AutoResetEvent changed = new(false);
    // (held here, since OpenAL calls it from a thread of its own)
    static readonly AlcEventCallback told = Told;
    static volatile bool ended;

    /// <summary>How often the sound has moved.</summary>
    public static int Moves;

    public static void Start(Device device)
    {
        if (!device.IsExtensionPresent("ALC_SOFT_reopen_device")) return;
        if (Alc.IsExtensionPresent("ALC_SOFT_system_events") && Alc.IsEventSupported(AlcEventType.DefaultDeviceChanged, AlcDeviceType.Playback))
        {
            Alc.SetEventCallback(told);
            Alc.EventControl([AlcEventType.DefaultDeviceChanged], true);
        }
        new Thread(Run) { IsBackground = true, Name = "Audio output" }.Start();
    }

    /// <summary>Before the device is closed. A move under way is waited for by the lock of <see cref="AudioDevice"/>.</summary>
    public static void Stop() { ended = true; changed.Set(); }

    /// <summary>As when the system's default is another.</summary>
    internal static void Changed() => changed.Set();

    // (on OpenAL's own thread, where its functions may not be called)
    static void Told(AlcEventType type, AlcDeviceType kind, AlcDevice device, ReadOnlySpan<byte> message)
    {
        if (type == AlcEventType.DefaultDeviceChanged && kind == AlcDeviceType.Playback) changed.Set();
    }

    static void Run()
    {
        int left = 0;
        while (!ended)
        {
            if (changed.WaitOne(Look)) { left = Tries; while (!ended && changed.WaitOne(Settle)) { } }
            if (ended) return;
            // (an output that is gone is looked for until there is one again)
            if (left == 0 && AudioDevice.Connected) continue;
            if (AudioDevice.Reopen()) { left = 0; Interlocked.Increment(ref Moves); }
            else if (left > 0) left--;
        }
    }
}
