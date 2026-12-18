using System.Runtime.InteropServices;
using CodexEngine.Runtime.Entities;
using Foundry.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using N = System.Numerics;

namespace CodexEngine.Editor;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct EditorVertex : IVertexType
{
    public Vector3 Position, Normal;
    public Color Color;
    public Vector2 Uv;
    public static readonly VertexDeclaration Layout = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
        new VertexElement(24, VertexElementFormat.Color, VertexElementUsage.Color, 0),
        new VertexElement(28, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0));
    readonly VertexDeclaration IVertexType.VertexDeclaration => Layout;
}

/// <summary>A .brm mesh ready to draw and to click on.</summary>
public sealed class EditorMesh : IDisposable
{
    readonly Geometry geometry;
    readonly VertexBuffer vertices;
    readonly IndexBuffer indices;
    readonly Texture2D[] textures;
    public readonly N.Vector3 Min = new(float.MaxValue), Max = new(float.MinValue);

    public EditorMesh(GraphicsDevice gpu, Geometry geometry, Func<string, Texture2D> texture)
    {
        this.geometry = geometry;
        var corners = new EditorVertex[geometry.Colors.Length];
        for (int v = 0; v < corners.Length; v++)
        {
            var c = new Color { PackedValue = geometry.Colors[v] };
            var at = Corner(v);
            Min = N.Vector3.Min(Min, at); Max = N.Vector3.Max(Max, at);
            corners[v] = new EditorVertex
            {
                Position = new(at.X, at.Y, at.Z), Normal = new(geometry.Normals[3 * v], geometry.Normals[3 * v + 1], geometry.Normals[3 * v + 2]),
                // (games keep other things than coverage in the colours' alpha)
                Color = new Color(c.R, c.G, c.B, (byte)255), Uv = new(geometry.Uvs[2 * v], geometry.Uvs[2 * v + 1]),
            };
        }
        if (corners.Length == 0 || geometry.Indices.Length < 3) { Min = Max = default; return; }
        vertices = new VertexBuffer(gpu, EditorVertex.Layout, corners.Length, BufferUsage.WriteOnly);
        vertices.SetData(corners);
        indices = new IndexBuffer(gpu, IndexElementSize.ThirtyTwoBits, geometry.Indices.Length, BufferUsage.WriteOnly);
        indices.SetData(geometry.Indices);
        textures = geometry.Surfaces.Select(s => texture(s.Texture)).ToArray();
    }

    N.Vector3 Corner(int v) => new(geometry.Positions[3 * v], geometry.Positions[3 * v + 1], geometry.Positions[3 * v + 2]);

    public void Draw(EditorView view, in WorldTransform at, N.Vector3 tint, float opacity)
    {
        if (vertices == null) return;
        var gpu = view.Gpu;
        gpu.RasterizerState = RasterizerState.CullNone;
        gpu.SamplerStates[0] = SamplerState.LinearWrap;
        view.Surface.World = Matrix.CreateScale(at.Scale) * Matrix.CreateFromQuaternion(new Quaternion(at.Rotation.X, at.Rotation.Y, at.Rotation.Z, at.Rotation.W))
            * Matrix.CreateTranslation(at.Position.X, at.Position.Y, at.Position.Z);
        view.Surface.DiffuseColor = new Vector3(tint.X, tint.Y, tint.Z);
        view.Surface.Alpha = opacity;
        gpu.SetVertexBuffer(vertices);
        gpu.Indices = indices;
        for (int i = 0; i < textures.Length; i++)
        {
            if (geometry.Surfaces[i].Count < 3) continue;
            view.Surface.Texture = textures[i];
            view.Surface.CurrentTechnique.Passes[0].Apply();
            gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, vertices.VertexCount, geometry.Surfaces[i].Start, geometry.Surfaces[i].Count / 3);
        }
    }

    /// <summary>How far along a ray the mesh is first met, or null.</summary>
    public float? Raycast(in WorldTransform at, N.Vector3 from, N.Vector3 direction)
    {
        if (at.Scale == 0) return null;
        // (in the mesh's space, its length kept, so distances are the world's)
        var back = N.Quaternion.Conjugate(at.Rotation);
        from = N.Vector3.Transform(from - at.Position, back) / at.Scale;
        direction = N.Vector3.Transform(direction, back) / at.Scale;
        float nearest = float.MaxValue;
        var list = geometry.Indices;
        for (int k = 0; k + 2 < list.Length; k += 3)
        {
            var a = Corner(list[k]); var ab = Corner(list[k + 1]) - a; var ac = Corner(list[k + 2]) - a;
            var h = N.Vector3.Cross(direction, ac);
            float det = N.Vector3.Dot(ab, h);
            if (MathF.Abs(det) < 1e-12f) continue;
            var s = from - a;
            float u = N.Vector3.Dot(s, h) / det;
            if (u < 0 || u > 1) continue;
            var q = N.Vector3.Cross(s, ab);
            float v = N.Vector3.Dot(direction, q) / det;
            if (v < 0 || u + v > 1) continue;
            float t = N.Vector3.Dot(ac, q) / det;
            if (t > 1e-4f && t < nearest) nearest = t;
        }
        return nearest < float.MaxValue ? nearest : null;
    }

    public void Dispose() { vertices?.Dispose(); indices?.Dispose(); }
}

/// <summary>The project's meshes and textures, read when first shown.</summary>
public sealed class MeshCache : IDisposable
{
    readonly GraphicsDevice gpu;
    readonly EditorProject project;
    readonly Dictionary<int, EditorMesh> meshes = new();
    readonly Dictionary<string, Texture2D> textures = new(StringComparer.OrdinalIgnoreCase);
    readonly Texture2D white;

    public MeshCache(GraphicsDevice gpu, EditorProject project)
    {
        this.gpu = gpu; this.project = project;
        white = new Texture2D(gpu, 1, 1);
        white.SetData([Color.White]);
    }

    /// <summary>The mesh a component names, or null (no such file, or not one that can be read).</summary>
    public EditorMesh Get(Symbol mesh)
    {
        if (mesh.IsEmpty) return null;
        if (meshes.TryGetValue(mesh.Id, out var known)) return known;
        var path = Path.Combine(project.Content, mesh.ToString());
        EditorMesh made = null;
        if (path.EndsWith(".brm", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            try
            {
                var folders = new List<string> { Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), "..", "Textures")) };
                folders.AddRange(project.Textures);
                made = new EditorMesh(gpu, Geometry.Read(path), name => Texture(name, folders));
            }
            catch (Exception e) when (e is IOException or InvalidDataException) { Console.WriteLine($"editor: {path}: {e.Message}"); }
        return meshes[mesh.Id] = made;
    }

    Texture2D Texture(string name, List<string> folders)
    {
        if (string.IsNullOrEmpty(name)) return white;
        // (a texture's name may carry a mark for the game after a bar)
        var stem = Path.GetFileNameWithoutExtension(name.Split('|')[0]);
        foreach (var folder in folders)
            foreach (var ending in new[] { ".btex", ".png" })
            {
                var path = Path.Combine(folder, stem + ending);
                if (textures.TryGetValue(path, out var known)) return known;
                if (!File.Exists(path)) continue;
                try { return textures[path] = ending == ".png" ? Png(path) : Baked(path); }
                catch (Exception e) when (e is IOException or InvalidDataException) { Console.WriteLine($"editor: {path}: {e.Message}"); }
            }
        return white;
    }

    Texture2D Png(string path) { using var file = File.OpenRead(path); return Texture2D.FromStream(gpu, file); }

    /// <summary>A .btex: width, height, block format, then each level's length and bytes.</summary>
    Texture2D Baked(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        int w = r.ReadInt32(), h = r.ReadInt32();
        var format = r.ReadInt32() switch { 1 => SurfaceFormat.Dxt1, 3 => SurfaceFormat.Dxt3, 5 => SurfaceFormat.Dxt5, 7 => SurfaceFormat.Bc7EXT, _ => throw new InvalidDataException("not a texture this reads") };
        int levels = r.ReadInt32();
        var texture = new Texture2D(gpu, w, h, levels > 1, format);
        for (int i = 0; i < levels; i++) { var bytes = r.ReadBytes(r.ReadInt32()); texture.SetData(i, null, bytes, 0, bytes.Length); }
        return texture;
    }

    public void Dispose()
    {
        foreach (var m in meshes.Values) m?.Dispose();
        foreach (var t in textures.Values) t.Dispose();
        white.Dispose();
    }
}
