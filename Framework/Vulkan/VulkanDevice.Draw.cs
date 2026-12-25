using System;
using System.Collections.Generic;
using Brutal;
using Brutal.VulkanApi;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Framework.Vulkan;

internal sealed unsafe partial class VulkanDevice
{
    #region State

    Gpu.BlendState blend;
    Gpu.DepthStencilState depthStencil;
    Gpu.RasterizerState rasterizer;
    Color blendFactor = Color.White;
    int multiSampleMask = -1, referenceStencil;
    Gpu.Viewport viewport;
    Rectangle scissor;

    const int SlotCount = TextureSlots + VertexTextureSlots;
    readonly GpuTexture[] textures = new GpuTexture[SlotCount];
    readonly VkSampler[] slotSamplers = new VkSampler[SlotCount];
    readonly Dictionary<Gpu.SamplerState, VkSampler> samplers = new();
    VkSampler defaultSampler;

    struct VertexStream
    {
        public GpuBuffer Buffer;
        public int Stride, Offset, Frequency;
        public IntPtr Elements;
        public int ElementCount;
    }
    readonly VertexStream[] streams = new VertexStream[16];
    int streamCount, vertexLayout = -1;

    EffectProgram program;
    int programPass;
    UniformSlice uniforms;
    // Storage buffers bound by binding number, for compute and for Forward+ light lists.
    // Storage buffers by binding. The buffer, not its VkBuffer: a dynamic buffer written after binding takes a new one.
    readonly Dictionary<int, GpuBuffer> storage = new();

    // Targets.
    struct ColorTarget
    {
        public GpuTexture Texture;
        public int Layer;
        public GpuRenderbuffer Msaa;
    }
    readonly ColorTarget[] colorTargets = new ColorTarget[4];
    int colorCount;
    GpuRenderbuffer depthTarget;
    bool boundToBackbuffer;
    int targetWidth, targetHeight;
    bool rendering;
    ClearOptions pendingClear;
    Vector4 clearColor;
    float clearDepth = 1;
    int clearStencil;

    // What the command buffer has, so a draw records only what changed.
    VkPipeline boundPipeline;
    bool descriptorsDirty, viewportDirty, rasterDirty, depthDirty, blendConstantsDirty, streamsDirty;
    PrimitiveType boundTopology = (PrimitiveType) (-1);

    // The descriptors the graphics bind point holds, by the program's resource index, and the buffers bound: a push or a
    // bind writes only what differs. Compared by handle at each draw, as a dynamic buffer written again takes a new one.
    struct PushedDescriptor
    {
        public VkBuffer Buffer;
        public long Offset, Range;
        public VkImageView View;
        public VkSampler Sampler;
    }
    EffectProgram pushedProgram;
    PushedDescriptor[] pushed = new PushedDescriptor[64];
    readonly VkBuffer[] boundStreamBuffers = new VkBuffer[17];
    readonly long[] boundStreamOffsets = new long[17];
    int boundStreams;
    VkBuffer boundIndices;
    IndexElementSize boundIndexSize;

    void ResetCommandState()
    {
        boundPipeline = default;
        pushedProgram = tableProgram = null;
        boundStreams = 0;
        boundIndices = default;
        descriptorsDirty = viewportDirty = rasterDirty = depthDirty = blendConstantsDirty = streamsDirty = true;
        boundTopology = (PrimitiveType) (-1);
        rendering = false;
    }

    #endregion

    #region Fixed-function state

    public void SetViewport(ref Gpu.Viewport value) { viewport = value; viewportDirty = true; }
    public void SetScissorRect(ref Rectangle value) { scissor = value; viewportDirty = true; }
    public Color BlendFactor { get => blendFactor; set { blendFactor = value; blendConstantsDirty = true; } }
    public int MultiSampleMask { get => multiSampleMask; set => multiSampleMask = value; }
    public int ReferenceStencil { get => referenceStencil; set { referenceStencil = value; depthDirty = true; } }

    public void SetBlendState(ref Gpu.BlendState value)
    {
        blend = value;
        blendFactor = value.blendFactor;
        multiSampleMask = value.multiSampleMask;
        blendConstantsDirty = true;
    }

    public void SetDepthStencilState(ref Gpu.DepthStencilState value)
    {
        depthStencil = value;
        referenceStencil = value.referenceStencil;
        depthDirty = true;
    }

    public void ApplyRasterizerState(ref Gpu.RasterizerState value)
    {
        if (value.cullMode != rasterizer.cullMode || value.depthBias != rasterizer.depthBias
            || value.slopeScaleDepthBias != rasterizer.slopeScaleDepthBias || value.scissorTestEnable != rasterizer.scissorTestEnable
            || value.fillMode != rasterizer.fillMode)
        {
            rasterDirty = true;
            viewportDirty = true;
        }
        rasterizer = value;
    }

    public void VerifySampler(int index, GpuTexture texture, ref Gpu.SamplerState sampler)
    {
        textures[index] = texture;
        slotSamplers[index] = texture == null ? default : GetSampler(ref sampler);
        descriptorsDirty = true;
    }

    VkSampler GetSampler(ref Gpu.SamplerState state)
    {
        if (samplers.TryGetValue(state, out var existing)) return existing;
        var (min, mag, mip) = Formats.Filter(state.filter);
        bool anisotropic = state.filter == TextureFilter.Anisotropic && samplerAnisotropy;
        var created = device.CreateSampler(new VkSamplerCreateInfo
        {
            MinFilter = min,
            MagFilter = mag,
            MipmapMode = mip,
            AddressModeU = Formats.Address(state.addressU),
            AddressModeV = Formats.Address(state.addressV),
            AddressModeW = Formats.Address(state.addressW),
            MipLodBias = state.mipMapLevelOfDetailBias,
            AnisotropyEnable = anisotropic,
            MaxAnisotropy = anisotropic ? Math.Clamp(state.maxAnisotropy, 1, (int) limits.MaxSamplerAnisotropy) : 1,
            MinLod = state.maxMipLevel,
            MaxLod = 1000,
            BorderColor = VkBorderColor.FloatOpaqueBlack,
        }, null);
        samplers.Add(state, created);
        return created;
    }

    #endregion

    #region Vertex streams

    public void ApplyVertexBufferBindings(Gpu.VertexBufferBinding* bindings, int count, bool updated)
    {
        if (updated || count != streamCount)
        {
            vertexLayout = -1;
        }
        for (int i = 0; i < count; i++)
        {
            ref var s = ref streams[i];
            var buffer = Gpu.Buffer(bindings[i].vertexBuffer);
            if (s.Buffer != buffer || s.Offset != bindings[i].vertexOffset) streamsDirty = true;
            if (s.Elements != bindings[i].vertexDeclaration.elements || s.Stride != bindings[i].vertexDeclaration.vertexStride
                || s.Frequency != bindings[i].instanceFrequency)
                vertexLayout = -1;
            s.Buffer = buffer;
            s.Stride = bindings[i].vertexDeclaration.vertexStride;
            s.Elements = bindings[i].vertexDeclaration.elements;
            s.ElementCount = bindings[i].vertexDeclaration.elementCount;
            s.Offset = bindings[i].vertexOffset;
            s.Frequency = bindings[i].instanceFrequency;
        }
        if (count != streamCount) streamsDirty = true;
        streamCount = count;
    }

    #endregion

    #region Effects

    readonly Dictionary<string, EffectProgram> programs = new();

    public EffectProgram LoadProgram(byte[] code)
    {
        // Effects built from the same code share their modules and layouts.
        var key = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(code));
        EffectProgram p;
        lock (sync)
        {
            if (programs.TryGetValue(key, out p)) return p;
            programs.Add(key, p = new EffectProgram(this, code));
        }
        // A new program builds the pipelines earlier runs drew it with now, while its effect loads, rather than on
        // the frames that first draw with them (VulkanDevice.PipelineCache).
        WarmPipelines(p);
        return p;
    }

    public void ApplyEffect(EffectProgram p, int technique, int pass, UniformSlice slice)
    {
        var passInfo = p.Techniques[technique].Passes[pass];
        if (p != program || passInfo.Vertex != programPassVertex || passInfo.Fragment != programPassFragment)
        {
            program = p;
            programPassVertex = passInfo.Vertex;
            programPassFragment = passInfo.Fragment;
        }
        programPass = pass;
        uniforms = slice;
        descriptorsDirty = true;
    }
    int programPassVertex = -1, programPassFragment = -1;

    #endregion

    #region Targets and clears

    void BindBackbuffer()
    {
        ReleaseTargets();
        colorTargets[0] = new ColorTarget { Texture = backbuffer, Layer = 0, Msaa = backbufferMsaa };
        colorCount = 1;
        depthTarget = backbufferDepth;
        boundToBackbuffer = true;
        targetWidth = backbuffer.Width;
        targetHeight = backbuffer.Height;
        AcquireTargets();
    }

    public void SetRenderTargets(Gpu.RenderTargetBinding* bindings, int count, GpuRenderbuffer depth)
    {
        EndRendering();
        if (count == 0)
        {
            BindBackbuffer();
            return;
        }
        ReleaseTargets();
        colorCount = Math.Min(count, colorTargets.Length);
        for (int i = 0; i < colorCount; i++)
        {
            var texture = Gpu.Texture(bindings[i].texture);
            colorTargets[i] = new ColorTarget
            {
                Texture = texture,
                Layer = bindings[i].type == 1 ? bindings[i].data2 : 0,
                Msaa = bindings[i].colorBuffer != IntPtr.Zero ? Gpu.Renderbuffer(bindings[i].colorBuffer) : null,
            };
        }
        depthTarget = depth;
        boundToBackbuffer = false;
        targetWidth = colorTargets[0].Texture.Width;
        targetHeight = colorTargets[0].Texture.Height;
        AcquireTargets();
    }

    void ReleaseTargets()
    {
        for (int i = 0; i < colorCount; i++)
            colorTargets[i].Texture?.Transition(frame.Main, 0, 1, colorTargets[i].Layer, 1, VkImageLayout.ShaderReadOnlyOptimal);
        colorCount = 0;
        depthTarget = null;
    }

    void AcquireTargets()
    {
        for (int i = 0; i < colorCount; i++)
            colorTargets[i].Texture.Transition(frame.Main, 0, 1, colorTargets[i].Layer, 1, VkImageLayout.ColorAttachmentOptimal);
        pendingClear = 0;
        viewportDirty = true;
        // A depth bias counts in steps of the depth format, which may be another one now.
        rasterDirty = true;
        // A texture that was a target may be read now, and one that is now may not.
        descriptorsDirty = true;
    }

    public void ResolveTarget(ref Gpu.RenderTargetBinding target)
    {
        // Multisampled targets resolve as their passes end; what is left is the mip chain.
        var texture = Gpu.Texture(target.texture);
        if (texture != null && target.levelCount > 1)
            GenerateMips(texture, target.type == 1 ? target.data2 : 0);
    }

    public void Clear(ClearOptions options, Vector4 color, float depth, int stencil)
    {
        if (depthTarget == null) options &= ~(ClearOptions.DepthBuffer | ClearOptions.Stencil);
        else if (!Formats.HasStencil(depthTarget.Format)) options &= ~ClearOptions.Stencil;
        if (options == 0) return;
        if (!rendering)
        {
            // Folded into the next pass's load operations.
            pendingClear |= options;
            if ((options & ClearOptions.Target) != 0) clearColor = color;
            if ((options & ClearOptions.DepthBuffer) != 0) clearDepth = depth;
            if ((options & ClearOptions.Stencil) != 0) clearStencil = stencil;
            return;
        }
        var attachments = stackalloc VkClearAttachment[5];
        int n = 0;
        if ((options & ClearOptions.Target) != 0)
            for (int i = 0; i < colorCount; i++)
                attachments[n++] = new VkClearAttachment
                {
                    AspectMask = VkImageAspectFlags.ColorBit,
                    ColorAttachment = i,
                    ClearValue = new VkClearColorValue { Float32 = new Brutal.Numerics.float4(color.X, color.Y, color.Z, color.W) },
                };
        var depthAspects = VkImageAspectFlags.None;
        if ((options & ClearOptions.DepthBuffer) != 0) depthAspects |= VkImageAspectFlags.DepthBit;
        if ((options & ClearOptions.Stencil) != 0) depthAspects |= VkImageAspectFlags.StencilBit;
        if (depthAspects != VkImageAspectFlags.None)
            attachments[n++] = new VkClearAttachment
            {
                AspectMask = depthAspects,
                ClearValue = new VkClearDepthStencilValue { Depth = depth, Stencil = stencil },
            };
        var rect = new VkClearRect { Rect = new VkRect2D(targetWidth, targetHeight), LayerCount = 1 };
        frame.Main.ClearAttachments(new ReadOnlySpan<VkClearAttachment>(attachments, n), new ReadOnlySpan<VkClearRect>(&rect, 1));
    }

    void BeginRendering()
    {
        var colors = stackalloc VkRenderingAttachmentInfo[4];
        for (int i = 0; i < colorCount; i++)
        {
            ref var target = ref colorTargets[i];
            var view = target.Texture.TargetViews[target.Layer];
            colors[i] = new VkRenderingAttachmentInfo
            {
                ImageView = target.Msaa != null ? target.Msaa.View : view,
                ImageLayout = VkImageLayout.ColorAttachmentOptimal,
                ResolveMode = target.Msaa != null ? VkResolveModeFlags.AverageBit : VkResolveModeFlags.None,
                ResolveImageView = target.Msaa != null ? view : default,
                ResolveImageLayout = VkImageLayout.ColorAttachmentOptimal,
                LoadOp = (pendingClear & ClearOptions.Target) != 0 ? VkAttachmentLoadOp.Clear : VkAttachmentLoadOp.Load,
                StoreOp = VkAttachmentStoreOp.Store,
                ClearValue = new VkClearColorValue { Float32 = new Brutal.Numerics.float4(clearColor.X, clearColor.Y, clearColor.Z, clearColor.W) },
            };
            target.Texture.LastUsed = recordingSerial;
        }
        VkRenderingAttachmentInfo depth = default, stencil = default;
        bool hasDepth = depthTarget != null, hasStencil = hasDepth && Formats.HasStencil(depthTarget.Format);
        if (hasDepth)
        {
            depth = new VkRenderingAttachmentInfo
            {
                ImageView = depthTarget.View,
                ImageLayout = VkImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = (pendingClear & ClearOptions.DepthBuffer) != 0 ? VkAttachmentLoadOp.Clear : VkAttachmentLoadOp.Load,
                StoreOp = VkAttachmentStoreOp.Store,
                ClearValue = new VkClearDepthStencilValue { Depth = clearDepth, Stencil = clearStencil },
            };
            if (hasStencil)
            {
                stencil = depth;
                stencil.LoadOp = (pendingClear & ClearOptions.Stencil) != 0 ? VkAttachmentLoadOp.Clear : VkAttachmentLoadOp.Load;
            }
        }
        frame.Main.BeginRendering(new VkRenderingInfo
        {
            RenderArea = new VkRect2D(targetWidth, targetHeight),
            LayerCount = 1,
            ColorAttachmentCount = colorCount,
            ColorAttachments = colors,
            DepthAttachment = hasDepth ? &depth : null,
            StencilAttachment = hasStencil ? &stencil : null,
        });
        rendering = true;
        pendingClear = 0;
    }

    /// <summary>Ends the current pass, running a clear no draw has picked up.</summary>
    internal void EndRendering()
    {
        if (!rendering && pendingClear != 0 && colorCount > 0) BeginRendering();
        if (rendering)
        {
            frame.Main.EndRendering();
            rendering = false;
        }
    }

    #endregion

    #region Draws

    public void DrawIndexed(PrimitiveType type, int baseVertex, int startIndex, int primitiveCount, IntPtr indices, IndexElementSize size, int instances)
    {
        var buffer = Gpu.Buffer(indices);
        if (!PrepareDraw(type)) return;
        buffer.LastUsed = recordingSerial;
        var cmd = frame.Main;
        BindIndices(cmd, buffer, size);
        cmd.DrawIndexed(Formats.Vertices(type, primitiveCount), Math.Max(1, instances), startIndex, baseVertex, 0);
    }

    /// <summary>
    /// Indexed draws whose parameters (<c>VkDrawIndexedIndirectCommand</c>: index count, instance count, first index, vertex
    /// offset, first instance) sit in <paramref name="arguments"/> at <paramref name="offset"/>, written by the CPU or by a
    /// compute pass (<see cref="Dispatch"/> ends with a barrier that makes its writes visible to the indirect read). Several
    /// draws at once need the device's multiDrawIndirect; without it they are issued one by one.
    /// </summary>
    public void DrawIndexedIndirect(PrimitiveType type, IntPtr indices, IndexElementSize size, GpuBuffer arguments, int offset, int drawCount, int stride)
    {
        if (drawCount <= 0) return;
        var buffer = Gpu.Buffer(indices);
        if (!PrepareDraw(type)) return;
        buffer.LastUsed = recordingSerial;
        arguments.LastUsed = recordingSerial;
        var cmd = frame.Main;
        BindIndices(cmd, buffer, size);
        if (drawCount == 1 || multiDrawIndirect)
            cmd.DrawIndexedIndirect(arguments.Buffer, (ByteSize64) (ulong) offset, drawCount, (ByteSize32) stride);
        else
            for (int i = 0; i < drawCount; i++)
                cmd.DrawIndexedIndirect(arguments.Buffer, (ByteSize64) (ulong) (offset + (long) i * stride), 1, (ByteSize32) stride);
    }

    /// <summary>
    /// <see cref="DrawIndexedIndirect"/> with the number of draws read from <paramref name="count"/> (a uint at
    /// <paramref name="countOffset"/>), at most <paramref name="maxDraws"/>. Needs the device's drawIndirectCount.
    /// </summary>
    public void DrawIndexedIndirectCount(PrimitiveType type, IntPtr indices, IndexElementSize size, GpuBuffer arguments, int offset,
        GpuBuffer count, int countOffset, int maxDraws, int stride)
    {
        if (!drawIndirectCount) throw new NotSupportedException("This device has no drawIndirectCount.");
        if (maxDraws <= 0) return;
        var buffer = Gpu.Buffer(indices);
        if (!PrepareDraw(type)) return;
        buffer.LastUsed = recordingSerial;
        arguments.LastUsed = recordingSerial;
        count.LastUsed = recordingSerial;
        var cmd = frame.Main;
        BindIndices(cmd, buffer, size);
        cmd.DrawIndexedIndirectCount(arguments.Buffer, (ByteSize64) (ulong) offset, count.Buffer, (ByteSize64) (ulong) countOffset, maxDraws, stride);
    }

    public void Draw(PrimitiveType type, int vertexStart, int primitiveCount)
    {
        if (!PrepareDraw(type)) return;
        frame.Main.Draw(Formats.Vertices(type, primitiveCount), 1, vertexStart, 0);
    }

    bool PrepareDraw(PrimitiveType type)
    {
        if (program == null || colorCount == 0 && depthTarget == null) return false;
        if (!rendering) BeginRendering();
        var cmd = frame.Main;

        var pipeline = GetPipeline(type);
        // BRUTAL's handles have only Equals(object), which boxes: compare the raw handles (every draw passes here).
        if (pipeline.VkHandle != boundPipeline.VkHandle)
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
            if (boundPipeline.IsNull() || boundLayout.VkHandle != program.Layout.VkHandle) descriptorsDirty = true;
            boundPipeline = pipeline;
            boundLayout = program.Layout;
        }
        ApplyDynamicState(cmd, type);
        if (descriptorsDirty) PushDescriptors(cmd, VkPipelineBindPoint.Graphics);
        BindTextureTable(cmd);
        BindStreams(cmd);
        return true;
    }
    VkPipelineLayout boundLayout;

    void ApplyDynamicState(CommandBuffer cmd, PrimitiveType type)
    {
        if (type != boundTopology)
        {
            cmd.SetPrimitiveTopology(Formats.Topology(type));
            if (boundTopology == (PrimitiveType) (-1)) cmd.SetPrimitiveRestartEnable(false);
            boundTopology = type;
        }
        if (viewportDirty)
        {
            // A negative height flips Y, so clip space and texture rows keep the Direct3D conventions the shaders use.
            var vp = new VkViewport
            {
                X = viewport.x,
                Y = viewport.y + viewport.h,
                Width = Math.Max(1, viewport.w),
                Height = -Math.Max(1, viewport.h),
                MinDepth = viewport.minDepth,
                MaxDepth = viewport.maxDepth,
            };
            cmd.SetViewport(0, new ReadOnlySpan<VkViewport>(&vp, 1));
            var rect = rasterizer.scissorTestEnable != 0 ? scissor : new Rectangle(0, 0, targetWidth, targetHeight);
            int x0 = Math.Clamp(rect.X, 0, targetWidth), y0 = Math.Clamp(rect.Y, 0, targetHeight);
            int x1 = Math.Clamp(rect.Right, x0, targetWidth), y1 = Math.Clamp(rect.Bottom, y0, targetHeight);
            var sc = new VkRect2D { Offset = new VkOffset2D { X = x0, Y = y0 }, Extent = new VkExtent2D(x1 - x0, y1 - y0) };
            cmd.SetScissor(0, new ReadOnlySpan<VkRect2D>(&sc, 1));
            viewportDirty = false;
        }
        if (rasterDirty)
        {
            cmd.SetCullMode(rasterizer.cullMode switch
            {
                CullMode.CullClockwiseFace => VkCullModeFlags.FrontBit,
                CullMode.CullCounterClockwiseFace => VkCullModeFlags.BackBit,
                _ => VkCullModeFlags.None,
            });
            cmd.SetFrontFace(VkFrontFace.Clockwise);
            float scale = depthTarget == null ? 0 : depthTarget.Format == VkFormat.D16UNorm ? 65535f : 16777215f;
            bool bias = rasterizer.depthBias != 0 || rasterizer.slopeScaleDepthBias != 0;
            cmd.SetDepthBiasEnable(bias);
            if (bias) cmd.SetDepthBias(rasterizer.depthBias * scale, 0, rasterizer.slopeScaleDepthBias);
            rasterDirty = false;
        }
        if (depthDirty)
        {
            cmd.SetDepthTestEnable(depthStencil.depthBufferEnable != 0);
            cmd.SetDepthWriteEnable(depthStencil.depthBufferEnable != 0 && depthStencil.depthBufferWriteEnable != 0);
            cmd.SetDepthCompareOp(Formats.Compare(depthStencil.depthBufferFunction));
            cmd.SetDepthBoundsTestEnable(false);
            bool stencilOn = depthStencil.stencilEnable != 0;
            cmd.SetStencilTestEnable(stencilOn);
            var front = (Formats.Stencil(depthStencil.stencilFail), Formats.Stencil(depthStencil.stencilPass), Formats.Stencil(depthStencil.stencilDepthBufferFail), Formats.Compare(depthStencil.stencilFunction));
            var back = depthStencil.twoSidedStencilMode != 0
                ? (Formats.Stencil(depthStencil.ccwStencilFail), Formats.Stencil(depthStencil.ccwStencilPass), Formats.Stencil(depthStencil.ccwStencilDepthBufferFail), Formats.Compare(depthStencil.ccwStencilFunction))
                : front;
            cmd.SetStencilOp(VkStencilFaceFlags.FrontBit, front.Item1, front.Item2, front.Item3, front.Item4);
            cmd.SetStencilOp(VkStencilFaceFlags.BackBit, back.Item1, back.Item2, back.Item3, back.Item4);
            cmd.SetStencilCompareMask(VkStencilFaceFlags.FrontAndBack, depthStencil.stencilMask);
            cmd.SetStencilWriteMask(VkStencilFaceFlags.FrontAndBack, depthStencil.stencilWriteMask);
            cmd.SetStencilReference(VkStencilFaceFlags.FrontAndBack, referenceStencil);
            depthDirty = false;
        }
        if (blendConstantsDirty)
        {
            var constants = stackalloc float[4] { blendFactor.R / 255f, blendFactor.G / 255f, blendFactor.B / 255f, blendFactor.A / 255f };
            cmd.SetBlendConstants(constants);
            blendConstantsDirty = false;
        }
    }

    void PushDescriptors(CommandBuffer cmd, VkPipelineBindPoint point)
    {
        var p = program;
        int count = p.Resources.Length;
        // What an earlier push left stays while the layout does: only the resources that differ are written.
        bool graphics = point == VkPipelineBindPoint.Graphics, kept = graphics && pushedProgram == p;
        // Another layout's push may leave the texture table's set (1) unbound.
        if (graphics && !kept) tableProgram = null;
        pushedProgram = graphics ? p : null;
        // (an ordinary set is written whole)
        if (!pushDescriptors) kept = false;
        if (count == 0) { descriptorsDirty = false; return; }
        if (pushed.Length < count)
        {
            long grownFrom = KeptGrowth.Begin();
            Array.Resize(ref pushed, count);
            KeptGrowth.End(grownFrom);
        }
        var writes = stackalloc VkWriteDescriptorSet[count];
        var images = stackalloc VkDescriptorImageInfo[count];
        var buffers = stackalloc VkDescriptorBufferInfo[count];
        int n = 0;
        for (int i = 0; i < count; i++)
        {
            ref var r = ref p.Resources[i];
            var write = new VkWriteDescriptorSet
            {
                DstBinding = r.Binding,
                DescriptorCount = 1,
                DescriptorType = EffectProgram.DescriptorType(r.Kind),
            };
            switch (r.Kind)
            {
                case EffectProgram.ResourceKind.UniformBuffer:
                {
                    if (uniforms.Buffer.IsNull())
                    {
                        pushed[i] = default;
                        continue;
                    }
                    long range = Math.Max(p.UniformSize, 16);
                    if (Holds(kept, ref pushed[i], uniforms.Buffer, uniforms.Offset, range)) continue;
                    buffers[n] = new VkDescriptorBufferInfo
                    {
                        Buffer = uniforms.Buffer,
                        Offset = (ByteSize64) (ulong) uniforms.Offset,
                        Range = (ByteSize64) (ulong) range,
                    };
                    write.BufferInfo = &buffers[n];
                    break;
                }
                case EffectProgram.ResourceKind.CombinedSampler:
                case EffectProgram.ResourceKind.SampledImage:
                {
                    int slot = r.Binding - 16;
                    var texture = slot >= 0 && slot < SlotCount ? textures[slot] : null;
                    var sampler = slot >= 0 && slot < SlotCount ? slotSamplers[slot] : default;
                    // Slang's resource shapes: 3 = 3D, 4 = cube.
                    var expected = r.Shape switch { 3 => GpuTexture.Kind.Texture3D, 4 => GpuTexture.Kind.Cube, _ => GpuTexture.Kind.Texture2D };
                    if (texture == null || texture.Type != expected || texture.Image.IsNull())
                        texture = Dummy(expected);
                    // What is drawn to cannot be read in the same pass: it reads as nothing, as in Direct3D, until the target is left.
                    if (graphics && IsTarget(texture)) texture = Dummy(expected);
                    if (sampler.IsNull()) sampler = DefaultSampler();
                    texture.LastUsed = recordingSerial;
                    ref var held = ref pushed[i];
                    if (kept && held.View.VkHandle == texture.View.VkHandle && held.Sampler.VkHandle == sampler.VkHandle) continue;
                    held.View = texture.View;
                    held.Sampler = sampler;
                    images[n] = new VkDescriptorImageInfo { ImageView = texture.View, Sampler = sampler, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
                    write.ImageInfo = &images[n];
                    break;
                }
                case EffectProgram.ResourceKind.StorageBuffer:
                {
                    // Nothing bound reads zeros rather than an unwritten descriptor.
                    if (!storage.TryGetValue(r.Binding, out var sb)) sb = zeros;
                    sb.LastUsed = recordingSerial;
                    if (!graphics) sb.LastDispatched = recordingSerial;
                    if (Holds(kept, ref pushed[i], sb.Buffer, 0, sb.Size)) continue;
                    buffers[n] = new VkDescriptorBufferInfo
                    {
                        Buffer = sb.Buffer,
                        Offset = (ByteSize64) 0UL,
                        Range = (ByteSize64) (ulong) sb.Size,
                    };
                    write.BufferInfo = &buffers[n];
                    break;
                }
                default:
                    continue;
            }
            writes[n++] = write;
        }
        if (n > 0 && pushDescriptors) cmd.PushDescriptorSetKHR(point, p.Layout, 0, n, writes);
        else if (n > 0) BindNewSet(cmd, point, p, new ReadOnlySpan<VkWriteDescriptorSet>(writes, n));
        descriptorsDirty = false;
    }

    GpuTexture Dummy(GpuTexture.Kind kind) => kind switch { GpuTexture.Kind.Texture3D => dummy3D, GpuTexture.Kind.Cube => dummyCube, _ => dummy2D };

    bool IsTarget(GpuTexture texture)
    {
        for (int i = 0; i < colorCount; i++) if (colorTargets[i].Texture == texture) return true;
        return false;
    }

    /// <summary>Whether the buffer descriptor pushed last is this one already; if not, notes it as pushed.</summary>
    static bool Holds(bool kept, ref PushedDescriptor held, VkBuffer buffer, long offset, long range)
    {
        if (kept && held.Buffer.VkHandle == buffer.VkHandle && held.Offset == offset && held.Range == range) return true;
        held.Buffer = buffer;
        held.Offset = offset;
        held.Range = range;
        return false;
    }

    void BindIndices(CommandBuffer cmd, GpuBuffer buffer, IndexElementSize size)
    {
        if (boundIndices.VkHandle == buffer.Buffer.VkHandle && boundIndexSize == size) return;
        cmd.BindIndexBuffer(buffer.Buffer, default, size == IndexElementSize.SixteenBits ? VkIndexType.UInt16 : VkIndexType.UInt32);
        boundIndices = buffer.Buffer;
        boundIndexSize = size;
    }

    VkSampler DefaultSampler()
    {
        if (defaultSampler.IsNull())
        {
            var linear = new Gpu.SamplerState { filter = TextureFilter.Linear, addressU = TextureAddressMode.Wrap, addressV = TextureAddressMode.Wrap, addressW = TextureAddressMode.Wrap, maxAnisotropy = 4 };
            defaultSampler = GetSampler(ref linear);
        }
        return defaultSampler;
    }

    void BindStreams(CommandBuffer cmd)
    {
        var buffers = stackalloc VkBuffer[17];
        var offsets = stackalloc ByteSize64[17];
        int n = streamCount;
        for (int i = 0; i < n; i++)
        {
            var b = streams[i].Buffer;
            b.LastUsed = recordingSerial;
            buffers[i] = b.Buffer;
            offsets[i] = (ByteSize64) (ulong) ((long) streams[i].Offset * streams[i].Stride);
        }
        // The stand-in stream for shader inputs no declaration feeds.
        buffers[n] = zeros.Buffer;
        offsets[n] = default;
        streamsDirty = false;
        // From the first stream that differs from what is bound to the last (a mesh's surfaces share theirs, and one
        // mesh after another only moves the instances' offset).
        int first = -1, last = -1;
        for (int i = 0; i <= n; i++)
        {
            long at = i < n ? (long) streams[i].Offset * streams[i].Stride : 0;
            if (i < boundStreams && boundStreamBuffers[i].VkHandle == buffers[i].VkHandle && boundStreamOffsets[i] == at) continue;
            boundStreamBuffers[i] = buffers[i];
            boundStreamOffsets[i] = at;
            if (first < 0) first = i;
            last = i;
        }
        boundStreams = Math.Max(boundStreams, n + 1);
        if (first < 0) return;
        cmd.BindVertexBuffers(first, new ReadOnlySpan<VkBuffer>(buffers + first, last - first + 1), new ReadOnlySpan<ByteSize64>(offsets + first, last - first + 1));
    }

    #endregion

    #region Pipelines

    readonly record struct PipelineKey(int Program, int Vertex, int Fragment, int Layout, long Blend, int Color0, int Color1, int Color2, int Color3,
        int Depth, int Samples, int Topology, int Fill, int SampleMask);

    /// <summary>A built pipeline and the recipe it was built from or recorded as (null for none).</summary>
    readonly record struct PipelineEntry(VkPipeline Pipeline, PipelineRecipe Recipe);

    readonly Dictionary<PipelineKey, PipelineEntry> pipelines = new();

    // Vertex layouts: the declarations and rates of the bound streams. Equal descriptions share an index (layoutByText),
    // whichever declaration objects they come from, so a recipe's layout and a drawn one key the same pipeline.
    readonly record struct LayoutKey(IntPtr E0, int S0, int F0, IntPtr E1, int S1, int F1, IntPtr E2, int S2, int F2, IntPtr E3, int S3, int F3, int Count);
    readonly Dictionary<LayoutKey, int> layoutIds = new();
    readonly List<(int Stride, int Frequency, VertexElement[] Elements)[]> layouts = [];
    readonly List<string> layoutTexts = [];
    readonly Dictionary<string, int> layoutByText = new();

    /// <summary>The index of a layout with this description, added when new.</summary>
    int LayoutIndex((int Stride, int Frequency, VertexElement[] Elements)[] description)
    {
        string text = LayoutText(description);
        if (layoutByText.TryGetValue(text, out int index)) return index;
        layouts.Add(description);
        layoutTexts.Add(text);
        layoutByText.Add(text, index = layouts.Count - 1);
        return index;
    }

    int CurrentLayout()
    {
        if (vertexLayout >= 0) return vertexLayout;
        static (IntPtr, int, int) Of(VertexStream[] s, int i, int n) => i < n ? (s[i].Elements, s[i].Stride, s[i].Frequency) : (IntPtr.Zero, 0, 0);
        var a = Of(streams, 0, streamCount); var b = Of(streams, 1, streamCount); var c = Of(streams, 2, streamCount); var d = Of(streams, 3, streamCount);
        var key = new LayoutKey(a.Item1, a.Item2, a.Item3, b.Item1, b.Item2, b.Item3, c.Item1, c.Item2, c.Item3, d.Item1, d.Item2, d.Item3, streamCount);
        if (streamCount > 4 || !layoutIds.TryGetValue(key, out vertexLayout))
        {
            var description = new (int, int, VertexElement[])[streamCount];
            for (int i = 0; i < streamCount; i++)
            {
                var elements = new VertexElement[streams[i].ElementCount];
                var source = (VertexElement*) streams[i].Elements;
                for (int e = 0; e < elements.Length; e++) elements[e] = source[e];
                description[i] = (streams[i].Stride, streams[i].Frequency, elements);
            }
            vertexLayout = LayoutIndex(description);
            if (streamCount <= 4) layoutIds.Add(key, vertexLayout);
        }
        return vertexLayout;
    }

    static long BlendKey(in Gpu.BlendState b) =>
        (long) b.colorSourceBlend | (long) b.colorDestinationBlend << 4 | (long) b.colorBlendFunction << 8
        | (long) b.alphaSourceBlend << 12 | (long) b.alphaDestinationBlend << 16 | (long) b.alphaBlendFunction << 20
        | (long) b.colorWriteEnable << 24 | (long) b.colorWriteEnable1 << 28 | (long) b.colorWriteEnable2 << 32 | (long) b.colorWriteEnable3 << 36;

    PipelineKey lastPipelineKey;
    VkPipeline lastPipeline;

    VkPipeline GetPipeline(PrimitiveType type)
    {
        int Color(int i) => i < colorCount ? (int) (colorTargets[i].Msaa?.Format ?? colorTargets[i].Texture.Format) : 0;
        int samples = colorCount > 0 ? colorTargets[0].Msaa?.Samples ?? 1 : depthTarget?.Samples ?? 1;
        var key = new PipelineKey(program.Id, programPassVertex, programPassFragment, CurrentLayout(), BlendKey(blend),
            Color(0), Color(1), Color(2), Color(3), depthTarget == null ? 0 : (int) depthTarget.Format, samples,
            Formats.TopologyClass(type), fillModeNonSolid ? (int) rasterizer.fillMode : 0, MaskOf(multiSampleMask, samples));
        // Most draws follow one of the same kind.
        if (!lastPipeline.IsNull() && key == lastPipelineKey) return lastPipeline;
        if (pipelines.TryGetValue(key, out var entry))
        {
            lastPipelineKey = key;
            lastPipeline = entry.Pipeline;
            // A warmed pipeline drawn with: its recipe stays recorded (PipelineCache).
            if (entry.Recipe is { Used: false } warmed) warmed.Used = true;
            return entry.Pipeline;
        }
        var pipeline = CreatePipeline(program, key);
        pipelines.Add(key, new PipelineEntry(pipeline, Record(program, key)));
        return pipeline;
    }

    // The samples a draw may write; -1 for all of them, which every mask with the target's samples set says. A target of one
    // sample takes no mask, as in Direct3D 9.
    static int MaskOf(int mask, int samples)
    {
        int all = (1 << samples) - 1;
        return samples <= 1 || (mask & all) == all ? -1 : mask & all;
    }

    static Gpu.BlendState BlendOf(long key) => new()
    {
        colorSourceBlend = (Blend) (key & 15), colorDestinationBlend = (Blend) (key >> 4 & 15), colorBlendFunction = (BlendFunction) (key >> 8 & 15),
        alphaSourceBlend = (Blend) (key >> 12 & 15), alphaDestinationBlend = (Blend) (key >> 16 & 15), alphaBlendFunction = (BlendFunction) (key >> 20 & 15),
        colorWriteEnable = (ColorWriteChannels) (key >> 24 & 15), colorWriteEnable1 = (ColorWriteChannels) (key >> 28 & 15),
        colorWriteEnable2 = (ColorWriteChannels) (key >> 32 & 15), colorWriteEnable3 = (ColorWriteChannels) (key >> 36 & 15),
    };

    /// <summary>A primitive type of the key's topology class (the exact topology is dynamic state).</summary>
    static PrimitiveType TopologyOf(int topologyClass) => topologyClass switch
    {
        1 => PrimitiveType.LineList,
        2 => PrimitiveType.PointListEXT,
        _ => PrimitiveType.TriangleList,
    };

    /// <summary>
    /// Builds the pipeline a key describes, from the key and the program alone (no bound state), so a recipe from an
    /// earlier run builds the same pipeline a draw would (<see cref="WarmPipelines"/>).
    /// </summary>
    VkPipeline CreatePipeline(EffectProgram p, in PipelineKey key)
    {
        var type = TopologyOf(key.Topology);
        int samples = key.Samples;
        var blend = BlendOf(key.Blend);
        int colorCount = key.Color0 == 0 ? 0 : key.Color1 == 0 ? 1 : key.Color2 == 0 ? 2 : key.Color3 == 0 ? 3 : 4;
        ref var vs = ref p.Shaders[key.Vertex];
        int stageCount = key.Fragment >= 0 ? 2 : 1;
        var stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        fixed (byte* vsName = vs.Entry)
        fixed (byte* fsName = key.Fragment >= 0 ? p.Shaders[key.Fragment].Entry : vs.Entry)
        {
            stages[0] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = vs.Module, Name = vsName };
            if (stageCount == 2)
                stages[1] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.FragmentBit, Module = p.Shaders[key.Fragment].Module, Name = fsName };

            // Vertex input: each shader input takes the element of the same semantic and index, or zeros.
            var layout = layouts[key.Layout];
            int streamsUsed = layout.Length;
            var bindingDescriptions = stackalloc VkVertexInputBindingDescription[streamsUsed + 1];
            // Instance data that advances once in several instances.
            var divisors = stackalloc VkVertexInputBindingDivisorDescription[streamsUsed + 1];
            var rates = new VkPipelineVertexInputDivisorStateCreateInfo { VertexBindingDivisors = divisors };
            for (int i = 0; i < streamsUsed; i++)
            {
                if (layout[i].Frequency <= 1) continue;
                if (!instanceRates) throw new NotSupportedException("This device has no instance frequency above 1 (VK_KHR_vertex_attribute_divisor).");
                divisors[rates.VertexBindingDivisorCount++] = new VkVertexInputBindingDivisorDescription { Binding = i, Divisor = layout[i].Frequency };
            }
            for (int i = 0; i < streamsUsed; i++)
                bindingDescriptions[i] = new VkVertexInputBindingDescription
                {
                    Binding = i,
                    Stride = (ByteSize32) layout[i].Stride,
                    InputRate = layout[i].Frequency > 0 ? VkVertexInputRate.Instance : VkVertexInputRate.Vertex,
                };
            bindingDescriptions[streamsUsed] = new VkVertexInputBindingDescription { Binding = streamsUsed, Stride = (ByteSize32) 0, InputRate = VkVertexInputRate.Vertex };
            var attributes = stackalloc VkVertexInputAttributeDescription[Math.Max(1, vs.Inputs.Length)];
            bool zerosUsed = false;
            for (int a = 0; a < vs.Inputs.Length; a++)
            {
                ref var input = ref vs.Inputs[a];
                attributes[a] = new VkVertexInputAttributeDescription
                {
                    Location = input.Location,
                    Binding = streamsUsed,
                    Format = VkFormat.R32G32B32A32SFloat,
                    Offset = (ByteSize32) 0,
                };
                bool found = false;
                for (int s = 0; s < streamsUsed && !found; s++)
                    foreach (var element in layout[s].Elements)
                        if (element.UsageIndex == input.Index && Formats.Semantic(element.VertexElementUsage) == input.Semantic)
                        {
                            attributes[a].Binding = s;
                            attributes[a].Format = Formats.Vertex(element.VertexElementFormat);
                            attributes[a].Offset = (ByteSize32) element.Offset;
                            found = true;
                            break;
                        }
                if (!found) zerosUsed = true;
            }
            var vertexInput = new VkPipelineVertexInputStateCreateInfo
            {
                Next = rates.VertexBindingDivisorCount > 0 ? &rates : null,
                VertexBindingDescriptionCount = streamsUsed + (zerosUsed ? 1 : 0),
                VertexBindingDescriptions = bindingDescriptions,
                VertexAttributeDescriptionCount = vs.Inputs.Length,
                VertexAttributeDescriptions = attributes,
            };
            var assembly = new VkPipelineInputAssemblyStateCreateInfo { Topology = Formats.Topology(type) };
            var viewportState = new VkPipelineViewportStateCreateInfo { ViewportCount = 1, ScissorCount = 1 };
            var raster = new VkPipelineRasterizationStateCreateInfo
            {
                PolygonMode = key.Fill == (int) FillMode.WireFrame ? VkPolygonMode.Line : VkPolygonMode.Fill,
                LineWidth = 1,
            };
            var mask = new VkSampleMask((uint) key.SampleMask);
            var multisample = new VkPipelineMultisampleStateCreateInfo { RasterizationSamples = Formats.Samples(samples), SampleMask = key.SampleMask == -1 ? null : &mask };
            var depthState = new VkPipelineDepthStencilStateCreateInfo();

            var blendAttachments = stackalloc VkPipelineColorBlendAttachmentState[4];
            bool enabled = !(blend.colorSourceBlend == Blend.One && blend.colorDestinationBlend == Blend.Zero && blend.colorBlendFunction == BlendFunction.Add
                && blend.alphaSourceBlend == Blend.One && blend.alphaDestinationBlend == Blend.Zero && blend.alphaBlendFunction == BlendFunction.Add);
            for (int i = 0; i < colorCount; i++)
                blendAttachments[i] = new VkPipelineColorBlendAttachmentState
                {
                    BlendEnable = enabled,
                    SrcColorBlendFactor = Formats.Blend(blend.colorSourceBlend),
                    DstColorBlendFactor = Formats.Blend(blend.colorDestinationBlend),
                    ColorBlendOp = Formats.BlendOp(blend.colorBlendFunction),
                    SrcAlphaBlendFactor = Formats.Blend(blend.alphaSourceBlend),
                    DstAlphaBlendFactor = Formats.Blend(blend.alphaDestinationBlend),
                    AlphaBlendOp = Formats.BlendOp(blend.alphaBlendFunction),
                    ColorWriteMask = Formats.ColorMask(i switch
                    {
                        0 => blend.colorWriteEnable,
                        1 => blend.colorWriteEnable1,
                        2 => blend.colorWriteEnable2,
                        _ => blend.colorWriteEnable3,
                    }),
                };
            var colorBlend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = colorCount, Attachments = blendAttachments };

            var dynamics = stackalloc VkDynamicState[]
            {
                VkDynamicState.Viewport, VkDynamicState.Scissor, VkDynamicState.CullMode, VkDynamicState.FrontFace,
                VkDynamicState.PrimitiveTopology, VkDynamicState.PrimitiveRestartEnable, VkDynamicState.DepthTestEnable,
                VkDynamicState.DepthWriteEnable, VkDynamicState.DepthCompareOp, VkDynamicState.DepthBoundsTestEnable,
                VkDynamicState.StencilTestEnable, VkDynamicState.StencilOp, VkDynamicState.StencilCompareMask,
                VkDynamicState.StencilWriteMask, VkDynamicState.StencilReference, VkDynamicState.DepthBias,
                VkDynamicState.DepthBiasEnable, VkDynamicState.BlendConstants,
            };
            var dynamicState = new VkPipelineDynamicStateCreateInfo { DynamicStateCount = 18, DynamicStates = dynamics };

            var colorFormats = stackalloc VkFormat[4];
            colorFormats[0] = (VkFormat) key.Color0; colorFormats[1] = (VkFormat) key.Color1;
            colorFormats[2] = (VkFormat) key.Color2; colorFormats[3] = (VkFormat) key.Color3;
            var depthFormat = (VkFormat) key.Depth;
            var rendering = new VkPipelineRenderingCreateInfo
            {
                ColorAttachmentCount = colorCount,
                ColorAttachmentFormats = colorFormats,
                DepthAttachmentFormat = depthFormat,
                StencilAttachmentFormat = Formats.HasStencil(depthFormat) ? depthFormat : VkFormat.Undefined,
            };

            var info = new VkGraphicsPipelineCreateInfo
            {
                Next = &rendering,
                StageCount = stageCount,
                Stages = stages,
                VertexInputState = &vertexInput,
                InputAssemblyState = &assembly,
                ViewportState = &viewportState,
                RasterizationState = &raster,
                MultisampleState = &multisample,
                DepthStencilState = &depthState,
                ColorBlendState = &colorBlend,
                DynamicState = &dynamicState,
                Layout = p.Layout,
            };
            VkPipeline created;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var result = device.CreateGraphicsPipelines(pipelineCache, new ReadOnlySpan<VkGraphicsPipelineCreateInfo>(&info, 1), null,
                new ReadOnlySpan<VkPipeline>(&created, 1));
            if (result != VkResult.Success) throw new InvalidOperationException("Pipeline creation failed: " + result);
            PipelineCreated(started);
            return created;
        }
    }

    void DestroyPipelines()
    {
        foreach (var p in pipelines.Values) device.DestroyPipeline(p.Pipeline, null);
        pipelines.Clear();
        lastPipeline = default;
        foreach (var p in computePipelines.Values) device.DestroyPipeline(p, null);
        computePipelines.Clear();
        foreach (var p in programs.Values) p.Destroy(this);
        programs.Clear();
    }

    #endregion
}
