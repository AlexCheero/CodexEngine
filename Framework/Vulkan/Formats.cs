using System;
using Brutal.VulkanApi;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Framework.Vulkan;

/// <summary>XNA enums to Vulkan ones.</summary>
internal static class Formats
{
    public static VkFormat Surface(SurfaceFormat format) => format switch
    {
        SurfaceFormat.Color => VkFormat.R8G8B8A8UNorm,
        SurfaceFormat.ColorSrgbEXT => VkFormat.R8G8B8A8SRGB,
        SurfaceFormat.ColorBgraEXT => VkFormat.B8G8R8A8UNorm,
        SurfaceFormat.Bgr565 => VkFormat.R5G6B5UNormPack16,
        SurfaceFormat.Bgra5551 => VkFormat.A1R5G5B5UNormPack16,
        SurfaceFormat.Bgra4444 => VkFormat.B4G4R4A4UNormPack16,
        SurfaceFormat.Dxt1 => VkFormat.Bc1RGBAUNormBlock,
        SurfaceFormat.Dxt3 => VkFormat.Bc2UNormBlock,
        SurfaceFormat.Dxt5 => VkFormat.Bc3UNormBlock,
        SurfaceFormat.Dxt5SrgbEXT => VkFormat.Bc3SRGBBlock,
        SurfaceFormat.Bc7EXT => VkFormat.Bc7UNormBlock,
        SurfaceFormat.Bc7SrgbEXT => VkFormat.Bc7SRGBBlock,
        SurfaceFormat.NormalizedByte2 => VkFormat.R8G8SNorm,
        SurfaceFormat.NormalizedByte4 => VkFormat.R8G8B8A8SNorm,
        SurfaceFormat.Rgba1010102 => VkFormat.A2B10G10R10UNormPack32,
        SurfaceFormat.Rg32 => VkFormat.R16G16UNorm,
        SurfaceFormat.Rgba64 => VkFormat.R16G16B16A16UNorm,
        SurfaceFormat.Alpha8 => VkFormat.R8UNorm,
        SurfaceFormat.Single => VkFormat.R32SFloat,
        SurfaceFormat.Vector2 => VkFormat.R32G32SFloat,
        SurfaceFormat.Vector4 => VkFormat.R32G32B32A32SFloat,
        SurfaceFormat.HalfSingle => VkFormat.R16SFloat,
        SurfaceFormat.HalfVector2 => VkFormat.R16G16SFloat,
        SurfaceFormat.HalfVector4 => VkFormat.R16G16B16A16SFloat,
        SurfaceFormat.HdrBlendable => VkFormat.R16G16B16A16SFloat,
        SurfaceFormat.ByteEXT => VkFormat.R8UNorm,
        SurfaceFormat.UShortEXT => VkFormat.R16UNorm,
        _ => throw new NotSupportedException("SurfaceFormat " + format),
    };

    /// <summary>
    /// Alpha8 keeps its value in alpha, as XNA reads it. Bgra4444 has alpha in its highest bits and blue in its lowest, where the
    /// format every device has (B4G4R4A4) keeps blue, green, red, alpha from the top.
    /// </summary>
    public static VkComponentMapping Swizzle(SurfaceFormat format) => format switch
    {
        SurfaceFormat.Alpha8 => new VkComponentMapping { R = VkComponentSwizzle.Zero, G = VkComponentSwizzle.Zero, B = VkComponentSwizzle.Zero, A = VkComponentSwizzle.R },
        SurfaceFormat.Bgra4444 => new VkComponentMapping { R = VkComponentSwizzle.G, G = VkComponentSwizzle.R, B = VkComponentSwizzle.A, A = VkComponentSwizzle.B },
        _ => default,
    };

    /// <summary>What a compressed format is kept as on a GPU without it (<see cref="BlockDecoder"/>).</summary>
    public static VkFormat Unpacked(SurfaceFormat format) =>
        format is SurfaceFormat.Dxt5SrgbEXT or SurfaceFormat.Bc7SrgbEXT ? VkFormat.R8G8B8A8SRGB : VkFormat.R8G8B8A8UNorm;

    public static bool IsCompressed(SurfaceFormat format) => Texture.GetBlockSizeSquaredEXT(format) == 16;

    public static VkFormat Vertex(VertexElementFormat format) => format switch
    {
        VertexElementFormat.Single => VkFormat.R32SFloat,
        VertexElementFormat.Vector2 => VkFormat.R32G32SFloat,
        VertexElementFormat.Vector3 => VkFormat.R32G32B32SFloat,
        VertexElementFormat.Vector4 => VkFormat.R32G32B32A32SFloat,
        VertexElementFormat.Color => VkFormat.R8G8B8A8UNorm,
        VertexElementFormat.Byte4 => VkFormat.R8G8B8A8UScaled,
        VertexElementFormat.Short2 => VkFormat.R16G16SScaled,
        VertexElementFormat.Short4 => VkFormat.R16G16B16A16SScaled,
        VertexElementFormat.NormalizedShort2 => VkFormat.R16G16SNorm,
        VertexElementFormat.NormalizedShort4 => VkFormat.R16G16B16A16SNorm,
        VertexElementFormat.HalfVector2 => VkFormat.R16G16SFloat,
        VertexElementFormat.HalfVector4 => VkFormat.R16G16B16A16SFloat,
        _ => throw new NotSupportedException("VertexElementFormat " + format),
    };

    /// <summary>The HLSL semantic a vertex element feeds.</summary>
    public static string Semantic(VertexElementUsage usage) => usage switch
    {
        VertexElementUsage.Position => "POSITION",
        VertexElementUsage.Color => "COLOR",
        VertexElementUsage.TextureCoordinate => "TEXCOORD",
        VertexElementUsage.Normal => "NORMAL",
        VertexElementUsage.Binormal => "BINORMAL",
        VertexElementUsage.Tangent => "TANGENT",
        VertexElementUsage.BlendIndices => "BLENDINDICES",
        VertexElementUsage.BlendWeight => "BLENDWEIGHT",
        VertexElementUsage.Depth => "DEPTH",
        VertexElementUsage.Fog => "FOG",
        VertexElementUsage.PointSize => "PSIZE",
        VertexElementUsage.Sample => "SAMPLE",
        VertexElementUsage.TessellateFactor => "TESSFACTOR",
        _ => "UNKNOWN",
    };

    public static VkBlendFactor Blend(Blend blend) => blend switch
    {
        Microsoft.Xna.Framework.Graphics.Blend.One => VkBlendFactor.One,
        Microsoft.Xna.Framework.Graphics.Blend.Zero => VkBlendFactor.Zero,
        Microsoft.Xna.Framework.Graphics.Blend.SourceColor => VkBlendFactor.SrcColor,
        Microsoft.Xna.Framework.Graphics.Blend.InverseSourceColor => VkBlendFactor.OneMinusSrcColor,
        Microsoft.Xna.Framework.Graphics.Blend.SourceAlpha => VkBlendFactor.SrcAlpha,
        Microsoft.Xna.Framework.Graphics.Blend.InverseSourceAlpha => VkBlendFactor.OneMinusSrcAlpha,
        Microsoft.Xna.Framework.Graphics.Blend.DestinationColor => VkBlendFactor.DstColor,
        Microsoft.Xna.Framework.Graphics.Blend.InverseDestinationColor => VkBlendFactor.OneMinusDstColor,
        Microsoft.Xna.Framework.Graphics.Blend.DestinationAlpha => VkBlendFactor.DstAlpha,
        Microsoft.Xna.Framework.Graphics.Blend.InverseDestinationAlpha => VkBlendFactor.OneMinusDstAlpha,
        Microsoft.Xna.Framework.Graphics.Blend.BlendFactor => VkBlendFactor.ConstantColor,
        Microsoft.Xna.Framework.Graphics.Blend.InverseBlendFactor => VkBlendFactor.OneMinusConstantColor,
        Microsoft.Xna.Framework.Graphics.Blend.SourceAlphaSaturation => VkBlendFactor.SrcAlphaSaturate,
        _ => VkBlendFactor.One,
    };

    public static VkBlendOp BlendOp(BlendFunction function) => function switch
    {
        BlendFunction.Add => VkBlendOp.Add,
        BlendFunction.Subtract => VkBlendOp.Subtract,
        BlendFunction.ReverseSubtract => VkBlendOp.ReverseSubtract,
        BlendFunction.Max => VkBlendOp.Max,
        BlendFunction.Min => VkBlendOp.Min,
        _ => VkBlendOp.Add,
    };

    public static VkCompareOp Compare(CompareFunction function) => function switch
    {
        CompareFunction.Always => VkCompareOp.Always,
        CompareFunction.Never => VkCompareOp.Never,
        CompareFunction.Less => VkCompareOp.Less,
        CompareFunction.LessEqual => VkCompareOp.LessOrEqual,
        CompareFunction.Equal => VkCompareOp.Equal,
        CompareFunction.GreaterEqual => VkCompareOp.GreaterOrEqual,
        CompareFunction.Greater => VkCompareOp.Greater,
        CompareFunction.NotEqual => VkCompareOp.NotEqual,
        _ => VkCompareOp.Always,
    };

    public static VkStencilOp Stencil(StencilOperation operation) => operation switch
    {
        StencilOperation.Keep => VkStencilOp.Keep,
        StencilOperation.Zero => VkStencilOp.Zero,
        StencilOperation.Replace => VkStencilOp.Replace,
        StencilOperation.Increment => VkStencilOp.IncrementAndWrap,
        StencilOperation.Decrement => VkStencilOp.DecrementAndWrap,
        StencilOperation.IncrementSaturation => VkStencilOp.IncrementAndClamp,
        StencilOperation.DecrementSaturation => VkStencilOp.DecrementAndClamp,
        StencilOperation.Invert => VkStencilOp.Invert,
        _ => VkStencilOp.Keep,
    };

    public static VkSamplerAddressMode Address(TextureAddressMode mode) => mode switch
    {
        TextureAddressMode.Clamp => VkSamplerAddressMode.ClampToEdge,
        TextureAddressMode.Mirror => VkSamplerAddressMode.MirroredRepeat,
        _ => VkSamplerAddressMode.Repeat,
    };

    /// <summary>Min, mag and mip filters of an XNA filter; anisotropic filters linearly underneath.</summary>
    public static (VkFilter Min, VkFilter Mag, VkSamplerMipmapMode Mip) Filter(TextureFilter filter) => filter switch
    {
        TextureFilter.Point => (VkFilter.Nearest, VkFilter.Nearest, VkSamplerMipmapMode.Nearest),
        TextureFilter.LinearMipPoint => (VkFilter.Linear, VkFilter.Linear, VkSamplerMipmapMode.Nearest),
        TextureFilter.PointMipLinear => (VkFilter.Nearest, VkFilter.Nearest, VkSamplerMipmapMode.Linear),
        TextureFilter.MinLinearMagPointMipLinear => (VkFilter.Linear, VkFilter.Nearest, VkSamplerMipmapMode.Linear),
        TextureFilter.MinLinearMagPointMipPoint => (VkFilter.Linear, VkFilter.Nearest, VkSamplerMipmapMode.Nearest),
        TextureFilter.MinPointMagLinearMipLinear => (VkFilter.Nearest, VkFilter.Linear, VkSamplerMipmapMode.Linear),
        TextureFilter.MinPointMagLinearMipPoint => (VkFilter.Nearest, VkFilter.Linear, VkSamplerMipmapMode.Nearest),
        _ => (VkFilter.Linear, VkFilter.Linear, VkSamplerMipmapMode.Linear),
    };

    public static VkPrimitiveTopology Topology(PrimitiveType type) => type switch
    {
        PrimitiveType.TriangleStrip => VkPrimitiveTopology.TriangleStrip,
        PrimitiveType.LineList => VkPrimitiveTopology.LineList,
        PrimitiveType.LineStrip => VkPrimitiveTopology.LineStrip,
        PrimitiveType.PointListEXT => VkPrimitiveTopology.PointList,
        _ => VkPrimitiveTopology.TriangleList,
    };

    /// <summary>The topology class a pipeline is built for; the exact topology is dynamic state.</summary>
    public static int TopologyClass(PrimitiveType type) => type switch
    {
        PrimitiveType.LineList or PrimitiveType.LineStrip => 1,
        PrimitiveType.PointListEXT => 2,
        _ => 0,
    };

    public static int Vertices(PrimitiveType type, int primitives) => type switch
    {
        PrimitiveType.TriangleList => primitives * 3,
        PrimitiveType.TriangleStrip => primitives + 2,
        PrimitiveType.LineList => primitives * 2,
        PrimitiveType.LineStrip => primitives + 1,
        _ => primitives,
    };

    public static VkSampleCountFlags Samples(int count) => count switch
    {
        <= 1 => VkSampleCountFlags._1Bit,
        2 => VkSampleCountFlags._2Bit,
        4 => VkSampleCountFlags._4Bit,
        8 => VkSampleCountFlags._8Bit,
        _ => VkSampleCountFlags._16Bit,
    };

    public static VkColorComponentFlags ColorMask(ColorWriteChannels channels)
    {
        var mask = VkColorComponentFlags.None;
        if ((channels & ColorWriteChannels.Red) != 0) mask |= VkColorComponentFlags.RBit;
        if ((channels & ColorWriteChannels.Green) != 0) mask |= VkColorComponentFlags.GBit;
        if ((channels & ColorWriteChannels.Blue) != 0) mask |= VkColorComponentFlags.BBit;
        if ((channels & ColorWriteChannels.Alpha) != 0) mask |= VkColorComponentFlags.ABit;
        return mask;
    }

    public static bool HasStencil(VkFormat format) => format is VkFormat.D24UNormS8UInt or VkFormat.D32SFloatS8UInt or VkFormat.D16UNormS8UInt;
}
