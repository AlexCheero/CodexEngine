using CodexEngine.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>The renderer's tables, files and numbers that need no device.</summary>
static class RenderingDataTests
{
    static N.Matrix4x4 At(float x, float y = 0, float z = 0) => N.Matrix4x4.CreateTranslation(x, y, z);

    // ---------------------------------------------------------------- what moved
    [Test]
    public static void AnObjectHasANumberWhileItMoves()
    {
        using var motion = new ObjectMotion();
        Mover a = default, b = default;
        void Frame(float x, int expected, string what, bool on = true)
        {
            motion.Begin(on);
            int first = motion.Track(ref a, At(x));
            Check.That(first == expected && motion.Track(ref a, At(x + 1)) == first && motion.Count == expected, $"{what}: {first}, {motion.Count} in all");
        }
        Frame(0, 0, "new"); Frame(1, 1, "moved"); Frame(1, 0, "still"); Frame(2, 1, "moved again"); Frame(500, 0, "put elsewhere"); Frame(501, 1, "and on from there");
        Frame(502, 0, "off", on: false); Frame(503, 0, "nothing known of the frame before"); Frame(504, 1, "on again");
        motion.Begin(); motion.Begin();
        Check.That(motion.Track(ref a, At(505)) == 0, "not drawn the frame before");
        motion.Begin();
        Check.That(motion.Track(ref a, At(506)) == 1 && motion.Track(ref b, At(0)) == 0, "each its own");
        motion.Leap = 1000; motion.Begin();
        Check.That(motion.Track(ref b, At(900)) == 1, "a longer leap may be allowed");
    }

    [Test]
    public static void LooseThingsAreTheNearestOfTheirKind()
    {
        using var motion = new ObjectMotion();
        motion.Begin();
        Check.That(motion.TrackNearest(1, At(0), 2) == 0 && motion.TrackNearest(1, At(5), 2) == 0 && motion.TrackNearest(2, At(1), 2) == 0, "all new");
        motion.Begin();
        Check.That(motion.TrackNearest(1, At(4.5f), 2) == 1, "moved half a metre");
        Check.That(motion.TrackNearest(1, At(4.6f), 2) == 0, "the same one is not taken twice, and the other is too far");
        Check.That(motion.TrackNearest(1, At(0), 2) == 0 && motion.TrackNearest(2, At(1.5f), 2) == 2, "one still, one moved");
        motion.Begin(false);
        Check.That(motion.TrackNearest(1, At(3), 2) == 0, "off");
        motion.Begin();
        Check.That(motion.TrackNearest(1, At(3.1f), 2) == 0, "and forgotten");
        // (more than the first room for them)
        for (int f = 0; f < 2; f++) { motion.Begin(); for (int i = 0; i < 100; i++) Check.That(motion.TrackNearest(7, At(i * 10 + f), 3) == (f == 0 ? 0 : i + 1), $"the {i}th"); }
    }

    [Test]
    public static void AFullTableLeavesTheRestStill()
    {
        using var motion = new ObjectMotion();
        var movers = new Mover[ObjectMotion.Capacity + 5];
        for (int f = 0; f < 2; f++) { motion.Begin(); for (int i = 0; i < movers.Length; i++) { int n = motion.Track(ref movers[i], At(f, i)); Check.That(n == (f == 0 || i >= ObjectMotion.Capacity ? 0 : i + 1), $"{i}: {n}"); } }
        Check.That(motion.Count == ObjectMotion.Capacity, "full");
    }

    // ---------------------------------------------------------------- poses
    [Test]
    public static void APaletteTakesVerticesWithTheirBones()
    {
        var bones = new Matrix[] { Matrix.Identity, Matrix.CreateRotationZ(1) * Matrix.CreateTranslation(1, 2, 3), Matrix.CreateScale(2) };
        var binds = new Matrix[] { Matrix.CreateTranslation(0, -1, 0), Matrix.CreateRotationX(.3f) };
        var rows = new Vector4[6];
        SkinnedPose.Palette([1, 2], binds, bones, rows);
        var v = new Vector3(.3f, .7f, -1.1f);
        for (int j = 0; j < 2; j++)
        {
            var expected = Vector3.Transform(v, binds[j] * bones[j + 1]);
            var got = new Vector3(Vector4.Dot(new(v, 1), rows[j * 3]), Vector4.Dot(new(v, 1), rows[j * 3 + 1]), Vector4.Dot(new(v, 1), rows[j * 3 + 2]));
            Check.That(Vector3.Distance(expected, got) < 1e-5f, $"joint {j}: {got}, expected {expected}");
        }
        var m = N.Matrix4x4.CreateFromYawPitchRoll(.1f, .2f, .3f) * At(4, 5, 6);
        SkinnedPose.Pack(m, rows, 1);
        Check.That(SkinnedPose.Unpack(rows, 1) == m, "there and back");
        Check.That(SkinnedPose.ToFramework([m])[0].M42 == 5 && SkinnedPose.ToNumerics(bones)[1].M41 == 1, "the same sixteen numbers");
    }

    [Test]
    public static void PlacementsBlendAlongTheArc()
    {
        var a = Matrix.CreateScale(1) * Matrix.CreateTranslation(0, 0, 0);
        var b = Matrix.CreateScale(3) * Matrix.CreateRotationY(MathHelper.PiOver2) * Matrix.CreateTranslation(2, 0, 0);
        Check.That(SkinnedPose.Blend(a, b, 0) == a && SkinnedPose.Blend(a, b, 1) == b, "the ends");
        void Is(Matrix m, float scale)
        {
            m.Decompose(out var s, out var r, out var p);
            Check.That(Vector3.Distance(s, new(scale)) < 1e-4f && MathF.Abs(Quaternion.Dot(r, Quaternion.CreateFromAxisAngle(Vector3.Up, MathHelper.PiOver4))) > .9999f && Vector3.Distance(p, new(1, 0, 0)) < 1e-4f, $"{s} {r} {p}");
        }
        Is(SkinnedPose.Blend(a, b, .5f), 2); Is(SkinnedPose.BlendPlace(a, b, .5f), 1);
    }

    [Test]
    public static void ABodyRemembersTheFrameBefore()
    {
        var body = new SkinnedBody();
        Matrix M(float x) => Matrix.CreateTranslation(x, 0, 0);
        body.Take([M(1), M(2)], M(10));
        Check.That(body.PreviousBones[1] == M(2) && body.PreviousWorld == M(10), "a first pose has no motion");
        body.Take([M(3), M(4)], M(11));
        Check.That(body.Bones[1] == M(4) && body.PreviousBones[1] == M(2) && body.World == M(11) && body.PreviousWorld == M(10), "then it has");
        body.Reset();
        body.Take([M(5), M(6)], M(50));
        Check.That(body.PreviousBones[0] == M(5) && body.PreviousWorld == M(50), "put elsewhere");
        body.Take([M(5)], M(50));
        Check.That(body.Bones.Length == 1 && body.PreviousBones[0] == M(5), "another skeleton");
    }

    // ---------------------------------------------------------------- tiers, materials, files
    [Test]
    public static void TiersCostLessAsTheyGoDown()
    {
        var tiers = Enumerable.Range(0, 4).Select(RenderQuality.Tier).ToArray();
        Check.That(tiers[0] == RenderQuality.Ultra && tiers[3] == RenderQuality.Low && RenderQuality.Tier(99) == RenderQuality.Low && RenderQuality.Tier(-1) == RenderQuality.Low, "in the menu's order");
        for (int i = 1; i < 4; i++)
            Check.That(tiers[i].LocalShadows <= tiers[i - 1].LocalShadows && tiers[i].ShadowCascades <= tiers[i - 1].ShadowCascades && tiers[i].ShadowFilter <= tiers[i - 1].ShadowFilter && tiers[i].Anisotropy <= tiers[i - 1].Anisotropy, $"tier {i}");
        foreach (var t in tiers) Check.That((!t.TemporalSmoothing || t.MultiSampleCount == 0) && t.ShadowCascades is >= 1 && t.ShadowCascades <= DirectionalShadowMap.MaxCascades, "what goes together");
        Check.That(ReferenceEquals(tiers[0].SurfaceSampler, tiers[1].SurfaceSampler) && tiers[0].SurfaceSampler.MaxAnisotropy == 16, "one sampler for one filter");
        Check.That(new RenderQuality().SurfaceSampler.Filter == TextureFilter.Linear && new RenderQuality { Anisotropy = 99 }.SurfaceSampler.MaxAnisotropy == 16, "1 is plain, and no more than 16");
    }

    [Test]
    public static void ASurfaceFindsItsMaterialByTextureAndTint() => RenderingTextureTests.InFolder(folder =>
    {
        string path = Path.Combine(folder, "m.json");
        string One(string name, string texture, string tint, string extra) =>
            $$"""{"name": "{{name}}", "texture": "{{texture}}", "tint": [{{tint}}], "normal": "", "bump": 1, "mask": "", "metallic": 0, "smoothness": 0.5, "glow": "", "emission": [0, 0, 0], "blend": false {{extra}}}""";
        File.WriteAllText(path, "{\"materials\": [" + string.Join(",",
            One("brick", "Walls/brick.png", "1, 1, 1, 1", ", \"normal\": \"brick_n\""),
            One("red brick", "brick.png", "1, 0, 0, 1", ", \"metallic\": 0.25"),
            One("white paint", "", "1, 1, 1, 1", ", \"smoothness\": 0.1, \"models\": [\"prop-1\"]"),
            One("white lamp", "", "1, 1, 1, 1", ", \"emission\": [1, 0.5, 0], \"highlights\": false, \"models\": [\"prop-2\"]")) + "]}");
        var all = SurfaceMaterials.Load(path);
        Check.That(all.Find("BRICK.btex", Vector4.One).Normal == "brick_n" && all.Find("Other/brick", new(.9f, .1f, 0, 1)).Factors.X == .25f, "by the file's name alone, then the nearest tint");
        Check.That(all.Find("brick", new(0, 0, 0, 1)) != SurfaceMaterial.Plain, "a texture's tint may be any");
        Check.That(all.Find("", new(0, 0, 1, 1)) == SurfaceMaterial.Plain && all.Find("tile", Vector4.One) == SurfaceMaterial.Plain && all.Find(null, new(0, 0, 1, 1)) == SurfaceMaterial.Plain, "else plain");
        Check.That(all.Find("", Vector4.One).Factors.Y == .1f, "of two alike the plainer");
        var lamp = all.Find("", Vector4.One, "PROP-2");
        Check.That(lamp.Glow == "" && lamp.Emission.X == 1 && MathF.Abs(lamp.Emission.Y - .2176f) < 1e-3f && lamp.Factors.W == SurfaceMaterial.Specular(true, false), "but a model's own when it is told");
        Check.That(SurfaceMaterials.Load(Path.Combine(folder, "none.json")).Find("brick", Vector4.One) == SurfaceMaterial.Plain, "no file, all plain");
    });

    [Test]
    public static void GradesAreReadByName() => RenderingTextureTests.InFolder(folder =>
    {
        string path = Path.Combine(folder, "post.json");
        File.WriteAllText(path, """{"Dusk": {"tonemap": 2, "Bloom": [1, 2, 0.5, 100], "contrast": 12}}""");
        var read = PostStack.Load(path);
        Check.That(read["Dusk"].Tonemap == 2 && read["Dusk"].Bloom[1] == 2 && read["Dusk"].Contrast == 12 && read["Dusk"].Gain[0] == 1, "what it does not say is as it was");
        Check.That(PostStack.Load(path + "x").Count == 0, "no file");
        Check.That(!ReferenceEquals(PostStack.Identity, PostStack.Identity) && PostStack.Identity.Bloom[0] == 0, "one each: it may be changed");
    });

    // ---------------------------------------------------------------- particles' files
    [Test]
    public static void ParticleFilesSayWhatIsWrong()
    {
        void Refused(string text, string says)
        {
            try { ParticleJson.Parse(text, "fire"); }
            catch (InvalidDataException e) { Check.That(e.Message.Contains("fire") && e.Message.Contains(says), e.Message); return; }
            Check.That(false, $"refused with {says}");
        }
        Refused("""{"Emiters": []}""", "Emiters");
        Refused("""{"Emitters": [{"Sped": 1}]}""", "Sped");
        Refused("""{"Emitters": [{"Speed": [1]}]}""", "Speed");
        Refused("""{"Emitters": [{"Color": "red"}]}""", "Color");
        Refused("""{"Emitters": [{"Look": "Dragon"}]}""", "Look");
        Refused("""{"Emitters": [{"Collide": 1}]}""", "Collide");
        Refused("""{"Emitters": {}}""", "");
        var fine = ParticleJson.Parse("""{ /* a note */ "Emitters": [{"SizeOverLife": [[1, 0], [0, 2]], "Speed": 3, "Count": [1, 2],}],}""").Emitters[0];
        Check.That(fine.SizeOverLife[0].At == 0 && fine.SizeAt(.5f) == 1 && fine.Speed.Min == 3 && fine.Speed.Max == 3 && fine.Count.Max == 2, "keys in order, one number for a range");
        Check.That(ParticleJson.ColorOf("#0a14ff80") == new Color((byte) 10, (byte) 20, (byte) 255, (byte) 128) && ParticleJson.ColorOf(" ff0000 ") == Color.Red && ParticleJson.ColorOf("#fff") == null && ParticleJson.ColorOf(null) == null, "colours");
        Check.That(ParticleJson.Hex(new Color((byte) 1, (byte) 2, (byte) 3, (byte) 255)) == "#010203", "and back");
    }

    [Test]
    public static void ACopySharesNothing()
    {
        var a = new ParticleEmitter { Name = "a", Life = new(1, 2), SizeOverLife = { new() { At = 0, Value = 1 } } };
        var b = ParticleJson.Copy(a);
        b.SizeOverLife.Clear(); b.Name = "b";
        Check.That(a.SizeOverLife.Count == 1 && a.Name == "a" && b.Life.Max == 2, "its own lists");
    }

    [Test]
    public static void AnEffectKeepsItsNumberWhenTheFolderIsReadAgain() => RenderingTextureTests.InFolder(folder =>
    {
        void Put(string key, string emitters)
        {
            string path = ParticleLibrary.PathOf(folder, key);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, $$"""{"Emitters": [{{emitters}}]}""");
        }
        Put("Smoke/small", """{"Texture": "s.png"}, {"Rate": 3}"""); Put("dust", "{}");
        var library = new ParticleLibrary(folder);
        int small = library.Find("Smoke/small"), dust = library.Find("dust"), version = library.Version;
        Check.That(library.Count == 2 && library[small].Emitters.Count == 2 && library.Names[dust] == "dust" && ParticleLibrary.Keys(folder).SequenceEqual(["Smoke/small", "dust"]), "both, by their paths");
        Check.That(library.First(dust) + library.First(small) is 1 or 2 && library.Table.Length == 3 * ParticleLibrary.Rows, "a row block for each emitter");
        Put("ash", """{"Texture": "a.png", "Look": "Trail"}"""); File.Delete(ParticleLibrary.PathOf(folder, "dust"));
        library.Reload();
        Check.That(library.Find("Smoke/small") == small && library.Find("dust") == dust && library.Count == 3 && library.Version > version && library.HasTrails, "numbers stay, a new one comes, one whose file is gone stays");
        Check.That(library.Textures.SequenceEqual(["s.png", "a.png"]), "textures by number");
        Put("dust", "{\"No\": 1}"); version = library.Version;
        try { library.Reload(); Check.That(false, "refused"); } catch (InvalidDataException) { }
        Check.That(library.Version == version && library[dust].Emitters.Count == 1, "one that does not read changes nothing");
        Check.That(!library.TryFind("fog", out _), "none of that name");
        try { library.Find("fog"); Check.That(false, "refused"); } catch (FileNotFoundException e) { Check.That(e.Message.Contains("fog"), e.Message); }
        var many = new ParticleLibrary();
        var effect = new ParticleEffect();
        for (int i = 0; i <= ParticleLibrary.MostTextures; i++) effect.Emitters.Add(new ParticleEmitter { Texture = $"{i}.png" });
        try { many.Set("many", effect); Check.That(false, "refused"); } catch (InvalidDataException e) { Check.That(e.Message.Contains("63"), e.Message); }
    });

    // ---------------------------------------------------------------- surroundings
    [Test]
    public static void ASkyIsBlurredMoreFromLevelToLevel()
    {
        const int size = EnvironmentCube.Size;
        // The upper face bright, the others dark.
        var faces = new Vector3[6 * size * size];
        for (int i = 2 * size * size; i < 3 * size * size; i++) faces[i] = new(6, 3, 0);
        var levels = EnvironmentCube.Convolve(faces);
        Check.That(levels.Length == 8 && levels[7].Length == 6, "down to a texel a face");
        float Middle(int face, int level) { int s = size >> level; return levels[level][(face * s + s / 2) * s + s / 2].ToVector4().X; }
        Check.That(Middle(2, 0) == 6 && Middle(3, 0) == 0, "the finest as it is");
        Check.That(Middle(2, 2) > 5.9f && Middle(2, 6) < 5.9f && Middle(2, 6) > 2, $"rough, looking up: {Middle(2, 6)}");
        Check.That(Middle(0, 1) < .01f && Middle(0, 6) > .05f && Middle(3, 6) < Middle(0, 6), $"and to the side a little of it: {Middle(0, 1)}, {Middle(0, 6)}, down {Middle(3, 6)}");
        var axes = EnvironmentCube.Axes(levels);
        Check.That(axes[2].X > axes[0].X && axes[0].X >= axes[3].X && MathF.Abs(axes[2].Y / axes[2].X - .5f) < .01f, "along the axes, in its colour");
        var same = EnvironmentCube.Convolve([.. Enumerable.Repeat(new Vector3(.5f), 6 * size * size)]);
        Check.That(same.All(l => l.All(t => MathF.Abs(t.ToVector4().X - .5f) < .002f)), "one light all round stays that");
        GpuDeviceTests.Throws<ArgumentException>(() => EnvironmentCube.Convolve(new Vector3[5]), "not six faces");
    }

    [Test]
    public static void ACrossBecomesSixFacesOfLight()
    {
        // 4 x 3 squares of 8: the middle row -X, +Z, +X, -Z; +Y above and -Y below the second.
        var at = new Dictionary<(int, int), byte> { [(2, 1)] = 40, [(0, 1)] = 80, [(1, 0)] = 120, [(1, 2)] = 160, [(1, 1)] = 200, [(3, 1)] = 240 };
        var rgba = new byte[32 * 24 * 4];
        for (int y = 0; y < 24; y++) for (int x = 0; x < 32; x++) rgba.AsSpan((y * 32 + x) * 4, 4).Fill(at.GetValueOrDefault((x / 8, y / 8)));
        float Light(int face, float turn, Vector3 gain)
        {
            const int s = EnvironmentCube.Size;
            return EnvironmentCube.CrossRadiance(rgba, 32, 24, turn, gain)[(face * s + s / 2) * s + s / 2].X;
        }
        float Linear(float v) { v /= 255; return v <= .04045f ? v / 12.92f : MathF.Pow((v + .055f) / 1.055f, 2.4f); }
        byte[] order = [40, 80, 120, 160, 200, 240];
        for (int f = 0; f < 6; f++) Check.Near(Linear(order[f]), Light(f, 0, Vector3.One), .002f, $"face {f}");
        Check.Near(Linear(120), Light(2, 90, Vector3.One), .002f, "up stays up when it turns");
        float turned = Light(0, 90, Vector3.One);
        Check.That(MathF.Abs(turned - Linear(200)) < .002f || MathF.Abs(turned - Linear(240)) < .002f, $"a quarter turn brings a neighbour: {turned}");
        Check.Near(Linear(80), Light(0, 0, new(2)), .002f, "its gain is display-encoded");
    }

    [Test]
    public static void AFaceOfTheCubeLooksAlongItsAxis()
    {
        var place = new Vector3(3, 4, 5);
        for (int f = 0; f < 6; f++)
        {
            var (forward, up) = EnvironmentCube.FaceAxes(f);
            var m = LocalReflections.FaceView(f, place, .5f, 100);
            Vector3 Seen(Vector3 p) { var c = Vector4.Transform(new Vector4(p, 1), m); return new Vector3(c.X, c.Y, c.Z) / c.W; }
            Check.That(Vector3.Distance(Seen(place + forward * 10), new(0, 0, Seen(place + forward * 10).Z)) < 1e-5f, "ahead in the middle");
            Check.Near(0, Seen(place + forward * .5f).Z, 1e-4f, "near"); Check.Near(1, Seen(place + forward * 100).Z, 1e-4f, "far");
            Check.Near(1, Seen(place + forward * 10 + up * 10).Y, 1e-4f, "up at the top, 45 degrees off");
        }
    }

    [Test]
    public static void ASlopeGrowsWithTheWind()
    {
        Check.That(WaterWaves.SlopeFor(0) > 0 && WaterWaves.SlopeFor(-5) == WaterWaves.SlopeFor(0) && WaterWaves.SlopeFor(10) > WaterWaves.SlopeFor(5), "Cox and Munk");
        Check.Near(.054f, WaterWaves.SlopeFor(10) * WaterWaves.SlopeFor(10), .001f, "mean square at 10 m/s");
    }

    [Test]
    public static void ARayGoesThroughItsPixel()
    {
        var view = Matrix.CreateLookAt(new(1, 2, 3), new(4, 1, -5), Vector3.Up);
        var projection = Matrix.CreatePerspectiveFieldOfView(1, 1.5f, .1f, 100);
        var rays = new ViewRays(view, projection);
        foreach (var uv in new Vector2[] { new(.5f, .5f), new(0, 0), new(.9f, .3f) })
        {
            var p = new Vector3(1, 2, 3) + rays.FromEye(uv, 12);
            var c = Vector4.Transform(new Vector4(p, 1), view * projection);
            Check.That(MathF.Abs(c.W - 12) < 1e-3f && MathF.Abs(c.X / c.W * .5f + .5f - uv.X) < 1e-4f && MathF.Abs(.5f - c.Y / c.W * .5f - uv.Y) < 1e-4f, $"{uv}: {c}");
        }
    }

    [Test]
    public static void AMaterialsEntryMayLeaveThingsOut() => RenderingTextureTests.InFolder(folder =>
    {
        string path = Path.Combine(folder, "m.json");
        File.WriteAllText(path, """{"materials": [{"name": "a", "texture": "a.png"}, {"texture": "b.png", "normal": "b_n", "metallic": 1, "bump": 0.5}, {}]}""");
        var all = SurfaceMaterials.Load(path);
        var a = all.Find("a", Vector4.One); var b = all.Find("b", Vector4.One);
        Check.That((a.Normal, a.Mask, a.Glow) == (SurfaceMaterial.Plain.Normal, SurfaceMaterial.Plain.Mask, SurfaceMaterial.Plain.Glow) && a.Factors.Z == 1, "nothing said, nothing there");
        Check.That(b.Normal == "b_n" && b.Factors.X == 1, "what is said is taken");
        foreach (string empty in new[] { "{}", "null", "{\"materials\": null}" })
        {
            File.WriteAllText(path, empty);
            Check.That(SurfaceMaterials.Load(path).Find("a", Vector4.One) == SurfaceMaterial.Plain, empty);
        }
    });
}
