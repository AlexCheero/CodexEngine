using System.Runtime.InteropServices;
using CodexEngine.Diagnostics;
using CodexEngine.Rendering.Frame;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>What <see cref="MaterialDraws"/> draws.</summary>
public enum MaterialPass
{
    /// <summary>The solid surfaces, into the scene and the surface target beside it.</summary>
    Opaque,
    /// <summary>Those seen through, over what is behind: in the order they were added.</summary>
    Glass,
    /// <summary>The depth of what casts, into a shadow map.</summary>
    Shadow
}

/// <summary>
/// The draws of a pass with materials: surfaces are added, sorted by effect and mesh, and drawn as one where only their materials, places
/// and tweaks differ. The stock passes have one each; a game's own pass may as well:
/// <code>
/// draws.Begin(frame, MaterialPass.Opaque, frame.View * frame.Jittered);
/// for (...) draws.Add(in item);
/// draws.End();
/// </code>
/// It leaves out surfaces without a material, which are <see cref="StaticMeshRenderer"/>'s. The raster and blend state are the caller's.
/// </summary>
public sealed class MaterialDraws : IDisposable
{
    /// <summary>As MaterialPasses.inc.slang reads it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Instance
    {
        public Vector4 WorldX, WorldY, WorldZ, Tint, Glow, Custom;
        public int Row, Motion;
        public float Fade;
        public int Spare;
    }

    struct Surface
    {
        public StaticMeshRenderer.Batch Mesh;
        public Material Material;
        public int Span, Item;
        public byte Refuses;
    }

    static int turns;
    Surface[] surfaces = new Surface[256];
    ulong[] keys = new ulong[256];
    int[] order = new int[256];
    Instance[] instances = new Instance[256];
    DrawItem[] items = new DrawItem[64];
    int count, itemCount, turn;
    StorageBuffer buffer;
    GraphicsDevice gpu;
    FrameContext frame;
    MaterialPass pass;
    Matrix viewProjection;
    bool uploaded;

    /// <summary>How many draws and surfaces the last pass had.</summary>
    public int Draws { get; private set; }
    public int Surfaces => count;

    /// <summary>A number for a pass, by which an effect knows whether it has its light.</summary>
    internal static int NextTurn() => ++turns;

    /// <summary>The next pass. <see cref="FrameContext.Materials"/> must be there.</summary>
    public void Begin(FrameContext frame, MaterialPass pass, in Matrix viewProjection)
    {
        this.frame = frame; this.pass = pass; this.viewProjection = viewProjection;
        gpu = frame.Gpu; turn = NextTurn();
        // (what was drawn last is let go of, or a mesh taken off would be held here)
        Array.Clear(surfaces, 0, count); Array.Clear(items, 0, itemCount);
        count = itemCount = Draws = 0;
        uploaded = false;
    }

    /// <summary>Adds the surfaces of a mesh that have a material and belong to the pass; returns how many.</summary>
    public int Add(in DrawItem item)
    {
        var set = item.Materials;
        if (set == null) return 0;
        int first = count;
        var spans = item.Mesh.Spans;
        // (one seen through as a whole is drawn over what is behind it with all its surfaces)
        bool whole = item.Opacity < 1;
        for (int i = 0; i < spans.Length; i++)
        {
            if (set.Of(spans[i].Slot) is not { } material) continue;
            if (pass switch { MaterialPass.Opaque => material.SeenThrough || whole, MaterialPass.Glass => !material.SeenThrough && !whole, _ => !material.CastsShadows }) continue;
            if (count == surfaces.Length) Grow();
            order[count] = count;
            byte refuses = (byte)(pass == MaterialPass.Opaque && frame.Decals != null ? material.RefusesDecals ? 255 : item.Refuses : 0);
            keys[count] = KeyOf(material, refuses, item.Mesh.Number, i);
            surfaces[count++] = new Surface { Mesh = item.Mesh, Material = material, Span = i, Item = itemCount, Refuses = refuses };
        }
        if (count == first) return 0;
        if (itemCount == items.Length) { long before = GC.GetAllocatedBytesForCurrentThread(); Array.Resize(ref items, itemCount * 2); PoolGrowth.Since(before); }
        items[itemCount++] = item;
        return count - first;
    }

    /// <summary>What goes together comes together: by effect, decals, the material where it has an effect of its own, mesh and surface.</summary>
    internal static ulong KeyOf(Material material, byte refuses, int mesh, int span) =>
        (ulong)((material.Effect?.Number ?? 0) & 0x3f) << 58 | (ulong)refuses << 50 | (ulong)(material.Effect != null ? material.Row & 0x3fff : 0) << 36
        | (ulong)(uint)(mesh & 0xffffff) << 12 | (uint)(span & 0xfff);

    void Grow()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        int size = count * 2;
        Array.Resize(ref surfaces, size); Array.Resize(ref keys, size); Array.Resize(ref order, size); Array.Resize(ref instances, size);
        PoolGrowth.Since(before);
    }

    /// <summary>Draws all that was added.</summary>
    public void End()
    {
        if (count == 0) return;
        if (pass != MaterialPass.Glass) Array.Sort(keys, order, 0, count);
        Draw(0, count);
    }

    /// <summary>Draws some of what was added, by their places among it, after the last was: for a pass that draws other things between. (<see cref="MaterialPass.Glass"/>, whose order is kept.)</summary>
    internal void Draw(int first, int number)
    {
        if (number == 0) return;
        if (!uploaded) Upload();
        var library = frame.Materials;
        library.Bind();
        gpu.SetStorageBuffer(MaterialLibrary.InstanceBinding, buffer);
        byte refuses = 0;
        for (int at = first, end = first + number; at < end;)
        {
            ref readonly var one = ref surfaces[order[at]];
            int run = at + 1;
            while (run < end && Together(in one, in surfaces[order[run]])) run++;
            var effect = one.Material.Effect ?? library.Stock;
            library.Light(effect, frame, in viewProjection, pass != MaterialPass.Shadow, turn);
            if (one.Material.Effect != null)
            {
                MaterialEffect.Set(one.Material.Values, library);
                // (what is drawn over the scene may fade out where it cuts into it; without perspective there is no depth to go by)
                effect.SeeDepth(pass == MaterialPass.Glass && frame.Perspective ? frame.Occlusion?.Surfaces : null);
            }
            if (one.Refuses != refuses) { refuses = one.Refuses; gpu.DepthStencilState = DecalReceivers.Refusing(refuses); }
            effect.InstanceBase.SetValue((float)at);
            var technique = pass switch { MaterialPass.Shadow => effect.Shadow, MaterialPass.Glass => effect.Glass, _ => frame.NumbersObjects ? effect.Moving : effect.Opaque };
            effect.Effect.CurrentTechnique = technique;
            gpu.SetVertexBuffer(one.Mesh.Vertices); gpu.Indices = one.Mesh.Indices;
            technique.Passes[0].Apply();
            var span = one.Mesh.Spans[one.Span];
            gpu.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, one.Mesh.Vertices.VertexCount, span.Start, span.Primitives, run - at);
            if (one.Material.Effect != null) effect.SeeDepth(null);
            Draws++;
            at = run;
        }
        if (refuses != 0) gpu.DepthStencilState = DepthStencilState.Default;
        gpu.SetStorageBuffer(MaterialLibrary.InstanceBinding, (StorageBuffer)null);
        library.Release();
    }

    static bool Together(in Surface a, in Surface b) => a.Mesh == b.Mesh && a.Span == b.Span && a.Refuses == b.Refuses
        && a.Material.Effect == b.Material.Effect && (a.Material.Effect == null || a.Material == b.Material);

    void Upload()
    {
        for (int i = 0; i < count; i++)
        {
            ref readonly var one = ref surfaces[order[i]];
            instances[i] = InstanceOf(in items[one.Item], one.Material.Row, in frame.TweakOf(items[one.Item].Tweak));
        }
        MergedDraws.Fit(gpu, ref buffer, count * Marshal.SizeOf<Instance>(), indirect: false);
        buffer.SetData<Instance>(instances.AsSpan(0, count));
        uploaded = true;
    }

    internal static Instance InstanceOf(in DrawItem item, int row, in Runtime.Entities.MaterialTweak tweak)
    {
        ref readonly var w = ref item.World;
        var c = tweak.Color; var e = tweak.Emissive; var own = tweak.Custom;
        return new Instance
        {
            WorldX = new(w.M11, w.M21, w.M31, w.M41), WorldY = new(w.M12, w.M22, w.M32, w.M42), WorldZ = new(w.M13, w.M23, w.M33, w.M43),
            Tint = new(item.Tint.X * c.X, item.Tint.Y * c.Y, item.Tint.Z * c.Z, item.Opacity), Glow = new(e.X, e.Y, e.Z, tweak.Roughness),
            Custom = new(own.X, own.Y, own.Z, own.W), Row = row, Motion = item.Motion, Fade = item.Fade,
        };
    }

    public void Dispose() { buffer?.Dispose(); buffer = null; }
}
