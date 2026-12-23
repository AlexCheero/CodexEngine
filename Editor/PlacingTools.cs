using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// Placing prefabs in a scene with the mouse: the palette, and the one chosen in the hand. A click sets one down on what is
/// under the mouse, a drag a row of them.
/// </summary>
public sealed class PlacingTools
{
    const string Kept = "prefabs-used", KeptPalette = "palette";
    const int MostUsed = 10;

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly EditorView view;
    readonly EditorInput input;
    readonly EntityEditor entities;
    readonly Action<string, bool> say;
    readonly Func<string, bool> unsavedPrefab;
    /// <summary>The ones used last, the latest first.</summary>
    readonly List<string> used;
    readonly Random random = new();

    /// <summary>How the palette was left.</summary>
    sealed class Look { public bool Pictures { get; set; } public string At { get; set; } = ""; public List<string> Open { get; set; } = new(); }
    readonly Look look;

    SceneDocument document;
    PrefabIndex prefabs;
    string search = "", held;
    // Those used last that are there and fit the search; made again when one of these changes.
    readonly List<string> recent = new();
    string recentFor;
    float step = 1, spacing = 4, turn;
    bool anyTurn;
    /// <summary>The row being set down: where the last one is, and all of them.</summary>
    N.Vector3? last;
    readonly List<int> row = new();

    /// <summary>Makes the prefabs' pictures; null: the palette has names only.</summary>
    public AssetPictures Pictures;
    /// <summary>The palette is shown.</summary>
    public bool Open { get; private set; }
    /// <summary>A prefab is in the hand: the mouse in the view is its.</summary>
    public bool On => Open && held != null;
    /// <summary>A row is being set down.</summary>
    public bool Busy => last != null;

    public PlacingTools(EditorProject project, EditorUi ui, EditorView view, EditorInput input, EntityEditor entities, Action<string, bool> say, Func<string, bool> unsavedPrefab)
    {
        this.project = project; this.ui = ui; this.view = view; this.input = input; this.entities = entities; this.say = say; this.unsavedPrefab = unsavedPrefab;
        used = project.KeptView<List<string>>(Kept);
        look = project.KeptView<Look>(KeptPalette);
    }

    public void Show(SceneDocument shown) { End(); document = shown; }
    public void Switch() { End(); Open = !Open; held = null; prefabs = null; search = ""; recentFor = null; }
    public void Close() { if (Open) Switch(); }
    /// <summary>The prefab out of the hand, then the palette away. False: there was neither.</summary>
    public bool Back()
    {
        if (!Open) return false;
        End();
        if (held != null) held = null; else Open = false;
        return true;
    }

    void End() { last = null; row.Clear(); }

    /// <summary>The prefab over the ground, and its clicks.</summary>
    /// <param name="layer">Where new ones go, or null.</param>
    public void Edit(bool inView, string layer)
    {
        if (Busy && !input.LeftDown) End();
        if (!ui.Typing && !input.Ctrl)
        {
            if (input.Pressed(Keys.OemOpenBrackets)) turn = (turn + (input.Shift ? 1 : 15)) % 360;
            if (input.Pressed(Keys.OemCloseBrackets)) turn = (turn + 360 - (input.Shift ? 1 : 15)) % 360;
        }
        if (!inView && !Busy) return;
        // (a row is not laid on itself)
        if (entities.Surface(input.Mouse.X, input.Mouse.Y, row) is not { } at) return;
        if (input.Ctrl) at = Snapped(at);
        bool first = inView && input.LeftPressed;
        if (first || last is { } was && input.LeftDown && N.Vector2.Distance(new(at.X, at.Z), new(was.X, was.Z)) >= Math.Max(.05f, spacing))
        {
            float angle = anyTurn ? random.NextSingle() * 360 : turn;
            try
            {
                var place = new WorldTransform { Position = at, Rotation = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, angle * MathF.PI / 180), Scale = 1 };
                row.AddRange(document.PlaceNew(held, in place, document.Root, layer, snap: true));
                last = at;
                Use(held);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException) { End(); say(e.Message, true); }
        }
        Marks(at);
    }

    /// <summary>The nearest crossing of the grid, as high as the ground is there.</summary>
    N.Vector3 Snapped(N.Vector3 at)
    {
        var to = new N.Vector3(MathF.Round(at.X / step) * step, at.Y, MathF.Round(at.Z / step) * step);
        if (document.Terrain is { } its && its.Terrain.Covers(at.X, at.Z)) its.Has(to.X, to.Z);
        if (document.Terrain?.Terrain is { } ground && ground.TryHeight(at.X, at.Z, out float here) && MathF.Abs(here - at.Y) < .05f && ground.TryHeight(to.X, to.Z, out float there)) to.Y = there;
        return to;
    }

    /// <summary>Where it would stand and which way it would look, at each image.</summary>
    void Marks(N.Vector3 at)
    {
        var stand = new WorldTransform { Position = at, Rotation = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, turn * MathF.PI / 180), Scale = 1 };
        for (int k = 0; k < document.Symmetry.Count; k++)
        {
            var place = document.Symmetry.Image(k, in stand);
            if (k > 0 && document.Terrain?.Terrain.TryHeight(place.Position.X, place.Position.Z, out float height) == true) place.Position.Y = height;
            var ink = k == 0 ? EditorUi.Amber : EditorUi.Amber * .6f;
            float size = view.PixelAt(place.Position) * 16;
            view.Circle(place.Position, N.Vector3.UnitX, N.Vector3.UnitZ, size, ink, onTop: true);
            if (!anyTurn) view.Line(place.Position, place.Position + N.Vector3.Transform(-N.Vector3.UnitZ, place.Rotation) * size * 1.8f, ink, onTop: true);
        }
        view.Word(at, held[(held.LastIndexOf('/') + 1)..], EditorUi.Amber);
    }

    void Use(string key)
    {
        if (used.Count > 0 && used[0] == key) return;
        used.Remove(key);
        used.Insert(0, key);
        recentFor = null;
        if (used.Count > MostUsed) used.RemoveRange(MostUsed, used.Count - MostUsed);
        project.KeepView(Kept, used);
    }

    // ---------------------------------------------------------------- the panels
    /// <summary>Four controls for the top bar.</summary>
    public void Bar()
    {
        ui.Number("placing step", "GRID", ref step, .05f, .05f, 1000, step < 10 ? "0.#" : "0", help: $"{step:0.##} m: with Ctrl held they go to the crossings of a grid this wide");
        ui.Number("placing spacing", "GAP", ref spacing, .05f, .05f, 1000, spacing < 10 ? "0.#" : "0", help: $"{spacing:0.##} m: how far apart a drag sets them down");
        if (ui.Number("placing turn", "TURN", ref turn, 1, 0, 360, "0", help: "How they are turned, in degrees ([ and ]: by 15, with Shift by 1)")) anyTurn = false;
        if (ui.Button("RANDOM", anyTurn, "Each turned another way")) anyTurn = !anyTurn;
    }

    /// <summary>The prefabs, in place of the scenes: a tree of names, or the folders over pictures of what is in the chosen one.</summary>
    public void Palette(Rectangle at)
    {
        prefabs ??= new PrefabIndex(project.Prefabs.Keys(), look.Open) { At = look.At ?? "" };
        bool pictures = look.Pictures && Pictures != null;
        prefabs.Files = !pictures;
        int head = ui.Row * 3 + 10;
        ui.BeginPanel("palette search", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label(held == null ? "CLICK A PREFAB TO TAKE IT" : "CLICK IN THE VIEW TO PLACE", EditorUi.Amber);
        if (ui.Text("palette search", ref search, "search: words in any order")) { prefabs.Search = search.Trim(); recentFor = null; }
        ui.Columns(3);
        if (ui.Button("NAMES", !pictures, "A tree of the folders and the prefabs in them")) { look.Pictures = false; Keep(); }
        if (ui.Button("PICTURES", pictures, "The folders, and a picture of each prefab in the chosen one", enabled: Pictures != null)) { look.Pictures = true; Keep(); }
        ui.Label(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{prefabs.Found.Count} of {prefabs.Count}"));
        ui.EndPanel();

        var rest = new Rectangle(at.X, at.Y + head, at.Width, at.Height - head);
        string chosen = pictures ? Tiles(rest) : Names(rest);
        if (chosen == null) return;
        if (unsavedPrefab(chosen)) { say($"{chosen} has unsaved changes: save it first", true); return; }
        End();
        held = chosen == held ? null : chosen;
        if (held != null) say($"{held} in the hand: click or drag in the view, Ctrl: on the grid, [ ]: turn, Esc: done", false);
    }

    void Keep()
    {
        look.At = prefabs.At; look.Open = prefabs.Opened.ToList();
        project.KeepView(KeptPalette, look);
    }

    /// <summary>The ones used last that fit the search.</summary>
    List<string> Recent()
    {
        if (recentFor == prefabs.Search) return recent;
        recentFor = prefabs.Search;
        recent.Clear();
        var words = recentFor.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (string key in used) if (prefabs.Has(key) && PrefabIndex.Fits(key, words)) recent.Add(key);
        return recent;
    }

    static string NameOf(string key) => key[(key.LastIndexOf('/') + 1)..];

    string Names(Rectangle at)
    {
        string chosen = null;
        ui.BeginPanel("palette", at);
        var last = Recent();
        if (last.Count > 0 && ui.Section("USED LAST"))
            foreach (string key in last) if (ui.Item(NameOf(key), key == held, help: key)) chosen = key;
        chosen = Lines() ?? chosen;
        ui.EndPanel();
        return chosen;
    }

    /// <summary>The lines of the tree in sight; the prefab clicked, or null.</summary>
    string Lines()
    {
        string chosen = null, folder = null;
        var lines = prefabs.Lines;
        var (first, end) = ui.Rows(lines.Count);
        for (int i = first; i < end; i++)
        {
            var line = lines[i];
            bool unsaved = line.Key != null && unsavedPrefab(line.Key);
            var (pressed, toggled) = ui.Branch(line.Name, line.Depth, line.Branches, line.Open, line.Key != null ? line.Key == held : !prefabs.Files && line.Folder == prefabs.At,
                unsaved ? EditorUi.Amber : EditorUi.Ink, false, line.Key != null ? "" : line.Count.ToString(), help: line.Key ?? line.Folder);
            if (line.Key != null) { if (pressed) chosen = line.Key; }
            // (with only folders a click looks into one; its sign opens it)
            else if (toggled || pressed && prefabs.Files) folder = line.Folder;
            else if (pressed) { prefabs.At = prefabs.At == line.Folder ? "" : line.Folder; Keep(); }
        }
        ui.RowsAfter(lines.Count - end);
        if (folder != null) { prefabs.Toggle(folder); Keep(); }
        return chosen;
    }

    string Tiles(Rectangle at)
    {
        int tree = Math.Min(at.Height / 3, ui.Row * (prefabs.Lines.Count + 1) + 12);
        ui.BeginPanel("palette folders", new Rectangle(at.X, at.Y, at.Width, tree));
        Lines();
        ui.EndPanel();
        // (nothing chosen or looked for: those used last, not the first of thousands)
        IReadOnlyList<string> shown = prefabs.At.Length == 0 && prefabs.Search.Length == 0 && Recent().Count > 0 ? recent : prefabs.Found;
        ui.BeginPanel("palette tiles " + prefabs.At, new Rectangle(at.X, at.Y + tree, at.Width, at.Height - tree));
        int clicked = ui.Tiles(shown.Count, ui.Row * 5, i =>
        {
            string key = shown[i];
            return new(Pictures.Of(project.Prefabs.PathOf(key)), "prefab", NameOf(key), key == held, unsavedPrefab(key) ? EditorUi.Amber : null, key);
        });
        ui.EndPanel();
        return clicked >= 0 ? shown[clicked] : null;
    }
}
