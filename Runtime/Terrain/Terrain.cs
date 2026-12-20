using CodexEngine.Navigation;

namespace CodexEngine.Runtime.Terrains;

// (the engine has its own by this name)
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// One tile's grids, row after row along x, rows along z. Tile (x, z) begins at x and z times the tile's size from the world's
/// origin. Once it is in a <see cref="Terrain"/> its arrays are changed through that only.
/// </summary>
public sealed class TerrainTile
{
    public int X, Z;
    /// <summary>TileSamples squared.</summary>
    public ushort[] Heights;
    /// <summary>Up to four names of the settings' materials: what the weights' red, green, blue and alpha are for.</summary>
    public string[] Materials = [];
    /// <summary>RGBA for each sample, or null: all of the first material.</summary>
    public byte[] Weights;
    /// <summary>A grid for each of the settings' layers, or null: all 0.</summary>
    public byte[][] Layers;

    /// <summary>Another number after each change to the heights.</summary>
    internal int Revision;
    /// <summary>The same for the weights and the list of materials.</summary>
    internal int MaterialRevision;
    internal int[] LayerRevisions;
}

/// <summary>
/// The ground's height, normal and layers, over the tiles that are loaded. A service: tiles are added and removed as they stream.
/// Any number of threads may ask while none adds, removes or changes. Asking allocates nothing.
/// <para>
/// A cell of the surface is two triangles with the diagonal from sample (i, j) to (i + 1, j + 1). Whatever draws the ground or
/// collides with it must cut its cells the same way.
/// </para>
/// </summary>
public sealed class Terrain
{
    readonly Dictionary<(int X, int Z), TerrainTile> tiles = new();
    readonly TerrainLayer[] layers;
    readonly int cells;
    readonly long spacing;
    int changes;

    public Terrain(TerrainSettings settings)
    {
        settings.Check();
        Settings = settings;
        cells = settings.TileSamples - 1;
        spacing = settings.SpacingMillimetres;
        layers = new TerrainLayer[settings.Layers.Length];
        for (int i = 0; i < layers.Length; i++) layers[i] = new TerrainLayer(this, i);
    }

    public TerrainSettings Settings { get; }

    /// <summary>The tiles that are loaded, in no order.</summary>
    public Dictionary<(int X, int Z), TerrainTile>.ValueCollection Tiles => tiles.Values;

    /// <summary>A loaded tile, or null.</summary>
    public TerrainTile Tile(int tileX, int tileZ) => tiles.GetValueOrDefault((tileX, tileZ));

    /// <summary>Adds a tile with heights alone. The array is kept, not copied.</summary>
    public void Add(int tileX, int tileZ, ushort[] heights) => Add(new TerrainTile { X = tileX, Z = tileZ, Heights = heights });

    /// <summary>
    /// Adds a tile, in place of the one that was there. One with grids of a wrong size, or whose edge differs from a loaded
    /// neighbour's, is refused with an <see cref="InvalidDataException"/> and nothing changes.
    /// </summary>
    public void Add(TerrainTile tile)
    {
        CheckSizes(Settings, tile);
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                if ((dx | dz) != 0 && Tile(tile.X + dx, tile.Z + dz) is { } beside) CheckEdge(tile, beside, dx, dz);
        tile.Layers ??= new byte[layers.Length][];
        tile.LayerRevisions ??= new int[layers.Length];
        tile.Revision = tile.MaterialRevision = ++changes;
        Array.Fill(tile.LayerRevisions, changes);
        tiles[(tile.X, tile.Z)] = tile;
    }

    public void Remove(int tileX, int tileZ) { if (tiles.Remove((tileX, tileZ))) changes++; }

    /// <summary>Another number after each change of anything, tiles that come and go too: while it is the same, so is the terrain.</summary>
    public int Changes => changes;

    /// <summary>
    /// A number that is another one after each change to a tile's heights, and after the tile is added anew: what is made from the
    /// tile is made again then. 0 for a tile that is not loaded.
    /// </summary>
    public int Revision(int tileX, int tileZ) => Tile(tileX, tileZ)?.Revision ?? 0;

    /// <summary>The height of the surface in metres. False where no tile is loaded.</summary>
    public bool TryHeight(float x, float z, out float height)
    {
        height = 0;
        if (!Find(x, z, out var at)) return false;
        double a = at.A, b = at.B;
        double sample = a >= b ? at.H00 * (1 - a) + at.H10 * (a - b) + at.H11 * b : at.H00 * (1 - b) + at.H01 * (b - a) + at.H11 * a;
        height = (float)(Settings.Base + sample * Settings.Step);
        return true;
    }

    /// <summary>The normal of the triangle under a point. False where no tile is loaded.</summary>
    public bool TryNormal(float x, float z, out Vector3 normal)
    {
        normal = Vector3.UnitY;
        if (!Find(x, z, out var at)) return false;
        float rise = Settings.Step * 1000 / spacing;
        float alongX = at.A >= at.B ? at.H10 - at.H00 : at.H11 - at.H01, alongZ = at.A >= at.B ? at.H11 - at.H10 : at.H01 - at.H00;
        normal = Vector3.Normalize(new(-alongX * rise, 1, -alongZ * rise));
        return true;
    }

    /// <summary>
    /// The height in steps above the base, rounded to the nearest (a half up), in integer arithmetic only: the same on every
    /// machine. On the triangle <see cref="TryHeight"/> uses.
    /// </summary>
    public bool TryHeightSteps(long xMillimetres, long zMillimetres, out long steps)
    {
        steps = 0;
        long i = NavMath.FloorDiv(xMillimetres, spacing), j = NavMath.FloorDiv(zMillimetres, spacing), s = spacing;
        long a = xMillimetres - i * s, b = zMillimetres - j * s;
        if (!Corners(i, j, a == 0, b == 0, out var at, out bool endX, out bool endZ)) return false;
        if (endX) a = s;
        if (endZ) b = s;
        long sum = a >= b ? at.H00 * (s - a) + at.H10 * (a - b) + at.H11 * b : at.H00 * (s - b) + at.H01 * (b - a) + at.H11 * a;
        steps = NavMath.FloorDiv(2 * sum + s, 2 * s);
        return true;
    }

    /// <summary>A sample as it is stored; sample (0, 0) is at the world's origin. False when no tile with it is loaded.</summary>
    public bool TrySample(int sampleX, int sampleZ, out ushort sample)
    {
        sample = 0;
        // (one on an edge is in the tile before it too)
        for (int backZ = 0; backZ <= 1; backZ++)
            for (int backX = 0; backX <= 1; backX++)
                if (Holding(sampleX, sampleZ, backX, backZ, out int index) is { } tile) { sample = tile.Heights[index]; return true; }
        return false;
    }

    /// <summary>
    /// Changes a sample in every loaded tile that has it, and raises their <see cref="Revision"/>. False when none has. To change one
    /// on an edge, load the neighbour too: otherwise their files no longer fit together.
    /// </summary>
    public bool SetSample(int sampleX, int sampleZ, ushort sample)
    {
        bool found = false;
        for (int backZ = 0; backZ <= 1; backZ++)
            for (int backX = 0; backX <= 1; backX++)
                if (Holding(sampleX, sampleZ, backX, backZ, out int index) is { } tile)
                {
                    found = true;
                    if (tile.Heights[index] == sample) continue;
                    tile.Heights[index] = sample;
                    tile.Revision = ++changes;
                }
        return found;
    }

    /// <summary>Changes a rectangle of samples, row after row along x, as <see cref="SetSample"/> does one. Those no loaded tile has are passed over.</summary>
    public void SetSamples(int firstX, int firstZ, int width, int height, ReadOnlySpan<ushort> samples)
    {
        if (width <= 0 || height <= 0 || samples.Length != width * height) throw new ArgumentException($"{samples.Length} samples, not {width} x {height}");
        // (a tile begins on the last sample of the one before it: that one has the rectangle's first column too)
        for (int tz = (int)NavMath.FloorDiv(firstZ - 1L, cells); tz * (long)cells < (long)firstZ + height; tz++)
            for (int tx = (int)NavMath.FloorDiv(firstX - 1L, cells); tx * (long)cells < (long)firstX + width; tx++)
            {
                if (Tile(tx, tz) is not { } tile) continue;
                int ox = tx * cells, oz = tz * cells, from = Math.Max(firstX, ox), count = Math.Min(firstX + width, ox + cells + 1) - from;
                if (count <= 0) continue;
                bool changed = false;
                for (int z = Math.Max(firstZ, oz); z < Math.Min(firstZ + height, oz + cells + 1); z++)
                {
                    var row = samples.Slice((z - firstZ) * width + from - firstX, count);
                    var to = tile.Heights.AsSpan((z - oz) * (cells + 1) + from - ox, count);
                    if (row.SequenceEqual(to)) continue;
                    row.CopyTo(to);
                    changed = true;
                }
                if (changed) tile.Revision = ++changes;
            }
    }

    /// <summary>As <see cref="Revision"/>, for a tile's material weights and its list of materials.</summary>
    public int MaterialRevision(int tileX, int tileZ) => Tile(tileX, tileZ)?.MaterialRevision ?? 0;

    /// <summary>Gives a loaded tile another list of up to four of the settings' materials: the weights are for them in that order.</summary>
    public void SetMaterials(int tileX, int tileZ, params ReadOnlySpan<string> names)
    {
        var tile = Loaded(tileX, tileZ);
        if (names.Length > 4) throw new ArgumentException("a tile has four materials at most");
        foreach (string name in names) if (Array.FindIndex(Settings.Materials, m => m.Name == name) < 0) throw new ArgumentException($"the terrain has no material {name}");
        if (names.SequenceEqual(tile.Materials)) return;
        tile.Materials = names.ToArray();
        tile.MaterialRevision = ++changes;
    }

    /// <summary>
    /// Changes the weights of a rectangle of a loaded tile's own samples (0 to TileSamples - 1), four bytes each. One without weights,
    /// all its first material until now, gets them.
    /// </summary>
    public void SetWeights(int tileX, int tileZ, int firstX, int firstZ, int width, int height, ReadOnlySpan<byte> weights)
    {
        var tile = Loaded(tileX, tileZ);
        int n = cells + 1;
        if (firstX < 0 || firstZ < 0 || width <= 0 || height <= 0 || firstX + width > n || firstZ + height > n || weights.Length != width * height * 4)
            throw new ArgumentException($"{weights.Length} bytes for {width} x {height} samples from {firstX}, {firstZ} of {n}");
        tile.Weights ??= FirstMaterial(n * n);
        bool changed = false;
        for (int z = 0; z < height; z++)
        {
            var row = weights.Slice(z * width * 4, width * 4);
            var to = tile.Weights.AsSpan(((firstZ + z) * n + firstX) * 4, width * 4);
            if (row.SequenceEqual(to)) continue;
            row.CopyTo(to);
            changed = true;
        }
        if (changed) tile.MaterialRevision = ++changes;
    }

    /// <summary>Takes a loaded tile's weights away: all of its first material again.</summary>
    public void ClearWeights(int tileX, int tileZ)
    {
        var tile = Loaded(tileX, tileZ);
        if (tile.Weights == null) return;
        tile.Weights = null;
        tile.MaterialRevision = ++changes;
    }

    /// <summary>Weights for that many samples: all of the first material.</summary>
    internal static byte[] FirstMaterial(int samples)
    {
        var weights = new byte[samples * 4];
        for (int i = 0; i < weights.Length; i += 4) weights[i] = 255;
        return weights;
    }

    TerrainTile Loaded(int tileX, int tileZ) => Tile(tileX, tileZ) ?? throw new ArgumentException($"tile {tileX}_{tileZ} is not loaded");

    /// <summary>
    /// Where a ray first meets the surface, from above or below. <paramref name="direction"/> is of length 1. False when it meets none
    /// within the distance.
    /// </summary>
    public bool TryRaycast(Vector3 from, Vector3 direction, float distance, out Vector3 at)
    {
        at = default;
        double size = spacing / 1000.0, u = from.X / size, v = from.Z / size, du = direction.X / size, dv = direction.Z / size;
        if (!(Math.Abs(u) < 1e9 && Math.Abs(v) < 1e9 && distance < 1e9)) return false;
        long i = (long)Math.Floor(u), j = (long)Math.Floor(v);
        // From cell to cell, along whichever border the ray comes to first.
        double t = 0;
        while (t <= distance)
        {
            double nextX = du > 0 ? (i + 1 - u) / du : du < 0 ? (i - u) / du : double.MaxValue, nextZ = dv > 0 ? (j + 1 - v) / dv : dv < 0 ? (j - v) / dv : double.MaxValue;
            double end = Math.Min(distance, Math.Min(nextX, nextZ));
            if (Corners(i, j, false, false, out var cell, out _, out _))
            {
                double best = double.MaxValue;
                // Each triangle is a plane over the cell: height = h00 + a * alongX + b * alongZ.
                for (int half = 0; half < 2; half++)
                {
                    double alongX = half == 0 ? cell.H10 - cell.H00 : cell.H11 - cell.H01, alongZ = half == 0 ? cell.H11 - cell.H10 : cell.H01 - cell.H00;
                    double over = (from.Y - Settings.Base) / Settings.Step - cell.H00 - alongX * (u - i) - alongZ * (v - j);
                    double closing = direction.Y / Settings.Step - alongX * du - alongZ * dv;
                    if (closing == 0) continue;
                    double hit = -over / closing;
                    if (hit < t - 1e-6 || hit > end + 1e-6 || hit >= best) continue;
                    double a = u + du * hit - i, b = v + dv * hit - j;
                    if (half == 0 ? a >= b - 1e-6 : a <= b + 1e-6) best = hit;
                }
                if (best <= distance) { at = from + direction * (float)Math.Max(0, best); return true; }
            }
            if (nextX == double.MaxValue && nextZ == double.MaxValue) return false;
            if (nextX <= nextZ) i += Math.Sign(du); else j += Math.Sign(dv);
            t = end;
            if (end >= distance) return false;
        }
        return false;
    }

    /// <summary>A layer by its name in the settings. Keep it: it is the same object for as long as the terrain is.</summary>
    public TerrainLayer Layer(string name) =>
        Settings.LayerIndex(name) is >= 0 and var i ? layers[i] : throw new ArgumentException($"the terrain has no layer {name}");

    internal int NextChange() => ++changes;

    /// <summary>The corners of the cell a point is in, and where in the cell it is (0 to 1).</summary>
    struct Cell { public long H00, H10, H01, H11; public double A, B; }

    bool Find(float x, float z, out Cell at)
    {
        at = default;
        double u = x * 1000.0 / spacing, v = z * 1000.0 / spacing;
        if (!(Math.Abs(u) < 1e9 && Math.Abs(v) < 1e9)) return false;
        Split(u, out long i, out double a); Split(v, out long j, out double b);
        if (!Corners(i, j, a == 0, b == 0, out at, out bool endX, out bool endZ)) return false;
        at.A = endX ? 1 : a; at.B = endZ ? 1 : b;
        return true;

        // What a float cannot tell from a whole number is that number: the far edge of the last tile is still on it.
        static void Split(double at, out long cell, out double part)
        {
            double near = Math.Round(at);
            if (Math.Abs(at - near) <= 1.2e-7 * Math.Abs(at)) { cell = (long)near; part = 0; return; }
            double below = Math.Floor(at);
            cell = (long)below; part = at - below;
        }
    }

    /// <summary>
    /// A cell's corners. A point on the line before a cell is on the end of the one before it too, which is taken where that tile
    /// alone is loaded.
    /// </summary>
    bool Corners(long i, long j, bool onX, bool onZ, out Cell at, out bool endX, out bool endZ)
    {
        at = default; endX = endZ = false;
        long tx = NavMath.FloorDiv(i, cells), tz = NavMath.FloorDiv(j, cells);
        if (tx is <= int.MinValue or > int.MaxValue || tz is <= int.MinValue or > int.MaxValue) return false;
        int li = (int)(i - tx * cells), lj = (int)(j - tz * cells);
        for (int backZ = 0; backZ <= (onZ && lj == 0 ? 1 : 0); backZ++)
            for (int backX = 0; backX <= (onX && li == 0 ? 1 : 0); backX++)
            {
                if (!tiles.TryGetValue(((int)tx - backX, (int)tz - backZ), out var tile)) continue;
                endX = backX == 1; endZ = backZ == 1;
                int n = cells + 1, first = (endZ ? cells - 1 : lj) * n + (endX ? cells - 1 : li);
                var h = tile.Heights;
                at.H00 = h[first]; at.H10 = h[first + 1]; at.H01 = h[first + n]; at.H11 = h[first + n + 1];
                return true;
            }
        return false;
    }

    /// <summary>The loaded tile a sample is in, or the one before it along an axis when the sample is on their edge.</summary>
    TerrainTile Holding(int sampleX, int sampleZ, int backX, int backZ, out int index)
    {
        int tx = (int)NavMath.FloorDiv(sampleX, cells), tz = (int)NavMath.FloorDiv(sampleZ, cells);
        int i = (int)(sampleX - (long)tx * cells), j = (int)(sampleZ - (long)tz * cells);
        index = (backZ == 1 ? cells : j) * (cells + 1) + (backX == 1 ? cells : i);
        return backX == 1 && i != 0 || backZ == 1 && j != 0 ? null : Tile(tx - backX, tz - backZ);
    }

    internal static void CheckSizes(TerrainSettings settings, TerrainTile tile)
    {
        int samples = settings.TileSamples * settings.TileSamples;
        Need(tile.Heights?.Length == samples, $"has {tile.Heights?.Length ?? 0} heights, not {samples}");
        Need(tile.Weights == null || tile.Weights.Length == samples * 4, $"has {tile.Weights?.Length} bytes of weights, not {samples * 4}");
        Need(tile.Materials != null && tile.Materials.Length <= 4, "has more than four materials, or no list of them");
        foreach (string name in tile.Materials) Need(Array.Exists(settings.Materials, m => m.Name == name), $"has the material {name}, which the terrain has not");
        Need(tile.Layers == null || tile.Layers.Length == settings.Layers.Length, $"has {tile.Layers?.Length} layers, not {settings.Layers.Length}");
        for (int i = 0; i < tile.Layers?.Length; i++)
        {
            int side = settings.LayerSide(i);
            Need(tile.Layers[i] == null || tile.Layers[i].Length == side * side, $"has {tile.Layers[i]?.Length} cells of {settings.Layers[i].Name}, not {side * side}");
        }

        void Need(bool right, string otherwise) { if (!right) throw new InvalidDataException($"tile {tile.X}_{tile.Z} {otherwise}"); }
    }

    /// <summary>The samples two tiles share are the same: a side, or a corner.</summary>
    void CheckEdge(TerrainTile tile, TerrainTile beside, int dx, int dz)
    {
        int n = cells + 1;
        for (int j = dz > 0 ? cells : 0; j <= (dz < 0 ? 0 : cells); j++)
            for (int i = dx > 0 ? cells : 0; i <= (dx < 0 ? 0 : cells); i++)
            {
                int mine = tile.Heights[j * n + i], other = beside.Heights[(j - dz * cells) * n + i - dx * cells];
                if (mine != other) throw new InvalidDataException($"tiles {tile.X}_{tile.Z} and {beside.X}_{beside.Z} do not meet: their shared sample {tile.X * (long)cells + i}, {tile.Z * (long)cells + j} is {mine} in one and {other} in the other");
            }
    }
}

/// <summary>One layer of a <see cref="Terrain"/>: a byte for each cell of its grid. It has the tiles the terrain has.</summary>
public sealed class TerrainLayer
{
    readonly Terrain terrain;
    readonly int index, side;
    readonly long cell;

    internal TerrainLayer(Terrain terrain, int index)
    {
        this.terrain = terrain; this.index = index;
        side = terrain.Settings.LayerSide(index);
        cell = TerrainSettings.Millimetres(Settings.Cell);
    }

    public TerrainLayerSettings Settings => terrain.Settings.Layers[index];

    /// <summary>The value at a point, 0 where no tile is loaded.</summary>
    public byte At(float x, float z)
    {
        double u = Math.Floor(x * 1000.0 / cell), v = Math.Floor(z * 1000.0 / cell);
        return Math.Abs(u) < int.MaxValue && Math.Abs(v) < int.MaxValue && TryCell((int)u, (int)v, out byte value) ? value : (byte)0;
    }

    /// <summary>The same in integer arithmetic only.</summary>
    public byte AtMillimetres(long x, long z)
    {
        long i = NavMath.FloorDiv(x, cell), j = NavMath.FloorDiv(z, cell);
        return i == (int)i && j == (int)j && TryCell((int)i, (int)j, out byte value) ? value : (byte)0;
    }

    /// <summary>A cell's value; cell (0, 0) begins at the world's origin. False where no tile is loaded.</summary>
    public bool TryCell(int cellX, int cellZ, out byte value)
    {
        value = 0;
        if (TileOf(cellX, cellZ, out int at) is not { } tile) return false;
        if (tile.Layers[index] is { } grid) value = grid[at];
        return true;
    }

    /// <summary>Changes a cell and raises the tile's <see cref="Revision"/>. False where no tile is loaded.</summary>
    public bool SetCell(int cellX, int cellZ, byte value)
    {
        if (Settings.Derived) throw new InvalidOperationException($"the layer {Settings.Name} is written by the game's bake");
        if (TileOf(cellX, cellZ, out int at) is not { } tile) return false;
        var grid = tile.Layers[index] ??= new byte[side * side];
        if (grid[at] == value) return true;
        grid[at] = value;
        tile.LayerRevisions[index] = terrain.NextChange();
        return true;
    }

    /// <summary>Puts another grid in the place of a tile's (null: all 0), as a bake wrote it. The array is kept. False: there is no such tile, or it was the same.</summary>
    public bool Replace(int tileX, int tileZ, byte[] grid)
    {
        if (grid != null && grid.Length != side * side) throw new ArgumentException($"{grid.Length} values, not {side} x {side}");
        if (terrain.Tile(tileX, tileZ) is not { } tile) return false;
        var was = tile.Layers[index];
        if (grid == null ? was == null || !was.AsSpan().ContainsAnyExcept((byte)0) : was == null ? !grid.AsSpan().ContainsAnyExcept((byte)0) : was.AsSpan().SequenceEqual(grid)) return false;
        tile.Layers[index] = grid;
        tile.LayerRevisions[index] = terrain.NextChange();
        return true;
    }

    /// <summary>As <see cref="Terrain.Revision"/>, for this layer's grid in a tile.</summary>
    public int Revision(int tileX, int tileZ) => terrain.Tile(tileX, tileZ)?.LayerRevisions[index] ?? 0;

    TerrainTile TileOf(int cellX, int cellZ, out int at)
    {
        int tx = (int)NavMath.FloorDiv(cellX, side), tz = (int)NavMath.FloorDiv(cellZ, side);
        at = (int)((cellZ - (long)tz * side) * side + cellX - (long)tx * side);
        return terrain.Tile(tx, tz);
    }
}
