using CodexEngine.Runtime.Entities;
using CodexEngine.Timelines;

namespace CodexEngine.Editor;

/// <summary>Which line of a timeline something is on: of a Transform track one of its four channels, else its keys or its clips.</summary>
public enum TimelineLane : byte { Position, Rotation, Scale, FieldOfView, Keys, Clips }

/// <summary>
/// An open timeline: what is edited, its file, what is selected, and the steps back and forward (each the whole timeline's
/// text). Bound to the project's components after every change, so it can be shown at once.
/// </summary>
public sealed class TimelineDocument
{
    readonly ComponentCatalog components;
    readonly List<string> undo = new(), redo = new();
    string now, saved;
    bool touched;

    /// <summary>Its path under the content folder without the ending; <see cref="File"/> has it, as components name it.</summary>
    public readonly string Key, Path;
    public string File => Key + TimelineJson.Extension;
    public TimelineAsset Asset { get; private set; }
    /// <summary>The track, the line of it and the key or clip there; -1: none.</summary>
    public int Track = -1, Item = -1;
    public TimelineLane Lane;

    /// <param name="text">What it holds in place of its file's contents (changes left unsaved); null: the file's, or a new one with no file.</param>
    public TimelineDocument(ComponentCatalog components, string content, string key, string text = null)
    {
        this.components = components;
        Key = key;
        Path = System.IO.Path.Combine(content, File.Replace('/', System.IO.Path.DirectorySeparatorChar));
        saved = System.IO.File.Exists(Path) ? TimelineJson.Write(TimelineJson.Parse(System.IO.File.ReadAllText(Path), key)) : null;
        Take(text ?? saved ?? TimelineJson.Write(new TimelineAsset { Length = 5 }));
    }

    void Take(string text)
    {
        Asset = TimelineJson.Parse(text, Key).Bind(components);
        now = TimelineJson.Write(Asset);
        touched = false;
        if (Selected == null) { Track = Item = -1; } else if (Item >= Count) Item = -1;
    }

    public TimelineTrack Selected => Track >= 0 && Track < Asset.Tracks.Count ? Asset.Tracks[Track] : null;
    public TimelineClip Clip => Selected is { } track && Lane == TimelineLane.Clips && Item >= 0 && Item < track.Clips.Count ? track.Clips[Item] : null;
    public List<TimelineKey> Keys => Selected is { } track && Lane != TimelineLane.Clips ? KeysOf(track, Lane) : null;
    public bool OnKey => Keys is { } keys && Item >= 0 && Item < keys.Count;
    int Count => Keys?.Count ?? Selected?.Clips.Count ?? 0;

    public static List<TimelineKey> KeysOf(TimelineTrack track, TimelineLane lane) => lane switch
    {
        TimelineLane.Position => track.Position, TimelineLane.Rotation => track.Rotation, TimelineLane.Scale => track.Scale, TimelineLane.FieldOfView => track.FieldOfView, _ => track.Keys,
    };

    // ---------------------------------------------------------------- steps and the file
    public bool Dirty => touched || now != saved;
    public bool CanUndo => undo.Count > 0 || touched;
    public bool CanRedo => redo.Count > 0;

    /// <summary>Something in <see cref="Asset"/> was changed: it is bound anew.</summary>
    public void Touch() { touched = true; Asset.Bind(components); }

    /// <summary>Ends a change: what was touched since the last time is one step back.</summary>
    public void Settle()
    {
        if (!touched) return;
        touched = false;
        var text = TimelineJson.Write(Asset);
        if (text == now) return;
        undo.Add(now);
        redo.Clear();
        now = text;
    }

    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);

    void Step(List<string> from, List<string> to)
    {
        Settle();
        if (from.Count == 0) return;
        var text = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(now);
        Take(text);
    }

    public void Save()
    {
        Settle();
        PrefabFile.SaveText(Path, now);
        saved = now;
    }

    /// <summary>The file's contents again; undo brings back what was there.</summary>
    public void Reload()
    {
        if (!System.IO.File.Exists(Path)) throw new FileNotFoundException($"{Key} was never saved");
        Settle();
        var text = TimelineJson.Write(TimelineJson.Parse(System.IO.File.ReadAllText(Path), Key));
        if (text != now) { undo.Add(now); redo.Clear(); }
        Take(text);
        saved = now;
    }

    /// <summary>The timeline as text when it differs from its file, else null.</summary>
    public string Pending() { Settle(); return now != saved ? now : null; }

    // ---------------------------------------------------------------- tracks, keys and clips
    public void Add(TimelineTrackKind kind)
    {
        Asset.Tracks.Insert(++Track, new TimelineTrack { Kind = kind });
        Lane = kind switch { TimelineTrackKind.Transform => TimelineLane.Position, TimelineTrackKind.Field or TimelineTrackKind.Parameter => TimelineLane.Keys, _ => TimelineLane.Clips };
        Item = -1;
        Touch();
    }

    public void Move(int by)
    {
        int to = Track + by;
        if (Selected is not { } track || to < 0 || to >= Asset.Tracks.Count) return;
        Asset.Tracks.RemoveAt(Track);
        Asset.Tracks.Insert(to, track);
        Track = to;
        Touch();
    }

    /// <summary>Deletes the selected key or clip, or with none selected the track.</summary>
    public void Delete()
    {
        if (Selected == null) return;
        if (OnKey) Keys.RemoveAt(Item);
        else if (Clip != null) Selected.Clips.RemoveAt(Item);
        else { Asset.Tracks.RemoveAt(Track); Track = Math.Min(Track, Asset.Tracks.Count - 1); }
        Item = -1;
        Touch();
    }

    /// <summary>Keys closer than this are at the same time (seconds).</summary>
    const float SameTime = 1e-3f;

    /// <summary>Puts a key into the selected line, in place of one at the same time (then with that one's easing), and selects it.</summary>
    public void Put(TimelineKey key)
    {
        if (Keys is not { } keys) return;
        int at = keys.FindIndex(k => MathF.Abs(k.At - key.At) < SameTime);
        if (at >= 0) { key.Easing = keys[at].Easing; key.Curve = keys[at].Curve; keys[at] = key; }
        else
        {
            at = keys.FindIndex(k => k.At > key.At);
            if (at < 0) at = keys.Count;
            // (it goes on as the one before it does)
            if (at > 0) { key.Easing = keys[at - 1].Easing; key.Curve = keys[at - 1].Curve; }
            keys.Insert(at, key);
        }
        Item = at;
        Touch();
    }

    public void Put(TimelineClip clip)
    {
        var clips = Selected.Clips;
        int at = clips.FindIndex(c => c.At > clip.At);
        clips.Insert(Item = at < 0 ? clips.Count : at, clip);
        Touch();
    }

    public void Duplicate(float at)
    {
        if (OnKey) { var key = Keys[Item]; key.At = at; Put(key); }
        else if (Clip is { } clip) { clip = clip.Copy(); clip.At = at; Put(clip); }
    }

    /// <summary>Moves the selected key or clip to a time; it stays selected as the order changes. A key does not move onto another
    /// of its line (dragged on, it passes it).</summary>
    public void Shift(float to)
    {
        to = Math.Max(0, to);
        if (Clip is { } clip)
        {
            if (clip.At == to) return;
            clip.At = to;
            Touch();
            Item = Selected.Clips.IndexOf(clip);
            return;
        }
        if (!OnKey) return;
        var keys = Keys;
        var key = keys[Item];
        if (key.At == to || HasOther(keys, Item, to)) return;
        key.At = to;
        keys.RemoveAt(Item);
        int at = keys.FindIndex(k => k.At > to);
        keys.Insert(Item = at < 0 ? keys.Count : at, key);
        Touch();
    }

    // Another key of the line at that time: it can hold only one.
    static bool HasOther(List<TimelineKey> keys, int item, float at)
    {
        for (int i = 0; i < keys.Count; i++) if (i != item && MathF.Abs(keys[i].At - at) < SameTime) return true;
        return false;
    }

    /// <summary>Changes the selected key.</summary>
    public void Change(TimelineKey key)
    {
        if (!OnKey) return;
        Keys[Item] = key;
        Touch();
    }
}
