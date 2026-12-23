using System.Security.Cryptography;
using System.Runtime.InteropServices;
using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Editor;

/// <summary>
/// An open scene's terrain: what of it is not saved, and its files. All its tiles are loaded, or, in a scene that is loaded by its cells, those
/// near the view (TerrainLoading.cs). Strokes change <see cref="Terrain"/>; their
/// undo is the scene's (<see cref="SceneDocument.Changed(ISideStep)"/>).
/// </summary>
public sealed partial class TerrainDocument
{
    /// <summary>The tiles' grids as they are in the files, by their hash.</summary>
    readonly Dictionary<(int X, int Z), byte[]> saved = new();
    /// <summary>The tiles as last compared with them: the number of their last change, and whether they differ.</summary>
    readonly Dictionary<(int X, int Z), (int Change, bool Differs)> compared = new();
    /// <summary>The files as they were when read or written here.</summary>
    Dictionary<string, (DateTime, long)> stamps = new();
    string savedSettings;
    /// <summary>What <see cref="Dirty"/> was worked out for.</summary>
    (Terrain, int, TerrainMaterial[], float[]) known;
    bool dirty;

    TerrainDocument(string key, string folder) { Key = key; Folder = folder; }

    /// <summary>The folder as a TerrainRef names it.</summary>
    public string Key { get; }
    public string Folder { get; }
    public Terrain Terrain { get; private set; }
    public TerrainSettings Settings => Terrain.Settings;
    bool OnDisk => File.Exists(Path.Combine(Folder, TerrainFiles.SettingsFile));

    /// <param name="pending">A folder with tiles left unsaved the last time (<see cref="KeepPending"/>), or null.</param>
    /// <param name="streams">Only the tiles near the view are loaded (<see cref="Stream"/>), and those that something is done to.</param>
    public static TerrainDocument Open(string content, string key, string pending = null, bool streams = false)
    {
        var d = new TerrainDocument(key, Path.Combine(content, key.Replace('/', Path.DirectorySeparatorChar))) { streams = streams };
        if (pending != null && !File.Exists(Path.Combine(pending, TerrainFiles.SettingsFile))) pending = null;
        if (pending == null || d.OnDisk) d.Read();
        if (pending == null) return d;
        var left = new TerrainFiles(pending);
        // (as they are in the files first: what is not saved is what differs from that)
        if (d.Terrain != null && Fits(left.Settings, d.Settings)) foreach (var (x, z) in left.Tiles) d.NeedTile(x, z);
        d.Terrain = Load(left, d.Terrain);
        return d;
    }

    /// <summary>Tiles of the one can stand beside tiles of the other.</summary>
    static bool Fits(TerrainSettings a, TerrainSettings b) => a.TileSamples == b.TileSamples && a.Spacing == b.Spacing && a.Detail == b.Detail && a.Step == b.Step && a.Base == b.Base
        && a.Layers.Select(l => (l.Name, l.Cell)).SequenceEqual(b.Layers.Select(l => (l.Name, l.Cell)));

    /// <summary>A flat one at height 0 with its middle at the origin, not in any file yet: <paramref name="across"/> tiles along a side, an even number.</summary>
    public static TerrainDocument New(string content, string key, TerrainSettings settings, int across)
    {
        var d = new TerrainDocument(key, Path.Combine(content, key.Replace('/', Path.DirectorySeparatorChar)));
        if (d.OnDisk) throw new InvalidOperationException($"{d.Folder} has a terrain already: a TerrainRef on the scene's root takes it up");
        if (across < 2 || across % 2 != 0) throw new ArgumentException($"{across} tiles across: the middle is at the origin only with an even number");
        d.Terrain = new Terrain(settings);
        var flat = new ushort[settings.TileSamples * settings.TileSamples];
        Array.Fill(flat, settings.SampleOf(0));
        string[] materials = settings.Materials.Length > 0 ? [settings.Materials[0].Name] : [];
        for (int z = -across / 2; z < across / 2; z++)
            for (int x = -across / 2; x < across / 2; x++)
                d.Terrain.Add(new TerrainTile { X = x, Z = z, Heights = (ushort[])flat.Clone(), Materials = materials });
        return d;
    }

    /// <summary>The tiles of some files, with those of <paramref name="under"/> where they have none. The layers a bake writes are the latter's.</summary>
    static Terrain Load(TerrainFiles files, Terrain under = null)
    {
        var terrain = new Terrain(files.Settings);
        // (of one size and with the same layers, or they cannot be put together)
        bool fits = under != null && Fits(under.Settings, files.Settings);
        if (fits) foreach (var tile in under.Tiles) if (!files.Has(tile.X, tile.Z)) terrain.Add(tile);
        foreach (var (x, z) in files.Tiles)
        {
            var tile = files.Load(x, z);
            if (fits && under.Tile(x, z) is { } old)
                for (int i = 0; i < tile.Layers.Length; i++) if (files.Settings.Layers[i].Derived) tile.Layers[i] = old.Layers[i];
            terrain.Add(tile);
        }
        return terrain;
    }

    void Read()
    {
        // (streamed: those that were loaded, read again)
        var from = new TerrainFiles(Folder);
        var terrain = new Terrain(from.Settings);
        if (!streams) foreach (var (x, z) in from.Tiles) terrain.Add(from.Load(x, z));
        else if (Terrain != null) foreach (var was in Terrain.Tiles) if (from.Has(was.X, was.Z)) terrain.Add(from.Load(was.X, was.Z));
        StopStreaming();
        Use(from);
        Terrain = terrain;
        savedSettings = Settings.ToJson();
        saved.Clear(); compared.Clear();
        foreach (var tile in Terrain.Tiles) saved[(tile.X, tile.Z)] = Hash(tile);
        stamps = Stamps();
        known = default;
    }

    // ---------------------------------------------------------------- what is not saved
    public bool Dirty
    {
        get
        {
            var now = (Terrain, Terrain.Changes, Settings.Materials, Settings.Levels);
            if (known == now) return dirty;
            if (known.Item1 != Terrain) compared.Clear();
            if (known.Item1 != Terrain || known.Item3 != now.Materials || known.Item4 != now.Levels) otherSettings = Settings.ToJson() != savedSettings;
            known = now;
            dirty = otherSettings;
            foreach (var tile in Terrain.Tiles) { if (dirty) break; dirty = Differs(tile); }
            return dirty;
        }
    }
    bool otherSettings;

    /// <summary>The number of a tile's last change.</summary>
    int ChangeOf(TerrainTile tile)
    {
        int change = Math.Max(Terrain.Revision(tile.X, tile.Z), Terrain.MaterialRevision(tile.X, tile.Z));
        foreach (var layer in Settings.Layers) change = Math.Max(change, Terrain.Layer(layer.Name).Revision(tile.X, tile.Z));
        return change;
    }

    bool Differs(TerrainTile tile)
    {
        var at = (tile.X, tile.Z);
        int change = ChangeOf(tile);
        if (compared.TryGetValue(at, out var was) && was.Change == change) return was.Differs;
        bool differs = !saved.TryGetValue(at, out var hash) || !hash.AsSpan().SequenceEqual(Hash(tile));
        compared[at] = (change, differs);
        return differs;
    }

    static readonly byte[] Zeros = new byte[4096];

    byte[] Hash(TerrainTile tile)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(MemoryMarshal.AsBytes(tile.Heights.AsSpan()));
        hash.AppendData(MemoryMarshal.AsBytes(string.Join('\n', tile.Materials).AsSpan()));
        if (tile.Weights != null) hash.AppendData(tile.Weights);
        for (int i = 0; i < tile.Detail?.Length; i++)
            if (tile.Detail[i] is { } offsets) { hash.AppendData(BitConverter.GetBytes(i)); hash.AppendData(MemoryMarshal.AsBytes(offsets.AsSpan())); }
        for (int i = 0; i < Settings.Layers.Length; i++)
        {
            if (Settings.Layers[i].Derived) continue;
            // (a grid that is not there is one of zeros)
            if (tile.Layers[i] is { } grid) hash.AppendData(grid);
            else for (int left = Settings.LayerSide(i) * Settings.LayerSide(i); left > 0; left -= Zeros.Length) hash.AppendData(Zeros, 0, Math.Min(left, Zeros.Length));
        }
        return hash.GetHashAndReset();
    }

    // ---------------------------------------------------------------- the files
    /// <summary>The folder's files and those of the hand layer, but for the layers a bake writes.</summary>
    Dictionary<string, (DateTime, long)> Stamps()
    {
        var found = new Dictionary<string, (DateTime, long)>();
        if (Directory.Exists(Folder))
            foreach (var f in new DirectoryInfo(Folder).GetFiles())
                if (!f.Name.EndsWith(".tmp") && !Settings.Layers.Any(l => l.Derived && f.Name.StartsWith(l.Name + "_", StringComparison.OrdinalIgnoreCase))) found[f.Name] = (f.LastWriteTimeUtc, f.Length);
        if (Directory.Exists(Path.Combine(Folder, TerrainFiles.HandFolder)))
            foreach (var f in new DirectoryInfo(Path.Combine(Folder, TerrainFiles.HandFolder)).GetFiles())
                if (!f.Name.EndsWith(".tmp")) found[TerrainFiles.HandFolder + "/" + f.Name] = (f.LastWriteTimeUtc, f.Length);
        return found;
    }

    /// <summary>The files something else changed, added or deleted since.</summary>
    public List<string> ChangedOutside()
    {
        var now = Stamps();
        return now.Keys.Union(stamps.Keys).Where(f => now.TryGetValue(f, out var a) != stamps.TryGetValue(f, out var b) || a != b).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Writes the settings and the tiles that changed; returns how many tiles. With a hand layer what changed goes there.</summary>
    public int Save()
    {
        bool first = !OnDisk, settings = Settings.ToJson() != savedSettings;
        var written = new List<TerrainTile>();
        // (nothing is read meanwhile)
        disk.EnterWriteLock();
        try
        {
            try { Write(Folder, first || settings, t => { if (!first && !Differs(t)) return false; written.Add(t); return true; }); }
            finally { Refresh(); }
        }
        finally { disk.ExitWriteLock(); }
        savedSettings = Settings.ToJson();
        foreach (var tile in written) { saved[(tile.X, tile.Z)] = Hash(tile); compared.Remove((tile.X, tile.Z)); }
        stamps = Stamps();
        known = default;
        return written.Count;
    }

    int Write(string folder, bool settings, Func<TerrainTile, bool> which)
    {
        var files = File.Exists(Path.Combine(folder, TerrainFiles.SettingsFile)) ? new TerrainFiles(folder) : TerrainFiles.Create(folder, Settings);
        if (settings && files.Settings.ToJson() != Settings.ToJson())
        {
            files.Settings.Materials = Settings.Materials; files.Settings.Levels = Settings.Levels;
            if (files.Settings.ToJson() != Settings.ToJson()) throw new InvalidDataException($"{folder}: {TerrainFiles.SettingsFile} says something else of the size or the layers: RELOAD");
            files.SaveSettings();
        }
        int written = 0;
        foreach (var tile in Terrain.Tiles) if (which(tile)) { files.Save(tile); written++; }
        return written;
    }

    /// <summary>Reads the files again. The step that undoes it, or null: they are not written yet.</summary>
    public ISideStep Reload()
    {
        if (!OnDisk) return null;
        var was = Terrain;
        problems.Clear();
        Read();
        return new Other(this, was);
    }

    /// <summary>Reads the layers a bake writes again. Returns how many tiles have another.</summary>
    public int ReadDerived()
    {
        if (!OnDisk || !Settings.Layers.Any(l => l.Derived)) return 0;
        var files = new TerrainFiles(Folder);
        // (what was read before and waits is of the old ones)
        version++;
        var changed = new HashSet<(int, int)>();
        foreach (var layer in Settings.Layers)
        {
            if (!layer.Derived || files.Settings.LayerIndex(layer.Name) is not (>= 0 and var i) || files.Settings.Layers[i].Cell != layer.Cell || files.Settings.TileSize != Settings.TileSize) continue;
            foreach (var (x, z) in files.Tiles) if (Terrain.Tile(x, z) != null && Terrain.Layer(layer.Name).Replace(x, z, files.LoadLayer(layer.Name, x, z))) changed.Add((x, z));
        }
        return changed.Count;
    }

    /// <summary>The terrain as it was before the files were read again, or after.</summary>
    sealed class Other(TerrainDocument document, Terrain other) : ISideStep
    {
        public long Size => other.Tiles.Sum(t => t.Heights.Length * 2L + (t.Weights?.Length ?? 0) + t.Layers.Sum(l => (long)(l?.Length ?? 0)) + (t.Detail?.Sum(d => (d?.Length ?? 0) * 2L) ?? 0));
        public void Swap() { document.StopStreaming(); (document.Terrain, other) = (other, document.Terrain); }
    }

    /// <summary>Writes the tiles that are not saved into a folder, for the next start.</summary>
    public void KeepPending(string to)
    {
        bool all = !OnDisk;
        Write(to, true, t => all || Differs(t));
    }

    // ---------------------------------------------------------------- the settings
    /// <summary>Another list of materials or levels. The step that undoes it.</summary>
    public ISideStep Change(TerrainMaterial[] materials, float[] levels)
    {
        var step = new Lists(Settings) { Materials = materials, Levels = levels };
        step.Swap();
        return step;
    }

    sealed class Lists(TerrainSettings settings) : ISideStep
    {
        public TerrainMaterial[] Materials;
        public float[] Levels;
        public long Size => 256;
        public void Swap() => (settings.Materials, settings.Levels, Materials, Levels) = (Materials, Levels, settings.Materials, settings.Levels);
    }
}
