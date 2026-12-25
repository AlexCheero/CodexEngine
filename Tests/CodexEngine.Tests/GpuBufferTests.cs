using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>Vertex, index, instance, storage and indirect buffers.</summary>
static class GpuBufferTests
{
    struct Instance(Vector4 place, Color tint)
    {
        public Vector4 Place = place;
        public Color Tint = tint;
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
            new VertexElement(16, VertexElementFormat.Color, VertexElementUsage.Color, 1));
    }

    static readonly VertexPositionColorTexture[] UnitQuad = GpuStateTests.Textured(-1, -1, 1, 1);

    [Test(Gpu = true)]
    public static void VertexBuffersGiveBackWholePartAndStridedData()
    {
        var gpu = GpuLab.Device;
        foreach (bool dynamic in new[] { false, true })
        {
            string kind = dynamic ? "dynamic: " : "static: ";
            using var buffer = dynamic ? new DynamicVertexBuffer(gpu, VertexPositionColor.VertexDeclaration, 6, BufferUsage.None) : new VertexBuffer(gpu, VertexPositionColor.VertexDeclaration, 6, BufferUsage.None);
            var quad = GpuLab.Quad(-1, -1, 1, 1, .5f, Color.Red);
            buffer.SetData(quad);
            var read = new VertexPositionColor[6];
            buffer.GetData(read);
            Check.That(read.SequenceEqual(quad), kind + "whole");
            // The colours alone, 12 bytes into each vertex.
            var colours = Enumerable.Range(0, 6).Select(i => new Color(i, 0, 0)).ToArray();
            buffer.SetData(12, colours, 0, 6, 16);
            buffer.GetData(read);
            for (int i = 0; i < 6; i++) Check.That(read[i].Position == quad[i].Position && read[i].Color == colours[i], kind + "strided writes leave the rest");
            var some = new Color[4];
            buffer.GetData(12 + 2 * 16, some, 1, 3, 16);
            Check.That(some[0] == default && some[1] == colours[2] && some[3] == colours[4], kind + "strided reads");
            buffer.SetData(16, quad, 3, 1, 16);
            buffer.GetData(read);
            Check.That(read[1].Position == quad[3].Position && read[0].Position == quad[0].Position && read[2].Color == colours[2], kind + "one vertex");
        }
        using var closed = new VertexBuffer(gpu, VertexPositionColor.VertexDeclaration, 6, BufferUsage.WriteOnly);
        GpuDeviceTests.Throws<NotSupportedException>(() => closed.GetData(new VertexPositionColor[6]), "reading what is only written");
    }

    [Test(Gpu = true)]
    public static void IndexBuffersOfBothSizesGiveBackTheirData()
    {
        var gpu = GpuLab.Device;
        using var small = new IndexBuffer(gpu, IndexElementSize.SixteenBits, 8, BufferUsage.None);
        small.SetData(new short[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        small.SetData(4, new short[] { 0, 30, 40, 0 }, 1, 2);
        var shorts = new short[8];
        small.GetData(shorts);
        Check.That(shorts.SequenceEqual(new short[] { 1, 2, 30, 40, 5, 6, 7, 8 }), "16 bits");
        using var large = new DynamicIndexBuffer(gpu, IndexElementSize.ThirtyTwoBits, 4, BufferUsage.None);
        large.SetData(new[] { 100000, 2, 3, 4 }, 0, 4, SetDataOptions.Discard);
        var ints = new int[2];
        large.GetData(0, ints, 0, 2);
        Check.That(ints[0] == 100000 && ints[1] == 2, "32 bits");
    }

    [Test(Gpu = true)]
    public static void IndexedDrawsTakeTheirRange()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(4, 1);
        // Four columns, four corners each; the indices of the second quad serve any with a base vertex.
        var corners = new List<VertexPositionColor>();
        Color[] tints = [Color.Red, Color.Lime, Color.Blue, Color.White];
        for (int i = 0; i < 4; i++)
        {
            float x = -1 + i * .5f;
            corners.AddRange([new(new(x, 1, .5f), tints[i]), new(new(x + .5f, 1, .5f), tints[i]), new(new(x, -1, .5f), tints[i]), new(new(x + .5f, -1, .5f), tints[i])]);
        }
        using var vertices = new VertexBuffer(gpu, VertexPositionColor.VertexDeclaration, 16, BufferUsage.WriteOnly);
        vertices.SetData(corners.ToArray());
        foreach (var size in new[] { IndexElementSize.SixteenBits, IndexElementSize.ThirtyTwoBits })
        {
            using var indices = new IndexBuffer(gpu, size, 12, BufferUsage.WriteOnly);
            int[] list = [0, 0, 0, 0, 0, 0, 0, 1, 2, 2, 1, 3];
            if (size == IndexElementSize.SixteenBits) indices.SetData(Array.ConvertAll(list, i => (short) i)); else indices.SetData(list);
            gpu.SetRenderTarget(target);
            gpu.Clear(Color.Black);
            gpu.SetVertexBuffer(vertices);
            gpu.Indices = indices;
            GpuLab.Flat.World = GpuLab.Flat.View = GpuLab.Flat.Projection = Matrix.Identity;
            GpuLab.Flat.CurrentTechnique.Passes[0].Apply();
            gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 4, 0, 4, 6, 2);
            gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 12, 0, 4, 6, 2);
            // The buffer bound from its ninth vertex on.
            gpu.SetVertexBuffer(vertices, 8);
            gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, 4, 6, 2);
            var p = GpuLab.Pixels(target);
            Check.That(p[0] == Color.Black && p[1] == Color.Lime && p[2] == Color.Blue && p[3] == Color.White, size + ": " + string.Join(" ", p));
        }
    }

    [Test(Gpu = true)]
    public static void ADynamicBufferWrittenManyTimesAFrameServesEachDrawItsOwn()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(32, 1);
        using var buffer = new DynamicVertexBuffer(gpu, VertexPositionColor.VertexDeclaration, 6, BufferUsage.WriteOnly);
        for (int frame = 0; frame < 4; frame++)
        {
            gpu.SetRenderTarget(target);
            gpu.Clear(Color.Black);
            gpu.SetVertexBuffer(buffer);
            GpuLab.Flat.World = GpuLab.Flat.View = GpuLab.Flat.Projection = Matrix.Identity;
            GpuLab.Flat.CurrentTechnique.Passes[0].Apply();
            for (int i = 0; i < 32; i++)
            {
                buffer.SetData(GpuLab.Quad(-1 + i / 16f, -1, -1 + (i + 1) / 16f, 1, .5f, new Color(i * 8, frame * 60, 1)), 0, 6, i % 2 == 0 ? SetDataOptions.Discard : SetDataOptions.None);
                gpu.DrawPrimitives(PrimitiveType.TriangleList, 0, 2);
            }
            gpu.SetRenderTarget(null);
            if (frame < 3) { gpu.Present(); continue; }
            var p = GpuLab.Pixels(target);
            for (int i = 0; i < 32; i++) Check.That(p[i] == new Color(i * 8, frame * 60, 1), $"draw {i}: {p[i]}");
        }
    }

    [Test(Gpu = true)]
    public static void AStaticBufferWrittenAfterADrawLeavesTheDrawAsItWas()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(2, 1);
        using var buffer = new VertexBuffer(gpu, VertexPositionColor.VertexDeclaration, 6, BufferUsage.None);
        buffer.SetData(GpuLab.Quad(-1, -1, 0, 1, .5f, Color.Red));
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        gpu.SetVertexBuffer(buffer);
        GpuLab.Flat.World = GpuLab.Flat.View = GpuLab.Flat.Projection = Matrix.Identity;
        GpuLab.Flat.CurrentTechnique.Passes[0].Apply();
        gpu.DrawPrimitives(PrimitiveType.TriangleList, 0, 2);
        buffer.SetData(GpuLab.Quad(0, -1, 1, 1, .5f, Color.Blue));
        gpu.DrawPrimitives(PrimitiveType.TriangleList, 0, 2);
        var p = GpuLab.Pixels(target);
        Check.That(p[0] == Color.Red && p[1] == Color.Blue, p[0] + " " + p[1]);
    }

    [Test(Gpu = true)]
    public static void InstancesTakeTheirRowOfTheSecondStream()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(4, 1);
        using var mesh = Mesh(gpu, out var indices);
        using (indices)
        using (var instances = new DynamicVertexBuffer(gpu, Instance.Declaration, 5, BufferUsage.WriteOnly))
        {
            Color[] tints = [Color.Yellow, Color.Red, Color.Lime, Color.Blue, Color.White];
            instances.SetData([.. tints.Select((t, i) => new Instance(new Vector4(-1.25f + i * .5f, 0, .25f, 1), t))], 0, 5, SetDataOptions.Discard);
            gpu.SetRenderTarget(target);
            gpu.Clear(Color.Black);
            // From the second instance on.
            gpu.SetVertexBuffers(new VertexBufferBinding(mesh), new VertexBufferBinding(instances, 1, 1));
            gpu.Indices = indices;
            lab.CurrentTechnique = lab.Techniques["Instances"];
            lab.CurrentTechnique.Passes[0].Apply();
            gpu.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, 4, 0, 2, 3);
            var p = GpuLab.Pixels(target);
            for (int i = 0; i < 4; i++) Check.That(p[i] == (i < 3 ? tints[i + 1] : Color.Black), $"column {i}: {p[i]}");
        }
    }

    /// <summary>A stream that moves on once in several instances.</summary>
    [Test(Gpu = true)]
    public static void InstanceDataMayServeSeveralInstances()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(4, 1);
        using var mesh = Mesh(gpu, out var indices);
        using (indices)
        using (var instances = new VertexBuffer(gpu, Instance.Declaration, 4, BufferUsage.WriteOnly))
        {
            // Both rows of a place are the same but for the colour: with a rate of two the first two instances are one place.
            Color[] tints = [Color.Yellow, Color.Red, Color.Lime, Color.Blue];
            instances.SetData([.. tints.Select((t, i) => new Instance(new Vector4(-.75f + i * .5f, 0, .25f, 1), t))]);
            foreach (int rate in new[] { 2, 1, 3 })
            {
                gpu.SetRenderTarget(target);
                gpu.Clear(Color.Black);
                gpu.SetVertexBuffers(new VertexBufferBinding(mesh), new VertexBufferBinding(instances, 0, rate));
                gpu.Indices = indices;
                lab.CurrentTechnique = lab.Techniques["Instances"];
                lab.CurrentTechnique.Passes[0].Apply();
                gpu.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, 4, 0, 2, 4);
                var p = GpuLab.Pixels(target);
                for (int i = 0; i < 4; i++) Check.That(p[i] == (i <= 3 / rate ? tints[i] : Color.Black), $"every {rate}, column {i}: {p[i]}");
            }
        }
    }

    static VertexBuffer Mesh(GraphicsDevice gpu, out IndexBuffer indices)
    {
        var mesh = new VertexBuffer(gpu, VertexPositionColorTexture.VertexDeclaration, 4, BufferUsage.WriteOnly);
        mesh.SetData([UnitQuad[0], UnitQuad[1], UnitQuad[2], UnitQuad[5]]);
        indices = new IndexBuffer(gpu, IndexElementSize.SixteenBits, 6, BufferUsage.WriteOnly);
        indices.SetData(new short[] { 0, 1, 2, 2, 1, 3 });
        return mesh;
    }

    [Test(Gpu = true)]
    public static void IndirectDrawsReadTheirArgumentsFromABuffer()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(4, 1);
        using var mesh = Mesh(gpu, out var indices);
        using (indices)
        using (var instances = new VertexBuffer(gpu, Instance.Declaration, 4, BufferUsage.WriteOnly))
        using (var arguments = new StorageBuffer(gpu, 100, false, indirect: true))
        using (var count = new StorageBuffer(gpu, 16, true, indirect: true))
        {
            Color[] tints = [Color.Red, Color.Lime, Color.Blue, Color.White];
            instances.SetData([.. tints.Select((t, i) => new Instance(new Vector4(-.75f + i * .5f, 0, .25f, 1), t))]);
            // Index count, instances, first index, vertex offset, first instance: columns 0, 2 and 3 (two at once), one draw of none before.
            arguments.SetData<uint>([6, 0, 0, 0, 0,  6, 1, 0, 0, 0,  6, 2, 0, 0, 2]);
            Color[] Drawn(Action draw)
            {
                gpu.SetRenderTarget(target);
                gpu.Clear(Color.Black);
                gpu.SetVertexBuffers(new VertexBufferBinding(mesh), new VertexBufferBinding(instances, 0, 1));
                gpu.Indices = indices;
                lab.CurrentTechnique = lab.Techniques["Instances"];
                lab.CurrentTechnique.Passes[0].Apply();
                draw();
                return GpuLab.Pixels(target);
            }
            var p = Drawn(() => gpu.DrawIndexedInstancedIndirect(PrimitiveType.TriangleList, arguments, 0, 3));
            Check.That(p[0] == Color.Red && p[1] == Color.Black && p[2] == Color.Blue && p[3] == Color.White, "three draws: " + string.Join(" ", p));
            p = Drawn(() => gpu.DrawIndexedInstancedIndirect(PrimitiveType.TriangleList, arguments, 20));
            Check.That(p[0] == Color.Red && p[2] == Color.Black, "one from an offset: " + string.Join(" ", p));
            if (!gpu.SupportsIndirectCount()) { GpuLab.Skip("a count of draws read from a buffer"); return; }
            count.SetData<uint>([9, 2]);
            p = Drawn(() => gpu.DrawIndexedInstancedIndirectCount(PrimitiveType.TriangleList, arguments, 0, count, 4, 3));
            Check.That(p[0] == Color.Red && p[2] == Color.Black, "two of three: " + string.Join(" ", p));
            GpuDeviceTests.Throws<ArgumentException>(() => gpu.DrawIndexedInstancedIndirect(PrimitiveType.TriangleList, null, 0), "no arguments");
        }
    }

    [Test(Gpu = true)]
    public static void AComputePassReadsAndWritesStorage()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        foreach (bool dynamic in new[] { false, true })
        {
            using var from = new StorageBuffer(gpu, 16 * 8, dynamic);
            using var to = new StorageBuffer(gpu, 16 * 8, false);
            from.SetData<Vector4>([.. Enumerable.Range(0, 8).Select(i => new Vector4(i, 0, 0, 1))]);
            to.SetData<Vector4>(new Vector4[8]);
            gpu.SetStorageBuffer(1, to);
            gpu.SetStorageBuffer(2, from);
            lab.Techniques["Double"].Passes[0].Dispatch(1);
            var read = new Vector4[8];
            to.GetData<Vector4>(read);
            for (int i = 0; i < 8; i++) Check.That(read[i] == (i < 4 ? new Vector4(2 * i, 0, 0, 2) : default), $"one group of four, element {i}");
            // Written to again after it was read, and part by part.
            from.SetData<Vector4>([new Vector4(50)], 5);
            lab.Techniques["Double"].Passes[0].Dispatch(2);
            var end = new Vector4[3];
            to.GetData<Vector4>(end, 4);
            Check.That(end[0].X == 8 && end[1].X == 100 && end[2].X == 12, "both groups, with the part new");
        }
        gpu.SetStorageBuffer(1, (StorageBuffer) null);
        GpuDeviceTests.Throws<ArgumentOutOfRangeException>(() => { using var tiny = new StorageBuffer(gpu, 16, false); tiny.SetData<Vector4>(new Vector4[2]); }, "more than it holds");
    }

    [Test(Gpu = true)]
    public static void AVertexBufferIsWrittenByComputeAndThenDrawn()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        var declaration = new VertexDeclaration(
            new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.Position, 0),
            new VertexElement(16, VertexElementFormat.Vector4, VertexElementUsage.Color, 0));
        using var corners = new VertexBuffer(gpu, declaration, 4, BufferUsage.None);
        using var half = new StorageBuffer(gpu, 16 * 8, true);
        // Halves of a triangle past the picture's edges, positions and colours by turns.
        half.SetData<Vector4>([new(-.5f, 1.5f, .25f, .5f), new(.5f, .25f, 0, .5f), new(1.5f, -.5f, .25f, .5f), new(.5f, .25f, 0, .5f), new(-.5f, -.5f, .25f, .5f), new(.5f, .25f, 0, .5f), default, default]);
        gpu.SetStorageBuffer(1, corners);
        gpu.SetStorageBuffer(2, half);
        lab.Techniques["Double"].Passes[0].Dispatch(2);
        gpu.SetStorageBuffer(1, (VertexBuffer) null);
        using var target = GpuLab.Target(4, 4);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        gpu.RasterizerState = RasterizerState.CullNone;
        gpu.SetVertexBuffer(corners);
        GpuLab.Flat.CurrentTechnique.Passes[0].Apply();
        gpu.DrawPrimitives(PrimitiveType.TriangleList, 0, 1);
        foreach (var p in GpuLab.Pixels(target)) GpuLab.Same(p, new Color(255, 128, 0), "drawn from what the pass wrote");
    }

    [Test(Gpu = true)]
    public static void AStorageBufferWrittenBetweenDrawsIsNewForTheNext()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        foreach (bool dynamic in new[] { true, false })
        {
            using var target = GpuLab.Target(2, 1);
            using var colour = new StorageBuffer(gpu, 16, dynamic);
            colour.SetData<Vector4>([new Vector4(1, 0, 0, 1)]);
            gpu.SetRenderTarget(target);
            gpu.Clear(Color.Black);
            gpu.SetStorageBuffer(2, colour);
            lab.CurrentTechnique = lab.Techniques["Stored"];
            lab.CurrentTechnique.Passes[0].Apply();
            gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 0, 1), 0, 2);
            colour.SetData<Vector4>([new Vector4(0, 0, 1, 1)]);
            gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(0, -1, 1, 1), 0, 2);
            var p = GpuLab.Pixels(target);
            Check.That(p[0] == Color.Red && p[1] == Color.Blue, $"{(dynamic ? "dynamic" : "static")}: {p[0]} {p[1]}");
        }
    }

    [Test(Gpu = true)]
    public static void APartWrittenAfterAComputePassKeepsWhatThePassWrote()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        using var from = new StorageBuffer(gpu, 64, false);
        using var to = new StorageBuffer(gpu, 64, false);
        from.SetData<Vector4>([new(1), new(2), new(3), new(4)]);
        to.SetData<Vector4>(new Vector4[4]);
        gpu.SetStorageBuffer(1, to);
        gpu.SetStorageBuffer(2, from);
        lab.Techniques["Double"].Passes[0].Dispatch(1);
        to.SetData<Vector4>([new Vector4(-1)], 1);
        var read = new Vector4[4];
        to.GetData<Vector4>(read);
        Check.That(read[1].X == -1, "the part written: " + read[1].X);
        Check.That(read[0].X == 2 && read[2].X == 6 && read[3].X == 8, $"the pass's results round it: {read[0].X} {read[2].X} {read[3].X}");
    }

    [Test(Gpu = true)]
    public static void NothingBoundReadsAsZero()
    {
        if (GpuLabShader.Effect is not { } lab) return;
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(2, 2);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.White);
        lab.CurrentTechnique = lab.Techniques["Stored"];
        lab.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 1, 1), 0, 2);
        Check.That(GpuLab.Pixels(target)[0] == default(Color), "an unbound storage buffer");
    }
}
