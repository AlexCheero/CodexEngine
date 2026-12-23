using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Streaming;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>How a scene is shown, kept beside the project and not in the scene: the layers hidden and locked, how far it is loaded.</summary>
public sealed class SceneLooks
{
    public const float DefaultReach = 300;
    public HashSet<string> Hidden { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Locked { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>How far from the view cells are loaded, in metres.</summary>
    public float Reach { get; set; } = DefaultReach;
    /// <summary>Beyond them the bake's far cells are shown.</summary>
    public bool Far { get; set; } = true;
}

// Which of a scene's files are loaded: scene.json and the layers always, the cells near the view. And the layers.
public sealed partial class SceneDocument
{
    /// <summary>Reads cells on the streamer's threads and hands them to the document. What is taken out again the document decides itself.</summary>
    sealed class Cells(SceneDocument document) : ICellSource<(SceneSource.Reading[] Read, string Problem)>
    {
        public bool Exists(CellKey key) => document.source.Cells is List<(int X, int Z)> all && all.BinarySearch((key.X, key.Z)) >= 0 && !document.source.IsLoaded(key.X, key.Z);

        public (SceneSource.Reading[], string) Load(CellKey key, CancellationToken cancel)
        {
            // (what is loaded already is left alone when it is taken up)
            try { return (document.source.FilesIn(key.X, key.Z).Select(document.source.ReadFile).ToArray(), null); }
            catch (Exception e) when (Expected(e)) { return (null, e.Message); }
        }

        public int Activate(CellKey key, (SceneSource.Reading[] Read, string Problem) cell)
        {
            if (cell.Read != null) document.TakeCell(key.X, key.Z, cell.Read);
            else document.problems[(key.X, key.Z)] = cell.Problem;
            return 1;
        }

        public void Deactivate(CellKey key, (SceneSource.Reading[] Read, string Problem) cell) => document.problems.Remove((key.X, key.Z));
        public void Discard(CellKey key, (SceneSource.Reading[] Read, string Problem) cell) { }
    }

    static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or System.Text.Json.JsonException;

    /// <summary>All cells stay loaded.</summary>
    readonly bool everything;
    WorldStreamer<(SceneSource.Reading[], string)> streamer;
    /// <summary>The cells that could not be read, and why.</summary>
    readonly Dictionary<(int X, int Z), string> problems = new();
    readonly StreamingFocus[] foci = new StreamingFocus[2];
    readonly SceneLooks looks;

    string LooksName => "scenes/" + Key;

    /// <summary>Only the cells near the view are loaded (<see cref="Stream"/>).</summary>
    public bool Streams => !everything && source.CellSize > 0 && source.CellSize == source.CellSizeOfFiles;

    public IReadOnlyList<(int X, int Z)> AllCells => source.Cells;
    public bool IsLoaded(int x, int z) => source.IsLoaded(x, z);
    public bool IsUnsaved(int x, int z) => Unsaved.Contains(SceneSource.FileOfCell(x, z));
    /// <summary>How many cells could not be read.</summary>
    public int Problems => problems.Count;
    public string ProblemOf(int x, int z) => problems.GetValueOrDefault((x, z));
    /// <summary>Cells near the view are still being read.</summary>
    public bool Loading => Terrain is { Loading: true } || Streams && (streamer == null || streamer.Stats is { Queued: > 0 } or { Loading: > 0 } or { Loaded: > 0 });

    /// <summary>How far from the view cells are loaded, in metres.</summary>
    public float Reach { get => looks.Reach; set { if (value == looks.Reach) return; looks.Reach = value; KeepLooks(); } }

    void KeepLooks() => project.KeepView(LooksName, looks);

    // ---------------------------------------------------------------- loading
    /// <summary>A file read: its topmost entities are there and what they say is what is saved.</summary>
    void Took(string file, IReadOnlyList<int> tops)
    {
        if (file != SceneSource.MainFile) Read(file, source.SavedText(file));
        List<string> strays = null;
        foreach (int id in tops)
            if ((home[id] = source.FileOf(id)) is var its && !its.Equals(file, StringComparison.OrdinalIgnoreCase)) (strays ??= [file]).Add(its);
        grouped = -1;
        Looks();
        if (strays == null) return;
        // (some belong in other files, by the hand or the tool that wrote this one: a change not saved, in both)
        Need(strays);
        foreach (var (part, text) in source.Texts(strays.Distinct(StringComparer.OrdinalIgnoreCase).ToArray())) Now(part, text);
    }

    /// <summary>Loads a file that is there and not loaded.</summary>
    void Load(string file)
    {
        if (file == SceneSource.MainFile || current.ContainsKey(file)) return;
        if (source.HasFile(file) && !source.IsFileLoaded(file)) Took(file, source.LoadFile(file));
    }

    protected override void Need(IEnumerable<string> parts) { foreach (string part in parts) Load(part); }

    /// <summary>Loads cells now, without waiting for the view to come near. They stay while something in them is selected or not saved, or near the view.</summary>
    public void LoadCells(IEnumerable<(int X, int Z)> cells) { foreach (var (x, z) in cells) foreach (string file in source.FilesIn(x, z).ToArray()) Load(file); }

    /// <summary>Loads the cell a place is in.</summary>
    public void LoadAt(N.Vector3 at) { if (CellSize > 0) LoadCells([((int)MathF.Floor(at.X / CellSize), (int)MathF.Floor(at.Z / CellSize))]); }

    /// <summary>Loads the file an entity is in, by its own id in the scene.</summary>
    public void LoadFile(string file) => Load(file);

    void TakeCell(int x, int z, SceneSource.Reading[] read)
    {
        try
        {
            foreach (var file in read) if (!source.IsFileLoaded(file.File)) Took(file.File, source.Take(file));
            problems.Remove((x, z));
        }
        catch (Exception e) when (Expected(e)) { problems[(x, z)] = e.Message; }
    }

    /// <summary>
    /// Once a frame with nothing held: takes up the cells read since, asks for those near the eye and what it looks at, and lets
    /// go of those far away with nothing in them that is selected or not saved.
    /// </summary>
    public void Stream(N.Vector3 eye, N.Vector3 target)
    {
        if (Revision != settled) return;
        Terrain?.Stream(eye, target, looks.Reach);
        if (!Streams) { StopCells(); CloseFar(); return; }
        float unload = looks.Reach * 1.15f + CellSize * .25f;
        if (streamer == null || streamer.Settings.Levels[0] is var ring && (ring.CellSize != CellSize || ring.LoadRadius != looks.Reach))
        {
            StopCells();
            streamer = new(new Cells(this), new StreamingSettings { Levels = [new(CellSize, looks.Reach, unload)], Lookahead = 0 });
        }
        foci[0] = new(eye, default); foci[1] = new(target, default);
        streamer.Update(foci);
        LetGo(eye, target, unload + 1);
        // (last: what came or went just now is hidden or shown there at once)
        ShowFar(eye, target);
    }

    /// <summary>Takes one cell out of those farther than <paramref name="far"/> that can go.</summary>
    void LetGo(N.Vector3 eye, N.Vector3 target, float far)
    {
        HashSet<string> held = null;
        foreach (var cell in source.Cells)
        {
            if (!source.IsPartlyLoaded(cell.X, cell.Z) || Math.Min(Away(cell, eye), Away(cell, target)) <= far) continue;
            // (a part of a layer the scene has changes to stays)
            var loaded = source.FilesIn(cell.X, cell.Z).Where(f => source.IsFileLoaded(f) && (SceneSource.LayerOf(f) is not { } part || source.OverrideOf(part) == 0)).ToArray();
            if (loaded.Length == 0 || loaded.Any(Unsaved.Contains)) continue;
            if (held == null)
            {
                held = new(StringComparer.OrdinalIgnoreCase);
                foreach (int id in Picked()) if (TopOf(id) is not 0 and var top && home.TryGetValue(top, out string its)) held.Add(its);
            }
            if (loaded.Any(held.Contains)) continue;
            foreach (string file in loaded)
            {
                var tops = Files().GetValueOrDefault(file) ?? [];
                foreach (int id in tops) home.Remove(id);
                source.Unload(file, tops);
                Forget(file);
            }
            grouped = -1;
            Looks();
            return;
        }
    }

    float Away((int X, int Z) cell, N.Vector3 p)
    {
        float size = CellSize, dx = Math.Max(0, Math.Max(cell.X * size - p.X, p.X - (cell.X + 1) * size)), dz = Math.Max(0, Math.Max(cell.Z * size - p.Z, p.Z - (cell.Z + 1) * size));
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>The scene is no longer shown: what is loaded stays.</summary>
    public void StopStreaming()
    {
        StopCells();
        CloseFar();
        foreach (var (ground, _) in terrains.Values) ground?.StopStreaming();
    }

    // ---------------------------------------------------------------- what is seen beyond them
    /// <summary>What the bake made to be seen from far away, shown where nothing is loaded; null: there is none, or it is switched off.</summary>
    public FarView Far { get; private set; }
    /// <summary>Why there is none, or null.</summary>
    public string FarProblem { get; private set; }
    /// <summary>The far cells are shown, where there are any. Remembered with the scene's other looks.</summary>
    public bool ShowsFar { get => looks.Far; set { if (value == looks.Far) return; looks.Far = value; KeepLooks(); if (!value) CloseFar(); } }
    DateTime farBaked;
    long farLooked;

    /// <summary>A bake that came or went is looked for now and then.</summary>
    void ShowFar(N.Vector3 eye, N.Vector3 target)
    {
        if (!looks.Far) { CloseFar(); return; }
        if (farLooked == 0 || Environment.TickCount64 - farLooked > 2000)
        {
            farLooked = Environment.TickCount64;
            string baked = project.BakedOf(Key);
            var time = FarView.TimeOf(baked);
            if (time != farBaked || Far != null && Far.Reach != looks.Reach)
            {
                CloseFar();
                farBaked = time; farLooked = Environment.TickCount64;
                try { Far = FarView.Open(this, baked, folder, project.Prefabs); }
                catch (Exception e) when (Expected(e)) { FarProblem = e.Message; }
            }
        }
        Far?.Update(eye, target);
    }

    void CloseFar() { Far?.Dispose(); Far = null; FarProblem = null; farBaked = default; farLooked = 0; }

    /// <summary>One of the scene's files is here: what stands in it is shown as it is now.</summary>
    internal bool IsShown(string file) => source.IsFileLoaded(file) || !source.HasFile(file) || SceneSource.LayerOf(file) is { } layer && IsHidden(layer);
    /// <summary>Something of the cell is here.</summary>
    internal bool IsPartlyLoaded(int x, int z) => source.IsPartlyLoaded(x, z);
    /// <summary>The numbers a bake knows the loaded entities by.</summary>
    internal void StableIds(HashSet<int> into) { into.Clear(); foreach (int id in All()) into.Add(source.StableIdOf(id)); }

    /// <summary>
    /// Where a ray meets the ground: that which is loaded, or else what the far cells show of it, a little off what is there once it is loaded.
    /// </summary>
    /// <param name="holes">It goes through open holes in what is loaded.</param>
    public bool TryGround(N.Vector3 from, N.Vector3 way, float distance, out N.Vector3 at, bool holes = true)
    {
        at = default;
        if (Terrain?.Terrain is not { } ground) return false;
        bool near = ground.TryRaycast(from, way, distance, out at, holes);
        if (Far == null || !Far.TryRaycast(from, way, near ? N.Vector3.Distance(from, at) : Math.Max(distance, Far.Extent), out var far) || ground.Covers(far.X, far.Z)) return near;
        at = far;
        return true;
    }

    void StopCells() { streamer?.Dispose(); streamer = null; }

    // ---------------------------------------------------------------- the layers
    /// <summary>The one right under the root that an entity is or hangs below; 0 for the root.</summary>
    int TopOf(int id)
    {
        if (id == Root) return 0;
        while (World.ParentOf(id) is var up && up != Root) id = up;
        return id;
    }

    /// <summary>The layers there are: those in one file, loaded with the scene, and those a tool cut into cells, which come with the cells.</summary>
    public IEnumerable<string> Layers => Files().Keys.Select(SceneSource.LayerOf).Where(l => l != null && !l.Contains('/')).Concat(source.LayersInCells);
    /// <summary>The layer is cut into cells: what is said of changes to it is for each of its parts by itself.</summary>
    public bool IsInCells(string layer) => source.LayersInCells.Contains(layer);
    /// <summary>The parts of such a layer that the scene keeps changes to.</summary>
    public IEnumerable<string> PartsOverridden(string layer) => source.PartsOverridden(layer);
    /// <summary>The layer an entity is in, or its part of one cut into cells (name/x_z), or null.</summary>
    public string LayerOf(int id) => TopOf(id) is not 0 and var top && (NodeOf(top).Layer ?? home.GetValueOrDefault(top)) is { } file ? SceneSource.LayerOf(file) : null;

    public bool IsHidden(string layer) => looks.Hidden.Contains(SceneSource.WholeLayer(layer));
    public bool IsLocked(string layer) => looks.Locked.Contains(SceneSource.WholeLayer(layer));
    public void Hide(string layer, bool on) => Mark(looks.Hidden, layer, on);
    public void Lock(string layer, bool on) => Mark(looks.Locked, layer, on);

    void Mark(HashSet<string> marked, string layer, bool on)
    {
        if (!(on ? marked.Add(layer) : marked.Remove(layer))) return;
        KeepLooks();
        Looks();
        // (what is hidden or locked is not left in the hand)
        if (on) Select(Selection.Where(p => Find(p) is not 0 and var id && !string.Equals(SceneSource.WholeLayer(LayerOf(id)), layer, StringComparison.OrdinalIgnoreCase)).ToArray());
    }

    public override string Locked(int id) => LayerOf(id) is not { } layer ? null
        : IsLocked(layer) ? $"nothing done: the layer {layer} is locked"
        : IsFixed(id) ? $"nothing done: the layer {layer} is generated. OVERRIDE HERE keeps changes to it in this scene"
        : id == source.OverrideOf(layer) ? $"nothing done: this is the whole layer {layer}. What is in it can be changed and deleted one by one"
        : null;

    /// <summary>New entities cannot go to a layer.</summary>
    void Into(string layer)
    {
        if (IsLocked(layer)) throw new InvalidOperationException($"nothing done: the layer {layer} is locked");
        if (source.IsGenerated(layer)) throw new InvalidOperationException($"nothing done: the layer {layer} is generated, what is put in it would be lost");
    }

    public override IEnumerable<int> Shown(bool pick = false)
    {
        if (looks.Hidden.Count == 0 && (!pick || looks.Locked.Count == 0)) return All();
        return Some();
        IEnumerable<int> Some()
        {
            yield return Root;
            foreach (var (file, tops) in Files())
            {
                if (SceneSource.LayerOf(file) is { } layer && (IsHidden(layer) || pick && IsLocked(layer))) continue;
                foreach (int top in tops)
                {
                    yield return top;
                    foreach (int id in World.DescendantsOf(top)) yield return id;
                }
            }
        }
    }

    // ---------------------------------------------------------------- generated layers
    /// <summary>A tool writes the layer's file: it is only looked at here, or <see cref="Override"/>n.</summary>
    public bool IsGenerated(string layer) => source.IsGenerated(layer);
    /// <summary>The scene keeps changes to the layer.</summary>
    public bool IsOverridden(string layer) => source.OverrideOf(layer) != 0;
    /// <summary>It is in a generated layer that the scene keeps no changes to.</summary>
    public bool IsFixed(int id) => LayerOf(id) is { } layer && source.IsGenerated(layer) && source.OverrideOf(layer) == 0;

    /// <summary>One of a generated layer's own entities, in a scene that keeps changes to it.</summary>
    public bool IsOverridable(int id) => source.IsOverridable(id);
    public override bool CanDelete(int id) => CanLeave(id) || source.IsOverridable(id);
    public override bool IsPart(int id) => NodeOf(id).Inside && !source.IsOverridable(id);
    protected override string Closed(int parent) => NodeOf(parent) is { Inside: true, Layer: not null }
        ? "nothing done: the tool may take what is in a generated layer away, with all that hangs under it" : null;

    /// <summary>
    /// Lets a generated layer be changed here: scene.json nests the layer's file as a prefab and keeps what is changed and
    /// deleted. Its file stays the tool's. A step to undo.
    /// </summary>
    public void Override(string layer) => Remade(() => source.Override(layer));

    /// <summary>Gives up all changes the scene has to a generated layer.</summary>
    public void DropOverrides(string layer) => Remade(() => source.DropOverrides(layer));

    /// <summary>The scene's root nodes are another, and what is in a layer is made anew: what was selected still is, by its id.</summary>
    void Remade(Action act)
    {
        Settle();
        // (paths change: an entity of a layer is below what nests it, or is not)
        var picked = Picked().ConvertAll(id => NodeOf(id) is { Inside: true, Layer: not null } n ? n.Path[(n.Path.IndexOf('/') + 1)..] : NodeOf(id).Path);
        act();
        Rehome();
        touchedFiles.Add(SceneSource.MainFile);
        Revision++;
        Select(picked.ConvertAll(PathHere));
    }

    /// <summary>The path an entity has now, from that in the file it was written in.</summary>
    string PathHere(string path)
    {
        int cut = path.IndexOf('/');
        int own = int.TryParse(cut < 0 ? path : path[..cut], out int number) ? source.Find(number) : 0;
        return own == 0 ? path : NodeOf(own).Path + (cut < 0 ? "" : path[cut..]);
    }

    /// <summary>Changes of nested prefabs and layers to entities these no longer have, in what is loaded: they do nothing, and are kept until let go.</summary>
    public IEnumerable<(int Id, PrefabChange Change)> LostOverrides()
    {
        foreach (int id in source.WithLost) foreach (var change in NodeOf(id).Lost) yield return (id, change);
    }

    public void DropLost(int id, PrefabChange change)
    {
        if (Locked(id) is { } why && id != source.OverrideOf(LayerOf(id) ?? "")) throw new InvalidOperationException(why);
        source.DropLost(id, change);
        Changed(id);
    }

    /// <summary>The entities of a generated layer deleted here, by their ids in it.</summary>
    public IReadOnlyList<string> DeletedOf(string layer) => source.OverrideOf(layer) is not 0 and var nest && NodeOf(nest).Gone is { } gone ? gone : [];
    public void PutBack(string layer, string id) => Remade(() => source.PutBack(layer, id));

    /// <summary>Puts what is selected, whole with what it hangs under, into a layer, or with an empty name out of its layer. Returns how many went.</summary>
    public int MoveToLayer(string name)
    {
        name = SceneSource.LayerName(name);
        var tops = Picked().Select(TopOf).Where(id => id != 0 && CanLeave(id)).Distinct().ToList();
        if (name.Length > 0) Into(name);
        tops.ForEach(Free);
        int moved = 0;
        foreach (int id in tops)
        {
            bool has = World.Have<SceneLayer>(id);
            if (name.Length == 0 ? !has : has && World.Get<SceneLayer>(id).Name == (Symbol)name) continue;
            if (name.Length == 0) World.Remove<SceneLayer>(id); else World.GetOrAddComponent<SceneLayer>(id).Name = name;
            Changed(id);
            moved++;
        }
        return moved;
    }
}
