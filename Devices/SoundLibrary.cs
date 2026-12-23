using CodexECS;
using CodexEngine.Audio;
using CodexEngine.Runtime.Entities;
using CodexEngine.Sound;

namespace CodexEngine.Devices;

/// <summary>
/// The clips of a game and the voices they play on, for <see cref="SoundSystem"/>: the engine's banks and budgets under one
/// mixer. A service. A clip is loaded at its first use, or before it with <see cref="Preload"/>. A game that plays more sounds
/// itself uses the same <see cref="Budget"/>, so that all share the voices.
/// </summary>
public sealed class SoundLibrary : IDisposable
{
    readonly string directory;
    readonly int loopVoices;
    readonly Dictionary<Symbol, int> loops = new();
    readonly Dictionary<Symbol, string> shots = new();
    readonly SoundCategory[] categories;

    public AudioMixer Mixer { get; }
    public OneShotBank Shots { get; }
    public LoopBank LoopClips { get; }
    public LoopBudget Loops { get; }
    public SoundBudget Budget { get; }
    /// <summary>The room everything is heard in, but what is on a bus without <see cref="AudioBus.Reverb"/>.</summary>
    public AudioReverb Reverb { get; }

    /// <param name="directory">Where the clips are.</param>
    /// <param name="voices">Short sounds that may play at once.</param>
    /// <param name="loopVoices">How many of the same loop may be heard at once.</param>
    /// <exception cref="Microsoft.Xna.Framework.Audio.NoAudioHardwareException">There is no sound device: ask <see cref="AudioOutput.IsThere"/> first.</exception>
    public SoundLibrary(string directory, AudioMixer mixer, int voices = 24, int loopVoices = 4)
    {
        this.directory = directory; this.loopVoices = loopVoices;
        Mixer = mixer;
        Reverb = new AudioReverb();
        Shots = new OneShotBank(directory, voices) { Reverb = Reverb };
        LoopClips = new LoopBank { Reverb = Reverb, MaxSpeed = 2 };
        Loops = new LoopBudget(LoopClips, 0);
        Budget = new SoundBudget { MaxActive = voices };
        // (each source has a far distance of its own, so the budget's is out of the way)
        categories = new SoundCategory[mixer.Buses.Count];
        for (int i = 0; i < categories.Length; i++) categories[i] = new SoundCategory(mixer.Buses[i].Name, voices, 1e6f, 0, 0, 128, 1) { Bus = mixer.Buses[i] };
    }

    /// <summary>The budget's category for a bus: every one may have all the voices.</summary>
    public SoundCategory CategoryOf(Symbol bus)
    {
        if (!bus.IsEmpty)
        {
            string name = bus.ToString();
            foreach (var c in categories) if (c.Name == name) return c;
        }
        return categories[0];
    }

    /// <summary>Loads a clip now rather than when it first sounds. False when it cannot be read.</summary>
    public bool Preload(Symbol clip, bool loop) => loop ? LoopOf(clip) >= 0 : ShotOf(clip) != null;

    internal int LoopOf(Symbol clip)
    {
        if (loops.TryGetValue(clip, out int index)) return index;
        index = -1;
        try { index = LoopClips.Load(Path.Combine(directory, clip.ToString()), loopVoices); Loops.Grow(LoopClips.Count); }
        catch (Exception e) { Unread(clip, e); }
        return loops[clip] = index;
    }

    internal string ShotOf(Symbol clip)
    {
        if (shots.TryGetValue(clip, out string name)) return name;
        name = clip.ToString();
        try { Shots.Load(name); }
        catch (Exception e) { Unread(clip, e); name = null; }
        return shots[clip] = name;
    }

    // (once for each clip: a missing sound is not the end of a game)
    static void Unread(Symbol clip, Exception e) => Console.Error.WriteLine($"The sound {clip} cannot be read: {e.Message}");

    public void Dispose()
    {
        Budget.Clear(); Loops.Clear();
        Shots.Dispose(); LoopClips.Dispose(); Reverb.Dispose();
    }

    /// <summary>The rooms' numbers. A bigger room is longer and later, a harder one brighter.</summary>
    public static ReverbSettings SettingsOf(ReverbPreset preset) => preset switch
    {
        ReverbPreset.Bathroom => new() { Wet = .55f, Decay = 1.5f, DecayHighs = .54f, Highs = .25f, Diffusion = 1, Density = .15f, EarlyGain = .65f, EarlyDelay = .007f, LateGain = 3.27f, LateDelay = .011f },
        ReverbPreset.Hall => new() { Wet = .4f, Decay = 3.9f, DecayHighs = .59f, Highs = .56f, Diffusion = 1, Density = 1, EarlyGain = .24f, EarlyDelay = .02f, LateGain = .99f, LateDelay = .029f },
        ReverbPreset.Cathedral => new() { Wet = .5f, Decay = 7.2f, DecayHighs = .6f, Highs = .45f, Diffusion = 1, Density = 1, EarlyGain = .15f, EarlyDelay = .045f, LateGain = .9f, LateDelay = .07f },
        ReverbPreset.Cave => new() { Wet = .5f, Decay = 2.9f, DecayHighs = 1.3f, Highs = 1, Diffusion = 1, Density = 1, EarlyGain = .5f, EarlyDelay = .015f, LateGain = .7f, LateDelay = .022f },
        ReverbPreset.Tunnel => new() { Wet = .5f, Decay = 2.7f, DecayHighs = .8f, Highs = .7f, Diffusion = .8f, Density = .4f, EarlyGain = .7f, EarlyDelay = .01f, LateGain = 1.2f, LateDelay = .025f },
        ReverbPreset.Street => new() { Wet = .25f, Decay = 1.5f, DecayHighs = .85f, Highs = .7f, Diffusion = .5f, Density = 1, EarlyGain = .25f, EarlyDelay = .04f, LateGain = .4f, LateDelay = .06f },
        ReverbPreset.Forest => new() { Wet = .15f, Decay = 1.5f, DecayHighs = .54f, Highs = .25f, Diffusion = .3f, Density = 1, EarlyGain = .1f, EarlyDelay = .16f, LateGain = .55f, LateDelay = .088f },
        ReverbPreset.Underwater => new() { Wet = .7f, Decay = 1.5f, DecayHighs = .1f, Highs = .05f, Diffusion = 1, Density = .36f, EarlyGain = .6f, EarlyDelay = .007f, LateGain = 3, LateDelay = .011f },
        ReverbPreset.Metal => new() { Wet = .5f, Decay = 2.2f, DecayHighs = 1.5f, Highs = .9f, Diffusion = .8f, Density = .25f, EarlyGain = .8f, EarlyDelay = .005f, LateGain = 1.4f, LateDelay = .009f },
        _ => new() { Wet = .3f, Decay = .5f, DecayHighs = .83f, Highs = .6f, Diffusion = 1, Density = .43f, EarlyGain = .4f, EarlyDelay = .003f, LateGain = .8f, LateDelay = .005f }
    };
}
