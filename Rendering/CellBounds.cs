using CodexEngine.Streaming;
using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Rendering;

/// <summary>
/// The boxes a streamed cell is tested against the view with: one for all of it and, for a coarse cell, one for each finer cell inside
/// it, of which only those that are not in are to be drawn. The finer cells are counted as <see cref="WorldStreamer{T}.ActiveChildren"/>'s bits are:
/// <c>z * across + x</c>. Made on a worker with the cell; what it answers in a frame allocates nothing.
/// </summary>
public sealed class CellBounds
{
    public BoundingBox Whole;
    /// <summary>One for each finer cell, or null: the cell is of the finest level.</summary>
    public readonly BoundingBox[] Children;

    /// <param name="corner">The cell's corner of least X and Z.</param>
    /// <param name="bottom">The lowest and highest of what is in it, with room for what stands on its ground.</param>
    /// <param name="across">How many finer cells along a side; 0: none.</param>
    public CellBounds(N.Vector2 corner, float size, float bottom, float top, int across = 0)
    {
        Whole = new BoundingBox(new Vector3(corner.X, bottom, corner.Y), new Vector3(corner.X + size, top, corner.Y + size));
        if (across == 0) return;
        Children = new BoundingBox[across * across];
        float child = size / across;
        for (int z = 0; z < across; z++)
            for (int x = 0; x < across; x++)
                Children[z * across + x] = new BoundingBox(new Vector3(corner.X + x * child, bottom, corner.Y + z * child),
                    new Vector3(corner.X + (x + 1) * child, top, corner.Y + (z + 1) * child));
    }

    /// <summary>Widens the boxes by a sphere round something that stands in the cell, so that the cell is drawn while any part of it is in view,
    /// however far it reaches out of the cell's square or above it.</summary>
    /// <param name="child">The finer cell it belongs to; it has no meaning in a cell of the finest level.</param>
    public void Include(N.Vector3 centre, float radius, int child)
    {
        var r = new Vector3(radius);
        var lo = new Vector3(centre.X, centre.Y, centre.Z) - r; var hi = new Vector3(centre.X, centre.Y, centre.Z) + r;
        Whole = new BoundingBox(Vector3.Min(Whole.Min, lo), Vector3.Max(Whole.Max, hi));
        if (Children == null || child >= Children.Length) return;
        ref var b = ref Children[child];
        b = new BoundingBox(Vector3.Min(b.Min, lo), Vector3.Max(b.Max, hi));
    }

    /// <summary>Whether what a coarse cell has for one of its finer cells is to be drawn: that cell is not in, and it is in view.</summary>
    /// <param name="covered">The finer cells that are in (<see cref="WorldStreamer{T}.ActiveChildren"/>).</param>
    public bool Shows(ulong covered, int child, BoundingFrustum frustum) => (covered & (1UL << child)) == 0 && frustum.Intersects(Children[child]);

    /// <summary>
    /// The next run of finer cells to draw a coarse cell's ground for, in one call (<see cref="CellGroundView.DrawBlocks"/>): it starts at one that <see cref="Shows"/>
    /// and goes on over all that are not in, in view or not. False: there are no more.
    /// <code>for (int at = 0; bounds.NextRun(covered, frustum, ref at, out int first, out int count); ) view.DrawBlocks(mesh, first, count, pass);</code>
    /// </summary>
    public bool NextRun(ulong covered, BoundingFrustum frustum, ref int at, out int first, out int count)
    {
        for (; at < Children.Length; at++)
        {
            if (!Shows(covered, at, frustum)) continue;
            first = at; count = 1;
            while (first + count < Children.Length && (covered & (1UL << (first + count))) == 0) count++;
            at = first + count;
            return true;
        }
        first = count = 0;
        return false;
    }
}
