using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CodexECS;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using CodexEngine.Lighting;

namespace CodexEngine.Rendering;

/// <summary>
/// The frame's local lights for Shaders/LocalLights.inc.slang, culled into clusters on the GPU (Forward+). The view
/// frustum is cut into columns, rows and depth slices, and each cluster lists the lights that reach it, so a pixel
/// finds its cluster from its world position and loops over those lights alone, however many the level or the frame
/// holds. Lights may move, appear and vanish every frame: gather them with <see cref="Begin"/>, <see cref="Add"/>
/// and <see cref="Collect"/>, then call <see cref="Build"/> for the view about to be drawn and <see cref="Bind"/> for
/// each effect that draws in it. A second view of the same frame (a mirror, a reflection probe's face) calls
/// <see cref="Build"/> again before its own draws.
/// <para>
/// <see cref="Build"/> keeps the lights the view sees (nearest for their range first, up to the capacity), writes
/// their table and view-space bounds to storage buffers, and dispatches Shaders/LightCulling.slang, one thread per
/// cluster, which writes the lists the lit effects read. The CPU does no per-cluster work.
/// </para>
/// </summary>
public sealed class ClusteredLights : IDisposable
{
    public const int Columns = 16, Rows = 9, Slices = 24;
    /// <summary>The most lights a cluster can list. A cluster more lights reach keeps the ones nearest for their range.</summary>
    public const int MaxPerCluster = 16;

    // Storage buffers (LocalLights.inc.slang): the light table at four float4s a light (binding 2), the lists at
    // four float4s a cluster (binding 3, written by LightCulling.slang) and the lights' bounds for the culling
    // (binding 4). A list names the lights outside the baked lighting first and then, as negative numbers, the baked
    // ones, so a surface that already has baked light stops at the first of those.
    const int TableBinding = 2, ListBinding = 3, BoundsBinding = 4;
    const int ClusterCount = Columns * Rows * Slices, CullGroup = 64;
    // Slack on a light's radius, for what the cluster bounds leave out: a projection offset by a sub-pixel jitter.
    const float Slack = 1.01f;

    struct Gathered
    {
        public Vector3 Position, Color, Direction;
        public float Range, OuterCos, ConeScale, ShadowChannel, Radius;
        public bool Baked, CastsShadows;
        public long Key;
    }

    struct Seen
    {
        // The bounding sphere and the light itself in view space: x, y and the depth along the view axis.
        public Vector3 Bound, At;
        public float Radius, InverseRangeSquared;
        public int X0, X1, Y0, Y1, Z0, Z1;
        public bool Baked;
    }

    sealed class Source(EcsWorld world)
    {
        public readonly FilterRows<LocalLight> Lights = world.Filter().With<LocalLight>().Without<LightFlash>().Build(false).Rows<LocalLight>();
        public readonly FilterRows<LocalLight, LightFlash> Flashes = world.Filter().With<LocalLight>().With<LightFlash>().Build(false).Rows<LocalLight, LightFlash>();
        public readonly long Tag = Interlocked.Increment(ref tags) << 32;
    }

    static long tags;

    readonly GraphicsDevice gpu;
    readonly Vector4[] table, bounds;
    readonly StorageBuffer tableBuffer, boundsBuffer, listBuffer;
    readonly Effect cull;
    readonly EffectParameter cullView, cullCounts;
    readonly int capacity, perCluster;
    readonly ConditionalWeakTable<EcsWorld, Source> sources = new();
    readonly BoundingFrustum frustum = new(Matrix.Identity);
    Gathered[] gathered = new Gathered[64];
    (float Order, int Index)[] order = new (float, int)[64];
    readonly Seen[] seen;
    readonly int[] seenSource;
    readonly int[] shadowSlots;
    int gatheredCount, seenCount;
    Matrix viewProjection = Matrix.Identity;

    /// <summary>
    /// Where the depth slices begin and end, in world units from the eye. Everything nearer shares the first
    /// slice and everything farther the last, so lights are still found there, only less finely.
    /// </summary>
    public float Near { get; set; } = .5f;
    public float Far { get; set; } = 250;

    /// <summary>
    /// Where the picture's zero lies in the world (<c>RenderOrigin</c> of SurfaceInterface.inc.slang; zero: at the world's own). Set it
    /// before <see cref="Build"/>, whose view then counts from there, as do the places the shaders ask about. Lights are added, and
    /// <see cref="Describe"/>d, in the world.
    /// </summary>
    public Vector3 RenderOrigin { get; set; }

    /// <summary>Lights in the view the last <see cref="Build"/> sorted.</summary>
    public int Visible => seenCount;

    /// <summary>
    /// Leaves the clusters empty, for a view that no light should reach: a menu's preview, a view drawn before the
    /// frame's lights are known. <see cref="Bind"/> then binds nothing lit.
    /// </summary>
    public void BuildEmpty() { seenCount = 0; calls.Took(Built); }

    const uint Begun = 1, Built = 2;
    Frame.CallOrder calls;

    /// <param name="capacity">The most lights one view can hold. Past it the view keeps the nearest for their range.</param>
    /// <param name="perCluster">The most lights one cluster lists, up to <see cref="MaxPerCluster"/>.</param>
    public ClusteredLights(GraphicsDevice gpu, int capacity = 256, int perCluster = MaxPerCluster)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        this.gpu = gpu;
        this.capacity = capacity;
        this.perCluster = Math.Clamp(perCluster, 1, MaxPerCluster);
        table = new Vector4[capacity * 4];
        bounds = new Vector4[capacity * 4];
        tableBuffer = new StorageBuffer(gpu, table.Length * 16, true);
        boundsBuffer = new StorageBuffer(gpu, bounds.Length * 16, true);
        listBuffer = new StorageBuffer(gpu, ClusterCount * 4 * 16, false);
        listBuffer.SetData<Vector4>(new Vector4[ClusterCount * 4]);
        using (var stream = typeof(ClusteredLights).Assembly.GetManifestResourceStream("CodexEngine.Rendering.LightCulling.cfx")
            ?? throw new InvalidOperationException("LightCulling.cfx is not embedded in CodexEngine.Rendering"))
        {
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            cull = new Effect(gpu, bytes);
        }
        cullView = cull.Parameters["CullView"];
        cullCounts = cull.Parameters["CullCounts"];
        seen = new Seen[capacity];
        seenSource = new int[capacity];
        shadowSlots = new int[capacity];
    }

    /// <summary>Starts the frame's list of lights.</summary>
    public void Begin() { gatheredCount = 0; calls.Took(Begun, forgets: Built); }

    /// <summary>
    /// Adds one light to the frame. <paramref name="scale"/> dims its colour. <paramref name="key"/> names the
    /// light from frame to frame, for what keeps something per light (its shadow map); zero for a light with no
    /// such name.
    /// </summary>
    public void Add(in LocalLight light, float scale = 1, long key = 0)
    {
        if (!(light.Range > 0) || !(scale > 0)) return;
        var color = new Vector3(light.Color.X, light.Color.Y, light.Color.Z) * scale;
        if (color == Vector3.Zero) return;
        if (gatheredCount == gathered.Length) Array.Resize(ref gathered, gatheredCount * 2);
        ref var g = ref gathered[gatheredCount++];
        g.Position = new(light.Position.X, light.Position.Y, light.Position.Z);
        g.Color = color;
        g.Range = light.Range;
        g.Radius = light.Radius;
        g.Baked = (light.Traits & LightTraits.Baked) != 0;
        g.CastsShadows = (light.Traits & LightTraits.CastsShadows) != 0;
        g.ShadowChannel = light.ShadowChannel;
        g.Key = key;
        if ((light.Traits & LightTraits.Spot) != 0)
        {
            float outer = MathF.Cos(MathHelper.ToRadians(light.OuterAngle * .5f));
            float inner = MathF.Cos(MathHelper.ToRadians(light.InnerAngle * .5f));
            g.Direction = new(light.Direction.X, light.Direction.Y, light.Direction.Z);
            g.OuterCos = outer;
            g.ConeScale = 1 / MathF.Max(.001f, inner - outer);
        }
        else { g.Direction = Vector3.Zero; g.OuterCos = -2; g.ConeScale = 1; }
    }

    /// <summary>
    /// Adds every <see cref="LocalLight"/> of a world. A light with a <see cref="LightFlash"/> is dimmed by where
    /// <paramref name="now"/> falls in the flash, and left out once it has ended.
    /// </summary>
    public void Collect(EcsWorld world, float now = 0)
    {
        var source = sources.GetValue(world, static w => new Source(w));
        foreach (var row in source.Lights) Add(in row.Item1, 1, source.Tag | (uint)row.Id);
        foreach (var row in source.Flashes) Add(in row.Item1, row.Item2.Strength(now), source.Tag | (uint)row.Id);
    }

    /// <summary>
    /// Culls the frame's lights into the clusters of one view on the GPU. <paramref name="view"/> and
    /// <paramref name="projection"/> are that view's own. Call it outside a pass that is drawing: the culling is a
    /// compute dispatch. <paramref name="jobs"/> is no longer used (the clusters are filled on the GPU).
    /// </summary>
    public void Build(Matrix view, Matrix projection, JobScheduler jobs = null)
    {
        calls.After(Begun, "ClusteredLights.Build", "Begin");
        calls.Took(Built);
        viewProjection = view * projection;
        frustum.Matrix = viewProjection;
        float near = MathF.Max(Near, 1e-3f), far = MathF.Max(Far, near * 2);
        float slicesPerOctave = Slices / MathF.Log2(far / near);

        // The lights this view sees, nearest for their range first: past the capacity the far ones are left out.
        int candidates = 0;
        var eye = Matrix.Invert(view).Translation;
        if (order.Length < gatheredCount) order = new (float, int)[gathered.Length];
        for (int i = 0; i < gatheredCount; i++)
        {
            ref readonly var g = ref gathered[i];
            var at = g.Position - RenderOrigin;
            if (frustum.Intersects(new BoundingSphere(at, g.Range)))
                order[candidates++] = (Vector3.Distance(at, eye) - g.Range, i);
        }
        if (candidates > capacity) Array.Sort(order, 0, candidates);
        seenCount = Math.Min(candidates, capacity);
        for (int i = 0; i < seenCount; i++)
        {
            int source = order[i].Index;
            ref readonly var g = ref gathered[source];
            seenSource[i] = source;
            ref var s = ref seen[i];
            var place = g.Position - RenderOrigin;
            s.At = ToView(place, in view, in projection);
            s.InverseRangeSquared = 1 / (g.Range * g.Range);
            s.Baked = g.Baked;
            // A spot is bounded by the sphere around its cone, which is smaller than the one around its range.
            Vector3 centre = place; float radius = g.Range;
            if (g.OuterCos > .7072f) { radius = g.Range / (2 * g.OuterCos * g.OuterCos); centre += g.Direction * radius; }
            else if (g.OuterCos > 0) { radius = g.Range * MathF.Sqrt(1 - g.OuterCos * g.OuterCos); centre += g.Direction * (g.Range * g.OuterCos); }
            radius *= Slack;
            s.Bound = ToView(centre, in view, in projection);
            s.Radius = radius;
            Extent(s.Bound.X, s.Bound.Z, radius, projection.M11, Columns, out s.X0, out s.X1);
            Extent(s.Bound.Y, s.Bound.Z, radius, projection.M22, Rows, out s.Y0, out s.Y1);
            s.Z0 = SliceOf(s.Bound.Z - radius, near, slicesPerOctave);
            s.Z1 = SliceOf(s.Bound.Z + radius, near, slicesPerOctave);
            int slot = i * 4;
            bounds[slot] = new Vector4(s.Bound, radius);
            bounds[slot + 1] = new Vector4(s.At, s.InverseRangeSquared);
            bounds[slot + 2] = new Vector4(s.X0, s.X1, s.Y0, s.Y1);
            bounds[slot + 3] = new Vector4(s.Z0, s.Z1, s.Baked ? 1 : 0, 0);
            table[slot] = new Vector4(place, s.InverseRangeSquared);
            // What the light needs beyond its place and colour: 1 to 4 for a shadow mask channel, 8 for a cone.
            // A real-time shadow adds 16 (SetShadowSlot). Below 8 a pixel reads two texels and is done. The size of
            // the source rides above those, in steps of 1/64, so it needs no texel of its own.
            table[slot + 1] = new Vector4(g.Color, Math.Clamp(g.ShadowChannel, -1, 3) + 1 + (g.OuterCos > -1 ? 8 : 0)
                + 32 * MathF.Round(Math.Clamp(g.Radius, 0, 16) * 64));
            table[slot + 2] = new Vector4(g.Direction, g.OuterCos);
            table[slot + 3] = new Vector4(g.ConeScale, shadowSlots[i] = -1, 0, 0);
        }
        if (seenCount == 0) return;
        gridInfo = new Vector4(Columns, Rows, Slices, slicesPerOctave);
        texelInfo = new Vector4(0, 0, 0, 1 / near);
        uploaded = false;

        boundsBuffer.SetData<Vector4>(bounds.AsSpan(0, seenCount * 4));
        cullView.SetValue(new Vector4(1 / projection.M11, 1 / projection.M22, near, far / near));
        cullCounts.SetValue(new Vector4(seenCount, perCluster, 0, 0));
        gpu.SetStorageBuffer(BoundsBinding, boundsBuffer);
        gpu.SetStorageBuffer(ListBinding, listBuffer);
        cull.CurrentTechnique.Passes[0].Dispatch((ClusterCount + CullGroup - 1) / CullGroup);
    }

    Vector4 gridInfo, texelInfo;
    bool uploaded = true;

    /// <summary>
    /// Names the shadow map a light of the last <see cref="Build"/> reads (LocalShadows.inc.slang), or -1 for none.
    /// <paramref name="index"/> counts the view's lights as <see cref="Visible"/> does.
    /// </summary>
    public void SetShadowSlot(int index, int slot)
    {
        if (shadowSlots[index] == slot) return;
        int row = index * 4;
        ref float kind = ref table[row + 1].W;
        if (shadowSlots[index] >= 0) kind -= 16;
        if (slot >= 0) kind += 16;
        shadowSlots[index] = slot;
        table[row + 3].Y = slot;
        uploaded = false;
    }

    /// <summary>One light of the last <see cref="Build"/>, for whoever hands out shadow maps.</summary>
    public void Describe(int index, out Vector3 position, out float range, out Vector3 direction, out float outerCos,
        out bool castsShadows, out long key)
    {
        ref readonly var g = ref gathered[seenSource[index]];
        position = g.Position; range = g.Range; direction = g.Direction; outerCos = g.OuterCos;
        castsShadows = g.CastsShadows; key = g.Key;
    }

    /// <summary>Whether a light of the last <see cref="Build"/> has its shadow in a baked shadow mask.</summary>
    public bool HasShadowMask(int index) => gathered[seenSource[index]].ShadowChannel >= 0;

    static Vector3 ToView(Vector3 world, in Matrix view, in Matrix projection)
    {
        var v = Vector3.Transform(world, view);
        // Depth along the view axis is the w the projection gives the point, whatever its handedness.
        return new Vector3(v.X, v.Y, v.X * projection.M14 + v.Y * projection.M24 + v.Z * projection.M34 + projection.M44);
    }

    // The columns (or rows) a sphere can touch: the tangents from the eye to its circle in the plane of one screen
    // axis and the view axis. A tangent that passes behind the eye leaves that side open.
    static void Extent(float centre, float depth, float radius, float scale, int count, out int first, out int last)
    {
        float lo = -1, hi = 1, l2 = centre * centre + depth * depth;
        if (l2 > radius * radius)
        {
            float t = MathF.Sqrt(l2 - radius * radius);
            float below = depth * t + radius * centre, above = depth * t - radius * centre;
            if (below > 0) lo = (centre * t - radius * depth) / below * scale;
            if (above > 0) hi = (centre * t + radius * depth) / above * scale;
        }
        first = Math.Clamp((int)MathF.Floor((lo * .5f + .5f) * count), 0, count - 1);
        last = Math.Clamp((int)MathF.Floor((hi * .5f + .5f) * count), 0, count - 1);
    }

    static int SliceOf(float depth, float near, float slicesPerOctave) =>
        depth <= near ? 0 : Math.Clamp((int)MathF.Floor(MathF.Log2(depth / near) * slicesPerOctave), 0, Slices - 1);

    /// <summary>
    /// Gives an effect that includes Shaders/LocalLights.inc.slang the clusters of the last <see cref="Build"/>.
    /// An effect without that include is left alone. The light table and the lists are bound on the device, for
    /// the draws that follow.
    /// </summary>
    public void Bind(Effect effect)
    {
        var p = effect.Parameters;
        var lights = p["ClusterLights"];
        if (lights == null) return;
        calls.After(Built, "ClusteredLights.Bind", "Build since the last Begin");
        if (!uploaded && seenCount > 0) { tableBuffer.SetData<Vector4>(table.AsSpan(0, seenCount * 4)); uploaded = true; }
        gpu.SetStorageBuffer(TableBinding, tableBuffer);
        gpu.SetStorageBuffer(ListBinding, listBuffer);
        p["ClusterView"].SetValue(viewProjection);
        p["ClusterGrid"].SetValue(gridInfo);
        p["ClusterTexel"].SetValue(texelInfo);
        lights.SetValue((float)seenCount);
    }

    public void Dispose()
    {
        cull.Dispose();
        tableBuffer.Dispose();
        boundsBuffer.Dispose();
        listBuffer.Dispose();
    }
}
