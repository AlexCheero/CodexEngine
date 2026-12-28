using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering.Impostors;

/// <summary>Triangles of one material in an <see cref="ImpostorPart"/>.</summary>
public sealed class ImpostorSurface
{
    /// <summary>Its indices: the first and how many.</summary>
    public int Start, Count;
    /// <summary>As it is displayed; null: white.</summary>
    public Texture2D Texture;
    public Vector3 Tint = Vector3.One;
    /// <summary>Texels less opaque than this are holes; 0: none are.</summary>
    public float Cutoff;
    /// <summary>A map in the game's own order, null: black. The four rows below say what is read out of it: x, y and z times its red,
    /// green and blue, and w added.</summary>
    public Texture2D Mask;
    public Vector4 Metalness, Smoothness, Occlusion = new(0, 0, 0, 1);
    /// <summary>The share of the albedo it gives off as light.</summary>
    public Vector4 Glow;
}

/// <summary>
/// What is pictured together and drawn by its number: a whole body, a garment, a garment in one colourway. A skinned mesh in its bind
/// pose; parts may share arrays.
/// </summary>
public sealed class ImpostorPart
{
    public Vector3[] Positions, Normals;
    public Vector2[] Uvs;
    /// <summary>Each vertex's <see cref="ImpostorSplit.Dominant"/> joint. A triangle goes where its first corner does.</summary>
    public int[] Joints;
    public int[] Indices;
    public ImpostorSurface[] Surfaces;
    /// <summary>Multiplies the albedo, a vertex each, or null.</summary>
    public Vector3[] Gains;
    /// <summary>
    /// The region of the body each vertex lies in, 0 to 47, or -1; or null. An instance names regions that are not drawn
    /// (<see cref="ImpostorBody.Hide"/>): the skin under what is worn over it.
    /// </summary>
    public int[] Regions;
    /// <summary>See <see cref="ImpostorSegment.Lift"/>.</summary>
    public float Lift;
    /// <summary>How far the surface is drawn into itself (metres), so that what lies under something else does not rim it.</summary>
    public float Shrink;
}

/// <summary>How a body is pictured.</summary>
public sealed class ImpostorSettings
{
    /// <summary>Rows of views; there are <see cref="ImpostorViews.Columns"/> columns.</summary>
    public int Rows = 8;
    /// <summary>A picture's side in texels, for the largest segment; smaller ones take less, by <see cref="TexelsPerMetre"/>.</summary>
    public int MostTexels = 32, LeastTexels = 8;
    /// <summary>0: every segment takes <see cref="MostTexels"/>.</summary>
    public float TexelsPerMetre = 48;
    /// <summary>The atlases' longest side. Where the pictures do not fit they get smaller, together.</summary>
    public int MostAtlas = 4096;
    /// <summary>
    /// Smaller copies for cards that are smaller on the screen than their pictures: sides are then powers of two. Without: any side
    /// from 4 texels, for pictures no larger than they are ever seen.
    /// </summary>
    public bool Levels = true;
    /// <summary>Segments of a smaller radius (metres) get no card: buttons, eyes.</summary>
    public float LeastRadius = .02f;
    /// <summary>The share of a texel that must be covered to be there, of a solid surface and of one with holes (hair is sparse).</summary>
    public float Cover = .45f, SparseCover = .15f;
}

/// <summary>
/// Takes a body's pictures from its mesh: every segment from every view, each drawn finer and brought down, with its surroundings
/// filled in so that filtering finds no black. One for each device, kept for as long as bodies are taken; main thread, outside a frame's passes.
/// </summary>
public sealed class ImpostorCapture : IDisposable
{
    const int MostDraws = 8192;
    const int Fine = 3;   // ImpostorCapture.slang says the same

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct Vertex : IVertexType
    {
        public Vector3 Position, Normal;
        public Vector2 Uv;
        public Vector4 GainRegion;
        public static readonly VertexDeclaration Layout = new(
            new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
            new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
            new VertexElement(24, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
            new VertexElement(32, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1));
        VertexDeclaration IVertexType.VertexDeclaration => Layout;
    }

    sealed class Job
    {
        public int Part;
        public ImpostorSegment Segment;
        public List<int>[] Triangles;   // by the part's surfaces
    }

    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly EffectParameter middle, right, up, toward, map, mask, cutoff, tint, metalness, smoothness, occlusion, glow, shrink, side, views, cover;
    readonly EffectParameter[] sources = new EffectParameter[4];
    readonly Texture2D white, black;
    readonly VertexBuffer quad;
    readonly IndexBuffer quadIndices;

    public ImpostorCapture(GraphicsDevice gpu)
    {
        this.gpu = gpu;
        using (var stream = typeof(ImpostorCapture).Assembly.GetManifestResourceStream("CodexEngine.Rendering.ImpostorCapture.cfx")
            ?? throw new InvalidOperationException("CodexEngine.Rendering was built without ImpostorCapture.cfx."))
        {
            var code = new byte[stream.Length];
            stream.ReadExactly(code);
            effect = new Effect(gpu, code);
        }
        var p = effect.Parameters;
        middle = p["Middle"]; right = p["Right"]; up = p["Up"]; toward = p["Toward"]; map = p["Map"]; mask = p["Mask"]; cutoff = p["Cutoff"]; tint = p["Tint"];
        metalness = p["Metalness"]; smoothness = p["Smoothness"]; occlusion = p["Occlusion"]; glow = p["Glow"]; shrink = p["Shrink"];
        side = p["Side"]; views = p["Views"]; cover = p["Cover"];
        for (int i = 0; i < 4; i++) sources[i] = p["Source" + i];
        white = new Texture2D(gpu, 1, 1); white.SetData(new[] { Color.White });
        black = new Texture2D(gpu, 1, 1); black.SetData(new[] { new Color(0, 0, 0, 255) });
        (quad, quadIndices) = ImpostorRenderer.Quad(gpu);
    }

    /// <summary>
    /// The pictures of <paramref name="parts"/>, cut by <paramref name="split"/>. The cards are placed by skinning matrices (the
    /// segments' <see cref="ImpostorSegment.Bind"/> is identity). The device's targets, buffers and states are left changed.
    /// </summary>
    public ImpostorModel Take(IReadOnlyList<ImpostorPart> parts, ImpostorSplit split, ImpostorSettings settings = null)
    {
        settings ??= new();
        if (settings.Rows is < 1 or > 64) throw new ArgumentException($"{settings.Rows} rows of views.", nameof(settings));
        var jobs = new List<Job>();
        var ranges = new (int First, int Count)[parts.Count];
        bool glows = false;
        for (int p = 0; p < parts.Count; p++)
        {
            int first = jobs.Count;
            Cut(p, parts[p], split, settings, jobs);
            ranges[p] = (first, jobs.Count - first);
            foreach (var s in parts[p].Surfaces) glows |= s.Glow != Vector4.Zero;
        }
        if (jobs.Count == 0) throw new ArgumentException("Nothing to picture.", nameof(parts));
        var (width, height, least) = Place(jobs, settings);
        int levels = settings.Levels ? Math.Max(1, System.Numerics.BitOperations.Log2((uint)least) - 1) : 1;   // the last one's pictures are 4 texels
        int channels = glows ? 4 : 3;

        var flat = Targets(width, height, channels, false);
        RenderTarget2D[] fine = null;
        var vertices = new VertexBuffer[parts.Count];
        try
        {
            gpu.SetVertexBuffer(null);
            for (int i = 0; i < 32; i++) gpu.Textures[i] = null;
            Bind(flat);
            gpu.Clear(ClearOptions.Target, Color.Transparent, 1, 0);
            var pause = new Color[1];
            int since = 0;
            foreach (var job in jobs)
            {
                // A wardrobe is tens of thousands of draws: handed to the device a share at a time, not as one endless frame.
                if (since > MostDraws) { gpu.SetRenderTarget(null); black.GetData(pause); since = 0; }
                since += ImpostorViews.Columns * settings.Rows * job.Triangles.Length;
                int size = job.Segment.Size, w = ImpostorViews.Columns * size * Fine, h = settings.Rows * size * Fine;
                if (fine == null || fine[0].Width != w)
                {
                    Release(fine);
                    fine = null; fine = Targets(w, h, 4, true);
                }
                vertices[job.Part] ??= Upload(parts[job.Part]);
                Draw(job, parts[job.Part], vertices[job.Part], fine, settings.Rows);
                bool sparse = false;
                for (int s = 0; s < job.Triangles.Length; s++) sparse |= job.Triangles[s].Count > 0 && parts[job.Part].Surfaces[s].Cutoff > 0;
                side.SetValue((float)size);
                views.SetValue(new Vector2(ImpostorViews.Columns, settings.Rows));
                cover.SetValue(Math.Clamp(sparse ? settings.SparseCover : settings.Cover, .01f, .99f));
                Copy(channels == 4 ? "ResolveGlow" : "Resolve", fine, flat, new Viewport(job.Segment.X, job.Segment.Y, ImpostorViews.Columns * size, settings.Rows * size));
            }
            var segments = jobs.Select(j => j.Segment).ToArray();
            if (levels == 1) { var taken = flat; flat = null; return new(width, height, settings.Rows, 1, segments, ranges, taken); }
            // Into targets with levels last, all at once: a target's levels are made anew each time it is left.
            var chained = Targets(width, height, channels, false, true);
            try { Copy(channels == 4 ? "ChainGlow" : "Chain", flat, chained, new Viewport(0, 0, width, height)); gpu.SetRenderTarget(null); }
            catch { Release(chained); throw; }
            return new(width, height, settings.Rows, levels, segments, ranges, chained);
        }
        finally
        {
            gpu.SetRenderTarget(null);
            gpu.SetVertexBuffer(null); gpu.Indices = null;
            map.SetValue((Texture2D)null); mask.SetValue((Texture2D)null);
            Release(fine); Release(flat);
            foreach (var v in vertices) v?.Dispose();
        }
    }

    static void Cut(int number, ImpostorPart part, ImpostorSplit split, ImpostorSettings settings, List<Job> jobs)
    {
        if (part.Normals.Length != part.Positions.Length || part.Uvs.Length != part.Positions.Length || part.Joints.Length != part.Positions.Length)
            throw new ArgumentException($"Part {number}: its vertices' arrays differ in length.");
        var pieces = new Job[split.Count];
        var carried = new int[split.PieceOf.Length];
        for (int s = 0; s < part.Surfaces.Length; s++)
            for (int t = part.Surfaces[s].Start; t < part.Surfaces[s].Start + part.Surfaces[s].Count; t += 3)
            {
                int joint = part.Joints[part.Indices[t]], piece = split.PieceOf[joint];
                if (pieces[piece] == null)
                {
                    pieces[piece] = new() { Part = number, Triangles = new List<int>[part.Surfaces.Length] };
                    for (int i = 0; i < part.Surfaces.Length; i++) pieces[piece].Triangles[i] = [];
                }
                pieces[piece].Triangles[s].AddRange([part.Indices[t], part.Indices[t + 1], part.Indices[t + 2]]);
                carried[joint]++;
            }
        for (int piece = 0; piece < pieces.Length; piece++)
        {
            if (pieces[piece] is not { } job) continue;
            var low = new Vector3(float.MaxValue); var high = new Vector3(float.MinValue);
            ulong regions = 0;
            foreach (var list in job.Triangles)
                foreach (int i in list)
                {
                    low = Vector3.Min(low, part.Positions[i]); high = Vector3.Max(high, part.Positions[i]);
                    int region = part.Regions?[i] ?? -1;
                    if (region > 47) throw new ArgumentException($"Part {number}: region {region}, 47 is the last.");
                    regions |= region < 0 ? ulong.MaxValue : 1ul << region;
                }
            var center = (low + high) * .5f;
            float radius = 0;
            foreach (var list in job.Triangles) foreach (int i in list) radius = MathF.Max(radius, Vector3.Distance(part.Positions[i], center));
            if (radius < settings.LeastRadius) continue;
            int anchor = split.Anchors?[piece] ?? -1;
            if (anchor < 0)
                for (int j = 0, most = 0; j < carried.Length; j++)
                    if (split.PieceOf[j] == piece && carried[j] > most) { most = carried[j]; anchor = j; }
            job.Segment = new() { Joint = anchor, Center = center, Radius = radius * 1.02f, Bind = Matrix.Identity, Lift = part.Lift, Regions = regions };
            jobs.Add(job);
        }
    }

    /// <summary>Gives each segment its pictures' size and place; the atlas's sides and the smallest picture.</summary>
    static (int Width, int Height, int Least) Place(List<Job> jobs, ImpostorSettings settings)
    {
        int floor = 4, most = Math.Max(floor, settings.MostTexels), small = Math.Clamp(settings.LeastTexels, floor, most);
        for (float share = 1; ; share *= settings.Levels ? .5f : .9f)
        {
            int least = int.MaxValue, widest = 0; bool shrinks = false;
            foreach (var job in jobs)
            {
                float wanted = settings.TexelsPerMetre > 0 ? Math.Clamp(2 * job.Segment.Radius * settings.TexelsPerMetre, small, most) : most;
                int size = Math.Max(floor, (int)(wanted * share));
                // (up to the next power of two, but no larger than asked)
                if (settings.Levels) { size = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)size); while (size > most) size /= 2; }
                shrinks |= size > floor;
                job.Segment.Size = job.Segment.Stride = size;
                least = Math.Min(least, size); widest = Math.Max(widest, size);
            }
            // Rows of blocks, the largest first: their places are then whole steps of their own size, which keeps pictures apart in every level.
            var order = jobs.OrderByDescending(j => j.Segment.Size).ToArray();
            int step = ImpostorViews.Columns * least, bestWidth = 0, bestHeight = 0;
            for (int width = ImpostorViews.Columns * widest; width <= settings.MostAtlas; width += step)
            {
                int height = Shelve(order, width, settings.Rows, false);
                if (height > settings.MostAtlas) continue;
                long area = (long)width * height, best = (long)bestWidth * bestHeight;
                if (bestWidth == 0 || area < best || area == best && Math.Max(width, height) < Math.Max(bestWidth, bestHeight)) (bestWidth, bestHeight) = (width, height);
            }
            if (bestWidth > 0) { Shelve(order, bestWidth, settings.Rows, true); return (bestWidth, bestHeight, least); }
            if (!shrinks) throw new InvalidOperationException($"{jobs.Count} segments do not fit an atlas of {settings.MostAtlas} texels.");
        }
    }

    static int Shelve(Job[] order, int width, int rows, bool keep)
    {
        int x = 0, y = 0, shelf = 0;
        foreach (var job in order)
        {
            int size = job.Segment.Size;
            if (x + ImpostorViews.Columns * size > width) { y += shelf; x = shelf = 0; }
            if (keep) (job.Segment.X, job.Segment.Y) = (x, y);
            x += ImpostorViews.Columns * size; shelf = Math.Max(shelf, rows * size);
        }
        return y + shelf;
    }

    VertexBuffer Upload(ImpostorPart part)
    {
        var data = new Vertex[part.Positions.Length];
        for (int i = 0; i < data.Length; i++)
            data[i] = new() { Position = part.Positions[i], Normal = part.Normals[i], Uv = part.Uvs[i], GainRegion = new(part.Gains?[i] ?? Vector3.One, part.Regions?[i] ?? -1) };
        var buffer = new VertexBuffer(gpu, Vertex.Layout, data.Length, BufferUsage.WriteOnly);
        buffer.SetData(data);
        return buffer;
    }

    void Draw(Job job, ImpostorPart part, VertexBuffer vertices, RenderTarget2D[] fine, int rows)
    {
        Bind(fine);
        gpu.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.Transparent, 1, 0);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.Default; gpu.RasterizerState = RasterizerState.CullNone;
        effect.CurrentTechnique = effect.Techniques["Picture"];
        middle.SetValue(new Vector4(job.Segment.Center, job.Segment.Radius));
        shrink.SetValue(part.Shrink);
        gpu.SetVertexBuffer(vertices);
        int side = job.Segment.Size * Fine;
        for (int s = 0; s < job.Triangles.Length; s++)
        {
            var list = job.Triangles[s];
            if (list.Count == 0) continue;
            var surface = part.Surfaces[s];
            using var indices = new IndexBuffer(gpu, IndexElementSize.ThirtyTwoBits, list.Count, BufferUsage.WriteOnly);
            indices.SetData(list.ToArray());
            gpu.Indices = indices;
            map.SetValue(surface.Texture ?? white); mask.SetValue(surface.Mask ?? black);
            tint.SetValue(surface.Tint); cutoff.SetValue(surface.Cutoff);
            metalness.SetValue(surface.Metalness); smoothness.SetValue(surface.Smoothness); occlusion.SetValue(surface.Occlusion); glow.SetValue(surface.Glow);
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < ImpostorViews.Columns; x++)
                {
                    var d = ImpostorViews.Direction(x, y, rows);
                    ImpostorViews.Basis(d, out var r, out var u);
                    gpu.Viewport = new Viewport(x * side, y * side, side, side);
                    right.SetValue(r); up.SetValue(u); toward.SetValue(d);
                    effect.CurrentTechnique.Passes[0].Apply();
                    gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, part.Positions.Length, 0, list.Count / 3);
                }
            gpu.Indices = null;
        }
    }

    void Copy(string technique, RenderTarget2D[] from, RenderTarget2D[] to, Viewport place)
    {
        Bind(to);
        gpu.Viewport = place;
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
        gpu.SetVertexBuffer(quad); gpu.Indices = quadIndices;
        effect.CurrentTechnique = effect.Techniques[technique];
        for (int i = 0; i < 4; i++) sources[i].SetValue(i < from.Length ? from[i] : black);
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, 4, 0, 2);
        // Left set, they would be read while the next segment is drawn into them.
        for (int i = 0; i < 4; i++) sources[i].SetValue((Texture2D)null);
        for (int i = 0; i < 32; i++) gpu.Textures[i] = null;
    }

    RenderTarget2D[] Targets(int width, int height, int count, bool depth, bool levels = false)
    {
        var made = new RenderTarget2D[count];
        try
        {
            for (int i = 0; i < count; i++)
                made[i] = new(gpu, width, height, levels, SurfaceFormat.Color, depth && i == 0 ? DepthFormat.Depth24 : DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        }
        catch { Release(made); throw; }
        return made;
    }

    void Bind(RenderTarget2D[] targets) => gpu.SetRenderTargets(Array.ConvertAll(targets, t => new RenderTargetBinding(t)));

    static void Release(RenderTarget2D[] targets) { if (targets != null) foreach (var t in targets) t?.Dispose(); }

    public void Dispose()
    {
        effect.Dispose(); white.Dispose(); black.Dispose(); quad.Dispose(); quadIndices.Dispose();
    }
}
