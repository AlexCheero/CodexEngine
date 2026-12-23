using System.Numerics;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Animation;
using CodexEngine.Runtime.Content;
using Foundry.Content;

namespace CodexEngine.Import;

/// <summary>How a material's surfaces are written in the mesh formats, which know a texture, a cutoff and a colour.</summary>
/// <param name="Texture">The base colour texture's name, or empty.</param>
/// <param name="Color">Linear, with alpha.</param>
/// <param name="Uv">The map whose uv set, and transform where <paramref name="BakeUv"/>, the mesh's uvs take; null: the first set.</param>
public readonly record struct SurfaceLook(string Texture, float Cutoff, Vector4 Color, ImportedMap Uv, bool BakeUv)
{
    public static readonly SurfaceLook Plain = new("", 0, Vector4.One, null, false);
}

/// <summary>A .brm with the place it has in the model, and the material of each surface (-1: none).</summary>
public sealed class BuiltMesh
{
    public string Name;
    public Geometry Geometry;
    public int[] Materials;
    public Vector3 Min, Max;
    public readonly List<(string Name, Vector3 Position, Quaternion Rotation)> Places = new();
}

/// <summary>A .skin's parts, each with its material.</summary>
public sealed class BuiltSkin
{
    public List<SkinnedPartSource> Parts;
    public int[] Materials;
    public Vector3 Min, Max;
}

/// <summary>
/// Turns an <see cref="ImportedModel"/> into the engine's formats: metres, y up, looking toward -Z. The turn and the scale go into
/// every space alike (vertices, nodes, bones, bind matrices, clips), so a node that was not turned in the file is not here either.
/// </summary>
public sealed class ModelBuilder
{
    readonly ImportedModel model;
    readonly ModelSettings settings;
    readonly SurfaceLook[] looks;
    /// <summary>From the file's axes and unit to the engine's, for row vectors, and its turn alone.</summary>
    readonly Matrix4x4 change, back, turn;
    readonly Matrix4x4[] worlds;

    /// <param name="looks">One for each material.</param>
    public ModelBuilder(ImportedModel model, ModelSettings settings, SurfaceLook[] looks)
    {
        this.model = model; this.settings = settings; this.looks = looks;
        if (!(settings.Scale > 0) || !float.IsFinite(settings.Scale)) throw new InvalidDataException($"import settings: a Scale of {settings.Scale}");
        // (written out: sines of a quarter turn would leave crumbs in every vertex)
        var up = settings.Up == ModelUp.Z ? new Matrix4x4(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1) : Matrix4x4.Identity;
        var front = settings.Front switch
        {
            ModelFront.PlusZ => new Matrix4x4(-1, 0, 0, 0, 0, 1, 0, 0, 0, 0, -1, 0, 0, 0, 0, 1),
            ModelFront.PlusX => new Matrix4x4(0, 0, -1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1),
            ModelFront.MinusX => new Matrix4x4(0, 0, 1, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 0, 1),
            _ => Matrix4x4.Identity
        };
        turn = up * front;
        change = turn * Matrix4x4.CreateScale(settings.Scale);
        back = Matrix4x4.CreateScale(1 / settings.Scale) * Matrix4x4.Transpose(turn);
        worlds = Worlds();
    }

    /// <summary>What <see cref="ModelKind.Auto"/> stands for in this model.</summary>
    public ModelKind Kind
    {
        get
        {
            if (settings.Kind != ModelKind.Auto) return settings.Kind;
            bool meshes = model.Nodes.Exists(n => n.Mesh >= 0), clips = settings.Clips && model.Animations.Count > 0;
            if (!meshes && (clips || model.Skins.Count > 0)) return ModelKind.Animation;
            return clips || model.Nodes.Exists(n => n.Mesh >= 0 && n.Skin >= 0) ? ModelKind.Skinned : ModelKind.Static;
        }
    }

    Matrix4x4[] Worlds()
    {
        var worlds = new Matrix4x4[model.Nodes.Count];
        foreach (int i in ParentsFirst(model)) worlds[i] = model.Nodes[i].Parent is >= 0 and var up ? model.Nodes[i].Local * worlds[up] : model.Nodes[i].Local;
        return worlds;
    }

    /// <summary>The nodes with every parent before its children.</summary>
    static int[] ParentsFirst(ImportedModel model)
    {
        var order = new List<int>(model.Nodes.Count);
        var seen = new byte[model.Nodes.Count];
        var path = new Stack<int>();
        for (int i = 0; i < seen.Length; i++)
        {
            for (int at = i; at >= 0 && seen[at] != 2; at = model.Nodes[at].Parent)
            {
                if (seen[at] == 1) throw new InvalidDataException($"{model.Nodes[at].Name} hangs under itself");
                seen[at] = 1; path.Push(at);
            }
            while (path.TryPop(out int at)) { seen[at] = 2; order.Add(at); }
        }
        return order.ToArray();
    }

    // ---------------------------------------------------------------- pieces
    /// <summary>A primitive's vertices as both formats need them, in the file's space.</summary>
    sealed class Piece
    {
        public Vector3[] Positions, Normals;
        public Vector4[] Tangents;
        public Vector2[] Uvs;
        /// <summary>The vertex of the primitive each came from.</summary>
        public int[] From;
        public int[] Indices;
    }

    static Piece Take(ImportedPrimitive p, in SurfaceLook look)
    {
        int count = p.Positions.Length;
        var uvs = new Vector2[count];
        if (p.Uvs.Length > 0)
        {
            p.Uvs[Math.Clamp(look.Uv?.UvSet ?? 0, 0, p.Uvs.Length - 1)].CopyTo(uvs, 0);
            if (look.BakeUv && look.Uv is { } map)
            {
                var move = new MaterialTexture { Scale = map.Scale, Offset = map.Offset, Rotation = map.Rotation };
                if (move.Moved) for (int i = 0; i < count; i++) uvs[i] = move.Apply(uvs[i]);
            }
        }
        var from = new int[count];
        for (int i = 0; i < count; i++) from[i] = i;
        var piece = new Piece { Positions = p.Positions, Normals = p.Normals, Tangents = p.Tangents, Uvs = uvs, From = from, Indices = p.Indices };
        if (piece.Normals == null) Flat(piece);
        // (turned uvs would no longer go with the file's tangents)
        if (piece.Tangents == null || look.BakeUv && look.Uv is { Rotation: not 0 } || look.Uv is { UvSet: > 0 }) piece.Tangents = Tangents(piece);
        return piece;
    }

    /// <summary>Without normals a surface is faceted: each triangle gets vertices of its own.</summary>
    static void Flat(Piece p)
    {
        int count = p.Indices.Length;
        var positions = new Vector3[count]; var normals = new Vector3[count]; var uvs = new Vector2[count]; var from = new int[count]; var indices = new int[count];
        for (int i = 0; i < count; i++) { int v = p.Indices[i]; positions[i] = p.Positions[v]; uvs[i] = p.Uvs[v]; from[i] = p.From[v]; indices[i] = i; }
        for (int i = 0; i + 2 < count; i += 3) normals[i] = normals[i + 1] = normals[i + 2] = Unit(Vector3.Cross(positions[i + 1] - positions[i], positions[i + 2] - positions[i]), Vector3.UnitY);
        (p.Positions, p.Normals, p.Uvs, p.From, p.Indices, p.Tangents) = (positions, normals, uvs, from, indices, null);
    }

    /// <summary>Along the picture's u, from the triangles round each vertex; w is the side its up lies on.</summary>
    static Vector4[] Tangents(Piece p)
    {
        var along = new Vector3[p.Positions.Length]; var upward = new Vector3[along.Length];
        for (int i = 0; i + 2 < p.Indices.Length; i += 3)
        {
            int a = p.Indices[i], b = p.Indices[i + 1], c = p.Indices[i + 2];
            Vector3 e1 = p.Positions[b] - p.Positions[a], e2 = p.Positions[c] - p.Positions[a];
            Vector2 d1 = p.Uvs[b] - p.Uvs[a], d2 = p.Uvs[c] - p.Uvs[a];
            float area = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(area) < 1e-12f) continue;
            // (weighed by the triangle's size, not by that of its share of the picture)
            float size = Vector3.Cross(e1, e2).Length(), sign = MathF.Sign(area);
            Vector3 u = Unit((e1 * d2.Y - e2 * d1.Y) * sign, default) * size, v = Unit((e1 * d2.X - e2 * d1.X) * sign, default) * size;
            along[a] += u; along[b] += u; along[c] += u; upward[a] += v; upward[b] += v; upward[c] += v;
        }
        var tangents = new Vector4[along.Length];
        for (int i = 0; i < tangents.Length; i++)
        {
            var n = p.Normals[i];
            var t = along[i] - n * Vector3.Dot(n, along[i]);
            if (t.LengthSquared() < 1e-16f) t = Vector3.Cross(MathF.Abs(n.Y) < .9f ? Vector3.UnitY : Vector3.UnitX, n);
            t = Unit(t, Vector3.UnitX);
            tangents[i] = new(t, Vector3.Dot(Vector3.Cross(n, t), upward[i]) < 0 ? -1 : 1);
        }
        return tangents;
    }

    static Vector3 Unit(Vector3 v, Vector3 otherwise) { float length = v.Length(); return length > 1e-20f && float.IsFinite(length) ? v / length : otherwise; }

    SurfaceLook LookOf(int material) => (uint)material < (uint)looks.Length ? looks[material] : SurfaceLook.Plain;

    static uint Packed(Vector4 linear)
    {
        static uint Byte(float v) => (uint)Math.Clamp((int)(v * 255 + .5f), 0, 255);
        return Byte(Display(linear.X)) | Byte(Display(linear.Y)) << 8 | Byte(Display(linear.Z)) << 16 | Byte(linear.W) << 24;
    }
    static float Display(float c) => c <= 0 ? 0 : c <= .0031308f ? c * 12.92f : MathF.Min(1, 1.055f * MathF.Pow(c, 1 / 2.4f) - .055f);

    // ---------------------------------------------------------------- .brm
    /// <summary>Collects surfaces of one mesh, those of one material together.</summary>
    sealed class Gathering(ModelBuilder builder)
    {
        readonly List<Vector3> positions = new(), normals = new(); readonly List<Vector4> tangents = new(); readonly List<Vector2> uvs = new(); readonly List<uint> colors = new();
        readonly List<(int Material, List<int> Indices)> surfaces = new();

        /// <param name="matrices">One for all, or one for each vertex of the primitive.</param>
        public void Add(ImportedPrimitive primitive, Matrix4x4[] matrices)
        {
            var look = builder.LookOf(primitive.Material);
            var piece = Take(primitive, look);
            int first = positions.Count;
            bool mirrored = matrices.Length == 1 && matrices[0].GetDeterminant() < 0;
            Matrix4x4 to = matrices[0], normalTo = NormalMatrix(to);
            for (int v = 0; v < piece.Positions.Length; v++)
            {
                if (matrices.Length > 1) { to = matrices[piece.From[v]]; normalTo = NormalMatrix(to); }
                positions.Add(Vector3.Transform(piece.Positions[v], to));
                var normal = Unit(Vector3.TransformNormal(piece.Normals[v], normalTo), Vector3.UnitY);
                normals.Add(normal);
                var t = piece.Tangents[v];
                var tangent = Vector3.TransformNormal(new(t.X, t.Y, t.Z), to);
                tangents.Add(new(Unit(tangent - normal * Vector3.Dot(normal, tangent), Vector3.UnitX), mirrored ? -t.W : t.W));
                uvs.Add(piece.Uvs[v]);
                colors.Add(Packed(primitive.Colors is { } own ? own[piece.From[v]] * look.Color : look.Color));
            }
            int at = surfaces.FindIndex(s => s.Material == primitive.Material);
            if (at < 0) { at = surfaces.Count; surfaces.Add((primitive.Material, new())); }
            var indices = surfaces[at].Indices;
            for (int i = 0; i + 2 < piece.Indices.Length; i += 3)
            {
                indices.Add(first + piece.Indices[i]);
                indices.Add(first + piece.Indices[mirrored ? i + 2 : i + 1]);
                indices.Add(first + piece.Indices[mirrored ? i + 1 : i + 2]);
            }
        }

        public BuiltMesh Finish(string name)
        {
            surfaces.RemoveAll(s => s.Indices.Count == 0);
            if (surfaces.Count == 0) return null;
            var parts = new DrawSurface[surfaces.Count];
            var indices = new List<int>();
            for (int i = 0; i < parts.Length; i++)
            {
                var look = builder.LookOf(surfaces[i].Material);
                parts[i] = new(indices.Count, surfaces[i].Indices.Count, look.Texture, look.Cutoff);
                indices.AddRange(surfaces[i].Indices);
            }
            var built = new BuiltMesh { Name = name, Materials = surfaces.Select(s => s.Material).ToArray(), Min = new(float.MaxValue), Max = new(float.MinValue) };
            foreach (var p in positions) { built.Min = Vector3.Min(built.Min, p); built.Max = Vector3.Max(built.Max, p); }
            built.Geometry = new(positions.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray(), normals.SelectMany(n => new[] { n.X, n.Y, n.Z }).ToArray(),
                tangents.SelectMany(t => new[] { t.X, t.Y, t.Z, t.W }).ToArray(), uvs.SelectMany(u => new[] { u.X, u.Y }).ToArray(), colors.ToArray(), indices.ToArray(), parts);
            return built;
        }
    }

    /// <summary>For normals: they stay at a right angle to a surface that is stretched.</summary>
    static Matrix4x4 NormalMatrix(Matrix4x4 m)
    {
        m.Translation = default;
        return Matrix4x4.Invert(m, out var inverse) ? Matrix4x4.Transpose(inverse) : m;
    }

    /// <summary>The whole model as one mesh, at rest. Null: it has no triangles.</summary>
    public BuiltMesh Static(string name)
    {
        var gathering = new Gathering(this);
        for (int n = 0; n < model.Nodes.Count; n++)
        {
            var node = model.Nodes[n];
            if (node.Mesh < 0) continue;
            foreach (var primitive in model.Meshes[node.Mesh].Primitives)
                gathering.Add(primitive, node.Skin >= 0 && primitive.Joints != null ? Skinned(primitive, model.Skins[node.Skin]) : [worlds[n] * change]);
        }
        return gathering.Finish(name);

        Matrix4x4[] Skinned(ImportedPrimitive primitive, ImportedSkin skin)
        {
            var joints = new Matrix4x4[skin.Joints.Length];
            for (int j = 0; j < joints.Length; j++) joints[j] = skin.InverseBind[j] * worlds[skin.Joints[j]] * change;
            var to = new Matrix4x4[primitive.Positions.Length];
            for (int v = 0; v < to.Length; v++)
            {
                var w = primitive.Weights[v];
                to[v] = joints[primitive.Joints[4 * v]] * w.X + joints[primitive.Joints[4 * v + 1]] * w.Y + joints[primitive.Joints[4 * v + 2]] * w.Z + joints[primitive.Joints[4 * v + 3]] * w.W;
            }
            return to;
        }
    }

    /// <summary>
    /// A mesh for each node that has one, in its own space, with the places it stands at. What a prefab's transform cannot hold (a
    /// scale) is in the mesh; nodes that share a mesh and a scale share the result.
    /// </summary>
    public List<BuiltMesh> Split()
    {
        var built = new List<BuiltMesh>();
        var known = new List<(int Mesh, Matrix4x4 Left, BuiltMesh Built)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int n = 0; n < model.Nodes.Count; n++)
        {
            var node = model.Nodes[n];
            if (node.Mesh < 0) continue;
            var world = back * worlds[n] * change;
            if (!Matrix4x4.Decompose(world, out _, out var rotation, out _)) rotation = Quaternion.Identity;
            var place = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(world.Translation);
            Matrix4x4.Invert(place, out var away);
            var rest = world * away;
            var same = known.Find(k => k.Mesh == node.Mesh && Near(k.Left, rest)).Built;
            if (same == null)
            {
                var gathering = new Gathering(this);
                foreach (var primitive in model.Meshes[node.Mesh].Primitives) gathering.Add(primitive, [change * rest]);
                same = gathering.Finish(Unique(names, ImportContext.SafeName(node.Name)));
                if (same == null) continue;
                known.Add((node.Mesh, rest, same)); built.Add(same);
            }
            same.Places.Add((node.Name, world.Translation, rotation));
        }
        return built;

        static bool Near(in Matrix4x4 a, in Matrix4x4 b)
        {
            for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) if (MathF.Abs(a[r, c] - b[r, c]) > 1e-4f) return false;
            return true;
        }
    }

    public static string Unique(HashSet<string> taken, string name)
    {
        string made = name;
        for (int i = 2; !taken.Add(made); i++) made = $"{name}_{i}";
        return made;
    }

    // ---------------------------------------------------------------- bones and clips
    int[] bones, boneOf;
    Skeleton skeleton;

    /// <summary>
    /// The nodes that move something, with all they hang under: joints, nodes with meshes, nodes with curves. A file of animations
    /// without a skin gives all its nodes, since it does not say which are bones.
    /// </summary>
    public Skeleton Skeleton
    {
        get
        {
            if (skeleton != null) return skeleton;
            var wanted = new bool[model.Nodes.Count];
            if (Kind == ModelKind.Animation && model.Skins.Count == 0) Array.Fill(wanted, true);
            foreach (var skin in model.Skins) foreach (int joint in skin.Joints) Want(joint);
            for (int n = 0; n < wanted.Length; n++) if (model.Nodes[n] is { Mesh: >= 0, Skin: < 0 }) Want(n);
            foreach (var animation in model.Animations) foreach (var track in animation.Tracks) Want(track.Node);
            bones = ParentsFirst(model).Where(n => wanted[n]).ToArray();
            if (bones.Length == 0) throw new InvalidDataException("it has no bones, no moving nodes and no clips: import it as Static");
            boneOf = new int[wanted.Length];
            Array.Fill(boneOf, -1);
            for (int b = 0; b < bones.Length; b++) boneOf[bones[b]] = b;
            var names = bones.Select(n => model.Nodes[n].Name).ToArray();
            var parents = bones.Select(n => model.Nodes[n].Parent is >= 0 and var up ? boneOf[up] : -1).ToArray();
            var rest = bones.Select(n => Turned(model.Nodes[n].Position, model.Nodes[n].Rotation, model.Nodes[n].Scale)).ToArray();
            return skeleton = new Skeleton(names, parents, rest);

            void Want(int node) { for (; node >= 0 && !wanted[node]; node = model.Nodes[node].Parent) wanted[node] = true; }
        }
    }

    /// <summary>A place in a parent's space, both in the engine's axes and unit.</summary>
    BoneTransform Turned(Vector3 position, Quaternion rotation, Vector3 scale)
    {
        var axis = Vector3.TransformNormal(new(rotation.X, rotation.Y, rotation.Z), turn);
        return new(Quaternion.Normalize(new(axis, rotation.W)), Vector3.Transform(position, change), Sizes(scale));
        // (the turn swaps axes whole, so sizes only change places)
        Vector3 Sizes(Vector3 s) => new(Pick(s, turn.M11, turn.M21, turn.M31), Pick(s, turn.M12, turn.M22, turn.M32), Pick(s, turn.M13, turn.M23, turn.M33));
        static float Pick(Vector3 s, float x, float y, float z) => s.X * MathF.Abs(x) + s.Y * MathF.Abs(y) + s.Z * MathF.Abs(z);
    }

    /// <summary>The parts that follow bones, each of one material and of no more bones than a draw takes. Null: no triangles.</summary>
    public BuiltSkin Skin()
    {
        _ = Skeleton;
        var open = new List<(int Material, OpenPart Part)>();
        for (int n = 0; n < model.Nodes.Count; n++)
        {
            var node = model.Nodes[n];
            if (node.Mesh < 0) continue;
            var skin = node.Skin >= 0 ? model.Skins[node.Skin] : null;
            foreach (var primitive in model.Meshes[node.Mesh].Primitives) Add(n, skin, primitive);
        }
        if (open.Count == 0) return null;

        var built = new BuiltSkin { Parts = new(), Materials = open.Select(o => o.Material).ToArray(), Min = new(float.MaxValue), Max = new(float.MinValue) };
        foreach (var (material, part) in open)
        {
            var look = LookOf(material);
            var source = part.Finish(look);
            built.Parts.Add(source);
            for (int v = 0; v < source.Positions.Length; v++)
            {
                Vector3 at = default;
                for (int k = 0; k < 4; k++)
                    if (source.Weights[v][k] is > 0 and var share)
                        at += share * Vector3.Transform(Vector3.Transform(source.Positions[v], source.Bind[source.Joints[4 * v + k]]), skeleton.RestModel[source.Bones[source.Joints[4 * v + k]]]);
                built.Min = Vector3.Min(built.Min, at); built.Max = Vector3.Max(built.Max, at);
            }
        }
        return built;

        void Add(int node, ImportedSkin skin, ImportedPrimitive primitive)
        {
            if (primitive.Colors != null && Array.Exists(primitive.Colors, c => c != Vector4.One)) model.Warn("its vertex colours are left out: a mesh with bones has none");
            var piece = Take(primitive, LookOf(primitive.Material));
            var follows = skin != null && primitive.Joints != null;
            if (skin != null && !follows) model.Warn($"{model.Nodes[node].Name}: a part without weights follows its node");
            // The bones a vertex follows, each with its bind matrix.
            var links = follows ? new (int Bone, Matrix4x4 Bind)[skin.Joints.Length] : [(Rigid(node), Matrix4x4.Identity)];
            if (follows) for (int j = 0; j < links.Length; j++) links[j] = (boneOf[skin.Joints[j]], back * skin.InverseBind[j] * change);
            var corners = new int[12];
            for (int i = 0; i + 2 < piece.Indices.Length; i += 3)
            {
                int used = 0;
                for (int c = 0; c < 3; c++)
                    for (int k = 0; k < 4; k++)
                    {
                        int v = piece.From[piece.Indices[i + c]];
                        int link = follows ? primitive.Weights[v][k] > 0 ? primitive.Joints[4 * v + k] : -1 : k == 0 ? 0 : -1;
                        if (link >= links.Length) throw new InvalidDataException($"{model.Nodes[node].Name}: a vertex follows joint {link} of {links.Length}");
                        if (link >= 0 && Array.IndexOf(corners, link, 0, used) < 0) corners[used++] = link;
                    }
                var part = open.Find(o => o.Material == primitive.Material && o.Part.Fits(links, corners.AsSpan(0, used))).Part;
                if (part == null) open.Add((primitive.Material, part = new OpenPart()));
                for (int c = 0; c < 3; c++)
                {
                    int v = piece.Indices[i + c], from = piece.From[v];
                    part.Corner((node, primitive, v), () =>
                    {
                        var joints = new byte[4];
                        var weights = follows ? primitive.Weights[from] : Vector4.UnitX;
                        for (int k = 0; k < 4; k++) if (weights[k] > 0) joints[k] = part.Place(links[follows ? primitive.Joints[4 * from + k] : 0]);
                        return (Vector3.Transform(piece.Positions[v], change), Unit(Vector3.TransformNormal(piece.Normals[v], turn), Vector3.UnitY), piece.Uvs[v], joints, weights);
                    });
                }
            }

            // A node of a skinned mesh without weights is no bone by itself: the nearest one above it stands in.
            int Rigid(int at) { while (at >= 0 && boneOf[at] < 0) at = model.Nodes[at].Parent; return Math.Max(0, at >= 0 ? boneOf[at] : 0); }
        }
    }

    sealed class OpenPart
    {
        readonly List<(int Bone, Matrix4x4 Bind)> palette = new();
        readonly Dictionary<(int, ImportedPrimitive, int), int> known = new();
        readonly List<Vector3> positions = new(), normals = new(); readonly List<Vector2> uvs = new(); readonly List<byte> joints = new(); readonly List<Vector4> weights = new(); readonly List<int> indices = new();

        public bool Fits((int Bone, Matrix4x4 Bind)[] links, ReadOnlySpan<int> wanted)
        {
            int more = 0;
            foreach (int link in wanted) if (!palette.Contains(links[link])) more++;
            return palette.Count + more <= SkinnedMeshRenderer.MaxPartBones;
        }

        public byte Place((int, Matrix4x4) link)
        {
            int at = palette.IndexOf(link);
            if (at < 0) { at = palette.Count; palette.Add(link); }
            return (byte)at;
        }

        public void Corner((int, ImportedPrimitive, int) key, Func<(Vector3, Vector3, Vector2, byte[], Vector4)> make)
        {
            if (!known.TryGetValue(key, out int at))
            {
                known[key] = at = positions.Count;
                var (position, normal, uv, its, shares) = make();
                positions.Add(position); normals.Add(normal); uvs.Add(uv); joints.AddRange(its); weights.Add(shares);
            }
            indices.Add(at);
        }

        public SkinnedPartSource Finish(in SurfaceLook look) => new()
        {
            Texture = look.Texture, Cutoff = look.Cutoff, Tint = new(Display(look.Color.X), Display(look.Color.Y), Display(look.Color.Z), look.Color.W),
            Bones = palette.Select(p => p.Bone).ToArray(), Bind = palette.Select(p => p.Bind).ToArray(), Positions = positions.ToArray(), Normals = normals.ToArray(),
            Uvs = uvs.ToArray(), Joints = joints.ToArray(), Weights = weights.ToArray(), Indices = indices.ToArray(),
        };
    }

    /// <summary>The skeleton with the clips, sampled evenly.</summary>
    public AnimationSet Animation()
    {
        var set = new AnimationSet(Skeleton);
        if (!settings.Clips) return set;
        if (!(settings.ClipRate is > 0 and <= 1000)) throw new InvalidDataException($"import settings: a ClipRate of {settings.ClipRate}");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var animation in model.Animations)
        {
            // (FBX puts the skeleton's name before a clip's, with a bar)
            string name = Unique(names, animation.Name[(animation.Name.LastIndexOf('|') + 1)..] is { Length: > 0 } bare ? bare : animation.Name);
            // The rate gives way, so that the last frame is the clip's end.
            int frames = animation.Duration > 0 ? Math.Max(1, (int)MathF.Round(animation.Duration * settings.ClipRate)) + 1 : 1;
            float rate = frames > 1 ? (frames - 1) / animation.Duration : settings.ClipRate;
            var builder = new AnimationClipBuilder(name, bones.Length, frames, rate)
            {
                Loop = settings.Loops.Any(p => p.Length > 0 && System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p, name)),
            };
            foreach (var tracks in animation.Tracks.GroupBy(t => t.Node))
            {
                var node = model.Nodes[tracks.Key];
                for (int f = 0; f < frames; f++)
                {
                    float time = f == frames - 1 ? animation.Duration : f / rate;
                    var position = node.Position; var rotation = node.Rotation; var scale = node.Scale;
                    foreach (var track in tracks)
                    {
                        var v = track.At(time);
                        if (track.Target == ImportedTarget.Position) position = new(v.X, v.Y, v.Z);
                        else if (track.Target == ImportedTarget.Scale) scale = new(v.X, v.Y, v.Z);
                        else rotation = new(v.X, v.Y, v.Z, v.W);
                    }
                    builder.Set(f, boneOf[tracks.Key], Turned(position, rotation, scale));
                }
            }
            if (settings.RootMotion != RootMotionParts.None)
            {
                int root = settings.RootBone == null ? throw new InvalidDataException("import settings: RootMotion needs a RootBone") : Skeleton.Find(settings.RootBone);
                builder.ExtractRoot(Skeleton, root, settings.RootMotion);
            }
            set.Clips.Add(builder.Build());
        }
        return set;
    }
}
