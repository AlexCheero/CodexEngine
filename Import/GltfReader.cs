using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using CodexEngine.Runtime.Content;

namespace CodexEngine.Import;

/// <summary>
/// Reads glTF 2.0, .gltf and .glb: meshes with every attribute the engine's formats hold, nodes, skins, animations, metallic-roughness
/// materials, buffers and images inside or beside the file. Compressed geometry (Draco, meshopt) and images of kinds the engine does
/// not read are refused by name; other extensions a file only uses are left out with a warning.
/// </summary>
public sealed class GltfReader
{
    // The parts of the format that are read. What is not here is not looked at.
    sealed record Document(Asset Asset, int? Scene, Scene[] Scenes, Node[] Nodes, Mesh[] Meshes, Accessor[] Accessors, View[] BufferViews, Buffer[] Buffers,
        Material[] Materials, Texture[] Textures, Image[] Images, Skin[] Skins, Animation[] Animations, string[] ExtensionsUsed, string[] ExtensionsRequired);
    sealed record Asset(string Version, string MinVersion);
    sealed record Scene(int[] Nodes);
    sealed record Node(string Name, int[] Children, float[] Matrix, float[] Translation, float[] Rotation, float[] Scale, int? Mesh, int? Skin);
    sealed record Mesh(string Name, Primitive[] Primitives);
    sealed record Primitive(Dictionary<string, int> Attributes, int? Indices, int? Material, int? Mode, JsonElement[] Targets, Dictionary<string, JsonElement> Extensions);
    sealed record Accessor(int? BufferView, int ByteOffset, int ComponentType, bool Normalized, int Count, string Type, Sparse Sparse);
    sealed record Sparse(int Count, SparseIndices Indices, SparseValues Values);
    sealed record SparseIndices(int BufferView, int ByteOffset, int ComponentType);
    sealed record SparseValues(int BufferView, int ByteOffset);
    sealed record View(int Buffer, int ByteOffset, int ByteLength, int? ByteStride, Dictionary<string, JsonElement> Extensions);
    sealed record Buffer(string Uri, int ByteLength);
    sealed record Material(string Name, Surface PbrMetallicRoughness, Map NormalTexture, Map OcclusionTexture, Map EmissiveTexture, float[] EmissiveFactor,
        string AlphaMode, float? AlphaCutoff, bool DoubleSided, Dictionary<string, JsonElement> Extensions);
    sealed record Surface(float[] BaseColorFactor, Map BaseColorTexture, float? MetallicFactor, float? RoughnessFactor, Map MetallicRoughnessTexture);
    sealed record Map(int Index, int TexCoord, float? Scale, float? Strength, Dictionary<string, JsonElement> Extensions);
    sealed record Texture(int? Source, Dictionary<string, JsonElement> Extensions);
    sealed record Image(string Name, string Uri, string MimeType, int? BufferView);
    sealed record Skin(string Name, int[] Joints, int? InverseBindMatrices);
    sealed record Animation(string Name, Channel[] Channels, Sampler[] Samplers);
    sealed record Channel(int Sampler, Target Target);
    sealed record Target(int? Node, string Path);
    sealed record Sampler(int Input, int Output, string Interpolation);

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    /// <summary>Read, or of no consequence for what is.</summary>
    static readonly string[] Known = ["KHR_texture_transform", "KHR_materials_emissive_strength", "KHR_mesh_quantization", "KHR_materials_unlit"];

    readonly Document file;
    readonly byte[] inside;
    readonly string folder;
    readonly Func<string, byte[]> read;
    readonly byte[][] buffers;
    readonly ImportedModel model = new();

    /// <param name="read">Reads a file beside the model's, by its full path.</param>
    public static ImportedModel Read(byte[] bytes, string path, Func<string, byte[]> read)
    {
        try { return new GltfReader(bytes, path, read).Read(); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException or NullReferenceException) { throw new InvalidDataException("the glTF is damaged: something in it names what is not there", e); }
    }

    /// <summary>The image files it names, with what its materials use each for.</summary>
    public static List<ImportReference> References(byte[] bytes, string path)
    {
        var reader = new GltfReader(bytes, path, _ => throw new InvalidOperationException());
        var found = new List<ImportReference>();
        foreach (var m in reader.file.Materials ?? [])
        {
            Add(m.PbrMetallicRoughness?.BaseColorTexture, TextureKind.Colour); Add(m.PbrMetallicRoughness?.MetallicRoughnessTexture, TextureKind.Mask);
            Add(m.NormalTexture, TextureKind.Normal); Add(m.OcclusionTexture, TextureKind.Mask); Add(m.EmissiveTexture, TextureKind.Colour);
        }
        return found;

        void Add(Map map, TextureKind use)
        {
            if (map == null || reader.file.Textures == null || (uint)map.Index >= (uint)reader.file.Textures.Length || reader.file.Textures[map.Index].Source is not { } image) return;
            if (reader.file.Images != null && (uint)image < (uint)reader.file.Images.Length && reader.file.Images[image].Uri is { } uri && !IsData(uri))
            {
                string at = reader.Beside(uri);
                if (!found.Exists(f => f.Path == at)) found.Add(new(at, use));
            }
        }
    }

    GltfReader(byte[] bytes, string path, Func<string, byte[]> read)
    {
        this.read = read;
        folder = Path.GetDirectoryName(Path.GetFullPath(path));
        ReadOnlySpan<byte> json = bytes;
        if (bytes.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 0x46546C67) (json, inside) = Chunks(bytes);
        else if (json.StartsWith("\uFEFF"u8)) json = json[3..];
        try { file = JsonSerializer.Deserialize<Document>(json, Json); }
        catch (JsonException e) { throw new InvalidDataException("not a glTF file: " + e.Message, e); }
        if (file?.Asset?.Version == null) throw new InvalidDataException("not a glTF file: it does not say its version");
        if (!file.Asset.Version.StartsWith("2.") || file.Asset.MinVersion is { } least && least != "2.0") throw new InvalidDataException($"glTF {file.Asset.MinVersion ?? file.Asset.Version}: only 2.0 is read");
        foreach (string needed in file.ExtensionsRequired ?? [])
            if (!Known.Contains(needed)) throw new InvalidDataException(Refusal(needed));
        foreach (string used in file.ExtensionsUsed ?? [])
            if (!Known.Contains(used)) model.Warn($"{used} is not read");
        buffers = new byte[file.Buffers?.Length ?? 0][];
    }

    static string Refusal(string extension) => extension switch
    {
        "KHR_draco_mesh_compression" => "its meshes are compressed with Draco, which is not read: export it without mesh compression",
        "EXT_meshopt_compression" or "KHR_meshopt_compression" => "its buffers are compressed with meshopt, which is not read: export it without compression, or run gltfpack without -c",
        "KHR_texture_basisu" => "its images are KTX2 (Basis Universal), which are not read: export them as PNG or JPEG",
        "EXT_texture_webp" or "EXT_texture_avif" => "its images are WebP or AVIF, which are not read: export them as PNG or JPEG",
        _ => $"it cannot be shown without {extension}, which is not read"
    };

    static (byte[] Json, byte[] Binary) Chunks(byte[] bytes)
    {
        if (bytes.Length < 20) throw new InvalidDataException("the .glb is cut short");
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
        if (version != 2) throw new InvalidDataException($".glb version {version}: only 2 is read");
        byte[] json = null, binary = null;
        for (int at = 12; at + 8 <= bytes.Length;)
        {
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)), type = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4));
            if (length > bytes.Length - at - 8) throw new InvalidDataException("the .glb is cut short");
            var chunk = bytes.AsSpan(at + 8, (int)length);
            if (type == 0x4E4F534A) json ??= chunk.ToArray();
            else if (type == 0x004E4942) binary ??= chunk.ToArray();
            at += 8 + (int)length;
        }
        return (json ?? throw new InvalidDataException("the .glb holds no JSON"), binary);
    }

    ImportedModel Read()
    {
        Nodes(); Images(); Materials(); Meshes(); Skins(); Animations();
        return model;
    }

    // ---------------------------------------------------------------- nodes
    void Nodes()
    {
        var nodes = file.Nodes ?? [];
        // Only the scene shown: a file may hold others, or things in none.
        var used = new bool[nodes.Length];
        var tops = file.Scenes is { Length: > 0 } scenes ? scenes[file.Scene ?? 0].Nodes ?? [] : Enumerable.Range(0, nodes.Length).Except(nodes.SelectMany(n => n.Children ?? [])).ToArray();
        var open = new Stack<int>(tops);
        while (open.TryPop(out int i))
        {
            if (used[i]) throw new InvalidDataException($"node {i} hangs in the tree twice");
            used[i] = true;
            foreach (int child in nodes[i].Children ?? []) open.Push(child);
        }
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            var to = new ImportedNode { Name = string.IsNullOrWhiteSpace(n.Name) ? $"node_{i}" : n.Name, Mesh = used[i] ? n.Mesh ?? -1 : -1, Skin = n.Skin ?? -1 };
            if (n.Matrix is { Length: 16 } m)
            {
                // (columns for column vectors are rows for row vectors: the same sixteen numbers)
                var matrix = new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
                if (!Matrix4x4.Decompose(matrix, out to.Scale, out to.Rotation, out to.Position))
                {
                    model.Warn($"{to.Name}: its matrix is no move, turn and scale; the nearest is taken");
                    to.Position = matrix.Translation; to.Rotation = Quaternion.Identity;
                    to.Scale = new(new Vector3(m[0], m[1], m[2]).Length(), new Vector3(m[4], m[5], m[6]).Length(), new Vector3(m[8], m[9], m[10]).Length());
                }
            }
            if (n.Translation is { Length: 3 } t) to.Position = new(t[0], t[1], t[2]);
            if (n.Rotation is { Length: 4 } r) to.Rotation = Quaternion.Normalize(new(r[0], r[1], r[2], r[3]));
            if (n.Scale is { Length: 3 } s) to.Scale = new(s[0], s[1], s[2]);
            model.Nodes.Add(to);
        }
        for (int i = 0; i < nodes.Length; i++) foreach (int child in nodes[i].Children ?? []) model.Nodes[child].Parent = i;
    }

    // ---------------------------------------------------------------- images and materials
    static bool IsData(string uri) => uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
    string Beside(string uri) => Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(uri)));

    static byte[] Data(string uri)
    {
        int comma = uri.IndexOf(',');
        if (comma < 0 || !uri.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("data in the glTF is not base64");
        try { return Convert.FromBase64String(uri[(comma + 1)..]); }
        catch (FormatException e) { throw new InvalidDataException("data in the glTF is not base64", e); }
    }

    void Images()
    {
        for (int i = 0; i < (file.Images?.Length ?? 0); i++)
        {
            var image = file.Images[i];
            string name = image.Name;
            var to = new ImportedImage();
            if (image.Uri is { } uri && !IsData(uri)) { to.Path = Beside(uri); name = Path.GetFileNameWithoutExtension(to.Path); }
            else to.Data = image.Uri != null ? Data(image.Uri) : Bytes(image.BufferView ?? throw new InvalidDataException($"image {i} is nowhere")).ToArray();
            // (exporters name an image after its file)
            if (Path.GetExtension(name ?? "").ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".tga") name = Path.GetFileNameWithoutExtension(name);
            to.Name = string.IsNullOrWhiteSpace(name) ? $"image_{i}" : name;
            model.Images.Add(to);
        }
    }

    ImportedMap MapOf(Map map)
    {
        if (map == null) return null;
        var texture = file.Textures[map.Index];
        if (texture.Source is not { } image)
        {
            model.Warn($"texture {map.Index} has no PNG or JPEG image and is left out");
            return null;
        }
        var to = new ImportedMap { Image = image, UvSet = map.TexCoord };
        if (map.Extensions?.TryGetValue("KHR_texture_transform", out var move) == true)
        {
            if (move.TryGetProperty("offset"u8, out var offset)) to.Offset = new(offset[0].GetSingle(), offset[1].GetSingle());
            if (move.TryGetProperty("scale"u8, out var scale)) to.Scale = new(scale[0].GetSingle(), scale[1].GetSingle());
            if (move.TryGetProperty("rotation"u8, out var turn)) to.Rotation = turn.GetSingle();
            if (move.TryGetProperty("texCoord"u8, out var set)) to.UvSet = set.GetInt32();
        }
        return to;
    }

    void Materials()
    {
        for (int i = 0; i < (file.Materials?.Length ?? 0); i++)
        {
            var m = file.Materials[i];
            var pbr = m.PbrMetallicRoughness;
            var to = new ImportedMaterial
            {
                BaseColor = MapOf(pbr?.BaseColorTexture), MetallicRoughness = MapOf(pbr?.MetallicRoughnessTexture), Normal = MapOf(m.NormalTexture),
                Occlusion = MapOf(m.OcclusionTexture), Emissive = MapOf(m.EmissiveTexture),
            };
            var f = to.File;
            f.Name = string.IsNullOrWhiteSpace(m.Name) ? $"material_{i}" : m.Name;
            if (pbr?.BaseColorFactor is { Length: 4 } c) f.BaseColor = new(c[0], c[1], c[2], c[3]);
            f.Metallic = pbr?.MetallicFactor ?? 1; f.Roughness = pbr?.RoughnessFactor ?? 1;
            f.NormalScale = m.NormalTexture?.Scale ?? 1; f.OcclusionStrength = m.OcclusionTexture?.Strength ?? 1;
            if (m.EmissiveFactor is { Length: 3 } e) f.Emissive = new(e[0], e[1], e[2]);
            if (m.Extensions?.TryGetValue("KHR_materials_emissive_strength", out var glow) == true && glow.TryGetProperty("emissiveStrength"u8, out var strength)) f.Emissive *= strength.GetSingle();
            f.Unlit = m.Extensions?.ContainsKey("KHR_materials_unlit") == true;
            f.Alpha = m.AlphaMode switch { "MASK" => MaterialAlpha.Mask, "BLEND" => MaterialAlpha.Blend, _ => MaterialAlpha.Opaque };
            f.AlphaCutoff = m.AlphaCutoff ?? .5f;
            f.DoubleSided = m.DoubleSided;
            model.Materials.Add(to);
        }
    }

    // ---------------------------------------------------------------- meshes
    void Meshes()
    {
        for (int i = 0; i < (file.Meshes?.Length ?? 0); i++)
        {
            var mesh = file.Meshes[i];
            var to = new ImportedMesh { Name = string.IsNullOrWhiteSpace(mesh.Name) ? $"mesh_{i}" : mesh.Name };
            foreach (var primitive in mesh.Primitives ?? []) if (ReadPrimitive(primitive, to.Name) is { } made) to.Primitives.Add(made);
            model.Meshes.Add(to);
        }
    }

    ImportedPrimitive ReadPrimitive(Primitive p, string mesh)
    {
        int mode = p.Mode ?? 4;
        if (mode is < 4 or > 6) { model.Warn($"{mesh}: its points and lines are left out"); return null; }
        if (p.Attributes == null || !p.Attributes.TryGetValue("POSITION", out int at)) { model.Warn($"{mesh}: a part without positions is left out"); return null; }
        if (p.Extensions?.ContainsKey("KHR_draco_mesh_compression") == true && file.Accessors[at].BufferView == null) throw new InvalidDataException(Refusal("KHR_draco_mesh_compression"));
        if (p.Targets is { Length: > 0 }) model.Warn($"{mesh}: its morph targets are left out");

        var to = new ImportedPrimitive { Material = p.Material ?? -1, Positions = Vectors3(at) };
        int count = to.Positions.Length;
        if (p.Attributes.TryGetValue("NORMAL", out int normal)) to.Normals = Same(Vectors3(normal), "normals");
        if (to.Normals != null && p.Attributes.TryGetValue("TANGENT", out int tangent)) to.Tangents = Same(Vectors4(tangent), "tangents");
        var uvs = new List<Vector2[]>();
        while (p.Attributes.TryGetValue("TEXCOORD_" + uvs.Count, out int uv))
        {
            var values = Floats(uv, 2);
            var set = new Vector2[values.Length / 2];
            for (int i = 0; i < set.Length; i++) set[i] = new(values[2 * i], values[2 * i + 1]);
            uvs.Add(Same(set, "uvs"));
        }
        to.Uvs = uvs.ToArray();
        if (p.Attributes.TryGetValue("COLOR_0", out int color))
        {
            int parts = Parts(file.Accessors[color].Type);
            var values = Floats(color, parts);
            to.Colors = new Vector4[count];
            for (int i = 0; i < count; i++) to.Colors[i] = new(values[parts * i], values[parts * i + 1], values[parts * i + 2], parts == 4 ? values[parts * i + 3] : 1);
        }
        Weights(p, to, mesh);

        int[] corners = p.Indices is { } list ? Integers(list, 1) : Enumerable.Range(0, count).ToArray();
        foreach (int corner in corners) if ((uint)corner >= (uint)count) throw new InvalidDataException($"{mesh}: a triangle names vertex {corner} of {count}");
        to.Indices = mode == 4 ? corners[..(corners.Length / 3 * 3)] : Triangles(corners, fan: mode == 6);
        return to;

        T[] Same<T>(T[] values, string what) => values.Length == count ? values : throw new InvalidDataException($"{mesh}: {values.Length} {what} for {count} vertices");
    }

    static int[] Triangles(int[] corners, bool fan)
    {
        var to = new int[Math.Max(0, corners.Length - 2) * 3];
        for (int i = 0; i + 2 < corners.Length; i++)
        {
            // (each other triangle of a strip runs the other way)
            int turned = i & 1;
            (to[3 * i], to[3 * i + 1], to[3 * i + 2]) = fan ? (corners[0], corners[i + 1], corners[i + 2]) : (corners[i], corners[i + 1 + turned], corners[i + 2 - turned]);
        }
        return to;
    }

    /// <summary>The four strongest joints of each vertex, with shares that add up to 1.</summary>
    void Weights(Primitive p, ImportedPrimitive to, string mesh)
    {
        var sets = new List<(int[] Joints, float[] Weights)>();
        while (p.Attributes.TryGetValue("JOINTS_" + sets.Count, out int joints) && p.Attributes.TryGetValue("WEIGHTS_" + sets.Count, out int weights)) sets.Add((Integers(joints, 4), Floats(weights, 4)));
        if (sets.Count == 0) return;
        int count = to.Positions.Length, dropped = 0;
        to.Joints = new int[count * 4]; to.Weights = new Vector4[count];
        Span<int> best = stackalloc int[4];
        Span<float> share = stackalloc float[4];
        for (int v = 0; v < count; v++)
        {
            best.Clear(); share.Clear();
            foreach (var (joints, weights) in sets)
                for (int k = 0; k < 4; k++)
                {
                    float w = weights[4 * v + k];
                    if (!(w > 0)) continue;
                    int least = 0;
                    for (int j = 1; j < 4; j++) if (share[j] < share[least]) least = j;
                    if (share[least] > 0) dropped++;
                    if (w <= share[least]) continue;
                    share[least] = w; best[least] = joints[4 * v + k];
                }
            float sum = share[0] + share[1] + share[2] + share[3];
            if (sum <= 0) { share[0] = sum = 1; }
            for (int k = 0; k < 4; k++) to.Joints[4 * v + k] = best[k];
            to.Weights[v] = new Vector4(share[0], share[1], share[2], share[3]) / sum;
        }
        if (dropped > 0) model.Warn($"{mesh}: some vertices follow more than 4 bones; the strongest 4 are kept");
    }

    // ---------------------------------------------------------------- skins and animations
    void Skins()
    {
        foreach (var skin in file.Skins ?? [])
        {
            var to = new ImportedSkin { Joints = skin.Joints, InverseBind = new Matrix4x4[skin.Joints.Length] };
            Array.Fill(to.InverseBind, Matrix4x4.Identity);
            if (skin.InverseBindMatrices is { } at)
            {
                var m = Floats(at, 16);
                if (m.Length < to.Joints.Length * 16) throw new InvalidDataException($"a skin has {m.Length / 16} bind matrices for {to.Joints.Length} joints");
                for (int i = 0, o = 0; i < to.Joints.Length; i++, o += 16)
                    to.InverseBind[i] = new(m[o], m[o + 1], m[o + 2], m[o + 3], m[o + 4], m[o + 5], m[o + 6], m[o + 7], m[o + 8], m[o + 9], m[o + 10], m[o + 11], m[o + 12], m[o + 13], m[o + 14], m[o + 15]);
            }
            model.Skins.Add(to);
        }
    }

    void Animations()
    {
        for (int i = 0; i < (file.Animations?.Length ?? 0); i++)
        {
            var animation = file.Animations[i];
            var to = new ImportedAnimation { Name = string.IsNullOrWhiteSpace(animation.Name) ? $"clip_{i}" : animation.Name };
            foreach (var channel in animation.Channels ?? [])
            {
                if (channel.Target.Node is not { } node) continue;
                if (channel.Target.Path == "weights") { model.Warn($"{to.Name}: its morph target curves are left out"); continue; }
                var sampler = animation.Samplers[channel.Sampler];
                var track = new ImportedTrack
                {
                    Node = node, Times = Floats(sampler.Input, 1),
                    Target = channel.Target.Path switch { "translation" => ImportedTarget.Position, "rotation" => ImportedTarget.Rotation, "scale" => ImportedTarget.Scale, var other => throw new InvalidDataException($"{to.Name}: a curve for {other}") },
                    Curve = sampler.Interpolation switch { "STEP" => ImportedCurve.Step, "CUBICSPLINE" => ImportedCurve.Cubic, _ => ImportedCurve.Linear },
                };
                int parts = track.Target == ImportedTarget.Rotation ? 4 : 3;
                var values = Floats(sampler.Output, parts);
                track.Values = new Vector4[values.Length / parts];
                for (int k = 0; k < track.Values.Length; k++) track.Values[k] = new(values[parts * k], values[parts * k + 1], values[parts * k + 2], parts == 4 ? values[parts * k + 3] : 0);
                int wanted = track.Times.Length * (track.Curve == ImportedCurve.Cubic ? 3 : 1);
                if (track.Times.Length == 0) continue;
                if (track.Values.Length != wanted) throw new InvalidDataException($"{to.Name}: a curve has {track.Values.Length} values for {track.Times.Length} times");
                for (int k = 1; k < track.Times.Length; k++) if (track.Times[k] < track.Times[k - 1]) throw new InvalidDataException($"{to.Name}: a curve's times are not in order");
                to.Duration = Math.Max(to.Duration, track.Times[^1]);
                to.Tracks.Add(track);
            }
            if (to.Tracks.Count > 0) model.Animations.Add(to);
        }
    }

    // ---------------------------------------------------------------- accessors
    ReadOnlySpan<byte> Bytes(int view)
    {
        var v = file.BufferViews[view];
        if (v.Extensions?.Keys.FirstOrDefault(k => k.EndsWith("meshopt_compression")) is { } packed && (file.Buffers[v.Buffer].Uri == null && !(v.Buffer == 0 && inside != null))) throw new InvalidDataException(Refusal(packed));
        var buffer = buffers[v.Buffer] ??= Load(v.Buffer);
        if (v.ByteOffset < 0 || v.ByteLength < 0 || (long)v.ByteOffset + v.ByteLength > buffer.Length) throw new InvalidDataException($"the glTF reads past the end of buffer {v.Buffer}: a file is cut short, or not the one it was exported with");
        return buffer.AsSpan(v.ByteOffset, v.ByteLength);
    }

    byte[] Load(int index)
    {
        string uri = file.Buffers[index].Uri;
        if (uri == null) return index == 0 && inside != null ? inside : throw new InvalidDataException($"buffer {index} is nowhere");
        return IsData(uri) ? Data(uri) : read(Beside(uri));
    }

    static int Parts(string type) => type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => throw new InvalidDataException($"an accessor of {type}") };
    static int Size(int component) => component switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new InvalidDataException($"an accessor of component type {component}") };

    /// <summary>Goes through an accessor's values: those of its view, then the ones a sparse list puts in their place.</summary>
    T[] Values<T>(int index, int parts, Func<int, bool, ReadOnlyMemory<byte>, int, T> one)
    {
        var a = file.Accessors[index];
        if (Parts(a.Type) != parts) throw new InvalidDataException($"accessor {index} is {a.Type} where {parts} numbers are wanted");
        if (a.Count < 0) throw new InvalidDataException($"accessor {index} has {a.Count} elements");
        int size = Size(a.ComponentType), element = size * parts;
        var values = new T[checked(a.Count * parts)];
        if (a.BufferView is { } view) Take(view, a.ByteOffset, file.BufferViews[view].ByteStride is { } stride and > 0 ? stride : element, a.Count, null);
        if (a.Sparse is { Count: > 0 } sparse)
        {
            int wide = Size(sparse.Indices.ComponentType);
            ReadOnlyMemory<byte> places = Bytes(sparse.Indices.BufferView)[sparse.Indices.ByteOffset..].ToArray();
            var at = new int[sparse.Count];
            for (int i = 0; i < at.Length; i++) at[i] = (int)Integer(sparse.Indices.ComponentType, places.Span[(i * wide)..]);
            Take(sparse.Values.BufferView, sparse.Values.ByteOffset, element, sparse.Count, at);
        }
        return values;

        void Take(int view, int offset, int stride, int count, int[] at)
        {
            ReadOnlyMemory<byte> bytes = Bytes(view)[offset..].ToArray();
            if (count > 0 && (long)(count - 1) * stride + element > bytes.Length) throw new InvalidDataException($"accessor {index} reads past the end of its view");
            for (int i = 0; i < count; i++)
                for (int k = 0; k < parts; k++) values[(at == null ? i : at[i]) * parts + k] = one(a.ComponentType, a.Normalized, bytes, i * stride + k * size);
        }
    }

    static long Integer(int component, ReadOnlySpan<byte> at) => component switch
    {
        5120 => (sbyte)at[0], 5121 => at[0], 5122 => BinaryPrimitives.ReadInt16LittleEndian(at), 5123 => BinaryPrimitives.ReadUInt16LittleEndian(at),
        5125 => BinaryPrimitives.ReadUInt32LittleEndian(at), _ => throw new InvalidDataException("a fraction where a whole number is wanted")
    };

    static float Number(int component, bool normalized, ReadOnlyMemory<byte> bytes, int at)
    {
        var from = bytes.Span[at..];
        if (component == 5126) return BinaryPrimitives.ReadSingleLittleEndian(from);
        long v = Integer(component, from);
        if (!normalized) return v;
        return component switch { 5120 => Math.Max(v / 127f, -1), 5121 => v / 255f, 5122 => Math.Max(v / 32767f, -1), 5123 => v / 65535f, _ => v / (float)uint.MaxValue };
    }

    float[] Floats(int accessor, int parts) => Values(accessor, parts, Number);
    int[] Integers(int accessor, int parts) => Values(accessor, parts, static (component, _, bytes, at) => checked((int)Integer(component, bytes.Span[at..])));

    Vector3[] Vectors3(int accessor)
    {
        var v = Floats(accessor, 3);
        var to = new Vector3[v.Length / 3];
        for (int i = 0; i < to.Length; i++) to[i] = new(v[3 * i], v[3 * i + 1], v[3 * i + 2]);
        return to;
    }

    Vector4[] Vectors4(int accessor)
    {
        var v = Floats(accessor, 4);
        var to = new Vector4[v.Length / 4];
        for (int i = 0; i < to.Length; i++) to[i] = new(v[4 * i], v[4 * i + 1], v[4 * i + 2], v[4 * i + 3]);
        return to;
    }
}
