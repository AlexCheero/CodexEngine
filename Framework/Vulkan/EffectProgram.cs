using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Brutal.VulkanApi;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Framework.Vulkan;

/// <summary>
/// A compiled effect (.cfx from Tools/ShaderCompiler) on the device: its SPIR-V modules, the reflection the
/// <see cref="Effect"/> and the pipelines need, and one push-descriptor set layout over its resources.
/// </summary>
internal sealed unsafe class EffectProgram
{
    public enum ResourceKind : byte { CombinedSampler = 1, StorageBuffer = 2, StorageImage = 3, UniformBuffer = 4, SampledImage = 5, TextureTable = 6 }

    public struct Parameter
    {
        public string Name;
        public EffectParameterClass Class;
        public EffectParameterType Type;
        public int Rows, Columns, Elements;
        /// <summary>Offset in the uniform buffer, -1 for textures.</summary>
        public int Offset;
        /// <summary>Texture slot, -1 for uniforms.</summary>
        public int Slot;
        /// <summary>Bytes in the uniform buffer.</summary>
        public int Size;
        /// <summary>Where the <see cref="Effect"/> keeps the value, in FNA's register layout.</summary>
        public int StorageOffset, StorageSize;
    }

    public struct Resource
    {
        public string Name;
        public ResourceKind Kind;
        public int Binding;
        public byte Shape;
    }

    public struct Input
    {
        public string Semantic;
        public int Index, Location;
    }

    public struct Shader
    {
        public VkShaderStageFlags Stage;
        public byte[] Entry; // UTF-8, null-terminated
        /// <summary>The entry point's name (<see cref="Entry"/> as a string), which the pipeline recipes name shaders by.</summary>
        public string Name;
        public VkShaderModule Module;
        public Input[] Inputs;
    }

    public struct Pass
    {
        public string Name;
        public int Vertex, Fragment;
    }

    public struct Technique
    {
        public string Name;
        public Pass[] Passes;
    }

    public struct SamplerOverride
    {
        public int Slot, Filter, Address, Anisotropy;
        public float LodBias;
    }

    public struct Default
    {
        public int Parameter;
        public float[] Values;
    }

    static int nextId;
    public readonly int Id;
    public readonly int UniformSize, StorageSize;
    public readonly Parameter[] Parameters;
    /// <summary>What to copy from an effect's storage to its uniform buffer: parameters that lie one after the other in both as one run.</summary>
    public readonly (int From, int To, int Bytes)[] UniformRuns;
    /// <summary>The indices of the parameters that are textures (<see cref="Parameter.Slot"/> set).</summary>
    public readonly int[] TextureParameters;
    public readonly Resource[] Resources;
    public readonly Shader[] Shaders;
    public readonly Technique[] Techniques;
    public readonly SamplerOverride[] Samplers;
    public readonly Default[] Defaults;
    public readonly VkDescriptorSetLayout SetLayout;
    public readonly VkPipelineLayout Layout;
    /// <summary>Texture slots the program samples, with the shape each expects (2D, 3D, cube).</summary>
    public readonly (int Slot, int Binding, byte Shape)[] Textures;
    /// <summary>Some shader reads the device's texture table (descriptor set 1, VulkanDevice.TextureTable).</summary>
    public readonly bool UsesTextureTable;
    /// <summary>
    /// Names the effect across runs and rebuilds: a hash of its techniques, passes and entry points, not of its code, so
    /// the pipeline recipes recorded for it (VulkanDevice.PipelineCache) still apply after its shaders change.
    /// </summary>
    public readonly string Fingerprint;

    static (int, int, int)[] Runs(Parameter[] parameters)
    {
        var runs = new List<(int From, int To, int Bytes)>();
        foreach (var p in parameters)
        {
            if (p.Offset < 0) continue;
            int bytes = Math.Min(p.Size, p.StorageSize);
            if (runs.Count > 0 && runs[^1] is var last && last.From + last.Bytes == p.StorageOffset && last.To + last.Bytes == p.Offset) runs[^1] = (last.From, last.To, last.Bytes + bytes);
            else runs.Add((p.StorageOffset, p.Offset, bytes));
        }
        return runs.ToArray();
    }

    public EffectProgram(VulkanDevice owner, byte[] code)
    {
        Id = ++nextId;
        using var reader = new BinaryReader(new MemoryStream(code), Encoding.UTF8);
        if (reader.ReadUInt32() != 0x31584643) // "CFX1"
            throw new InvalidOperationException("This data is not an effect compiled by CodexEngine.ShaderCompiler (.cfx).");

        UniformSize = reader.ReadInt32();
        Parameters = new Parameter[reader.ReadInt32()];
        int storage = 0;
        for (int i = 0; i < Parameters.Length; i++)
        {
            ref var p = ref Parameters[i];
            p.Name = reader.ReadString();
            p.Class = (EffectParameterClass) reader.ReadByte();
            p.Type = (EffectParameterType) reader.ReadByte();
            p.Rows = reader.ReadInt32();
            p.Columns = reader.ReadInt32();
            p.Elements = reader.ReadInt32();
            p.Offset = reader.ReadInt32();
            p.Slot = reader.ReadInt32();
            p.Size = reader.ReadInt32();
            p.StorageOffset = storage;
            // One 16-byte register per row and element, as FNA's EffectParameter writes them.
            p.StorageSize = p.Slot >= 0 ? 16 : Math.Max(1, p.Elements) * Math.Max(1, p.Rows) * 16;
            storage += p.StorageSize;
        }
        StorageSize = storage;
        UniformRuns = Runs(Parameters);
        TextureParameters = Array.FindAll(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Range(0, Parameters.Length)), i => Parameters[i].Slot >= 0);

        Resources = new Resource[reader.ReadInt32()];
        var textures = new List<(int, int, byte)>();
        for (int i = 0; i < Resources.Length; i++)
        {
            Resources[i] = new Resource
            {
                Name = reader.ReadString(),
                Kind = (ResourceKind) reader.ReadByte(),
                Binding = reader.ReadInt32(),
                Shape = reader.ReadByte(),
            };
            if (Resources[i].Kind is ResourceKind.CombinedSampler)
                textures.Add((Resources[i].Binding - 16, Resources[i].Binding, Resources[i].Shape));
        }
        Textures = textures.ToArray();

        Shaders = new Shader[reader.ReadInt32()];
        for (int i = 0; i < Shaders.Length; i++)
        {
            byte stage = reader.ReadByte();
            string entry = reader.ReadString();
            byte[] spirv = reader.ReadBytes(reader.ReadInt32());
            var inputs = new Input[reader.ReadInt32()];
            for (int j = 0; j < inputs.Length; j++)
                inputs[j] = new Input { Semantic = reader.ReadString(), Index = reader.ReadInt32(), Location = reader.ReadInt32() };
            fixed (byte* words = spirv)
            {
                Shaders[i] = new Shader
                {
                    Stage = stage switch { 1 => VkShaderStageFlags.VertexBit, 5 => VkShaderStageFlags.FragmentBit, _ => VkShaderStageFlags.ComputeBit },
                    Entry = Encoding.UTF8.GetBytes(entry + "\0"),
                    Name = entry,
                    Inputs = inputs,
                    Module = owner.device.CreateShaderModule(new VkShaderModuleCreateInfo
                    {
                        CodeSize = (Brutal.ByteSize64) (ulong) spirv.Length,
                        Code = (int*) words,
                    }, null),
                };
            }
        }

        Techniques = new Technique[reader.ReadInt32()];
        for (int t = 0; t < Techniques.Length; t++)
        {
            Techniques[t].Name = reader.ReadString();
            Techniques[t].Passes = new Pass[reader.ReadInt32()];
            for (int p = 0; p < Techniques[t].Passes.Length; p++)
                Techniques[t].Passes[p] = new Pass { Name = reader.ReadString(), Vertex = reader.ReadInt32(), Fragment = reader.ReadInt32() };
        }
        Fingerprint = FingerprintOf(Techniques, Shaders);

        Samplers = new SamplerOverride[reader.ReadInt32()];
        for (int i = 0; i < Samplers.Length; i++)
            Samplers[i] = new SamplerOverride
            {
                Slot = reader.ReadInt32(),
                Filter = reader.ReadInt32(),
                Address = reader.ReadInt32(),
                Anisotropy = reader.ReadInt32(),
                LodBias = reader.ReadSingle(),
            };

        var defaults = new List<Default>();
        if (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string name = reader.ReadString();
                var values = new float[reader.ReadInt32()];
                for (int k = 0; k < values.Length; k++) values[k] = reader.ReadSingle();
                int index = Array.FindIndex(Parameters, x => x.Name == name);
                if (index >= 0) defaults.Add(new Default { Parameter = index, Values = values });
            }
        }
        Defaults = defaults.ToArray();

        // One set, pushed where the driver can, over everything the program binds, and the device's texture table as set 1 where it is read.
        var bindings = stackalloc VkDescriptorSetLayoutBinding[Math.Max(1, Resources.Length)];
        int bound = 0;
        for (int i = 0; i < Resources.Length; i++)
        {
            if (Resources[i].Kind == ResourceKind.TextureTable)
            {
                UsesTextureTable = true;
                continue;
            }
            bindings[bound++] = new VkDescriptorSetLayoutBinding
            {
                Binding = Resources[i].Binding,
                DescriptorType = DescriptorType(Resources[i].Kind),
                DescriptorCount = 1,
                StageFlags = VkShaderStageFlags.AllGraphics | VkShaderStageFlags.ComputeBit,
            };
        }
        SetLayout = owner.device.CreateDescriptorSetLayout(new VkDescriptorSetLayoutCreateInfo
        {
            Flags = owner.pushDescriptors ? VkDescriptorSetLayoutCreateFlags.PushDescriptorBitKHR : VkDescriptorSetLayoutCreateFlags.None,
            BindingCount = bound,
            Bindings = bindings,
        }, null);
        var setLayouts = stackalloc VkDescriptorSetLayout[] { SetLayout, owner.tableLayout };
        int sets = UsesTextureTable && owner.textureTable ? 2 : 1;
        Layout = owner.device.CreatePipelineLayout(new VkPipelineLayoutCreateInfo { SetLayoutCount = sets, SetLayouts = setLayouts }, null);
    }

    static string FingerprintOf(Technique[] techniques, Shader[] shaders)
    {
        var text = new StringBuilder();
        foreach (var t in techniques)
        {
            text.Append(t.Name).Append('{');
            foreach (var p in t.Passes)
                text.Append(p.Name).Append(':')
                    .Append(p.Vertex >= 0 ? shaders[p.Vertex].Name : "").Append(',')
                    .Append(p.Fragment >= 0 ? shaders[p.Fragment].Name : "").Append(';');
            text.Append('}');
        }
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        return Convert.ToHexString(hash, 0, 8);
    }

    /// <summary>The index of the shader with this entry point and stage, or -1.</summary>
    public int FindShader(string name, VkShaderStageFlags stage)
    {
        for (int i = 0; i < Shaders.Length; i++)
            if (Shaders[i].Stage == stage && Shaders[i].Name == name) return i;
        return -1;
    }

    public static VkDescriptorType DescriptorType(ResourceKind kind) => kind switch
    {
        ResourceKind.CombinedSampler => VkDescriptorType.CombinedImageSampler,
        ResourceKind.StorageBuffer => VkDescriptorType.StorageBuffer,
        ResourceKind.StorageImage => VkDescriptorType.StorageImage,
        ResourceKind.SampledImage => VkDescriptorType.SampledImage,
        _ => VkDescriptorType.UniformBuffer,
    };

    public void Destroy(VulkanDevice owner)
    {
        foreach (var s in Shaders) owner.device.DestroyShaderModule(s.Module, null);
        owner.device.DestroyPipelineLayout(Layout, null);
        owner.device.DestroyDescriptorSetLayout(SetLayout, null);
    }
}
