using CodexEngine.Diagnostics;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// What drawing many surfaces in one call needs: the textures in the device's texture table, each surface knowing its place
/// (<see cref="PlaceOf"/>), and an effect whose techniques named <c>...Merged</c> take a draw's texture and cutoff from a buffer of
/// <see cref="Material"/> by the draw's number instead of from the bound state. The number is the draw's in its call plus the
/// effect's <c>DrawBase</c>. The game sorts its surfaces into runs of one raster state, writes a <see cref="Command"/> and a
/// material for each, and calls <see cref="Draw"/> once a run; <see cref="GpuInstanceCulling"/> writes commands as well.
/// </summary>
public class MergedDraws
{
    /// <summary>What a draw's surface looks like, as the shader's buffer holds it.</summary>
    public struct Material
    {
        public int Texture;
        public float Cutoff;
        /// <summary>The material maps' places and numbers (<see cref="MaterialMaps.Pack"/>); 0: none.</summary>
        public uint Maps, MapNumbers;
    }

    /// <summary>An indexed indirect draw, as the GPU reads it (<see cref="GraphicsDevice.IndexedIndirectStride"/>).</summary>
    public struct Command
    {
        public int Indices, Instances, FirstIndex, VertexOffset, FirstInstance;
    }

    readonly Dictionary<EffectTechnique, EffectTechnique> techniques = new();
    readonly EffectParameter drawBase;
    readonly int binding;
    protected readonly GraphicsDevice Gpu;
    /// <summary>Whether the device and the effect can.</summary>
    public readonly bool Supported;

    /// <param name="binding">Where the effect's shaders bind the materials' buffer.</param>
    public MergedDraws(GraphicsDevice gpu, Effect effect, int binding)
    {
        Gpu = gpu; this.binding = binding;
        drawBase = effect.Parameters["DrawBase"];
        foreach (var t in effect.Techniques)
            if (effect.Techniques[t.Name + "Merged"] is { } merged) techniques[t] = merged;
        Supported = drawBase != null && techniques.Count > 0 && gpu.SupportsTextureTable();
    }

    /// <summary>A texture's place in the device's table, sampled as surfaces are. Only where <see cref="Supported"/>.</summary>
    public int PlaceOf(Texture2D texture) => Gpu.TextureTablePlace(texture, StaticMeshRenderer.SurfaceSampler);

    /// <summary>Material maps as a <see cref="Material"/> holds them; 0: none, or not <see cref="Supported"/>.</summary>
    public (uint Maps, uint Numbers) PackOf(MaterialMaps maps) =>
        !Supported || maps == null ? (0, 0) : maps.Pack(PlaceOf(maps.Relief), maps.Detail == null ? -1 : PlaceOf(maps.Detail));

    /// <summary>The technique that draws as this one does with each draw's own material.</summary>
    public EffectTechnique Of(EffectTechnique technique) => techniques[technique];

    /// <summary>Draws <paramref name="count"/> of the draws in <paramref name="arguments"/> from <paramref name="first"/> on in one
    /// call with a merged technique; <paramref name="materials"/> holds a <see cref="Material"/> for each.</summary>
    public void Draw(Effect effect, EffectTechnique technique, StorageBuffer arguments, StorageBuffer materials, int first, int count)
    {
        drawBase.SetValue((float)first);
        effect.CurrentTechnique = technique;
        Gpu.SetStorageBuffer(binding, materials);
        technique.Passes[0].Apply();
        Gpu.DrawIndexedInstancedIndirect(PrimitiveType.TriangleList, arguments, first * GraphicsDevice.IndexedIndirectStride, count);
        // (left bound, a buffer made anew at a larger size would be read after it was disposed)
        Gpu.SetStorageBuffer(binding, (StorageBuffer)null);
    }

    /// <summary>A CPU-written buffer of at least this many bytes: the one given, or a larger one in its place.</summary>
    public static void Fit(GraphicsDevice gpu, ref StorageBuffer buffer, int bytes, bool indirect)
    {
        if (buffer != null && buffer.SizeInBytes >= bytes) return;
        long before = GC.GetAllocatedBytesForCurrentThread();
        buffer?.Dispose();
        buffer = new StorageBuffer(gpu, Math.Max(bytes * 3 / 2, 4096), dynamic: true, indirect);
        PoolGrowth.Since(before);
    }
}
