using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Editor;

/// <summary>
/// An open scene: an <see cref="EntityDocument"/> over a <see cref="SceneSource"/>, whose parts are the scene's files. An
/// entity under the root is in the file it belongs to by where it stands and by its layer; it goes to another, with all
/// below it, when a change is finished.
/// </summary>
public sealed partial class SceneDocument : EntityDocument
{
    readonly SceneSource source;
    readonly string folder;
    /// <summary>The file each of the root's children is in, as of the last step.</summary>
    readonly Dictionary<int, string> home = new();
    readonly HashSet<string> touchedFiles = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<int> touchedTops = new();
    bool touchedAll;
    /// <summary>What the files depend on besides the entities in them, as of the last step.</summary>
    (float CellSize, LocalTransform Place) cutBy;
    int nextId;
    readonly SortedDictionary<string, List<int>> files = new(Comparer<string>.Create(Compare));
    int grouped = -1;
    /// <summary>The terrains the scene has stood on since it was opened, by their folder; null for one that could not be read.</summary>
    readonly Dictionary<string, (TerrainDocument Document, string Problem)> terrains = new(StringComparer.OrdinalIgnoreCase);
    (TerrainDocument Document, string Problem) terrain;
    int terrainAt = -1;
    /// <summary>Where tiles left unsaved the last time are, until the terrain is opened.</summary>
    string pendingTerrain;

    public override EcsWorld World => source.World;
    public override int Root => source.Root;
    public float CellSize => source.CellSize;
    /// <summary>A prefab it may nest was saved: <see cref="EntityDocument.Refresh"/> before it is shown.</summary>
    public bool Stale { get; set; }

    /// <param name="unsaved">A folder with changes left from the last time (<see cref="KeepPending"/>), or null.</param>
    /// <param name="all">All cells are loaded and stay; else <see cref="Stream"/> loads those near the view.</param>
    public SceneDocument(EditorProject project, string key, string unsaved = null, bool all = true) : base(project, key)
    {
        everything = all;
        looks = project.KeptView<SceneLooks>(LooksName);
        folder = FolderOf(project.Scenes, key);
        source = File.Exists(Path.Combine(folder, SceneSource.MainFile)) ? SceneSource.Open(folder, project.Prefabs) : SceneSource.Create(folder, project.Prefabs);
        // (a new one has no file yet: there is something to save)
        if (source.SavedText(SceneSource.MainFile) is { } written) Read(SceneSource.MainFile, written);
        else Now(SceneSource.MainFile, source.Texts([SceneSource.MainFile])[SceneSource.MainFile]);
        cutBy = CutBy();
        nextId = source.NextId;
        // (what is right under the root in scene.json, and may belong in a cell)
        var tops = new List<int>();
        foreach (int id in World.ChildrenOf(Root)) tops.Add(id);
        Took(SceneSource.MainFile, tops);
        foreach (string layer in source.Layers.Concat(source.LayersInCells.SelectMany(source.PartsOverridden)).ToArray()) Load(SceneSource.FileOfLayer(layer));
        if (!Streams) LoadCells(source.Cells.ToArray());
        settled = Revision;
        if (unsaved != null)
        {
            pendingTerrain = Path.Combine(unsaved, TerrainFolder);
            Need(SceneSource.FilesOf(unsaved));
            source.Restore(SceneSource.FilesOf(unsaved).ToDictionary(f => f, f => File.ReadAllText(Path.Combine(unsaved, f))));
            if (source.CellSize != source.CellSizeOfFiles) LoadCells(source.Cells.ToArray());
            Rehome();
            touchedAll = true;
            Revision++;
        }
        Select([]);
    }

    public static string FolderOf(string scenes, string key) => Path.Combine(scenes, key.Replace('/', Path.DirectorySeparatorChar));

    IEnumerable<KeyValuePair<string, string>> FromSource() =>
        current.Keys.Select(p => KeyValuePair.Create(p, source.SavedText(p))).Where(t => t.Value != null).ToArray();

    void Rehome()
    {
        home.Clear();
        foreach (int id in World.ChildrenOf(Root)) home[id] = source.FileOf(id);
        cutBy = CutBy();
        nextId = source.NextId;
        grouped = -1;
    }

    (float, LocalTransform) CutBy() => (source.CellSize, World.Have<LocalTransform>(Root) ? World.Get<LocalTransform>(Root) : default);

    // ---------------------------------------------------------------- reading
    public override SourceNode NodeOf(int id) => source.NodeOf(id);

    public override int Find(string path)
    {
        int cut = path.IndexOf('/');
        if (!int.TryParse(cut < 0 ? path : path[..cut], out int own) || source.Find(own) is not (> 0 and var id)) return 0;
        if (cut < 0) return id;
        foreach (int below in World.DescendantsOf(id)) if (source.NodeOf(below).Path == path) return below;
        return 0;
    }

    /// <summary>The entity a game knows by its stable id (<see cref="FromScene"/>), or 0 when it is not loaded.</summary>
    public int FindStable(int stable)
    {
        foreach (int id in World.DescendantsOf(Root)) if (source.StableIdOf(id) == stable) return id;
        return 0;
    }

    static int Compare(string a, string b) => (a != SceneSource.MainFile, a).CompareTo((b != SceneSource.MainFile, b));

    /// <summary>The root's children by the file they are in, scene.json's first; its root is not among them.</summary>
    public IReadOnlyDictionary<string, List<int>> Files()
    {
        if (grouped == Revision) return files;
        grouped = Revision;
        files.Clear();
        files[SceneSource.MainFile] = new();
        foreach (string layer in current.Where(p => p.Value != null).Select(p => p.Key)) files.TryAdd(layer, new());
        foreach (int id in World.ChildrenOf(Root))
        {
            // (what nests a layer is kept in scene.json, and shown as the layer)
            string file = NodeOf(id).Layer ?? home.GetValueOrDefault(id) ?? SceneSource.MainFile;
            if (!files.TryGetValue(file, out var list)) files[file] = list = new();
            list.Add(id);
        }
        return files;
    }

    // ---------------------------------------------------------------- the terrain
    /// <summary>Where a new terrain goes, in the scene's folder.</summary>
    const string TerrainFolder = "terrain";

    /// <summary>The terrain of the first <see cref="TerrainRef"/>; null without one. In a scene loaded by its cells its tiles come and go with the view too.</summary>
    public TerrainDocument Terrain { get { LookAtTerrain(); return terrain.Document; } }
    /// <summary>Why the terrain named could not be read, or null.</summary>
    public string TerrainProblem { get { LookAtTerrain(); return terrain.Problem; } }

    void LookAtTerrain()
    {
        if (terrainAt == Revision) return;
        terrainAt = Revision;
        terrain = default;
        foreach (int id in All())
        {
            if (!World.Have<TerrainRef>(id) || World.Get<TerrainRef>(id).Folder is not { IsEmpty: false } folder) continue;
            string key = folder.ToString();
            if (!terrains.TryGetValue(key, out terrain))
            {
                try { terrain.Document = TerrainDocument.Open(project.Content, key, pendingTerrain, streams: Streams); pendingTerrain = null; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { terrain.Problem = e.Message; }
                terrains[key] = terrain;
            }
            return;
        }
    }

    /// <summary>Makes flat ground for a scene that has none, kept in its folder once it is saved, and names it on the root.</summary>
    public void NewTerrain(TerrainSettings settings, int across)
    {
        if (Terrain != null) throw new InvalidOperationException("the scene has a terrain");
        string key = Path.GetRelativePath(project.Content, Path.Combine(folder, TerrainFolder)).Replace('\\', '/');
        if (key.StartsWith("..", StringComparison.Ordinal)) throw new InvalidOperationException($"{folder} is not under {project.Content}, where a terrain is looked for");
        terrains[key] = (TerrainDocument.New(project.Content, key, settings, across), null);
        Set(Root, project.Components.Find(nameof(TerrainRef)), new TerrainRef { Folder = key });
    }

    /// <summary>
    /// The terrain was changed: a step, in which the entities with a <see cref="GroundSnap"/> where its heights changed are put back on
    /// the ground. Returns how many moved.
    /// </summary>
    public int Stroke(TerrainStep step)
    {
        if (step == null) return 0;
        Changed(step);
        var ground = step.Ground().ToArray();
        var now = Terrain.Terrain;
        // (the surface goes with a sample as far as the next one)
        float reach = now.Settings.Spacing;
        int moved = 0;
        if (ground.Length == 0) return 0;
        if (CellSize > 0)
            LoadCells(source.Cells.Where(c => Array.Exists(ground, g => (c.X + 1) * CellSize >= g.X0 - reach && c.X * CellSize <= g.X1 + reach && (c.Z + 1) * CellSize >= g.Z0 - reach && c.Z * CellSize <= g.Z1 + reach)).ToArray());
        foreach (int id in All().ToArray())
        {
            // (what a tool put there the tool puts on the new ground)
            if (!World.Have<GroundSnap>(id) || IsFixed(id)) continue;
            var was = World.Get<WorldTransform>(id); var at = was;
            if (!Array.Exists(ground, g => at.Position.X >= g.X0 - reach && at.Position.X <= g.X1 + reach && at.Position.Z >= g.Z0 - reach && at.Position.Z <= g.Z1 + reach)) continue;
            // (it may stand just over the border of a tile that is not loaded)
            Terrain.Has(at.Position.X, at.Position.Z);
            if (!GroundSeat.TrySeat(now, in World.Get<GroundSnap>(id), ref at)) continue;
            if (MathF.Abs(at.Position.Y - was.Position.Y) < 1e-4f && MathF.Abs(System.Numerics.Quaternion.Dot(at.Rotation, was.Rotation)) > 1 - 1e-6f) continue;
            Place(id, in at);
            moved++;
        }
        return moved;
    }

    public override bool Dirty => base.Dirty || Terrain is { Dirty: true };

    // ---------------------------------------------------------------- changing
    protected override void Moved(int id) => Transforms.Update(World, id);

    protected override void Touched(int id)
    {
        while (id != Root && World.ParentOf(id) is var up && up != Root) id = up;
        if (id == Root || NodeOf(id).Inside) { touchedFiles.Add(SceneSource.MainFile); return; }
        touchedTops.Add(id);
        if (home.TryGetValue(id, out string file)) touchedFiles.Add(file);
    }

    protected override Dictionary<string, string> TakeTouched()
    {
        if (!CutBy().Equals(cutBy))
        {
            // (cut up anew: everything goes to another file)
            touchedAll = true;
            LoadCells(source.Cells.ToArray());
        }
        if (touchedAll) foreach (int id in World.ChildrenOf(Root)) TidyLayer(id);
        else foreach (int id in touchedTops) if (World.IsIdValid(id)) TidyLayer(id);
        if (touchedAll)
        {
            touchedFiles.UnionWith(current.Keys);
            Rehome();
            touchedFiles.UnionWith(home.Values);
            Need(touchedFiles.ToArray());
        }
        else
            foreach (int id in touchedTops)
            {
                home.Remove(id);
                if (!World.IsIdValid(id) || World.ParentOf(id) != Root) continue;
                string file = home[id] = source.FileOf(id);
                touchedFiles.Add(file);
                // (over the border of a cell that is not loaded: with what it has, or the step would take its file for empty)
                Load(file);
            }
        if (source.NextId != nextId) touchedFiles.Add(SceneSource.MainFile);
        nextId = source.NextId;
        var texts = source.Texts(touchedFiles);
        touchedFiles.Clear(); touchedTops.Clear();
        touchedAll = false;
        grouped = -1;
        return texts;
    }

    /// <summary>A layer is a file's name: what cannot be in one becomes a line.</summary>
    void TidyLayer(int id)
    {
        if (!World.Have<SceneLayer>(id)) return;
        ref var layer = ref World.Get<SceneLayer>(id).Name;
        string name = layer.ToString(), tidy = SceneSource.LayerName(name);
        // (in a file a tool writes it would be lost)
        if (source.IsGenerated(tidy) && (home.GetValueOrDefault(id) is not { } file || !tidy.Equals(SceneSource.WholeLayer(SceneSource.LayerOf(file)), StringComparison.OrdinalIgnoreCase))) { World.Remove<SceneLayer>(id); return; }
        if (tidy != name) layer = tidy;
    }

    protected override Dictionary<string, string> Restore(Dictionary<string, string> texts)
    {
        source.Restore(texts);
        Rehome();
        return source.Texts(texts.Keys);
    }

    protected override List<List<PrefabNode>> Branches(List<int> tops) => tops.ConvertAll(source.BranchOf);

    protected override List<string> Make(List<(int Parent, List<PrefabNode> Branch)> branches)
    {
        var made = new List<string>();
        foreach (var (parent, branch) in branches)
        {
            int id = source.Add(branch, parent);
            Touched(id);
            made.Add(NodeOf(id).Path);
        }
        return made;
    }

    protected override void Take(List<int> tops)
    {
        foreach (int id in tops) { Touched(id); source.Delete(id); }
    }

    protected override void Replace(int id, PrefabNode node)
    {
        Touched(id);
        Touched(source.Replace(id, node));
    }

    protected override bool StaysHere(string component) => component is nameof(SceneLayer) or nameof(SymmetryOf);

    // ---------------------------------------------------------------- the files
    public override (bool Done, string Say) Save(bool force)
    {
        Settle();
        if (!Dirty) return (true, $"{Key}: nothing to save");
        var ground = Terrain is { Dirty: true } changed ? changed : null;
        if (!force && source.ChangedOutside(Unsaved).Concat(ground?.ChangedOutside() ?? []).ToList() is { Count: > 0 } others)
            return (false, $"{string.Join(", ", others)} of {Key} changed outside the editor: SAVE again to overwrite, or RELOAD"
                + (ground is { HasHand: true } ? " (over ground that was generated anew SAVE keeps the ground that is shown, as edits by hand)" : ""));
        IReadOnlyList<string> written;
        int tiles = 0;
        // (the ground first: the scene names it)
        try { tiles = ground?.Save() ?? 0; written = source.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Saved(FromSource()); return (false, "not saved: " + e.Message); }
        foreach (string part in current.Keys.Union(written).ToArray()) current[part] = source.SavedText(part);
        Saved(FromSource());
        Rehome();
        return (true, $"saved {Key}: {string.Join(", ", ground == null ? written : [.. written, $"the terrain ({tiles} tiles)"])}");
    }

    public override string Reload()
    {
        Settle();
        if (!File.Exists(Path.Combine(folder, SceneSource.MainFile))) return "no file yet";
        var selected = Selection.ToArray();
        source.Reload(all: !Streams);
        // (the files are cut up as they say)
        cutBy = CutBy();
        touchedAll = true;
        Revision++;
        problems.Clear();
        Select(selected);
        // (one that could not be read is tried again)
        foreach (var (key, _) in terrains.Where(t => t.Value.Document == null).ToArray()) terrains.Remove(key);
        terrainAt = -1;
        Changed(Terrain?.Reload());
        Settle();
        Saved(FromSource());
        return "read " + folder;
    }

    public override bool Uses(string prefab)
    {
        foreach (int id in All()) if (NodeOf(id).Prefab == prefab) return true;
        return source.NestsWith(prefab);
    }

    public override void Refresh()
    {
        Settle();
        var selected = Selection.ToArray();
        source.Refresh();
        Stale = false;
        Reread(selected);
    }

    void Reread(string[] selected)
    {
        foreach (var (part, text) in source.Texts()) current[part] = text;
        Saved(FromSource());
        Rehome();
        settled = ++Revision;
        Select(selected);
    }

    /// <summary>A prefab got another key; the scene's files are changed already.</summary>
    public void Renamed(string old, string now)
    {
        Settle();
        Rename(old, now);
        source.Rewritten(text => PrefabFiles.Renamed(text, old, now));
        if (!Uses(old)) return;
        var selected = Selection.ToArray();
        source.Restore(current);
        Reread(selected);
    }

    /// <summary>Writes what is not saved into a folder, for the next start, in place of what is there. False: there was nothing.</summary>
    public bool KeepPending(string to)
    {
        Settle();
        DropPending(to);
        if (!Dirty) return false;
        // (scene.json always: without it the folder is no scene)
        foreach (string part in Unsaved.Append(SceneSource.MainFile).Distinct())
            PrefabFile.SaveText(Path.Combine(to, part), current.GetValueOrDefault(part) ?? new PrefabFile().ToText());
        if (Terrain is { Dirty: true } ground) ground.KeepPending(Path.Combine(to, TerrainFolder));
        return true;
    }

    /// <summary>Deletes the files <see cref="KeepPending"/> wrote.</summary>
    public static void DropPending(string at)
    {
        foreach (string file in SceneSource.FilesOf(at)) File.Delete(Path.Combine(at, file));
        if (Directory.Exists(Path.Combine(at, TerrainFolder))) Directory.Delete(Path.Combine(at, TerrainFolder), true);
    }
}
