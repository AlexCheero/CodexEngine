using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Runtime.Terrains;
using CodexEngine.Streaming;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>How a far cell stands to the scene it was baked from.</summary>
public enum FarAge
{
    /// <summary>It does not say what it was made from: an older bake, or one of a game's own.</summary>
    Unknown,
    /// <summary>It says so, and that is still being compared.</summary>
    Looking,
    Current,
    /// <summary>The scene's files under it are others than when it was baked, or something there is not saved.</summary>
    Old,
}

/// <summary>
/// The far cells of a scene's stock bake (<see cref="SceneFar"/>), shown beyond the cells an open scene has loaded. They are only looked at: nothing
/// in them is of the document. A piece shows while the file it was baked from is not loaded, and the ground of a tile while the tile is not; so nothing
/// is there twice, on borders too. It needs no window: <see cref="EntityPicture"/> draws it.
/// </summary>
public sealed class FarView : ICellSource<FarView.Cell>, IDisposable
{
    /// <summary>A far cell that is shown.</summary>
    public sealed class Cell
    {
        internal Cell(CellKey key, SceneCell baked, FarSources from) { Key = key; Baked = baked; From = from; Hidden = new bool[baked.Scenery.Length]; }
        /// <summary>Its level is the bake's, from 1 on.</summary>
        public readonly CellKey Key;
        public readonly SceneCell Baked;
        internal readonly FarSources From;
        /// <summary>For each piece of its scenery: something nearer shows it.</summary>
        public readonly bool[] Hidden;
        /// <summary>How many are not hidden.</summary>
        public int Shown { get; internal set; }
        internal bool Unsaved;
        internal bool? Older;
        public FarAge Age => Unsaved || Older == true ? FarAge.Old : From == null ? FarAge.Unknown : Older == null ? FarAge.Looking : FarAge.Current;
        /// <summary>Where it lies, in metres.</summary>
        public float X0 { get; internal init; }
        public float Z0 { get; internal init; }
        public float Side { get; internal init; }
        internal bool Holds(float x0, float z0, float x1, float z1) => x0 < X0 + Side && x1 > X0 && z0 < Z0 + Side && z1 > Z0;
    }

    readonly SceneDocument document;
    readonly SceneReader baked;
    readonly WorldStreamer<Cell> streamer;
    readonly StreamingFocus[] foci = new StreamingFocus[2];
    readonly List<Cell> cells = new();
    readonly HashSet<CellKey> there = new();
    readonly Terrain[] grounds;
    readonly Dictionary<(int Level, int X, int Z), int> held = new();
    readonly SourceStamps stamps;
    readonly HashSet<int> stable = new();
    (int Document, int Own) hiddenFor = (-1, -1);
    (int Unsaved, int Ground, Terrain Of, int Own) unsavedFor = (-1, -1, null, -1);
    Task<List<(Cell Cell, bool Older)>> looking;
    long lookedAt;
    int lookedFor = -1;

    /// <summary>When the bake in a folder was made; default: there is none.</summary>
    public static DateTime TimeOf(string folder) => new FileInfo(Path.Combine(folder, BakedFile)) is { Exists: true } file ? file.LastWriteTimeUtc : default;
    const string BakedFile = "scene.baked.json";

    /// <summary>What a bake has to show from far away, or null: nothing.</summary>
    /// <param name="scene">The folder of the scene's own files.</param>
    public static FarView Open(SceneDocument document, string folder, string scene, PrefabLibrary prefabs)
    {
        if (!SceneReader.IsThere(folder)) return null;
        var baked = new SceneReader(folder);
        return baked.FarLevels == 0 ? null : new FarView(document, baked, scene, prefabs);
    }

    FarView(SceneDocument document, SceneReader baked, string scene, PrefabLibrary prefabs)
    {
        this.document = document; this.baked = baked;
        stamps = new SourceStamps(scene, prefabs, document.Terrain?.Folder);
        // (tiles are left out by their numbers: they must be as large as the scene's)
        bool fits = baked.Ground != null && document.Terrain is { } terrain && terrain.Settings.TileSize == baked.Ground.TileSize;
        grounds = fits ? Enumerable.Range(1, baked.FarLevels).Select(l => new Terrain(baked.FarGroundSettings(l))).ToArray() : [];
        float x0 = 0, z0 = 0, x1 = 0, z1 = 0;
        for (int i = 0; i < document.AllCells.Count; i++)
        {
            var (x, z) = document.AllCells[i];
            if (i == 0) (x0, z0, x1, z1) = (x, z, x + 1, z + 1);
            else (x0, z0, x1, z1) = (Math.Min(x0, x), Math.Min(z0, z), Math.Max(x1, x + 1), Math.Max(z1, z + 1));
        }
        Reach = document.Reach;
        Extent = Math.Clamp(new N.Vector2(x1 - x0, z1 - z0).Length() * document.CellSize * 1.1f, 2000, 30000);
        // (each level as much farther as its cells are wider, the last one all there is)
        var levels = new StreamingLevel[baked.FarLevels];
        float wide = 1;
        for (int i = 0; i < levels.Length; i++)
        {
            wide *= baked.FarFactor;
            float load = i == levels.Length - 1 ? Extent : Math.Min(Extent, Reach * wide);
            levels[i] = new(baked.CellSize * wide, load, load * 1.1f + baked.CellSize * wide * .1f);
        }
        streamer = new(this, new StreamingSettings { Levels = levels, Origin = baked.Origin, Lookahead = 0, Workers = 2 });
    }

    /// <summary>The scene's <see cref="SceneDocument.Reach"/> it was made for.</summary>
    public float Reach { get; }
    /// <summary>How far it shows, in metres.</summary>
    public float Extent { get; }
    public List<Cell> Cells => cells;
    public bool Contains(Cell cell) => there.Contains(cell.Key) && cells.Contains(cell);
    /// <summary>The coarser grounds, the nearer level first; where the scene's own has a tile, or a nearer one of these, it is not to be drawn.</summary>
    public IReadOnlyList<Terrain> Grounds => grounds;
    /// <summary>Another number after each cell that came or went.</summary>
    public int Revision { get; private set; }
    /// <summary>What went wrong last, or null.</summary>
    public string Problem { get; private set; }
    public bool Loading => streamer.Stats is { Queued: > 0 } or { Loading: > 0 } or { Loaded: > 0 };
    /// <summary>The cells that show something and are out of date, and those of which it is not known.</summary>
    public (int Old, int Unknown) Aged
    {
        get
        {
            int old = 0, unknown = 0;
            foreach (var cell in cells) if (cell.Age == FarAge.Old) old++; else if (cell.Age == FarAge.Unknown) unknown++;
            return (old, unknown);
        }
    }

    // ---------------------------------------------------------------- the streamer's: its level 0 is the bake's 1
    static CellKey Own(CellKey key) => key with { Level = key.Level + 1 };
    bool ICellSource<Cell>.Exists(CellKey key) => baked.Exists(Own(key));

    Cell ICellSource<Cell>.Load(CellKey key, CancellationToken cancel)
    {
        var own = Own(key);
        var read = baked.Read(own);
        float side = baked.CellSize * MathF.Pow(baked.FarFactor, own.Level);
        return new Cell(own, read, FarSources.Of(read)) { X0 = baked.Origin.X + own.X * side, Z0 = baked.Origin.Y + own.Z * side, Side = side };
    }

    int ICellSource<Cell>.Activate(CellKey key, Cell cell)
    {
        cells.Add(cell); there.Add(cell.Key);
        if (grounds.Length > 0)
            foreach (var tile in cell.Baked.FarTiles)
            {
                // (one on a border is in both cells)
                var at = (cell.Key.Level, tile.X, tile.Z);
                if ((held[at] = held.GetValueOrDefault(at) + 1) > 1) continue;
                try { grounds[cell.Key.Level - 1].Add(tile); }
                catch (InvalidDataException e) { Problem = "the far ground: " + e.Message; }
            }
        Revision++;
        return 1;
    }

    void ICellSource<Cell>.Deactivate(CellKey key, Cell cell)
    {
        cells.Remove(cell); there.Remove(cell.Key);
        if (grounds.Length > 0)
            foreach (var tile in cell.Baked.FarTiles)
            {
                var at = (cell.Key.Level, tile.X, tile.Z);
                if (--held[at] > 0) continue;
                held.Remove(at);
                grounds[cell.Key.Level - 1].Remove(tile.X, tile.Z);
            }
        Revision++;
    }

    void ICellSource<Cell>.Discard(CellKey key, Cell cell) { }

    // ---------------------------------------------------------------- each frame
    /// <summary>Cells come and go with the view, and what is loaded of the scene is left out of them.</summary>
    public void Update(N.Vector3 eye, N.Vector3 target)
    {
        foci[0] = new(eye, default); foci[1] = new(target, default);
        streamer.Update(foci);
        if (hiddenFor != (document.Revision, Revision)) { hiddenFor = (document.Revision, Revision); Hide(); }
        var ground = document.Terrain;
        var unsaved = (document.UnsavedChanges, ground?.Terrain.Changes ?? 0, ground?.Terrain, Revision);
        if (unsavedFor != unsaved) { unsavedFor = unsaved; Unsaved(ground); }
        Compare();
    }

    void Hide()
    {
        bool known = true;
        foreach (var cell in cells) known &= cell.From != null;
        if (!known) document.StableIds(stable);
        Span<bool> shown = stackalloc bool[256];
        foreach (var cell in cells)
        {
            var scenery = cell.Baked.Scenery;
            int files = cell.From?.Files.Length ?? 0;
            if (files > shown.Length) shown = new bool[files];
            for (int f = 0; f < files; f++) shown[f] = document.IsShown(cell.From.Files[f].File);
            int at = 0;
            cell.Shown = 0;
            foreach (var home in cell.Baked.Homes)
            {
                bool nearer = Nearer(cell.Key.Level, home.X, home.Z);
                for (int k = 0; k < home.Count; k++, at++)
                {
                    ref readonly var piece = ref scenery[at];
                    cell.Hidden[at] = nearer || (cell.From != null ? shown[cell.From.FileOf[at]]
                        : stable.Contains(piece.StableId) || document.IsPartlyLoaded((int)MathF.Floor(piece.Center.X / document.CellSize), (int)MathF.Floor(piece.Center.Z / document.CellSize)));
                    if (!cell.Hidden[at]) cell.Shown++;
                }
            }
        }
    }

    /// <summary>A nearer level's cell is there over one of the nearest: it shows what is in that one.</summary>
    bool Nearer(int level, int x, int z)
    {
        for (int l = 1; l < level; l++)
        {
            x = Floor(x); z = Floor(z);
            if (there.Contains(new(x, z, l))) return true;
        }
        return false;

        int Floor(int a) => a >= 0 ? a / baked.FarFactor : -((-a + baked.FarFactor - 1) / baked.FarFactor);
    }

    void Unsaved(TerrainDocument ground)
    {
        foreach (var cell in cells) cell.Unsaved = false;
        float size = document.CellSize;
        foreach (string file in document.Unsaved) if (SceneSource.CellUnder(file) is var (x, z)) Mark(x * size, z * size, (x + 1) * size, (z + 1) * size);
        if (ground == null) return;
        size = ground.Settings.TileSize;
        foreach (var tile in ground.Terrain.Tiles) if (ground.IsUnsaved(tile.X, tile.Z)) Mark(tile.X * size, tile.Z * size, (tile.X + 1) * size, (tile.Z + 1) * size);

        void Mark(float x0, float z0, float x1, float z1) { foreach (var cell in cells) cell.Unsaved |= cell.Holds(x0, z0, x1, z1); }
    }

    /// <summary>Every few seconds, and when cells came: the files are compared with what the bake says of them, on another thread.</summary>
    void Compare()
    {
        if (looking != null)
        {
            if (!looking.IsCompleted) return;
            // (a file that is just being written: the next time)
            if (looking.IsCompletedSuccessfully) foreach (var (cell, older) in looking.Result) cell.Older = older;
            looking = null;
        }
        if (Environment.TickCount64 - lookedAt < (lookedFor != Revision ? 250 : 5000)) return;
        lookedAt = Environment.TickCount64; lookedFor = Revision;
        var from = cells.Where(c => c.From != null).ToArray();
        float size = document.CellSize;
        if (from.Length == 0) return;
        looking = Task.Run(() =>
        {
            stamps.Refresh();
            var found = new List<(Cell, bool)>();
            foreach (var cell in from) found.Add((cell, cell.From.IsOlderThan(stamps.Under(size, cell.X0, cell.Z0, cell.X0 + cell.Side, cell.Z0 + cell.Side))));
            return found;
        });
    }

    /// <summary>Where a ray first meets the far ground.</summary>
    public bool TryRaycast(N.Vector3 from, N.Vector3 way, float distance, out N.Vector3 at)
    {
        at = default;
        foreach (var ground in grounds) if (ground.TryRaycast(from, way, distance, out at)) return true;
        return false;
    }

    public void Dispose()
    {
        // (it reads only files: what it finds is nobody's any more)
        streamer.Dispose();
        cells.Clear(); there.Clear();
    }
}
