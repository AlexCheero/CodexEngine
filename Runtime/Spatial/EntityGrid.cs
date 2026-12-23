using System.Numerics;
using CodexECS;

namespace CodexEngine.Spatial;

/// <summary>
/// A neighbour grid of entities on the ground plane, built once a tick and read-only until the next build ("neighbour queries
/// read a spatial structure built once per tick", playbook 9), so any number of threads may ask it: <see cref="Clear"/>,
/// <see cref="Add"/> each, <see cref="Seal"/>, then <c>foreach (int e in grid.Within(centre, radius))</c> with
/// <see cref="Id"/> and <see cref="At"/>. Entries are kept in buckets by a hash of the cell, filled by a counting sort, so the
/// world has no edges and entries come in the same order whatever thread asks: by cell, then as they were added. Positions are as
/// they stood at the build. An entry whose entity has gone since reads as nobody, not as whoever got its slot, so an outcome does
/// not follow which slot a new entity was given. Arrays grow by doubling to the most ever held; nothing else allocates.
/// </summary>
public sealed class EntityGrid
{
    const int Buckets = 4096, Mask = Buckets - 1;
    public readonly float Cell;
    int[] ids = new int[512], cx = new int[512], cz = new int[512];
    long[] vals = new long[512];
    Vector3[] at = new Vector3[512];
    // Sorted copies (by bucket) and the bucket starts.
    int[] sid = new int[512], scx = new int[512], scz = new int[512];
    long[] sval = new long[512];
    Vector3[] sat = new Vector3[512];
    // The world the entries name, and the slot of an entity with nothing on it a reader looks for.
    EcsWorld world;
    int none;
    readonly int[] start = new int[Buckets + 1];
    public int Count { get; private set; }

    public EntityGrid(float cell) => Cell = cell;

    public void Clear() => Count = 0;

    /// <param name="val">The entity's handle (<see cref="Entity.Val"/>), or anything the caller likes when <see cref="Seal"/> gets no world.</param>
    public void Add(int id, Vector3 p, long val)
    {
        if (Count == ids.Length) Grow();
        ids[Count] = id; at[Count] = p; vals[Count] = val;
        cx[Count] = (int)MathF.Floor(p.X / Cell); cz[Count] = (int)MathF.Floor(p.Z / Cell);
        Count++;
    }

    void Grow()
    {
        int n = ids.Length * 2;
        Array.Resize(ref ids, n); Array.Resize(ref cx, n); Array.Resize(ref cz, n); Array.Resize(ref at, n); Array.Resize(ref vals, n);
        Array.Resize(ref sid, n); Array.Resize(ref scx, n); Array.Resize(ref scz, n); Array.Resize(ref sat, n); Array.Resize(ref sval, n);
    }

    static int Bucket(int x, int z) => (int)(((uint)x * 73856093u) ^ ((uint)z * 19349663u)) & Mask;

    /// <summary>Sorts the entries added since <see cref="Clear"/> into their buckets: the grid can be asked from now on.</summary>
    /// <param name="world">The world of the entities, so that one gone since is not mistaken for the next in its slot (null: ids are given as they are).</param>
    /// <param name="none">What <see cref="Id"/> says for an entity that is gone: a slot with nothing on it a reader looks for.</param>
    public void Seal(EcsWorld world, int none)
    {
        this.world = world; this.none = none;
        Array.Clear(start);
        for (int i = 0; i < Count; i++) start[Bucket(cx[i], cz[i]) + 1]++;
        for (int b = 0; b < Buckets; b++) start[b + 1] += start[b];
        for (int i = 0; i < Count; i++)
        {
            int b = Bucket(cx[i], cz[i]);
            int slot = start[b] + Fill(b);
            sid[slot] = ids[i]; scx[slot] = cx[i]; scz[slot] = cz[i]; sat[slot] = at[i]; sval[slot] = vals[i];
        }
        Array.Clear(fill);
    }

    readonly int[] fill = new int[Buckets];
    int Fill(int b) => fill[b]++;

    /// <summary>The slot an entry was built with, whatever holds it now (the builder's own bookkeeping).</summary>
    public int Slot(int entry) => sid[entry];

    /// <summary>The slot id of an entry (an index <see cref="Near"/> yields, or 0 .. Count-1 for all of them); the one
    /// <see cref="Seal"/> was given when its entity is gone.</summary>
    public int Id(int entry)
    {
        int id = sid[entry];
        return world == null || !world.IsDead(id) && world.GetById(id).Val == sval[entry] ? id : none;
    }
    /// <summary>Where the entry stood at the build.</summary>
    public Vector3 At(int entry) => sat[entry];

    /// <summary>The entries in the cells within <paramref name="radius"/> of a ground point (a square of cells; for a
    /// square wider than the layer is worth, every entry): the caller tests the distance. Allocation-free.</summary>
    public Near Within(Vector2 center, float radius) =>
        new(this, (int)MathF.Floor((center.X - radius) / Cell), (int)MathF.Floor((center.X + radius) / Cell),
            (int)MathF.Floor((center.Y - radius) / Cell), (int)MathF.Floor((center.Y + radius) / Cell));

    /// <summary>The entries in the cells round a cell's neighbours (the old 3 x 3 buckets about a point).</summary>
    public Near Around(Vector3 p, int cells)
    {
        int x = (int)MathF.Floor(p.X / Cell), z = (int)MathF.Floor(p.Z / Cell);
        return new(this, x - cells, x + cells, z - cells, z + cells);
    }

    public struct Near
    {
        readonly EntityGrid layer;
        readonly int x0, x1, z1;
        int x, z, i, end;
        public int Current { get; private set; }

        internal Near(EntityGrid layer, int x0, int x1, int z0, int z1)
        {
            this.layer = layer; this.x0 = x0; this.x1 = x1; this.z1 = z1;
            x = x0 - 1; z = z0; i = 0; end = 0; Current = -1;
            // A query wider than the layer is worth: walk every entry instead (see MoveNext).
            if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > layer.Count * 2L + 64) { x = int.MinValue; end = layer.Count; }
        }

        public Near GetEnumerator() => this;

        public bool MoveNext()
        {
            if (x == int.MinValue)
            {
                // Every entry, in bucket order (still a fixed order).
                if (i < end) { Current = i++; return true; }
                return false;
            }
            while (true)
            {
                while (i < end)
                {
                    int e = i++;
                    if (layer.scx[e] == x && layer.scz[e] == z) { Current = e; return true; }
                }
                if (++x > x1) { x = x0; if (++z > z1) return false; }
                int b = Bucket(x, z);
                i = layer.start[b]; end = layer.start[b + 1];
            }
        }
    }
}
