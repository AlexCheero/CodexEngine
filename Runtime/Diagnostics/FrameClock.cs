using System.Runtime.InteropServices;

namespace CodexEngine.Diagnostics;

/// <summary>
/// The time each frame feeds the simulation and the camera on a vsynced display. Frames reach the screen a whole
/// number of refresh periods apart, but the time measured between two updates wanders a millisecond or two round that
/// (the wait for the display is not where the clock is read) and swings by half a period round a dropped frame. Fed
/// raw, that wander moves the whole scene unevenly: at 200 km/h a 1.5 ms error is 9 cm a frame, a visible judder.
/// So while the measured times do sit at multiples of the period, each frame is given the whole number of periods
/// that keeps the fed total next to the wall clock (the error is carried, never dropped). The period is the display
/// mode's (Windows) or, failing that, learned from the frames, and then tuned by them (60 Hz may be 59.94). Without
/// that cadence (vsync forced off, a variable refresh display) the measured time is passed through.
/// </summary>
public sealed class FrameClock
{
    readonly double hint;
    readonly double[] recent = new double[60];
    readonly double[] sorted = new double[60];
    double period, carried, spread = .5, cleanTime;
    int settled, count, unlocked, clean, block = 60;
    /// <summary>True while frames are being snapped to the display's period.</summary>
    public bool Locked { get; private set; }
    public double Period => period;

    /// <param name="refreshRate">The display mode's refresh rate, 0 if unknown (then it is learned from the frames).</param>
    public FrameClock(double refreshRate = 0)
    {
        hint = refreshRate is > 20 and < 1000 ? 1 / refreshRate : 0;
        period = hint > 0 ? hint : 1 / 60.0;
    }

    /// <summary>The time to feed for a frame measured as <paramref name="raw"/> seconds.</summary>
    public double Step(double raw)
    {
        if (raw <= 0) return 0;
        // A stall (loading, a dragged window) is not part of any cadence: fed as it is.
        if (raw > .25) { carried = 0; return raw; }
        recent[count++ % recent.Length] = raw;
        if (!Locked)
        {
            // No period known (or the one given does not fit after three seconds, say the window is on another
            // display): the short end of the last second's frame times, which is one period unless every frame is late.
            unlocked++;
            if ((hint <= 0 || unlocked > 180) && count >= recent.Length && count % 15 == 0)
            {
                Array.Copy(recent, sorted, recent.Length); Array.Sort(sorted);
                period = sorted[recent.Length * 2 / 5];
            }
            else if (hint > 0 && unlocked <= 180) period = hint;
        }
        double periods = raw / period;
        int whole = (int)Math.Round(periods);
        double off = whole == 0 ? .5 : periods - whole;
        // How far the measured times sit from whole periods lately (mean square, in periods). Vsynced frames wander by
        // a tenth of a period (.003) and a frame next to a dropped one by up to half; times with no cadence give 1/12.
        // A second of frames under .04 turns the snapping on, over .06 turns it off.
        spread += (off * off - spread) * .05;
        settled = spread < (Locked ? .06 : .04) ? Math.Min(settled + 1, 60) : 0;
        if (settled < 60) { Locked = false; carried = 0; clean = 0; cleanTime = 0; block = 60; return raw; }
        if (!Locked) { Locked = true; unlocked = 0; }
        // Tune the period: the mean of a block of frames that took one period (their wander cancels from frame to
        // frame, so a block of 240 is right to a tenth of a percent). A short first block, for a period only guessed.
        if (whole == 1 && Math.Abs(off) < .25)
        {
            cleanTime += raw;
            if (++clean >= block) { period = cleanTime / clean; clean = 0; cleanTime = 0; block = 240; }
        }
        int fed = Math.Max(1, (int)Math.Round((raw + carried) / period));
        double time = fed * period;
        carried += raw - time;
        // Well off the wall clock (a stall's worth of time the frames never showed): let it go rather than replay it.
        // If the cadence itself is gone, the spread above turns the snapping off.
        if (Math.Abs(carried) > period * 1.5) carried = 0;
        return time;
    }

    /// <summary>The refresh rate of the primary display's mode, 0 if it cannot be read.</summary>
    public static double DisplayRefreshRate()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        try
        {
            var mode = new DevMode { Size = (short)Marshal.SizeOf<DevMode>() };
            return EnumDisplaySettingsW(null, -1, ref mode) && mode.DisplayFrequency > 1 ? mode.DisplayFrequency : 0;
        }
        catch { return 0; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettingsW(string device, int mode, ref DevMode data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, PositionX, PositionY, Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels;
        public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency, IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }
}
