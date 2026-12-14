using System;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using CodexEngine.Framework.Vulkan;

namespace Microsoft.Xna.Framework.Graphics;

/// <summary>
/// A buffer shaders read and write as a <c>StructuredBuffer</c> / <c>RWStructuredBuffer</c>: light lists, cluster
/// grids, GPU-built data. Bind it with <see cref="GraphicsExtensions.SetStorageBuffer(GraphicsDevice, int, StorageBuffer)"/>.
/// One made <see cref="Indirect"/> also holds the parameters of indirect draws
/// (<see cref="GraphicsDevice.DrawIndexedInstancedIndirect"/>), which a compute pass may write.
/// </summary>
public sealed class StorageBuffer : GraphicsResource
{
    internal GpuBuffer buffer;
    public int SizeInBytes { get; }
    public bool Dynamic { get; }
    /// <summary>Whether indirect draws read their parameters (and counts) from it.</summary>
    public bool Indirect { get; }

    /// <param name="dynamic">Written by the CPU every frame (host-visible); otherwise filled once or by the GPU.</param>
    public StorageBuffer(GraphicsDevice graphicsDevice, int sizeInBytes, bool dynamic) : this(graphicsDevice, sizeInBytes, dynamic, false) { }

    /// <param name="dynamic">Written by the CPU every frame (host-visible); otherwise filled once or by the GPU.</param>
    /// <param name="indirect">Also usable as the parameters of indirect draws.</param>
    public StorageBuffer(GraphicsDevice graphicsDevice, int sizeInBytes, bool dynamic, bool indirect)
    {
        GraphicsDevice = graphicsDevice ?? throw new ArgumentNullException(nameof(graphicsDevice));
        SizeInBytes = Math.Max(16, sizeInBytes);
        Dynamic = dynamic;
        Indirect = indirect;
        var usage = VkBufferUsageFlags.StorageBufferBit | (indirect ? VkBufferUsageFlags.IndirectBufferBit : 0);
        buffer = Gpu.Device(graphicsDevice.GLDevice).CreateBuffer(dynamic, SizeInBytes, usage);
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

    /// <summary>
    /// Binds a vertex buffer's memory as a storage buffer at <paramref name="binding"/>: a compute pass reads the
    /// instances the CPU wrote (a <see cref="DynamicVertexBuffer"/>) or writes instances that draws then take as a vertex
    /// stream. Every vertex buffer is made with storage use.
    /// </summary>
    public static void SetStorageBuffer(this GraphicsDevice device, int binding, VertexBuffer buffer) =>
        Gpu.Device(device.GLDevice).SetStorageBuffer(binding, buffer == null ? null : Gpu.Buffer(buffer.buffer));

    /// <summary>Whether <see cref="GraphicsDevice.DrawIndexedInstancedIndirectCount"/> is available (drawIndirectCount).</summary>
    public static bool SupportsIndirectCount(this GraphicsDevice device) => Gpu.Device(device.GLDevice).drawIndirectCount;

    /// <summary>
    /// Applies a compute pass (its parameters, textures and storage buffers) and runs it over a grid of workgroups. The pass's own
    /// technique becomes the effect's current one first, so an effect of several compute techniques dispatches any of them, and the
    /// textures it sets are handed to the device's slots as a draw hands them.
    /// </summary>
    public static void Dispatch(this EffectPass pass, int groupsX, int groupsY = 1, int groupsZ = 1)
    {
        var effect = pass.Effect;
        if (effect.CurrentTechnique.TechniquePointer != pass.TechniquePointer)
        {
            var techniques = effect.Techniques;
            for (int i = 0; i < techniques.Count; i++)
                if (techniques[i].TechniquePointer == pass.TechniquePointer) { effect.CurrentTechnique = techniques[i]; break; }
        }
        pass.Apply();
        // The textures the pass set reach the device only through its sampler slots, as before a draw.
        effect.GraphicsDevice.ApplySamplers();
        Gpu.Device(effect.GraphicsDevice.GLDevice).Dispatch(groupsX, groupsY, groupsZ);
    }

    /// <summary>The name of the GPU drawing.</summary>
    public static string AdapterName(this GraphicsDevice device) => Gpu.Device(device.GLDevice).AdapterName;
}
