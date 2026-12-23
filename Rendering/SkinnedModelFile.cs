using System.Runtime.InteropServices;
using CodexEngine.Runtime.Animation;
using N = System.Numerics;

namespace CodexEngine.Rendering;

/// <summary>One part of a skinned model as a content step makes it: triangles of one material that follow at most <see cref="SkinnedMeshRenderer.MaxPartBones"/> bones.</summary>
public sealed class SkinnedPartSource
{
    /// <summary>The base texture as <see cref="StaticMeshRenderer.ReadTexture"/> takes it; empty: white.</summary>
    public string Texture = "";
    /// <summary>Display-encoded.</summary>
    public N.Vector4 Tint = N.Vector4.One;
    public float Cutoff;
    /// <summary>The skeleton's bones it follows, and for each the matrix from the mesh to the bone (for row vectors, right-handed).</summary>
    public int[] Bones;
    public N.Matrix4x4[] Bind;
    public N.Vector3[] Positions, Normals;
    public N.Vector2[] Uvs;
    /// <summary>Four for each vertex, places in <see cref="Bones"/>.</summary>
    public byte[] Joints;
    public N.Vector4[] Weights;
    public int[] Indices;
}

/// <summary>
/// The engine's file of a skinned model (<c>*.skin</c>): "CXSK", a version, the names of the bones it was made for, then the parts as
/// <see cref="SkinnedMeshRenderer.ReadParts"/> reads them. Its skeleton and clips are an <see cref="AnimationSet"/> beside it. (Games
/// have older files of that ending with a head of their own; those they read themselves.)
/// </summary>
public static class SkinnedModelFile
{
    public const string Extension = ".skin";
    const uint Magic = 0x4B535843;   // "CXSK"
    public const int Version = 1;

    public static void Write(Stream to, ReadOnlySpan<string> bones, IReadOnlyList<SkinnedPartSource> parts)
    {
        using var w = new BinaryWriter(to, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(Magic); w.Write(Version); w.Write(bones.Length);
        foreach (string bone in bones) w.Write(bone);
        w.Write(parts.Count);
        foreach (var p in parts)
        {
            if (p.Bones.Length > SkinnedMeshRenderer.MaxPartBones) throw new InvalidDataException($"a part follows {p.Bones.Length} bones, {SkinnedMeshRenderer.MaxPartBones} at most");
            w.Write(p.Texture); w.Write(0L);
            w.Write(p.Tint.X); w.Write(p.Tint.Y); w.Write(p.Tint.Z); w.Write(p.Tint.W); w.Write(p.Cutoff);
            w.Write(p.Bones.Length);
            for (int b = 0; b < p.Bones.Length; b++) { w.Write(p.Bones[b]); Write(w, p.Bind[b]); }
            var vertices = new SkinnedMeshRenderer.Vertex[p.Positions.Length];
            for (int v = 0; v < vertices.Length; v++)
                vertices[v] = new()
                {
                    Position = p.Positions[v].ToFramework(), Normal = p.Normals[v].ToFramework(), Uv = new(p.Uvs[v].X, p.Uvs[v].Y),
                    Joints = (uint)(p.Joints[4 * v] | p.Joints[4 * v + 1] << 8 | p.Joints[4 * v + 2] << 16 | p.Joints[4 * v + 3] << 24),
                    Weights = new(p.Weights[v].X, p.Weights[v].Y, p.Weights[v].Z, p.Weights[v].W),
                };
            w.Write(vertices.Length); w.Write(p.Indices.Length);
            w.Write(MemoryMarshal.AsBytes(vertices.AsSpan())); w.Write(MemoryMarshal.AsBytes(p.Indices.AsSpan()));
        }
    }

    /// <summary>A matrix as <see cref="SkinnedMeshRenderer.ReadMatrix"/> reads it: three rows for column vectors, left-handed.</summary>
    static void Write(BinaryWriter w, in N.Matrix4x4 m)
    {
        w.Write(m.M11); w.Write(m.M21); w.Write(-m.M31); w.Write(m.M41);
        w.Write(m.M12); w.Write(m.M22); w.Write(-m.M32); w.Write(m.M42);
        w.Write(-m.M13); w.Write(-m.M23); w.Write(m.M33); w.Write(-m.M43);
    }

    /// <summary>
    /// Reads a file's parts, on any thread; <see cref="SkinnedMeshRenderer.UploadParts"/> puts them on the GPU. <paramref name="bones"/>
    /// are the names they were made for: the skeleton that moves them must have the same in the same order.
    /// </summary>
    public static SkinnedMeshRenderer.PartData[] Read(string path, StaticMeshRenderer surfaces, out string[] bones) => Read(path, surfaces, surfaces.ReadShared, out bones);

    /// <summary>The same with base textures the caller finds.</summary>
    public static SkinnedMeshRenderer.PartData[] Read(string path, StaticMeshRenderer surfaces, Func<string, StaticMeshRenderer.TextureData> texture, out string[] bones)
    {
        using var r = new BinaryReader(new BufferedStream(File.OpenRead(path), 65536));
        try
        {
            if (r.ReadUInt32() != Magic) throw new InvalidDataException("not a skinned model of the engine's");
            int version = r.ReadInt32();
            if (version is < 1 or > Version) throw new InvalidDataException($"a skinned model of version {version}; this reads up to {Version}");
            int count = r.ReadInt32();
            if (count is < 0 or > 65535) throw new InvalidDataException($"{count} bones");
            bones = new string[count];
            for (int i = 0; i < count; i++) bones[i] = r.ReadString();
            return SkinnedMeshRenderer.ReadParts(r, (name, _) => texture(name), surfaces, Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }
}
