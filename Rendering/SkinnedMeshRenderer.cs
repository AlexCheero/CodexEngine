using System;
using System.IO;
using System.Runtime.InteropServices;
using CodexEngine.Rendering.Frame;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>Draws a four-weight mesh using the caller's model-space bone transforms.</summary>
public sealed class SkinnedMeshRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Vertex : IVertexType
    {
        public Vector3 Position, Normal;
        public Vector2 Uv;
        public uint Joints;
        public Vector4 Weights;
        public static readonly VertexDeclaration Layout = new(
            new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
            new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
            new VertexElement(24, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
            new VertexElement(32, VertexElementFormat.Byte4, VertexElementUsage.BlendIndices, 0),
            new VertexElement(36, VertexElementFormat.Vector4, VertexElementUsage.BlendWeight, 0));
        public VertexDeclaration VertexDeclaration => Layout;
    }

    public sealed class Part : IDisposable
    {
        internal readonly VertexBuffer Vertices;
        internal readonly IndexBuffer Indices;
        internal readonly Texture2D Map;
        internal readonly StaticMeshRenderer.MapSlot Normal, Mask, Glow;
        internal readonly Vector4 Tint;
        /// <summary>Multiplies the part's authored tint when drawn (a game recolouring clothes); white leaves it as authored.</summary>
        public Vector4 TintScale = Vector4.One;
        /// <summary>The authored tint (the texture's multiplier).</summary>
        public Vector4 BaseTint => Tint;
        internal readonly Vector4 Factors;
        internal readonly Vector3 Emission;
        internal readonly float Cutoff;
        internal readonly bool Blend;
        /// <summary>Its place in the file, by which it is given a material.</summary>
        internal int Slot;
        /// <summary>Its material maps out of the texture table (<see cref="MaterialMaps.Bits"/>); zero: none.</summary>
        internal Vector4 SurfaceMaps;
        readonly int[] boneIndices;
        readonly Matrix[] inverseBindPoses;
        public BoundingBox Bounds { get; }
        public ReadOnlySpan<int> Bones => boneIndices;
        public ReadOnlySpan<Matrix> Bind => inverseBindPoses;

        internal Part(GraphicsDevice gpu, PartData data, StaticMeshRenderer surfaces)
        {
            boneIndices = data.Bones;
            inverseBindPoses = data.Bind;
            Map = surfaces.Texture(data.Texture);
            Normal = surfaces.Map(data.Material.Normal, StaticMeshRenderer.FlatNormal);
            Mask = surfaces.Map(data.Material.Mask, StaticMeshRenderer.PlainMask);
            Glow = surfaces.Map(data.Material.Glow, StaticMeshRenderer.NoGlow);
            Factors = data.Material.Factors;
            Emission = data.Material.Emission;
            Blend = data.Material.Blend;
            Tint = data.Tint;
            Cutoff = data.Cutoff;
            Bounds = data.Bounds;
            try
            {
                Vertices = new VertexBuffer(gpu, Vertex.Layout, data.Vertices.Length, BufferUsage.WriteOnly);
                Vertices.SetData(data.Vertices);
                Indices = new IndexBuffer(gpu, IndexElementSize.ThirtyTwoBits, data.Indices.Length, BufferUsage.WriteOnly);
                Indices.SetData(data.Indices);
            }
            catch { Dispose(); throw; }
        }
        public void Dispose() { Vertices?.Dispose(); Indices?.Dispose(); }
    }

    readonly GraphicsDevice gpu;
    readonly Effect shader;
    readonly EffectTechnique surfaceTechnique, frameTechnique, mappedTechnique;
    readonly EffectParameter paletteParameter, worldParameter, viewProjectionParameter, mapParameter, tintParameter, cutoffParameter, eyeParameter, originParameter;
    // Absent from effects that shade the base texture alone.
    readonly EffectParameter surfaceMapsParameter, normalParameter, maskParameter, glowParameter, factorsParameter, emissionParameter, numbersParameter;
    readonly BlendState blended = new()
    {
        // Glass leaves the eye distance held in the target's alpha to the surface behind it.
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One
    };
    /// <summary>The most bones a part can follow; a mesh with more is cut into several parts.</summary>
    public const int MaxPartBones = 64;
    readonly Vector4[] palette = new Vector4[MaxPartBones * 3];
    readonly Vector4[] numbers = new Vector4[MaxPartBones / 4];
    PieceMovers followed;
    public Effect Material => shader;
    /// <summary>
    /// Where the zero of the views and eyes given to the draws lies in the world (<c>RenderOrigin</c> of SurfaceInterface.inc.slang; zero: at the
    /// world's own). The meshes' own matrices stay in the world. Worn materials (<see cref="Wear"/>) know no origin but zero.
    /// </summary>
    public Vector3 RenderOrigin { get; set; }
    /// <summary>
    /// Gives a base texture's material maps by its name (<see cref="MaterialMaps.Bits"/>; zero: none), asked as parts are uploaded.
    /// Parts that have some are drawn with the mapped technique in the surface one's place, which reads them from the effect's
    /// <c>DrawMaps</c>.
    /// </summary>
    public Func<string, Vector4> MapsOf;

    public SkinnedMeshRenderer(GraphicsDevice gpu, string effectPath, string surfaceTechnique, string frameTechnique, string mappedTechnique = null)
    {
        this.gpu = gpu;
        shader = new Effect(gpu, File.ReadAllBytes(effectPath));
        this.surfaceTechnique = shader.Techniques[surfaceTechnique];
        this.frameTechnique = shader.Techniques[frameTechnique];
        this.mappedTechnique = mappedTechnique == null ? null : shader.Techniques[mappedTechnique];
        surfaceMapsParameter = shader.Parameters["DrawMaps"];
        paletteParameter = shader.Parameters["Palette"];
        worldParameter = shader.Parameters["World"];
        viewProjectionParameter = shader.Parameters["ViewProjection"];
        mapParameter = shader.Parameters["BaseMap"];
        tintParameter = shader.Parameters["Tint"];
        cutoffParameter = shader.Parameters["AlphaCutoff"];
        eyeParameter = shader.Parameters["EyePosition"];
        originParameter = shader.Parameters["RenderOrigin"];
        normalParameter = shader.Parameters["NormalMap"];
        maskParameter = shader.Parameters["MaskMap"];
        glowParameter = shader.Parameters["GlowMap"];
        factorsParameter = shader.Parameters["Material"];
        emissionParameter = shader.Parameters["Emission"];
        numbersParameter = shader.Parameters["BoneNumbers"];
    }

    /// <summary>Converts the file's three left-handed affine rows into an FNA row-vector transform.</summary>
    public static Matrix ReadMatrix(BinaryReader reader)
    {
        Span<float> m = stackalloc float[12];
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(m));
        return new Matrix(m[0],m[4],-m[8],0, m[1],m[5],-m[9],0, -m[2],-m[6],m[10],0, m[3],m[7],-m[11],1);
    }

    public sealed class PartData
    {
        internal Vertex[] Vertices;
        internal int[] Indices, Bones;
        internal Matrix[] Bind;
        internal StaticMeshRenderer.TextureData Texture;
        internal SurfaceMaterial Material = SurfaceMaterial.Plain;
        internal Vector4 Tint;
        internal float Cutoff;
        internal BoundingBox Bounds;
    }

    /// <summary>
    /// Decodes parts on any thread. With <paramref name="surfaces"/>, each part also takes the authored
    /// material that shares its base texture and tint. Its maps stream in after upload, see <see cref="StaticMeshRenderer.Map"/>.
    /// <paramref name="model"/> names the asset as kind-id for materials that look alike.
    /// </summary>
    public static PartData[] ReadParts(BinaryReader reader, Func<string, long, StaticMeshRenderer.TextureData> readTexture,
        StaticMeshRenderer surfaces = null, string model = null)
    {
        var parts = new PartData[reader.ReadInt32()];
        for (int i = 0; i < parts.Length; i++)
        {
            var data = parts[i] = new PartData();
            data.Texture = readTexture(reader.ReadString(), reader.ReadInt64());
            data.Tint = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            if (surfaces != null) data.Material = surfaces.Materials.Find(data.Texture.Name, data.Tint, model);
            data.Cutoff = reader.ReadSingle();
            data.Bones = new int[reader.ReadInt32()];
            data.Bind = new Matrix[data.Bones.Length];
            for (int b = 0; b < data.Bones.Length; b++)
            {
                data.Bones[b] = reader.ReadInt32();
                data.Bind[b] = ReadMatrix(reader);
            }
            data.Vertices = new Vertex[reader.ReadInt32()];
            data.Indices = new int[reader.ReadInt32()];
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(data.Vertices.AsSpan()));
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(data.Indices.AsSpan()));
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (var vertex in data.Vertices)
            {
                min = Vector3.Min(min, vertex.Position);
                max = Vector3.Max(max, vertex.Position);
            }
            data.Bounds = new BoundingBox(min, max);
        }
        return parts;
    }

    /// <summary>
    /// Uploads the first base texture of <paramref name="data"/> not yet on the GPU, on the game thread.
    /// False once there is none left, when <see cref="UploadParts"/> has only the meshes to upload.
    /// </summary>
    public static bool UploadNextTexture(PartData[] data, StaticMeshRenderer surfaces)
    {
        foreach (var part in data)
            if (!surfaces.Uploaded(part.Texture.Name)) { surfaces.Texture(part.Texture); return true; }
        return false;
    }

    /// <summary>Uploads parts on the game thread. Base textures and material maps are shared through <paramref name="surfaces"/>.</summary>
    public Part[] UploadParts(PartData[] data, StaticMeshRenderer surfaces)
    {
        var parts = new Part[data.Length];
        try
        {
            for (int i = 0; i < parts.Length; i++)
                parts[i] = new Part(gpu, data[i], surfaces) { Slot = i, SurfaceMaps = MapsOf?.Invoke(data[i].Texture.Name) ?? default };
        }
        catch { foreach (var part in parts) part?.Dispose(); throw; }
        return parts;
    }

    /// <summary>
    /// Whose bones the next draws show: their numbers go to an effect that includes Shaders/SkinnedMotion.inc.slang (others
    /// leave it alone and cost nothing). Track them with <see cref="ObjectMotion.Track(PieceMovers, ReadOnlySpan{Matrix}, in Matrix)"/>
    /// first, with the bones and the world the draw takes. Null: what is drawn stands still.
    /// </summary>
    public void Follow(PieceMovers movers) => followed = movers;

    /// <summary>
    /// Draws every part with <paramref name="technique"/>. With <paramref name="opaqueOnly"/> the blended
    /// parts are left for <see cref="DrawBlended"/>, which must wait until the opaque scene is finished.
    /// </summary>
    public void Draw(ReadOnlySpan<Part> parts, ReadOnlySpan<Matrix> bones, Matrix world, Matrix viewProjection,
        Vector3 eye, bool inspectFrame, EffectTechnique technique = null, bool opaqueOnly = false)
    {
        Begin(technique ?? (inspectFrame ? frameTechnique : surfaceTechnique), world, viewProjection, eye);
        foreach (var part in parts)
        {
            if (worn?.Of(part.Slot) is { } material) DrawWorn(part, material, bones, world);
            else if (!opaqueOnly || !part.Blend) DrawPart(part, bones);
        }
    }

    /// <summary>Draws the blended parts by their alpha, without writing depth, using a technique that returns premultiplied colour.</summary>
    public void DrawBlended(ReadOnlySpan<Part> parts, ReadOnlySpan<Matrix> bones, Matrix world, Matrix viewProjection,
        Vector3 eye, EffectTechnique technique)
    {
        bool any = false;
        foreach (var part in parts) any |= worn?.Of(part.Slot) is { } material ? Belongs(material) : part.Blend;
        if (!any) return;
        var blend = gpu.BlendState;
        var depth = gpu.DepthStencilState;
        gpu.BlendState = blended;
        gpu.DepthStencilState = DepthStencilState.DepthRead;
        Begin(technique, world, viewProjection, eye);
        foreach (var part in parts)
        {
            if (worn?.Of(part.Slot) is { } material) DrawWorn(part, material, bones, world);
            else if (part.Blend) DrawPart(part, bones);
        }
        gpu.BlendState = blend;
        gpu.DepthStencilState = depth;
    }

    // What is worn by the mesh drawn next.
    FrameContext frame;
    MaterialSet worn;
    MaterialPass wornPass;
    Matrix wornView;
    Runtime.Entities.MaterialTweak wornTweak;
    Vector3 wornTint;
    float wornOpacity;
    int turn, wornFrame = -1;

    /// <summary>
    /// Gives the next draws materials: a part that has one is drawn by the engine's MaterialSkinned effect in the frame's light, or by
    /// its material's own, and the others as before. Call it before <see cref="Draw"/> (<see cref="MaterialPass.Opaque"/> or
    /// <see cref="MaterialPass.Shadow"/>) and before <see cref="DrawBlended"/> (<see cref="MaterialPass.Glass"/>): parts that do not
    /// belong to the pass are left out.
    /// </summary>
    /// <param name="frame">With its <see cref="FrameContext.Materials"/>.</param>
    /// <param name="materials">Of the mesh's .skin file (<see cref="MaterialLibrary.For(Runtime.Entities.Symbol)"/>); null: none from now on.</param>
    /// <param name="viewProjection">What the draws are given too.</param>
    public void Wear(FrameContext frame, MaterialSet materials, MaterialPass pass, in Matrix viewProjection, Vector3 tint, float opacity, in Runtime.Entities.MaterialTweak tweak)
    {
        worn = materials;
        if (materials == null) return;
        if (wornFrame != frame.Materials.Frames || this.frame != frame || wornPass != pass || wornView != viewProjection)
        {
            turn = MaterialDraws.NextTurn();
            wornFrame = frame.Materials.Frames; this.frame = frame; wornPass = pass; wornView = viewProjection;
        }
        wornTint = tint; wornOpacity = opacity; wornTweak = tweak;
    }

    bool Belongs(Material material) => wornPass switch
    {
        MaterialPass.Opaque => !material.SeenThrough && wornOpacity >= 1, MaterialPass.Glass => material.SeenThrough || wornOpacity < 1, _ => material.CastsShadows
    };

    void DrawWorn(Part part, Material material, ReadOnlySpan<Matrix> bones, in Matrix world)
    {
        if (!Belongs(material)) return;
        var library = frame.Materials;
        var effect = library.SkinnedOf(material, out var values);
        library.Light(effect, frame, in wornView, wornPass != MaterialPass.Shadow, turn);
        MaterialEffect.Set(values, library);
        FillPalette(part, bones);
        effect.Palette.SetValue(palette);
        effect.World.SetValue(world);
        if (effect.BoneNumbers != null) { FillNumbers(part); effect.BoneNumbers.SetValue(numbers); }
        effect.Tint?.SetValue(part.Tint);
        var c = wornTweak.Color; var e = wornTweak.Emissive; var own = wornTweak.Custom; var scale = part.TintScale;
        effect.SkinTint.SetValue(new Vector4(wornTint.X * c.X * scale.X, wornTint.Y * c.Y * scale.Y, wornTint.Z * c.Z * scale.Z, wornOpacity * scale.W));
        effect.SkinGlow?.SetValue(new Vector4(e.X, e.Y, e.Z, wornTweak.Roughness));
        effect.SkinCustom?.SetValue(new Vector4(own.X, own.Y, own.Z, own.W));
        effect.SkinMaterial.SetValue((float)material.Row);
        var technique = wornPass switch { MaterialPass.Shadow => effect.Shadow, MaterialPass.Glass => effect.Glass, _ => frame.NumbersObjects ? effect.Moving : effect.Opaque };
        effect.Effect.CurrentTechnique = technique;
        library.Bind();
        gpu.SetVertexBuffer(part.Vertices);
        gpu.Indices = part.Indices;
        technique.Passes[0].Apply();
        gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, part.Vertices.VertexCount, 0, part.Indices.IndexCount / 3);
        library.Release();
    }

    void Begin(EffectTechnique technique, Matrix world, Matrix viewProjection, Vector3 eye)
    {
        shader.CurrentTechnique = technique;
        worldParameter.SetValue(world);
        viewProjectionParameter.SetValue(viewProjection);
        eyeParameter.SetValue(eye);
        originParameter?.SetValue(RenderOrigin);
        gpu.SamplerStates[0] = gpu.SamplerStates[3] = gpu.SamplerStates[4] = gpu.SamplerStates[5] = StaticMeshRenderer.SurfaceSampler;
    }

    void FillPalette(Part part, ReadOnlySpan<Matrix> bones)
    {
        SkinnedPose.Palette(part.Bones, part.Bind, bones, palette);
    }

    void FillNumbers(Part part)
    {
        var given = followed != null ? followed.Numbers : default;
        var places = MemoryMarshal.Cast<Vector4, float>(numbers.AsSpan());
        for (int k = 0; k < part.Bones.Length; k++)
            places[k] = part.Bones[k] < given.Length ? given[part.Bones[k]] : 0;
    }

    void DrawPart(Part part, ReadOnlySpan<Matrix> bones)
    {
        FillPalette(part, bones);
        paletteParameter.SetValue(palette);
        if (numbersParameter != null)
        {
            FillNumbers(part);
            numbersParameter.SetValue(numbers);
        }
        mapParameter.SetValue(part.Map);
        normalParameter?.SetValue(part.Normal.Current);
        maskParameter?.SetValue(part.Mask.Current);
        glowParameter?.SetValue(part.Glow.Current);
        factorsParameter?.SetValue(part.Factors);
        emissionParameter?.SetValue(part.Emission);
        tintParameter.SetValue(part.Tint * part.TintScale);
        cutoffParameter.SetValue(part.Cutoff);
        gpu.SetVertexBuffer(part.Vertices);
        gpu.Indices = part.Indices;
        // (the words are bits, not numbers: compared as such)
        bool mapped = mappedTechnique != null && shader.CurrentTechnique == surfaceTechnique && BitConverter.SingleToUInt32Bits(part.SurfaceMaps.X) != 0;
        if (mapped) { surfaceMapsParameter.SetValue(part.SurfaceMaps); shader.CurrentTechnique = mappedTechnique; }
        shader.CurrentTechnique.Passes[0].Apply();
        gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, part.Vertices.VertexCount, 0, part.Indices.IndexCount/3);
        if (mapped) shader.CurrentTechnique = surfaceTechnique;
    }

    public void Dispose() { shader.Dispose(); blended.Dispose(); }
}
