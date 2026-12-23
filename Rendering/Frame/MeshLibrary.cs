using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// The meshes a <see cref="MeshRef"/> names, by the file's symbol: read and uploaded when first asked for, and kept. One
/// that cannot be read is said once on the console and then never drawn.
/// </summary>
public sealed class MeshLibrary : IDisposable
{
    readonly Func<string, StaticMeshRenderer.Batch> load;
    readonly Dictionary<int, StaticMeshRenderer.Batch> batches = new();

    /// <param name="content">The folder the symbols' paths start from.</param>
    public MeshLibrary(StaticMeshRenderer meshes, string content) : this(name => meshes.LoadModel(Path.Combine(content, name))) { }

    /// <summary>For meshes found another way: the batch of a symbol's text, which the library then owns, or null for none.</summary>
    public MeshLibrary(Func<string, StaticMeshRenderer.Batch> load) => this.load = load;

    /// <summary>The batch and its bounds in the mesh's own space; false when there is no such mesh. On the thread that draws.</summary>
    public bool TryGet(Symbol mesh, out StaticMeshRenderer.Batch batch, out BoundingSphere bounds)
    {
        if (!batches.TryGetValue(mesh.Id, out batch)) batches.Add(mesh.Id, batch = Read(mesh));
        bounds = batch?.Bounds ?? default;
        return batch != null;
    }

    StaticMeshRenderer.Batch Read(Symbol mesh)
    {
        if (mesh.IsEmpty) return null;
        try { return load(mesh.ToString()); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.WriteLine($"meshes: {mesh}: {e.Message}");
            return null;
        }
    }

    /// <summary>Lets go of a mesh, to be read again when next asked for: its file changed. On the thread that draws, between frames.</summary>
    public void Forget(Symbol mesh) { if (batches.Remove(mesh.Id, out var batch)) batch?.Dispose(); }

    /// <summary>The same for all of them.</summary>
    public void Clear()
    {
        foreach (var batch in batches.Values) batch?.Dispose();
        batches.Clear();
    }

    public void Dispose() => Clear();
}
