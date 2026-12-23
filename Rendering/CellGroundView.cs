using System.Runtime.InteropServices;
using CodexEngine.Streaming;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using N = System.Numerics;

namespace CodexEngine.Rendering;

/// <summary>A point of a cell's ground: where it is in the world, its normal, and how much of each of four materials it has.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct CellGroundPoint : IVertexType
{
    public Vector3 Position, Normal;
    public Color Weights;
    public static readonly VertexDeclaration Layout = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
        new VertexElement(24, VertexElementFormat.Color, VertexElementUsage.Color, 0));
    VertexDeclaration IVertexType.VertexDeclaration => Layout;
}

/// <summary>
/// One cell's ground to draw: its points worked out as it is made, on a worker, and handed to the device by <see cref="Upload"/> when the
/// cell comes in. Dispose of it when the cell goes; one that was never uploaded holds nothing of the device's.
/// </summary>
public sealed class CellGroundMesh : IDisposable
{
    CellGroundPoint[] points;
    int[] own;
    internal VertexBuffer Vertices;
    /// <summary>The cell's own triangles, or null: it has those all cells share.</summary>
    internal IndexBuffer Indices;
    /// <summary>What to draw for all of it.</summary>
    internal readonly int IndexCount;
    /// <summary>The lowest and the highest of its heights.</summary>
    public readonly float Lowest;
    public readonly float Highest;

    /// <param name="corner">The cell's corner of least X and Z.</param>
    /// <param name="step">Metres between two heights.</param>
    /// <param name="heights">One for each point of the grid, row by row.</param>
    /// <param name="weights">Four bytes for each point.</param>
    /// <param name="skirt">How far the skirt hangs down (m).</param>
    /// <param name="drawSkirt">Whether <see cref="CellGroundView.Draw"/> draws it; the blocks alone never have it.</param>
    /// <param name="own">The cell's own triangles (<see cref="CellGround.Without"/>), or null for those all cells share.</param>
    public CellGroundMesh(CellGround ground, N.Vector2 corner, float step, float[] heights, byte[] weights, float skirt, bool drawSkirt, int[] own = null)
    {
        int n = ground.Quads;
        var edge = ground.Edge;
        var v = new CellGroundPoint[ground.Points];
        float lowest = float.MaxValue, highest = float.MinValue;
        float H(int x, int z) => heights[Math.Clamp(z, 0, n) * (n + 1) + Math.Clamp(x, 0, n)];
        for (int z = 0; z <= n; z++)
            for (int x = 0; x <= n; x++)
            {
                int i = z * (n + 1) + x;
                float h = heights[i];
                lowest = Math.Min(lowest, h); highest = Math.Max(highest, h);
                var normal = Vector3.Normalize(new Vector3(H(x - 1, z) - H(x + 1, z), 2 * step, H(x, z - 1) - H(x, z + 1)));
                v[i] = new CellGroundPoint
                {
                    Position = new(corner.X + x * step, h, corner.Y + z * step), Normal = normal,
                    Weights = new Color(weights[4 * i], weights[4 * i + 1], weights[4 * i + 2], weights[4 * i + 3]),
                };
            }
        for (int i = 0; i < edge.Length; i++)
        {
            var top = v[edge[i]];
            v[ground.GridPoints + i] = top with { Position = top.Position - new Vector3(0, skirt, 0) };
        }
        points = v; this.own = own;
        Lowest = lowest; Highest = highest;
        IndexCount = own?.Length ?? ground.SkirtStart + (drawSkirt ? ground.SkirtIndexCount : 0);
    }

    /// <summary>The points until they are uploaded, then nothing.</summary>
    internal ReadOnlySpan<CellGroundPoint> Points => points;

    /// <summary>Makes its buffers, and lets go of the arrays. Once, on the thread that draws.</summary>
    public void Upload(GraphicsDevice gpu)
    {
        Vertices = new VertexBuffer(gpu, CellGroundPoint.Layout, points.Length, BufferUsage.WriteOnly);
        Vertices.SetData(points);
        points = null;
        if (own == null) return;
        Indices = new IndexBuffer(gpu, IndexElementSize.ThirtyTwoBits, own.Length, BufferUsage.WriteOnly);
        Indices.SetData(own);
        own = null;
    }

    public void Dispose() { Vertices?.Dispose(); Indices?.Dispose(); }
}

/// <summary>
/// Draws the ground of streamed cells (<see cref="CellGroundMesh"/>) with the caller's effect: it holds the triangles they share. The states and the
/// technique are the caller's; the pass is applied after the buffers are set. A cell of the finest level is drawn whole; of a coarser one only the
/// blocks whose finer cells are not in (<see cref="CellBounds.NextRun"/>), so that two levels never draw the same ground.
/// </summary>
public sealed class CellGroundView : IDisposable
{
    readonly GraphicsDevice gpu;
    readonly IndexBuffer shared;
    public readonly CellGround Ground;

    public CellGroundView(GraphicsDevice gpu, CellGround ground)
    {
        this.gpu = gpu; Ground = ground;
        shared = new IndexBuffer(gpu, IndexElementSize.ThirtyTwoBits, ground.Indices.Length, BufferUsage.WriteOnly);
        shared.SetData(ground.Indices.ToArray());
    }

    public void Draw(CellGroundMesh mesh, EffectPass pass)
    {
        gpu.SetVertexBuffer(mesh.Vertices);
        gpu.Indices = mesh.Indices ?? shared;
        pass.Apply();
        gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, mesh.Vertices.VertexCount, 0, mesh.IndexCount / 3);
    }

    /// <summary>Some blocks of a coarse cell that follow each other, without the skirt.</summary>
    public void DrawBlocks(CellGroundMesh mesh, int first, int count, EffectPass pass)
    {
        gpu.SetVertexBuffer(mesh.Vertices);
        gpu.Indices = shared;
        pass.Apply();
        gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, mesh.Vertices.VertexCount, first * Ground.BlockIndexCount, count * Ground.BlockIndexCount / 3);
    }

    public void Dispose() => shared.Dispose();
}
