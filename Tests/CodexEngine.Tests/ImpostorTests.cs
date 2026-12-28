using CodexEngine.Diagnostics;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Impostors;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>Distant bodies as cards: the views, the split into rigid pieces, the file, and the picture beside the mesh's own.</summary>
static class ImpostorTests
{
    // ---- a body of three ellipsoids: a red trunk (joint 0), a green head (joint 2, still on the trunk) and a blue arm out to +x (joint 1)

    static readonly (Vector3 Middle, Vector3 Half, Vector3 Color, int Joint)[] Blobs =
    [
        (new(0, 1, 0), new(.3f, .5f, .2f), new(1, .1f, .1f), 0),
        (new(0, 1.7f, .05f), new(.16f, .2f, .18f), new(.1f, 1, .1f), 2),
        (new(.65f, 1.3f, 0), new(.4f, .1f, .1f), new(.15f, .15f, 1), 1),
    ];
    static readonly Vector3 Shoulder = new(.3f, 1.3f, 0);

    static ImpostorPart Body(bool regions = false)
    {
        const int Around = 24, Down = 12;
        List<Vector3> positions = [], normals = [], gains = []; List<int> joints = [], indices = [], marks = [];
        foreach (var (middle, half, color, joint) in Blobs)
        {
            int first = positions.Count;
            for (int j = 0; j <= Down; j++)
                for (int i = 0; i <= Around; i++)
                {
                    float a = i * MathF.Tau / Around, b = j * MathF.PI / Down;
                    var n = new Vector3(MathF.Sin(b) * MathF.Cos(a), MathF.Cos(b), MathF.Sin(b) * MathF.Sin(a));
                    positions.Add(middle + n * half); normals.Add(Vector3.Normalize(n / half)); gains.Add(color); joints.Add(joint); marks.Add(joint);
                    if (i == Around || j == Down) continue;
                    int at = first + j * (Around + 1) + i;
                    indices.AddRange([at, at + 1, at + Around + 1, at + 1, at + Around + 2, at + Around + 1]);
                }
        }
        return new()
        {
            Positions = [.. positions], Normals = [.. normals], Uvs = new Vector2[positions.Count], Gains = [.. gains], Joints = [.. joints], Indices = [.. indices],
            Surfaces = [new() { Count = indices.Count, Smoothness = new(0, 0, 0, .25f) }], Regions = regions ? [.. marks] : null,
        };
    }

    /// <summary>A palette of skinning matrices: the arm turned round the shoulder.</summary>
    static Vector4[] Pose(float arm)
    {
        var rows = new Vector4[9];
        SkinnedPose.Pack(Matrix.Identity, rows, 0);
        SkinnedPose.Pack(Matrix.CreateTranslation(-Shoulder) * Matrix.CreateRotationZ(arm) * Matrix.CreateTranslation(Shoulder), rows, 1);
        SkinnedPose.Pack(Matrix.Identity, rows, 2);
        return rows;
    }

    static ImpostorSplit Split(ImpostorPart body) => ImpostorSplit.FromPoses(body.Positions, body.Joints, [Pose(0), Pose(1), Pose(-1)]);

    static void Throws<T>(Action act, string what) where T : Exception
    {
        try { act(); } catch (T) { return; }
        throw new TestFailure($"{what}: not refused");
    }

    // ---- without a device

    [Test]
    public static void ViewsCoverTheSphere()
    {
        for (int i = 0; i < 500; i++)
        {
            float y = 1 - 2 * (i + .5f) / 500, a = i * 2.39996f, r = MathF.Sqrt(1 - y * y);
            var d = new Vector3(r * MathF.Cos(a), y, r * MathF.Sin(a));
            Check.That(Vector3.Distance(ImpostorViews.Decode(ImpostorViews.Encode(d)), d) < 1e-4f, $"{d} comes back");
            ImpostorViews.Basis(d, out var right, out var up);
            Check.That(MathF.Abs(Vector3.Dot(right, d)) < 1e-4f && MathF.Abs(Vector3.Dot(up, right)) < 1e-4f && MathF.Abs(up.Length() - 1) < 1e-4f, "its axes stand square");
        }
        Check.That(ImpostorViews.Direction(3, 3, 8).Y > .9f && ImpostorViews.Direction(0, 0, 8).Y < -.7f, "the pole is in the middle, its opposite at the corners");
    }

    [Test]
    public static void JointsThatMoveAlikeAreOnePiece()
    {
        var body = Body();
        var split = Split(body);
        Check.That(split.Count == 2 && split.PieceOf[0] == split.PieceOf[2] && split.PieceOf[1] != split.PieceOf[0], "the head stays with the trunk, the arm is its own");
        Check.That(split.Anchors[split.PieceOf[1]] == 1 && split.Anchors[split.PieceOf[0]] is 0 or 2, "each moves with a joint of its own");
        Check.That(ImpostorSplit.FromPoses(body.Positions, body.Joints, [Pose(0), Pose(1)], most: 1).Count == 1, "no more pieces than asked for");
        Check.That(ImpostorSplit.FromPoses(body.Positions, body.Joints, [Pose(0)]).Count == 1, "what never moves is one");
        Throws<ArgumentException>(() => ImpostorSplit.FromPoses(body.Positions, body.Joints, []), "no poses");
    }

    static ImpostorData Small() => new()
    {
        Width = 64, Height = 32, Rows = 4, Levels = 2, Format = SurfaceFormat.Color,
        Segments = [new() { Joint = 3, Center = new(1, 2, 3), Radius = .5f, Bind = Matrix.CreateTranslation(4, 5, 6), Stride = 8, Size = 6, Lift = .01f, Regions = 5 }],
        Parts = [(0, 1), (0, 0)], Channels = [.. Enumerable.Range(1, 3).Select(c => Enumerable.Range(0, (64 * 32 + 32 * 16) * 4).Select(i => (byte)(i * c)).ToArray())],
    };

    [Test]
    public static void TheFileKeepsEverything()
    {
        var data = Small();
        var bytes = new MemoryStream();
        data.Write(bytes);
        var read = ImpostorData.Read(new MemoryStream(bytes.ToArray()));
        Check.That(read.Width == 64 && read.Height == 32 && read.Rows == 4 && read.Levels == 2 && read.Format == SurfaceFormat.Color, "the sizes");
        Check.That(read.Segments.Length == 1 && read.Segments[0].Equals(data.Segments[0]) && read.Parts.SequenceEqual(data.Parts), "the segments and parts");
        Check.That(read.Channels.Length == 3 && read.Channels.Zip(data.Channels).All(p => p.First.AsSpan().SequenceEqual(p.Second)), "the pictures");
        var cut = bytes.ToArray()[..^200];
        Throws<EndOfStreamException>(() => ImpostorData.Read(new MemoryStream(cut)), "one cut short");
        Throws<InvalidDataException>(() => ImpostorData.Read(new MemoryStream(new byte[64])), "one that is something else");
        data.Segments[0].X = 8;
        Throws<InvalidDataException>(data.Check, "a segment outside");
        data = Small();
        Throws<InvalidOperationException>(() => data.Compressed(), "regions are not compressed");
        data.Segments[0].Regions = ulong.MaxValue;
        var packed = data.Compressed();
        packed.Check();
        Check.That(packed.Format == SurfaceFormat.Bc7EXT && packed.Channels[0].Length * 4 == data.Channels[0].Length, "a quarter");
    }

    // ---- with one

    static Effect Stock(GraphicsDevice gpu) => new(gpu, File.ReadAllBytes(Path.Combine(GpuScene.Content, "Impostors.cfx")));

    static readonly Matrix Projection = Matrix.CreatePerspectiveFieldOfView(.42f, 1, 1, 30);
    static Vector3 EyeAt(float turn, float height) => new Vector3(MathF.Sin(turn), height, MathF.Cos(turn)) * 6 + new Vector3(.2f, 1.1f, 0);
    static Matrix Look(Vector3 eye) => Matrix.CreateLookAt(eye, new(.2f, 1.1f, 0), Vector3.Up) * Projection;
    const int Side = 96;

    static Color[] Picture(GraphicsDevice gpu, Action act)
    {
        using var target = GpuLab.Target(Side, Side);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Transparent);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.Default; gpu.RasterizerState = RasterizerState.CullNone;
        act();
        return GpuLab.Pixels(target);
    }

    /// <summary>The mesh itself under the same light (Preview.frag.inc.slang), one part a blob.</summary>
    static Color[] Mesh(GraphicsDevice gpu, Vector4[] pose, Matrix world, Vector3 eye)
    {
        Color[] picture = null;
        GpuSceneExtrasTests.InFolder(folder =>
        {
            var body = Body();
            int each = body.Positions.Length / 3, triangles = body.Indices.Length / 3;
            var sources = Blobs.Select((b, k) => new SkinnedPartSource
            {
                Tint = new(b.Color.X, b.Color.Y, b.Color.Z, 1), Bones = [b.Joint], Bind = [N.Matrix4x4.Identity],
                Positions = [.. body.Positions.Skip(k * each).Take(each).Select(p => p.ToNumerics())], Normals = [.. body.Normals.Skip(k * each).Take(each).Select(p => p.ToNumerics())],
                Uvs = new N.Vector2[each], Joints = new byte[each * 4], Weights = [.. Enumerable.Repeat(N.Vector4.UnitX, each)],
                Indices = [.. body.Indices.Skip(k * triangles).Take(triangles).Select(i => i - k * each)],
            }).ToList();
            string path = Path.Combine(folder, "blobs" + SkinnedModelFile.Extension);
            using (var file = File.Create(path)) SkinnedModelFile.Write(file, ["trunk", "arm", "head"], sources);
            using var surfaces = new StaticMeshRenderer(gpu, Path.Combine(GpuScene.Content, "Surface.cfx"), folder, "StaticYard", "StaticFrame");
            using var skinned = new SkinnedMeshRenderer(gpu, Path.Combine(GpuScene.Content, "Character.cfx"), "AnimatedPreview", "AnimatedFrame");
            var parts = skinned.UploadParts(SkinnedModelFile.Read(path, surfaces, out _), surfaces);
            var bones = Enumerable.Range(0, 3).Select(j => (Matrix)SkinnedPose.Unpack(pose, j).ToFramework()).ToArray();
            picture = Picture(gpu, () => skinned.Draw(parts, bones, world, Look(eye), eye, false));
            foreach (var p in parts) p.Dispose();
        });
        return picture;
    }

    static Matrix ToFramework(this N.Matrix4x4 m) => SkinnedPose.ToFramework(new ReadOnlySpan<N.Matrix4x4>(ref m))[0];

    static Color[] Cards(GraphicsDevice gpu, Effect effect, ImpostorRenderer renderer, ImpostorModel model, Vector4[] pose, in ImpostorBody body, Vector3 eye)
    {
        var copy = body;
        return Picture(gpu, () =>
        {
            effect.Parameters["ViewProjection"].SetValue(Look(eye)); effect.Parameters["EyePosition"].SetValue(eye);
            renderer.Eye(eye);
            renderer.Add(model, 0, copy, pose);
            renderer.Draw(effect.Techniques["ImpostorPreview"]);
        });
    }

    static ImpostorBody At(Matrix world) => new(world) { Look = Vector4.One };

    /// <summary>The share of the pixels either covers that the other covers too, there or a pixel beside, and the mean difference of colour where both do.</summary>
    static (float Shared, float Off) Compare(Color[] a, Color[] b)
    {
        int near = 0, both = 0, any = 0; float off = 0;
        for (int i = 0; i < a.Length; i++)
        {
            bool x = a[i].A > 0, y = b[i].A > 0;
            if (x || y) any++;
            if (x != y && Beside(x ? b : a, i)) near++;
            if (!x || !y) continue;
            near++; both++;
            off += (MathF.Abs(a[i].R - b[i].R) + MathF.Abs(a[i].G - b[i].G) + MathF.Abs(a[i].B - b[i].B)) / 765f;
        }
        return (near / (float)Math.Max(any, 1), off / Math.Max(both, 1));

        static bool Beside(Color[] p, int i)
        {
            for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) if (p[Math.Clamp(i + y * Side + x, 0, p.Length - 1)].A > 0) return true;
            return false;
        }
    }

    [Test(Gpu = true)]
    public static void CardsLookLikeTheMeshFromAllSides()
    {
        var gpu = GpuLab.Device;
        var body = Body();
        using var capture = new ImpostorCapture(gpu);
        using var model = capture.Take([body], Split(body));
        using var effect = Stock(gpu);
        using var renderer = new ImpostorRenderer(gpu, effect);
        Check.That(model.Segments.Length == 2 && model.Levels > 1 && model.Channels.Length == 3, $"{model.Segments.Length} segments, {model.Levels} levels");
        // Turned, moved, stretched unevenly and mirrored too.
        Matrix[] worlds = [Matrix.Identity, Matrix.CreateScale(1.1f, .95f, 1.1f) * Matrix.CreateRotationY(2) * Matrix.CreateTranslation(.1f, .05f, 0), Matrix.CreateScale(-1, 1, 1) * Matrix.CreateTranslation(.4f, 0, 0)];
        int number = 0;
        foreach (var world in worlds)
            foreach (var (turn, height, arm) in new[] { (0f, 0f, 0f), (.7f, .3f, .9f), (2.4f, .8f, -1.1f), (-1.6f, -.4f, .4f), (3.6f, 2.5f, 1.4f) })
            {
                var eye = EyeAt(turn, height); var pose = Pose(arm);
                var mesh = Mesh(gpu, pose, world, eye);
                var cards = Cards(gpu, effect, renderer, model, pose, At(world), eye);
                var (shared, off) = Compare(mesh, cards);
                if (Environment.GetEnvironmentVariable("CODEX_IMPOSTOR_DUMP") is { Length: > 0 } dump) Dump(gpu, Path.Combine(dump, $"blobs{number}.png"), mesh, cards);
                number++;
                Check.That(shared > .98f && off < .07f, $"world {Array.IndexOf(worlds, world)}, eye {turn} {height}, arm {arm}: {shared:0.000} of the outline shared, colours {off:0.000} off");
            }
        Check.That(renderer.Drawn == 2, "two cards");
    }

    internal static void Dump(GraphicsDevice gpu, string path, params Color[][] pictures)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        int side = (int)MathF.Sqrt(pictures[0].Length);
        using var sheet = new Texture2D(gpu, side * pictures.Length, side);
        for (int i = 0; i < pictures.Length; i++) sheet.SetData(0, new Rectangle(i * side, 0, side, side), Array.ConvertAll(pictures[i], c => c.A == 0 ? new Color(60, 60, 60) : new Color(c.R, c.G, c.B)), 0, side * side);
        using var file = File.Create(path);
        sheet.SaveAsPng(file, sheet.Width, sheet.Height);
    }

    [Test(Gpu = true)]
    public static void PosesFromTheAtlasAreThePalettes()
    {
        var gpu = GpuLab.Device;
        var body = Body();
        using var capture = new ImpostorCapture(gpu);
        using var model = capture.Take([body], Split(body));
        using var effect = Stock(gpu);
        using var renderer = new ImpostorRenderer(gpu, effect);
        Vector4[] a = Pose(.2f), b = Pose(.6f), mixed = [.. a.Zip(b, (x, y) => Vector4.Lerp(x, y, .25f))];
        using var poses = new Texture2D(gpu, 9, 2, false, SurfaceFormat.Vector4);
        poses.SetData([.. a, .. b]);
        var eye = EyeAt(.4f, .3f); var world = Matrix.CreateRotationY(.3f);
        var cpu = Cards(gpu, effect, renderer, model, mixed, At(world), eye);
        int told = 0;
        var rows = Picture(gpu, () =>
        {
            effect.Parameters["ViewProjection"].SetValue(Look(eye)); effect.Parameters["EyePosition"].SetValue(eye);
            renderer.Eye(eye);
            renderer.Add(model, 0, At(world), 0, 1, .25f);
            renderer.Draw(effect.Techniques["ImpostorPreview"], m => { effect.Parameters["ImpostorPoses"].SetValue(poses); told += m == model ? 1 : 100; });
        });
        var (shared, off) = Compare(cpu, rows);
        Check.That(shared > .995f && off < .002f && told == 1, $"{shared} shared, {off} off, asked {told} times");
        // Kept cards draw the same, from any place in their buffer.
        var kept = new ImpostorInstance[4];
        int count = ImpostorRenderer.Write(model, 0, At(world), mixed, kept.AsSpan(1));
        using var page = new VertexBuffer(gpu, ImpostorInstance.Layout, 4, BufferUsage.WriteOnly);
        page.SetData(kept);
        var still = Picture(gpu, () => { renderer.Eye(eye); renderer.DrawKept(model, effect.Techniques["ImpostorPreview"], page, 1, count); });
        Check.That(count == 2 && still.AsSpan().SequenceEqual(cpu), "kept cards");
    }

    [Test(Gpu = true)]
    public static void HiddenRegionsAreLeftOut()
    {
        var gpu = GpuLab.Device;
        var body = Body(regions: true);
        using var capture = new ImpostorCapture(gpu);
        using var model = capture.Take([body, body], Split(body));
        using var effect = Stock(gpu);
        using var renderer = new ImpostorRenderer(gpu, effect);
        var eye = EyeAt(0, 0);
        int Count(Color[] p, Func<Color, bool> which) => p.Count(c => c.A > 0 && which(c));
        (int Red, int Green, int Blue) See(ulong hide)
        {
            var p = Cards(gpu, effect, renderer, model, Pose(0), At(Matrix.Identity) with { Hide = hide }, eye);
            return (Count(p, c => c.R > c.G && c.R > c.B), Count(p, c => c.G > c.R && c.G > c.B), Count(p, c => c.B > c.R && c.B > c.G));
        }
        var all = See(0);
        Check.That(all.Red > 200 && all.Green > 50 && all.Blue > 50, $"all of it: {all}");
        var headless = See(1ul << 2);
        Check.That(headless.Green < all.Green / 20 && headless.Red >= all.Red && headless.Blue == all.Blue, $"the head hidden, a part of a segment: {headless}");
        var armless = See(1ul << 1);
        Check.That(armless.Blue == 0 && renderer.Drawn == 1, $"the arm hidden, a whole one: {armless}, {renderer.Drawn} cards");
        Check.That(model.Parts[1] == (2, 2), "the second part's own segments");
        var back = model.Read();
        back.Check();
        using var again = new ImpostorModel(gpu, back);
        var first = Cards(gpu, effect, renderer, model, Pose(0), At(Matrix.Identity), eye);
        Check.That(first.AsSpan().SequenceEqual(Cards(gpu, effect, renderer, again, Pose(0), At(Matrix.Identity), eye)), "read back and made again it is the same");
    }

    [Test(Gpu = true)]
    public static void SmallAndPackedPicturesStillServe()
    {
        var gpu = GpuLab.Device;
        var body = Body();
        body.Surfaces[0].Glow = new(0, 0, 0, .5f);
        using var capture = new ImpostorCapture(gpu);
        using var effect = Stock(gpu);
        using var renderer = new ImpostorRenderer(gpu, effect);
        var eye = EyeAt(.7f, .3f);
        body.Surfaces[0].Glow = Vector4.Zero;
        var mesh = Mesh(gpu, Pose(0), Matrix.Identity, eye);
        // An odd side without levels, in an atlas they must shrink for; then compressed blocks.
        using var tight = capture.Take([body], Split(body), new() { Levels = false, MostTexels = 23, TexelsPerMetre = 0, MostAtlas = 256, Rows = 6 });
        Check.That(tight.Levels == 1 && tight.Width <= 256 && tight.Height <= 256 && tight.Segments.All(s => s.Size is >= 4 and < 23), $"{tight.Width} x {tight.Height}, {tight.Segments[0].Size}");
        var (shared, off) = Compare(mesh, Cards(gpu, effect, renderer, tight, Pose(0), At(Matrix.Identity), eye));
        Check.That(shared > .95f && off < .07f, $"{shared:0.000} of the outline shared, colours {off:0.000} off");
        using var plain = capture.Take([body], Split(body));
        using var packed = new ImpostorModel(gpu, plain.Read().Compressed());
        (shared, off) = Compare(Cards(gpu, effect, renderer, plain, Pose(0), At(Matrix.Identity), eye), Cards(gpu, effect, renderer, packed, Pose(0), At(Matrix.Identity), eye));
        Check.That(shared > .96f && off < .02f, $"compressed: {shared:0.000} shared, {off:0.000} off");
        body.Surfaces[0].Glow = new(0, 0, 0, .5f);
        using var glowing = capture.Take([body], Split(body));
        Check.That(glowing.Channels.Length == 4, "a body that gives off light has a fourth picture");
        var lit = Cards(gpu, effect, renderer, glowing, Pose(0), At(Matrix.Identity), eye);
        Check.That(lit.Sum(c => c.R + c.G + c.B) > 1.2 * mesh.Sum(c => c.R + c.G + c.B), "and it is brighter");
        Throws<InvalidOperationException>(() => capture.Take([body], Split(body), new() { MostAtlas = 16 }), "no room");
    }

    [Test(Gpu = true)]
    public static void TheyStandInTheStockLightAndCastShadows()
    {
        var gpu = GpuLab.Device;
        var body = Body();
        using var capture = new ImpostorCapture(gpu);
        using var model = capture.Take([body], Split(body));
        using var effect = Stock(gpu);
        using var renderer = new ImpostorRenderer(gpu, effect);
        // From the sun: heights of the card's own, nearer toward the sun.
        var sun = Vector3.Normalize(new(.3f, .8f, .5f));
        var from = new Vector3(.2f, 1.1f, 0) + sun * 5;
        var view = Matrix.CreateLookAt(from, new(.2f, 1.1f, 0), Vector3.Up) * Matrix.CreateOrthographic(3, 3, 1, 9);
        using var map = GpuLab.Target(Side, Side, SurfaceFormat.Single);
        gpu.SetRenderTarget(map);
        gpu.Clear(Color.White);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.Default;
        effect.Parameters["ViewProjection"].SetValue(view);
        renderer.Sun(sun);
        renderer.Add(model, 0, At(Matrix.Identity), Pose(0));
        renderer.Draw(effect.Techniques["ImpostorShadow"]);
        var depths = GpuLab.Values(map);
        var there = depths.Where(d => d.X < 1).Select(d => d.X).ToArray();
        Check.That(there.Length > 400, $"{there.Length} texels of shadow");
        // The crown is the nearest thing to the sun: its depth is what the geometry says.
        float crown = Blobs.Max(b => Vector3.Dot(b.Middle, sun) + (b.Half * sun).Length());
        Check.Near(there.Min(), (Vector3.Dot(from, sun) - crown - 1) / 8, .008f, "the nearest depth");
        // In the frame's light it is its own colour, brighter towards the sun; the surface target holds the distance.
        using var scene = GpuLab.Target(Side, Side, SurfaceFormat.HalfVector4); using var second = GpuLab.Target(Side, Side, SurfaceFormat.HalfVector4, DepthFormat.None);
        var eye = EyeAt(0, 0);
        gpu.SetRenderTargets(scene, second);
        gpu.Clear(Color.Transparent);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.Default;
        effect.Parameters["ViewProjection"].SetValue(Look(eye)); effect.Parameters["EyePosition"].SetValue(eye);
        effect.Parameters["SunDirection"].SetValue(new Vector3(0, 0, 1));
        renderer.Eye(eye);
        renderer.Again(effect.Techniques["ImpostorLit"]);   // the cards the shadow was cast by
        Vector4[] front = GpuLab.Values(scene), distance = GpuLab.Values(second);
        var clip = Vector4.Transform(new Vector4(0, 1, .2f, 1), Look(eye));
        Vector4 Chest(Vector4[] p) => GpuLab.Around(p, Side, clip.X / clip.W * .5f + .5f, .5f - clip.Y / clip.W * .5f, 1);
        Check.That(Chest(front).X > .8f && Chest(front).Y < .1f, $"the chest in the sun: {Chest(front)}");
        Check.Near(Chest(distance).W, clip.W, .02f, "its distance");
        // A fade is a share of the dots.
        var half = Cards(gpu, effect, renderer, model, Pose(0), At(Matrix.Identity) with { Fade = .5f }, eye).Count(c => c.A > 0);
        var whole = Cards(gpu, effect, renderer, model, Pose(0), At(Matrix.Identity), eye).Count(c => c.A > 0);
        Check.Near(half / (float)whole, .5f, .06f, "half of it");
    }

    [Test(Gpu = true)]
    public static void AWarmFrameAllocatesNothing()
    {
        var gpu = GpuLab.Device;
        var body = Body();
        using var capture = new ImpostorCapture(gpu);
        using var model = capture.Take([body], Split(body));
        using var effect = Stock(gpu);
        using var renderer = new ImpostorRenderer(gpu, effect);
        using var target = GpuLab.Target(Side, Side);
        var pose = Pose(0); var technique = effect.Techniques["ImpostorPreview"]; var eye = EyeAt(0, 0);
        effect.Parameters["ViewProjection"].SetValue(Look(eye));
        void Frame(int bodies)
        {
            gpu.SetRenderTarget(target);
            renderer.Eye(eye);
            for (int i = 0; i < bodies; i++) renderer.Add(model, 0, At(Matrix.Identity), pose);
            renderer.Draw(technique);
        }
        int over = PoolGrowth.Over;
        for (int i = 0; i < 8; i++) Frame(100);
        GpuLab.Pixels(target);   // the device's own lists of what is under way start again, as they do each frame
        Check.That(renderer.Drawn == 200 && PoolGrowth.Over == over, "200 cards, the growth within its budget");
        for (int i = 0; i < 8; i++) Frame(100);
        GpuLab.Pixels(target);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++) Frame(100);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        gpu.SetRenderTarget(null);
        Check.That(bytes == 0, $"{bytes} bytes in 8 frames");
    }
}
