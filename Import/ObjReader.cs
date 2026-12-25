using System.Globalization;
using System.Numerics;
using CodexEngine.Runtime.Content;

namespace CodexEngine.Import;

/// <summary>Reads Wavefront .obj with its .mtl: polygons (as fans), normals, uvs, vertex colours, an object or group a node, and the material's colours and maps.</summary>
public static class ObjReader
{
    public static ImportedModel Read(byte[] bytes, string path, Func<string, byte[]> read)
    {
        var model = new ImportedModel();
        string folder = Path.GetDirectoryName(Path.GetFullPath(path));
        var positions = new List<Vector3>(); var colors = new List<Vector4>(); var normals = new List<Vector3>(); var uvs = new List<Vector2>();
        var materials = new Dictionary<string, int>(StringComparer.Ordinal);
        var parts = new Dictionary<int, Part>();
        string name = Path.GetFileNameWithoutExtension(path);
        int material = -1, line = 0;
        bool colored = false;
        foreach (var (words, at) in Lines(bytes))
        {
            line = at;
            if (words.Length == 0) continue;
            switch (words[0])
            {
                case "v":
                    positions.Add(new(F(1), F(2), F(3)));
                    colored |= words.Length >= 7;
                    // (written as they are seen)
                    colors.Add(words.Length >= 7 ? new(Linear(F(4)), Linear(F(5)), Linear(F(6)), 1) : Vector4.One);
                    break;
                case "vn": normals.Add(new(F(1), F(2), F(3))); break;
                case "vt": uvs.Add(new(F(1), 1 - (words.Length > 2 ? F(2) : 0))); break;
                case "o" or "g":
                    Finish();
                    name = words.Length > 1 ? string.Join('_', words.Skip(1)) : name;
                    break;
                case "mtllib":
                    Library(model, materials, Path.GetFullPath(Path.Combine(folder, string.Join(' ', words.Skip(1)).Replace('\\', '/'))), read);
                    break;
                case "usemtl":
                    if (!materials.TryGetValue(string.Join(' ', words.Skip(1)), out material)) { material = -1; model.Warn($"no material {string.Join(' ', words.Skip(1))}"); }
                    break;
                case "f":
                    if (words.Length < 4) break;
                    if (!parts.TryGetValue(material, out var part)) parts[material] = part = new Part();
                    int first = Corner(part, words[1]), last = Corner(part, words[2]);
                    for (int i = 3; i < words.Length; i++) { int next = Corner(part, words[i]); part.Indices.Add(first); part.Indices.Add(last); part.Indices.Add(next); last = next; }
                    break;
            }

            float F(int i) => i < words.Length && float.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : throw new InvalidDataException($"line {line}: a number is missing or wrong");
        }
        Finish();
        if (model.Nodes.Count == 0) throw new InvalidDataException("the .obj has no faces");
        return model;

        int Corner(Part part, string text)
        {
            if (part.Known.TryGetValue(text, out int known)) return known;
            var ids = text.Split('/');
            int p = Place(ids[0], positions.Count), t = ids.Length > 1 && ids[1].Length > 0 ? Place(ids[1], uvs.Count) : -1, n = ids.Length > 2 && ids[2].Length > 0 ? Place(ids[2], normals.Count) : -1;
            part.Positions.Add(positions[p]); part.Colors.Add(colors[p]);
            part.Uvs.Add(t >= 0 ? uvs[t] : default); part.Normals.Add(n >= 0 ? normals[n] : default);
            part.HasNormals &= n >= 0; part.HasUvs |= t >= 0;
            return part.Known[text] = part.Positions.Count - 1;
        }

        // (counted from 1, or back from the last one so far)
        int Place(string text, int count)
        {
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) throw new InvalidDataException($"line {line}: a face names {text}");
            i = i < 0 ? count + i : i - 1;
            return (uint)i < (uint)count ? i : throw new InvalidDataException($"line {line}: a face names {text} of {count}");
        }

        void Finish()
        {
            if (parts.Count == 0) return;
            var mesh = new ImportedMesh { Name = name };
            foreach (var (its, part) in parts)
                mesh.Primitives.Add(new ImportedPrimitive
                {
                    Material = its, Positions = part.Positions.ToArray(), Normals = part.HasNormals ? part.Normals.ToArray() : null, Uvs = part.HasUvs ? [part.Uvs.ToArray()] : [],
                    Colors = colored ? part.Colors.ToArray() : null, Indices = part.Indices.ToArray(),
                });
            model.Nodes.Add(new ImportedNode { Name = name, Mesh = model.Meshes.Count });
            model.Meshes.Add(mesh);
            parts.Clear();
        }
    }

    sealed class Part
    {
        public readonly Dictionary<string, int> Known = new(StringComparer.Ordinal);
        public readonly List<Vector3> Positions = new(), Normals = new();
        public readonly List<Vector4> Colors = new();
        public readonly List<Vector2> Uvs = new();
        public readonly List<int> Indices = new();
        public bool HasNormals = true, HasUvs;
    }

    /// <summary>The image files its material libraries name, with what for.</summary>
    public static List<ImportReference> References(byte[] bytes, string path)
    {
        var found = new List<ImportReference>();
        string folder = Path.GetDirectoryName(Path.GetFullPath(path));
        foreach (var (words, _) in Lines(bytes))
        {
            if (words.Length < 2 || words[0] != "mtllib") continue;
            string library = Path.GetFullPath(Path.Combine(folder, string.Join(' ', words.Skip(1)).Replace('\\', '/')));
            if (!File.Exists(library)) continue;
            var model = new ImportedModel();
            Library(model, new(), library, File.ReadAllBytes);
            foreach (var m in model.Materials)
                foreach (var (map, use) in new[] { (m.BaseColor, TextureKind.Colour), (m.Normal, TextureKind.Normal), (m.Emissive, TextureKind.Colour) })
                    if (map != null && !found.Exists(f => f.Path == model.Images[map.Image].Path)) found.Add(new(model.Images[map.Image].Path, use));
        }
        return found;
    }

    static void Library(ImportedModel model, Dictionary<string, int> names, string path, Func<string, byte[]> read)
    {
        string folder = Path.GetDirectoryName(path);
        byte[] bytes;
        try { bytes = read(path); }
        catch (IOException e) { model.Warn(e.Message); return; }
        ImportedMaterial material = null;
        foreach (var (words, _) in Lines(bytes))
        {
            if (words.Length < 2) continue;
            if (words[0] == "newmtl")
            {
                material = new ImportedMaterial { File = new MaterialFile { Name = string.Join(' ', words.Skip(1)) } };
                names[material.File.Name] = model.Materials.Count;
                model.Materials.Add(material);
                continue;
            }
            if (material == null) continue;
            var file = material.File;
            switch (words[0])
            {
                case "Kd": file.BaseColor = new(Color(words), file.BaseColor.W); break;
                case "d": file.BaseColor = file.BaseColor with { W = Number(words[^1], 1) }; Glass(file); break;
                case "Tr": file.BaseColor = file.BaseColor with { W = 1 - Number(words[^1], 0) }; Glass(file); break;
                case "Ke": file.Emissive = Color(words); break;
                // The exponent of a Blinn highlight as the roughness with one as wide.
                case "Ns": file.Roughness = Math.Clamp(MathF.Pow(2 / (Number(words[1], 0) + 2), .25f), 0, 1); break;
                case "Pr": file.Roughness = Number(words[1], 1); break;
                case "Pm": file.Metallic = Number(words[1], 0); break;
                case "map_Kd": material.BaseColor = Map(words); break;
                case "map_Ke": material.Emissive = Map(words); if (file.Emissive == Vector3.Zero) file.Emissive = Vector3.One; break;
                case "norm" or "map_Kn": material.Normal = Map(words); break;
                case "map_Bump" or "map_bump" or "bump" or "map_d" or "map_Pr" or "map_Pm": model.Warn($"{file.Name}: {words[0]} is not read"); break;
            }
        }

        static void Glass(MaterialFile file) { if (file.BaseColor.W < 1) file.Alpha = MaterialAlpha.Blend; }

        // Options (-s 1 1 1, -bm .5) come before the file's name.
        ImportedMap Map(string[] words)
        {
            int at = 1;
            var map = new ImportedMap();
            while (at < words.Length - 1 && words[at].StartsWith('-'))
            {
                string option = words[at++];
                var numbers = new List<float>();
                while (at < words.Length - 1 && numbers.Count < 3 && float.TryParse(words[at], NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) { numbers.Add(v); at++; }
                if (numbers.Count == 0) at++;
                if (option == "-s" && numbers.Count > 0) map.Scale = new(numbers[0], numbers.Count > 1 ? numbers[1] : 1);
                // (v runs the other way here)
                if (option == "-o" && numbers.Count > 0) map.Offset = new(numbers[0], numbers.Count > 1 ? -numbers[1] : 0);
            }
            string image = Path.GetFullPath(Path.Combine(folder, string.Join(' ', words.Skip(at)).Replace('\\', '/')));
            // (turned upside down, the picture is scaled about its foot)
            map.Offset += new Vector2(0, 1 - map.Scale.Y);
            map.Image = model.Images.FindIndex(i => i.Path == image);
            if (map.Image < 0) { map.Image = model.Images.Count; model.Images.Add(new ImportedImage { Name = Path.GetFileNameWithoutExtension(image), Path = image }); }
            return map;
        }
    }

    static float Number(string text, float otherwise) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : otherwise;
    static Vector3 Color(string[] words)
    {
        float r = Linear(Number(words[1], 0));
        return words.Length > 3 ? new(r, Linear(Number(words[2], 0)), Linear(Number(words[3], 0))) : new(r);
    }
    static float Linear(float c) => c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f);

    static IEnumerable<(string[] Words, int Line)> Lines(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes));
        int number = 0;
        while (reader.ReadLine() is { } line)
        {
            number++;
            // (a line that ends in a backslash goes on in the next)
            int at = number;
            while (line.EndsWith('\\') && reader.ReadLine() is { } more) { line = line[..^1] + " " + more; number++; }
            int comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];
            yield return (line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries), at);
        }
    }
}
