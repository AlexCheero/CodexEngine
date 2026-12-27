using System;
using System.Numerics;

namespace CodexEngine.Navigation;

/// <summary>
/// A chunk made from plain triangles while the game runs (a generated world's cell on its loader's thread), where the bake's body sweeps through a collision world
/// would take seconds: tens of milliseconds, by simpler rules. Every column's floors are the walkable triangles over its centre; a floor is a span when no triangle comes
/// within the body's radius of it (a square) between <see cref="StepOver"/> and the body's height; two spans side by side are walked when their floors are a step apart, a
/// steep slope's as far apart as it is steep, vaulted up to the mantle height, dropped off to the drop height. A diagonal is walked when both ways round its corner are.
/// </summary>
public sealed partial class LayeredNavChunkBuilder
{
    /// <summary>What lies lower than this over a floor (m) does not stand in the way: kerbs, sills, the slope itself.</summary>
    const float StepOver = .45f;
    /// <summary>Floors nearer to each other than this (m) are one, the upper.</summary>
    const float Same = StepOver;
    /// <summary>A slope steeper than about 30 degrees: its columns are further apart in height than a step.</summary>
    const float Steep = .86f;

    LayeredNavChunkBuilder(LayeredNavChunkSettings settings)
    {
        this.settings = settings;
        reach = (int)MathF.Round(Math.Max(settings.MantleHeight, settings.Body.Step) * 100);
        drop = (int)MathF.Round(settings.DropHeight * 100);
    }

    /// <summary>A builder for <see cref="FromTriangles"/> alone: it has no collision world. Any number of threads may use it at once.</summary>
    public static LayeredNavChunkBuilder ForTriangles(LayeredNavChunkSettings settings) => new(settings ?? throw new ArgumentNullException(nameof(settings)));

    /// <summary>A thread's working arrays, for the ring of columns round a chunk too; kept.</summary>
    sealed class Raster
    {
        public const int Most = NavSpanGrid.MaxSpansPerColumn;
        public int E;
        public byte[] Count = [], Bits = [], Own = [];
        public float[] Floor = [];
        public int[] Start = [], Parent = [];
        public short[] Heights = [];
        public ushort[] Steps = [];
        public byte[] Marks = [];

        public void Begin(int e)
        {
            E = e;
            if (Count.Length < e * e)
            {
                Count = new byte[e * e]; Floor = new float[e * e * Most]; Bits = new byte[e * e * Most]; Start = new int[e * e + 1]; Own = new byte[e * e];
            }
            else Array.Clear(Count, 0, e * e);
        }

        public void Spans(int n)
        {
            if (Heights.Length < n) { Heights = new short[n]; Marks = new byte[n]; Steps = new ushort[n]; Parent = new int[n]; }
            else Array.Clear(Steps, 0, n);
        }
    }
    [ThreadStatic] static Raster raster;

    const byte Blocked = 1, Covered = 2, Sloped = 4;

    /// <summary>
    /// Chunk (<paramref name="chunkX"/>, <paramref name="chunkZ"/>) from triangles (<paramref name="positions"/>: x, y, z a corner; <paramref name="indices"/>: three a
    /// triangle, either way round; those elsewhere are passed over), into <paramref name="into"/> (one no world holds any more, its arrays reused) or a new one. No floor
    /// under <see cref="LayeredNavChunkSettings.Bottom"/> (the water's surface). No links. The same for the same input on any thread.
    /// </summary>
    public LayeredNavChunk FromTriangles(int chunkX, int chunkZ, ReadOnlySpan<float> positions, ReadOnlySpan<int> indices, LayeredNavChunk into = null)
    {
        int C = settings.Columns, E = C + 2, x0 = chunkX * C - 1, z0 = chunkZ * C - 1;
        var r = raster ??= new();
        r.Begin(E);
        float step = settings.Step, ox = settings.Origin.X + x0 * step, oz = settings.Origin.Y + z0 * step;
        // Twice over the triangles: the floors, then what stands in the way of them.
        for (int i = 0; i + 2 < indices.Length; i += 3) Floors(r, Corner(positions, indices[i]), Corner(positions, indices[i + 1]), Corner(positions, indices[i + 2]), ox, oz);
        Sort(r);
        for (int i = 0; i + 2 < indices.Length; i += 3) Obstacles(r, Corner(positions, indices[i]), Corner(positions, indices[i + 1]), Corner(positions, indices[i + 2]), ox, oz);

        // The spans, flat.
        int total = 0;
        for (int c = 0; c < E * E; c++)
        {
            r.Start[c] = total;
            for (int k = 0; k < r.Count[c]; k++) if ((r.Bits[c * Raster.Most + k] & Blocked) == 0) total++;
        }
        r.Start[E * E] = total;
        r.Spans(total);
        for (int c = 0, s = 0; c < E * E; c++)
            for (int k = 0; k < r.Count[c]; k++)
            {
                byte bits = r.Bits[c * Raster.Most + k];
                if ((bits & Blocked) != 0) continue;
                r.Heights[s] = (short)Math.Clamp(MathF.Round(r.Floor[c * Raster.Most + k] * 100), short.MinValue, short.MaxValue);
                r.Marks[s++] = bits;
            }

        // The steps: straight ones, then drops and diagonals.
        for (int pass = 0; pass < 2; pass++)
            for (int c = 0; c < E * E; c++)
                for (int a = r.Start[c]; a < r.Start[c + 1]; a++)
                    for (int d = pass; d < 8; d += 2)
                    {
                        int to = Beside(c, d, E);
                        if (to < 0) continue;
                        var column = r.Heights.AsSpan(r.Start[to], r.Start[to + 1] - r.Start[to]);
                        int t = NavSpanGrid.ResolveWalk(r.Heights[a], column, reach);
                        var kind = NavStep.None;
                        if (pass == 0)
                        {
                            if (t >= 0) kind = Walks(r, a, r.Start[to] + t) ? NavStep.Walk : NavStep.Climb;
                            else if (drop > 0 && NavSpanGrid.ResolveDrop(r.Heights[a], column, drop) >= 0) kind = NavStep.Drop;
                        }
                        else if (t >= 0 && Round(r, c, a, (d + 7) & 7, (d + 1) & 7, r.Start[to] + t, E) && Round(r, c, a, (d + 1) & 7, (d + 7) & 7, r.Start[to] + t, E)) kind = NavStep.Walk;
                        r.Steps[a] |= (ushort)((int)kind << (d * 2));
                    }

        // The chunk's own.
        var chunk = into ?? new LayeredNavChunk();
        chunk.Init(chunkX, chunkZ, C, step, settings.Origin, reach, drop);
        for (int z = 0; z < C; z++)
            for (int x = 0; x < C; x++) { int c = (z + 1) * E + x + 1; r.Own[z * C + x] = (byte)(r.Start[c + 1] - r.Start[c]); }
        chunk.Layout(r.Own.AsSpan(0, C * C));
        chunk.Allocate(chunk.SpanCount);
        for (int z = 0; z < C; z++)
        {
            int c = (z + 1) * E + 1, from = r.Start[c], n = r.Start[c + C] - from, at = chunk.First(0, z);
            Array.Copy(r.Heights, from, chunk.Height, at, n);
            Array.Copy(r.Steps, from, chunk.Steps, at, n);
        }
        for (int z = 0; z < C; z++)
            for (int x = 0; x < C; x++)
            {
                int c = (z + 1) * E + x + 1;
                for (int s = r.Start[c], at = chunk.First(x, z), k = 0; s < r.Start[c + 1]; s++, at++, k++)
                    chunk.SpanFlags[at] = (byte)((r.Marks[s] & Covered) != 0 ? NavSpanFlags.Indoor : k == 0 ? NavSpanFlags.Surface : NavSpanFlags.Roof);
            }
        chunk.DeriveTargets();
        chunk.LabelRegions(r.Parent);
        if (chunk.BakedLinks.Length > 0) chunk.BakedLinks = [];
        Coarse(chunk, new Ext(this, E, x0, z0, r.Start, r.Heights, null, r.Steps), null);
        return chunk;
    }

    static Vector3 Corner(ReadOnlySpan<float> p, int i) => new(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);

    static int Beside(int c, int d, int e)
    {
        int x = c % e + NavSpanGrid.Dx[d], z = c / e + NavSpanGrid.Dz[d];
        return (uint)x < (uint)e && (uint)z < (uint)e ? z * e + x : -1;
    }

    bool Walks(Raster r, int a, int b)
    {
        int d = Math.Abs(r.Heights[a] - r.Heights[b]);
        return d <= (int)(settings.Body.Step * 100) + 5 || (r.Marks[a] & r.Marks[b] & Sloped) != 0 && d <= (int)(settings.Step * 115);
    }

    /// <summary>Whether a diagonal's far span is walked to round the corner: a straight step and then the other.</summary>
    bool Round(Raster r, int c, int a, int first, int second, int target, int e)
    {
        if ((NavStep)((r.Steps[a] >> (first * 2)) & 3) != NavStep.Walk) return false;
        int side = Beside(c, first, e);
        int t = NavSpanGrid.ResolveWalk(r.Heights[a], r.Heights.AsSpan(r.Start[side], r.Start[side + 1] - r.Start[side]), reach);
        if (t < 0) return false;
        int s = r.Start[side] + t;
        if ((NavStep)((r.Steps[s] >> (second * 2)) & 3) != NavStep.Walk) return false;
        int far = Beside(side, second, e);
        t = NavSpanGrid.ResolveWalk(r.Heights[s], r.Heights.AsSpan(r.Start[far], r.Start[far + 1] - r.Start[far]), reach);
        return t >= 0 && r.Start[far] + t == target;
    }

    /// <summary>The floors a walkable triangle gives the columns whose centres it covers.</summary>
    void Floors(Raster r, Vector3 a, Vector3 b, Vector3 c, float ox, float oz)
    {
        float step = settings.Step; int E = r.E;
        float minX = Math.Min(a.X, Math.Min(b.X, c.X)), maxX = Math.Max(a.X, Math.Max(b.X, c.X)), minZ = Math.Min(a.Z, Math.Min(b.Z, c.Z)), maxZ = Math.Max(a.Z, Math.Max(b.Z, c.Z));
        if (maxX < ox || maxZ < oz || minX > ox + E * step || minZ > oz + E * step) return;
        var normal = Vector3.Cross(b - a, c - a);
        float length = normal.Length(), up = MathF.Abs(normal.Y);
        if (length < 1e-9f || up < settings.MinNormal * length) return;
        int i0 = Math.Max(0, (int)MathF.Ceiling((minX - ox) / step - .5f)), i1 = Math.Min(E - 1, (int)MathF.Floor((maxX - ox) / step - .5f));
        int j0 = Math.Max(0, (int)MathF.Ceiling((minZ - oz) / step - .5f)), j1 = Math.Min(E - 1, (int)MathF.Floor((maxZ - oz) / step - .5f));
        byte mark = up < Steep * length ? Sloped : (byte)0;
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                float x = ox + (i + .5f) * step, z = oz + (j + .5f) * step;
                if (!Over(a, b, c, x, z)) continue;
                float y = a.Y - ((x - a.X) * normal.X + (z - a.Z) * normal.Z) / normal.Y;
                if (y < settings.Bottom || y > settings.Top) continue;
                int column = j * E + i, n = r.Count[column], at = column * Raster.Most;
                // (one floor for those next to each other; past the most a column holds the highest go)
                int k = 0;
                while (k < n && MathF.Abs(r.Floor[at + k] - y) > .02f) k++;
                if (k < n) continue;
                if (n == Raster.Most)
                {
                    int highest = 0;
                    for (k = 1; k < n; k++) if (r.Floor[at + k] > r.Floor[at + highest]) highest = k;
                    if (r.Floor[at + highest] <= y) continue;
                    k = highest;
                }
                else r.Count[column]++;
                r.Floor[at + k] = y; r.Bits[at + k] = mark;
            }
    }

    static bool Over(Vector3 a, Vector3 b, Vector3 c, float x, float z)
    {
        float u = (b.X - a.X) * (z - a.Z) - (b.Z - a.Z) * (x - a.X), v = (c.X - b.X) * (z - b.Z) - (c.Z - b.Z) * (x - b.X), w = (a.X - c.X) * (z - c.Z) - (a.Z - c.Z) * (x - c.X);
        return u >= 0 && v >= 0 && w >= 0 || u <= 0 && v <= 0 && w <= 0;
    }

    /// <summary>Each column's floors from the lowest up, of those less than a step over each other the upper only.</summary>
    static void Sort(Raster r)
    {
        for (int c = 0; c < r.E * r.E; c++)
        {
            int n = r.Count[c], at = c * Raster.Most;
            if (n < 2) continue;
            for (int i = 1; i < n; i++)
            {
                float y = r.Floor[at + i]; byte bits = r.Bits[at + i];
                int k = i - 1;
                for (; k >= 0 && r.Floor[at + k] > y; k--) { r.Floor[at + k + 1] = r.Floor[at + k]; r.Bits[at + k + 1] = r.Bits[at + k]; }
                r.Floor[at + k + 1] = y; r.Bits[at + k + 1] = bits;
            }
            int kept = 0;
            for (int i = 0; i < n; i++)
            {
                if (i + 1 < n && r.Floor[at + i + 1] - r.Floor[at + i] < Same) continue;
                r.Floor[at + kept] = r.Floor[at + i]; r.Bits[at + kept++] = r.Bits[at + i];
            }
            r.Count[c] = (byte)kept;
        }
    }

    /// <summary>Marks the floors a triangle stands in the way of (it comes into the body's square over one, between a step and the head), and those it covers.</summary>
    void Obstacles(Raster r, Vector3 a, Vector3 b, Vector3 c, float ox, float oz)
    {
        float step = settings.Step, radius = settings.Body.Radius; int E = r.E;
        float minX = Math.Min(a.X, Math.Min(b.X, c.X)), maxX = Math.Max(a.X, Math.Max(b.X, c.X)), minZ = Math.Min(a.Z, Math.Min(b.Z, c.Z)), maxZ = Math.Max(a.Z, Math.Max(b.Z, c.Z));
        if (maxX + radius < ox || maxZ + radius < oz || minX - radius > ox + E * step || minZ - radius > oz + E * step) return;
        float minY = Math.Min(a.Y, Math.Min(b.Y, c.Y)), maxY = Math.Max(a.Y, Math.Max(b.Y, c.Y));
        int i0 = Math.Max(0, (int)MathF.Ceiling((minX - radius - ox) / step - .5f)), i1 = Math.Min(E - 1, (int)MathF.Floor((maxX + radius - ox) / step - .5f));
        int j0 = Math.Max(0, (int)MathF.Ceiling((minZ - radius - oz) / step - .5f)), j1 = Math.Min(E - 1, (int)MathF.Floor((maxZ + radius - oz) / step - .5f));
        float tall = settings.Body.Height;
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                int column = j * E + i, n = r.Count[column], at = column * Raster.Most;
                if (n == 0 || maxY <= r.Floor[at] + StepOver) continue;
                // (does its box reach any floor's band at all, or cover one)
                bool any = false;
                for (int k = 0; k < n && !any; k++) any = (r.Bits[at + k] & (Blocked | Covered)) != (Blocked | Covered) && maxY > r.Floor[at + k] + StepOver;
                if (!any) continue;
                float x = ox + (i + .5f) * step, z = oz + (j + .5f) * step;
                if (!Clip(a, b, c, x - radius, x + radius, z - radius, z + radius, out float low, out float high)) continue;
                for (int k = 0; k < n; k++)
                {
                    float floor = r.Floor[at + k];
                    if (high <= floor + StepOver) continue;
                    if (low < floor + tall) r.Bits[at + k] |= Blocked;
                    else r.Bits[at + k] |= Covered;
                }
            }
    }

    /// <summary>The heights between which a triangle passes through a square: false when it does not.</summary>
    static bool Clip(Vector3 a, Vector3 b, Vector3 c, float x0, float x1, float z0, float z1, out float low, out float high)
    {
        Span<Vector3> from = stackalloc Vector3[8], to = stackalloc Vector3[8];
        from[0] = a; from[1] = b; from[2] = c;
        int n = 3;
        for (int side = 0; side < 4 && n > 0; side++)
        {
            int m = 0;
            for (int i = 0; i < n; i++)
            {
                var p = from[i]; var q = from[i + 1 == n ? 0 : i + 1];
                float dp = side switch { 0 => p.X - x0, 1 => x1 - p.X, 2 => p.Z - z0, _ => z1 - p.Z };
                float dq = side switch { 0 => q.X - x0, 1 => x1 - q.X, 2 => q.Z - z0, _ => z1 - q.Z };
                if (dp >= 0) to[m++] = p;
                if (dp >= 0 != dq >= 0) to[m++] = p + (q - p) * (dp / (dp - dq));
            }
            var swap = from; from = to; to = swap;
            n = m;
        }
        low = float.MaxValue; high = float.MinValue;
        for (int i = 0; i < n; i++) { low = Math.Min(low, from[i].Y); high = Math.Max(high, from[i].Y); }
        return n > 0;
    }
}
