using System.Runtime.InteropServices;
using CodexEngine.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering.Impostors;

/// <summary>A body to draw as cards, but for its pose.</summary>
public struct ImpostorBody
{
    public Matrix World;
    /// <summary>The game's own four numbers: they reach its fragment stage as they are (<c>ImpostorCard.look</c>): a tint, a flash, a wound.</summary>
    public Vector4 Look;
    /// <summary>How much of it is there; the game's fragment stage dithers by it. The renderer only carries it.</summary>
    public float Fade;
    /// <summary>Its number among what moves (<see cref="ObjectMotion"/>), 0 for none.</summary>
    public float Number;
    /// <summary>The regions that are not drawn, a bit each (<see cref="ImpostorPart.Regions"/>).</summary>
    public ulong Hide;

    public ImpostorBody(in Matrix world, float fade = 1) { World = world; Fade = fade; }
}

/// <summary>One card, as Shaders/Impostors.inc.slang reads it (<c>ImpostorInstance</c>).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct ImpostorInstance : IVertexType
{
    /// <summary>From the body to the world, for column vectors; from the segment to the world where <see cref="Pose"/> names no joint.</summary>
    public Vector4 X, Y, Z;
    /// <summary>In the pose atlas: the row, another row, the other's share, the joint; a joint below 0: posed already.</summary>
    public Vector4 Pose;
    public Vector4 Sphere;
    /// <summary>The first picture's corner, the step to the next, the used part of it: texels.</summary>
    public Vector4 Tile;
    /// <summary>Lift, fade, number, 0.</summary>
    public Vector4 State;
    public Vector4 Look;
    /// <summary>The hidden regions, 24 each.</summary>
    public Vector2 Hide;

    public static readonly VertexDeclaration Layout = new(
        new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
        new VertexElement(16, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 2),
        new VertexElement(32, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 3),
        new VertexElement(48, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 4),
        new VertexElement(64, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 5),
        new VertexElement(80, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 6),
        new VertexElement(96, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 7),
        new VertexElement(112, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 8),
        new VertexElement(128, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 9));
    readonly VertexDeclaration IVertexType.VertexDeclaration => Layout;
}

/// <summary>
/// Draws distant bodies as cards that face the eye, one for each rigid piece, with an effect of the game's that includes
/// Shaders/Impostors.inc.slang (or the engine's Impostors.cfx). A pose comes from a palette on the CPU or from rows of the game's pose
/// atlas, so a far crowd keeps moving and the fallen keep lying as they fell. Each pass: <c>Add</c> what it shows, <see cref="Draw"/>.
/// Allocates nothing once its lists have grown (<see cref="PoolGrowth"/>). Main thread.
/// </summary>
public sealed class ImpostorRenderer : IDisposable
{
    readonly GraphicsDevice gpu;
    readonly EffectParameter albedo, normalDepth, surface, emission, atlas, toward;
    readonly VertexBuffer quad;
    readonly IndexBuffer indices;
    readonly Texture2D black;
    readonly VertexBufferBinding[] bindings = new VertexBufferBinding[2];
    readonly List<ImpostorModel> waiting = [];
    readonly List<(ImpostorModel Model, int First, int Count)> drawn = [];
    DynamicVertexBuffer buffer;
    ImpostorInstance[] staging = [];
    Effect Effect { get; }

    /// <summary>Cards of the last <see cref="Draw"/>.</summary>
    public int Drawn { get; private set; }

    public ImpostorRenderer(GraphicsDevice gpu, Effect effect)
    {
        this.gpu = gpu; Effect = effect;
        var p = effect.Parameters;
        albedo = p["ImpostorAlbedo"] ?? throw new ArgumentException("The effect does not include Impostors.inc.slang.", nameof(effect));
        normalDepth = p["ImpostorNormalDepth"]; surface = p["ImpostorSurface"]; emission = p["ImpostorEmission"]; atlas = p["ImpostorAtlas"]; toward = p["ImpostorToward"];
        (quad, indices) = Quad(gpu);
        black = new Texture2D(gpu, 1, 1); black.SetData(new[] { new Color(0, 0, 0, 255) });
    }

    /// <summary>Corners from (-1, -1) to (1, 1).</summary>
    internal static (VertexBuffer, IndexBuffer) Quad(GraphicsDevice gpu)
    {
        var corners = new VertexBuffer(gpu, new VertexDeclaration(new VertexElement(0, VertexElementFormat.Vector2, VertexElementUsage.Position, 0)), 4, BufferUsage.WriteOnly);
        corners.SetData(new Vector2[] { new(-1, -1), new(1, -1), new(-1, 1), new(1, 1) });
        var indices = new IndexBuffer(gpu, IndexElementSize.SixteenBits, 6, BufferUsage.WriteOnly);
        indices.SetData(new ushort[] { 0, 1, 2, 1, 3, 2 });
        return (corners, indices);
    }

    /// <summary>The cards look at this place.</summary>
    public void Eye(Vector3 eye) => toward.SetValue(new Vector4(eye, 0));
    /// <summary>The cards look along the sun's light, for its shadow map: the direction toward the sun.</summary>
    public void Sun(Vector3 direction) => toward.SetValue(new Vector4(direction, 1));

    /// <summary>
    /// A part posed by rows of the pose atlas that the effect reads: <paramref name="row"/>, and <paramref name="otherShare"/> of
    /// <paramref name="other"/>. The atlas holds what the model's segments are bound to: skinning matrices where their Bind is identity,
    /// and only then.
    /// </summary>
    public void Add(ImpostorModel model, int part, in ImpostorBody body, float row, float other = 0, float otherShare = 0)
    {
        var (first, count) = model.Parts[part];
        var cards = Room(model, count);
        int written = 0;
        for (int i = first; i < first + count; i++)
        {
            ref readonly var s = ref model.Segments[i];
            if ((s.Regions & ~body.Hide) == 0) continue;
            ref var card = ref cards[written++];
            Fill(ref card, s, body);
            Rows(ref card, body.World);
            card.Pose = new(row, other, otherShare, s.Joint);
        }
        model.Queued += written;
    }

    /// <summary>A part posed by a palette of three rows a joint, as <see cref="SkinnedPose.Pack(in Matrix, Span{Vector4}, int)"/> makes them.</summary>
    public void Add(ImpostorModel model, int part, in ImpostorBody body, ReadOnlySpan<Vector4> palette)
    {
        var cards = Room(model, model.Parts[part].Count);
        model.Queued += Write(model, part, body, palette, cards);
    }

    /// <summary>
    /// The cards of a part into a place of the caller's, for bodies that lie still: kept in a vertex buffer of <see cref="ImpostorInstance.Layout"/>
    /// they are drawn by <see cref="DrawKept"/> and cost nothing more. Returns how many were written: hidden pieces have none.
    /// </summary>
    public static int Write(ImpostorModel model, int part, in ImpostorBody body, ReadOnlySpan<Vector4> palette, Span<ImpostorInstance> cards)
    {
        var (first, count) = model.Parts[part];
        int written = 0;
        for (int i = first; i < first + count; i++)
        {
            ref readonly var s = ref model.Segments[i];
            if ((s.Regions & ~body.Hide) == 0) continue;
            int j = s.Joint * 3;
            var a = palette[j]; var b = palette[j + 1]; var c = palette[j + 2];
            var joint = new Matrix(a.X, b.X, c.X, 0, a.Y, b.Y, c.Y, 0, a.Z, b.Z, c.Z, 0, a.W, b.W, c.W, 1);
            ref var card = ref cards[written++];
            Fill(ref card, s, body);
            Rows(ref card, s.Bind * joint * body.World);
            card.Pose = new(0, 0, 0, -1);
        }
        return written;
    }

    static void Fill(ref ImpostorInstance card, in ImpostorSegment s, in ImpostorBody body)
    {
        card.Sphere = new(s.Center, s.Radius);
        card.Tile = new(s.X, s.Y, s.Stride, s.Size);
        card.State = new(s.Lift, body.Fade, body.Number, 0);
        card.Look = body.Look;
        card.Hide = new(body.Hide & 0xFFFFFF, body.Hide >> 24 & 0xFFFFFF);
    }

    static void Rows(ref ImpostorInstance card, in Matrix m)
    {
        card.X = new(m.M11, m.M21, m.M31, m.M41);
        card.Y = new(m.M12, m.M22, m.M32, m.M42);
        card.Z = new(m.M13, m.M23, m.M33, m.M43);
    }

    Span<ImpostorInstance> Room(ImpostorModel model, int count)
    {
        if (model.Owner != this)
        {
            if (model.Queued > 0) throw new InvalidOperationException("The body waits to be drawn by another renderer.");
            model.Owner = this;
        }
        if (model.Queue.Length < model.Queued + count)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            int size = Math.Max(64, Math.Max(model.Queued + count, model.Queue.Length * 2));
            Array.Resize(ref model.Queue, size);
            PoolGrowth.Since(before, Math.Max(PoolGrowth.Most, (size + 1L) * ImpostorInstance.Layout.VertexStride));
        }
        if (model.Queued == 0 && !waiting.Contains(model)) waiting.Add(model);
        return model.Queue.AsSpan(model.Queued, count);
    }

    /// <summary>Forgets what was added and not drawn.</summary>
    public void Clear()
    {
        foreach (var m in waiting) m.Queued = 0;
        waiting.Clear();
    }

    /// <summary>
    /// Draws what was added since the last time and forgets it. The caller has set the effect's own parameters (its matrices, lights and
    /// pose atlas) and <see cref="Eye"/> or <see cref="Sun"/>; blending and depth are its too. <paramref name="before"/>: called before
    /// each model's cards, to bind what is the model's own (its pose atlas); keep the delegate, a new one each frame is garbage.
    /// </summary>
    public void Draw(EffectTechnique technique, Action<ImpostorModel> before = null)
    {
        int total = 0;
        foreach (var m in waiting) total += m.Queued;
        Drawn = total;
        drawn.Clear();
        if (total == 0) { waiting.Clear(); return; }
        if (buffer == null || buffer.VertexCount < total)
        {
            long since = GC.GetAllocatedBytesForCurrentThread();
            int size = Math.Max(1024, total * 3 / 2);
            buffer?.Dispose();
            buffer = new DynamicVertexBuffer(gpu, ImpostorInstance.Layout, size, BufferUsage.WriteOnly);
            staging = new ImpostorInstance[size];
            PoolGrowth.Since(since, Math.Max(PoolGrowth.Most, (size + 64L) * ImpostorInstance.Layout.VertexStride));
        }
        int at = 0;
        foreach (var m in waiting) { Array.Copy(m.Queue, 0, staging, at, m.Queued); at += m.Queued; }
        buffer.SetData(staging, 0, total, SetDataOptions.Discard);
        at = 0;
        foreach (var m in waiting)
        {
            if (m.Queued == 0) continue;
            before?.Invoke(m);
            Batch(m, technique, buffer, at, m.Queued);
            drawn.Add((m, at, m.Queued));
            at += m.Queued;
            m.Queued = 0;
        }
        waiting.Clear();
    }

    /// <summary>
    /// Draws the cards of the last <see cref="Draw"/> again, for another pass that shows the same bodies: another <see cref="Eye"/> or
    /// <see cref="Sun"/>, another technique, nothing uploaded. Their models must still be alive.
    /// </summary>
    public void Again(EffectTechnique technique, Action<ImpostorModel> before = null)
    {
        foreach (var (model, first, count) in drawn)
        {
            before?.Invoke(model);
            Batch(model, technique, buffer, first, count);
        }
    }

    /// <summary>Draws <paramref name="count"/> cards from <paramref name="first"/> on, of one model, that <see cref="Write"/> made and the caller keeps.</summary>
    public void DrawKept(ImpostorModel model, EffectTechnique technique, VertexBuffer cards, int first, int count)
    {
        if (count > 0) Batch(model, technique, cards, first, count);
    }

    void Batch(ImpostorModel model, EffectTechnique technique, VertexBuffer cards, int first, int count)
    {
        var c = model.Channels;
        albedo.SetValue(c[0]); normalDepth.SetValue(c[1]); surface?.SetValue(c[2]); emission?.SetValue(c.Length > 3 ? c[3] : black);
        atlas.SetValue(new Vector4(model.Width, model.Height, model.Rows, model.Levels - 1));
        gpu.RasterizerState = RasterizerState.CullNone;
        gpu.Indices = indices;
        bindings[0] = new(quad, 0, 0); bindings[1] = new(cards, first, 1);
        gpu.SetVertexBuffers(bindings);
        Effect.CurrentTechnique = technique;
        technique.Passes[0].Apply();
        gpu.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, 4, 0, 2, count);
    }

    public void Dispose() { Clear(); quad.Dispose(); indices.Dispose(); black.Dispose(); buffer?.Dispose(); }
}
