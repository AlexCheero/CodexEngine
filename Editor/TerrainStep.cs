using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Editor;

/// <summary>What a step of undo changes besides the texts of a document's parts.</summary>
public interface ISideStep
{
    /// <summary>About how much it holds, in bytes.</summary>
    long Size { get; }
    /// <summary>Puts back what it holds and takes up what was there: done twice, nothing has changed.</summary>
    void Swap();
    /// <summary>Before anything of the step is put back: what <see cref="Swap"/> needs is loaded. Throws when it cannot be, and then nothing is undone.</summary>
    void Ready() { }
}

/// <summary>A rectangle of a tile's samples or cells.</summary>
public readonly record struct TileArea(int X, int Z, int Width, int Height);

/// <summary>Takes down tiles before they are changed, to make of the difference a step of undo.</summary>
/// <param name="need">Loads the tiles with a sample in a rectangle of the world's (first and last x and z), where not all are loaded (<see cref="TerrainDocument.Need"/>); or null.</param>
public sealed class TerrainRecord(Terrain terrain, Action<int, int, int, int> need = null)
{
    readonly List<TerrainPart> done = new();
    readonly Dictionary<(int X, int Z), TerrainTile> before = new();

    /// <summary>To be called before a tile is changed for the first time.</summary>
    public void Keep(TerrainTile tile)
    {
        if (before.ContainsKey((tile.X, tile.Z))) return;
        before[(tile.X, tile.Z)] = new TerrainTile
        {
            X = tile.X, Z = tile.Z, Heights = (ushort[])tile.Heights.Clone(), Materials = tile.Materials, Weights = (byte[])tile.Weights?.Clone(),
            Layers = Array.ConvertAll(tile.Layers, l => (byte[])l?.Clone()), Detail = tile.Detail == null ? null : Array.ConvertAll(tile.Detail, d => (short[])d?.Clone()),
        };
    }

    /// <summary>The tiles with a sample in a rectangle of the world's, its edges included.</summary>
    public void Keep(int x0, int z0, int x1, int z1)
    {
        int cells = terrain.Settings.TileSamples - 1;
        need?.Invoke(x0, z0, x1, z1);
        foreach (var tile in terrain.Tiles)
            if (tile.X * cells <= x1 && (tile.X + 1) * cells >= x0 && tile.Z * cells <= z1 && (tile.Z + 1) * cells >= z0) Keep(tile);
    }

    public void KeepAll() { foreach (var tile in terrain.Tiles) Keep(tile); }

    /// <summary>Nothing more is done to a tile: only what changed in it is held on to. For what goes over a whole terrain.</summary>
    public void Close(int x, int z)
    {
        if (!before.Remove((x, z), out var was)) return;
        var part = Part(was);
        if (part.Size > 0) done.Add(part);
    }

    /// <summary>The step that undoes what was done since, or null when nothing was.</summary>
    public TerrainStep End()
    {
        var parts = new List<TerrainPart>(done);
        foreach (var was in before.Values) if (Part(was) is { Size: > 0 } part) parts.Add(part);
        before.Clear(); done.Clear();
        return parts.Count == 0 ? null : new TerrainStep(terrain, parts, need);
    }

    TerrainPart Part(TerrainTile was)
    {
        int n = terrain.Settings.TileSamples;
        var now = terrain.Tile(was.X, was.Z);
        var part = new TerrainPart { X = was.X, Z = was.Z };
        if (Difference<ushort>(was.Heights, now.Heights, n, 1) is { } heights) { part.HeightArea = heights; part.Heights = Cut<ushort>(was.Heights, n, 1, heights); }
        if (!was.Materials.AsSpan().SequenceEqual(now.Materials) || was.Weights == null != (now.Weights == null))
        {
            part.Materials = was.Materials; part.WeightArea = new(0, 0, n, n); part.Weights = was.Weights;
        }
        else if (was.Weights != null && Difference<byte>(was.Weights, now.Weights, n, 4) is { } weights) { part.WeightArea = weights; part.Weights = Cut<byte>(was.Weights, n, 4, weights); }
        for (int i = 0; i < was.Layers.Length; i++)
        {
            if (now.Layers[i] == null) continue;
            int side = terrain.Settings.LayerSide(i);
            var old = was.Layers[i] ?? new byte[side * side];
            if (Difference<byte>(old, now.Layers[i], side, 1) is { } cells) part.Layers.Add((i, cells, Cut<byte>(old, side, 1, cells)));
        }
        for (int i = 0; i < Math.Max(was.Detail?.Length ?? 0, now.Detail?.Length ?? 0); i++)
        {
            short[] old = was.Detail?[i], its = now.Detail?[i];
            if (old == null != (its == null) || !old.AsSpan().SequenceEqual(its)) part.Blocks.Add((i, old));
        }
        return part;
    }

    static TileArea? Difference<T>(ReadOnlySpan<T> was, ReadOnlySpan<T> now, int side, int each) where T : unmanaged, IEquatable<T>
    {
        int row = side * each, x0 = int.MaxValue, x1 = -1, z0 = -1, z1 = -1;
        for (int z = 0; z < side; z++)
        {
            var a = was.Slice(z * row, row); var b = now.Slice(z * row, row);
            int first = a.CommonPrefixLength(b);
            if (first == row) continue;
            int last = row - 1;
            while (a[last].Equals(b[last])) last--;
            if (z0 < 0) z0 = z;
            z1 = z; x0 = Math.Min(x0, first / each); x1 = Math.Max(x1, last / each);
        }
        return z0 < 0 ? null : new(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
    }

    internal static T[] Cut<T>(ReadOnlySpan<T> grid, int side, int each, TileArea area)
    {
        var cut = new T[area.Width * area.Height * each];
        for (int z = 0; z < area.Height; z++) grid.Slice(((area.Z + z) * side + area.X) * each, area.Width * each).CopyTo(cut.AsSpan(z * area.Width * each));
        return cut;
    }
}

/// <summary>What a step holds of one tile: the rectangles that changed.</summary>
sealed class TerrainPart
{
    public int X, Z;
    public TileArea HeightArea, WeightArea;
    public ushort[] Heights;
    /// <summary>The list when that changed, and then all the weights there were.</summary>
    public string[] Materials;
    public byte[] Weights;
    public readonly List<(int Layer, TileArea Area, byte[] Values)> Layers = new();
    /// <summary>The blocks whose finer ground changed, with all their offsets, or null for one that had none.</summary>
    public readonly List<(int Block, short[] Offsets)> Blocks = new();
    public long Size => Blocks.Sum(b => 16 + (b.Offsets?.Length ?? 0) * 2L) + (Heights?.Length ?? 0) * 2L + (Weights?.Length ?? 0) + (Materials != null ? 64 : 0) + Layers.Sum(l => (long)l.Values.Length);
}

/// <summary>A change to a terrain's heights, materials, layers and finer ground: for each tile the rectangles that differ, with what stands there on the other side of the step.</summary>
public sealed class TerrainStep : ISideStep
{
    readonly Terrain terrain;
    readonly Action<int, int, int, int> need;
    List<TerrainPart> parts;

    internal TerrainStep(Terrain terrain, List<TerrainPart> parts, Action<int, int, int, int> need) { this.terrain = terrain; this.parts = parts; this.need = need; }

    public long Size => parts.Sum(p => p.Size);

    /// <summary>Where the surface changed, also by how its cells are cut or by finer ground: the least and greatest x and z of each rectangle, in metres.</summary>
    public IEnumerable<(float X0, float Z0, float X1, float Z1)> Ground()
    {
        float spacing = terrain.Settings.Spacing; int cells = terrain.Settings.TileSamples - 1;
        foreach (var p in parts)
        {
            if (p.Heights != null)
            {
                float x = (p.X * cells + p.HeightArea.X) * spacing, z = (p.Z * cells + p.HeightArea.Z) * spacing;
                yield return (x, z, x + (p.HeightArea.Width - 1) * spacing, z + (p.HeightArea.Height - 1) * spacing);
            }
            foreach (var (layer, area, _) in p.Layers)
                if (terrain.Settings.Layers[layer].Shape != null)
                {
                    float x = (p.X * cells + area.X) * spacing, z = (p.Z * cells + area.Z) * spacing;
                    yield return (x, z, x + area.Width * spacing, z + area.Height * spacing);
                }
            foreach (var (block, _) in p.Blocks)
            {
                int side = terrain.Settings.BlockCells, across = terrain.Settings.BlocksAcross;
                float x = (p.X * cells + block % across * side) * spacing, z = (p.Z * cells + block / across * side) * spacing;
                yield return (x, z, x + side * spacing, z + side * spacing);
            }
        }
    }

    public void Ready()
    {
        int cells = terrain.Settings.TileSamples - 1;
        foreach (var part in parts)
        {
            // (the tile itself, and those that share the heights on its edges)
            need?.Invoke(part.X * cells + 1, part.Z * cells + 1, part.X * cells + 1, part.Z * cells + 1);
            if (part.Heights != null)
            {
                int x = part.X * cells + part.HeightArea.X, z = part.Z * cells + part.HeightArea.Z;
                need?.Invoke(x, z, x + part.HeightArea.Width - 1, z + part.HeightArea.Height - 1);
            }
            if (terrain.Tile(part.X, part.Z) == null) throw new InvalidOperationException($"nothing done: the terrain has no tile {part.X}_{part.Z} any more");
        }
    }

    public void Swap()
    {
        Ready();
        // (all read before one is written: two tiles share the samples between them)
        var now = parts.ConvertAll(Now);
        foreach (var part in parts) Write(part);
        parts = now;
    }

    TerrainPart Now(TerrainPart part)
    {
        var tile = terrain.Tile(part.X, part.Z);
        int n = terrain.Settings.TileSamples;
        var now = new TerrainPart { X = part.X, Z = part.Z, HeightArea = part.HeightArea, WeightArea = part.WeightArea };
        if (part.Heights != null) now.Heights = TerrainRecord.Cut<ushort>(tile.Heights, n, 1, part.HeightArea);
        if (part.Materials != null) { now.Materials = tile.Materials; now.Weights = (byte[])tile.Weights?.Clone(); }
        else if (part.Weights != null) now.Weights = TerrainRecord.Cut<byte>(tile.Weights, n, 4, part.WeightArea);
        foreach (var (layer, area, _) in part.Layers)
        {
            int side = terrain.Settings.LayerSide(layer);
            now.Layers.Add((layer, area, TerrainRecord.Cut<byte>(tile.Layers[layer] ?? new byte[side * side], side, 1, area)));
        }
        // (the arrays themselves change hands: the terrain has no more to do with one it was given another for)
        foreach (var (block, _) in part.Blocks) now.Blocks.Add((block, tile.Detail?[block]));
        return now;
    }

    void Write(TerrainPart part)
    {
        int cells = terrain.Settings.TileSamples - 1;
        foreach (var (block, offsets) in part.Blocks) terrain.SetDetail(part.X, part.Z, block, offsets);
        if (part.Heights != null) terrain.SetSamples(part.X * cells + part.HeightArea.X, part.Z * cells + part.HeightArea.Z, part.HeightArea.Width, part.HeightArea.Height, part.Heights);
        if (part.Materials != null) terrain.SetMaterials(part.X, part.Z, part.Materials);
        if (part.Weights != null) terrain.SetWeights(part.X, part.Z, part.WeightArea.X, part.WeightArea.Z, part.WeightArea.Width, part.WeightArea.Height, part.Weights);
        else if (part.Materials != null) terrain.ClearWeights(part.X, part.Z);
        foreach (var (index, area, values) in part.Layers)
        {
            var layer = terrain.Layer(terrain.Settings.Layers[index].Name);
            int side = terrain.Settings.LayerSide(index);
            for (int i = 0; i < values.Length; i++) layer.SetCell(part.X * side + area.X + i % area.Width, part.Z * side + area.Z + i / area.Width, values[i]);
        }
    }
}
