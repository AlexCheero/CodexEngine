using System.Runtime.InteropServices;
using CodexEngine.Import;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Entities;
using Foundry.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Editor;

/// <summary>
/// Small pictures of textures, meshes and prefabs (of a prefab its root's mesh, else the first one below) for the asset browser and the palette. A file is read on a thread of its own, the last one asked for first;
/// a mesh's picture is drawn once and kept in .codex/pictures, by the state of the mesh and its textures.
/// </summary>
public sealed class AssetPictures : IDisposable
{
    public const int Size = 128;
    /// <summary>Kept on the GPU; those not looked at for longest go.</summary>
    const int Most = 600;
    // Part of each kept picture's name. Raise it when meshes are drawn another way.
    const int Version = 1;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct Vertex : IVertexType
    {
        public Vector3 Position, Normal; public Color Tint; public Vector2 Uv;
        static readonly VertexDeclaration Layout = new(new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0), new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
            new VertexElement(24, VertexElementFormat.Color, VertexElementUsage.Color, 0), new VertexElement(28, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0));
        readonly VertexDeclaration IVertexType.VertexDeclaration => Layout;
    }

    sealed class Entry
    {
        public string Path;
        public Texture2D Picture;
        public bool Done;
        public int Seen;
        // What the thread read: a picture, or a mesh to draw one of.
        public PreparedTexture Read;
        public Vertex[] Vertices;
        public int[] Indices;
        public DrawSurface[] Surfaces;
        public PreparedTexture[] Textures;
        public Vector3 Center;
        public float Radius;
        public string KeepAs;
    }

    readonly GraphicsDevice gpu;
    readonly EditorProject project;
    readonly string folder;
    readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Entry> wanted = new();
    readonly Queue<Entry> read = new();
    readonly Thread reader;
    BasicEffect effect;
    int frame;
    bool stop;

    public AssetPictures(GraphicsDevice gpu, EditorProject project)
    {
        this.gpu = gpu; this.project = project;
        folder = Path.Combine(project.Root, ".codex", "pictures");
        reader = new Thread(ReadAll) { IsBackground = true, Name = "asset pictures" };
        reader.Start();
    }

    static bool IsPrefab(string path) => path.EndsWith(PrefabFile.Extension, StringComparison.OrdinalIgnoreCase);
    static bool Drawable(string path) => IsPrefab(path) || Path.GetExtension(path).ToLowerInvariant() is ".btex" or ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".brm";

    /// <summary>A file's picture, or null: it has none, or not yet.</summary>
    public Texture2D Of(string path)
    {
        if (!Drawable(path)) return null;
        if (!entries.TryGetValue(path, out var entry))
        {
            entries[path] = entry = new Entry { Path = path };
            lock (wanted) { wanted.Add(entry); Monitor.Pulse(wanted); }
        }
        entry.Seen = frame;
        return entry.Picture;
    }

    /// <summary>Some asked for are not made yet.</summary>
    public bool Waiting => entries.Values.Any(e => !e.Done);

    /// <summary>The file changed.</summary>
    public void Forget(string path)
    {
        if (!entries.Remove(path, out var entry)) return;
        lock (wanted) wanted.Remove(entry);
        entry.Picture?.Dispose();
    }

    /// <summary>Prefabs may be of other meshes than before.</summary>
    public void ForgetPrefabs() { foreach (string path in entries.Keys.Where(IsPrefab).ToArray()) Forget(path); }

    public void Clear() { foreach (string path in entries.Keys.ToArray()) Forget(path); }

    /// <summary>Makes pictures of what was read: before the frame's first drawing, a few at a time.</summary>
    public void Update()
    {
        frame++;
        for (int made = 0; made < 8; made++)
        {
            Entry entry;
            lock (read) if (!read.TryDequeue(out entry)) break;
            // (changed or let go meanwhile)
            if (!entries.TryGetValue(entry.Path, out var now) || now != entry) continue;
            entry.Done = true;
            if (entry.Read != null) entry.Picture = entry.Read.Create(gpu, Size);
            else if (entry.Vertices != null) { entry.Picture = Draw(entry); made += 3; }
            entry.Read = null; entry.Vertices = null; entry.Indices = null; entry.Surfaces = null; entry.Textures = null;
        }
        if (entries.Count <= Most) return;
        foreach (var old in entries.Values.Where(e => e.Done && e.Seen < frame - 1).OrderBy(e => e.Seen).Take(entries.Count - Most + 50).ToArray()) Forget(old.Path);
    }

    void ReadAll()
    {
        while (true)
        {
            Entry entry;
            lock (wanted)
            {
                while (wanted.Count == 0 && !stop) Monitor.Wait(wanted);
                if (stop) return;
                entry = wanted[^1];
                wanted.RemoveAt(wanted.Count - 1);
            }
            // (a file that cannot be read shows its kind in place of a picture; a source being written is told again)
            try { Read(entry); }
            catch (Exception e) when (e is not OutOfMemoryException) { Console.WriteLine($"editor: no picture of {entry.Path}: {e.Message}"); }
            lock (read) read.Enqueue(entry);
        }
    }

    static PreparedTexture Small(string path)
    {
        if (path.EndsWith(".btex", StringComparison.OrdinalIgnoreCase)) return PreparedTexture.Read(path, Size);
        var pixels = TexturePreparation.Decode(File.ReadAllBytes(path), out int w, out int h);
        return TexturePreparation.Build(pixels, w, h, new TextureOptions(TextureUse.Colour) { MaxSize = Size, Compress = false, Mips = false });
    }

    /// <summary>The file of the mesh a prefab is shown by, or null. Reads files only.</summary>
    string MeshOf(string prefab)
    {
        string key = Path.GetRelativePath(project.Prefabs.Folder, prefab).Replace('\\', '/');
        foreach (var part in project.Prefabs.Resolve(PrefabFile.Load(prefab), key[..^PrefabFile.Extension.Length]))
            if (part.Components.TryGetValue(nameof(MeshRef), out var of) && (string)of[nameof(MeshRef.Mesh)] is { Length: > 0 } mesh)
                return mesh.EndsWith(".brm", StringComparison.OrdinalIgnoreCase) && Path.Combine(project.Content, mesh) is var file && File.Exists(file) ? file : null;
        return null;
    }

    void Read(Entry entry)
    {
        string path = IsPrefab(entry.Path) ? MeshOf(entry.Path) : entry.Path;
        if (path == null) return;
        if (!path.EndsWith(".brm", StringComparison.OrdinalIgnoreCase)) { entry.Read = Small(path); return; }
        var (_, _, surfaces) = Geometry.ReadHead(path);
        var files = surfaces.Select(s => project.TextureFile(path, s.Texture)).ToArray();
        // (each file's name, length and time stand for what is in it)
        string state = string.Join('|', files.Prepend(path).Select(f => f == null ? "" : $"{f}:{new FileInfo(f).Length}:{File.GetLastWriteTimeUtc(f).Ticks}")) + "|" + Version;
        string kept = Path.Combine(folder, ImportManifest.Hash(System.Text.Encoding.UTF8.GetBytes(state)) + ".png");
        if (File.Exists(kept)) { entry.Read = Small(kept); return; }

        var mesh = Geometry.Read(path);
        if (mesh.Indices.Length < 3) return;
        var vertices = new Vertex[mesh.Colors.Length];
        Vector3 least = new(float.MaxValue), most = new(float.MinValue);
        for (int v = 0; v < vertices.Length; v++)
        {
            ref var to = ref vertices[v];
            to.Position = new(mesh.Positions[3 * v], mesh.Positions[3 * v + 1], mesh.Positions[3 * v + 2]);
            to.Normal = new(mesh.Normals[3 * v], mesh.Normals[3 * v + 1], mesh.Normals[3 * v + 2]);
            to.Uv = new(mesh.Uvs[2 * v], mesh.Uvs[2 * v + 1]);
            to.Tint = new Color { PackedValue = mesh.Colors[v] | 0xff000000 };
            least = Vector3.Min(least, to.Position); most = Vector3.Max(most, to.Position);
        }
        entry.Center = (least + most) / 2; entry.Radius = Math.Max(1e-4f, Vector3.Distance(least, most) / 2);
        entry.Textures = files.Select(f =>
        {
            try { return f == null ? null : f.EndsWith(".btex", StringComparison.OrdinalIgnoreCase) ? PreparedTexture.Read(f, Size) : Small(f); }
            catch (Exception e) when (e is IOException or InvalidDataException) { return null; }
        }).ToArray();
        entry.Indices = mesh.Indices; entry.Surfaces = mesh.Surfaces; entry.KeepAs = kept;
        entry.Vertices = vertices;
    }

    /// <summary>The mesh from its front, a little from the side and above.</summary>
    RenderTarget2D Draw(Entry entry)
    {
        var target = new RenderTarget2D(gpu, Size, Size, false, SurfaceFormat.Color, DepthFormat.Depth24Stencil8);
        effect ??= new BasicEffect(gpu) { VertexColorEnabled = true };
        effect.EnableDefaultLighting();
        effect.PreferPerPixelLighting = true;
        effect.AmbientLightColor = new(.35f, .36f, .4f);
        const float wide = MathF.PI / 6;
        float away = entry.Radius / MathF.Sin(wide / 2) * 1.02f;
        // (a front is toward -Z)
        effect.View = Matrix.CreateLookAt(entry.Center + Vector3.Normalize(new(.6f, .45f, -1)) * away, entry.Center, Vector3.Up);
        effect.Projection = Matrix.CreatePerspectiveFieldOfView(wide, 1, away - entry.Radius * 1.01f, away + entry.Radius * 1.01f);
        effect.World = Matrix.Identity;
        gpu.SetRenderTarget(target);
        gpu.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, new Color(52, 55, 62), 1, 0);
        gpu.DepthStencilState = DepthStencilState.Default; gpu.RasterizerState = RasterizerState.CullNone; gpu.SamplerStates[0] = SamplerState.LinearWrap;
        for (int i = 0; i < entry.Surfaces.Length; i++)
        {
            var surface = entry.Surfaces[i];
            if (surface.Count < 3) continue;
            using var texture = entry.Textures[i]?.Create(gpu, Size);
            effect.Texture = texture; effect.TextureEnabled = texture != null;
            gpu.BlendState = surface.Cutoff > 0 ? BlendState.NonPremultiplied : BlendState.Opaque;
            foreach (var pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gpu.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, entry.Vertices, 0, entry.Vertices.Length, entry.Indices, surface.Start, surface.Count / 3);
            }
        }
        effect.Texture = null;
        gpu.SetRenderTarget(null);
        try
        {
            Directory.CreateDirectory(folder);
            string temporary = entry.KeepAs + ".tmp";
            using (var to = File.Create(temporary)) target.SaveAsPng(to, Size, Size);
            File.Move(temporary, entry.KeepAs, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("editor: " + e.Message); }
        return target;
    }

    public void Dispose()
    {
        lock (wanted) { stop = true; Monitor.Pulse(wanted); }
        reader.Join(2000);
        foreach (var entry in entries.Values) entry.Picture?.Dispose();
        effect?.Dispose();
    }
}
