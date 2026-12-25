using System;
using Brutal.VulkanApi;

namespace CodexEngine.Framework.Vulkan;

/// <summary>
/// Descriptor sets for a driver that cannot push them: each draw that changes a resource takes a new set out of the frame's pools, which are emptied
/// when the GPU is done with the frame.
/// </summary>
sealed unsafe partial class VulkanDevice
{
    const int SetsInPool = 1024, TexturesInPool = 8 * SetsInPool, BuffersInPool = 2 * SetsInPool;

    /// <summary>What is left in a pool is counted here, so that a full one is left before the driver refuses.</summary>
    sealed class SetPool
    {
        public VkDescriptorPool Pool;
        public int Sets, Textures, Buffers;
    }

    SetPool NewSetPool()
    {
        var sizes = stackalloc VkDescriptorPoolSize[]
        {
            new() { Type = VkDescriptorType.UniformBuffer, DescriptorCount = BuffersInPool },
            new() { Type = VkDescriptorType.StorageBuffer, DescriptorCount = BuffersInPool },
            new() { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = TexturesInPool },
            new() { Type = VkDescriptorType.SampledImage, DescriptorCount = TexturesInPool },
            new() { Type = VkDescriptorType.StorageImage, DescriptorCount = TexturesInPool },
        };
        return new SetPool { Pool = device.CreateDescriptorPool(new VkDescriptorPoolCreateInfo { MaxSets = SetsInPool, PoolSizeCount = 5, PoolSizes = sizes }, null) };
    }

    void ResetSetPools(Frame f)
    {
        // (those after the current one have not been touched since the last time)
        for (int i = 0; i < f.SetPools.Count && i <= f.SetPoolAt; i++)
        {
            var pool = f.SetPools[i];
            device.ResetDescriptorPool(pool.Pool, default);
            pool.Sets = pool.Textures = pool.Buffers = 0;
        }
        f.SetPoolAt = 0;
    }

    void BindNewSet(CommandBuffer cmd, VkPipelineBindPoint point, EffectProgram p, ReadOnlySpan<VkWriteDescriptorSet> writes)
    {
        // The layout takes its places whether or not they are written.
        int textures = 0, buffers = 0;
        foreach (ref readonly var r in p.Resources.AsSpan())
            if (r.Kind is EffectProgram.ResourceKind.UniformBuffer or EffectProgram.ResourceKind.StorageBuffer) buffers++;
            else textures++;
        var f = frame;
        SetPool pool = null;
        for (; pool == null; f.SetPoolAt++)
        {
            if (f.SetPoolAt == f.SetPools.Count) f.SetPools.Add(NewSetPool());
            pool = f.SetPools[f.SetPoolAt];
            if (pool.Sets < SetsInPool && pool.Textures + textures <= TexturesInPool && pool.Buffers + buffers <= BuffersInPool) break;
            pool = null;
        }
        pool.Sets++;
        pool.Textures += textures;
        pool.Buffers += buffers;

        var layout = p.SetLayout;
        VkDescriptorSet set;
        device.AllocateDescriptorSets(new VkDescriptorSetAllocateInfo { DescriptorPool = pool.Pool, DescriptorSetCount = 1, SetLayouts = &layout }, new Span<VkDescriptorSet>(&set, 1));
        var own = stackalloc VkWriteDescriptorSet[writes.Length];
        for (int i = 0; i < writes.Length; i++)
        {
            own[i] = writes[i];
            own[i].DstSet = set;
        }
        device.UpdateDescriptorSets(new ReadOnlySpan<VkWriteDescriptorSet>(own, writes.Length), default);
        cmd.BindDescriptorSets(point, p.Layout, 0, new ReadOnlySpan<VkDescriptorSet>(&set, 1), default);
    }
}
