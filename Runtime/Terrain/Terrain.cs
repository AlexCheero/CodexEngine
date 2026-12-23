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
    /// <summary>
    /// Where the ground is finer: for each block of cells, row after row, its offsets from the coarse surface in the settings' steps
    /// (<see cref="TerrainSettings.BlockSamples"/> squared), or null for a block that has none; null: no block has. On the edge of a block
    /// beside one that has none they are 0.
    /// </summary>
    public short[][] Detail;

    /// <summary>What each cell is (<see cref="GroundCell"/>), row after row; empty: all 0. As of when the tile was added or a layer that shapes the ground changed.</summary>
    public ReadOnlySpan<byte> Cells => Cut;
    internal byte[] Cut;
    /// <summary><see cref="Cut"/> is as its layers say (<see cref="Terrain.Prepare"/>).</summary>
    internal bool Prepared;
    internal int[] DetailRevisions;
    /// <summary>Another number after each change to the heights.</summary>
    internal int Revision;
    /// <summary>The same for the weights and the list of materials.</summary>
    internal int MaterialRevision;
    internal int[] LayerRevisions;
}

/// <summary>
/// The bits of a cell of the ground. Cut from sample (i, j) to (i + 1, j + 1) its first triangle is the one with (i + 1, j); turned, cut
/// from (i + 1, j) to (i, j + 1), the one with (i, j). The second is the other.
/// </summary>
public static class GroundCell
{
    /// <summary>Hidden: not drawn, but there to stand on. Open: not there at all, and hidden too.</summary>
    public const byte Turned = 1, FirstHidden = 2, SecondHidden = 4, FirstOpen = 8, SecondOpen = 16, Hidden = FirstHidden | SecondHidden, Open = FirstOpen | SecondOpen;
}

/// <summary>
/// The ground's height, normal and layers, over the tiles that are loaded. A service: tiles are added and removed as they stream.
/// Any number of threads may ask while none adds, removes or changes. Asking allocates nothing.
/// <para>
/// A cell of the surface is two triangles, cut along the diagonal <see cref="CellAt"/> tells, and where the ground is finer
/// <see cref="TerrainSettings.Detail"/> squared cells cut along the same one. Whatever draws the ground or collides with it must cut it the same way.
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
        if (!tile.Prepared) CheckSizes(Settings, tile);
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                if ((dx | dz) != 0 && Tile(tile.X + dx, tile.Z + dz) is { } beside) CheckEdge(tile, beside, dx, dz);
        Put(tile);
    }

    /// <summary>
    /// Works out beforehand what <see cref="Add(TerrainTile)"/> needs to know of a tile, on any thread: there it costs next to nothing then. Its layers must not
    /// change between the two.
    /// </summary>
    public void Prepare(TerrainTile tile, TerrainBuffers buffers = null)
    {
        CheckSizes(Settings, tile);
        tile.Cut = CutOf(Settings, tile, buffers);
        tile.Prepared = true;
    }

    /// <summary>Adds a tile without a look at its edges.</summary>
    internal void Put(TerrainTile tile)
    {
        tile.Layers ??= new byte[layers.Length][];
        tile.LayerRevisions ??= new int[layers.Length];
        if (!tile.Prepared) tile.Cut = CutOf(Settings, tile);
        tile.Prepared = false;
        tile.Revision = tile.MaterialRevision = ++changes;
        Array.Fill(tile.LayerRevisions, changes);
        if (tile.Detail != null) Array.Fill(tile.DetailRevisions ??= new int[tile.Detail.Length], changes);
        tiles[(tile.X, tile.Z)] = tile;
    }

    public void Remove(int tileX, int tileZ) { if (tiles.Remove((tileX, tileZ))) changes++; }

    /// <summary>Another number after each change of anything, tiles that come and go too: while it is the same, so is the terrain.</summary>
    public int Changes => changes;

    /// <summary>
    /// A number that is another one after each change to a tile's heights, to its finer ones or to how its cells are cut, and after the tile
    /// is added anew: what is made from the tile is made again then. 0 for a tile that is not loaded.
    /// </summary>
    public int Revision(int tileX, int tileZ) => Tile(tileX, tileZ)?.Revision ?? 0;

    /// <summary>What a cell of the ground is (<see cref="GroundCell"/>); cell (0, 0) begins at the world's origin. 0 where no tile is loaded.</summary>
    public byte CellAt(int cellX, int cellZ)
    {
        int tx = (int)NavMath.FloorDiv(cellX, cells), tz = (int)NavMath.FloorDiv(cellZ, cells);
        return Tile(tx, tz)?.Cut is { } cut ? cut[(int)((cellZ - (long)tz * cells) * cells + cellX - (long)tx * cells)] : (byte)0;
    }

    /// <summary>The height of the surface in metres. False where no tile is loaded, and in an open hole.</summary>
    public bool TryHeight(float x, float z, out float height)
    {
        height = 0;
        if (!Find(x, z, out var at) || at.Open) return false;
        double sample = On(at.H00, at.H10, at.H01, at.H11, at.A, at.B, at.Turned);
        if (at.Block is { } block)
        {
            var fine = Fine(in at, block);
            sample += On(fine.H00, fine.H10, fine.H01, fine.H11, fine.A, fine.B, at.Turned);
        }
        height = (float)(Settings.Base + sample * Settings.Step);
        return true;
    }

    /// <summary>Whether a tile is loaded at a point, in a hole too.</summary>
    public bool Covers(float x, float z) => Find(x, z, out _);

    /// <summary>The normal of the triangle under a point. False where no tile is loaded, and in an open hole.</summary>
    public bool TryNormal(float x, float z, out Vector3 normal)
    {
        normal = Vector3.UnitY;
        if (!Find(x, z, out var at) || at.Open) return false;
        float rise = Settings.Step * 1000 / spacing;
        var (alongX, alongZ) = at.Slope;
        if (at.Block is { } block)
        {
            var (fineX, fineZ) = Fine(in at, block).Slope;
            alongX += fineX * Settings.Detail; alongZ += fineZ * Settings.Detail;
        }
        normal = Vector3.Normalize(new(-alongX * rise, 1, -alongZ * rise));
        return true;
    }

    /// <summary>The height at a place in a cell (0 to 1), on its triangle there.</summary>
    static double On(double h00, double h10, double h01, double h11, double a, double b, bool turned) =>
        turned ? a + b <= 1 ? h00 * (1 - a - b) + h10 * a + h01 * b : h11 * (a + b - 1) + h01 * (1 - a) + h10 * (1 - b)
        : a >= b ? h00 * (1 - a) + h10 * (a - b) + h11 * b : h00 * (1 - b) + h01 * (b - a) + h11 * a;

    /// <summary>The same in whole numbers, times the cell's side <paramref name="s"/>: <paramref name="a"/> and <paramref name="b"/> are from 0 to it.</summary>
    static long On(in Cell at, long a, long b, long s) =>
        at.Turned ? a + b <= s ? at.H00 * (s - a - b) + at.H10 * a + at.H01 * b : at.H11 * (a + b - s) + at.H01 * (s - a) + at.H10 * (s - b)
        : a >= b ? at.H00 * (s - a) + at.H10 * (a - b) + at.H11 * b : at.H00 * (s - b) + at.H01 * (b - a) + at.H11 * a;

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
        if ((at.Flags & ((at.Turned ? a + b <= s : a >= b) ? GroundCell.FirstOpen : GroundCell.SecondOpen)) != 0) return false;
        long sum = On(in at, a, b, s);
        if (at.Block is { } block)
        {
            // (a fine cell's side divides the cell's: its share times the split is in the same parts)
            int split = Settings.Detail;
            long part = s / split, u = Math.Min(a / part, split - 1), v = Math.Min(b / part, split - 1);
            sum += split * On(Fine(in at, block, (int)u, (int)v), a - u * part, b - v * part, part);
        }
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
    /// <param name="holes">It goes through open holes. False: it meets the ground that would be there, as a tool needs to fill them.</param>
    public bool TryRaycast(Vector3 from, Vector3 direction, float distance, out Vector3 at, bool holes = true)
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
                if (!holes) cell.Flags &= GroundCell.Turned;
                double over = (from.Y - Settings.Base) / (double)Settings.Step, rise = direction.Y / (double)Settings.Step, best = double.MaxValue;
                if (cell.Block is not { } block) best = Meet(Whole(in cell), u - i, v - j, du, dv, over, rise, t, end);
                else
                {
                    // (the same again over the fine cells in it)
                    int split = Settings.Detail;
                    double fu = (u - i) * split, fv = (v - j) * split, fdu = du * split, fdv = dv * split, s = t;
                    int p = Math.Clamp((int)Math.Floor(fu + fdu * s), 0, split - 1), q = Math.Clamp((int)Math.Floor(fv + fdv * s), 0, split - 1);
                    while (p >= 0 && q >= 0 && p < split && q < split)
                    {
                        double toX = fdu > 0 ? (p + 1 - fu) / fdu : fdu < 0 ? (p - fu) / fdu : double.MaxValue, toZ = fdv > 0 ? (q + 1 - fv) / fdv : fdv < 0 ? (q - fv) / fdv : double.MaxValue;
                        double stop = Math.Min(end, Math.Min(toX, toZ));
                        best = Meet(Whole(in cell, block, p, q), fu - p, fv - q, fdu, fdv, over, rise, s, stop);
                        if (best <= distance || stop >= end) break;
                        s = stop;
                        if (toX <= toZ) p += Math.Sign(fdu); else q += Math.Sign(fdv);
                    }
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

    /// <summary>A cell with its corners' heights in steps, which may be parts of one, and which of its triangles are not there.</summary>
    struct Facet { public double H00, H10, H01, H11; public bool Turned, NoFirst, NoSecond; }

    static Facet Whole(in Cell at) => new()
    {
        H00 = at.H00, H10 = at.H10, H01 = at.H01, H11 = at.H11, Turned = at.Turned, NoFirst = (at.Flags & GroundCell.FirstOpen) != 0, NoSecond = (at.Flags & GroundCell.SecondOpen) != 0,
    };

    /// <summary>A fine cell with its whole heights. Each of its triangles lies in one of the coarse cell's, and is gone when that is.</summary>
    Facet Whole(in Cell at, short[] block, int p, int q)
    {
        int split = Settings.Detail;
        var fine = Fine(in at, block, p, q);
        var (first, second) = GroundDetail.InFirst(at.Turned, split, p, q);
        return new()
        {
            H00 = Coarse(in at, p, q) + fine.H00, H10 = Coarse(in at, p + 1, q) + fine.H10, H01 = Coarse(in at, p, q + 1) + fine.H01, H11 = Coarse(in at, p + 1, q + 1) + fine.H11, Turned = at.Turned,
            NoFirst = (at.Flags & (first ? GroundCell.FirstOpen : GroundCell.SecondOpen)) != 0, NoSecond = (at.Flags & (second ? GroundCell.FirstOpen : GroundCell.SecondOpen)) != 0,
        };

        double Coarse(in Cell c, int x, int z) => On(c.H00, c.H10, c.H01, c.H11, x / (double)split, z / (double)split, c.Turned);
    }

    /// <summary>How far along a ray it meets one of a cell's triangles, between two distances; the greatest number when it meets none. The ray begins at (u, v) from the cell's corner.</summary>
    static double Meet(in Facet cell, double u, double v, double du, double dv, double over, double rise, double from, double to)
    {
        double best = double.MaxValue;
        // Each triangle is a plane over the cell: height = corner + a * alongX + b * alongZ.
        for (int half = 0; half < 2; half++)
        {
            bool first = half == 0;
            if (first ? cell.NoFirst : cell.NoSecond) continue;
            double alongX = first ? cell.H10 - cell.H00 : cell.H11 - cell.H01, alongZ = cell.Turned == first ? cell.H01 - cell.H00 : cell.H11 - cell.H10;
            double corner = cell.Turned && !first ? cell.H10 + cell.H01 - cell.H11 : cell.H00;
            double closing = rise - alongX * du - alongZ * dv;
            if (closing == 0) continue;
            double hit = (corner + alongX * u + alongZ * v - over) / closing;
            if (hit < from - 1e-6 || hit > to + 1e-6 || hit >= best) continue;
            double a = u + du * hit, b = v + dv * hit, past = cell.Turned ? 1 - a - b : a - b;
            if (first ? past >= -1e-6 : past <= 1e-6) best = hit;
        }
        return best;
    }

    // ---------------------------------------------------------------- how the cells are cut
    /// <summary>What the layers that shape the ground make of a tile's cells; null: all 0.</summary>
    internal static byte[] CutOf(TerrainSettings settings, TerrainTile tile, TerrainBuffers buffers = null)
    {
        bool any = settings.Turned;
        for (int l = 0; l < settings.Layers.Length; l++) any |= settings.Layers[l].Shape != null && tile.Layers?[l] != null;
        if (!any) return null;
        int side = settings.TileSamples - 1;
        var cut = buffers?.Bytes(side * side) ?? new byte[side * side];
        for (int i = 0; i < cut.Length; i++) cut[i] = CutOf(settings, tile, i);
        return cut;
    }

    static byte CutOf(TerrainSettings settings, TerrainTile tile, int cell)
    {
        bool turned = settings.Turned;
        int gone = 0;
        for (int l = 0; l < settings.Layers.Length; l++)
        {
            if (settings.Layers[l].Shape is not { } shape || tile.Layers?[l] is not { } grid) continue;
            if (shape == TerrainLayerSettings.Diagonals) turned ^= grid[cell] != 0; else gone |= grid[cell];
        }
        int open = (gone >> 2) & 3;
        return (byte)((turned ? GroundCell.Turned : 0) | (((gone & 3) | open) << 1) | (open << 3));
    }

    /// <summary>A layer's grid in a tile was changed, at one cell or (-1) anywhere.</summary>
    internal void Reshape(TerrainTile tile, int layer, int cell)
    {
        if (Settings.Layers[layer].Shape == null) return;
        if (cell < 0 || tile.Cut == null) tile.Cut = CutOf(Settings, tile); else tile.Cut[cell] = CutOf(Settings, tile, cell);
        tile.Revision = changes;
    }

    // ---------------------------------------------------------------- the finer ground
    // Fine samples and blocks are numbered over the whole world, as the samples are: fine sample (0, 0) and block (0, 0) are at its origin.
    TerrainTile TileOfBlock(int blockX, int blockZ, out int block)
    {
        int across = Settings.BlocksAcross, tx = (int)NavMath.FloorDiv(blockX, across), tz = (int)NavMath.FloorDiv(blockZ, across);
        block = (blockZ - tz * across) * across + blockX - tx * across;
        return Tile(tx, tz);
    }

    /// <summary>Whether a block of the ground is finer.</summary>
    public bool HasDetail(int blockX, int blockZ) => TileOfBlock(blockX, blockZ, out int block)?.Detail?[block] != null;

    /// <summary>The block a fine sample is in, or with a step back the one before it. False: the sample is not on that one's edge.</summary>
    bool BlockOf(int fineX, int fineZ, int backX, int backZ, out int blockX, out int blockZ, out int at)
    {
        int span = Settings.BlockSamples - 1;
        blockX = (int)NavMath.FloorDiv(fineX, span); blockZ = (int)NavMath.FloorDiv(fineZ, span);
        int i = fineX - blockX * span, j = fineZ - blockZ * span;
        at = (backZ == 1 ? span : j) * (span + 1) + (backX == 1 ? span : i);
        blockX -= backX; blockZ -= backZ;
        return (backX == 0 || i == 0) && (backZ == 0 || j == 0);
    }

    /// <summary>How far the ground is above the coarse surface at a fine sample, in steps; 0 where it is not finer.</summary>
    public short Offset(int fineX, int fineZ)
    {
        if (Settings.Detail == 0) return 0;
        for (int k = 0; k < 4; k++)
            if (BlockOf(fineX, fineZ, k & 1, k >> 1, out int bx, out int bz, out int at) && TileOfBlock(bx, bz, out int block)?.Detail?[block] is { } offsets) return offsets[at];
        return 0;
    }

    /// <summary>The height in metres at a fine sample, in a hole too. False where no tile is loaded.</summary>
    public bool TryFine(int fineX, int fineZ, out float height)
    {
        height = 0;
        int split = Settings.Detail;
        if (split == 0) return false;
        long i = NavMath.FloorDiv(fineX, split), j = NavMath.FloorDiv(fineZ, split);
        double a = (fineX - i * split) / (double)split, b = (fineZ - j * split) / (double)split;
        if (!Corners(i, j, a == 0, b == 0, out var at, out bool endX, out bool endZ)) return false;
        height = (float)(Settings.Base + (On(at.H00, at.H10, at.H01, at.H11, endX ? 1 : a, endZ ? 1 : b, at.Turned) + Offset(fineX, fineZ)) * Settings.Step);
        return true;
    }

    /// <summary>Makes a block finer: its offsets are 0 until they are set. False: no tile is loaded there, or it was finer already.</summary>
    public bool AddDetail(int blockX, int blockZ)
    {
        if (Settings.Detail == 0) throw new InvalidOperationException("the terrain's settings allow no finer ground (Detail)");
        if (TileOfBlock(blockX, blockZ, out int block) is not { } tile || tile.Detail?[block] != null) return false;
        PutDetail(tile, block, new short[Settings.BlockSamples * Settings.BlockSamples]);
        return true;
    }

    /// <summary>Makes a block as coarse as it was. What its finer neighbours have on their edge with it becomes 0.</summary>
    public bool RemoveDetail(int blockX, int blockZ)
    {
        if (TileOfBlock(blockX, blockZ, out int block) is not { Detail: { } blocks } tile || blocks[block] == null) return false;
        PutDetail(tile, block, null);
        int span = Settings.BlockSamples - 1, x0 = blockX * span, z0 = blockZ * span;
        for (int k = 0; k <= span; k++) { SetOffset(x0 + k, z0, 0); SetOffset(x0 + k, z0 + span, 0); SetOffset(x0, z0 + k, 0); SetOffset(x0 + span, z0 + k, 0); }
        return true;
    }

    /// <summary>
    /// Sets how far the ground is above the coarse surface at a fine sample, in every block that has it. On an edge with ground that is
    /// not finer it stays 0, or there would be a crack. False when no block has it.
    /// </summary>
    public bool SetOffset(int fineX, int fineZ, short offset)
    {
        if (Settings.Detail == 0) return false;
        bool found = false, all = true;
        for (int k = 0; k < 4; k++)
            if (BlockOf(fineX, fineZ, k & 1, k >> 1, out int bx, out int bz, out _)) { bool there = HasDetail(bx, bz); found |= there; all &= there; }
        if (!found) return false;
        if (!all) offset = 0;
        for (int k = 0; k < 4; k++)
            if (BlockOf(fineX, fineZ, k & 1, k >> 1, out int bx, out int bz, out int at) && TileOfBlock(bx, bz, out int block) is { Detail: { } blocks } tile && blocks[block] is { } offsets && offsets[at] != offset)
            {
                offsets[at] = offset;
                tile.Revision = tile.DetailRevisions[block] = ++changes;
            }
        return true;
    }

    /// <summary>Puts a block's offsets in place of those a loaded tile has; the array is kept, null for none. Its neighbours' edges are the caller's to fit.</summary>
    public void SetDetail(int tileX, int tileZ, int block, short[] offsets)
    {
        if (offsets != null && offsets.Length != Settings.BlockSamples * Settings.BlockSamples) throw new ArgumentException($"{offsets.Length} offsets, not {Settings.BlockSamples} squared");
        PutDetail(Loaded(tileX, tileZ), block, offsets);
    }

    void PutDetail(TerrainTile tile, int block, short[] offsets)
    {
        int blocks = Settings.BlocksAcross * Settings.BlocksAcross;
        tile.Detail ??= new short[blocks][];
        tile.DetailRevisions ??= new int[blocks];
        tile.Detail[block] = offsets;
        tile.Revision = tile.DetailRevisions[block] = ++changes;
        if (offsets == null && !Array.Exists(tile.Detail, d => d != null)) tile.Detail = null;
    }

    /// <summary>Another number after each change to a block's offsets, and after its tile is added anew; 0 for one that never had any.</summary>
    public int DetailRevision(int tileX, int tileZ, int block) => Tile(tileX, tileZ)?.DetailRevisions?[block] ?? 0;

    /// <summary>A layer by its name in the settings. Keep it: it is the same object for as long as the terrain is.</summary>
    public TerrainLayer Layer(string name) =>
        Settings.LayerIndex(name) is >= 0 and var i ? layers[i] : throw new ArgumentException($"the terrain has no layer {name}");

    internal int NextChange() => ++changes;

    /// <summary>The corners of the cell a point is in, and where in the cell it is (0 to 1).</summary>
    struct Cell
    {
        public long H00, H10, H01, H11;
        public double A, B;
        /// <summary>The bits of <see cref="GroundCell"/>.</summary>
        public byte Flags;
        /// <summary>The offsets of the block it is in, or null, and its place in the block.</summary>
        public short[] Block;
        public int InX, InZ;

        public readonly bool Turned => (Flags & GroundCell.Turned) != 0;
        /// <summary>The point is in its first triangle.</summary>
        public readonly bool First => Turned ? A + B <= 1 : A >= B;
        public readonly bool Open => (Flags & GroundCell.Open) != 0 && (Flags & (First ? GroundCell.FirstOpen : GroundCell.SecondOpen)) != 0;
        /// <summary>How far the triangle under the point rises over the cell, along x and z.</summary>
        public readonly (float X, float Z) Slope => (First ? H10 - H00 : H11 - H01, First == Turned ? H01 - H00 : H11 - H10);
    }

    /// <summary>The fine cell under the point of a cell: its corners are offsets.</summary>
    Cell Fine(in Cell at, short[] block)
    {
        int split = Settings.Detail;
        double a = at.A * split, b = at.B * split;
        int u = Math.Min((int)a, split - 1), v = Math.Min((int)b, split - 1);
        var fine = Fine(in at, block, u, v);
        fine.A = a - u; fine.B = b - v;
        return fine;
    }

    Cell Fine(in Cell at, short[] block, int u, int v)
    {
        int split = Settings.Detail, n = Settings.BlockSamples, first = (at.InZ * split + v) * n + at.InX * split + u;
        return new() { H00 = block[first], H10 = block[first + 1], H01 = block[first + n], H11 = block[first + n + 1], Flags = (byte)(at.Flags & GroundCell.Turned) };
    }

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
                int n = cells + 1, ci = endX ? cells - 1 : li, cj = endZ ? cells - 1 : lj, first = cj * n + ci;
                var h = tile.Heights;
                at.H00 = h[first]; at.H10 = h[first + 1]; at.H01 = h[first + n]; at.H11 = h[first + n + 1];
                if (tile.Cut != null) at.Flags = tile.Cut[cj * cells + ci];
                if (tile.Detail != null)
                {
                    int side = Settings.BlockCells;
                    at.Block = tile.Detail[cj / side * Settings.BlocksAcross + ci / side];
                    at.InX = ci % side; at.InZ = cj % side;
                }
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
        if (tile.Detail != null)
        {
            Need(settings.Detail > 0, "is finer in places, which the settings do not allow (Detail)");
            Need(tile.Detail.Length == settings.BlocksAcross * settings.BlocksAcross, $"has {tile.Detail.Length} blocks, not {settings.BlocksAcross} squared");
            foreach (var block in tile.Detail) Need(block == null || block.Length == settings.BlockSamples * settings.BlockSamples, $"has a block of {block?.Length} offsets, not {settings.BlockSamples} squared");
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
        if (tile.Detail == null && beside.Detail == null) return;
        int fine = cells * Settings.Detail;
        for (int j = dz > 0 ? fine : 0; j <= (dz < 0 ? 0 : fine); j++)
            for (int i = dx > 0 ? fine : 0; i <= (dx < 0 ? 0 : fine); i++)
                if (GroundDetail.OffsetIn(Settings, tile, i, j) != GroundDetail.OffsetIn(Settings, beside, i - dx * fine, j - dz * fine))
                    throw new InvalidDataException($"tiles {tile.X}_{tile.Z} and {beside.X}_{beside.Z} do not meet: their finer ground is not the same at fine sample {i}, {j} of the first");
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
        terrain.Reshape(tile, index, at);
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
        terrain.Reshape(tile, index, -1);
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
