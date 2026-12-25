using System;
using System.Collections.Generic;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Vma;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Framework.Vulkan;

/// <summary>A slice of the frame's host-visible ring: uniforms, staging, transient vertices.</summary>
internal unsafe struct UniformSlice
{
    public VkBuffer Buffer;
    public long Offset;
    public int Size;
    public IntPtr Pointer;
}

internal sealed unsafe class RingChunk
{
    public VkBuffer Buffer;
    public VmaAllocation Allocation;
    public byte* Mapped;
    public long Size, Used;
}

/// <summary>
/// A vertex, index or storage buffer. Static buffers live in device memory and are written through staging copies;
/// dynamic ones are host-visible and written in place, with a fresh version when the GPU may still read the current
/// one (<see cref="SetDataOptions.Discard"/>, or a plain write while in flight).
/// </summary>
internal sealed unsafe class GpuBuffer
{
    public readonly bool Dynamic;
    public readonly int Size;
    public readonly VkBufferUsageFlags Usage;
    public VkBuffer Buffer;
    public VmaAllocation Allocation;
    public byte* Mapped;
    /// <summary>The serial of the last commands that read this version.</summary>
    public long LastUsed;
    /// <summary>The serial of the last commands with a compute pass that had it bound, and so may have written it.</summary>
    public long LastDispatched;
    // Dynamic versions the GPU has finished with, reused before a new one is made.
    public readonly List<(VkBuffer Buffer, VmaAllocation Allocation, IntPtr Mapped, long LastUsed)> Spare = [];

    public GpuBuffer(bool dynamic, int size, VkBufferUsageFlags usage)
    {
        Dynamic = dynamic; Size = Math.Max(size, 4); Usage = usage;
    }
}

/// <summary>An image the game samples: a texture, a render target's texture, or the backbuffer.</summary>
internal sealed class GpuTexture
{
    public enum Kind { Texture2D, Texture3D, Cube }

    readonly VulkanDevice owner;
    public readonly Kind Type;
    public readonly SurfaceFormat SurfaceFormat;
    public readonly VkFormat Format;
    public readonly int Width, Height, Depth, Levels, Layers;
    public readonly bool IsRenderTarget;
    /// <summary>Given in blocks, kept as RGBA8: the GPU has no such format.</summary>
    public readonly bool Decoded;
    public VkImage Image;
    public VmaAllocation Allocation;
    public VkImageView View;
    /// <summary>Per layer (cube face), level 0, for drawing into.</summary>
    public VkImageView[] TargetViews;
    public VkImageLayout[] Layouts;
    public long LastUsed;
    /// <summary>Its place in the texture table (VulkanDevice.TextureTable), -1 for none.</summary>
    public int TablePlace = -1;

    public GpuTexture(VulkanDevice owner, Kind type, SurfaceFormat format, int width, int height, int depth, int levels, bool renderTarget)
    {
        this.owner = owner;
        Type = type;
        SurfaceFormat = format;
        Decoded = owner.decodesBlocks && Formats.IsCompressed(format);
        Format = Decoded ? Formats.Unpacked(format) : Formats.Surface(format);
        Width = Math.Max(1, width); Height = Math.Max(1, height); Depth = Math.Max(1, depth);
        Levels = Math.Max(1, levels);
        Layers = type == Kind.Cube ? 6 : 1;
        IsRenderTarget = renderTarget;
        Create();
    }

    public VkImageAspectFlags Aspect => VkImageAspectFlags.ColorBit;

    void Create()
    {
        var usage = VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.TransferSrcBit;
        if (IsRenderTarget) usage |= VkImageUsageFlags.ColorAttachmentBit;
        (Image, Allocation) = owner.CreateImage(new VkImageCreateInfo
        {
            Flags = Type == Kind.Cube ? VkImageCreateFlags.CubeCompatibleBit : VkImageCreateFlags.None,
            ImageType = Type == Kind.Texture3D ? VkImageType._3D : VkImageType._2D,
            Format = Format,
            Extent = new VkExtent3D { Width = Width, Height = Height, Depth = Depth },
            MipLevels = Levels,
            ArrayLayers = Layers,
            Samples = VkSampleCountFlags._1Bit,
            Tiling = VkImageTiling.Optimal,
            Usage = usage,
            SharingMode = VkSharingMode.Exclusive,
            InitialLayout = VkImageLayout.Undefined,
        });
        View = owner.CreateView(Image, Type switch { Kind.Texture3D => VkImageViewType._3D, Kind.Cube => VkImageViewType.Cube, _ => VkImageViewType._2D },
            Format, VkImageAspectFlags.ColorBit, 0, Levels, 0, Layers, Formats.Swizzle(SurfaceFormat));
        if (IsRenderTarget)
        {
            TargetViews = new VkImageView[Layers];
            for (int i = 0; i < Layers; i++)
                TargetViews[i] = owner.CreateView(Image, VkImageViewType._2D, Format, VkImageAspectFlags.ColorBit, 0, 1, i, 1, default);
        }
        Layouts = new VkImageLayout[Levels * Layers];
        // Every image rests ready for sampling; uploads and drawing move it away and back.
        owner.InitialTransition(this);
    }

    /// <summary>Moves the given subresources to <paramref name="to"/> on <paramref name="cmd"/>.</summary>
    public void Transition(CommandBuffer cmd, int baseLevel, int levels, int baseLayer, int layers, VkImageLayout to)
    {
        // Destroyed (a target disposed while still bound): nothing left to move.
        if (Image.IsNull()) return;
        var first = Layouts[baseLevel * Layers + baseLayer];
        bool uniform = true;
        for (int level = baseLevel; level < baseLevel + levels && uniform; level++)
            for (int layer = baseLayer; layer < baseLayer + layers; layer++)
                if (Layouts[level * Layers + layer] != first) { uniform = false; break; }
        if (uniform)
        {
            if (first == to) return;
            VulkanDevice.ImageBarrier(cmd, Image, Aspect, baseLevel, levels, baseLayer, layers, first, to);
        }
        else
        {
            for (int level = baseLevel; level < baseLevel + levels; level++)
                for (int layer = baseLayer; layer < baseLayer + layers; layer++)
                {
                    var from = Layouts[level * Layers + layer];
                    if (from != to) VulkanDevice.ImageBarrier(cmd, Image, Aspect, level, 1, layer, 1, from, to);
                }
        }
        for (int level = baseLevel; level < baseLevel + levels; level++)
            for (int layer = baseLayer; layer < baseLayer + layers; layer++)
                Layouts[level * Layers + layer] = to;
    }

    public void TransitionAll(CommandBuffer cmd, VkImageLayout to) => Transition(cmd, 0, Levels, 0, Layers, to);

    /// <summary>Swaps in a fresh image, keeping the old one until the GPU has finished with it.</summary>
    public (VkImage Image, VmaAllocation Allocation, VkImageView View, VkImageView[] Views, VkImageLayout[] Layouts) Rename()
    {
        var old = (Image, Allocation, View, TargetViews, Layouts);
        Create();
        owner.Defer(new VulkanDevice.Garbage { Image = old.Image, Allocation = old.Allocation, View = old.View, Views = old.TargetViews });
        return old;
    }

    public void Destroy()
    {
        owner.Defer(new VulkanDevice.Garbage { Image = Image, Allocation = Allocation, View = View, Views = TargetViews });
        Image = default; View = default; TargetViews = null;
    }
}

/// <summary>A multisampled color buffer or a depth-stencil buffer: drawn into, never sampled.</summary>
internal sealed class GpuRenderbuffer
{
    readonly VulkanDevice owner;
    public readonly int Width, Height, Samples;
    public readonly VkFormat Format;
    public readonly bool IsDepth;
    public readonly VkImage Image;
    public readonly VmaAllocation Allocation;
    public readonly VkImageView View;
    public readonly VkImageLayout RestingLayout;

    public GpuRenderbuffer(VulkanDevice owner, int width, int height, VkFormat format, int samples, bool depth)
    {
        this.owner = owner;
        Width = width; Height = height; Format = format; Samples = Math.Max(1, samples); IsDepth = depth;
        var aspect = Aspect;
        (Image, Allocation) = owner.CreateImage(new VkImageCreateInfo
        {
            ImageType = VkImageType._2D,
            Format = format,
            Extent = new VkExtent3D { Width = width, Height = height, Depth = 1 },
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = Formats.Samples(Samples),
            Tiling = VkImageTiling.Optimal,
            Usage = (depth ? VkImageUsageFlags.DepthStencilAttachmentBit : VkImageUsageFlags.ColorAttachmentBit) | VkImageUsageFlags.TransferSrcBit,
            SharingMode = VkSharingMode.Exclusive,
            InitialLayout = VkImageLayout.Undefined,
        });
        View = owner.CreateView(Image, VkImageViewType._2D, format, aspect, 0, 1, 0, 1, default);
        RestingLayout = depth ? VkImageLayout.DepthStencilAttachmentOptimal : VkImageLayout.ColorAttachmentOptimal;
        owner.InitialTransition(Image, aspect, RestingLayout);
    }

    public VkImageAspectFlags Aspect => IsDepth
        ? VkImageAspectFlags.DepthBit | (Formats.HasStencil(Format) ? VkImageAspectFlags.StencilBit : VkImageAspectFlags.None)
        : VkImageAspectFlags.ColorBit;

    public void Destroy() => owner.Defer(new VulkanDevice.Garbage { Image = Image, Allocation = Allocation, View = View });
}

internal sealed unsafe partial class VulkanDevice
{
    const long ChunkSize = 8L << 20;
    /// <summary>Staging a frame may hold before it is run early, so loading many textures at once stays bounded.</summary>
    const long StagingBudget = 256L << 20;
    readonly object sync = new();
    readonly List<RingChunk> freeChunks = [];
    RingChunk activeChunk;
    long stagingThisFrame;
    bool uploadsRecorded;

    // Stand-ins bound where nothing is: a black texture of each kind and zeros for vertex inputs no stream feeds.
    internal GpuTexture dummy2D, dummy3D, dummyCube;
    internal GpuBuffer zeros;

    void CreateDefaults()
    {
        lock (sync)
        {
            dummy2D = new GpuTexture(this, GpuTexture.Kind.Texture2D, SurfaceFormat.Color, 1, 1, 1, 1, false);
            dummy3D = new GpuTexture(this, GpuTexture.Kind.Texture3D, SurfaceFormat.Color, 1, 1, 1, 1, false);
            dummyCube = new GpuTexture(this, GpuTexture.Kind.Cube, SurfaceFormat.Color, 1, 1, 1, 1, false);
            uint black = 0xFF000000;
            WriteTexture(dummy2D, 0, 0, 0, 1, 1, 1, 0, 0, (IntPtr) (&black), 4);
            WriteTexture(dummy3D, 0, 0, 0, 1, 1, 1, 0, 0, (IntPtr) (&black), 4);
            for (int face = 0; face < 6; face++) WriteTexture(dummyCube, 0, 0, 0, 1, 1, 1, 0, face, (IntPtr) (&black), 4);
            zeros = CreateBuffer(false, 256, VkBufferUsageFlags.VertexBufferBit | VkBufferUsageFlags.StorageBufferBit);
            var nothing = stackalloc byte[256];
            new Span<byte>(nothing, 256).Clear();
            WriteBuffer(zeros, 0, (IntPtr) nothing, 256, SetDataOptions.None);
        }
    }

    void DestroyDefaults()
    {
        foreach (var t in new[] { dummy2D, dummy3D, dummyCube }) t?.Destroy();
        if (zeros != null) DestroyBuffer(zeros);
        foreach (var g in frame.Garbage) Destroy(g);
        frame.Garbage.Clear();
        foreach (var s in samplers.Values) device.DestroySampler(s, null);
        samplers.Clear();
    }

    #region Ring

    internal UniformSlice AllocateUniforms(int size) => Allocate(size, Math.Max(16, (int) (long) limits.MinUniformBufferOffsetAlignment));

    internal UniformSlice Allocate(long size, long align)
    {
        lock (sync)
        {
            var chunk = activeChunk;
            long offset = chunk == null ? 0 : (chunk.Used + align - 1) / align * align;
            if (chunk == null || offset + size > chunk.Size)
            {
                chunk = activeChunk = TakeChunk(Math.Max(ChunkSize, size));
                long listFrom = Microsoft.Xna.Framework.Graphics.KeptGrowth.Begin();
                frame.Chunks.Add(chunk);
                Microsoft.Xna.Framework.Graphics.KeptGrowth.EndIfAny(listFrom);
                offset = 0;
            }
            chunk.Used = offset + size;
            return new UniformSlice { Buffer = chunk.Buffer, Offset = offset, Size = (int) size, Pointer = (IntPtr) (chunk.Mapped + offset) };
        }
    }

    RingChunk TakeChunk(long size)
    {
        if (size == ChunkSize && freeChunks.Count > 0)
        {
            var reused = freeChunks[^1];
            freeChunks.RemoveAt(freeChunks.Count - 1);
            return reused;
        }
        // (kept: a ring chunk of the usual size goes back to the free list when its frame is done)
        long grownFrom = Microsoft.Xna.Framework.Graphics.KeptGrowth.Begin();
        var usage = VkBufferUsageFlags.TransferSrcBit | VkBufferUsageFlags.UniformBufferBit | VkBufferUsageFlags.VertexBufferBit
            | VkBufferUsageFlags.IndexBufferBit | VkBufferUsageFlags.StorageBufferBit;
        var (buffer, allocation, mapped) = CreateHostBuffer(size, usage);
        var chunk = new RingChunk { Buffer = buffer, Allocation = allocation, Mapped = (byte*) mapped, Size = size };
        Microsoft.Xna.Framework.Graphics.KeptGrowth.End(grownFrom);
        return chunk;
    }

    void ReleaseChunk(RingChunk chunk)
    {
        if (chunk == activeChunk) activeChunk = null;
        chunk.Used = 0;
        if (chunk.Size == ChunkSize) freeChunks.Add(chunk);
        else allocator.DestroyBuffer(chunk.Buffer, chunk.Allocation);
    }

    void DestroyRing()
    {
        foreach (var c in freeChunks) allocator.DestroyBuffer(c.Buffer, c.Allocation);
        freeChunks.Clear();
    }

    /// <summary>Staging for an upload; runs the frame's work early when a load has staged too much.</summary>
    UniformSlice Stage(IntPtr data, int length)
    {
        if (stagingThisFrame + length > StagingBudget && stagingThisFrame > 0)
        {
            Flush();
            stagingThisFrame = 0;
        }
        stagingThisFrame += length;
        var slice = Allocate(length, 16);
        Buffer.MemoryCopy((void*) data, (void*) slice.Pointer, length, length);
        uploadsRecorded = true;
        return slice;
    }

    #endregion

    #region Creation helpers

    internal (VkImage, VmaAllocation) CreateImage(in VkImageCreateInfo info)
    {
        var result = allocator.CreateImage(info, new VmaAllocationCreateInfo { Usage = VmaMemoryUsage.AutoPreferDevice },
            out var image, out var allocation, out _);
        if (result != VkResult.Success) throw new OutOfMemoryException("Vulkan image allocation failed: " + result);
        return (image, allocation);
    }

    internal VkImageView CreateView(VkImage image, VkImageViewType type, VkFormat format, VkImageAspectFlags aspect,
        int baseLevel, int levels, int baseLayer, int layers, VkComponentMapping swizzle) => device.CreateImageView(new VkImageViewCreateInfo
        {
            Image = image,
            ViewType = type,
            Format = format,
            Components = swizzle,
            SubresourceRange = new VkImageSubresourceRange
            {
                AspectMask = aspect,
                BaseMipLevel = baseLevel,
                LevelCount = levels,
                BaseArrayLayer = baseLayer,
                LayerCount = layers,
            },
        }, null);

    (VkBuffer, VmaAllocation, IntPtr) CreateHostBuffer(long size, VkBufferUsageFlags usage)
    {
        var result = allocator.CreateBuffer(
            new VkBufferCreateInfo { Size = (ByteSize64) (ulong) size, Usage = usage, SharingMode = VkSharingMode.Exclusive },
            new VmaAllocationCreateInfo
            {
                Usage = VmaMemoryUsage.Auto,
                Flags = VmaAllocationCreateFlags.HostAccessSequentialWriteBit | VmaAllocationCreateFlags.MappedBit,
            },
            out var buffer, out var allocation, out var info);
        if (result != VkResult.Success) throw new OutOfMemoryException("Vulkan buffer allocation failed: " + result);
        return (buffer, allocation, (IntPtr) info.PMappedData);
    }

    (VkBuffer, VmaAllocation) CreateDeviceBuffer(long size, VkBufferUsageFlags usage)
    {
        var result = allocator.CreateBuffer(
            new VkBufferCreateInfo { Size = (ByteSize64) (ulong) size, Usage = usage | VkBufferUsageFlags.TransferDstBit | VkBufferUsageFlags.TransferSrcBit, SharingMode = VkSharingMode.Exclusive },
            new VmaAllocationCreateInfo { Usage = VmaMemoryUsage.AutoPreferDevice },
            out var buffer, out var allocation, out _);
        if (result != VkResult.Success) throw new OutOfMemoryException("Vulkan buffer allocation failed: " + result);
        return (buffer, allocation);
    }

    internal void InitialTransition(GpuTexture texture)
    {
        lock (sync)
        {
            texture.TransitionAll(frame.Upload, VkImageLayout.ShaderReadOnlyOptimal);
            uploadsRecorded = true;
        }
    }

    internal void InitialTransition(VkImage image, VkImageAspectFlags aspect, VkImageLayout layout)
    {
        lock (sync)
        {
            ImageBarrier(frame.Upload, image, aspect, 0, 1, 0, 1, VkImageLayout.Undefined, layout);
            uploadsRecorded = true;
        }
    }

    #endregion

    #region Buffers

    public GpuBuffer CreateBuffer(bool dynamic, int size, VkBufferUsageFlags usage)
    {
        lock (sync)
        {
            var b = new GpuBuffer(dynamic, size, usage);
            if (dynamic)
            {
                var (buffer, allocation, mapped) = CreateHostBuffer(b.Size, usage);
                b.Buffer = buffer; b.Allocation = allocation; b.Mapped = (byte*) mapped;
            }
            else
            {
                (b.Buffer, b.Allocation) = CreateDeviceBuffer(b.Size, usage);
            }
            return b;
        }
    }

    public void DestroyBuffer(GpuBuffer b)
    {
        lock (sync)
        {
            Defer(new Garbage { Buffer = b.Buffer, Allocation = b.Allocation });
            foreach (var spare in b.Spare) Defer(new Garbage { Buffer = spare.Buffer, Allocation = spare.Allocation });
            b.Spare.Clear();
            b.Buffer = default;
        }
    }

    public void WriteBuffer(GpuBuffer b, int offset, IntPtr data, int length, SetDataOptions options)
    {
        if (length <= 0) return;
        lock (sync)
        {
            if (b.Dynamic)
            {
                bool busy = b.LastUsed > completedSerial;
                bool whole = offset == 0 && length >= b.Size;
                if (busy && options != SetDataOptions.NoOverwrite)
                {
                    var old = b.Mapped;
                    NewVersion(b);
                    descriptorsDirty = true;   // a pass still applied may have it bound as storage
                    if (options == SetDataOptions.None && !whole) Buffer.MemoryCopy(old, b.Mapped, b.Size, b.Size);
                }
                Buffer.MemoryCopy((void*) data, b.Mapped + offset, b.Size - offset, length);
                return;
            }

            if (b.LastDispatched == recordingSerial && (offset != 0 || length < b.Size))
            {
                // A compute pass earlier in the frame may have written the rest: what it wrote is there only within the frame's
                // work, not yet for the uploads, which run before. So the part is written between the passes, in its turn.
                var part = Stage(data, length);
                var into = new VkBufferCopy
                {
                    SrcOffset = (ByteSize64) (ulong) part.Offset,
                    DstOffset = (ByteSize64) (ulong) offset,
                    Size = (ByteSize64) (ulong) length,
                };
                EndRendering();
                FullBarrier(frame.Main);
                frame.Main.CopyBuffer(part.Buffer, b.Buffer, new ReadOnlySpan<VkBufferCopy>(&into, 1));
                FullBarrier(frame.Main);
                b.LastUsed = b.LastDispatched = recordingSerial;
                return;
            }
            if (b.LastUsed == recordingSerial)
            {
                // Read earlier in the frame being recorded: write a copy, so those reads keep the old contents.
                var (oldBuffer, oldAllocation) = (b.Buffer, b.Allocation);
                (b.Buffer, b.Allocation) = CreateDeviceBuffer(b.Size, b.Usage);
                if (offset != 0 || length < b.Size)
                {
                    var whole = new VkBufferCopy { Size = (ByteSize64) (ulong) b.Size };
                    frame.Upload.CopyBuffer(oldBuffer, b.Buffer, new ReadOnlySpan<VkBufferCopy>(&whole, 1));
                    FullBarrier(frame.Upload);
                }
                Defer(new Garbage { Buffer = oldBuffer, Allocation = oldAllocation });
                b.LastUsed = b.LastDispatched = 0;
                descriptorsDirty = true;
            }
            var staging = Stage(data, length);
            var copy = new VkBufferCopy
            {
                SrcOffset = (ByteSize64) (ulong) staging.Offset,
                DstOffset = (ByteSize64) (ulong) offset,
                Size = (ByteSize64) (ulong) length,
            };
            frame.Upload.CopyBuffer(staging.Buffer, b.Buffer, new ReadOnlySpan<VkBufferCopy>(&copy, 1));
        }
    }

    void NewVersion(GpuBuffer b)
    {
        b.Spare.Add((b.Buffer, b.Allocation, (IntPtr) b.Mapped, b.LastUsed));
        for (int i = 0; i < b.Spare.Count - 1; i++)
        {
            if (b.Spare[i].LastUsed <= completedSerial)
            {
                var free = b.Spare[i];
                b.Spare.RemoveAt(i);
                b.Buffer = free.Buffer; b.Allocation = free.Allocation; b.Mapped = (byte*) free.Mapped; b.LastUsed = 0;
                return;
            }
        }
        var (buffer, allocation, mapped) = CreateHostBuffer(b.Size, b.Usage);
        b.Buffer = buffer; b.Allocation = allocation; b.Mapped = (byte*) mapped; b.LastUsed = 0;
    }

    public void ReadBuffer(GpuBuffer b, int offset, IntPtr data, int length)
    {
        if (length <= 0) return;
        if (b.Dynamic)
        {
            if (b.LastUsed > completedSerial) Flush();
            Buffer.MemoryCopy(b.Mapped + offset, (void*) data, length, length);
            return;
        }
        EndRendering();
        var (readback, allocation, mapped) = CreateReadback(length);
        var copy = new VkBufferCopy { SrcOffset = (ByteSize64) (ulong) offset, Size = (ByteSize64) (ulong) length };
        FullBarrier(frame.Main);
        frame.Main.CopyBuffer(b.Buffer, readback, new ReadOnlySpan<VkBufferCopy>(&copy, 1));
        Flush();
        allocator.InvalidateAllocation(allocation, ByteSize.Zero, (ByteSize) length);
        Buffer.MemoryCopy((void*) mapped, (void*) data, length, length);
        allocator.DestroyBuffer(readback, allocation);
    }

    (VkBuffer, VmaAllocation, IntPtr) CreateReadback(long size)
    {
        var result = allocator.CreateBuffer(
            new VkBufferCreateInfo { Size = (ByteSize64) (ulong) size, Usage = VkBufferUsageFlags.TransferDstBit, SharingMode = VkSharingMode.Exclusive },
            new VmaAllocationCreateInfo
            {
                Usage = VmaMemoryUsage.Auto,
                Flags = VmaAllocationCreateFlags.HostAccessRandomBit | VmaAllocationCreateFlags.MappedBit,
            },
            out var buffer, out var allocation, out var info);
        if (result != VkResult.Success) throw new OutOfMemoryException("Vulkan readback allocation failed: " + result);
        return (buffer, allocation, (IntPtr) info.PMappedData);
    }

    #endregion

    #region Textures

    public GpuTexture CreateTexture(GpuTexture.Kind kind, SurfaceFormat format, int width, int height, int depth, int levels, bool renderTarget)
    {
        lock (sync) return new GpuTexture(this, kind, format, width, height, depth, levels, renderTarget);
    }

    public void DestroyTexture(GpuTexture texture)
    {
        lock (sync)
        {
            LeaveTable(texture);
            texture.Destroy();
        }
    }

    public void WriteTexture(GpuTexture t, int x, int y, int z, int w, int h, int d, int level, int layer, IntPtr data, int length)
    {
        if (length <= 0 || w <= 0 || h <= 0) return;
        if (t.Decoded)
        {
            int size = checked(w * h * Math.Max(1, d) * 4);
            var texels = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
            fixed (byte* to = texels)
            {
                BlockDecoder.Decode(t.SurfaceFormat, (byte*) data, length, w, h, Math.Max(1, d), to);
                Upload(t, x, y, z, w, h, d, level, layer, (IntPtr) to, size);
            }
            System.Buffers.ArrayPool<byte>.Shared.Return(texels);
            return;
        }
        Upload(t, x, y, z, w, h, d, level, layer, data, length);
    }

    void Upload(GpuTexture t, int x, int y, int z, int w, int h, int d, int level, int layer, IntPtr data, int length)
    {
        lock (sync)
        {
            // Render targets change layouts in the frame's work, so their uploads go there, between passes.
            bool inFrame = t.IsRenderTarget;
            if (inFrame) EndRendering();
            var cmd = inFrame ? frame.Main : frame.Upload;
            // (a texture in the texture table keeps its image, as the table's descriptor names it: the frame's earlier draws
            // see the new texels too)
            if (!inFrame && t.LastUsed == recordingSerial && t.TablePlace < 0)
            {
                // Sampled earlier in the frame being recorded: write into a copy, so those draws keep the old texels.
                var old = t.Rename();
                CopyWholeImage(cmd, old.Image, old.Layouts, t);
                t.LastUsed = 0;
                descriptorsDirty = true;   // the next draw reads the new image, its pass applied again or not
            }
            var staging = Stage(data, length);
            t.Transition(cmd, level, 1, layer, 1, VkImageLayout.TransferDstOptimal);
            var region = new VkBufferImageCopy
            {
                BufferOffset = (ByteSize64) (ulong) staging.Offset,
                ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = layer, LayerCount = 1 },
                ImageOffset = new VkOffset3D { X = x, Y = y, Z = z },
                ImageExtent = new VkExtent3D { Width = w, Height = h, Depth = Math.Max(1, d) },
            };
            cmd.CopyBufferToImage(staging.Buffer, t.Image, VkImageLayout.TransferDstOptimal, new ReadOnlySpan<VkBufferImageCopy>(&region, 1));
            t.Transition(cmd, level, 1, layer, 1, VkImageLayout.ShaderReadOnlyOptimal);
        }
    }

    void CopyWholeImage(CommandBuffer cmd, VkImage from, VkImageLayout[] fromLayouts, GpuTexture to)
    {
        // The old image rests in ShaderReadOnlyOptimal (it is not a render target).
        ImageBarrier(cmd, from, VkImageAspectFlags.ColorBit, 0, to.Levels, 0, to.Layers, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.TransferSrcOptimal);
        to.TransitionAll(cmd, VkImageLayout.TransferDstOptimal);
        var regions = stackalloc VkImageCopy[to.Levels];
        for (int level = 0; level < to.Levels; level++)
        {
            regions[level] = new VkImageCopy
            {
                SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, LayerCount = to.Layers },
                DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, LayerCount = to.Layers },
                Extent = new VkExtent3D
                {
                    Width = Math.Max(1, to.Width >> level),
                    Height = Math.Max(1, to.Height >> level),
                    Depth = Math.Max(1, to.Depth >> level),
                },
            };
        }
        cmd.CopyImage(from, VkImageLayout.TransferSrcOptimal, to.Image, VkImageLayout.TransferDstOptimal, new ReadOnlySpan<VkImageCopy>(regions, to.Levels));
        ImageBarrier(cmd, from, VkImageAspectFlags.ColorBit, 0, to.Levels, 0, to.Layers, VkImageLayout.TransferSrcOptimal, VkImageLayout.ShaderReadOnlyOptimal);
        to.TransitionAll(cmd, VkImageLayout.ShaderReadOnlyOptimal);
    }

    public void ReadTexture(GpuTexture t, int x, int y, int z, int w, int h, int d, int level, int layer, IntPtr data, int length)
    {
        if (length <= 0) return;
        if (t.Decoded) throw new NotSupportedException($"This GPU has no {t.SurfaceFormat}: the texture was unpacked when it was written, and its blocks cannot be read back.");
        EndRendering();
        var (readback, allocation, mapped) = CreateReadback(length);
        var cmd = frame.Main;
        var previous = t.Layouts[level * t.Layers + layer];
        t.Transition(cmd, level, 1, layer, 1, VkImageLayout.TransferSrcOptimal);
        var region = new VkBufferImageCopy
        {
            ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = layer, LayerCount = 1 },
            ImageOffset = new VkOffset3D { X = x, Y = y, Z = z },
            ImageExtent = new VkExtent3D { Width = w, Height = h, Depth = Math.Max(1, d) },
        };
        cmd.CopyImageToBuffer(t.Image, VkImageLayout.TransferSrcOptimal, readback, new ReadOnlySpan<VkBufferImageCopy>(&region, 1));
        t.Transition(cmd, level, 1, layer, 1, previous);
        Flush();
        allocator.InvalidateAllocation(allocation, ByteSize.Zero, (ByteSize) length);
        Buffer.MemoryCopy((void*) mapped, (void*) data, length, length);
        allocator.DestroyBuffer(readback, allocation);
    }

    public void ReadBackbuffer(int x, int y, int w, int h, IntPtr data, int length) =>
        ReadTexture(backbuffer, x, y, 0, w, h, 1, 0, 0, data, length);

    /// <summary>Fills levels 1+ of a render target from level 0 once it has been drawn.</summary>
    public void GenerateMips(GpuTexture t, int layer)
    {
        if (t.Levels <= 1) return;
        EndRendering();
        var cmd = frame.Main;
        for (int level = 1; level < t.Levels; level++)
        {
            t.Transition(cmd, level - 1, 1, layer, 1, VkImageLayout.TransferSrcOptimal);
            t.Transition(cmd, level, 1, layer, 1, VkImageLayout.TransferDstOptimal);
            var blit = new VkImageBlit
            {
                SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level - 1, BaseArrayLayer = layer, LayerCount = 1 },
                DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = layer, LayerCount = 1 },
            };
            blit.SrcOffsets[1] = new VkOffset3D { X = Math.Max(1, t.Width >> (level - 1)), Y = Math.Max(1, t.Height >> (level - 1)), Z = 1 };
            blit.DstOffsets[1] = new VkOffset3D { X = Math.Max(1, t.Width >> level), Y = Math.Max(1, t.Height >> level), Z = 1 };
            cmd.BlitImage(t.Image, VkImageLayout.TransferSrcOptimal, t.Image, VkImageLayout.TransferDstOptimal, new ReadOnlySpan<VkImageBlit>(&blit, 1), VkFilter.Linear);
        }
        t.Transition(cmd, 0, t.Levels, layer, 1, VkImageLayout.ShaderReadOnlyOptimal);
    }

    #endregion

    #region Renderbuffers

    public GpuRenderbuffer CreateColorRenderbuffer(int width, int height, SurfaceFormat format, int samples)
    {
        lock (sync) return new GpuRenderbuffer(this, width, height, Formats.Surface(format), samples, false);
    }

    public GpuRenderbuffer CreateDepthRenderbuffer(int width, int height, Microsoft.Xna.Framework.Graphics.DepthFormat format, int samples)
    {
        lock (sync) return new GpuRenderbuffer(this, width, height, ResolveDepthFormat(format), samples, true);
    }

    public void DestroyRenderbuffer(GpuRenderbuffer renderbuffer)
    {
        lock (sync) renderbuffer.Destroy();
    }

    public int MaxMultiSampleCount(SurfaceFormat format, int preferred)
    {
        var counts = limits.FramebufferColorSampleCounts & limits.FramebufferDepthSampleCounts;
        int best = 0;
        for (int c = 2; c <= 16 && c <= Math.Max(preferred, 0); c *= 2)
            if ((counts & Formats.Samples(c)) != 0) best = c;
        return best;
    }

    #endregion
}
