using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Runtime.Entities;
using CodexEngine.Timelines;
using Microsoft.Xna.Framework;
using N = System.Numerics;
using Pad = Microsoft.Xna.Framework.Input.Keys;

namespace CodexEngine.Editor;

/// <summary>
/// The project's timelines, in place of the prefabs: their list on the left, the open scene as it is at the playhead in the
/// middle with the tracks under it, the selected track, key or clip on the right. The scene is changed for each picture and
/// put back after it (<see cref="TimelineRun"/>): it is never written. Sounds, signals, subtitles and animations are shown
/// as what they are on the tracks, not played.
/// </summary>
public sealed class TimelineView
{
    /// <summary>What a drag keeps to without Shift (seconds).</summary>
    const float Notch = .05f;
    static readonly float[] Steps = [.01f, .05f, .1f, .5f, 1, 5, 10, 30, 60, 300];

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly EditorView view;
    readonly EditorInput input;
    readonly SceneView scenes;
    readonly Action<string, bool> say;
    readonly Dictionary<string, TimelineDocument> open = new(StringComparer.Ordinal);
    readonly TimelineRun run = new();
    TimelineDocument document;
    string[] keys;
    string search = "", freshKey = "", asked, wanted = "";
    double time;
    bool playing, throughShots = true, adding;
    float pace = 1;
    /// <summary>The time at the left of the lanes, and how many pixels a second has.</summary>
    float start, scale = 100;
    /// <summary>What a drag of a key, a clip or its end began from.</summary>
    float from;

    public string Title => document == null ? "no timeline" : document.Key + (document.Dirty ? " *" : "");

    public TimelineView(EditorProject project, EditorUi ui, EditorView view, EditorInput input, SceneView scenes, Action<string, bool> say, string first)
    {
        this.project = project; this.ui = ui; this.view = view; this.input = input; this.scenes = scenes; this.say = say;
        keys = Keys(project.Content);
        int taken = 0;
        foreach (var key in Keys(project.UnsavedTimelines))
            Try(() => { document = open[key] = new TimelineDocument(project.Components, project.Content, key, File.ReadAllText(UnsavedOf(key))); taken++; });
        if (taken > 0) say($"took up {taken} timelines left unsaved last time (marked): SAVE keeps the changes, RELOAD drops them", true);
        if (first != null && !keys.Contains(first) && !open.ContainsKey(first)) { say($"no timeline {first}", true); first = null; }
        first ??= document?.Key ?? keys.FirstOrDefault();
        if (first != null) Open(first);
    }

    static string[] Keys(string folder) => !Directory.Exists(folder) ? [] : Directory.GetFiles(folder, "*" + TimelineJson.Extension, SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')[..^TimelineJson.Extension.Length]).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    string UnsavedOf(string key) => Path.Combine(project.UnsavedTimelines, key.Replace('/', Path.DirectorySeparatorChar) + TimelineJson.Extension);

    bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        { say(e.Message, true); return false; }
    }

    void Open(string key) => Try(() =>
    {
        document?.Settle();
        if (!open.TryGetValue(key, out var d)) open[key] = d = new TimelineDocument(project.Components, project.Content, key);
        document = d;
        asked = null; adding = playing = false; time = 0; start = 0; scale = 0;
    });

    public void Settle() => document?.Settle();

    // ---------------------------------------------------------------- the scene at the playhead
    /// <summary>The entity that plays the timeline in the open scene: names are looked for from there. The scene's root when none does.</summary>
    int Player(SceneDocument scene, out bool found)
    {
        Symbol its = document.File;
        foreach (int id in scene.All())
            if (scene.World.Have<TimelinePlayer>(id) && scene.World.Get<TimelinePlayer>(id).Timeline == its) { found = true; return id; }
        found = false;
        return scene.Root;
    }

    (Camera, WorldTransform)? Before(SceneDocument scene)
    {
        if (document == null) return null;
        var world = scene.World;
        run.Begin(world, Player(scene, out _), document.Asset, null, pictureOnly: true);
        run.Evaluate(time);
        Follow(world);
        if (!throughShots || !run.TryView(time, out var camera, out var at)) return null;
        return (camera, at);
    }

    void After(SceneDocument scene)
    {
        run.End();
        Follow(scene.World);
    }

    /// <summary>Works out where everything stands that hangs on what was moved.</summary>
    void Follow(EcsWorld world)
    {
        moved.Clear();
        if (movedIn != world) (movedIn, movers) = (world, world.Filter().With<TransformMoved>().Build(gateSystem: false));
        foreach (int id in movers) moved.Add(id);
        // (what hangs on another in the list is worked out with that one)
        foreach (int id in moved)
            if (Covered(world, id)) continue;
            else if (world.Have<LocalTransform>(id)) Transforms.Update(world, id);
            else Transforms.UpdateBelow(world, id);
        world.RemoveAll<TransformMoved>();
    }
    readonly List<int> moved = new();
    EcsWorld movedIn;
    EcsFilter movers;

    static bool Covered(EcsWorld world, int id)
    {
        for (int at = world.ParentOf(id); at != 0; at = world.ParentOf(at)) if (world.Have<TransformMoved>(at)) return true;
        return false;
    }

    // ---------------------------------------------------------------- the frame
    public void Shortcuts()
    {
        if (document == null) return;
        if (input.Ctrl)
        {
            if (input.Pressed(Pad.S)) Save();
            if (input.Pressed(Pad.Z)) Try(input.Shift ? document.Redo : document.Undo);
            if (input.Pressed(Pad.Y)) Try(document.Redo);
            if (input.Pressed(Pad.D)) document.Duplicate(Snap((float)time));
            return;
        }
        if (input.Pressed(Pad.Space)) Play();
        if (input.Pressed(Pad.Home)) { time = 0; playing = false; }
        if (input.Pressed(Pad.End)) { time = document.Asset.Duration; playing = false; }
        if (input.Pressed(Pad.Delete)) document.Delete();
        if (input.Pressed(Pad.K)) Key();
        if (input.Pressed(Pad.Escape)) { asked = null; adding = false; document.Item = -1; }
        int by = (input.Pressed(Pad.Right) ? 1 : 0) - (input.Pressed(Pad.Left) ? 1 : 0);
        if (by != 0) { playing = false; time = Math.Max(0, Snap((float)time) + by * Notch); }
    }

    void Play() { playing = !playing; if (playing && time >= document.Asset.Duration) time = 0; }

    /// <summary>How much of the middle the tracks take.</summary>
    public static int StripHeight(Rectangle area) => area.Height * 2 / 5;

    /// <summary>The scene at the playhead, into the upper part of the middle.</summary>
    public void Frame(Rectangle area, bool inView, float dt)
    {
        if (playing && document != null)
        {
            time += dt * pace;
            if (time >= document.Asset.Duration) time = document.Asset.Duration > 0 ? time % document.Asset.Duration : 0;
        }
        scenes.Watch(area, inView, dt, Before, After);
    }

    static float Snap(float t) => MathF.Round(MathF.Round(t / Notch) * Notch, 4);
    float Snapped(float t) => Math.Max(0, input.Shift ? MathF.Round(t, 3) : Snap(t));

    public void Panels(Rectangle left, Rectangle strip, Rectangle right)
    {
        List(left);
        Tracks(strip);
        ui.BeginPanel("timeline inspector", right);
        if (document != null) { Whole(); if (document.Selected != null) { Track(); Item(); } }
        ui.EndPanel();
    }

    // ---------------------------------------------------------------- the tracks
    int X(Rectangle lanes, double at) => lanes.X + (int)Math.Round(Math.Clamp((at - start) * scale, -100000, 100000));

    static Color InkOf(TimelineTrackKind kind) => kind switch
    {
        TimelineTrackKind.Transform => new(120, 180, 240), TimelineTrackKind.Shots => new(226, 140, 200), TimelineTrackKind.Field or TimelineTrackKind.Parameter => new(130, 200, 140),
        TimelineTrackKind.Active => new(170, 170, 120), TimelineTrackKind.Animation => new(110, 200, 200), TimelineTrackKind.Sound => new(220, 170, 100), _ => new(190, 160, 230),
    };

    void Tracks(Rectangle at)
    {
        if (document == null) { ui.BeginPanel("timeline", at, EditorUi.Well); ui.Label("no timeline: type a name on the left and NEW"); ui.EndPanel(); return; }
        int head = Math.Min(at.Width / 3, ui.Letter * 30), row = ui.Row;
        var ruler = new Rectangle(at.X + head, at.Y, at.Width - head, row);
        var lanes = new Rectangle(ruler.X + 8, at.Y + row, ruler.Width - 16, at.Height - row);
        if (scale <= 0) scale = lanes.Width / Math.Max(1, document.Asset.Duration * 1.05f);
        bool zooms = input.Ctrl || ruler.Contains(ui.Mouse);
        if (input.Wheel != 0 && zooms && at.Contains(ui.Mouse))
        {
            float under = start + (ui.Mouse.X - lanes.X) / scale;
            scale = Math.Clamp(scale * MathF.Pow(1.2f, input.Wheel / 120f), 1, 5000);
            start = Math.Max(0, under - (ui.Mouse.X - lanes.X) / scale);
        }
        Ruler(ruler, lanes);

        ui.BeginPanel("timeline", new Rectangle(at.X, at.Y + row, at.Width, at.Height - row), EditorUi.Well, wheel: !zooms);
        if (document.Asset.Tracks.Count == 0) ui.Label("ADD A TRACK on the right");
        var scene = scenes.Current;
        int player = scene == null ? 0 : Player(scene, out _);
        for (int i = 0; i < document.Asset.Tracks.Count; i++)
        {
            var track = document.Asset.Tracks[i];
            if (track.Kind != TimelineTrackKind.Transform) { Lane(i, track.HasClips ? TimelineLane.Clips : TimelineLane.Keys, true); continue; }
            bool first = true;
            for (var lane = TimelineLane.Position; lane <= TimelineLane.FieldOfView; lane++)
                if (i == document.Track || TimelineDocument.KeysOf(track, lane).Count > 0 || lane == TimelineLane.FieldOfView && first) { Lane(i, lane, first); first = false; }
        }
        // (over everything: where the time is, and the end)
        int end = X(lanes, document.Asset.Duration), now = X(lanes, time);
        if (end >= lanes.X) ui.Paint(new Rectangle(end, lanes.Y, 1, lanes.Height), EditorUi.Dim);
        if (now >= lanes.X - 1) ui.Paint(new Rectangle(now, lanes.Y, 1, lanes.Height), EditorUi.Red);
        ui.EndPanel();

        void Lane(int index, TimelineLane lane, bool first)
        {
            var track = document.Asset.Tracks[index];
            var r = ui.Space(1, true);
            bool mine = document.Track == index && document.Lane == lane;
            var name = new Rectangle(r.X, r.Y, head, r.Height - 1);
            var line = new Rectangle(lanes.X, r.Y, lanes.Width, r.Height - 1);
            ui.Paint(new Rectangle(r.X, r.Y, r.Width, r.Height - 1), mine ? new Color(44, 56, 72) : EditorUi.Back);
            ui.Paint(new Rectangle(r.X, r.Y, 4, r.Height - 1), track.Muted ? EditorUi.Dim : InkOf(track.Kind));
            bool lost = first && scene != null && track.Kind != TimelineTrackKind.Shots && Timeline.Find(scene.World, player, track.Target) == 0;
            if (first) ui.Put(NameOf(track), name.X + 8, name.Y + 2, track.Muted ? EditorUi.Dim : lost ? EditorUi.Red : EditorUi.Ink, name.Width - ui.Letter * 14);
            if (track.Kind == TimelineTrackKind.Transform) ui.Put(lane.ToString(), name.Right - ui.Letter * 12, name.Y + 2, EditorUi.Dim, ui.Letter * 12);
            if (ui.Under(name) && lost) ui.Tell($"the open scene has no {track.Target}: the game may name it when it plays (Timeline.Bind)");
            if (ui.Pressed(name)) (document.Track, document.Lane, document.Item) = (index, lane, -1);
            if (lane == TimelineLane.Clips) Clips(index, track, line); else KeysOn(index, lane, TimelineDocument.KeysOf(track, lane), line);
            // (on nothing: the line is selected, and the time goes there)
            if (ui.Pressed(line)) { (document.Track, document.Lane, document.Item) = (index, lane, -1); time = Snapped(start + (ui.Mouse.X - lanes.X) / scale); playing = false; }
        }

        void KeysOn(int index, TimelineLane lane, List<TimelineKey> list, Rectangle line)
        {
            for (int i = 0; i < list.Count; i++)
            {
                int x = X(lanes, list[i].At);
                if (x < lanes.X - 6 || x > lanes.Right + 6) continue;
                var spot = new Rectangle(x - 5, line.Y + line.Height / 2 - 5, 11, 11);
                bool chosen = document.Track == index && document.Lane == lane && document.Item == i, over = ui.Under(spot);
                // (a line to the next key where the value changes on the way)
                if (i + 1 < list.Count && list[i].Easing != Easing.Step) { int next = Math.Min(lanes.Right, X(lanes, list[i + 1].At)); ui.Paint(new Rectangle(x + 5, line.Y + line.Height / 2, Math.Max(0, next - x - 10), 1), EditorUi.Dim); }
                ui.Paint(spot, chosen ? EditorUi.Amber : over ? EditorUi.Ink : InkOf(document.Asset.Tracks[index].Kind));
                if (over) ui.Tell($"{list[i].At:0.###} s, {list[i].Easing}");
                if (ui.Pressed(spot)) { (document.Track, document.Lane, document.Item) = (index, lane, i); from = list[i].At; }
                // (held by one name for all: the key's own changes as it passes others)
                if (chosen || ui.Pressed(spot)) Drag("key", spot);
            }
        }

        void Clips(int index, TimelineTrack track, Rectangle line)
        {
            for (int i = 0; i < track.Clips.Count; i++)
            {
                var clip = track.Clips[i];
                int x = X(lanes, clip.At), to = X(lanes, clip.End);
                bool moment = clip.Length <= 0;
                if (moment) to = x + 9;
                if (to < lanes.X || x > lanes.Right) continue;
                int visible = Math.Max(x, lanes.X);
                var bar = new Rectangle(visible, line.Y + 1, Math.Max(4, Math.Min(to, lanes.Right) - visible), line.Height - 2);
                bool chosen = document.Track == index && document.Lane == TimelineLane.Clips && document.Item == i;
                ui.Paint(bar, InkOf(track.Kind) * (chosen ? .75f : ui.Under(bar) ? .6f : .45f));
                if (clip.BlendIn > 0) ui.Paint(new Rectangle(bar.X, bar.Bottom - 3, Math.Clamp(X(lanes, clip.At + clip.BlendIn) - bar.X, 0, bar.Width), 3), EditorUi.Ink);
                if (chosen) ui.Outline(bar, EditorUi.Amber);
                ui.Put(clip.Name.Length > 0 ? clip.Name : track.Kind == TimelineTrackKind.Shots ? "(the game's camera)" : "", bar.X + 6, bar.Y + 1, EditorUi.Ink, moment ? ui.Letter * 20 : bar.Width - 8);
                if (ui.Under(bar)) ui.Tell($"{clip.Name}  {clip.At:0.###} s{(moment ? "" : $" for {clip.Length:0.###} s")}");
                var tip = new Rectangle(bar.Right - 7, bar.Y, 8, bar.Height);
                if (!moment && chosen)
                {
                    ui.Paint(tip, EditorUi.Amber * .8f);
                    var pulled = ui.Grab("clip end", tip, out var by);
                    if (pulled == EditorUi.Grip.Pressed) from = clip.Length;
                    else if (pulled == EditorUi.Grip.Held) { float length = Math.Max(Notch, Snapped(clip.At + from + by.X / scale) - clip.At); if (length != clip.Length) { clip.Length = MathF.Round(length, 4); document.Touch(); } }
                }
                bool pressed = ui.Pressed(bar);
                if (pressed) { (document.Track, document.Lane, document.Item) = (index, TimelineLane.Clips, i); from = clip.At; }
                if (chosen || pressed) Drag("clip", bar);
            }
        }
    }

    void Drag(string id, Rectangle spot)
    {
        var grip = ui.Grab(id, spot, out var by);
        if (grip == EditorUi.Grip.Held && by.X != 0) document.Shift(Snapped(from + by.X / scale));
    }

    void Ruler(Rectangle ruler, Rectangle lanes)
    {
        ui.BeginPanel("ruler", ruler, EditorUi.Bar, wheel: false);
        float step = Steps[^1];
        foreach (float s in Steps) if (s * scale >= ui.Letter * 7) { step = s; break; }
        for (int i = (int)MathF.Ceiling(start / step); ; i++)
        {
            int x = X(lanes, i * step);
            if (x > lanes.Right) break;
            ui.Paint(new Rectangle(x, ruler.Bottom - 6, 1, 6), EditorUi.Dim);
            ui.Put((i * step).ToString("0.##"), x + 3, ruler.Y + 1, EditorUi.Dim);
        }
        ui.Paint(new Rectangle(X(lanes, time) - 1, ruler.Y, 3, ruler.Height), EditorUi.Red);
        if (ui.Grab("playhead", ruler, out _) is EditorUi.Grip.Pressed or EditorUi.Grip.Held) { playing = false; time = Snapped(start + (ui.Mouse.X - lanes.X) / scale); }
        ui.EndPanel();
    }

    static string NameOf(TimelineTrack track) => track.Kind switch
    {
        TimelineTrackKind.Shots => "cameras",
        TimelineTrackKind.Field or TimelineTrackKind.Active or TimelineTrackKind.Parameter => $"{Short(track.Target)} {track.Field}",
        TimelineTrackKind.Transform => Short(track.Target),
        _ => $"{Short(track.Target)} {track.Kind}",
    };
    static string Short(string target) => target.Length == 0 ? "(player)" : target;

    // ---------------------------------------------------------------- the panels
    void List(Rectangle at)
    {
        ui.BeginPanel("timeline list", at);
        ui.Label("TIMELINES", EditorUi.Ink);
        ui.Text("timeline search", ref search, "search, * unsaved");
        ui.Text("timeline new", ref freshKey, "Folder/name, for NEW");
        if (ui.Button("NEW", help: $"Makes a timeline by the name above, a file under {project.Content}")) New();
        string chosen = EntityEditor.List(ui, keys.Concat(open.Keys), search.Trim(), document?.Key, key => open.TryGetValue(key, out var d) && d.Dirty);
        if (document != null)
        {
            ui.Space();
            if (scenes.Current is { } scene)
            {
                int player = Player(scene, out bool found);
                ui.Paragraph(found ? $"in {scene.Key} it is played by {scene.Title(player)}" : $"nothing in {scene.Key} plays it (a TimelinePlayer with {document.File}): names are looked for from the scene's root");
            }
            else ui.Paragraph("open a scene (N) to see it in");
            foreach (var problem in document.Asset.Problems) ui.Paragraph(problem, EditorUi.Red);
        }
        ui.EndPanel();
        if (chosen != null && chosen != document?.Key) Open(chosen);
    }

    void New()
    {
        if (PrefabFiles.KeyOf(freshKey) is not { } key) { say("type its name first, with folders: Timelines/arrival", freshKey.Length > 0); return; }
        if (keys.Concat(open.Keys).Any(k => k.Equals(key, StringComparison.OrdinalIgnoreCase))) { say($"{key} is there already", true); return; }
        freshKey = "";
        Open(key);
        say($"{key}: new, written with SAVE", false);
    }

    void Whole()
    {
        var asset = document.Asset;
        if (ui.Section(document.Key))
        {
            if (ui.Text("timeline note", ref asset.Note, "what it is for", clears: false)) document.Touch();
            if (ui.Number("timeline length", "length, 0: to the last key", ref asset.Length, .05f, 0, 36000, "0.00")) document.Touch();
        }
        if (ui.Button(adding ? "WHICH KIND?" : "ADD A TRACK", adding)) adding = !adding;
        if (!adding) return;
        foreach (var kind in Enum.GetValues<TimelineTrackKind>())
            if (ui.Item("  " + kind, false, dot: InkOf(kind), help: Says(kind)))
            {
                document.Add(kind);
                // (what is selected in the scene is most likely meant)
                if (scenes.Current is { } scene && kind != TimelineTrackKind.Shots && PathOf(scene, scene.Find(scene.Selected)) is { } path) { document.Selected.Target = path; document.Touch(); }
                adding = false;
            }
    }

    static string Says(TimelineTrackKind kind) => kind switch
    {
        TimelineTrackKind.Transform => "Where a thing is, and a camera's field of view", TimelineTrackKind.Shots => "Which camera is seen, cut or blended",
        TimelineTrackKind.Field => "One number, colour or choice of a component", TimelineTrackKind.Active => "A component that is there during its clips only",
        TimelineTrackKind.Animation => "Animation clips", TimelineTrackKind.Parameter => "A number of the target's animator", TimelineTrackKind.Sound => "Sounds",
        TimelineTrackKind.Signal => "Moments the game answers to", _ => "Lines of speech",
    };

    /// <summary>The shortest path of names that a timeline finds an entity by; empty for the player, null when it has none.</summary>
    string PathOf(SceneDocument scene, int id)
    {
        int player = Player(scene, out _);
        if (id == 0) return null;
        if (id == player) return "";
        string path = null;
        for (int at = id; at != 0 && at != player && scene.World.Have<Name>(at); at = scene.World.ParentOf(at))
        {
            path = scene.World.Get<Name>(at).Value + (path == null ? "" : "/" + path);
            if (Timeline.Find(scene.World, player, path) == id) return path;
        }
        return null;
    }

    void Track()
    {
        var track = document.Selected;
        if (!ui.Section($"TRACK: {track.Kind}", InkOf(track.Kind), Says(track.Kind))) return;
        ui.Columns(4);
        if (ui.Button("UP")) document.Move(-1);
        if (ui.Button("DOWN")) document.Move(1);
        if (ui.Button("MUTED", track.Muted, "It stays in the file and does nothing")) { track.Muted = !track.Muted; document.Touch(); }
        if (ui.Button("DELETE", asked == "track", "Deletes the track with all on it")) { if (asked == "track") { document.Item = -1; document.Delete(); asked = null; return; } asked = "track"; }
        var scene = scenes.Current;
        if (track.Kind == TimelineTrackKind.Shots) Number("priority", track.Priority, 1, 0, 1000000, v => track.Priority = (int)v, "0");
        else
        {
            if (ui.Text("track target", ref track.Target, "whose: a name, Door/Hinge, or empty for the player", clears: false)) document.Touch();
            if (scene != null && Named("track targets", "choose from the scene") is { } target) { track.Target = target; document.Touch(); }
        }
        if (track.Kind is TimelineTrackKind.Field or TimelineTrackKind.Active or TimelineTrackKind.Parameter)
        {
            if (ui.Text("track field", ref track.Field, track.Kind == TimelineTrackKind.Field ? "Component.Field" : track.Kind == TimelineTrackKind.Active ? "Component" : "the parameter's name", clears: false)) document.Touch();
            if (track.Kind != TimelineTrackKind.Parameter && scene != null) Fields(track, scene);
        }
        if (track.Kind == TimelineTrackKind.Active && ui.Toggle("away during the clips, not there", track.Absent)) { track.Absent = !track.Absent; document.Touch(); }
        ui.Columns(track.Kind == TimelineTrackKind.Transform ? 3 : 1);
        if (ui.Button(track.HasClips ? "ADD CLIP" : "ADD KEY", help: "At the playhead (K)")) Key();
        if (track.Kind != TimelineTrackKind.Transform || scene == null) return;
        if (ui.Button("FROM SCENE", help: "Keys of where it stands in the scene: put it there in the scenes (N), then come back")) KeyPlace(fromView: false);
        if (ui.Button("FROM VIEW", help: "Keys of where the view stands and looks: for a camera")) KeyPlace(fromView: true);
    }

    /// <summary>The scene's named entities to choose from; what is typed narrows them.</summary>
    string Named(string id, string label, bool cameras = false)
    {
        if (!ui.Fold(id, label)) return null;
        ui.Text(id + " search", ref wanted, "search");
        var scene = scenes.Current;
        string chosen = null;
        int shown = 0;
        foreach (int one in scene.All())
        {
            if (!scene.World.Have<Name>(one) || cameras && !scene.World.Have<Camera>(one)) continue;
            string title = scene.Title(one);
            if (wanted.Length > 0 && !title.Contains(wanted, StringComparison.OrdinalIgnoreCase)) continue;
            if (++shown > 40) { ui.Label("  more: type a part of the name"); break; }
            if (!ui.Item("  " + title, false)) continue;
            chosen = PathOf(scene, one);
            if (chosen == null) say($"{title} cannot be told from another of its name", true);
        }
        return chosen;
    }

    void Fields(TimelineTrack track, SceneDocument scene)
    {
        int id = Timeline.Find(scene.World, Player(scene, out _), track.Target);
        if (id == 0 || !ui.Fold("track fields", "choose from its components")) return;
        foreach (var type in project.Components.Types.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            if (track.Kind == TimelineTrackKind.Active) { if (ui.Item("  " + type.Name, track.Field == type.Name)) { track.Field = type.Name; document.Touch(); } continue; }
            if (type.IsTag || !type.Have(scene.World, id)) continue;
            foreach (var field in ComponentJson.FieldsOf(type.Type))
            {
                string path = type.Name + "." + field.Name;
                if (ComponentField.Find(project.Components, path, out _) == null || !ui.Item("  " + path, track.Field == path)) continue;
                track.Field = path; track.Keys.Clear(); document.Item = -1; document.Touch();
            }
        }
    }

    void Number(string label, float value, float step, float min, float max, Action<float> put, string format = "0.00", string help = null)
    {
        if (ui.Number("timeline " + label, label, ref value, step, min, max, format, help: help)) { put(value); document.Touch(); }
    }

    static bool Choice(EditorUi ui, string id, ref Easing easing)
    {
        if (!ui.Fold(id, "goes on: " + easing)) return false;
        bool changed = false;
        foreach (var one in Enum.GetValues<Easing>()) if (ui.Item("  " + one, one == easing)) { easing = one; changed = true; }
        return changed;
    }

    void Item()
    {
        if (document.OnKey) KeyPanel();
        else if (document.Clip is { } clip) ClipPanel(document.Selected.Kind, clip);
    }

    void KeyPanel()
    {
        if (!ui.Section("KEY")) return;
        var key = document.Keys[document.Item];
        var lane = document.Lane;
        float at = key.At;
        if (ui.Number("key at", "at", ref at, .02f, 0, 36000, "0.000")) { document.Shift(at); return; }
        bool changed = false;
        if (key.Text != null) changed = ui.Text("key text", ref key.Text, "a name", clears: false);
        else if (key.Numbers == 0) { if (ui.Toggle("yes", key.Value.X != 0)) { key.Value.X = key.Value.X != 0 ? 0 : 1; changed = true; } }
        else if (Turns(lane))
        {
            var angles = Inspector.Angles(new N.Quaternion(key.Value.X, key.Value.Y, key.Value.Z, key.Value.W));
            ui.Columns(3);
            changed |= ui.Number("key pitch", "pitch", ref angles.X, .5f, -90, 90, "0.0");
            changed |= ui.Number("key yaw", "yaw", ref angles.Y, .5f, -100000, 100000, "0.0");
            changed |= ui.Number("key roll", "roll", ref angles.Z, .5f, -100000, 100000, "0.0");
            if (changed) { angles *= MathF.PI / 180; var q = N.Quaternion.CreateFromYawPitchRoll(angles.Y, angles.X, angles.Z); key.Value = new(q.X, q.Y, q.Z, q.W); }
        }
        else
        {
            bool degrees = lane == TimelineLane.FieldOfView;
            if (key.Numbers > 1) ui.Columns(key.Numbers);
            for (int i = 0; i < key.Numbers; i++)
            {
                float value = key.Value[i] * (degrees ? 180 / MathF.PI : 1);
                if (!ui.Number($"key {i}", degrees ? "degrees" : key.Numbers == 1 ? "value" : "xyzw"[i].ToString(), ref value, degrees ? .2f : .02f, degrees ? 1 : -1e6f, degrees ? 170 : 1e6f, degrees ? "0.0" : "0.###")) continue;
                key.Value[i] = value * (degrees ? MathF.PI / 180 : 1);
                changed = true;
            }
        }
        if (key.Text == null && key.Numbers > 0)
        {
            var easing = key.Easing;
            if (Choice(ui, "key easing", ref easing)) { key.Easing = easing; if (easing == Easing.Curve && key.Curve == default) key.Curve = new(.4f, 0, .2f, 1); changed = true; }
            if (key.Easing == Easing.Curve)
            {
                ui.Columns(4);
                for (int i = 0; i < 4; i++)
                {
                    float value = key.Curve[i];
                    if (ui.Number($"curve {i}", "xyxy"[i].ToString(), ref value, .005f, i % 2 == 0 ? 0 : -3, i % 2 == 0 ? 1 : 3, "0.00", help: "The curve's two handles")) { key.Curve[i] = value; changed = true; }
                }
            }
            if (key.Easing is not Easing.Spline) Graph(key.Easing, in key.Curve);
        }
        if (changed) document.Change(key);
        ui.Columns(2);
        if (ui.Button("COPY HERE", help: "The same key at the playhead (Ctrl+D)")) document.Duplicate(Snap((float)time));
        if (ui.Button("DELETE KEY", help: "Del")) document.Delete();
    }

    /// <summary>How the value goes on over the time to the next key.</summary>
    void Graph(Easing easing, in N.Vector4 curve)
    {
        Span<float> bars = stackalloc float[40];
        for (int i = 0; i < bars.Length; i++) bars[i] = Math.Max(0, Easings.Apply(easing, (i + .5f) / bars.Length, in curve));
        ui.Graph(bars, 4, EditorUi.On, "How the value goes to the next key's");
    }

    bool Turns(TimelineLane lane) => lane == TimelineLane.Rotation || lane == TimelineLane.Keys && document.Selected.Kind == TimelineTrackKind.Field && ComponentField.Find(project.Components, document.Selected.Field, out _)?.Kind == FieldKind.Rotation;

    void ClipPanel(TimelineTrackKind kind, TimelineClip clip)
    {
        if (!ui.Section("CLIP")) return;
        float at = clip.At;
        if (ui.Number("clip at", "at", ref at, .02f, 0, 36000, "0.000")) { document.Shift(at); return; }
        if (kind != TimelineTrackKind.Signal) Number("length", clip.Length, .02f, 0, 36000, v => clip.Length = v, "0.000", kind == TimelineTrackKind.Shots ? "0: until the next shot" : kind == TimelineTrackKind.Sound ? "0: as long as the sound" : null);
        if (kind != TimelineTrackKind.Active)
        {
            string hint = kind switch { TimelineTrackKind.Shots => "a camera; empty: the game's own", TimelineTrackKind.Animation => "the animation", TimelineTrackKind.Sound => "the sound", TimelineTrackKind.Signal => "the signal", _ => "the line, or its key in the language file" };
            if (ui.Text("clip name", ref clip.Name, hint, clears: false)) document.Touch();
            if (kind == TimelineTrackKind.Shots && scenes.Current != null && Named("clip cameras", "choose a camera", cameras: true) is { } camera) { clip.Name = camera; document.Touch(); }
        }
        if (kind == TimelineTrackKind.Subtitle && ui.Text("clip speaker", ref clip.Speaker, "who says it", clears: false)) document.Touch();
        if (kind is TimelineTrackKind.Shots or TimelineTrackKind.Animation or TimelineTrackKind.Sound)
        {
            Number("blend in", clip.BlendIn, .01f, 0, 600, v => clip.BlendIn = v, help: kind == TimelineTrackKind.Shots ? "Seconds from the shot before; 0 cuts" : "Seconds to come in");
            if (kind != TimelineTrackKind.Shots) Number("blend out", clip.BlendOut, .01f, 0, 600, v => clip.BlendOut = v);
            var easing = clip.Easing;
            if (Choice(ui, "clip easing", ref easing)) { clip.Easing = easing; document.Touch(); }
        }
        if (kind is TimelineTrackKind.Animation or TimelineTrackKind.Sound)
        {
            Number("begins at", clip.Offset, .02f, 0, 36000, v => clip.Offset = v, help: "Seconds into it");
            Number("speed", clip.Speed, .01f, -10, 10, v => clip.Speed = v);
            if (ui.Toggle("goes round", clip.Loop)) { clip.Loop = !clip.Loop; document.Touch(); }
        }
        if (kind is TimelineTrackKind.Animation or TimelineTrackKind.Sound or TimelineTrackKind.Signal)
            Number(kind == TimelineTrackKind.Signal ? "value" : kind == TimelineTrackKind.Sound ? "volume" : "weight", clip.Value, .01f, kind == TimelineTrackKind.Signal ? -1e6f : 0, kind == TimelineTrackKind.Signal ? 1e6f : 4, v => clip.Value = v);
        ui.Columns(2);
        if (ui.Button("COPY HERE", help: "The same clip at the playhead (Ctrl+D)")) document.Duplicate(Snap((float)time));
        if (ui.Button("DELETE CLIP", help: "Del")) document.Delete();
    }

    // ---------------------------------------------------------------- new keys
    /// <summary>A key or a clip at the playhead on the selected line, with the value there is at that time.</summary>
    void Key()
    {
        if (document.Selected is not { } track) { say("select a track first", false); return; }
        float at = Snapped((float)time);
        if (track.HasClips) { document.Lane = TimelineLane.Clips; document.Put(new TimelineClip { At = at, Length = track.Kind == TimelineTrackKind.Signal ? 0 : 1 }); return; }
        if (document.Lane == TimelineLane.Clips) document.Lane = track.Kind == TimelineTrackKind.Transform ? TimelineLane.Position : TimelineLane.Keys;
        var keys = document.Keys;
        if (keys.Count > 0)
        {
            var key = keys[Math.Max(0, keys.FindLastIndex(k => k.At <= at))];
            if (key.Text == null && key.Numbers > 0)
            {
                if (Turns(document.Lane)) { var q = TimelineCurves.SampleRotation(keys, at); key.Value = new(q.X, q.Y, q.Z, q.W); }
                else key.Value = TimelineCurves.Sample(keys, at);
            }
            key.At = at;
            document.Put(key);
            return;
        }
        var scene = scenes.Current;
        int id = scene == null ? 0 : Timeline.Find(scene.World, Player(scene, out _), track.Target);
        if (track.Kind == TimelineTrackKind.Transform)
        {
            var place = id != 0 ? PlaceOf(scene.World, id) : new LocalTransform { Rotation = N.Quaternion.Identity, Scale = 1 };
            document.Put(document.Lane switch
            {
                TimelineLane.Position => TimelineKey.Of(at, place.Position),
                TimelineLane.Rotation => TimelineKey.Of(at, place.Rotation),
                TimelineLane.Scale => TimelineKey.Of(at, place.Scale),
                _ => TimelineKey.Of(at, id != 0 && scene.World.Have<Camera>(id) ? scene.World.Get<Camera>(id).FieldOfView : MathF.PI / 4),
            });
            return;
        }
        if (track.Kind == TimelineTrackKind.Parameter) { document.Put(TimelineKey.Of(at, 0f)); return; }
        if (ComponentField.Find(project.Components, track.Field, out var problem) is not { } field) { say(problem, true); return; }
        document.Put(ValueOf(field, scene?.World, id) with { At = at });
    }

    static LocalTransform PlaceOf(EcsWorld world, int id) => world.Have<LocalTransform>(id) ? world.Get<LocalTransform>(id)
        : world.Have<WorldTransform>(id) ? Transforms.Relative(world, world.ParentOf(id), in world.Get<WorldTransform>(id)) : new LocalTransform { Rotation = N.Quaternion.Identity, Scale = 1 };

    /// <summary>A key of what a field holds in the scene; without an entity that has it, of what it holds at first.</summary>
    static TimelineKey ValueOf(ComponentField field, EcsWorld world, int id)
    {
        object at = id != 0 && field.Have(world, id) ? field.Component.Get(world, id) : field.Component.Default();
        foreach (var part in field.Path.Split('.').Skip(1)) at = Array.Find(ComponentJson.FieldsOf(at.GetType()), f => f.Name == part).GetValue(at);
        return at switch
        {
            float f => TimelineKey.Of(0, f), double d => TimelineKey.Of(0, (float)d), bool b => TimelineKey.Of(0, b),
            N.Vector2 v => new TimelineKey { Value = new(v, 0, 0), Numbers = 2 }, N.Vector3 v => TimelineKey.Of(0, v), N.Vector4 v => new TimelineKey { Value = v, Numbers = 4 },
            N.Quaternion q => TimelineKey.Of(0, q), Symbol or Enum => TimelineKey.Of(0, at.ToString()),
            _ => TimelineKey.Of(0, Convert.ToSingle(at)),
        };
    }

    /// <summary>Keys of a place at the playhead: where the target stands in the scene, or where the view does.</summary>
    void KeyPlace(bool fromView)
    {
        var scene = scenes.Current;
        int id = Timeline.Find(scene.World, Player(scene, out _), document.Selected.Target);
        if (id == 0) { say($"the open scene has no {document.Selected.Target}", true); return; }
        LocalTransform place;
        if (fromView)
        {
            // (columns of a turn are where it takes the axes: a camera looks along -Z)
            var (x, y, z) = (view.Right, view.Up, -view.Forward);
            var turn = N.Quaternion.CreateFromRotationMatrix(new N.Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
            var at = new WorldTransform { Position = view.Standing, Rotation = turn, Scale = 1 };
            place = Transforms.Relative(scene.World, scene.World.ParentOf(id), in at);
        }
        else place = PlaceOf(scene.World, id);
        float now = Snapped((float)time);
        document.Lane = TimelineLane.Rotation;
        document.Put(TimelineKey.Of(now, place.Rotation));
        document.Lane = TimelineLane.Position;
        document.Put(TimelineKey.Of(now, place.Position));
    }

    // ---------------------------------------------------------------- commands
    public void TopBar(Rectangle at)
    {
        ui.BeginPanel("timeline top", at, EditorUi.Edge);
        bool any = document != null;
        ui.Columns(11);
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes {document.Path} (Ctrl+S)" : null, enabled: any)) Save();
        if (ui.Button("RELOAD", asked == "reload", "Reads the file again", enabled: any)) Reload();
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Try(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Try(document.Redo);
        if (ui.Button(playing ? "PAUSE" : "PLAY", playing, "Space", enabled: any)) Play();
        if (ui.Button("START", help: "Home", enabled: any)) { time = 0; playing = false; }
        if (any)
        {
            float now = (float)time;
            if (ui.Number("timeline time", "", ref now, .02f, 0, 36000, "0.00 s", help: "Where the time is")) { time = now; playing = false; }
            ui.Number("timeline pace", "x", ref pace, .01f, .05f, 8, "0.00", help: "How fast it plays here");
        }
        if (ui.Button("SHOTS", throughShots, "Seen through the timeline's own cameras; off: the view's", enabled: any)) throughShots = !throughShots;
        if (ui.Button("ALL", help: "The whole length in sight", enabled: any)) { start = 0; scale = 0; }
        if (ui.Button("KEY", help: "A key or clip at the playhead (K)", enabled: any)) Key();
        ui.EndPanel();
    }

    void Save() => Try(() =>
    {
        document.Save();
        Drop(document.Key);
        if (!keys.Contains(document.Key)) { keys = Keys(project.Content); project.AssetsChanged(TimelineJson.Extension); }
        say($"wrote {document.Path}", false);
    });

    void Reload()
    {
        if (document.Dirty && asked != "reload") { asked = "reload"; say("unsaved changes: RELOAD again to drop them (undo brings them back)", true); return; }
        asked = null;
        Try(() => { document.Reload(); Drop(document.Key); say($"read {document.Path} again", false); });
    }

    void Drop(string key) { if (File.Exists(UnsavedOf(key))) Try(() => File.Delete(UnsavedOf(key))); }

    /// <summary>Writes what is not saved where the next start takes it up.</summary>
    public void KeepUnsaved()
    {
        foreach (var d in open.Values)
            if (d.Pending() is { } text) Try(() => PrefabFile.SaveText(UnsavedOf(d.Key), text));
            else Drop(d.Key);
    }
}
