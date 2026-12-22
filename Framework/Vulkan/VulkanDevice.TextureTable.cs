using System;
using System.Collections.Generic;
using Brutal;
using Brutal.VulkanApi;

namespace CodexEngine.Framework.Vulkan;

/// <summary>
/// The texture table: one descriptor set of 2D textures every program may read by number (<c>[[vk::binding(0, 1)]]
/// Sampler2D Table[]</c>, descriptor set 1), so draws with different textures need no binding between them and may go in
/// one indirect call. It stays bound; a texture takes a place once and keeps it until it is destroyed.
/// </summary>
internal sealed unsafe partial class VulkanDevice
{
    /// <summary>The places in the table (the shaders' array has no size of its own).</summary>
    public const int TableSize = 4096;

    /// <summary>Whether shaders may index the table by draw: descriptor indexing, the draw's number in the vertex shader,
    /// several indirect draws a call, each with its own first instance.</summary>
    internal readonly bool textureTable;
    internal VkDescriptorSetLayout tableLayout;
    VkDescriptorPool tablePool;
    VkDescriptorSet tableSet;
    int tableUsed;
    // Places of destroyed textures, free once the GPU has finished the commands recorded by then.
    readonly Queue<(int Place, long Serial)> tableFreed = new();
    /// <summary>The program whose layout the table was last bound with on the graphics bind point (null: bind it again).</summary>
    EffectProgram tableProgram;

    void CreateTextureTable()
    {
        if (!textureTable) return;
        var binding = new VkDescriptorSetLayoutBinding
        {
            Binding = 0,
            DescriptorType = VkDescriptorType.CombinedImageSampler,
            DescriptorCount = TableSize,
            StageFlags = VkShaderStageFlags.AllGraphics,
        };
        // Places nothing has taken stay unwritten; new ones are written while earlier frames still read others.
        var flags = VkDescriptorBindingFlags.PartiallyBoundBit | VkDescriptorBindingFlags.UpdateAfterBindBit | VkDescriptorBindingFlags.UpdateUnusedWhilePendingBit;
        var bindingFlags = new VkDescriptorSetLayoutBindingFlagsCreateInfo { BindingCount = 1, BindingFlags = &flags };
        tableLayout = device.CreateDescriptorSetLayout(new VkDescriptorSetLayoutCreateInfo
        {
            Next = &bindingFlags,
            Flags = VkDescriptorSetLayoutCreateFlags.UpdateAfterBindPoolBit,
            BindingCount = 1,
            Bindings = &binding,
        }, null);
        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = TableSize };
        tablePool = device.CreateDescriptorPool(new VkDescriptorPoolCreateInfo
        {
            Flags = VkDescriptorPoolCreateFlags.UpdateAfterBindBit,
            MaxSets = 1,
            PoolSizeCount = 1,
            PoolSizes = &size,
        }, null);
        var layout = tableLayout;
        VkDescriptorSet set;
        device.AllocateDescriptorSets(new VkDescriptorSetAllocateInfo { DescriptorPool = tablePool, DescriptorSetCount = 1, SetLayouts = &layout },
            new ReadOnlySpan<VkDescriptorSet>(&set, 1));
        tableSet = set;
    }

    /// <summary>The texture's place in the table, taken at the first call with the sampler given then.</summary>
    internal int AddToTable(GpuTexture texture, ref Gpu.SamplerState sampler)
    {
        if (!textureTable) throw new NotSupportedException("This device has no texture table.");
        if (texture.Type != GpuTexture.Kind.Texture2D || texture.IsRenderTarget)
            throw new ArgumentException("The texture table holds 2D textures that are not render targets.");
        lock (sync)
        {
            if (texture.TablePlace >= 0) return texture.TablePlace;
            int place;
            if (tableFreed.Count > 0 && tableFreed.Peek().Serial <= completedSerial) place = tableFreed.Dequeue().Place;
            else if (tableUsed < TableSize) place = tableUsed++;
            else throw new InvalidOperationException($"The texture table is full ({TableSize} textures).");
            var image = new VkDescriptorImageInfo { ImageView = texture.View, Sampler = GetSampler(ref sampler), ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
            var write = new VkWriteDescriptorSet
            {
                DstSet = tableSet,
                DstBinding = 0,
                DstArrayElement = place,
                DescriptorCount = 1,
                DescriptorType = VkDescriptorType.CombinedImageSampler,
                ImageInfo = &image,
            };
            device.UpdateDescriptorSets(new ReadOnlySpan<VkWriteDescriptorSet>(&write, 1), default);
            return texture.TablePlace = place;
        }
    }

    /// <summary>A destroyed texture gives its place back.</summary>
    void LeaveTable(GpuTexture texture)
    {
        if (texture.TablePlace < 0) return;
        tableFreed.Enqueue((texture.TablePlace, recordingSerial));
        texture.TablePlace = -1;
    }

    /// <summary>Binds the table for a draw with the current program, after its own descriptors were pushed.</summary>
    void BindTextureTable(CommandBuffer cmd)
    {
        if (!program.UsesTextureTable || tableProgram == program || !textureTable) return;
        var set = tableSet;
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, program.Layout, 1, new ReadOnlySpan<VkDescriptorSet>(&set, 1), default);
        tableProgram = program;
    }

    void DestroyTextureTable()
    {
        if (!textureTable) return;
        device.DestroyDescriptorPool(tablePool, null);
        device.DestroyDescriptorSetLayout(tableLayout, null);
    }
}
