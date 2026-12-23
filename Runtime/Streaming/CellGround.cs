using System.Numerics;

namespace CodexEngine.Streaming;

/// <summary>
/// How the ground of a streamed cell is put together where each cell brings its own square grid of heights, the same number of quads at every
/// level of detail: the triangles all such cells share, in blocks (one for each finer cell inside a coarse one, so that a coarse
/// cell can be drawn without the parts whose finer cells are in: <see cref="WorldStreamer{T}.ActiveChildren"/>), and a skirt that hangs from the border and hides
/// the cracks beside a coarser neighbour. Heights are (Quads + 1)^2, row by row from the corner of least X and Z. A quad with the corners a, b (along X), c (along Z)
/// and d is cut into a, c, b and b, c, d. Made once and only read after that, by any thread.
/// <para>For ground in tiles that cells share, with brushes, layers and finer patches, there is <c>Terrain</c>; this is for a game whose cells carry their ground.</para>
/// </summary>
public sealed class CellGround
{
    readonly int[] indices, edge;

    /// <param name="quads">Along a cell's side; a multiple of <paramref name="blocks"/>.</param>
    /// <param name="blocks">Along a cell's side: how many finer cells wide a coarse one is, 1 to 8.</param>
    public CellGround(int quads, int blocks = 1)
    {
        if (blocks < 1 || blocks > 8 || quads < 1 || quads % blocks != 0) throw new ArgumentException($"{quads} quads cannot be cut into {blocks} blocks a side (1 to 8, all alike)");
        Quads = quads; Blocks = blocks;
        int n = quads, blockQuads = quads / blocks, at = 0;
        edge = new int[4 * n];
        for (int x = 0; x < n; x++) edge[at++] = x;
        for (int z = 0; z < n; z++) edge[at++] = z * (n + 1) + n;
        for (int x = n; x > 0; x--) edge[at++] = n * (n + 1) + x;
        for (int z = n; z > 0; z--) edge[at++] = z * (n + 1);

        BlockIndexCount = blockQuads * blockQuads * 6;
        SkirtStart = n * n * 6;
        SkirtIndexCount = edge.Length * 6;
        var list = new List<int>(SkirtStart + SkirtIndexCount);
        for (int bz = 0; bz < blocks; bz++)
            for (int bx = 0; bx < blocks; bx++)
                for (int z = bz * blockQuads; z < (bz + 1) * blockQuads; z++)
                    for (int x = bx * blockQuads; x < (bx + 1) * blockQuads; x++) AddQuad(list, z * (n + 1) + x, n + 1);
        AddSkirt(list);
        indices = list.ToArray();
    }

    public int Quads { get; }
    public int Blocks { get; }
    /// <summary>The points of the grid; the skirt's follow them.</summary>
    public int GridPoints => (Quads + 1) * (Quads + 1);
    /// <summary>All points of a cell: the grid's, then one under each of <see cref="Edge"/>.</summary>
    public int Points => GridPoints + edge.Length;
    /// <summary>The grid's points round the border, in turn.</summary>
    public ReadOnlySpan<int> Edge => edge;
    /// <summary>The shared triangles: block by block along X, then Z, then the skirt.</summary>
    public ReadOnlySpan<int> Indices => indices;
    public int BlockIndexCount { get; }
    /// <summary>Where the skirt begins in <see cref="Indices"/>: how many indices all blocks have.</summary>
    public int SkirtStart { get; }
    public int SkirtIndexCount { get; }

    /// <summary>
    /// A cell's own triangles, without those something else is drawn on: a byte for each quad, row by row, with <paramref name="first"/> set to
    /// leave out a, c, b and <paramref name="second"/> to leave out b, c, d. The skirt is in it.
    /// </summary>
    public int[] Without(byte[] cut, byte first, byte second)
    {
        int n = Quads;
        var list = new List<int>(indices.Length);
        for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                int a = z * (n + 1) + x, b = a + 1, c = a + n + 1, d = c + 1;
                byte k = cut[z * n + x];
                if ((k & first) == 0) { list.Add(a); list.Add(c); list.Add(b); }
                if ((k & second) == 0) { list.Add(b); list.Add(c); list.Add(d); }
            }
        AddSkirt(list);
        return list.ToArray();
    }

    static void AddQuad(List<int> list, int a, int row)
    {
        int b = a + 1, c = a + row, d = c + 1;
        list.Add(a); list.Add(c); list.Add(b);
        list.Add(b); list.Add(c); list.Add(d);
    }

    void AddSkirt(List<int> list)
    {
        int under = GridPoints;
        for (int i = 0; i < edge.Length; i++)
        {
            int a = edge[i], b = edge[(i + 1) % edge.Length], la = under + i, lb = under + (i + 1) % edge.Length;
            list.Add(a); list.Add(b); list.Add(la);
            list.Add(b); list.Add(lb); list.Add(la);
        }
    }

    /// <summary>
    /// Adds a cell's ground to a mesh to collide with (<c>PreparedShape.Mesh</c>), running on under the neighbouring cells: there it follows
    /// their ground but sinks under it. The cell's border is then an inner, almost flat edge of the mesh, which the physics leaves inactive
    /// (contacts keep the face's normal), and the open edge lies deeper than anything that rests on the neighbour reaches. Without it a
    /// body sliding across or along a seam catches the neighbour's open edge and is kicked back.
    /// </summary>
    /// <param name="heights">(<paramref name="quads"/> + 1)^2, row by row.</param>
    /// <param name="corner">The cell's corner of least X and Z.</param>
    /// <param name="skirt">How many quads it runs on, at most <paramref name="quads"/>; 0: not at all.</param>
    /// <param name="slope">Metres it sinks for each metre away from the border: under the angle at which the physics makes an edge active.</param>
    /// <param name="beside">The heights of the neighbour so many cells away along X and Z (-1 to 1), or null: there is none, and the border's own height is
    /// carried on. Asked once for each at most, when it is first needed.</param>
    public static void AddSolid(List<float> positions, List<int> indices, float[] heights, int quads, float step, Vector2 corner, int skirt, float slope, Func<int, int, float[]> beside)
    {
        if (skirt < 0 || skirt > quads) throw new ArgumentOutOfRangeException(nameof(skirt));
        int n = quads, w = n + 1 + 2 * skirt, first = positions.Count / 3;
        var neighbours = new float[3, 3][];
        var read = new bool[3, 3];
        positions.EnsureCapacity(positions.Count + w * w * 3);
        indices.EnsureCapacity(indices.Count + (w - 1) * (w - 1) * 6);
        for (int z = -skirt; z <= n + skirt; z++)
            for (int x = -skirt; x <= n + skirt; x++)
            {
                positions.Add(corner.X + x * step); positions.Add(Height(x, z)); positions.Add(corner.Y + z * step);
            }
        for (int z = 0; z < w - 1; z++)
            for (int x = 0; x < w - 1; x++) AddQuad(indices, first + z * w + x, w);

        float Height(int gx, int gz)
        {
            int dx = gx < 0 ? -1 : gx > n ? 1 : 0, dz = gz < 0 ? -1 : gz > n ? 1 : 0;
            if (dx == 0 && dz == 0) return heights[gz * (n + 1) + gx];
            if (!read[dx + 1, dz + 1])
            {
                neighbours[dx + 1, dz + 1] = beside(dx, dz);
                read[dx + 1, dz + 1] = true;
            }
            var h = neighbours[dx + 1, dz + 1];
            if (h == null) return heights[Math.Clamp(gz, 0, n) * (n + 1) + Math.Clamp(gx, 0, n)];
            float sunk = Math.Max(Math.Max(-gx, gx - n), Math.Max(-gz, gz - n)) * step * slope;
            return h[(gz - dz * n) * (n + 1) + gx - dx * n] - sunk;
        }
    }
}
