using System;
using System.IO;
using System.Runtime.InteropServices;
using Brutal.StbApi;
using Brutal.VulkanApi;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Framework.Vulkan;

/// <summary>
/// The device calls the XNA layer makes, in the shape FNA3D gave them (so the forked FNA sources keep their structure):
/// devices, buffers, textures and renderbuffers travel as <see cref="IntPtr"/> handles. Everything runs on
/// <see cref="VulkanDevice"/>.
/// </summary>
internal static unsafe class Gpu
{
    #region Structures

    [StructLayout(LayoutKind.Sequential)]
    public struct Viewport
    {
        public int x, y, w, h;
        public float minDepth, maxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BlendState
    {
        public Blend colorSourceBlend;
        public Blend colorDestinationBlend;
        public BlendFunction colorBlendFunction;
        public Blend alphaSourceBlend;
        public Blend alphaDestinationBlend;
        public BlendFunction alphaBlendFunction;
        public ColorWriteChannels colorWriteEnable;
        public ColorWriteChannels colorWriteEnable1;
        public ColorWriteChannels colorWriteEnable2;
        public ColorWriteChannels colorWriteEnable3;
        public Color blendFactor;
        public int multiSampleMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DepthStencilState
    {
        public byte depthBufferEnable;
        public byte depthBufferWriteEnable;
        public CompareFunction depthBufferFunction;
        public byte stencilEnable;
        public int stencilMask;
        public int stencilWriteMask;
        public byte twoSidedStencilMode;
        public StencilOperation stencilFail;
        public StencilOperation stencilDepthBufferFail;
        public StencilOperation stencilPass;
        public CompareFunction stencilFunction;
        public StencilOperation ccwStencilFail;
        public StencilOperation ccwStencilDepthBufferFail;
        public StencilOperation ccwStencilPass;
        public CompareFunction ccwStencilFunction;
        public int referenceStencil;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RasterizerState
    {
        public FillMode fillMode;
        public CullMode cullMode;
        public float depthBias;
        public float slopeScaleDepthBias;
        public byte scissorTestEnable;
        public byte multiSampleAntiAlias;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SamplerState : IEquatable<SamplerState>
    {
        public TextureFilter filter;
        public TextureAddressMode addressU;
        public TextureAddressMode addressV;
        public TextureAddressMode addressW;
        public float mipMapLevelOfDetailBias;
        public int maxAnisotropy;
        public int maxMipLevel;

        public bool Equals(SamplerState o) => filter == o.filter && addressU == o.addressU && addressV == o.addressV
            && addressW == o.addressW && mipMapLevelOfDetailBias == o.mipMapLevelOfDetailBias
            && maxAnisotropy == o.maxAnisotropy && maxMipLevel == o.maxMipLevel;
        public override bool Equals(object obj) => obj is SamplerState s && Equals(s);
        public override int GetHashCode() => HashCode.Combine(filter, addressU, addressV, addressW, mipMapLevelOfDetailBias, maxAnisotropy, maxMipLevel);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VertexDeclaration
    {
        public int vertexStride;
        public int elementCount;
        public IntPtr elements; // VertexElement*
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VertexBufferBinding
    {
        public IntPtr vertexBuffer;
        public VertexDeclaration vertexDeclaration;
        public int vertexOffset;
        public int instanceFrequency;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RenderTargetBinding
    {
        public byte type; // 0 = 2D, 1 = cube
        public int data1; // width for 2D, size for cube
        public int data2; // height for 2D, face for cube
        public int levelCount;
        public int multiSampleCount;
        public IntPtr texture;
        public IntPtr colorBuffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PresentationParameters
    {
        public int backBufferWidth;
        public int backBufferHeight;
        public SurfaceFormat backBufferFormat;
        public int multiSampleCount;
        public IntPtr deviceWindowHandle;
        public byte isFullScreen;
        public DepthFormat depthStencilFormat;
        public PresentInterval presentationInterval;
        public DisplayOrientation displayOrientation;
        public RenderTargetUsage renderTargetUsage;
    }

    #endregion

    #region Handles

    static IntPtr Wrap(object o) => GCHandle.ToIntPtr(GCHandle.Alloc(o, GCHandleType.Normal));

    static T Unwrap<T>(IntPtr handle) where T : class => handle == IntPtr.Zero ? null : (T) GCHandle.FromIntPtr(handle).Target;

    static T Free<T>(IntPtr handle) where T : class
    {
        if (handle == IntPtr.Zero) return null;
        var h = GCHandle.FromIntPtr(handle);
        var target = (T) h.Target;
        h.Free();
        return target;
    }

    public static VulkanDevice Device(IntPtr device) => VulkanDevice.FromHandle(device);
    public static GpuBuffer Buffer(IntPtr handle) => Unwrap<GpuBuffer>(handle);
    public static GpuTexture Texture(IntPtr handle) => Unwrap<GpuTexture>(handle);
    public static GpuRenderbuffer Renderbuffer(IntPtr handle) => Unwrap<GpuRenderbuffer>(handle);

    #endregion

    #region Logging

    public delegate void LogFunc(IntPtr msg);

    public static void HookLogFunctions(LogFunc info, LogFunc warn, LogFunc error) { }

    #endregion

    #region Device

    public static IntPtr CreateDevice(ref PresentationParameters parameters, byte debugMode) =>
        new VulkanDevice(ref parameters, debugMode != 0).Handle;

    public static void DestroyDevice(IntPtr device) => Device(device).Dispose();

    public static void GetDrawableSize(IntPtr window, out int w, out int h) => (w, h) = Platform.SdlVulkan.DrawableSize(window);

    public static void SwapBuffers(IntPtr device, ref Rectangle source, ref Rectangle destination, IntPtr window) =>
        Device(device).SwapBuffers(source, destination);

    public static void SwapBuffers(IntPtr device, IntPtr source, IntPtr destination, IntPtr window) =>
        Device(device).SwapBuffers(null, null);

    public static void SwapBuffers(IntPtr device, ref Rectangle source, IntPtr destination, IntPtr window) =>
        Device(device).SwapBuffers(source, null);

    public static void SwapBuffers(IntPtr device, IntPtr source, ref Rectangle destination, IntPtr window) =>
        Device(device).SwapBuffers(null, destination);

    #endregion

    #region Drawing

    public static void Clear(IntPtr device, ClearOptions options, ref Vector4 color, float depth, int stencil) =>
        Device(device).Clear(options, color, depth, stencil);

    public static void DrawIndexedPrimitives(IntPtr device, PrimitiveType type, int baseVertex, int minVertexIndex, int numVertices,
        int startIndex, int primitiveCount, IntPtr indices, IndexElementSize size) =>
        Device(device).DrawIndexed(type, baseVertex, startIndex, primitiveCount, indices, size, 1);

    public static void DrawInstancedPrimitives(IntPtr device, PrimitiveType type, int baseVertex, int minVertexIndex, int numVertices,
        int startIndex, int primitiveCount, int instanceCount, IntPtr indices, IndexElementSize size) =>
        Device(device).DrawIndexed(type, baseVertex, startIndex, primitiveCount, indices, size, instanceCount);

    public static void DrawIndexedIndirect(IntPtr device, PrimitiveType type, IntPtr indices, IndexElementSize size, GpuBuffer arguments,
        int offset, int drawCount, int stride) =>
        Device(device).DrawIndexedIndirect(type, indices, size, arguments, offset, drawCount, stride);

    public static void DrawIndexedIndirectCount(IntPtr device, PrimitiveType type, IntPtr indices, IndexElementSize size, GpuBuffer arguments,
        int offset, GpuBuffer count, int countOffset, int maxDraws, int stride) =>
        Device(device).DrawIndexedIndirectCount(type, indices, size, arguments, offset, count, countOffset, maxDraws, stride);

    public static void DrawPrimitives(IntPtr device, PrimitiveType type, int vertexStart, int primitiveCount) =>
        Device(device).Draw(type, vertexStart, primitiveCount);

    #endregion

    #region Mutable state

    public static void SetViewport(IntPtr device, ref Viewport viewport) => Device(device).SetViewport(ref viewport);
    public static void SetScissorRect(IntPtr device, ref Rectangle scissor) => Device(device).SetScissorRect(ref scissor);
    public static void GetBlendFactor(IntPtr device, out Color factor) => factor = Device(device).BlendFactor;
    public static void SetBlendFactor(IntPtr device, ref Color factor) => Device(device).BlendFactor = factor;
    public static int GetMultiSampleMask(IntPtr device) => Device(device).MultiSampleMask;
    public static void SetMultiSampleMask(IntPtr device, int mask) => Device(device).MultiSampleMask = mask;
    public static int GetReferenceStencil(IntPtr device) => Device(device).ReferenceStencil;
    public static void SetReferenceStencil(IntPtr device, int reference) => Device(device).ReferenceStencil = reference;

    #endregion

    #region Immutable state

    public static void SetBlendState(IntPtr device, ref BlendState state) => Device(device).SetBlendState(ref state);
    public static void SetDepthStencilState(IntPtr device, ref DepthStencilState state) => Device(device).SetDepthStencilState(ref state);
    public static void ApplyRasterizerState(IntPtr device, ref RasterizerState state) => Device(device).ApplyRasterizerState(ref state);

    public static void VerifySampler(IntPtr device, int index, IntPtr texture, ref SamplerState sampler) =>
        Device(device).VerifySampler(index, Texture(texture), ref sampler);

    public static void VerifyVertexSampler(IntPtr device, int index, IntPtr texture, ref SamplerState sampler) =>
        Device(device).VerifySampler(VulkanDevice.TextureSlots + index, Texture(texture), ref sampler);

    public static void ApplyVertexBufferBindings(IntPtr device, VertexBufferBinding* bindings, int count, byte updated, int baseVertex) =>
        Device(device).ApplyVertexBufferBindings(bindings, count, updated != 0);

    #endregion

    #region Render targets

    public static void SetRenderTargets(IntPtr device, IntPtr targets, int count, IntPtr depthStencil, DepthFormat format, byte preserve) =>
        Device(device).SetRenderTargets((RenderTargetBinding*) targets, count, Renderbuffer(depthStencil));

    public static void SetRenderTargets(IntPtr device, RenderTargetBinding* targets, int count, IntPtr depthStencil, DepthFormat format, byte preserve) =>
        Device(device).SetRenderTargets(targets, count, Renderbuffer(depthStencil));

    public static void ResolveTarget(IntPtr device, ref RenderTargetBinding target) => Device(device).ResolveTarget(ref target);

    #endregion

    #region Backbuffer

    public static void ResetBackbuffer(IntPtr device, ref PresentationParameters parameters) => Device(device).ResetBackbuffer(ref parameters);

    public static void ReadBackbuffer(IntPtr device, int x, int y, int w, int h, IntPtr data, int length) =>
        Device(device).ReadBackbuffer(x, y, w, h, data, length);

    public static void GetBackbufferSize(IntPtr device, out int w, out int h) => Device(device).GetBackbufferSize(out w, out h);
    public static SurfaceFormat GetBackbufferSurfaceFormat(IntPtr device) => Device(device).BackbufferFormat;
    public static DepthFormat GetBackbufferDepthFormat(IntPtr device) => Device(device).BackbufferDepthFormat;
    public static int GetBackbufferMultiSampleCount(IntPtr device) => Device(device).BackbufferMultiSampleCount;

    #endregion

    #region Textures

    public static IntPtr CreateTexture2D(IntPtr device, SurfaceFormat format, int width, int height, int levelCount, byte isRenderTarget) =>
        Wrap(Device(device).CreateTexture(GpuTexture.Kind.Texture2D, format, width, height, 1, levelCount, isRenderTarget != 0));

    public static IntPtr CreateTexture3D(IntPtr device, SurfaceFormat format, int width, int height, int depth, int levelCount) =>
        Wrap(Device(device).CreateTexture(GpuTexture.Kind.Texture3D, format, width, height, depth, levelCount, false));

    public static IntPtr CreateTextureCube(IntPtr device, SurfaceFormat format, int size, int levelCount, byte isRenderTarget) =>
        Wrap(Device(device).CreateTexture(GpuTexture.Kind.Cube, format, size, size, 1, levelCount, isRenderTarget != 0));

    public static void AddDisposeTexture(IntPtr device, IntPtr texture)
    {
        var t = Free<GpuTexture>(texture);
        if (t != null && VulkanDevice.Current != null) VulkanDevice.Current.DestroyTexture(t);
    }

    public static void SetTextureData2D(IntPtr device, IntPtr texture, int x, int y, int w, int h, int level, IntPtr data, int length) =>
        Device(device).WriteTexture(Texture(texture), x, y, 0, w, h, 1, level, 0, data, length);

    public static void SetTextureData3D(IntPtr device, IntPtr texture, int x, int y, int z, int w, int h, int d, int level, IntPtr data, int length) =>
        Device(device).WriteTexture(Texture(texture), x, y, z, w, h, d, level, 0, data, length);

    public static void SetTextureDataCube(IntPtr device, IntPtr texture, int x, int y, int w, int h, CubeMapFace face, int level, IntPtr data, int length) =>
        Device(device).WriteTexture(Texture(texture), x, y, 0, w, h, 1, level, (int) face, data, length);

    public static void GetTextureData2D(IntPtr device, IntPtr texture, int x, int y, int w, int h, int level, IntPtr data, int length) =>
        Device(device).ReadTexture(Texture(texture), x, y, 0, w, h, 1, level, 0, data, length);

    public static void GetTextureData3D(IntPtr device, IntPtr texture, int x, int y, int z, int w, int h, int d, int level, IntPtr data, int length) =>
        Device(device).ReadTexture(Texture(texture), x, y, z, w, h, d, level, 0, data, length);

    public static void GetTextureDataCube(IntPtr device, IntPtr texture, int x, int y, int w, int h, CubeMapFace face, int level, IntPtr data, int length) =>
        Device(device).ReadTexture(Texture(texture), x, y, 0, w, h, 1, level, (int) face, data, length);

    #endregion

    #region Renderbuffers

    public static IntPtr GenColorRenderbuffer(IntPtr device, int width, int height, SurfaceFormat format, int multiSampleCount, IntPtr texture) =>
        Wrap(Device(device).CreateColorRenderbuffer(width, height, format, multiSampleCount));

    public static IntPtr GenDepthStencilRenderbuffer(IntPtr device, int width, int height, DepthFormat format, int multiSampleCount) =>
        Wrap(Device(device).CreateDepthRenderbuffer(width, height, format, multiSampleCount));

    public static void AddDisposeRenderbuffer(IntPtr device, IntPtr renderbuffer)
    {
        var r = Free<GpuRenderbuffer>(renderbuffer);
        if (r != null && VulkanDevice.Current != null) VulkanDevice.Current.DestroyRenderbuffer(r);
    }

    #endregion

    #region Buffers

    const VkBufferUsageFlags VertexUsage = VkBufferUsageFlags.VertexBufferBit | VkBufferUsageFlags.StorageBufferBit;
    const VkBufferUsageFlags IndexUsage = VkBufferUsageFlags.IndexBufferBit;

    public static IntPtr GenVertexBuffer(IntPtr device, byte dynamic, BufferUsage usage, int size) =>
        Wrap(Device(device).CreateBuffer(dynamic != 0, size, VertexUsage));

    public static IntPtr GenIndexBuffer(IntPtr device, byte dynamic, BufferUsage usage, int size) =>
        Wrap(Device(device).CreateBuffer(dynamic != 0, size, IndexUsage));

    public static void AddDisposeVertexBuffer(IntPtr device, IntPtr buffer) => DisposeBuffer(buffer);
    public static void AddDisposeIndexBuffer(IntPtr device, IntPtr buffer) => DisposeBuffer(buffer);

    static void DisposeBuffer(IntPtr buffer)
    {
        var b = Free<GpuBuffer>(buffer);
        if (b != null && VulkanDevice.Current != null) VulkanDevice.Current.DestroyBuffer(b);
    }

    public static void SetVertexBufferData(IntPtr device, IntPtr buffer, int offset, IntPtr data, int elementCount, int elementSize,
        int vertexStride, SetDataOptions options)
    {
        if (elementSize == vertexStride || elementCount <= 1)
        {
            Device(device).WriteBuffer(Buffer(buffer), offset, data, elementCount * elementSize, options);
            return;
        }
        // Elements narrower than the stride: write each into its slot, leaving the rest of the vertex as it was.
        var b = Buffer(buffer);
        int span = (elementCount - 1) * vertexStride + elementSize;
        var scratch = new byte[span];
        fixed (byte* s = scratch)
        {
            Device(device).ReadBuffer(b, offset, (IntPtr) s, span);
            for (int i = 0; i < elementCount; i++)
                System.Buffer.MemoryCopy((byte*) data + i * elementSize, s + i * vertexStride, elementSize, elementSize);
            Device(device).WriteBuffer(b, offset, (IntPtr) s, span, options);
        }
    }

    public static void GetVertexBufferData(IntPtr device, IntPtr buffer, int offset, IntPtr data, int elementCount, int elementSize, int vertexStride)
    {
        if (elementSize == vertexStride || elementCount <= 1)
        {
            Device(device).ReadBuffer(Buffer(buffer), offset, data, elementCount * elementSize);
            return;
        }
        int span = (elementCount - 1) * vertexStride + elementSize;
        var scratch = new byte[span];
        fixed (byte* s = scratch)
        {
            Device(device).ReadBuffer(Buffer(buffer), offset, (IntPtr) s, span);
            for (int i = 0; i < elementCount; i++)
                System.Buffer.MemoryCopy(s + i * vertexStride, (byte*) data + i * elementSize, elementSize, elementSize);
        }
    }

    public static void SetIndexBufferData(IntPtr device, IntPtr buffer, int offset, IntPtr data, int length, SetDataOptions options) =>
        Device(device).WriteBuffer(Buffer(buffer), offset, data, length, options);

    public static void GetIndexBufferData(IntPtr device, IntPtr buffer, int offset, IntPtr data, int length) =>
        Device(device).ReadBuffer(Buffer(buffer), offset, data, length);

    #endregion

    #region Queries

    public static IntPtr CreateQuery(IntPtr device) => Wrap(Device(device).CreateQuery());

    public static void AddDisposeQuery(IntPtr device, IntPtr query)
    {
        var q = Free<GpuQuery>(query);
        if (q != null && VulkanDevice.Current != null) VulkanDevice.Current.DestroyQuery(q);
    }

    public static void QueryBegin(IntPtr device, IntPtr query) => Device(device).BeginQuery(Unwrap<GpuQuery>(query));
    public static void QueryEnd(IntPtr device, IntPtr query) => Device(device).EndQuery(Unwrap<GpuQuery>(query));
    public static byte QueryComplete(IntPtr device, IntPtr query) => Device(device).QueryComplete(Unwrap<GpuQuery>(query)) ? (byte) 1 : (byte) 0;

    public static int QueryPixelCount(IntPtr device, IntPtr query) =>
        (int) Math.Min(Device(device).QueryPixelCount(Unwrap<GpuQuery>(query)), int.MaxValue);

    #endregion

    #region Features

    /// <summary>The window's surface is another one now, as when a phone gives a game back from the background.</summary>
    public static void LoseSurface() => VulkanDevice.Current?.LoseSurface();

    /// <summary>A wait for the GPU is letting the window's messages through: nothing may be drawn from them.</summary>
    public static bool AnsweringWindow => VulkanDevice.AnsweringWindow;

    public static byte SupportsDXT1(IntPtr device) => 1;
    public static byte SupportsS3TC(IntPtr device) => 1;
    public static byte SupportsBC7(IntPtr device) => 1;
    public static byte SupportsHardwareInstancing(IntPtr device) => 1;
    public static byte SupportsNoOverwrite(IntPtr device) => 1;
    public static byte SupportsSRGBRenderTargets(IntPtr device) => 1;

    public static void GetMaxTextureSlots(IntPtr device, out int textures, out int vertexTextures)
    {
        textures = VulkanDevice.TextureSlots;
        vertexTextures = VulkanDevice.VertexTextureSlots;
    }

    public static int GetMaxMultiSampleCount(IntPtr device, SurfaceFormat format, int preferred) =>
        Device(device).MaxMultiSampleCount(format, preferred);

    #endregion

    #region Debugging

    public static void SetStringMarker(IntPtr device, string text) { }
    public static void SetTextureName(IntPtr device, IntPtr texture, string text) { }

    #endregion

    #region Images

    /// <summary>
    /// Decodes a PNG, JPEG, BMP, TGA or GIF to RGBA8, scaled to <paramref name="forceW"/> × <paramref name="forceH"/> when
    /// given. Fully transparent pixels become transparent black, as FNA did, so filtering does not bleed their color.
    /// Free the result with <see cref="Image_Free"/>.
    /// </summary>
    public static IntPtr ReadImageStream(Stream stream, out int width, out int height, out int len, int forceW = -1, int forceH = -1, bool zoom = false)
    {
        byte[] bytes;
        if (stream is MemoryStream ms && ms.TryGetBuffer(out var segment))
        {
            bytes = segment.Array;
            if (segment.Offset != 0 || segment.Count != bytes.Length) bytes = segment.AsSpan((int) ms.Position).ToArray();
        }
        else
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            bytes = copy.ToArray();
        }

        var image = Stb.LoadFromMemory(bytes, 4);
        if (image.IsNull())
        {
            Stb.TryGetFailureReason(out var reason);
            throw new InvalidOperationException("Image decode failed: " + reason);
        }
        int w = image.Width, h = image.Height;
        byte* pixels = image.Data;
        int outW = w, outH = h;
        IntPtr result;
        if (forceW > 0 && forceH > 0 && (forceW != w || forceH != h))
        {
            // Scale to fit (or fill, with zoom) the requested size, keeping the aspect ratio.
            float scale = zoom ? Math.Max(forceW / (float) w, forceH / (float) h) : Math.Min(forceW / (float) w, forceH / (float) h);
            outW = Math.Max(1, (int) (w * scale));
            outH = Math.Max(1, (int) (h * scale));
            result = Marshal.AllocHGlobal(outW * outH * 4);
            var dst = (uint*) result;
            var src = (uint*) pixels;
            for (int y = 0; y < outH; y++)
            {
                int sy = Math.Min(h - 1, (int) ((y + 0.5f) / scale));
                for (int x = 0; x < outW; x++)
                    dst[y * outW + x] = src[sy * w + Math.Min(w - 1, (int) ((x + 0.5f) / scale))];
            }
        }
        else
        {
            result = Marshal.AllocHGlobal(w * h * 4);
            System.Buffer.MemoryCopy(pixels, (void*) result, (long) w * h * 4, (long) w * h * 4);
        }
        image.Dispose();

        var rgba = (uint*) result;
        int count = outW * outH;
        for (int i = 0; i < count; i++)
            if ((rgba[i] & 0xFF000000) == 0) rgba[i] = 0;

        width = outW;
        height = outH;
        len = count * 4;
        return result;
    }

    public static void Image_Free(IntPtr mem) => Marshal.FreeHGlobal(mem);

    public static void WritePNGStream(Stream stream, int srcW, int srcH, int dstW, int dstH, IntPtr data) =>
        WriteImage(stream, srcW, srcH, dstW, dstH, data, -1);

    public static void WriteJPGStream(Stream stream, int srcW, int srcH, int dstW, int dstH, IntPtr data, int quality) =>
        WriteImage(stream, srcW, srcH, dstW, dstH, data, quality);

    static void WriteImage(Stream stream, int srcW, int srcH, int dstW, int dstH, IntPtr data, int quality)
    {
        var pixels = new byte[dstW * dstH * 4];
        var src = (uint*) data;
        fixed (byte* p = pixels)
        {
            var dst = (uint*) p;
            for (int y = 0; y < dstH; y++)
                for (int x = 0; x < dstW; x++)
                    dst[y * dstW + x] = src[Math.Min(srcH - 1, y * srcH / dstH) * srcW + Math.Min(srcW - 1, x * srcW / dstW)];
        }
        // stb writes files: go through a temporary one.
        var path = Path.Combine(Path.GetTempPath(), "codex-image-" + Guid.NewGuid().ToString("N"));
        try
        {
            bool ok = quality < 0 ? Stb.WritePng(path, dstW, dstH, 4, pixels, dstW * 4) : Stb.WriteJpg(path, dstW, dstH, 4, pixels, quality);
            if (!ok) throw new IOException("Image encode failed.");
            using var file = File.OpenRead(path);
            file.CopyTo(stream);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    #endregion
}
