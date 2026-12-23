namespace CodexEngine.DevLink;

/// <summary>
/// How the simulation runs: paused, by single ticks, slower or faster. A service (or a field) a game's loop asks how many ticks are due;
/// a pause menu, a console command and the editor's buttons set the same one. Steps are whole ticks of the game's own length, so a
/// stepped run and a free one give the same results; <see cref="Scale"/> changes how often ticks come, never how long one is.
/// </summary>
public sealed class PlayControl
{
    public const float MostScale = 20;

    double carried;
    int steps;
    float scale = 1;

    public bool Paused { get; private set; }
    /// <summary>How fast game time runs: 1 is real time, .1 slow motion. 0 to <see cref="MostScale"/>.</summary>
    public float Scale { get => scale; set => scale = float.IsFinite(value) ? Math.Clamp(value, 0, MostScale) : 1; }
    /// <summary>Ticks <see cref="Due"/> has given out.</summary>
    public long Ticks { get; private set; }
    /// <summary>Single ticks asked for and not given out yet.</summary>
    public int Steps => steps;
    /// <summary>The editor asked the game to end: the loop closes as it does when its window is closed.</summary>
    public bool Quit;
    /// <summary>How far the time stands past the last tick, 0 to 1: for a picture between two ticks.</summary>
    public float Alpha { get; private set; }

    public void Pause() => Paused = true;
    /// <summary>Goes on; steps still asked for are dropped.</summary>
    public void Play() { Paused = false; steps = 0; }
    /// <summary>Pauses, and lets this many ticks run.</summary>
    public void Step(int ticks = 1)
    {
        Paused = true;
        steps = Math.Clamp(steps + Math.Max(0, ticks), 0, 1_000_000);
    }

    /// <summary>
    /// The stock loop: how many ticks to run this frame. Paused, only the steps asked for. The time of more than <paramref name="most"/>
    /// ticks a frame (at scale 1) is dropped, so a stall does not have to be caught up with.
    /// </summary>
    /// <param name="seconds">The frame's length.</param>
    /// <param name="tick">A tick's length (seconds).</param>
    public int Due(double seconds, double tick, int most = 8)
    {
        int due;
        if (Paused)
        {
            due = Math.Min(steps, most);
            steps -= due;
        }
        else
        {
            carried += Math.Max(0, seconds) * scale;
            due = (int)Math.Min(carried / tick, int.MaxValue);
            most *= Math.Max(1, (int)MathF.Ceiling(scale));
            if (due > most) { due = most; carried = 0; }
            else carried -= due * tick;
            Alpha = (float)Math.Clamp(carried / tick, 0, 1);
        }
        Ticks += due;
        return due;
    }

    /// <summary>For a game with a loop of its own (a network clock): the frame's length in game time, 0 while paused. It then asks <see cref="TakeStep"/> too.</summary>
    public double Time(double seconds) => Paused ? 0 : seconds * scale;

    /// <summary>For the same: true while a single tick is asked for, which is then to be run.</summary>
    public bool TakeStep()
    {
        if (!Paused || steps == 0) return false;
        steps--;
        Ticks++;
        return true;
    }
}
