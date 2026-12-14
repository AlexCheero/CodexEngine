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
        var pipeline = ComputePipeline(p, programPassVertex);
        // What drew before may still read what this dispatch writes (a second view's light lists).
        FullBarrier(cmd);
        cmd.BindPipeline(VkPipelineBindPoint.Compute, pipeline);
        PushDescriptors(cmd, VkPipelineBindPoint.Compute);
        // The next draw binds its own graphics pipeline and pushes its descriptors again.
        descriptorsDirty = true;
        cmd.Dispatch(Math.Max(1, x), Math.Max(1, y), Math.Max(1, z));
        FullBarrier(cmd);
    }

    /// <summary>
    /// The compute pipeline of a program's compute shader, built on first need. It depends on nothing but the shader, so
    /// <see cref="WarmPipelines"/> builds every one when the program loads.
    /// </summary>
    VkPipeline ComputePipeline(EffectProgram p, int shader)
    {
        if (computePipelines.TryGetValue((p.Id, shader), out var pipeline)) return pipeline;
        ref var cs = ref p.Shaders[shader];
        fixed (byte* name = cs.Entry)
        {
            var info = new VkComputePipelineCreateInfo
            {
                Stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.ComputeBit, Module = cs.Module, Name = name },
                Layout = p.Layout,
            };
            VkPipeline created;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var result = device.CreateComputePipelines(pipelineCache, new ReadOnlySpan<VkComputePipelineCreateInfo>(&info, 1), null,
                new ReadOnlySpan<VkPipeline>(&created, 1));
            if (result != VkResult.Success) throw new InvalidOperationException("Compute pipeline creation failed: " + result);
            pipeline = created;
            PipelineCreated(started);
        }
        computePipelines.Add((p.Id, shader), pipeline);
        return pipeline;
    }
}
