using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using CodexEngine.Import;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Animation;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;
using Foundry.Content;

namespace CodexEngine.Tests;

[AssetImporter(".words", Version = 3)]
sealed class WordsImporter : AssetImporter
{
    public sealed class Options { public bool Loud { get; set; } }
    public override string[] Sections => ["Words"];
    public override void Import(ImportContext context)
    {
        string text = Encoding.UTF8.GetString(context.ReadSource());
        if (text == "bad") throw new InvalidDataException("no such words");
        context.Write(context.Asset + ".txt", context.Settings.Section<Options>("Words").Loud ? text.ToUpperInvariant() : text);
    }
}

/// <summary>Imports, with glTF files put together here: no art is needed, and no window.</summary>
static class AssetImportTests
{
    /// <summary>A glTF file in the making.</summary>
    sealed class Gltf
    {
        public readonly JsonObject Root = new() { ["asset"] = new JsonObject { ["version"] = "2.0" } };
        readonly MemoryStream data = new();

        public JsonArray List(string name) { if (Root[name] is not JsonArray list) Root[name] = list = new JsonArray(); return list; }
        public int Add(string list, string json) { List(list).Add(JsonNode.Parse(json)); return List(list).Count - 1; }

        public int View<T>(params T[] values) where T : unmanaged
        {
            while (data.Length % 4 != 0) data.WriteByte(0);
            int at = (int)data.Length;
            data.Write(MemoryMarshal.AsBytes(values.AsSpan()));
            return Add("bufferViews", $$"""{"buffer": 0, "byteOffset": {{at}}, "byteLength": {{data.Length - at}}}""");
        }

        public int Accessor<T>(string type, int component, int count, bool normalized, params T[] values) where T : unmanaged =>
            Add("accessors", $$"""{"bufferView": {{View(values)}}, "componentType": {{component}}, "count": {{count}}, "type": "{{type}}", "normalized": {{(normalized ? "true" : "false")}}}""");
        public int Floats(string type, params float[] values) => Accessor(type, 5126, values.Length / type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => 16 }, false, values);

        public byte[] Text()
        {
            Root["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = data.Length, ["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(data.ToArray()) });
            return Encoding.UTF8.GetBytes(Root.ToJsonString());
        }

        public byte[] Binary()
        {
            Root["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = data.Length });
            var json = Encoding.UTF8.GetBytes(Root.ToJsonString()).ToList();
            while (json.Count % 4 != 0) json.Add((byte)' ');
            while (data.Length % 4 != 0) data.WriteByte(0);
            using var to = new MemoryStream();
            using var w = new BinaryWriter(to);
            w.Write(0x46546C67); w.Write(2); w.Write(12 + 8 + json.Count + 8 + (int)data.Length);
            w.Write(json.Count); w.Write(0x4E4F534A); w.Write(json.ToArray());
            w.Write((int)data.Length); w.Write(0x004E4942); w.Write(data.ToArray());
            return to.ToArray();
        }
    }

    /// <summary>One triangle facing +Z, a node over it.</summary>
    static Gltf Triangle(string node = """{"name": "tri", "mesh": 0}""", string material = null)
    {
        var g = new Gltf();
        int positions = g.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0), normals = g.Floats("VEC3", 0, 0, 1, 0, 0, 1, 0, 0, 1);
        int uvs = g.Accessor<ushort>("VEC2", 5123, 3, true, 0, 65535, 65535, 65535, 0, 0), indices = g.Accessor<ushort>("SCALAR", 5123, 3, false, 0, 1, 2);
        if (material != null) g.Add("materials", material);
        g.Add("meshes", $$"""{"name": "tri", "primitives": [{"attributes": {"POSITION": {{positions}}, "NORMAL": {{normals}}, "TEXCOORD_0": {{uvs}}}, "indices": {{indices}}{{(material != null ? ", \"material\": 0" : "")}}}]}""");
        g.Add("nodes", node);
        return g;
    }

    static ImportedModel Read(byte[] file) => GltfReader.Read(file, Path.GetFullPath("made-up.gltf"), path => throw new FileNotFoundException(path));
    static ModelBuilder Builder(ImportedModel model, ModelSettings settings = null, SurfaceLook[] looks = null) => new(model, settings ?? new(), looks ?? []);

    static Vector3 Corner(Geometry g, int i) => new(g.Positions[3 * i], g.Positions[3 * i + 1], g.Positions[3 * i + 2]);
    static void Near(Vector3 actual, Vector3 expected, string what) => Check.That(Vector3.Distance(actual, expected) < 1e-4f, $"{what}: {actual} (expected {expected})");

    static void Refused(Action what, string word)
    {
        try { what(); }
        catch (InvalidDataException e) { Check.That(e.Message.Contains(word, StringComparison.OrdinalIgnoreCase), $"the refusal says {word}: {e.Message}"); return; }
        Check.That(false, $"refused, with {word}");
    }

    // ---------------------------------------------------------------- glTF
    [Test]
    public static void ATriangleTurnsToTheEnginesFront()
    {
        var built = Builder(Read(Triangle("""{"mesh": 0, "translation": [1, 2, 3]}""").Text())).Static("tri");
        var g = built.Geometry;
        Check.That(g.Indices.Length == 3 && g.Surfaces.Length == 1 && g.Colors.Length == 3, "one triangle");
        Near(Corner(g, 0), new(-1, 2, -3), "the node's place, turned half round"); Near(Corner(g, 1), new(-2, 2, -3), "+X goes to -X");
        Near(new(g.Normals[0], g.Normals[1], g.Normals[2]), -Vector3.UnitZ, "+Z, a glTF's front, goes to -Z");
        Vector3 a = Corner(g, g.Indices[0]), b = Corner(g, g.Indices[1]), c = Corner(g, g.Indices[2]);
        Near(Vector3.Normalize(Vector3.Cross(b - a, c - a)), -Vector3.UnitZ, "it winds round its normal");
        Check.Near(g.Uvs[1], 1, 1e-6f, "a normalized uv");
        Check.That(g.Colors[0] == 0xffffffff, "white without a material");
        // u goes along the file's +X, up the picture is +Y.
        Near(new(g.Tangents[0], g.Tangents[1], g.Tangents[2]), -Vector3.UnitX, "a tangent made from the uvs");
        Near(Vector3.Cross(new(g.Normals[0], g.Normals[1], g.Normals[2]), new(g.Tangents[0], g.Tangents[1], g.Tangents[2])) * g.Tangents[3], Vector3.UnitY, "its w points up the picture");
        Near(built.Min, new(-2, 2, -3), "bounds"); Near(built.Max, new(-1, 3, -3), "bounds");
    }

    [Test]
    public static void AxesAndScaleFollowTheSettings()
    {
        var file = Triangle().Text();
        Near(Corner(Builder(Read(file), new() { Front = ModelFront.MinusZ, Scale = .01f }).Static("t").Geometry, 1), new(.01f, 0, 0), "left as it is, in centimetres");
        Near(Corner(Builder(Read(file), new() { Front = ModelFront.PlusX }).Static("t").Geometry, 1), new(0, 0, -1), "a front toward +X comes to -Z");
        Near(Corner(Builder(Read(file), new() { Front = ModelFront.MinusX }).Static("t").Geometry, 1), new(0, 0, 1), "a front toward -X: +X comes to the back");
        var up = Builder(Read(file), new() { Front = ModelFront.MinusZ, Up = ModelUp.Z }).Static("t").Geometry;
        Near(Corner(up, 2), new(0, 0, -1), "z up: +Y goes to -Z"); Near(new(up.Normals[0], up.Normals[1], up.Normals[2]), Vector3.UnitY, "z up: +Z goes up");
    }

    [Test]
    public static void AMirroredNodeKeepsItsOutside()
    {
        var g = Builder(Read(Triangle("""{"mesh": 0, "scale": [-1, 1, 1]}""").Text())).Static("t").Geometry;
        Vector3 a = Corner(g, g.Indices[0]), b = Corner(g, g.Indices[1]), c = Corner(g, g.Indices[2]);
        Near(Vector3.Normalize(Vector3.Cross(b - a, c - a)), new(g.Normals[0], g.Normals[1], g.Normals[2]), "the winding is turned back");
        Near(Vector3.Cross(new(g.Normals[0], g.Normals[1], g.Normals[2]), new(g.Tangents[0], g.Tangents[1], g.Tangents[2])) * g.Tangents[3], Vector3.UnitY, "up the picture stays up");
    }

    [Test]
    public static void ABinaryFileIsTheSame()
    {
        var text = Builder(Read(Triangle().Text())).Static("t").Geometry;
        var binary = Builder(Read(Triangle().Binary())).Static("t").Geometry;
        Check.That(text.Positions.AsSpan().SequenceEqual(binary.Positions) && text.Indices.AsSpan().SequenceEqual(binary.Indices) && text.Uvs.AsSpan().SequenceEqual(binary.Uvs), ".glb as .gltf");
        Refused(() => Read(Triangle().Binary()[..100]), "cut short");
    }

    [Test]
    public static void ASparseAccessorReplacesValues()
    {
        var g = Triangle();
        int indices = g.View<byte>(2), values = g.View(0f, 5f, 0f);
        g.List("accessors")[0]["sparse"] = JsonNode.Parse($$"""{"count": 1, "indices": {"bufferView": {{indices}}, "componentType": 5121}, "values": {"bufferView": {{values}} } }""");
        var positions = Read(g.Text()).Meshes[0].Primitives[0].Positions;
        Near(positions[1], Vector3.UnitX, "what the list leaves"); Near(positions[2], new(0, 5, 0), "what it replaces");
        // Without a view the rest is zero.
        g.List("accessors")[0].AsObject().Remove("bufferView");
        positions = Read(g.Text()).Meshes[0].Primitives[0].Positions;
        Near(positions[1], default, "zero"); Near(positions[2], new(0, 5, 0), "still replaced");
    }

    [Test]
    public static void StripsFansAndFlatFaces()
    {
        var g = new Gltf();
        int positions = g.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 0);
        g.Add("meshes", $$"""{"primitives": [{"attributes": {"POSITION": {{positions}}}, "mode": 5}, {"attributes": {"POSITION": {{positions}}}, "mode": 6}, {"attributes": {"POSITION": {{positions}}}, "mode": 1}]}""");
        g.Add("nodes", """{"mesh": 0}""");
        var model = Read(g.Text());
        Check.That(model.Meshes[0].Primitives.Count == 2 && model.Warnings.Count == 1, "lines are left out with a word");
        Check.That(model.Meshes[0].Primitives[0].Indices.AsSpan().SequenceEqual([0, 1, 2, 1, 3, 2]), "a strip turns each other triangle");
        Check.That(model.Meshes[0].Primitives[1].Indices.AsSpan().SequenceEqual([0, 1, 2, 0, 2, 3]), "a fan");
        model.Meshes[0].Primitives.RemoveAt(1);
        var flat = Builder(model).Static("t").Geometry;
        Check.That(flat.Colors.Length == 6, "without normals each triangle has its own vertices");
        for (int i = 0; i < 6; i++) Near(new(flat.Normals[3 * i], flat.Normals[3 * i + 1], flat.Normals[3 * i + 2]), -Vector3.UnitZ, "and its own normal");
    }

    [Test]
    public static void WhatIsNotReadIsRefusedByName()
    {
        var g = Triangle();
        g.Root["extensionsRequired"] = new JsonArray("KHR_draco_mesh_compression");
        Refused(() => Read(g.Text()), "Draco");
        g.Root["extensionsRequired"] = new JsonArray("EXT_meshopt_compression");
        Refused(() => Read(g.Text()), "meshopt");
        g.Root.Remove("extensionsRequired");
        g.Root["extensionsUsed"] = new JsonArray("KHR_materials_clearcoat");
        Check.That(Read(g.Text()).Warnings.Count == 1, "one that is only used is left out with a word");
        g.List("accessors")[0]["count"] = 4000;
        Refused(() => Read(g.Text()), "past the end");
        Refused(() => Read("{}"u8.ToArray()), "version");
    }

    /// <summary>A strip of triangles, each following one joint of a chain; the joints stand 1 above each other.</summary>
    static Gltf Chain(int joints)
    {
        var g = new Gltf();
        var positions = new List<float>(); var normals = new List<float>(); var follows = new List<ushort>(); var weights = new List<float>(); var binds = new List<float>();
        for (int j = 0; j < joints; j++)
        {
            positions.AddRange([0, j, 0, 1, j, 0, 0, j + .5f, .25f]);
            for (int k = 0; k < 3; k++) { normals.AddRange([0, 0, 1]); follows.AddRange([(ushort)j, 0, 0, 0]); weights.AddRange([1, 0, 0, 0]); }
            binds.AddRange([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -j, 0, 1]);
        }
        int p = g.Floats("VEC3", positions.ToArray()), n = g.Floats("VEC3", normals.ToArray()), f = g.Accessor("VEC4", 5123, joints * 3, false, follows.ToArray()), w = g.Floats("VEC4", weights.ToArray()), b = g.Floats("MAT4", binds.ToArray());
        g.Add("meshes", $$"""{"primitives": [{"attributes": {"POSITION": {{p}}, "NORMAL": {{n}}, "JOINTS_0": {{f}}, "WEIGHTS_0": {{w}} } }]}""");
        // (the mesh's own place does not count: its joints carry it)
        g.Add("nodes", """{"name": "body", "mesh": 0, "skin": 0, "translation": [100, 0, 0]}""");
        for (int j = 0; j < joints; j++) g.Add("nodes", $$"""{"name": "bone{{j}}", "translation": [0, {{(j == 0 ? 0 : 1)}}, 0]{{(j + 1 < joints ? $", \"children\": [{j + 2}]" : "")}}}""");
        g.Add("skins", $$"""{"joints": [{{string.Join(", ", Enumerable.Range(1, joints))}}], "inverseBindMatrices": {{b}}}""");
        return g;
    }

    [Test]
    public static void ASkinFollowsItsBones()
    {
        var builder = Builder(Read(Chain(3).Text()));
        Check.That(builder.Kind == ModelKind.Skinned, "a skin makes it skinned");
        var skin = builder.Skin();
        var skeleton = builder.Skeleton;
        Check.That(skeleton.Count == 3 && skeleton.Names[2] == "bone2" && skeleton.Parents[2] == 1, "the joints alone, parents first");
        Check.That(skin.Parts.Count == 1 && skin.Parts[0].Bones.Length == 3, "one part");
        var part = skin.Parts[0];
        for (int v = 0; v < part.Positions.Length; v++)
        {
            int k = part.Joints[4 * v];
            var at = Vector3.Transform(Vector3.Transform(part.Positions[v], part.Bind[k]), skeleton.RestModel[part.Bones[k]]);
            Near(at, part.Positions[v], "at rest it stands where it was modelled");
        }
        Near(part.Positions[1], new(-1, 0, 0), "turned to the engine's front");
        Near(skin.Max, new(0, 2.5f, 0), "its bounds are those at rest"); Near(skin.Min, new(-1, 0, -.25f), "its bounds are those at rest");
        // The same as a mesh that stands still.
        Near(Corner(Builder(Read(Chain(3).Text()), new() { Kind = ModelKind.Static }).Static("t").Geometry, 1), new(-1, 0, 0), "static, at rest");
    }

    [Test]
    public static void ManyBonesAreSplitIntoParts()
    {
        var builder = Builder(Read(Chain(150).Text()));
        var skin = builder.Skin();
        Check.That(skin.Parts.Count == 3 && skin.Parts.TrueForAll(p => p.Bones.Length <= SkinnedMeshRenderer.MaxPartBones), $"150 bones in 3 parts, not {skin.Parts.Count}");
        Check.That(skin.Parts.Sum(p => p.Indices.Length) == 450 && skin.Materials.Length == 3, "every triangle once");
        using var file = new MemoryStream();
        SkinnedModelFile.Write(file, builder.Skeleton.Names, skin.Parts);
        file.Position = 0;
        using var r = new BinaryReader(file);
        Check.That(r.ReadUInt32() == 0x4B535843 && r.ReadInt32() == SkinnedModelFile.Version && r.ReadInt32() == 150 && r.ReadString() == "bone0", "its head, then the bones");
    }

    [Test]
    public static void CurvesOfEachKind()
    {
        ImportedTrack Track(ImportedCurve curve, params float[] values) =>
            new() { Target = ImportedTarget.Position, Curve = curve, Times = [1, 3], Values = values.Select(v => new Vector4(v, 0, 0, 0)).ToArray() };
        Check.Near(Track(ImportedCurve.Linear, 0, 10).At(1.5f).X, 2.5f, 1e-5f, "linear");
        Check.Near(Track(ImportedCurve.Step, 0, 10).At(2.9f).X, 0, 0, "step holds"); Check.Near(Track(ImportedCurve.Step, 0, 10).At(3).X, 10, 0, "until the next");
        Check.Near(Track(ImportedCurve.Linear, 4, 10).At(0).X, 4, 0, "held before the first"); Check.Near(Track(ImportedCurve.Linear, 4, 10).At(9).X, 10, 0, "and after the last");
        // Tangents of the straight line give the straight line; none give an ease.
        Check.Near(Track(ImportedCurve.Cubic, 0, 0, 5, 5, 10, 0).At(1.5f).X, 2.5f, 1e-4f, "cubic along a line"); Check.Near(Track(ImportedCurve.Cubic, 0, 0, 0, 0, 10, 0).At(1.5f).X, 1.5625f, 1e-4f, "cubic at ease");
    }

    [Test]
    public static void AClipIsSampledToItsEnd()
    {
        var g = Chain(2);
        int times = g.Floats("SCALAR", 0, .75f), turns = g.Floats("VEC4", 0, 0, 0, 1, 0, 0, MathF.Sin(MathF.PI / 4), MathF.Cos(MathF.PI / 4));
        g.Add("animations", $$"""{"name": "Rig|bend", "samplers": [{"input": {{times}}, "output": {{turns}} }], "channels": [{"sampler": 0, "target": {"node": 2, "path": "rotation"} } ]}""");
        var set = Builder(Read(g.Text()), new() { ClipRate = 10, Loops = ["be*"] }).Animation();
        Check.That(set.Clips.Count == 1 && set.Clips[0].Name == "bend" && set.Clips[0].Loop, "its name without the rig's, and it goes round");
        Check.Near(set.Clips[0].Duration, .75f, 1e-5f, "as long as its last key");
        var pose = new Pose(2);
        // (its last frame: asked for its end by time, a clip that goes round is at its start)
        set.Clips[0].SampleFrame(set.Clips[0].Frames - 1, pose, set.Skeleton.Rest);
        // A quarter turn about the file's +Z is one about the engine's -Z.
        // (a clip's turns are packed into 16 bits a part)
        Check.That(Vector3.Distance(Vector3.Transform(Vector3.UnitY, pose[1].Rotation), Vector3.UnitX) < 1e-3f, "the turn, in the engine's axes");
        Near(pose[1].Position, Vector3.UnitY, "what has no curve stays at rest");
        using var file = new MemoryStream();
        set.Write(file);
        file.Position = 0;
        Check.That(AnimationSet.Read(file).Find("bend") != null, "the engine reads what is written");
    }

    // ---------------------------------------------------------------- materials and splitting
    const string Red = """{"name": "red", "pbrMetallicRoughness": {"baseColorFactor": [1, 0, 0, 0.5], "metallicFactor": 0.25}, "emissiveFactor": [1, 0.5, 0], "alphaMode": "MASK", "alphaCutoff": 0.3, "extensions": {"KHR_materials_emissive_strength": {"emissiveStrength": 4}}}""";

    [Test]
    public static void AMaterialComesWithItsFactors()
    {
        var f = Read(Triangle(material: Red).Text()).Materials[0].File;
        Check.That(f.Name == "red" && f.Metallic == .25f && f.Roughness == 1 && f.Alpha == MaterialAlpha.Mask && f.AlphaCutoff == .3f, "factors");
        Near(f.Emissive, new(4, 2, 0), "the glow's strength is in it");
        var again = MaterialFile.Parse(f.ToText());
        Check.That(again.BaseColor == f.BaseColor && again.Emissive == f.Emissive && again.Alpha == f.Alpha, "written and read");
        var g = Builder(Read(Triangle(material: Red).Text()), looks: [new("wood", .3f, f.BaseColor, null, false)]).Static("t").Geometry;
        Check.That(g.Surfaces[0].Texture == "wood" && g.Surfaces[0].Cutoff == .3f && g.Colors[0] == 0x800000ff, $"in the mesh's colours: {g.Colors[0]:x}");
    }

    [Test]
    public static void ATextureTransformGoesIntoTheUvs()
    {
        var map = new ImportedMap { Scale = new(2, 3), Offset = new(.5f, 0) };
        var uvs = Builder(Read(Triangle(material: Red).Text()), looks: [new("", 0, Vector4.One, map, true)]).Static("t").Geometry.Uvs;
        Check.Near(uvs[2], 2.5f, 1e-5f, "u scaled, then moved"); Check.Near(uvs[3], 3, 1e-5f, "v scaled");
        var turned = new MaterialTexture { Rotation = MathF.PI / 2 }.Apply(new(1, 0));
        Check.That(Vector2.Distance(turned, new(0, -1)) < 1e-5f, $"as KHR_texture_transform turns: {turned}");
    }

    [Test]
    public static void ASplitModelSharesItsMeshes()
    {
        var g = Triangle("""{"name": "left", "mesh": 0, "translation": [1, 0, 0]}""");
        g.Add("nodes", """{"name": "right", "mesh": 0, "translation": [0, 0, 2], "rotation": [0, 1, 0, 0]}""");
        g.Add("nodes", """{"name": "big", "mesh": 0, "scale": [2, 2, 2]}""");
        var pieces = Builder(Read(g.Text())).Split();
        Check.That(pieces.Count == 2 && pieces[0].Places.Count == 2 && pieces[1].Name == "big", "a mesh for the two alike, one for the larger");
        Near(pieces[0].Places[0].Position, new(-1, 0, 0), "its place, turned with the rest"); Near(pieces[0].Places[1].Position, new(0, 0, -2), "its place");
        Near(Corner(pieces[0].Geometry, 1), new(-1, 0, 0), "a mesh in its own space"); Near(Corner(pieces[1].Geometry, 1), new(-2, 0, 0), "the size is in the mesh");
        Near(Vector3.Transform(Corner(pieces[0].Geometry, 1), pieces[0].Places[1].Rotation) + pieces[0].Places[1].Position, Corner(Builder(Read(g.Text())).Static("t").Geometry, 4), "in its place it is where the whole model has it");
    }

    [Test]
    public static void AnObjIsRead()
    {
        var model = ObjReader.Read("v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\no quad\nf 1/1 2/2 3/3 -1/4\n"u8.ToArray(), "quad.obj", _ => null);
        var p = model.Meshes[0].Primitives[0];
        Check.That(model.Nodes[0].Name == "quad" && p.Indices.AsSpan().SequenceEqual([0, 1, 2, 0, 2, 3]) && p.Normals == null, "a quad is two triangles");
        Check.That(p.Uvs[0][0] == new Vector2(0, 1) && p.Uvs[0][2] == new Vector2(1, 0), "v from the top");
        Refused(() => ObjReader.Read("v 0 0 0\nf 1 2 3\n"u8.ToArray(), "x.obj", _ => null), "line 2");
    }

    // ---------------------------------------------------------------- settings and the cache
    /// <summary>A project in a folder that is gone after.</summary>
    sealed class Yard : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "codex-import-test-" + Guid.NewGuid().ToString("N"));
        public readonly ImportProject Project;
        public readonly ImporterRegistry Registry = new();

        public Yard()
        {
            Write("codex.project.json", """{"Name": "yard", "Sources": ["Art"]}""");
            Directory.CreateDirectory(Path.Combine(Root, "Art"));
            Project = ImportProject.Load(Root);
            Registry.Register(typeof(AssetImportTests).Assembly);
        }

        public void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));
        public void Write(string path, byte[] bytes)
        {
            path = Path.Combine(Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
        }
        public bool Has(string path) => File.Exists(Path.Combine(Root, path));
        public string Text(string path) => File.ReadAllText(Path.Combine(Root, path));
        public ImportReport Run(bool check = false, bool force = false, bool clean = false) => new ImportRun(Project, Registry).Run(new ImportOptions { Check = check, Force = force, Clean = clean, Jobs = 2 });
        /// <summary>The one result of a run, for a source.</summary>
        public ImportResult Of(string source, ImportReport report = null) => (report ?? Run()).Results.Single(r => r.Source == source);
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }

    /// <summary>A picture of one colour.</summary>
    static byte[] Png(int side, byte r, byte g, byte b)
    {
        using var rows = new MemoryStream();
        using (var packed = new ZLibStream(rows, CompressionLevel.Fastest, true))
            for (int y = 0; y < side; y++) { packed.WriteByte(0); for (int x = 0; x < side; x++) packed.Write([r, g, b, 255]); }
        using var to = new MemoryStream();
        to.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, side); BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), side); head[8] = 8; head[9] = 6;
        Chunk("IHDR", head); Chunk("IDAT", rows.ToArray()); Chunk("IEND", []);
        return to.ToArray();

        void Chunk(string name, byte[] data)
        {
            byte[] all = [.. Encoding.ASCII.GetBytes(name), .. data];
            uint crc = uint.MaxValue;
            foreach (byte v in all) { crc ^= v; for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ crc >> 1 : crc >> 1; }
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length); to.Write(number);
            to.Write(all);
            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc); to.Write(number);
        }
    }

    [Test]
    public static void SettingsComeFromTheFoldersThenTheFile()
    {
        using var yard = new Yard();
        yard.Write("Art/import.json", """{"Texture": {"MaxSize": 1024, "Mips": false}, "Name": "never", "Files": {"*_mask.png": {"Texture": {"Use": "Single"}}}}""");
        yard.Write("Art/Props/import.json", """{"Texture": {"MaxSize": 512}, "Folder": "Things"}""");
        yard.Write("Art/Props/a_mask.png.import.json", """{"Texture": {"Channel": 2}, "Name": "b"}""");
        ImportSettings For(string file) => new ImportSettingsReader(yard.Registry.Sections).For(Path.Combine(yard.Root, "Art", file.Replace('/', Path.DirectorySeparatorChar)), yard.Project.Sources[0]);
        var its = For("Props/a_mask.png");
        Check.That(its.Texture is { MaxSize: 512, Mips: false, Use: TextureKind.Single, Channel: 2, Compress: true }, "the nearest says, field by field, over the defaults");
        Check.That(its.Name == "b" && its.Folder == "Things", "its own name, the folder's place");
        Check.That(For("Props/c.png") is { Name: null, Texture.Use: TextureKind.Auto }, "a folder names nothing, and a pattern is for what it fits");
        yard.Write("Art/Props/d.png.import.json", """{"Textur": {}}""");
        Refused(() => For("Props/d.png"), "Textur");
        yard.Write("Art/Props/e.png.import.json", """{"Texture": {"MaxSiz": 3}}""");
        Refused(() => For("Props/e.png"), "MaxSiz");
    }

    [Test]
    public static void OnlyWhatChangedIsImported()
    {
        var entry = new ManifestEntry { Importer = "a/1", Source = "s", Settings = "t", Outputs = ["x.brm"] };
        entry.Dependencies["m.bin"] = "d";
        string Reason(string importer = "a/1", string source = "s", string settings = "t", string dependency = "d", bool there = true, ManifestEntry of = null) =>
            ImportManifest.Reason(of ?? entry, importer, source, settings, _ => dependency, _ => there);
        Check.That(Reason() == null, "nothing changed");
        Check.That(ImportManifest.Reason(null, "a/1", "s", "t", _ => null, _ => true) == "new", "new");
        Check.That(Reason(source: "s2") == "changed" && Reason(settings: "t2") == "settings changed" && Reason(importer: "a/2") == "importer changed", "the source, its settings, the importer");
        Check.That(Reason(dependency: "d2") == "m.bin changed" && Reason(dependency: null) == "m.bin changed" && Reason(there: false) == "x.brm is missing", "a file it read, one it wrote");

        static string Hash(string json, params string[] sections) => ImportManifest.Hash(new ImportSettings { Json = JsonNode.Parse(json).AsObject() }, sections, []);
        Check.That(Hash("""{"Texture": {"Mips": false, "MaxSize": 4}}""", "Texture") == Hash("""{"Texture": {"MaxSize": 4, "Mips": false}}""", "Texture"), "the order fields are written in is nothing");
        Check.That(Hash("""{"Model": {"Scale": 2}}""", "Texture") == Hash("{}", "Texture"), "nor what the importer does not read");
        Check.That(Hash("""{"Texture": {"Mips": false}}""", "Texture") != Hash("{}", "Texture"), "what it reads is");
    }

    [Test]
    public static void ARunKeepsUpWithTheSources()
    {
        using var yard = new Yard();
        yard.Write("Art/Talk/hello.words", "hello");
        Check.That(yard.Of("Art/Talk/hello.words", yard.Run(check: true)) is { State: ImportState.OutOfDate, Reason: "new" } && !yard.Has("Content/Talk/hello.txt"), "a check writes nothing");
        Check.That(yard.Of("Art/Talk/hello.words").State == ImportState.Imported && yard.Text("Content/Talk/hello.txt") == "hello", "imported by the game's own importer, where its source lies");
        Check.That(yard.Of("Art/Talk/hello.words").State == ImportState.UpToDate, "then passed over");
        yard.Write("Art/import.json", """{"Words": {"Loud": true}}""");
        Check.That(yard.Of("Art/Talk/hello.words") is { State: ImportState.Imported, Reason: "settings changed" } && yard.Text("Content/Talk/hello.txt") == "HELLO", "again with a folder's settings");
        yard.Write("Art/Talk/hello.words", "bad");
        Check.That(yard.Of("Art/Talk/hello.words") is { State: ImportState.Failed, Error: "no such words" } && yard.Text("Content/Talk/hello.txt") == "HELLO", "one that fails leaves the last good file");
        Check.That(yard.Of("Art/Talk/hello.words").State == ImportState.Failed, "and is tried again");
        yard.Write("Art/Talk/hello.words", "bye"); yard.Write("Art/Talk/hello.words.import.json", """{"Name": "bye"}""");
        yard.Run();
        Check.That(yard.Has("Content/Talk/bye.txt") && !yard.Has("Content/Talk/hello.txt"), "under another name the old file goes");
        File.Delete(Path.Combine(yard.Root, "Art/Talk/hello.words"));
        Check.That(yard.Run().Gone.Count == 1 && yard.Has("Content/Talk/bye.txt"), "a source that is gone is told, and its file stays");
        Check.That(yard.Run(clean: true).Changed.Count == 1 && !yard.Has("Content/Talk/bye.txt"), "until it is cleaned up");
    }

    [Test]
    public static void NothingIsWrittenOverByAccident()
    {
        using var yard = new Yard();
        yard.Write("Content/note.txt", "by hand"); yard.Write("Art/note.words", "imported");
        Check.That(yard.Of("Art/note.words").State == ImportState.Failed && yard.Text("Content/note.txt") == "by hand", "a file no import made stays");
        Check.That(yard.Of("Art/note.words", yard.Run(force: true)).State == ImportState.Imported && yard.Text("Content/note.txt") == "imported", "unless it is forced");
        yard.Write("Art/other.words", "another"); yard.Write("Art/other.words.import.json", """{"Name": "note"}""");
        Check.That(yard.Of("Art/other.words") is { State: ImportState.Failed } bad && bad.Error.Contains("Art/note.words"), "two sources for one file: the second is refused and says which has it");
    }

    [Test]
    public static void AModelSaysWhatItsImagesAreFor()
    {
        using var yard = new Yard();
        var g = Triangle(material: """{"name": "brick", "normalTexture": {"index": 0}, "pbrMetallicRoughness": {"baseColorTexture": {"index": 1}}}""");
        g.Add("images", """{"uri": "../Pictures/bumps.png"}"""); g.Add("images", """{"uri": "../Outside.png"}""");
        g.Add("textures", """{"source": 0}"""); g.Add("textures", """{"source": 1}""");
        yard.Write("Art/Props/brick.gltf", g.Text()); yard.Write("Art/Pictures/bumps.png", Png(8, 128, 128, 255)); yard.Write("Art/Outside.png", Png(8, 255, 0, 0));
        yard.Write("Art/import.json", """{"Files": {"Outside.png": {"Skip": true}}}""");
        var report = yard.Run();
        Check.That(report.Count(ImportState.Failed) == 0, string.Join("; ", report.Results.Select(r => r.Error)));
        Check.That(yard.Has("Content/Textures/bumps.btex") && yard.Has("Content/Textures/brick_Outside.btex"), "the images of models go to one folder; one with no import of its own is the model's");
        var material = MaterialFile.Load(Path.Combine(yard.Root, "Content/Props/brick_brick.material.json"));
        Check.That(material.NormalMap.Texture == "Textures/bumps.btex" && material.BaseColorMap.Texture == "Textures/brick_Outside.btex", "the material names them");
        var model = ModelFile.Load(Path.Combine(yard.Root, "Content/Props/brick.modelinfo.json"));
        Check.That(model.Meshes[0].Mesh == "Props/brick.brm" && model.Meshes[0].Materials[0] == "Props/brick_brick.material.json", "the model names its mesh and materials");
        Check.That(Geometry.ReadHead(Path.Combine(yard.Root, "Content/Props/brick.brm")).Surfaces[0].Texture == "brick_Outside", "the mesh names its texture without a folder");
        yard.Write("Art/Outside.png", Png(8, 0, 255, 0));
        Check.That(yard.Of("Art/Props/brick.gltf") is { State: ImportState.Imported, Reason: "Art/Outside.png changed" }, "a file it read makes it anew");
        Check.That(yard.Run().Count(ImportState.UpToDate) == 2, "then nothing is left to do");
    }

    [Test]
    public static void ASplitModelMakesAPrefab()
    {
        using var yard = new Yard();
        yard.Write("Art/two.glb", Triangle("""{"name": "one", "mesh": 0, "translation": [0, 3, 0]}""").Binary()); yard.Write("Art/two.glb.import.json", """{"Model": {"Split": true}}""");
        Check.That(yard.Of("Art/two.glb").State == ImportState.Imported && yard.Has("Content/two_one.brm"), "a mesh for the node");
        var prefab = PrefabFile.Load(Path.Combine(yard.Root, "Content/Prefabs/two.prefab.json"));
        Check.That(prefab.Nodes.Count == 2 && prefab.Nodes[1].Parent == "1" && prefab.Nodes[1].Components["MeshRef"]["Mesh"].GetValue<string>() == "two_one.brm", "an entity for it below the root");
        Check.Near(prefab.Nodes[1].Components["LocalTransform"]["Position"][1].GetValue<float>(), 3, 1e-5f, "in its place");
    }

    [Test]
    public static void TexturesAsTheyAreAskedFor()
    {
        byte[] Pixels() { var p = new byte[16 * 16 * 4]; for (int i = 0; i < p.Length; i += 4) { p[i] = 10; p[i + 1] = 200; p[i + 2] = 30; p[i + 3] = 255; } return p; }
        var one = TexturePreparation.Build(Pixels(), 16, 16, new TextureSettings { Use = TextureKind.Single, Channel = 2, Compress = false, MaxSize = 8, Mips = false }.Options(TextureKind.Auto));
        Check.That(one.Width == 8 && one.Levels.Length == 1 && one.Levels[0][0] == 200 && one.Levels[0][2] == 200, "one channel in all, halved once, no smaller levels");
        var flipped = TexturePreparation.Build(Pixels(), 16, 16, new TextureSettings { FlipGreen = true, Compress = false, Mips = false }.Options(TextureKind.Normal));
        Check.That(flipped.Levels[0][1] == 55, "green turned round for a normal map");
        using var file = new MemoryStream();
        var packed = TexturePreparation.Build(Pixels(), 16, 16, new TextureSettings().Options(TextureKind.Colour));
        packed.Write(file);
        Check.That(packed.Levels.Length == 5 && file.Length == 16 + 5 * 4 + packed.Levels.Sum(l => l.Length), "BC7 with every level");
        Check.That(TextureImporter.KindOf("brick_normal") == TextureKind.Normal && TextureImporter.KindOf("brick_ORM") == TextureKind.Mask && TextureImporter.KindOf("normal") == TextureKind.Colour, "by the last word of the name");
    }
}
