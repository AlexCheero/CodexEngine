using CodexEngine.Runtime;
using CodexEngine.Runtime.Terrains;
using CodexEngine.Streaming;
using N = System.Numerics;

namespace CodexEngine.Editor;

// Which of a terrain's tiles are loaded. In a scene loaded by its cells: those near the view, those with changes not saved, and what is needed
// for something that is done, which is loaded first (Need). Nothing is ever passed over because it is not loaded.
public sealed partial class TerrainDocument
{
    /// <summary>A tile as a worker read it.</summary>
    sealed record Loaded(TerrainTile Tile, byte[] Hash, int Version, string Problem);

    sealed class TileSource(TerrainDocument document) : ICellSource<Loaded>
    {
        public bool Exists(CellKey key) => document.CanLoad(key.X, key.Z);

        public Loaded Load(CellKey key, CancellationToken cancel)
        {
            try { return document.ReadTile(key.X, key.Z); }
            catch (Exception e) when (Expected(e)) { return new(null, null, 0, e.Message); }
        }

        public int Activate(CellKey key, Loaded read)
        {
            // (loaded meanwhile because it was needed)
            if (!document.CanLoad(key.X, key.Z)) { Discard(key, read); return 1; }
            if (read.Problem != null) { document.problems[(key.X, key.Z)] = read.Problem; return 1; }
            try
            {
                if (read.Version != document.version) { Discard(key, read); read = document.ReadTile(key.X, key.Z); }
                document.Take(read);
            }
            catch (Exception e) when (Expected(e)) { document.problems[(key.X, key.Z)] = e.Message; }
            return 1;
        }

        public void Deactivate(CellKey key, Loaded read) => document.problems.Remove((key.X, key.Z));
        public void Discard(CellKey key, Loaded read) { if (read.Tile != null) document.buffers.Return(read.Tile); }
    }

    static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException;

    bool streams;
    TerrainFiles files;
    /// <summary>Another number after each change of the files from here: what was read before is read again.</summary>
    volatile int version;
    /// <summary>Tiles are read on other threads, and written on this one while none is.</summary>
    readonly ReaderWriterLockSlim disk = new();
    readonly TerrainBuffers buffers = new();
    readonly Dictionary<(int X, int Z), string> problems = new();
    readonly StreamingFocus[] foci = new StreamingFocus[2];
    WorldStreamer<Loaded> streamer;

    /// <summary>Not all tiles need be loaded: <see cref="AllTiles"/> are all there are.</summary>
    public bool Streams => streams && files != null && (fitted == (files, Terrain) ? fit : (fit = Fits(files.Settings, (fitted = (files, Terrain)).Item2.Settings)));
    (TerrainFiles, Terrain) fitted;
    bool fit;

    /// <summary>The tiles there are, loaded or not.</summary>
    public IReadOnlyList<(int X, int Z)> AllTiles => Streams ? files.Tiles : Terrain.Tiles.Select(t => (t.X, t.Z)).Order().ToList();
    /// <summary>The tiles that could not be read, and why.</summary>
    public Dictionary<(int X, int Z), string> Problems => problems;
    public bool Loading => streamer != null && streamer.Stats is { Queued: > 0 } or { Loading: > 0 } or { Loaded: > 0 };

    /// <summary>A loaded tile has changes that are not saved.</summary>
    public bool IsUnsaved(int x, int z) => Terrain.Tile(x, z) is { } tile && Differs(tile);

    bool CanLoad(int x, int z) => Streams && Terrain.Tile(x, z) == null && files.Has(x, z);

    /// <summary>The files are others now.</summary>
    void Use(TerrainFiles now)
    {
        disk.EnterWriteLock();
        files = now; version++;
        disk.ExitWriteLock();
    }

    /// <summary>What is known of the files is read again, after they were written with the lock held.</summary>
    void Refresh()
    {
        try { if (OnDisk) files = new TerrainFiles(Folder); }
        catch (Exception e) when (Expected(e)) { problems[(0, 0)] = e.Message; }
        version++;
    }

    /// <summary>From any thread.</summary>
    Loaded ReadTile(int x, int z)
    {
        disk.EnterReadLock();
        try
        {
            var tile = files.Load(x, z, buffers);
            Terrain.Prepare(tile, buffers);
            return new(tile, Hash(tile), version, null);
        }
        finally { disk.ExitReadLock(); }
    }

    void Take(Loaded read)
    {
        try { Terrain.Add(read.Tile); }
        catch (InvalidDataException e) { throw new InvalidDataException($"{Key}, tile {read.Tile.X}_{read.Tile.Z}: {e.Message}. If the files were changed outside the editor: RELOAD", e); }
        var at = (read.Tile.X, read.Tile.Z);
        saved[at] = read.Hash;
        compared[at] = (ChangeOf(read.Tile), false);
        problems.Remove(at);
    }

    /// <summary>Loads a tile now if it is there and not loaded. Throws when it cannot be read.</summary>
    public void NeedTile(int x, int z) { if (CanLoad(x, z)) Take(ReadTile(x, z)); }

    /// <summary>The same for the tile a place is in, in metres.</summary>
    public void NeedAt(float x, float z)
    {
        if (!Streams) return;
        float size = Settings.TileSize;
        NeedTile((int)MathF.Floor(x / size), (int)MathF.Floor(z / size));
    }

    /// <summary>The same, and whether there is ground: what is wrong with its files is among the <see cref="Problems"/>.</summary>
    public bool Has(float x, float z)
    {
        try { NeedAt(x, z); }
        catch (Exception e) when (Expected(e)) { problems[((int)MathF.Floor(x / Settings.TileSize), (int)MathF.Floor(z / Settings.TileSize))] = e.Message; }
        return Terrain.Covers(x, z);
    }

    /// <summary>Loads the tiles that have a sample in a rectangle of the world's, first and last x and z: those that share one on their edge too.</summary>
    public void Need(int x0, int z0, int x1, int z1)
    {
        if (!Streams) return;
        int cells = Settings.TileSamples - 1;
        for (int z = FloorDiv(z0 - 1, cells); z <= FloorDiv(z1, cells); z++)
            for (int x = FloorDiv(x0 - 1, cells); x <= FloorDiv(x1, cells); x++) NeedTile(x, z);

        static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);
    }

    /// <summary>
    /// Once a frame while no stroke is made: takes up a tile read since, asks for those near the eye and what it looks at, and lets go of one
    /// that is far away and has nothing that is not saved.
    /// </summary>
    public void Stream(N.Vector3 eye, N.Vector3 target, float reach)
    {
        if (!Streams) { StopStreaming(); return; }
        float size = Settings.TileSize, unload = reach * 1.15f + size * .25f;
        if (streamer == null || streamer.Settings.Levels[0] is var ring && (ring.CellSize != size || ring.LoadRadius != reach))
        {
            StopStreaming();
            streamer = new(new TileSource(this), new StreamingSettings { Levels = [new(size, reach, unload)], Lookahead = 0 });
        }
        foci[0] = new(eye, default); foci[1] = new(target, default);
        streamer.Update(foci);
        foreach (var tile in Terrain.Tiles)
        {
            if (Math.Min(Away(tile, eye), Away(tile, target)) <= unload + 1 || Differs(tile)) continue;
            Release(tile);
            return;
        }

        float Away(TerrainTile tile, N.Vector3 p)
        {
            float dx = Math.Max(0, Math.Max(tile.X * size - p.X, p.X - (tile.X + 1) * size)), dz = Math.Max(0, Math.Max(tile.Z * size - p.Z, p.Z - (tile.Z + 1) * size));
            return MathF.Sqrt(dx * dx + dz * dz);
        }
    }

    void Release(TerrainTile tile)
    {
        var at = (tile.X, tile.Z);
        Terrain.Remove(tile.X, tile.Z);
        saved.Remove(at); compared.Remove(at);
        buffers.Return(tile);
    }

    /// <summary>The terrain is no longer shown: what is loaded stays.</summary>
    public void StopStreaming() { streamer?.Dispose(); streamer = null; }

    // ---------------------------------------------------------------- the whole, tile by tile
    /// <summary>What is done to every tile there is, each with those round it loaded; what it loaded and did not change goes again as it gets on.</summary>
    void Each(Action<TerrainTile> what)
    {
        var before = Terrain.Tiles.Select(t => (t.X, t.Z)).ToHashSet();
        int column = int.MinValue;
        // (from column to column: two behind nothing is needed any more)
        foreach (var (x, z) in AllTiles.ToArray())
        {
            if (x != column) LetGo((column = x) - 1);
            for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++) NeedTile(x + dx, z + dz);
            what(Terrain.Tile(x, z));
        }
        LetGo(int.MaxValue);

        void LetGo(int from)
        {
            if (Streams) foreach (var tile in Terrain.Tiles.Where(t => t.X < from && !before.Contains((t.X, t.Z)) && !Differs(t)).ToArray()) Release(tile);
        }
    }

    /// <summary><see cref="GroundDetail.FitDiagonals(Terrain)"/> for every tile there is. How many cells changed, and the step that undoes it, or null.</summary>
    public (int Changed, TerrainStep Step) FitDiagonals()
    {
        var record = new TerrainRecord(Terrain, Need);
        int changed = 0;
        Each(tile =>
        {
            record.Keep(tile);
            changed += GroundDetail.FitDiagonals(Terrain, tile.X, tile.Z);
            record.Close(tile.X, tile.Z);
        });
        return (changed, record.End());
    }

    /// <summary>The heights of every tile there is as one picture.</summary>
    public PngImage Export()
    {
        var image = TerrainImage.Blank(Settings, AllTiles);
        foreach (var (x, z) in AllTiles)
        {
            if (Terrain.Tile(x, z) is { } there) { TerrainImage.Lay(image, Settings, AllTiles, there); continue; }
            var read = ReadTile(x, z).Tile;
            TerrainImage.Lay(image, Settings, AllTiles, read);
            buffers.Return(read);
        }
        return image;
    }

    /// <summary>Gives every tile there is the heights of a picture of the whole's size. Only the tiles it changes are loaded, and stay until they are saved. The step that undoes it, or null.</summary>
    public TerrainStep Import(PngImage image)
    {
        var (x0, z0, width, height) = TerrainImage.Extent(Settings, AllTiles) ?? throw new InvalidOperationException("the terrain has no tiles");
        if (image.Width != width || image.Height != height) throw new InvalidDataException($"the image is {image.Width} x {image.Height}, the terrain {width} x {height} samples");
        var samples = TerrainImage.Samples(image);
        int n = Settings.TileSamples, cells = n - 1;
        var record = new TerrainRecord(Terrain, Need);
        var changed = new List<(int X, int Z)>();
        // (all of them before the first is changed: one that cannot be read leaves the ground as it is)
        foreach (var (x, z) in AllTiles.ToArray())
        {
            var there = Terrain.Tile(x, z);
            var read = there == null ? ReadTile(x, z) : null;
            if (Same((there ?? read.Tile).Heights, x, z)) { if (read != null) buffers.Return(read.Tile); continue; }
            if (read != null) Take(read);
            record.Keep(Terrain.Tile(x, z));
            changed.Add((x, z));
        }
        var its = new ushort[n * n];
        foreach (var (x, z) in changed)
        {
            for (int j = 0; j < n; j++) Row(x, z, j).CopyTo(its.AsSpan(j * n));
            Terrain.SetSamples(x * cells, z * cells, n, n, its);
        }
        return record.End();

        ReadOnlySpan<ushort> Row(int x, int z, int j) => samples.AsSpan((z * cells - z0 + j) * width + x * cells - x0, n);
        bool Same(ushort[] heights, int x, int z)
        {
            for (int j = 0; j < n; j++) if (!Row(x, z, j).SequenceEqual(heights.AsSpan(j * n, n))) return false;
            return true;
        }
    }

    // ---------------------------------------------------------------- the hand layer
    /// <summary>What is changed here is kept apart from the ground a generator makes.</summary>
    public bool HasHand => files?.HasHand == true;
    /// <summary>How many tiles have changes in the hand layer's files.</summary>
    public int TilesByHand => files?.TilesByHand.Count ?? 0;

    (int Version, Task<List<HandOverlap>> Task) looked = (-1, null);

    /// <summary>The hand edits over ground that was generated anew, as the files are. They are looked for on another thread: null until that is done.</summary>
    public IReadOnlyList<HandOverlap> Overlaps
    {
        get
        {
            if (!HasHand) return [];
            if (looked.Version != version && looked.Task is null or { IsCompleted: true })
                looked = (version, Task.Run(() =>
                {
                    disk.EnterReadLock();
                    try { return files.Overlaps(); }
                    finally { disk.ExitReadLock(); }
                }));
            if (!looked.Task.IsCompleted || looked.Version != version) return null;
            return looked.Task.IsCompletedSuccessfully ? looked.Task.Result : throw new InvalidDataException(looked.Task.Exception.InnerException.Message);
        }
    }

    /// <summary>Begins the hand layer (<see cref="TerrainFiles.StartHand()"/>). What is not saved yet goes there with the next save.</summary>
    public void StartHand()
    {
        if (!OnDisk) throw new InvalidOperationException("the terrain has no files yet: SAVE first");
        OnFiles(f => { f.StartHand(); return 0; });
    }

    /// <summary>What becomes of overlaps (<see cref="TerrainFiles.Answer"/>), in the files. The step that brings the ground back as it was, to be saved again, or null.</summary>
    public ISideStep Answer(HandAnswer answer, IEnumerable<(int X, int Z)> of = null, bool all = false)
    {
        Clean();
        return OnFiles(f => f.Answer(answer, of, all)) == 0 ? null : Reload();
    }

    /// <summary>Hand edits into the ground, and the hand layer away (<see cref="TerrainFiles.Fold"/>): not undone. Returns how many tiles had edits.</summary>
    public int Fold()
    {
        Clean();
        return OnFiles(f => f.Fold());
    }

    void Clean()
    {
        if (Dirty) throw new InvalidOperationException("the terrain has changes that are not saved: SAVE first");
        if (ChangedOutside().Count > 0) throw new InvalidOperationException("the terrain was changed outside the editor: RELOAD first");
    }

    int OnFiles(Func<TerrainFiles, int> what)
    {
        disk.EnterWriteLock();
        try { return what(files); }
        finally { Refresh(); disk.ExitWriteLock(); stamps = Stamps(); }
    }
}
