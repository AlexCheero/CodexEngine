using System;
using System.Collections.Generic;
using Brutal.VulkanApi;

namespace CodexEngine.Framework.Vulkan;

/// <summary>Compute dispatches and storage buffers, for Forward+ light culling and other GPU-side passes.</summary>
internal sealed unsafe partial class VulkanDevice
{
    readonly Dictionary<(int Program, int Shader), VkPipeline> computePipelines = new();

    /// <summary>Binds <paramref name="buffer"/> (or nothing) at a storage binding of the programs that follow.</summary>
    public void SetStorageBuffer(int binding, GpuBuffer buffer)
    {
        if (buffer == null) storage.Remove(binding);
        else storage[binding] = buffer;
        descriptorsDirty = true;
    }

    /// <summary>
    /// Runs the compute pass last applied (<see cref="ApplyEffect"/>) over a grid of workgroups, outside any render pass,
    /// and makes its writes visible to everything after it.
    /// </summary>
    public void Dispatch(int x, int y, int z)
    {
        var p = program;
        if (p == null || programPassVertex < 0 || p.Shaders[programPassVertex].Stage != VkShaderStageFlags.ComputeBit)
            throw new InvalidOperationException("Dispatch needs a compute pass applied first.");
        EndRendering();
        var cmd = frame.Main;
        if (!computePipelines.TryGetValue((p.Id, programPassVertex), out var pipeline))
        {
            ref var cs = ref p.Shaders[programPassVertex];
            fixed (byte* name = cs.Entry)
            {
                var info = new VkComputePipelineCreateInfo
                {
                    Stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.ComputeBit, Module = cs.Module, Name = name },
                    Layout = p.Layout,
                };
                VkPipeline created;
                var result = device.CreateComputePipelines(VkPipelineCache.NullHandle, new ReadOnlySpan<VkComputePipelineCreateInfo>(&info, 1), null,
                    new ReadOnlySpan<VkPipeline>(&created, 1));
                if (result != VkResult.Success) throw new InvalidOperationException("Compute pipeline creation failed: " + result);
                pipeline = created;
            }
            computePipelines.Add((p.Id, programPassVertex), pipeline);
        }
        // What drew before may still read what this dispatch writes (a second view's light lists).
        FullBarrier(cmd);
        cmd.BindPipeline(VkPipelineBindPoint.Compute, pipeline);
        PushDescriptors(cmd, VkPipelineBindPoint.Compute);
        // The next draw binds its own graphics pipeline and pushes its descriptors again.
        descriptorsDirty = true;
        cmd.Dispatch(Math.Max(1, x), Math.Max(1, y), Math.Max(1, z));
        FullBarrier(cmd);
    }
}
