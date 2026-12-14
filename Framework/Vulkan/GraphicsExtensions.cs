using System;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using CodexEngine.Framework.Vulkan;

namespace Microsoft.Xna.Framework.Graphics;

/// <summary>
/// A buffer shaders read and write as a <c>StructuredBuffer</c> / <c>RWStructuredBuffer</c>: light lists, cluster
/// grids, GPU-built data. Bind it with <see cref="GraphicsExtensions.SetStorageBuffer"/>.
/// </summary>
public sealed class StorageBuffer : GraphicsResource
{
    internal GpuBuffer buffer;
    public int SizeInBytes { get; }
    public bool Dynamic { get; }

    /// <param name="dynamic">Written by the CPU every frame (host-visible); otherwise filled once or by the GPU.</param>
    public StorageBuffer(GraphicsDevice graphicsDevice, int sizeInBytes, bool dynamic)
    {
        GraphicsDevice = graphicsDevice ?? throw new ArgumentNullException(nameof(graphicsDevice));
        SizeInBytes = Math.Max(16, sizeInBytes);
        Dynamic = dynamic;
        buffer = Gpu.Device(graphicsDevice.GLDevice).CreateBuffer(dynamic, SizeInBytes, VkBufferUsageFlags.StorageBufferBit);
    }

    /// <summary>Writes <paramref name="count"/> elements at element <paramref name="start"/>; a busy buffer gets a fresh copy first.</summary>
    public unsafe void SetData<T>(ReadOnlySpan<T> data, int start = 0) where T : unmanaged
    {
        int size = sizeof(T);
        if ((start + data.Length) * size > SizeInBytes) throw new ArgumentOutOfRangeException(nameof(data));
        fixed (T* p = data)
            Gpu.Device(GraphicsDevice.GLDevice).WriteBuffer(buffer, start * size, (IntPtr) p, data.Length * size,
                start == 0 ? SetDataOptions.Discard : SetDataOptions.None);
    }

    public unsafe void GetData<T>(Span<T> data, int start = 0) where T : unmanaged
    {
        int size = sizeof(T);
        fixed (T* p = data)
            Gpu.Device(GraphicsDevice.GLDevice).ReadBuffer(buffer, start * size, (IntPtr) p, data.Length * size);
    }

    protected override void Dispose(bool disposing)
    {
        if (!IsDisposed && buffer != null)
        {
            VulkanDevice.Current?.DestroyBuffer(buffer);
            buffer = null;
        }
        base.Dispose(disposing);
    }
}

/// <summary>Engine extensions to <see cref="GraphicsDevice"/> past what XNA had: storage buffers and compute.</summary>
public static class GraphicsExtensions
{
    /// <summary>Binds a storage buffer at <paramref name="binding"/> (<c>[[vk::binding(n, 0)]]</c>) for the draws and dispatches that follow.</summary>
    public static void SetStorageBuffer(this GraphicsDevice device, int binding, StorageBuffer buffer) =>
        Gpu.Device(device.GLDevice).SetStorageBuffer(binding, buffer?.buffer);

    /// <summary>Applies a compute pass (its parameters, textures and storage buffers) and runs it over a grid of workgroups.</summary>
    public static void Dispatch(this EffectPass pass, int groupsX, int groupsY = 1, int groupsZ = 1)
    {
        pass.Apply();
        Gpu.Device(pass.Effect.GraphicsDevice.GLDevice).Dispatch(groupsX, groupsY, groupsZ);
    }

    /// <summary>The name of the GPU drawing.</summary>
    public static string AdapterName(this GraphicsDevice device) => Gpu.Device(device.GLDevice).AdapterName;
}
