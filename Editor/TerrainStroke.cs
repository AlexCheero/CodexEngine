using System.Numerics;
using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Editor;

public enum BrushKind { Raise, Lower, Smooth, Flatten, Height, Noise, Stamp, Plateau, Ramp, Cliff, Material, Layer, Plain }

/// <summary>What a brush does, and how big and strong it is.</summary>
public sealed record TerrainBrush
{
    public BrushKind Kind;
    /// <summary>Metres. A ramp is twice as wide.</summary>
    public float Radius = 10;
    /// <summary>RAISE, LOWER and NOISE: metres a second; STAMP: the height of a white pixel in metres; the others: how fast they get there.</summary>
    public float Strength = 4;
    /// <summary>The share of the radius over which it fades out, 0 (a hard edge) to 1.</summary>
    public float Falloff = .5f;
    /// <summary>HEIGHT: the height it makes. PLATEAU: the level, or NaN for the one nearest to each place.</summary>
    public float Height = float.NaN;
    /// <summary>NOISE: how far one hill is from the next, in metres.</summary>
    public float Grain = 12;
    public int Seed = 1;
    /// <summary>STAMP: the picture, 16-bit samples, and how many are in a row.</summary>
    public ushort[] Stamp;
    public int StampWidth;
    /// <summary>MATERIAL: its name. LAYER: the layer's.</summary>
    public string Name;
    /// <summary>LAYER: the value painted.</summary>
    public byte Value;
    /// <summary>
    /// The brushes that shape the ground work on its finer samples (<see cref="TerrainSettings.Detail"/>), in blocks that become finer where
    /// they change something; the coarse ones under them stay. PLAIN, which takes the finer ground away again, always does.
    /// </summary>
    public bool Fine;
}

/// <summary>
/// One stroke of a brush over a terrain, from the press to the release, at all images of the symmetry. It works on heights that are
/// not rounded, so that a slow one adds up, and takes down what it changes for undo. It needs no window.
/// </summary>
public sealed class TerrainStroke
{
    const int PageSide = 64;
    /// <summary>The most finer samples from a brush's middle to its edge: one more metre costs much more there than on the coarse ones.</summary>
    const int MostFine = 160;
    /// <summary>Heights in metres as the stroke has them, and as they were; NaN where there is no tile. On the finer ground also the coarse surface under it.</summary>
    sealed class Page { public readonly float[] Now = new float[PageSide * PageSide], Start = new float[PageSide * PageSide]; public float[] Coarse; }
    /// <summary>A tile's weights as the stroke has them, and the place of its material in the tile's list: -1 none yet, -2 refused.</summary>
    sealed class Paint { public float[] Weights; public int Slot = -1; }

    readonly Terrain terrain;
    readonly TerrainBrush brush;
    readonly Symmetry symmetry;
    readonly TerrainRecord record;
    readonly Action<int, int, int, int> need;
    readonly Dictionary<(int, int), Page> pages = new();
    readonly Dictionary<(int, int), Paint> paints = new();
    readonly List<(int X, int Z, float Height)> made = new();
    readonly float spacing, target;
    /// <summary>How many of the samples it shapes lie along a cell, and how far apart they are: 1 and the spacing, but on the finer ground.</summary>
    readonly int split = 1;
    readonly float step;
    readonly HashSet<(int X, int Z)> blocks = new();
    readonly Vector2 first;
    Vector2 last;
    bool pressed;

    /// <summary>What could not be done, or null.</summary>
    public string Refused { get; private set; }

    /// <param name="at">The place (x, z) first clicked: FLATTEN takes its height from there, a RAMP begins there.</param>
    /// <param name="need">Where not all tiles are loaded: loads those with a sample in a rectangle, first and last x and z (<see cref="TerrainDocument.Need"/>). The stroke calls it for all it reaches, its images too.</param>
    public TerrainStroke(Terrain terrain, TerrainBrush brush, Symmetry symmetry, Vector2 at, Action<int, int, int, int> need = null)
    {
        this.terrain = terrain; this.brush = brush; this.symmetry = symmetry; first = last = at;
        this.need = need;
        record = new TerrainRecord(terrain, need);
        spacing = step = terrain.Settings.SpacingMillimetres / 1000f;
        bool fine = brush.Kind == BrushKind.Plain || brush.Fine && brush.Kind is not (BrushKind.Material or BrushKind.Layer);
        if (fine && terrain.Settings.Detail > 0) { split = terrain.Settings.Detail; step = spacing / split; }
        string missing = null;
        if (brush.Kind == BrushKind.Flatten) missing = Trying(() => NeedAt(at));
        target = brush.Kind == BrushKind.Flatten && terrain.TryHeight(at.X, at.Y, out float under) ? under : brush.Height;
        Refused = missing ?? brush.Kind switch
        {
            _ when fine && split == 1 => "the ground is nowhere finer: terrain.json says no Detail",
            _ when fine && brush.Radius > MostFine * step => $"the brush is too big for the finer ground: {MostFine * step:0.##} m at most",
            BrushKind.Flatten or BrushKind.Height when float.IsNaN(target) => "there is no height to make",
            BrushKind.Plateau when terrain.Settings.Levels.Length == 0 && float.IsNaN(target) => "the terrain has no levels: add one",
            BrushKind.Cliff when terrain.Settings.Levels.Length < 2 => "a cliff stands between two levels: add them",
            BrushKind.Stamp when brush.Stamp == null => "no picture to stamp",
            BrushKind.Material when !terrain.Settings.Materials.Any(m => m.Name == brush.Name) => "no material chosen",
            BrushKind.Layer when terrain.Settings.LayerIndex(brush.Name) < 0 => "no layer chosen",
            BrushKind.Layer when terrain.Layer(brush.Name).Settings.Derived => $"{brush.Name} is written by the game's bake, not painted",
            _ => null,
        };
    }

    /// <summary>
    /// The brush is held at a place (x, z) for some seconds, moved there from where it was. A STAMP is set once, where it is pressed
    /// first; a RAMP is made each time from the first click to here: press it once.
    /// </summary>
    public void Press(Vector2 at, float seconds)
    {
        if (Refused != null && brush.Kind != BrushKind.Material) return;
        if (brush.Kind is BrushKind.Stamp or BrushKind.Ramp) { if (!pressed || brush.Kind == BrushKind.Ramp) Dab(at, 1); pressed = true; return; }
        // (a quick move leaves no gaps)
        int steps = Math.Clamp((int)MathF.Ceiling(Vector2.Distance(last, at) / Math.Max(spacing / 2, brush.Radius / 3)), 1, 200);
        for (int i = 1; i <= steps; i++) Dab(Vector2.Lerp(last, at, (float)i / steps), seconds / steps);
        last = at; pressed = true;
    }

    /// <summary>The step that undoes it, or null when it changed nothing.</summary>
    public TerrainStep Finish()
    {
        // (a block that is as the coarse ground is none)
        foreach (var (x, z) in blocks) if (Even(x, z)) terrain.RemoveDetail(x, z);
        blocks.Clear();
        return record.End();
    }

    bool Even(int blockX, int blockZ)
    {
        int span = terrain.Settings.BlockSamples - 1;
        for (int z = 0; z <= span; z++) for (int x = 0; x <= span; x++) if (terrain.Offset(blockX * span + x, blockZ * span + z) != 0) return false;
        return true;
    }

    void NeedAt(Vector2 at) { int x = (int)MathF.Floor(at.X / spacing), z = (int)MathF.Floor(at.Y / spacing); need?.Invoke(x, z, x + 1, z + 1); }

    /// <summary>What is wrong with a tile that has to be loaded, or null.</summary>
    static string Trying(Action what)
    {
        try { what(); return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return e.Message; }
    }

    void Dab(Vector2 at, float seconds)
    {
        if (need == null) { Work(at, seconds); return; }
        // (a tile that cannot be read ends the stroke: what is done until then stays and is said)
        if (Trying(() => Work(at, seconds)) is { } wrong) Refused = wrong;
    }

    void Work(Vector2 at, float seconds)
    {
        switch (brush.Kind)
        {
            case BrushKind.Material: PaintMaterial(at, seconds); break;
            case BrushKind.Layer: PaintLayer(at); break;
            default: Shape(at, seconds); break;
        }
    }

    // ---------------------------------------------------------------- where it works
    /// <summary>The least and the greatest x and z an image of the brush reaches.</summary>
    (Vector2 Least, Vector2 Most) Reach(int image, Vector2 at)
    {
        var centre = symmetry.Image(image, at);
        // (a picture is square, and may be turned)
        var reach = new Vector2(brush.Kind == BrushKind.Stamp ? brush.Radius * 1.4143f : brush.Radius);
        if (brush.Kind != BrushKind.Ramp) return (centre - reach, centre + reach);
        var other = symmetry.Image(image, first);
        return (Vector2.Min(centre, other) - reach, Vector2.Max(centre, other) + reach);
    }

    /// <summary>How far a place, as seen from the image it is taken back from, is from the brush's middle (a ramp's line), 1 at its edge; above 1 beyond.</summary>
    float Distance(Vector2 place, Vector2 at)
    {
        var off = place - at;
        switch (brush.Kind)
        {
            case BrushKind.Stamp: return Math.Max(MathF.Abs(off.X), MathF.Abs(off.Y)) / brush.Radius;
            case BrushKind.Ramp:
                var along = at - first;
                float length = along.Length();
                if (length < 1e-4f) return 2;
                float t = Vector2.Dot(place - first, along) / (length * length);
                return t is < 0 or > 1 ? 2 : MathF.Abs((place.X - first.X) * along.Y - (place.Y - first.Y) * along.X) / length / brush.Radius;
            default: return off.Length() / brush.Radius;
        }
    }

    /// <summary>
    /// Whether an image is the one that works on a place: the nearest one does. Then <paramref name="own"/> is where the place lies
    /// for the brush itself, so that all images do exactly the same.
    /// </summary>
    bool Mine(int image, Vector2 place, Vector2 at, out Vector2 own, out float distance)
    {
        own = default; distance = float.MaxValue;
        int best = -1;
        for (int k = 0; k < symmetry.Count; k++)
        {
            var seen = symmetry.Back(k, place);
            float d = Distance(seen, at);
            // (one that two are as near to: by where it lies, not by the images' order, which is another one on the other side)
            if (d > distance || d == distance && (seen.X, seen.Y).CompareTo((own.X, own.Y)) >= 0) continue;
            (best, own, distance) = (k, seen, d);
        }
        return best == image && distance <= 1;
    }

    /// <summary>How much of the brush is felt at a distance.</summary>
    float Weight(float distance)
    {
        float edge = 1 - distance;
        if (edge >= brush.Falloff) return 1;
        float t = edge / brush.Falloff;
        return t * t * (3 - 2 * t);
    }

    float Share(float weight, float seconds) => weight * (1 - MathF.Exp(-brush.Strength * seconds));

    // ---------------------------------------------------------------- heights
    Page PageOf(int px, int pz)
    {
        if (pages.TryGetValue((px, pz), out var page)) return page;
        need?.Invoke(px * PageSide / split - 1, pz * PageSide / split - 1, (px + 1) * PageSide / split + 1, (pz + 1) * PageSide / split + 1);
        pages[(px, pz)] = page = new Page();
        if (split > 1)
        {
            page.Coarse = new float[PageSide * PageSide];
            for (int i = 0; i < page.Now.Length; i++)
            {
                int x = px * PageSide + i % PageSide, z = pz * PageSide + i / PageSide;
                if (!terrain.TryFine(x, z, out float there)) there = float.NaN;
                page.Now[i] = page.Start[i] = there;
                page.Coarse[i] = there - terrain.Offset(x, z) * terrain.Settings.Step;
            }
            return page;
        }
        for (int i = 0; i < page.Now.Length; i++)
            page.Now[i] = page.Start[i] = terrain.TrySample(px * PageSide + i % PageSide, pz * PageSide + i / PageSide, out ushort sample) ? terrain.Settings.HeightOf(sample) : float.NaN;
        return page;
    }

    ref float Now(int x, int z) => ref PageOf(x >> 6, z >> 6).Now[(z & 63) * PageSide + (x & 63)];
    float Start(int x, int z) => PageOf(x >> 6, z >> 6).Start[(z & 63) * PageSide + (x & 63)];
    float Coarse(int x, int z) => PageOf(x >> 6, z >> 6).Coarse[(z & 63) * PageSide + (x & 63)];

    void Shape(Vector2 at, float seconds)
    {
        float from = 0, to = 0;
        if (brush.Kind == BrushKind.Ramp) { NeedAt(first); NeedAt(at); }
        if (brush.Kind == BrushKind.Ramp && !(terrain.TryHeight(first.X, first.Y, out from) && terrain.TryHeight(at.X, at.Y, out to))) { Refused = "a ramp begins and ends on the ground"; return; }
        made.Clear();
        Span<(int X0, int Z0, int X1, int Z1)> areas = symmetry.Count <= 16 ? stackalloc (int, int, int, int)[symmetry.Count] : new (int, int, int, int)[symmetry.Count];
        for (int k = 0; k < areas.Length; k++)
        {
            var (least, most) = Reach(k, at);
            areas[k] = ((int)MathF.Ceiling(least.X / step), (int)MathF.Ceiling(least.Y / step), (int)MathF.Floor(most.X / step), (int)MathF.Floor(most.Y / step));
            for (int z = areas[k].Z0; z <= areas[k].Z1; z++)
                for (int x = areas[k].X0; x <= areas[k].X1; x++)
                {
                    if (!Mine(k, new Vector2(x * step, z * step), at, out var own, out float distance)) continue;
                    float height = Now(x, z);
                    if (float.IsNaN(height)) continue;
                    float shaped = Shaped(x, z, height, own, at, Weight(distance), seconds, from, to);
                    if (shaped != height) made.Add((x, z, shaped));
                }
        }
        // (one is worked out from its neighbours as they were)
        foreach (var (x, z, height) in made) Now(x, z) = height;
        if (made.Count == 0) return;
        if (split > 1) { Refine(); return; }
        foreach (var (x0, z0, x1, z1) in areas)
        {
            if (x1 < x0 || z1 < z0) continue;
            record.Keep(x0, z0, x1, z1);
            var samples = new ushort[(x1 - x0 + 1) * (z1 - z0 + 1)];
            int i = 0;
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++, i++)
                {
                    // (where nothing was done the sample stays to the bit)
                    float height = Now(x, z);
                    if (height == Start(x, z)) terrain.TrySample(x, z, out samples[i]);
                    else if (!float.IsNaN(height)) samples[i] = terrain.Settings.SampleOf(height);
                }
            terrain.SetSamples(x0, z0, x1 - x0 + 1, z1 - z0 + 1, samples);
        }
    }

    /// <summary>Writes what was made of finer samples: the blocks that have one become finer, all of them before the first is set, or their common edges would stay down.</summary>
    void Refine()
    {
        int span = terrain.Settings.BlockSamples - 1;
        for (int pass = 0; pass < 2; pass++)
            foreach (var (x, z, height) in made)
            {
                short offset = OffsetOf(x, z, height);
                if (pass == 1) { terrain.SetOffset(x, z, offset); continue; }
                int bx = (int)MathF.Floor((float)x / span), bz = (int)MathF.Floor((float)z / span);
                // (one on an edge is in the blocks on both sides)
                for (int j = z == bz * span ? bz - 1 : bz; j <= bz; j++)
                    for (int i = x == bx * span ? bx - 1 : bx; i <= bx; i++)
                    {
                        bool there = terrain.HasDetail(i, j);
                        if (!there && offset == 0 || !blocks.Add((i, j))) continue;
                        // (with those round it: their edges are its own)
                        int cells = terrain.Settings.BlockCells;
                        record.Keep(i * cells, j * cells, (i + 1) * cells, (j + 1) * cells);
                        if (!there) terrain.AddDetail(i, j);
                    }
            }
    }

    short OffsetOf(int x, int z, float height) => (short)Math.Clamp(MathF.Round((height - Coarse(x, z)) / terrain.Settings.Step), short.MinValue, short.MaxValue);

    float Shaped(int x, int z, float height, Vector2 own, Vector2 at, float weight, float seconds, float from, float to)
    {
        switch (brush.Kind)
        {
            case BrushKind.Plain: return height + (Coarse(x, z) - height) * Share(weight, seconds);
            case BrushKind.Raise: return height + brush.Strength * seconds * weight;
            case BrushKind.Lower: return height - brush.Strength * seconds * weight;
            case BrushKind.Noise: return height + brush.Strength * seconds * weight * Noise(own / Math.Max(.01f, brush.Grain));
            case BrushKind.Flatten or BrushKind.Height: return height + (target - height) * Share(weight, seconds);
            case BrushKind.Smooth:
                float w = Beside(x - 1, z), e = Beside(x + 1, z), n = Beside(x, z - 1), s = Beside(x, z + 1);
                // (no more than half the way at once, or neighbours would swap heights)
                return height + ((w + e + (n + s)) / 4 - height) * Math.Min(.5f, Share(weight, seconds));
            case BrushKind.Stamp: return height + Pixel((own - at) / brush.Radius) * brush.Strength * weight;
            case BrushKind.Ramp:
                var along = at - first;
                float t = Math.Clamp(Vector2.Dot(own - first, along) / along.LengthSquared(), 0, 1);
                return height + (from + (to - from) * t - height) * weight;
            case BrushKind.Plateau:
            {
                // (from what it was, so that a stroke's parts do not eat into each other's slopes)
                float start = Start(x, z), level = float.IsNaN(target) ? Nearest(start) : target, shaped = start + (level - start) * weight;
                return MathF.Abs(shaped - level) < MathF.Abs(height - level) ? shaped : height;
            }
            case BrushKind.Cliff:
            {
                float under = float.NegativeInfinity, over = float.PositiveInfinity;
                foreach (float level in terrain.Settings.Levels) { if (level <= height) under = Math.Max(under, level); if (level >= height) over = Math.Min(over, level); }
                if (!float.IsFinite(under) || !float.IsFinite(over) || height - under == over - height) return height;
                return height + ((height - under < over - height ? under : over) - height) * Share(weight, seconds);
            }
            default: return height;
        }

        float Beside(int i, int j) { float there = Now(i, j); return float.IsNaN(there) ? height : there; }
    }

    float Nearest(float height)
    {
        float best = float.NaN;
        // (of two as near the lower)
        foreach (float level in terrain.Settings.Levels)
            if (float.IsNaN(best) || MathF.Abs(level - height) is var d && MathF.Abs(best - height) is var b && (d < b || d == b && level < best)) best = level;
        return best;
    }

    /// <summary>The picture at a place, -1 to 1 across it, 0 to 1.</summary>
    float Pixel(Vector2 at)
    {
        int wide = brush.StampWidth, high = brush.Stamp.Length / wide;
        float u = Math.Clamp((at.X + 1) / 2, 0, 1) * (wide - 1), v = Math.Clamp((at.Y + 1) / 2, 0, 1) * (high - 1);
        int x = Math.Min((int)u, Math.Max(0, wide - 2)), y = Math.Min((int)v, Math.Max(0, high - 2)), right = Math.Min(x + 1, wide - 1), down = Math.Min(y + 1, high - 1);
        u -= x; v -= y;
        float above = brush.Stamp[y * wide + x] * (1 - u) + brush.Stamp[y * wide + right] * u, below = brush.Stamp[down * wide + x] * (1 - u) + brush.Stamp[down * wide + right] * u;
        return (above * (1 - v) + below * v) / ushort.MaxValue;
    }

    /// <summary>Smooth hills and hollows of three sizes, about -1 to 1.</summary>
    float Noise(Vector2 at)
    {
        float sum = 0, size = .6f;
        for (int octave = 0; octave < 3; octave++, at *= 2.03f, size *= .5f)
        {
            float x = MathF.Floor(at.X), y = MathF.Floor(at.Y), u = at.X - x, v = at.Y - y;
            u = u * u * (3 - 2 * u); v = v * v * (3 - 2 * v);
            int i = (int)x, j = (int)y;
            sum += size * ((Dot(i, j) * (1 - u) + Dot(i + 1, j) * u) * (1 - v) + (Dot(i, j + 1) * (1 - u) + Dot(i + 1, j + 1) * u) * v);

            float Dot(int a, int b)
            {
                uint h = unchecked((uint)a * 0x9E3779B1u ^ (uint)b * 0x85EBCA77u ^ (uint)(brush.Seed + octave * 101) * 0xC2B2AE3Du);
                h ^= h >> 15; h *= 0x2C1B3C6D; h ^= h >> 12; h *= 0x297A2D39; h ^= h >> 15;
                return h / (float)uint.MaxValue * 2 - 1;
            }
        }
        return sum;
    }

    // ---------------------------------------------------------------- materials
    void PaintMaterial(Vector2 at, float seconds)
    {
        int cells = terrain.Settings.TileSamples - 1, n = cells + 1;
        for (int k = 0; k < symmetry.Count && need != null; k++)
        {
            var (least, most) = Reach(k, at);
            need((int)MathF.Ceiling(least.X / spacing), (int)MathF.Ceiling(least.Y / spacing), (int)MathF.Floor(most.X / spacing), (int)MathF.Floor(most.Y / spacing));
        }
        // (the list of tiles does not change, the tiles do)
        foreach (var tile in terrain.Tiles)
        {
            int ox = tile.X * cells, oz = tile.Z * cells;
            for (int k = 0; k < symmetry.Count; k++)
            {
                var (least, most) = Reach(k, at);
                int x0 = Math.Max(0, (int)MathF.Ceiling(least.X / spacing) - ox), x1 = Math.Min(cells, (int)MathF.Floor(most.X / spacing) - ox);
                int z0 = Math.Max(0, (int)MathF.Ceiling(least.Y / spacing) - oz), z1 = Math.Min(cells, (int)MathF.Floor(most.Y / spacing) - oz);
                if (x0 > x1 || z0 > z1) continue;
                Paint paint = null;
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        if (!Mine(k, new Vector2((ox + x) * spacing, (oz + z) * spacing), at, out _, out float distance)) continue;
                        float share = Share(Weight(distance), seconds);
                        if (share <= 0) continue;
                        paint ??= PaintOf(tile);
                        if (paint.Slot < 0) goto next;
                        var weights = paint.Weights.AsSpan((z * n + x) * 4, 4);
                        for (int i = 0; i < 4; i++) weights[i] += ((i == paint.Slot ? 255 : 0) - weights[i]) * share;
                    }
                if (paint == null) continue;
                var bytes = new byte[(x1 - x0 + 1) * (z1 - z0 + 1) * 4];
                int to = 0;
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++, to += 4)
                    {
                        int rest = 255;
                        for (int i = 0; i < 4; i++) if (i != paint.Slot) rest -= bytes[to + i] = (byte)Math.Min(rest, (int)MathF.Round(paint.Weights[(z * n + x) * 4 + i]));
                        bytes[to + paint.Slot] = (byte)rest;
                    }
                terrain.SetWeights(tile.X, tile.Z, x0, z0, x1 - x0 + 1, z1 - z0 + 1, bytes);
                next:;
            }
        }
    }

    Paint PaintOf(TerrainTile tile)
    {
        if (paints.TryGetValue((tile.X, tile.Z), out var paint)) return paint;
        paints[(tile.X, tile.Z)] = paint = new Paint();
        // (a tile that names none is all of the terrain's first)
        var names = tile.Materials.Length > 0 ? tile.Materials.ToList() : [terrain.Settings.Materials[0].Name];
        int slot = names.IndexOf(brush.Name);
        if (slot < 0 && names.Count < 4) { slot = names.Count; names.Add(brush.Name); }
        // (one that shows nowhere in the tile any more makes room)
        for (int i = 0; slot < 0 && i < 4 && tile.Weights != null; i++)
            if (!Shows(tile.Weights, i)) { slot = i; names[i] = brush.Name; }
        if (slot < 0)
        {
            paint.Slot = -2;
            Refused = $"tile {tile.X}_{tile.Z} has its four materials: {string.Join(", ", names)}. Paint one of them away first";
            return paint;
        }
        record.Keep(tile);
        terrain.SetMaterials(tile.X, tile.Z, names.ToArray());
        paint.Slot = slot;
        paint.Weights = new float[tile.Heights.Length * 4];
        for (int i = 0; i < paint.Weights.Length; i++) paint.Weights[i] = tile.Weights != null ? tile.Weights[i] : i % 4 == 0 ? 255 : 0;
        return paint;

        static bool Shows(byte[] weights, int slot) { for (int i = slot; i < weights.Length; i += 4) if (weights[i] != 0) return true; return false; }
    }

    // ---------------------------------------------------------------- layers
    void PaintLayer(Vector2 at)
    {
        var layer = terrain.Layer(brush.Name);
        float cell = layer.Settings.Cell;
        for (int k = 0; k < symmetry.Count; k++)
        {
            var (least, most) = Reach(k, at);
            record.Keep((int)MathF.Floor(least.X / spacing) - 1, (int)MathF.Floor(least.Y / spacing) - 1, (int)MathF.Ceiling(most.X / spacing) + 1, (int)MathF.Ceiling(most.Y / spacing) + 1);
            for (int z = (int)MathF.Floor(least.Y / cell); z <= (int)MathF.Floor(most.Y / cell); z++)
                for (int x = (int)MathF.Floor(least.X / cell); x <= (int)MathF.Floor(most.X / cell); x++)
                    // (the cell the brush's middle is in always, however small the brush)
                    if (Mine(k, new Vector2((x + .5f) * cell, (z + .5f) * cell), at, out var own, out _) || Holds(x, z, symmetry.Image(k, at))) layer.SetCell(x, z, brush.Value);
        }

        bool Holds(int x, int z, Vector2 centre) => (int)MathF.Floor(centre.X / cell) == x && (int)MathF.Floor(centre.Y / cell) == z;
    }
}
