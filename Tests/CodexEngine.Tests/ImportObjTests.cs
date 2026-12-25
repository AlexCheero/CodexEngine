using System.Numerics;
using System.Text;
using CodexEngine.Import;
using CodexEngine.Runtime.Content;

namespace CodexEngine.Tests;

/// <summary>Wavefront files with their materials, the packed maps of a model, imports beside other work, and Blender by a stand-in.</summary>
static class ImportObjTests
{
    static ImportedModel Read(string text, Dictionary<string, string> files = null) => ObjReader.Read(Encoding.UTF8.GetBytes(text), Path.GetFullPath("/art/thing.obj"),
        p => files != null && files.TryGetValue(Path.GetFileName(p), out var t) ? Encoding.UTF8.GetBytes(t) : throw new FileNotFoundException("no " + p));

    static string Refusal(string text) { try { Read(text); return null; } catch (InvalidDataException e) { return e.Message; } }

    [Test]
    public static void ObjectsBecomeNodes()
    {
        var model = Read("""
            # a comment
            v 0 0 0 1 .5 0
            v 1 0 0
            v 1 1 0   # another
            v 0 1 0
            v 0 0 1
            vn 0 0 1
            vt .25
            o first part
            f 1//1 2//1 3//1 4//1
            g second
            f 1/1 2/1 3/1
            f -1 -2 -3
            o nothing
            l 1 2
            """);
        Check.That(model.Nodes.Select(n => n.Name).SequenceEqual(["first_part", "second"]) && model.Meshes.Count == 2, "an object with faces is a node");
        var a = model.Meshes[0].Primitives.Single(); var b = model.Meshes[1].Primitives.Single();
        Check.That(a.Indices.SequenceEqual([0, 1, 2, 0, 2, 3]) && a.Positions.Length == 4 && a.Normals.All(n => n == Vector3.UnitZ) && a.Uvs.Length == 0, "a fan of a polygon, its corners once each");
        Check.That(b.Normals == null && b.Uvs.Single().Take(3).All(u => u == new Vector2(.25f, 1)) && b.Positions[3] == Vector3.UnitZ && b.Positions[4] == Vector3.UnitY, "uvs, and corners counted back");
        Check.That(Vector4.Distance(a.Colors[0], new(1, .2140f, 0, 1)) < 1e-3f && a.Colors[1] == Vector4.One, "colours by vertex, as light");
    }

    [Test]
    public static void MaterialsComeFromTheLibrary()
    {
        var library = new Dictionary<string, string> { ["my things.mtl"] = """
            Kd 9 9 9
            newmtl red paint
            Kd 1 0 .5
            Ke .5
            Ns 0
            d .25
            map_Kd -s 2 4 1 -o .5 .25 -bm .3 maps\red paint.png
            map_Bump b.png
            newmtl steel
            Pr .3
            Pm 1
            Tr 0
            norm n.png
            map_Ke glow.png
            map_Kd maps/red paint.png
            """ };
        var model = Read("mtllib my things.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl red paint\nf 1 2 3\nusemtl steel\nf 1 2 3\nf 3 2 1\nusemtl lost\nf 1 2 3\n", library);
        var red = model.Materials[0]; var steel = model.Materials[1];
        Check.That(model.Materials.Count == 2 && red.File.Name == "red paint" && steel.File.Name == "steel", "both are there");
        Check.That(model.Meshes[0].Primitives.Select(p => (p.Material, p.Indices.Length)).SequenceEqual([(0, 3), (1, 6), (-1, 3)]), "faces by their material");
        Check.That(model.Warnings.Any(w => w.Contains("lost")) && model.Warnings.Any(w => w.Contains("map_Bump")), "what is not there or not read is told");
        Check.That(red.File.BaseColor.X == 1 && red.File.BaseColor.W == .25f && red.File.Alpha == MaterialAlpha.Blend && red.File.Roughness == 1, "colours");
        Check.Near(red.File.Emissive.Y, .2140f, 1e-3f, "one number for all three");
        Check.That(steel.File.Roughness == .3f && steel.File.Metallic == 1 && steel.File.Alpha == MaterialAlpha.Opaque && steel.File.Emissive == Vector3.One, "a metal, and a glow by its map alone");
        Check.That(model.Images.Count == 3 && red.BaseColor.Image == steel.BaseColor.Image && model.Images[red.BaseColor.Image].Path == Path.GetFullPath("/art/maps/red paint.png"), "one picture once, by a name with a space");
        // The library's v runs up and ours down: a place of the mesh is at the same texel either way.
        Check.That(red.BaseColor.Scale == new Vector2(2, 4), "its scale");
        foreach (float v in new[] { 0, .3f, 1 }) Check.Near((1 - v) * red.BaseColor.Scale.Y + red.BaseColor.Offset.Y, 1 - (v * 4 + .25f), 1e-5f, $"the place in the picture of v {v}");
        model = Read("mtllib none.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3");
        Check.That(model.Warnings.Single().Contains("none.mtl"), "a library that is not there is told");
    }

    [Test]
    public static void AWrongObjIsRefusedByLine()
    {
        Check.That(Refusal("v 0 0 0\n") == "the .obj has no faces", "no faces");
        foreach (var (text, word) in new[] { ("v 0 0", "line 1"), ("v 0 0 x", "line 1"), ("\n\nv 0 0 0\nf 1 1 x", "line 4: a face names x"), ("v 0 0 0\nf 1 1 0", "a face names 0 of 1"), ("v 0 0 0\nf 1 1 -2", "names -2"), ("v 0 0 0\nf 1/1 1 1", "of 0"), ("v 0 0 0\nf 1//9 1 1", "of 0"), ("vn 1", "line 1") })
            Check.That(Refusal(text)?.Contains(word) == true, $"\"{text}\" says {Refusal(text)}, not {word}");
        // (a line that goes on in the next is two lines of the file)
        Check.That(Refusal("v 0 0 \\\n0\nv 1 0 0\nf 1 2 5") == "line 4: a face names 5 of 2", Refusal("v 0 0 \\\n0\nv 1 0 0\nf 1 2 5"));
        Check.That(Read("v 0 0 \\\n0\nv 1 0 0\nv 1 1 0\nf 1 2 \\\n3").Meshes[0].Primitives[0].Indices.Length == 3, "it is read as one");
    }

    // ---------------------------------------------------------------- a project
    sealed class Yard : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("codex-import-obj").FullName;
        public readonly ImportProject Project;
        public readonly ImporterRegistry Registry = new();
        public Yard(string more = "") { Write("codex.project.json", $$"""{"Name": "yard", "Sources": ["Art"]{{more}}}"""); Directory.CreateDirectory(Path.Combine(Root, "Art")); Project = ImportProject.Load(Root); }
        public string At(string path) => Path.Combine(Root, path);
        public void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));
        public void Write(string path, byte[] bytes) { Directory.CreateDirectory(Path.GetDirectoryName(At(path))); File.WriteAllBytes(At(path), bytes); }
        public ImportReport Run() => new ImportRun(Project, Registry).Run(new ImportOptions { Jobs = 2 });
        public void Dispose() => Directory.Delete(Root, true);
    }

    static byte[] Picture(int side, Func<int, int, (byte, byte, byte)> color)
    {
        // (an uncompressed .tga)
        var file = new byte[18 + side * side * 3];
        file[2] = 2; file[12] = (byte)side; file[14] = (byte)side; file[16] = 24; file[17] = 0x20;
        for (int y = 0, o = 18; y < side; y++) for (int x = 0; x < side; x++, o += 3) (file[o + 2], file[o + 1], file[o]) = color(x, y);
        return file;
    }

    const string Quad = "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\n";

    [Test]
    public static void AnObjIsImportedWithItsPictures()
    {
        using var yard = new Yard();
        yard.Write("Art/box.obj", "mtllib box.mtl\n" + Quad + "usemtl wood\nf 1/1 2/2 3/3 4/4\nusemtl bare\nf 4/4 3/3 2/2\n");
        yard.Write("Art/box.mtl", "newmtl wood\nmap_Kd wood.tga\nnorm bumps.tga\nnewmtl bare\nmap_Kd missing.png\n");
        yard.Write("Art/wood.tga", Picture(8, (x, y) => (200, 100, 50))); yard.Write("Art/bumps.tga", Picture(8, (x, y) => (128, 128, 255)));
        yard.Write("Art/import.json", """{"Model": {"PackMaps": true}, "Files": {"wood.tga": {"Skip": true}}}""");
        var found = ObjReader.References(File.ReadAllBytes(yard.At("Art/box.obj")), yard.At("Art/box.obj"));
        Check.That(found.Select(f => (Path.GetFileName(f.Path), f.Use)).SequenceEqual([("wood.tga", TextureKind.Colour), ("bumps.tga", TextureKind.Normal), ("missing.png", TextureKind.Colour)]), "what its pictures are for");
        var report = yard.Run();
        var box = report.Results.Single(r => r.Source == "Art/box.obj");
        Check.That(box.State == ImportState.Imported, box.Error);
        Check.That(box.Warnings.Any(w => w.Contains("missing.png")), "a picture that is not there is told: " + string.Join("; ", box.Warnings));
        var wood = MaterialFile.Load(yard.At("Content/box_wood.material.json"));
        Check.That(wood.BaseColorMap.Texture == "Textures/box_wood.btex" && wood.NormalMap.Texture == "Textures/bumps.btex", "its maps");
        Check.That(wood.ReliefMap != null && wood.DetailMap == null && File.Exists(yard.At("Content/" + wood.ReliefMap.Texture)), "packed as the engine draws them");
        foreach (var again in yard.Run().Results) Check.That(again.State == ImportState.UpToDate, $"then nothing is left to do, and {again.Source} is {again.State}: {again.Reason} {again.Error}");
        yard.Write("Art/box.mtl", "newmtl wood\nKd 0 0 1\nnewmtl bare\n");
        Check.That(yard.Run().Results.Single(r => r.Source == "Art/box.obj") is { State: ImportState.Imported, Reason: "Art/box.mtl changed" }, "its library makes it anew");
    }

    // (what the service tells comes from another thread and by a watcher: it is asked until it has, and only never is a failure)
    static bool Until(ImportService service, Func<bool> done)
    {
        for (int i = 0; i < 2000; i++) { service.Poll(); if (done()) return true; Thread.Sleep(10); }
        return false;
    }

    [Test]
    public static void ImportsRunBesideOtherWork()
    {
        using var yard = new Yard();
        yard.Write("Art/a.obj", Quad + "f 1 2 3\n"); yard.Write("Art/b.obj", "nothing");
        using var service = new ImportService(yard.Project, yard.Registry, watching: true);
        var told = new List<ImportResult>(); var runs = new List<ImportReport>(); var failed = new List<string>();
        service.Imported += told.Add; service.Finished += runs.Add; service.Failed += failed.Add;
        service.Request(new ImportOptions());
        Check.That(told.Count == 0, "nothing is told but by asking");
        Check.That(Until(service, () => runs.Count == 1), "the run comes to its end");
        Check.That(told.Count == 2 && told.Single(t => t.State == ImportState.Failed).Error.Contains("no faces") && File.Exists(yard.At("Content/a.brm")) && !service.Busy, "each source, then the run");
        told.Clear();
        yard.Write("Art/b.obj", Quad + "f 1 2 3 4\n");
        Check.That(Until(service, () => told.Any(t => t.Source == "Art/b.obj" && t.State == ImportState.Imported)), "a source that changes is imported again");
        Check.That(told.All(t => t.Source == "Art/b.obj"), "and no other is told");
        // A run that cannot be: its manifest is a folder.
        using var bad = new Yard();
        Directory.CreateDirectory(bad.Project.Manifest); bad.Write("Art/a.obj", Quad + "f 1 2 3\n");
        using var second = new ImportService(bad.Project, bad.Registry, watching: false);
        string word = null;
        second.Failed += e => word = e; second.Request(new ImportOptions());
        Check.That(Until(second, () => word != null || !second.Busy) && Until(second, () => word != null), "one that cannot be done says why");
    }

    [Test]
    public static void BlenderConvertsWhatIsItsOwn()
    {
        if (OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CODEX_BLENDER") != null) return;
        using var yard = new Yard(""", "Blender": "blender.sh" """);
        void Blender(string script) { yard.Write("blender.sh", "#!/bin/sh\n" + script); File.SetUnixFileMode(yard.At("blender.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        ImportResult Run() => yard.Run().Results.Single();
        yard.Write("Art/thing.fbx", "a scene");
        Check.That(Run() is { State: ImportState.Failed } no && no.Error.Contains("did not start"), "none there");
        Blender("echo one; echo 'it went wrong' >&2; exit 3");
        Check.That(Run() is { State: ImportState.Failed } bad && bad.Error.Contains("it went wrong"), "its last words are told");
        Blender("exit 0");
        Check.That(Run() is { State: ImportState.Failed } empty && empty.Error.Contains("could not convert"), "one that makes nothing");
        // A triangle as a .glb.
        byte[] points = [.. new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }.SelectMany(BitConverter.GetBytes)];
        string json = """{"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],"meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]}],"bufferViews":[{"buffer":0,"byteLength":36}],"buffers":[{"byteLength":36}]}""";
        json = json.PadRight((json.Length + 3) / 4 * 4);
        yard.Write("made.glb", [.. "glTF"u8, .. BitConverter.GetBytes(2), .. BitConverter.GetBytes(12 + 8 + json.Length + 8 + 36), .. BitConverter.GetBytes(json.Length), .. "JSON"u8, .. Encoding.ASCII.GetBytes(json), .. BitConverter.GetBytes(36), .. "BIN\0"u8, .. points]);
        Blender($"echo \"$*\" >> \"{yard.At("calls")}\"\nfor last; do :; done\ncp \"{yard.At("made.glb")}\" \"$last\"");
        var made = Run();
        Check.That(made.State == ImportState.Imported && File.Exists(yard.At("Content/thing.brm")), "what it made is imported: " + made.Error);
        string calls = File.ReadAllText(yard.At("calls"));
        Check.That(calls.Contains("--background") && calls.Contains(yard.At("Art/thing.fbx")) && File.Exists(yard.At(".codex/import/blender_to_glb.py")), calls);
        yard.Write("Art/thing.fbx.import.json", """{"Model": {"Scale": 2}}""");
        Check.That(Run().State == ImportState.Imported && File.ReadAllLines(yard.At("calls")).Length == 1, "other settings do not convert it again");
    }
}
