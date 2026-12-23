using CodexEngine.Rendering;
using CodexEngine.Runtime.Entities;
using Foundry.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>A .brm mesh ready to draw and to click on.</summary>
public sealed class EditorMesh
{
    readonly Geometry geometry;
    readonly Func<string, Texture2D> texture;
    public readonly N.Vector3 Min = new(float.MaxValue), Max = new(float.MinValue);
    /// <summary>A ball round it.</summary>
    public N.Vector3 Center => (Min + Max) / 2;
    public float Radius => N.Vector3.Distance(Min, Max) / 2;

    public EditorMesh(Geometry geometry, Func<string, Texture2D> texture)
    {
        this.geometry = geometry; this.texture = texture;
        for (int v = 0; v < geometry.Colors.Length; v++) { Min = N.Vector3.Min(Min, Corner(v)); Max = N.Vector3.Max(Max, Corner(v)); }
        if (geometry.Colors.Length == 0 || geometry.Indices.Length < 3) Min = Max = default;
    }

    /// <summary>The mesh as the stock frame draws it, or null when there is nothing to draw.</summary>
    public StaticMeshRenderer.Batch Batch(StaticMeshRenderer renderer)
    {
        if (geometry.Colors.Length == 0 || geometry.Indices.Length < 3) return null;
        // (games keep other things than coverage in the colours' alpha)
        var opaque = Array.ConvertAll(geometry.Colors, c => c | 0xff000000);
        return renderer.CreateBatch([(geometry with { Colors = opaque }, Matrix.Identity)], texture);
    }

    N.Vector3 Corner(int v) => new(geometry.Positions[3 * v], geometry.Positions[3 * v + 1], geometry.Positions[3 * v + 2]);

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
            try { made = new EditorMesh(Geometry.Read(path), name => Texture(path, name)); }
            catch (Exception e) when (e is IOException or InvalidDataException) { Console.WriteLine($"editor: {path}: {e.Message}"); }
        return meshes[mesh.Id] = made;
    }

    /// <summary>A mesh by its symbol's text, as the picture's library asks for it.</summary>
    public StaticMeshRenderer.Batch BatchOf(StaticMeshRenderer renderer, string mesh) => Get(mesh)?.Batch(renderer);

    /// <summary>The files of these paths (from the content folder) changed: read again when next shown. What was made from them must be made anew too.</summary>
    public void Forget(IEnumerable<string> changed)
    {
        foreach (string path in changed)
        {
            meshes.Remove(Symbol.Of(path).Id);
            if (textures.Remove(Path.GetFullPath(Path.Combine(project.Content, path)), out var texture)) texture.Dispose();
        }
    }

    Texture2D Texture(string mesh, string name)
    {
        if (project.TextureFile(mesh, name) is not { } path) return white;
        path = Path.GetFullPath(path);
        if (textures.TryGetValue(path, out var known)) return known;
        try { return textures[path] = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? Png(path) : PreparedTexture.Read(path).Create(gpu); }
        catch (Exception e) when (e is IOException or InvalidDataException) { Console.WriteLine($"editor: {path}: {e.Message}"); return white; }
    }

    Texture2D Png(string path) { using var file = File.OpenRead(path); return Texture2D.FromStream(gpu, file); }

    public void Dispose()
    {
        foreach (var t in textures.Values) t.Dispose();
        white.Dispose();
    }
}
