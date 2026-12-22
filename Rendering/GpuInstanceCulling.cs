using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// GPU-driven instanced drawing with culling on the GPU. The CPU writes every instance of the frame once (an instance
/// vertex stream whose elements start with the world matrix's four rows, XNA row-vector order) and describes how they
/// are drawn: groups (one model each: a model-space bounding sphere and a run of instances, <see cref="AddGroup"/>),
/// views (the camera, each shadow cascade: a view-projection whose clip volume is what a view keeps,
/// <see cref="SetView"/>) and, per group and view, its indexed draws (one per surface, <see cref="AddDraw"/>).
/// <see cref="Cull"/> then dispatches Shaders/InstanceCulling.slang: Reset puts the indirect draws back to what the CPU
/// wrote with no instances, and Cull, one thread per instance, tests the instance's sphere (centre transformed, radius
/// scaled by the largest axis scale) against each view the group is drawn in and copies the instance into that view's
/// run of the group in <see cref="Output"/>, counting it into every draw of the group. An instance may carry a world-space
/// sphere of its own (<see cref="SetInstanceBounds"/>), or never be culled. The draws then read
/// <see cref="Output"/> as their instance stream from <see cref="OutputOffset"/> and draw with
/// <see cref="GraphicsDevice.DrawIndexedInstancedIndirect"/> at <see cref="ArgumentOffset"/>: no instance count goes
/// back to the CPU.
/// <para>
/// Occlusion: a group added as occluded (<see cref="AddGroup"/>) is also tested in view 0 against a
/// <see cref="DepthPyramid"/> (<see cref="SetOcclusion"/>): an instance whose sphere stood wholly behind the pyramid's
/// picture, by the view and projection that picture was drawn with, is left out of view 0. With an earlier frame's
/// pyramid an instance coming out from behind something shows one frame late; a sphere reaching past that picture's
/// edges or to its eye's plane, and an infinite one, is never occluded.
/// </para>
/// <para>
/// One call for many draws: a draw may be put in a run (<see cref="AddDraw"/>); the draws of a run lie one after another in
/// <see cref="Arguments"/> (<see cref="Run"/>), whatever groups and views they came from, and with
/// <see cref="AbsoluteInstances"/> each names its own first instance, so one multi-draw takes the whole run with
/// <see cref="Output"/> bound from its start. A view may leave out what an earlier one holds whole
/// (<see cref="SetHolding"/>, <see cref="SetHeldBy"/>): a shadow cascade's casters wholly inside a finer cascade.
/// </para>
/// <para>
/// The order of the visible instances within a draw is the order the GPU threads reached them, which may differ from
/// frame to frame (only see-through instances drawn over each other would show it). Like <see cref="ClusteredLights"/>,
/// cull before the frame's first render pass: a dispatch ends the current pass. Dispatches end with a full barrier,
/// which also makes the written draws visible to the indirect read. Buffers grow to the largest frame and are kept.
/// </para>
/// </summary>
public sealed class GpuInstanceCulling : IDisposable
{
    /// <summary>The most views one <see cref="Cull"/> tests (InstanceCulling.slang MAX_VIEWS).</summary>
    public const int MaxViews = 8;
    /// <summary>The most instances one <see cref="Cull"/> takes (64 threads a workgroup, 65535 workgroups).</summary>
    public const int MaxInstances = 64 * 65535;
    const int GroupWords = 24, DrawWords = 5, Threads = 64;
    // Storage bindings of InstanceCulling.slang (and DepthPyramid.Binding, 12, while occluding); ClusteredLights uses 2 to 4.
    const int SourceBinding = 5, GroupOfBinding = 6, GroupsBinding = 7, TemplateBinding = 8, ArgumentsBinding = 9, OutputBinding = 10,
        BoundsBinding = 11;

    readonly GraphicsDevice gpu;
    readonly VertexDeclaration declaration;
    readonly int stride;
    readonly Effect effect;
    readonly EffectPass reset, cull;
    readonly EffectParameter planesParameter, countsParameter, layoutParameter, holdParameter, heldByParameter;
    readonly bool columns;
    readonly EffectParameter occlusionView, occlusionProjection, occlusionInfo, occlusionLevels;
    readonly Vector4[] levelTable = new Vector4[DepthPyramid.MaxLevels];
    DepthPyramid pyramid;
    readonly Vector4[] planes = new Vector4[MaxViews * 6], holdPlanes = new Vector4[MaxViews * 4], heldBy = new Vector4[MaxViews];

    uint[] groupWords = new uint[GroupWords * 64];
    uint[] groupOf = new uint[1024];
    Vector4[] bounds = new Vector4[1024];
    uint[] template = new uint[DrawWords * 256], ordered = new uint[(DrawWords + 1) * 256];
    // Per draw its run, group and view, then its place in the drawn order; per run its first place and draws.
    (int Run, int Group, int View)[] drawOf = new (int, int, int)[256];
    int[] placed = new int[256], runFirst = new int[16], runCount = new int[16];
    int runs;
    int groups, draws, views, covered, end, lastGroup = -1, lastView = -1;
    StorageBuffer groupBuffer, groupOfBuffer, boundsBuffer, templateBuffer, arguments;
    VertexBuffer output;
    int run;

    /// <param name="instance">The instance stream's declaration: a multiple of 16 bytes, starting with the world matrix's rows.</param>
    /// <param name="columns">The stream starts with the three columns of a 3x4 affine matrix instead (each with its translation in w).</param>
    public GpuInstanceCulling(GraphicsDevice gpu, VertexDeclaration instance, bool columns = false)
    {
        this.columns = columns;
        this.gpu = gpu ?? throw new ArgumentNullException(nameof(gpu));
        declaration = instance ?? throw new ArgumentNullException(nameof(instance));
        if (instance.VertexStride < 64 || instance.VertexStride % 16 != 0)
            throw new ArgumentException("An instance must be a multiple of 16 bytes and hold at least the world matrix.", nameof(instance));
        stride = instance.VertexStride / 16;
        using (var stream = typeof(GpuInstanceCulling).Assembly.GetManifestResourceStream("CodexEngine.Rendering.InstanceCulling.cfx")
            ?? throw new InvalidOperationException("InstanceCulling.cfx is not embedded in CodexEngine.Rendering"))
        {
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            effect = new Effect(gpu, bytes);
        }
        reset = effect.Techniques["Reset"].Passes[0];
        cull = effect.Techniques["Cull"].Passes[0];
        planesParameter = effect.Parameters["CullPlanes"];
        countsParameter = effect.Parameters["CullCounts"];
        layoutParameter = effect.Parameters["CullLayout"];
        holdParameter = effect.Parameters["HoldPlanes"];
        heldByParameter = effect.Parameters["HeldBy"];
        occlusionView = effect.Parameters["OcclusionView"];
        occlusionProjection = effect.Parameters["OcclusionProjection"];
        occlusionInfo = effect.Parameters["OcclusionInfo"];
        occlusionLevels = effect.Parameters["OcclusionLevels"];
    }

    /// <summary>Views of the frame being described.</summary>
    public int Views => views;
    /// <summary>Indirect draws described so far.</summary>
    public int Draws => draws;
    /// <summary>Each draw's first instance is its group's place in <see cref="Output"/>, which is then bound from its start (needs the
    /// device's drawIndirectFirstInstance); otherwise it is 0 and the stream is bound at <see cref="OutputOffset"/>.</summary>
    public bool AbsoluteInstances;
    /// <summary>The indirect draws <see cref="Cull"/> wrote (<see cref="ArgumentOffset"/>).</summary>
    public StorageBuffer Arguments => arguments;
    /// <summary>The culled instances: per view a run of the input's length, each group's visible instances from its first.</summary>
    public VertexBuffer Output => output;

    /// <summary>Starts describing a frame of <paramref name="viewCount"/> views (1 to <see cref="MaxViews"/>).</summary>
    public void Begin(int viewCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(viewCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(viewCount, MaxViews);
        views = viewCount;
        groups = draws = covered = end = runs = 0;
        lastGroup = lastView = -1;
        pyramid = null;
        Array.Clear(heldBy);
    }

    /// <summary>The volume whose instances a view holds whole (those with their sphere wholly inside it): four planes facing
    /// inward (normal, distance). Views named by <see cref="SetHeldBy"/> leave them out.</summary>
    public void SetHolding(int view, ReadOnlySpan<Vector4> inward)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint) view, (uint) views, nameof(view));
        ArgumentOutOfRangeException.ThrowIfNotEqual(inward.Length, 4, nameof(inward));
        inward.CopyTo(holdPlanes.AsSpan(view * 4, 4));
        heldBy[view].Y = 1;
    }

    /// <summary>The earlier views (a bit each) whose held instances this view does not draw.</summary>
    public void SetHeldBy(int view, uint earlier)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint) view, (uint) views, nameof(view));
        if (earlier >> view != 0) throw new ArgumentException("A view leaves out only what earlier views hold.", nameof(earlier));
        heldBy[view].X = earlier;
    }

    /// <summary>
    /// The depth pyramid the occluded groups are tested against in view 0 this frame (null: none). <see cref="Begin"/>
    /// clears it.
    /// </summary>
    public void SetOcclusion(DepthPyramid depth) => pyramid = depth;

    /// <summary>A view's clip volume, from its view-projection (Direct3D clip space: 0 to w in depth).</summary>
    public void SetView(int view, in Matrix viewProjection)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(view);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(view, views);
        ref readonly var m = ref viewProjection;
        int at = view * 6;
        planes[at] = Plane(m.M14 + m.M11, m.M24 + m.M21, m.M34 + m.M31, m.M44 + m.M41);   // left
        planes[at + 1] = Plane(m.M14 - m.M11, m.M24 - m.M21, m.M34 - m.M31, m.M44 - m.M41);   // right
        planes[at + 2] = Plane(m.M14 + m.M12, m.M24 + m.M22, m.M34 + m.M32, m.M44 + m.M42);   // bottom
        planes[at + 3] = Plane(m.M14 - m.M12, m.M24 - m.M22, m.M34 - m.M32, m.M44 - m.M42);   // top
        planes[at + 4] = Plane(m.M13, m.M23, m.M33, m.M43);   // near
        planes[at + 5] = Plane(m.M14 - m.M13, m.M24 - m.M23, m.M34 - m.M33, m.M44 - m.M43);   // far
    }

    static Vector4 Plane(float x, float y, float z, float w)
    {
        float length = MathF.Sqrt(x * x + y * y + z * z);
        return length > 0 ? new Vector4(x, y, z, w) / length : new Vector4(0, 0, 0, 1);
    }

    /// <summary>
    /// A group: its bounding sphere in model space and its instances, <paramref name="count"/> from <paramref name="first"/>
    /// in the stream <see cref="Cull"/> reads. The groups cover the stream from its start, each instance once. When
    /// <paramref name="occluded"/>, its instances are also occlusion culled in view 0 (<see cref="SetOcclusion"/>): opaque
    /// groups whose instances' spheres hold all they draw. Returns its index.
    /// </summary>
    public int AddGroup(in BoundingSphere local, int first, int count, bool occluded = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        int g = groups++;
        if (groupWords.Length < groups * GroupWords) Array.Resize(ref groupWords, groupWords.Length * 2);
        var words = groupWords.AsSpan(g * GroupWords, GroupWords);
        words.Clear();
        words[0] = BitConverter.SingleToUInt32Bits(local.Center.X);
        words[1] = BitConverter.SingleToUInt32Bits(local.Center.Y);
        words[2] = BitConverter.SingleToUInt32Bits(local.Center.Z);
        words[3] = BitConverter.SingleToUInt32Bits(local.Radius);
        words[4] = (uint) first;
        words[5] = (uint) count;
        words[6] = occluded ? 1u : 0u;
        int last = first + count;
        if (groupOf.Length < last) Array.Resize(ref groupOf, Math.Max(last, groupOf.Length * 2));
        if (bounds.Length < last) Array.Resize(ref bounds, Math.Max(last, bounds.Length * 2));
        groupOf.AsSpan(first, count).Fill((uint) g);
        bounds.AsSpan(first, count).Fill(new Vector4(0, 0, 0, -1));
        covered += count;
        end = Math.Max(end, last);
        return g;
    }

    /// <summary>
    /// Gives one instance (of a group already added) a world-space sphere of its own instead of its group's sphere
    /// transformed: a body whose pose reaches past the model's bounds. A radius of <see cref="float.PositiveInfinity"/>
    /// is never culled.
    /// </summary>
    public void SetInstanceBounds(int instance, in BoundingSphere world)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint) instance, (uint) end, nameof(instance));
        bounds[instance] = new Vector4(world.Center, Math.Max(0, world.Radius));
    }

    /// <summary>
    /// An indexed draw of a group in a view (a surface: <paramref name="indexCount"/> indices from <paramref name="firstIndex"/>,
    /// <paramref name="vertexOffset"/> added to each). A group's draws in one view are added one after another. Returns the
    /// draw's index (<see cref="ArgumentOffset"/>). With <paramref name="run"/>s, a draw's place in <see cref="Arguments"/> is
    /// <see cref="PlaceOf"/>: run after run, each in the order added.
    /// </summary>
    public int AddDraw(int group, int view, int indexCount, int firstIndex, int vertexOffset = 0, int run = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(run);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint) group, (uint) groups, nameof(group));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint) view, (uint) views, nameof(view));
        int at = group * GroupWords + 8 + view * 2;
        if (groupWords[at + 1] == 0) groupWords[at] = (uint) draws;
        else if (group != lastGroup || view != lastView)
            throw new InvalidOperationException("A group's draws in one view must be added one after another.");
        groupWords[at + 1]++;
        lastGroup = group; lastView = view;
        int d = draws++;
        if (template.Length < draws * DrawWords) Array.Resize(ref template, template.Length * 2);
        int t = d * DrawWords;
        template[t] = (uint) indexCount;
        template[t + 1] = 0;
        template[t + 2] = (uint) firstIndex;
        template[t + 3] = (uint) vertexOffset;
        template[t + 4] = 0;
        if (drawOf.Length < draws) Array.Resize(ref drawOf, drawOf.Length * 2);
        drawOf[d] = (run, group, view);
        runs = Math.Max(runs, run + 1);
        return d;
    }

    /// <summary>A run's draws in <see cref="Arguments"/>, after <see cref="Cull"/>.</summary>
    public (int First, int Count) Run(int run) => run < runs ? (runFirst[run], runCount[run]) : (0, 0);

    /// <summary>A draw's place in <see cref="Arguments"/> after <see cref="Cull"/>: its index unless runs were given.</summary>
    public int PlaceOf(int draw) => placed[draw];

    /// <summary>Puts the draws in order, run after run, and writes them and each one's place for the shader.</summary>
    void Order()
    {
        if (runFirst.Length < runs) { Array.Resize(ref runFirst, runs * 2); Array.Resize(ref runCount, runs * 2); }
        if (placed.Length < draws) Array.Resize(ref placed, drawOf.Length);
        if (ordered.Length < draws * (DrawWords + 1)) Array.Resize(ref ordered, drawOf.Length * (DrawWords + 1));
        Array.Clear(runCount, 0, runs);
        for (int d = 0; d < draws; d++) runCount[drawOf[d].Run]++;
        for (int r = 0, at = 0; r < runs; r++) { runFirst[r] = at; at += runCount[r]; runCount[r] = 0; }
        for (int d = 0; d < draws; d++)
        {
            var (r, group, view) = drawOf[d];
            int place = placed[d] = runFirst[r] + runCount[r]++;
            template.AsSpan(d * DrawWords, DrawWords).CopyTo(ordered.AsSpan(place * DrawWords));
            if (AbsoluteInstances) ordered[place * DrawWords + 4] = (uint) OutputOffset(group, view);
            ordered[draws * DrawWords + d] = (uint) place;
        }
    }

    /// <summary>The byte offset of a draw in <see cref="Arguments"/>.</summary>
    public static int ArgumentOffset(int draw) => draw * GraphicsDevice.IndexedIndirectStride;

    /// <summary>Where a group's instances in a view start in <see cref="Output"/> (in instances: a vertex offset).</summary>
    public int OutputOffset(int group, int view) => view * run + (int) groupWords[group * GroupWords + 4];

    /// <summary>
    /// Culls the frame's instances (<paramref name="source"/>, written by the CPU, the groups' runs in it) into
    /// <see cref="Output"/> and writes the draws' instance counts into <see cref="Arguments"/>. False when there was nothing
    /// to draw (no groups or draws), and then nothing was dispatched.
    /// </summary>
    public bool Cull(VertexBuffer source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (draws == 0 || end == 0) return false;
        if (covered != end) throw new InvalidOperationException("The groups must cover the instance stream from its start, each instance once.");
        if (end > MaxInstances) throw new InvalidOperationException($"At most {MaxInstances} instances are culled at once.");
        if (source.VertexDeclaration.VertexStride != declaration.VertexStride || source.VertexCount < end)
            throw new ArgumentException("The source must have the culler's instance layout and hold every group's instances.", nameof(source));
        run = end;
        Order();
        Grow(ref groupBuffer, groups * GroupWords * 4, dynamic: true, indirect: false);
        Grow(ref groupOfBuffer, end * 4, dynamic: true, indirect: false);
        Grow(ref boundsBuffer, end * 16, dynamic: true, indirect: false);
        Grow(ref templateBuffer, draws * (DrawWords + 1) * 4, dynamic: true, indirect: false);
        Grow(ref arguments, draws * DrawWords * 4, dynamic: false, indirect: true);
        int needed = views * run;
        if (output == null || output.VertexCount < needed)
        {
            output?.Dispose();
            output = new VertexBuffer(gpu, declaration, Math.Max(needed * 3 / 2, 1024), BufferUsage.None);
        }
        groupBuffer.SetData<uint>(groupWords.AsSpan(0, groups * GroupWords));
        groupOfBuffer.SetData<uint>(groupOf.AsSpan(0, end));
        boundsBuffer.SetData<Vector4>(bounds.AsSpan(0, end));
        templateBuffer.SetData<uint>(ordered.AsSpan(0, draws * (DrawWords + 1)));
        planesParameter.SetValue(planes);
        countsParameter.SetValue(new Vector4(end, views, stride, draws * DrawWords));
        layoutParameter.SetValue(new Vector4(run, columns ? 1 : 0, 0, 0));
        holdParameter.SetValue(holdPlanes);
        heldByParameter.SetValue(heldBy);
        bool occluding = pyramid is { Valid: true };
        if (occluding)
        {
            occlusionView.SetValue(pyramid.View);
            occlusionProjection.SetValue(pyramid.Projection);
            occlusionInfo.SetValue(new Vector4(pyramid.Width, pyramid.Height, pyramid.Levels, 1));
            pyramid.LevelTable.CopyTo(levelTable);
            occlusionLevels.SetValue(levelTable);
            gpu.SetStorageBuffer(DepthPyramid.Binding, pyramid.Buffer);
        }
        else occlusionInfo.SetValue(Vector4.Zero);

        gpu.SetStorageBuffer(SourceBinding, source);
        gpu.SetStorageBuffer(GroupOfBinding, groupOfBuffer);
        gpu.SetStorageBuffer(GroupsBinding, groupBuffer);
        gpu.SetStorageBuffer(TemplateBinding, templateBuffer);
        gpu.SetStorageBuffer(ArgumentsBinding, arguments);
        gpu.SetStorageBuffer(OutputBinding, output);
        gpu.SetStorageBuffer(BoundsBinding, boundsBuffer);
        reset.Dispatch((draws * DrawWords + Threads - 1) / Threads);
        cull.Dispatch((end + Threads - 1) / Threads);
        // Nothing else reads these bindings; unbound, they hold no buffer that a later resize disposes.
        for (int binding = SourceBinding; binding <= BoundsBinding; binding++) gpu.SetStorageBuffer(binding, (StorageBuffer) null);
        if (occluding) gpu.SetStorageBuffer(DepthPyramid.Binding, (StorageBuffer) null);
        return true;
    }

    void Grow(ref StorageBuffer buffer, int bytes, bool dynamic, bool indirect)
    {
        if (buffer != null && buffer.SizeInBytes >= bytes) return;
        int size = Math.Max(bytes * 3 / 2, 256);
        buffer?.Dispose();
        buffer = new StorageBuffer(gpu, size, dynamic, indirect);
    }

    public void Dispose()
    {
        effect.Dispose();
        groupBuffer?.Dispose();
        groupOfBuffer?.Dispose();
        boundsBuffer?.Dispose();
        templateBuffer?.Dispose();
        arguments?.Dispose();
        output?.Dispose();
    }
}
