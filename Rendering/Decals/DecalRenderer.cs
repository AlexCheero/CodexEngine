using System.Runtime.InteropServices;
using CodexEngine.Decals;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>An effect's techniques that draw decals: its pixel stages over Decals.inc.slang.</summary>
public sealed class DecalMaterial
{
    internal readonly Effect Effect;
    internal readonly EffectTechnique Table, Bound;
    internal readonly EffectParameter Clip, Depths, Colour, Relief, Detail;

    /// <param name="table">Reads the maps out of the device's texture table.</param>
    /// <param name="bound">For devices without one: reads <c>DecalColour</c>, <c>DecalRelief</c> and <c>DecalDetail</c>. Null: nothing is drawn there.</param>
    public DecalMaterial(Effect effect, string table, string bound)
    {
        Effect = effect;
        Table = effect.Techniques[table] ?? throw new ArgumentException($"no technique {table}");
        Bound = bound == null ? null : effect.Techniques[bound] ?? throw new ArgumentException($"no technique {bound}");
        Clip = effect.Parameters["DecalClip"]; Depths = effect.Parameters["DecalDepths"];
        Colour = effect.Parameters["DecalColour"]; Relief = effect.Parameters["DecalRelief"]; Detail = effect.Parameters["DecalDetail"];
    }
}

/// <summary>
/// Draws decals over the finished opaque surfaces: each a box, its pixels finding the surface in the frame's depth, so nothing is
/// cut out of the meshes and a decal bends round what it lies on. They are sorted by priority, then by age, and drawn in one
/// call for each run of the same layer (without a texture table: of the same textures), so hundreds cost little more than
/// the pixels they cover.
/// Each frame <see cref="Begin"/>, <see cref="Add"/> for each in any order, <see cref="Draw"/>. Allocates nothing once grown.
/// </summary>
public sealed class DecalRenderer : IDisposable
{
    /// <summary>Decals.inc.slang's DecalVertex after its corner.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Instance
    {
        public Vector4 X, Y, Z, Tint, Emission, Rect, Maps, Matter;
    }
    internal const int InstanceBytes = 128;

    static readonly VertexDeclaration CornerLayout = new(new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0));
    static readonly VertexDeclaration InstanceLayout = new(Elements());
    static VertexElement[] Elements()
    {
        var elements = new VertexElement[8];
        for (int i = 0; i < 8; i++) elements[i] = new(i * 16, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, i + 1);
        return elements;
    }

    readonly GraphicsDevice gpu;
    readonly DecalQueue queue = new();
    readonly VertexBuffer corners;
    readonly IndexBuffer indices;
    readonly VertexBufferBinding[] bindings = new VertexBufferBinding[2];
    DynamicVertexBuffer instances;
    BoundingFrustum frustum;
    Vector3 eye;
    float least;

    /// <summary>Over what is there, premultiplied; the scene's alpha, which tells sky from surface, stays.</summary>
    static readonly BlendState Over = new()
    {
        Name = "CodexEngine.Decals", ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One,
    };
    /// <summary>The far sides of the boxes, where they lie behind a surface: right also with the eye inside. One for each layer: it leaves out pixels that refuse it.</summary>
    static readonly DepthStencilState[] Behind = new DepthStencilState[8];
    static DecalRenderer()
    {
        for (int i = 0; i < 8; i++)
            Behind[i] = new()
            {
                Name = "CodexEngine.Decals" + i, DepthBufferFunction = CompareFunction.GreaterEqual, DepthBufferWriteEnable = false,
                StencilEnable = true, StencilFunction = CompareFunction.Equal, ReferenceStencil = 0, StencilMask = 1 << i, StencilWriteMask = 0,
            };
    }

    public DecalLibrary Library { get; }
    /// <summary>How many the last <see cref="Draw"/> drew, and in how many calls.</summary>
    public int Drawn { get; private set; }
    public int Calls { get; private set; }

    public DecalRenderer(GraphicsDevice gpu, DecalLibrary library)
    {
        this.gpu = gpu;
        Library = library ?? throw new ArgumentNullException(nameof(library));
        corners = new VertexBuffer(gpu, CornerLayout, 8, BufferUsage.WriteOnly);
        var at = new Vector3[8];
        for (int i = 0; i < 8; i++) at[i] = new((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1);
        corners.SetData(at);
        indices = new IndexBuffer(gpu, IndexElementSize.SixteenBits, 36, BufferUsage.WriteOnly);
        indices.SetData(Box());
    }

    /// <summary>The box's triangles, clockwise seen from outside, over corners numbered x + 2y + 4z.</summary>
    internal static short[] Box()
    {
        var list = new short[36];
        int n = 0;
        for (int axis = 0; axis < 3; axis++)
            for (int side = 0; side < 2; side++)
            {
                int u = 1 << (axis + 1) % 3, v = 1 << (axis + 2) % 3, at = side << axis;
                // (u × v runs along the axis: from the far side the four corners go round the other way)
                int a = at, b = side == 0 ? at + u : at + v, c = at + u + v, d = side == 0 ? at + v : at + u;
                list[n++] = (short)a; list[n++] = (short)b; list[n++] = (short)c;
                list[n++] = (short)a; list[n++] = (short)c; list[n++] = (short)d;
            }
        return list;
    }

    /// <summary>Starts a frame's list.</summary>
    /// <param name="pixels">How many pixels a metre is at 1 m from the eye: decals smaller than one are left out. 0: none are.</param>
    public void Begin(BoundingFrustum frustum, Vector3 eye, float pixels)
    {
        this.frustum = frustum; this.eye = eye;
        least = pixels > 0 ? .5f / pixels : 0;
        queue.Clear();
    }

    /// <summary>One decal for this frame, wherever it came from. <paramref name="order"/>: the later over the earlier among those of one priority.</summary>
    public void Add(Symbol look, Vector3 position, Quaternion rotation, Vector3 halfSize, Vector3 tint, float opacity, Vector3 emission,
        int priority, int layer, int variant, uint order)
    {
        if (opacity <= 0 || !Library.TryFind(look, out int number)) return;
        var bounds = new BoundingSphere(position, halfSize.Length());
        if (bounds.Radius <= 0 || !frustum.Intersects(bounds)) return;
        var from = eye - position;
        float across = MathF.Max(halfSize.X, halfSize.Y);
        if (across * across < least * least * from.LengthSquared()) return;
        var entry = Library[number];
        var of = entry.Look;
        ref var i = ref queue.Add(priority, layer, entry.Textures, order);
        i.X = Row(Vector3.Transform(Vector3.UnitX, rotation) / halfSize.X, from);
        i.Y = Row(Vector3.Transform(Vector3.UnitY, rotation) / halfSize.Y, from);
        i.Z = Row(Vector3.Transform(Vector3.UnitZ, rotation) / halfSize.Z, from);
        i.Tint = new(tint, MathF.Min(opacity, 1));
        i.Emission = new(emission, of.NormalStrength);
        i.Rect = of.Cell(variant);
        i.Maps = entry.Places; i.Maps.W = of.Depth;
        i.Matter = new(of.Roughness, of.Metalness ?? (of.Detail != null ? 1 : 0), entry.FadeAt, entry.FadeScale);

        static Vector4 Row(Vector3 axis, Vector3 from) => new(axis, Vector3.Dot(axis, from));
    }

    /// <summary>
    /// Draws them into the bound scene, whose depth and stencil must be the ones the surfaces were drawn with. The light is the
    /// caller's to have set on the effect.
    /// </summary>
    /// <param name="projection">With the jitter the depth was drawn with.</param>
    /// <param name="depths">The frame's eye depth in alpha (<see cref="ScreenSpaceAmbientOcclusion.Surfaces"/>).</param>
    /// <param name="budget">The most drawn: past it the least important go, then the oldest.</param>
    public void Draw(DecalMaterial with, Matrix view, Matrix projection, Texture2D depths, int budget = int.MaxValue)
    {
        Drawn = Calls = 0;
        bool table = gpu.SupportsTextureTable();
        if (queue.Count == 0 || !table && with.Bound == null) return;
        var sorted = queue.Sort(budget, table);
        if (instances == null || instances.VertexCount < sorted.Length)
        {
            instances?.Dispose();
            instances = new DynamicVertexBuffer(gpu, InstanceLayout, Math.Max(256, sorted.Length * 3 / 2), BufferUsage.WriteOnly);
        }
        instances.SetData(queue.Ordered, 0, sorted.Length, SetDataOptions.Discard);

        new ViewRays(view, projection).Bind(with.Effect, depths.Width, depths.Height);
        view.Translation = Vector3.Zero;
        with.Clip.SetValue(view * projection);
        with.Depths.SetValue(depths);
        gpu.BlendState = Over;
        gpu.RasterizerState = RasterizerState.CullClockwise;
        gpu.Indices = indices;
        with.Effect.CurrentTechnique = table ? with.Table : with.Bound;
        for (int from = 0, to; from < sorted.Length; from = to)
        {
            for (to = from + 1; to < sorted.Length && sorted[to] == sorted[from]; to++) { }
            gpu.DepthStencilState = Behind[DecalQueue.LayerOf(sorted[from])];
            if (!table)
            {
                var maps = Library.Set(DecalQueue.TexturesOf(sorted[from]));
                with.Colour.SetValue(maps.Albedo); with.Relief.SetValue(maps.Relief); with.Detail.SetValue(maps.Detail);
            }
            with.Effect.CurrentTechnique.Passes[0].Apply();
            bindings[0] = new VertexBufferBinding(corners, 0, 0);
            bindings[1] = new VertexBufferBinding(instances, from, 1);
            gpu.SetVertexBuffers(bindings);
            gpu.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, 8, 0, 12, to - from);
            Calls++;
        }
        Drawn = sorted.Length;
        with.Depths.SetValue((Texture2D)null);
        gpu.DepthStencilState = DepthStencilState.DepthRead;
        gpu.RasterizerState = RasterizerState.CullNone;
        gpu.BlendState = BlendState.Opaque;
    }

    public void Dispose() { corners.Dispose(); indices.Dispose(); instances?.Dispose(); }
}

/// <summary>A frame's decals and their order. No device.</summary>
internal sealed class DecalQueue
{
    DecalRenderer.Instance[] added = new DecalRenderer.Instance[256], ordered = new DecalRenderer.Instance[256];
    ulong[] keys = new ulong[256];
    int[] places = new int[256];
    /// <summary>What must be the same for two to go in one call: the layer in the low three bits, the textures above.</summary>
    int[] kinds = new int[256], sorted = new int[256];

    public int Count { get; private set; }
    public DecalRenderer.Instance[] Ordered => ordered;
    public static int LayerOf(int kind) => kind & 7;
    public static int TexturesOf(int kind) => kind >> 3;

    public void Clear() => Count = 0;

    public ref DecalRenderer.Instance Add(int priority, int layer, int textures, uint order)
    {
        if (Count == added.Length)
        {
            int size = Count * 2;
            Array.Resize(ref added, size); Array.Resize(ref ordered, size); Array.Resize(ref keys, size); Array.Resize(ref places, size);
            Array.Resize(ref kinds, size); Array.Resize(ref sorted, size);
        }
        layer &= 7;
        // Within a priority the layers follow each other, so each is one run.
        keys[Count] = (ulong)(ushort)(Math.Clamp(priority, short.MinValue, short.MaxValue) + 32768) << 35 | (ulong)layer << 32 | order;
        places[Count] = Count;
        kinds[Count] = textures << 3 | layer;
        return ref added[Count++];
    }

    /// <summary>
    /// Puts the most important <paramref name="budget"/> into <see cref="Ordered"/>, the lowest first, and returns their kinds. With a
    /// texture table the textures do not part a run.
    /// </summary>
    public ReadOnlySpan<int> Sort(int budget, bool table)
    {
        Array.Sort(keys, places, 0, Count);
        int left = Math.Max(0, Count - Math.Max(0, budget)), n = Count - left;
        for (int i = 0; i < n; i++)
        {
            int from = places[left + i];
            ordered[i] = added[from];
            sorted[i] = table ? kinds[from] & 7 : kinds[from];
        }
        return sorted.AsSpan(0, n);
    }
}

/// <summary>
/// How a surface keeps decals off: while it is drawn, the layers it refuses are written to the scene's stencil. The stock opaque
/// pass does it for a <see cref="DecalRefusal"/>; a game's own opaque pass sets <see cref="Refusing"/> as its depth state, also
/// with 0 for what stands in front of something that refuses.
/// </summary>
public static class DecalReceivers
{
    static readonly DepthStencilState[] states = new DepthStencilState[256];

    /// <summary>The usual depth, writing these layers (a bit each) where the surface is drawn. One object for each value, made when first asked for.</summary>
    public static DepthStencilState Refusing(byte layers) => states[layers] ??= new()
    {
        Name = "CodexEngine.DecalReceivers", StencilEnable = true, StencilFunction = CompareFunction.Always, StencilPass = StencilOperation.Replace,
        ReferenceStencil = layers,
    };
}
