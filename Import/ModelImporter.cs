using System.Text.Json.Nodes;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Import;

/// <summary>
/// Models: glTF and OBJ by the engine's own readers, FBX, .blend and Collada through Blender. Writes a mesh (or one for each node with
/// a prefab), the materials, the textures no other source gives, and a .modelinfo.json that says which belong together.
/// </summary>
[AssetImporter(".gltf", ".glb", ".obj", ".fbx", ".blend", ".dae", Version = 2)]
public sealed class ModelImporter : AssetImporter
{
    public override string[] Sections => ["Model", "Texture"];

    public override IEnumerable<ImportReference> References(string source) => Path.GetExtension(source).ToLowerInvariant() switch
    {
        ".gltf" or ".glb" => GltfReader.References(File.ReadAllBytes(source), source),
        ".obj" => ObjReader.References(File.ReadAllBytes(source), source),
        // (Blender puts the images into the file it writes)
        _ => []
    };

    static ImportedModel Read(ImportContext context) => Path.GetExtension(context.Source).ToLowerInvariant() switch
    {
        ".gltf" or ".glb" => GltfReader.Read(context.ReadSource(), context.Source, context.Read),
        ".obj" => ObjReader.Read(context.ReadSource(), context.Source, context.Read),
        _ => GltfReader.Read(BlenderConverter.ToGlb(context), context.Source, context.Read)
    };

    public override void Import(ImportContext context)
    {
        var settings = context.Settings.Model;
        var model = Read(context);
        context.Cancel.ThrowIfCancellationRequested();
        var kind = new ModelBuilder(model, settings, []).Kind;
        var materials = kind == ModelKind.Animation ? null : new ModelMaterials(context, model);
        var builder = new ModelBuilder(model, settings, materials?.Looks ?? []);
        var info = new ModelFile();
        switch (kind)
        {
            case ModelKind.Static when settings.Split:
                var pieces = builder.Split();
                if (pieces.Count == 0) throw new InvalidDataException("it has no triangles");
                info.Meshes = pieces.Select(p => Write(p, $"{context.Asset}_{p.Name}.brm")).ToArray();
                Prefab(context, pieces, info);
                break;
            case ModelKind.Static:
                info.Meshes = [Write(builder.Static(context.Name) ?? throw new InvalidDataException("it has no triangles"), context.Asset + ".brm")];
                break;
            case ModelKind.Skinned:
                if (settings.Split) context.Warn("Split is for models without bones, and does nothing here");
                var skin = builder.Skin() ?? throw new InvalidDataException("it has no triangles: import it as Animation if only its clips are wanted");
                string file = context.Asset + SkinnedModelFile.Extension;
                context.Write(file, to => SkinnedModelFile.Write(to, builder.Skeleton.Names, skin.Parts));
                info.Meshes = [new ModelMesh { Mesh = file, Materials = skin.Materials.Select(materials.FileOf).ToArray(), Min = skin.Min, Max = skin.Max }];
                break;
        }
        if (kind is ModelKind.Skinned or ModelKind.Animation)
        {
            var set = builder.Animation();
            info.Animation = context.Asset + Runtime.Animation.AnimationSet.Extension;
            info.Clips = set.Clips.Select(c => c.Name).ToArray();
            context.Write(info.Animation, set.Write);
        }
        context.Write(context.Asset + ModelFile.Extension, info.ToText());
        foreach (string line in model.Warnings) context.Warn(line);

        ModelMesh Write(BuiltMesh mesh, string path)
        {
            context.Write(path, to => { using var w = new BinaryWriter(to, System.Text.Encoding.UTF8, leaveOpen: true); mesh.Geometry.Write(w); });
            return new ModelMesh { Mesh = path, Materials = mesh.Materials.Select(materials.FileOf).ToArray(), Min = mesh.Min, Max = mesh.Max };
        }
    }

    /// <summary>All pieces in their places, one below the root each. Made anew with every import: change it by nesting it in another.</summary>
    static void Prefab(ImportContext context, List<BuiltMesh> pieces, ModelFile info)
    {
        string folder = Path.GetRelativePath(context.Project.Content, context.Project.Prefabs).Replace('\\', '/');
        if (folder.StartsWith("..") || Path.IsPathRooted(folder)) { context.Warn("no prefab is made: the project's prefabs are not in its content folder"); return; }
        var file = new PrefabFile();
        var root = new PrefabNode { Id = 1 };
        root.Components["Name"] = new JsonObject { ["Value"] = context.Name };
        root.Components["LocalTransform"] = new JsonObject();
        file.Nodes.Add(root);
        for (int i = 0; i < pieces.Count; i++)
            foreach (var (name, position, rotation) in pieces[i].Places)
            {
                var node = new PrefabNode { Id = file.Nodes.Count + 1, Parent = "1" };
                node.Components["Name"] = new JsonObject { ["Value"] = name };
                node.Components["LocalTransform"] = new JsonObject { ["Position"] = new JsonArray(position.X, position.Y, position.Z), ["Rotation"] = new JsonArray(rotation.X, rotation.Y, rotation.Z, rotation.W) };
                node.Components["MeshRef"] = new JsonObject { ["Mesh"] = info.Meshes[i].Mesh };
                file.Nodes.Add(node);
            }
        context.Write((folder == "." ? "" : folder + "/") + context.Asset + PrefabFile.Extension, file.ToText());
    }
}

/// <summary>A model's materials and the textures they use, written as they are met.</summary>
sealed class ModelMaterials
{
    readonly ImportContext context;
    readonly ImportedModel model;
    readonly ModelSettings settings;
    readonly string[] textures;
    readonly string[] files;
    readonly HashSet<string> textureNames = new(StringComparer.OrdinalIgnoreCase);
    public readonly SurfaceLook[] Looks;

    public string FileOf(int material) => (uint)material < (uint)files.Length ? files[material] ?? "" : "";

    public ModelMaterials(ImportContext context, ImportedModel model)
    {
        this.context = context; this.model = model;
        settings = context.Settings.Model;
        textures = new string[model.Images.Count];
        files = new string[model.Materials.Count];
        Looks = new SurfaceLook[model.Materials.Count];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var used = model.Meshes.SelectMany(m => m.Primitives).Select(p => p.Material).ToHashSet();
        var tinted = model.Meshes.SelectMany(m => m.Primitives).Where(p => p.Colors != null).Select(p => p.Material).ToHashSet();
        for (int i = 0; i < files.Length; i++)
        {
            if (!used.Contains(i)) continue;
            context.Cancel.ThrowIfCancellationRequested();
            var m = model.Materials[i];
            var f = m.File;
            ImportedMap[] maps = [m.BaseColor, m.MetallicRoughness, m.Normal, m.Occlusion, m.Emissive];
            var first = Array.Find(maps, o => o != null);
            // A mesh has one set of uvs, so they are moved only when every map wants the same.
            bool alike = Array.TrueForAll(maps, o => o == null || o.Scale == first.Scale && o.Offset == first.Offset && o.Rotation == first.Rotation), bake = settings.BakeUvTransform && alike && first != null;
            if (settings.BakeUvTransform && !alike) model.Warn($"{f.Name}: its maps are moved each in its own way, which only the material file says");
            if (Array.Exists(maps, o => o != null && o.UvSet != first.UvSet)) model.Warn($"{f.Name}: some of its maps use other uvs than its first, of which the mesh has no place for");

            f.BaseColorMap = Map(m.BaseColor, TextureKind.Colour); f.MetallicRoughnessMap = Map(m.MetallicRoughness, TextureKind.Mask); f.NormalMap = Map(m.Normal, TextureKind.Normal);
            f.OcclusionMap = Map(m.Occlusion, TextureKind.Mask); f.EmissiveMap = Map(m.Emissive, TextureKind.Colour);
            string name = ModelBuilder.Unique(names, ImportContext.SafeName(f.Name));
            var color = f.BaseColor;
            if (f.Alpha == MaterialAlpha.Opaque) color.W = 1;
            // The mesh has the base colour in its own colours, for renderers without materials. A material looks at those only where the
            // model had colours, with the base colour taken out again. (a mesh with bones has none)
            if (tinted.Contains(i)) { f.MeshColors = true; f.MeshColorBase = color; }
            if (settings.Materials)
            {
                if (settings.PackMaps) Pack(m, name, bake);
                files[i] = $"{context.Asset}_{name}{MaterialFile.Extension}";
                context.Write(files[i], f.ToText());
            }
            Looks[i] = new(f.BaseColorMap?.Texture is { } colour ? Path.GetFileNameWithoutExtension(colour) : "", f.Alpha == MaterialAlpha.Mask ? f.AlphaCutoff : 0, color, first, bake);

            MaterialTexture Map(ImportedMap map, TextureKind use)
            {
                if (map == null || TextureOf(map.Image, use) is not { } texture) return null;
                return bake ? new() { Texture = texture } : new() { Texture = texture, Scale = map.Scale, Offset = map.Offset, Rotation = map.Rotation };
            }
        }
    }

    byte[] Bytes(ImportedImage image) => image.Data ?? context.Read(image.Path);

    /// <summary>The texture an image is, from the content folder. One that no source of its own gives is made here, under the model's name.</summary>
    string TextureOf(int index, TextureKind use)
    {
        if (textures[index] is { } known) return known.Length == 0 ? null : known;
        var image = model.Images[index];
        if (image.Path != null && context.TextureOf(image.Path) is { } shared) return textures[index] = shared;
        if (image.Path != null && !File.Exists(image.Path))
        {
            // (read all the same as a thing it depends on: it is made again when the file comes)
            try { context.Read(image.Path); } catch (FileNotFoundException e) { context.Warn(e.Message); }
            textures[index] = "";
            return null;
        }
        string name = ImportContext.SafeName(image.Name);
        if (!name.StartsWith(context.Name, StringComparison.OrdinalIgnoreCase)) name = $"{context.Name}_{name}";
        string path = Place(name);
        if (settings.Materials) Write(path, Bytes(image), context.Settings.Texture.Options(use, known: true));
        return textures[index] = path;
    }

    string Place(string name)
    {
        name = ModelBuilder.Unique(textureNames, name);
        return (context.Project.TextureFolder.Length == 0 ? "" : context.Project.TextureFolder + "/") + name + ".btex";
    }

    void Write(string path, byte[] file, in TextureOptions options)
    {
        byte[] pixels;
        int width, height;
        try { pixels = TexturePreparation.Decode(file, out width, out height); }
        catch (Exception e) when (e is not OutOfMemoryException) { throw new InvalidDataException($"{path}: its image cannot be read ({e.Message})", e); }
        context.Write(path, TexturePreparation.Build(pixels, width, height, options).Write);
    }

    /// <summary>The relief and detail maps of the engine's MaterialMaps, with the material's factors in them.</summary>
    void Pack(ImportedMaterial m, string name, bool bake)
    {
        var f = m.File;
        var surface = Pixels(f.MetallicRoughnessMap, m.MetallicRoughness); var normal = Pixels(f.NormalMap, m.Normal); var occlusion = Pixels(f.OcclusionMap, m.Occlusion);
        ImportedMap[] maps = [m.MetallicRoughness, m.Normal, m.Occlusion];
        var first = Array.Find(maps, o => o != null);
        if (Array.Exists(maps, o => o != null && (o.Scale != first.Scale || o.Offset != first.Offset || o.Rotation != first.Rotation || o.UvSet != first.UvSet)))
        {
            context.Warn($"{f.Name}: its maps cannot be packed into one, since they lie differently on the surface");
            return;
        }
        int most = context.Settings.Texture.MaxSize > 0 ? context.Settings.Texture.MaxSize : 4096;
        if (surface.Rgba != null || normal.Rgba != null || occlusion.Rgba != null)
        {
            int w = Side(Math.Max(surface.W, Math.Max(normal.W, occlusion.W)), most), h = Side(Math.Max(surface.H, Math.Max(normal.H, occlusion.H)), most);
            var relief = new byte[w * h * 4];
            for (int y = 0, o = 0; y < h; y++)
                for (int x = 0; x < w; x++, o += 4)
                {
                    float u = (x + .5f) / w, v = (y + .5f) / h;
                    var n = normal.At(u, v, new(.5f, .5f, 1, 1));
                    relief[o] = Byte(.5f - (n.Y - .5f) * f.NormalScale); relief[o + 3] = Byte(.5f + (n.X - .5f) * f.NormalScale);
                    relief[o + 1] = Byte(surface.At(u, v, System.Numerics.Vector4.One).Y * f.Roughness);
                    relief[o + 2] = Byte(1 + (occlusion.At(u, v, System.Numerics.Vector4.One).X - 1) * f.OcclusionStrength);
                }
            f.ReliefMap = Made("relief", MaterialMaps.PrepareRelief(relief, w, h));
        }
        if (surface.Rgba != null && f.Metallic > 0)
        {
            int w = Side(surface.W, most), h = Side(surface.H, most);
            var detail = new byte[w * h * 4];
            for (int y = 0, o = 0; y < h; y++)
                for (int x = 0; x < w; x++, o += 4)
                {
                    detail[o] = detail[o + 1] = detail[o + 2] = Byte(surface.At((x + .5f) / w, (y + .5f) / h, System.Numerics.Vector4.One).Z * f.Metallic);
                    detail[o + 3] = 255;
                }
            f.DetailMap = Made("detail", TexturePreparation.Compress(TexturePreparation.Build(detail, w, h, TextureUse.Data)));
        }

        MaterialTexture Made(string what, PreparedTexture texture)
        {
            string path = Place($"{context.Name}_{name}_{what}");
            context.Write(path, texture.Write);
            return bake ? new() { Texture = path } : new() { Texture = path, Scale = first.Scale, Offset = first.Offset, Rotation = first.Rotation };
        }

        Picture Pixels(MaterialTexture texture, ImportedMap map)
        {
            if (texture == null) return default;
            var rgba = TexturePreparation.Decode(Bytes(model.Images[map.Image]), out int w, out int h);
            return new(rgba, w, h);
        }

        static int Side(int side, int most)
        {
            int power = 4;
            while (power * 2 <= Math.Min(side, most)) power *= 2;
            return power;
        }
        static byte Byte(float v) => (byte)Math.Clamp((int)(v * 255 + .5f), 0, 255);
    }

    readonly record struct Picture(byte[] Rgba, int W, int H)
    {
        /// <summary>Between the four texels round a place; the picture repeats.</summary>
        public System.Numerics.Vector4 At(float u, float v, System.Numerics.Vector4 none)
        {
            if (Rgba == null) return none;
            float x = u * W - .5f, y = v * H - .5f;
            int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
            return System.Numerics.Vector4.Lerp(System.Numerics.Vector4.Lerp(Texel(x0, y0), Texel(x0 + 1, y0), x - x0), System.Numerics.Vector4.Lerp(Texel(x0, y0 + 1), Texel(x0 + 1, y0 + 1), x - x0), y - y0);
        }
        System.Numerics.Vector4 Texel(int x, int y)
        {
            int i = ((y + H) % H * W + (x + W) % W) * 4;
            return new System.Numerics.Vector4(Rgba[i], Rgba[i + 1], Rgba[i + 2], Rgba[i + 3]) / 255;
        }
    }
}
