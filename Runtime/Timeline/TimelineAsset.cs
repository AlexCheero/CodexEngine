using CodexEngine.Runtime.Entities;
using Quaternion = System.Numerics.Quaternion;
using Vector4 = System.Numerics.Vector4;

namespace CodexEngine.Timelines;

/// <summary>How a value goes from one key to the next.</summary>
public enum Easing : byte
{
    Linear,
    /// <summary>The key's value holds until the next key.</summary>
    Step,
    /// <summary>Slow at both ends.</summary>
    Smooth,
    /// <summary>Slow at the key, fast at the next.</summary>
    In,
    /// <summary>Fast at the key, slow at the next.</summary>
    Out,
    /// <summary>A curve through the keys before and after too, for a path without corners. Turns are blended as with Linear.</summary>
    Spline,
    /// <summary>The key's own cubic Bezier from (0, 0) to (1, 1), its two handles in <see cref="TimelineKey.Curve"/>.</summary>
    Curve,
}

public static class Easings
{
    /// <summary>How far on the way (0..1) at a share of the time (0..1). Spline is Linear here: its shape comes from the neighbours.</summary>
    public static float Apply(Easing easing, float t, in Vector4 curve = default)
    {
        switch (easing)
        {
            case Easing.Step: return t >= 1 ? 1 : 0;
            case Easing.Smooth: return t * t * (3 - 2 * t);
            case Easing.In: return t * t * t;
            case Easing.Out: { float back = 1 - t; return 1 - back * back * back; }
            case Easing.Curve: return Bezier(t, in curve);
            default: return t;
        }
    }

    static float Bezier(float x, in Vector4 c)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        // (halved a fixed number of times: the same steps on every machine)
        float x1 = Math.Clamp(c.X, 0, 1), x2 = Math.Clamp(c.Z, 0, 1), low = 0, high = 1, s = x;
        for (int i = 0; i < 20; i++)
        {
            if (At(s, x1, x2) < x) low = s; else high = s;
            s = (low + high) / 2;
        }
        return At(s, c.Y, c.W);

        static float At(float s, float a, float b) { float r = 1 - s; return 3 * r * r * s * a + 3 * r * s * s * b + s * s * s; }
    }
}

/// <summary>A value at a time (seconds), and how it goes on to the next key's.</summary>
public struct TimelineKey
{
    public float At;
    public Easing Easing;
    /// <summary>For <see cref="Easing.Curve"/>: the handles x1, y1, x2, y2.</summary>
    public Vector4 Curve;
    public Vector4 Value;
    /// <summary>An enum's value or a symbol, by name; null for numbers.</summary>
    public string Text;
    /// <summary>How many numbers <see cref="Value"/> has, as it is written in the file; 0: it is true or false (X is not 0 or 0).</summary>
    public byte Numbers;
    /// <summary><see cref="Text"/> as the field holds it, worked out when the asset is bound.</summary>
    internal long Whole;

    public static TimelineKey Of(float at, float value, Easing easing = Easing.Linear) => new() { At = at, Value = new(value, 0, 0, 0), Numbers = 1, Easing = easing };
    public static TimelineKey Of(float at, bool value) => new() { At = at, Value = new(value ? 1 : 0, 0, 0, 0) };
    /// <summary>An enum's value by name, or a symbol.</summary>
    public static TimelineKey Of(float at, string name) => new() { At = at, Text = name };
    public static TimelineKey Of(float at, System.Numerics.Vector3 value, Easing easing = Easing.Linear) => new() { At = at, Value = new(value, 0), Numbers = 3, Easing = easing };
    public static TimelineKey Of(float at, Quaternion turn, Easing easing = Easing.Linear) => new() { At = at, Value = new(turn.X, turn.Y, turn.Z, turn.W), Numbers = 4, Easing = easing };
}

/// <summary>A stretch of a track (seconds), or with no <see cref="Length"/> a moment.</summary>
public sealed class TimelineClip
{
    public float At, Length;
    /// <summary>What plays: an animation, a sound, a signal, a subtitle's text key, or the camera's target for a shot (empty: the game's own camera).</summary>
    public string Name = "";
    /// <summary>A subtitle's speaker, a text key.</summary>
    public string Speaker = "";
    /// <summary>Animation: where in it the clip begins (seconds), its pace, and whether it goes round.</summary>
    public float Offset, Speed = 1;
    public bool Loop;
    /// <summary>Animation, sound: seconds to come in and go out. Shot: BlendIn is how long it takes from the shot before; 0 cuts.</summary>
    public float BlendIn, BlendOut;
    public Easing Easing = Easing.Smooth;
    /// <summary>A signal's number, a sound's volume, an animation's most weight.</summary>
    public float Value = 1;

    public float End => At + Length;
    public bool Covers(double time) => time >= At && time < End;
    public TimelineClip Copy() => (TimelineClip)MemberwiseClone();

    internal Symbol NameSymbol, SpeakerSymbol;
}

public enum TimelineTrackKind : byte
{
    /// <summary>The target's place in its parent's space, and a camera's field of view.</summary>
    Transform,
    /// <summary>Which camera is seen, cut or blended.</summary>
    Shots,
    /// <summary>One field of a component.</summary>
    Field,
    /// <summary>A component that is there during the clips and not otherwise (or the other way round, <see cref="TimelineTrack.Absent"/>).</summary>
    Active,
    /// <summary>Animation clips on the target, read from <see cref="TimelineAnimation"/>.</summary>
    Animation,
    /// <summary>A named number of the target's animator, handed to <see cref="TimelineLibrary.Parameter"/>.</summary>
    Parameter,
    /// <summary>Sounds, as entities with <see cref="TimelineSound"/> while they last.</summary>
    Sound,
    /// <summary>Moments the game answers to, as entities with <see cref="TimelineSignal"/> for one tick.</summary>
    Signal,
    /// <summary>Lines of speech, as entities with <see cref="Accessibility.Subtitle"/> while they last.</summary>
    Subtitle,
}

/// <summary>One line of a timeline: what it does to one target. Which of the fields count depends on <see cref="Kind"/>.</summary>
public sealed class TimelineTrack
{
    public TimelineTrackKind Kind;
    /// <summary>What it acts on: a name the game bound (<see cref="TimelineBindings"/>), or a path of names (Door/Hinge); empty: the player's own entity.</summary>
    public string Target = "";
    /// <summary>Field: Component.Field. Active: the component. Parameter: its name.</summary>
    public string Field = "";
    /// <summary>Active: the component is away during the clips instead.</summary>
    public bool Absent;
    /// <summary>It is kept in the file and does nothing.</summary>
    public bool Muted;
    /// <summary>Shots: the priority of the camera among the game's (<see cref="Cameras.Camera.Priority"/>).</summary>
    public int Priority = 1000;
    /// <summary>Transform's four.</summary>
    public List<TimelineKey> Position = [], Rotation = [], Scale = [], FieldOfView = [];
    /// <summary>Field's and Parameter's.</summary>
    public List<TimelineKey> Keys = [];
    public List<TimelineClip> Clips = [];

    internal ComponentField Bound;
    internal ComponentType BoundComponent;
    internal Symbol FieldSymbol;
    /// <summary>Where its clips start in the timeline's count of all.</summary>
    internal int FirstClip;

    /// <summary>Transform: it has keys for the place, not the field of view alone.</summary>
    internal bool Moves => Position.Count + Rotation.Count + Scale.Count > 0;

    public bool HasClips => Kind is not (TimelineTrackKind.Transform or TimelineTrackKind.Field or TimelineTrackKind.Parameter);

    internal static void Sort(List<TimelineKey> keys) => keys.Sort(static (a, b) => a.At.CompareTo(b.At));

    /// <summary>Puts keys and clips in the order of time, which playing relies on.</summary>
    public void Sort()
    {
        Sort(Position); Sort(Rotation); Sort(Scale); Sort(FieldOfView); Sort(Keys);
        Clips.Sort(static (a, b) => a.At.CompareTo(b.At));
    }
}

/// <summary>
/// A timeline or cutscene as authored (<c>*.timeline.json</c>, <see cref="TimelineJson"/>): tracks over seconds. Data only;
/// <see cref="TimelineRun"/> plays it. Bound to a game's components by <see cref="Bind"/>, which the library does.
/// </summary>
public sealed class TimelineAsset
{
    public string Note = "";
    /// <summary>Seconds; 0: until the last key or clip ends.</summary>
    public float Length;
    public List<TimelineTrack> Tracks = [];

    /// <summary>How long it plays.</summary>
    public float Duration { get; private set; }
    internal int ClipCount { get; private set; }
    /// <summary>What <see cref="Bind"/> found wrong; those tracks do nothing.</summary>
    public IReadOnlyList<string> Problems => problems;
    readonly List<string> problems = [];

    /// <summary>
    /// Sorts the tracks, works out the length and finds the fields and components they name. To be called again after a
    /// change. Without a catalog the tracks that need components are problems.
    /// </summary>
    public TimelineAsset Bind(ComponentCatalog catalog)
    {
        problems.Clear();
        float last = 0;
        int clips = 0;
        for (int i = 0; i < Tracks.Count; i++)
        {
            var track = Tracks[i];
            track.Sort();
            track.Bound = null; track.BoundComponent = null;
            track.FieldSymbol = track.Field;
            track.FirstClip = clips;
            clips += track.Clips.Count;
            foreach (var clip in track.Clips) { last = Math.Max(last, clip.End); clip.NameSymbol = clip.Name; clip.SpeakerSymbol = clip.Speaker; }
            foreach (var keys in (ReadOnlySpan<List<TimelineKey>>)[track.Position, track.Rotation, track.Scale, track.FieldOfView, track.Keys])
                if (keys.Count > 0) last = Math.Max(last, keys[^1].At);
            if (track.Kind == TimelineTrackKind.Field) BindField(track, i, catalog);
            else if (track.Kind == TimelineTrackKind.Active && (track.BoundComponent = catalog?.Find(track.Field)) == null) problems.Add($"track {i}: no component {track.Field}");
        }
        ClipCount = clips;
        Duration = Length > 0 ? Length : last;
        return this;
    }

    void BindField(TimelineTrack track, int index, ComponentCatalog catalog)
    {
        string problem = "no components are known";
        track.Bound = catalog == null ? null : ComponentField.Find(catalog, track.Field, out problem);
        if (track.Bound is not { } field) { problems.Add($"track {index}: {problem}"); return; }
        var keys = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(track.Keys);
        foreach (ref var key in keys)
        {
            key.Whole = (long)key.Value.X;
            if (key.Text == null || field.TryWhole(key.Text, out key.Whole)) continue;
            problems.Add($"track {index}: {field.Type.Name} has no {key.Text}");
            track.Bound = null;
            return;
        }
    }
}

/// <summary>Reading keys at a time. Nothing is kept between calls: a time gives the same value however it was reached.</summary>
public static class TimelineCurves
{
    /// <summary>The key at or before a time (the first when there is none before), and the share of the way to the next.</summary>
    static int Find(ReadOnlySpan<TimelineKey> keys, double time, out float share)
    {
        share = 0;
        if (time <= keys[0].At) return 0;
        int low = 0, high = keys.Length - 1;
        if (time >= keys[high].At) return high;
        while (high - low > 1) { int middle = (low + high) / 2; if (keys[middle].At <= time) low = middle; else high = middle; }
        share = (float)((time - keys[low].At) / (keys[high].At - keys[low].At));
        return low;
    }

    static ReadOnlySpan<TimelineKey> Span(List<TimelineKey> keys) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(keys);

    /// <summary>The value at a time; before the first key and after the last theirs. There must be a key.</summary>
    public static Vector4 Sample(List<TimelineKey> list, double time)
    {
        var keys = Span(list);
        int i = Find(keys, time, out float t);
        ref readonly var a = ref keys[i];
        if (t == 0 || i + 1 == keys.Length) return a.Value;
        ref readonly var b = ref keys[i + 1];
        if (a.Easing != Easing.Spline) return Vector4.Lerp(a.Value, b.Value, Easings.Apply(a.Easing, t, in a.Curve));
        // Hermite between the two, each one's slope from its neighbours over their time: even where keys are not evenly spaced.
        float span = b.At - a.At;
        var from = i == 0 ? Vector4.Zero : (b.Value - keys[i - 1].Value) * (span / (b.At - keys[i - 1].At));
        var to = i + 2 == keys.Length ? Vector4.Zero : (keys[i + 2].Value - a.Value) * (span / (keys[i + 2].At - a.At));
        float t2 = t * t, t3 = t2 * t;
        return a.Value * (2 * t3 - 3 * t2 + 1) + from * (t3 - 2 * t2 + t) + b.Value * (3 * t2 - 2 * t3) + to * (t3 - t2);
    }

    /// <summary>The same for a rotation (x, y, z, w), the short way round.</summary>
    public static Quaternion SampleRotation(List<TimelineKey> list, double time)
    {
        var keys = Span(list);
        int i = Find(keys, time, out float t);
        ref readonly var a = ref keys[i];
        var from = Turn(in a.Value);
        if (t == 0 || i + 1 == keys.Length) return from;
        return Quaternion.Slerp(from, Turn(in keys[i + 1].Value), Easings.Apply(a.Easing, t, in a.Curve));
    }

    static Quaternion Turn(in Vector4 v)
    {
        var q = new Quaternion(v.X, v.Y, v.Z, v.W);
        return q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    /// <summary>The value for a field of any kind.</summary>
    internal static void Sample(List<TimelineKey> list, double time, ComponentField field, out FieldValue value)
    {
        value = default;
        if (field.Kind == FieldKind.Rotation) { var q = SampleRotation(list, time); value.Vector = new(q.X, q.Y, q.Z, q.W); }
        else if (field.Blends) value.Vector = Sample(list, time);
        else value.Whole = Span(list)[Find(Span(list), time, out _)].Whole;
    }
}
