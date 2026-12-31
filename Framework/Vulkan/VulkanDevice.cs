using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using Brutal.VulkanApi.Win32;
using CodexEngine.Framework.Platform;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Framework.Vulkan;

/// <summary>
/// The GPU behind <see cref="GraphicsDevice"/>: Vulkan 1.3 through BRUTAL. One graphics queue records two command
/// buffers a frame, uploads (staging copies, first layouts) and the frame's work, submitted together; two frames are
/// in flight. The game draws into a backbuffer image of the presentation size, blitted to the swapchain on present.
/// See Engine/Docs/Vulkan-port.md.
/// </summary>
internal sealed unsafe partial class VulkanDevice : IDisposable
{
    const int FramesInFlight = 2;
    public const int TextureSlots = 32, VertexTextureSlots = 4;

    static VulkanDevice current;
    readonly GCHandle self;
    public IntPtr Handle => GCHandle.ToIntPtr(self);

    internal readonly Instance instance;
    internal readonly PhysicalDevice physical;
    internal readonly Device device;
    internal readonly Queue queue;
    internal readonly int queueFamily;
    internal readonly VmaAllocator allocator;
    internal readonly VkPhysicalDeviceLimits limits;
    readonly bool fillModeNonSolid, samplerAnisotropy, occlusionQueryPrecise;
    readonly bool instanceRates;
    /// <summary>The GPU has no BC formats, as on many phones: compressed textures are unpacked to RGBA8 as they are written.</summary>
    internal readonly bool decodesBlocks;
    /// <summary>The driver has VK_KHR_push_descriptor. Without it a draw takes an ordinary set (VulkanDevice.DescriptorSets).</summary>
    internal readonly bool pushDescriptors;
    // Indirect draws (VulkanDevice.Indirect): several draws per call, and the draw count read from a buffer.
    internal readonly bool multiDrawIndirect, drawIndirectCount;

    // Presentation.
    readonly IntPtr window;
    VkSurfaceKHR surface;
    VkSwapchainKHR swapchain;
    VkImage[] swapImages = [];
    VkSemaphore[] presentReady = [];
    VkExtent2D swapExtent;
    VkFormat swapFormat;
    bool swapchainStale, surfaceLost;
    /// <summary>The driver can be told to leave the display to the desktop (<see cref="CreateSwapchain"/>).</summary>
    readonly bool fullScreenControl;
    /// <summary>The longest a present waits for a window image (milliseconds). Past it the frame goes unshown and the swapchain is rebuilt.</summary>
    const int AcquireLimit = 1000;
    PresentInterval presentInterval;

    // The backbuffer the game draws into.
    GpuTexture backbuffer;
    GpuRenderbuffer backbufferMsaa, backbufferDepth;
    BackbufferInfo backbufferParameters;
    readonly record struct BackbufferInfo(int Width, int Height, SurfaceFormat Format, Microsoft.Xna.Framework.Graphics.DepthFormat DepthFormat, int Samples);

    sealed class Frame
    {
        public VkCommandPool Pool;
        public CommandBuffer Upload, Main;
        public VkFence Fence;
        public VkSemaphore Acquired;
        public long Serial;
        public bool Pending;
        public readonly List<RingChunk> Chunks = [];
        public readonly List<Garbage> Garbage = [];
        public readonly List<SetPool> SetPools = [];
        public int SetPoolAt;
    }
    readonly Frame[] frames = new Frame[FramesInFlight];
    int frameIndex;
    Frame frame => frames[frameIndex];

    /// <summary>The serial of the commands being recorded; work done by the GPU has a serial up to <see cref="completedSerial"/>.</summary>
    internal long recordingSerial = 1, completedSerial;

    public static VulkanDevice FromHandle(IntPtr handle) => (VulkanDevice) GCHandle.FromIntPtr(handle).Target;
    public static VulkanDevice Current => current;

    public VulkanDevice(ref Gpu.PresentationParameters parameters, bool debug)
    {
        window = parameters.deviceWindowHandle;
        presentInterval = parameters.presentationInterval;
        bool validation = debug || Environment.GetEnvironmentVariable("CODEX_VULKAN_VALIDATION") == "1";

        var instanceExtensions = new HashSet<string>(SdlVulkan.InstanceExtensions());
        VulkanHelpers.AddPlatformRequiredExtensions(instanceExtensions);
        // Brutal asks for it on every Mac. The Vulkan loader has it, MoltenVK loaded by itself (as in an exported game) does not,
        // and shows its one GPU without.
        var knownInstance = InstanceExtensions();
        if (!knownInstance.Contains(Portability)) instanceExtensions.Remove(Portability);
        // (what VK_EXT_full_screen_exclusive builds on)
        bool surfaceCapabilities2 = knownInstance.Contains(SurfaceCapabilities2);
        if (surfaceCapabilities2) instanceExtensions.Add(SurfaceCapabilities2);
        var layers = new HashSet<string>();
        if (validation)
        {
            layers.Add("VK_LAYER_KHRONOS_validation");
        }
        try
        {
            instance = CreateInstance(instanceExtensions, layers);
        }
        catch when (validation)
        {
            // No validation layer installed: run without it.
            layers.Clear();
            validation = false;
            instance = CreateInstance(instanceExtensions, layers);
        }

        surface = new VkSurfaceKHR((nint) SdlVulkan.CreateSurface(window, instance.VkHandle));
        (physical, queueFamily) = PickDevice(instance, surface);

        var properties = physical.GetProperties();
        limits = properties.Limits;
        var supported = physical.GetFeatures();
        decodesBlocks = !supported.TextureCompressionBC || Environment.GetEnvironmentVariable("CODEX_DECODE_TEXTURES") == "1";
        fillModeNonSolid = supported.FillModeNonSolid;
        samplerAnisotropy = supported.SamplerAnisotropy;
        occlusionQueryPrecise = supported.OcclusionQueryPrecise;
        multiDrawIndirect = supported.MultiDrawIndirect;
        var supported12 = new VkPhysicalDeviceVulkan12Features();
        var supported11 = new VkPhysicalDeviceVulkan11Features();
        supported12.Next = &supported11;
        var supported2 = new VkPhysicalDeviceFeatures2 { Next = &supported12 };
        physical.GetFeatures2(ref supported2);
        drawIndirectCount = supported12.DrawIndirectCount;
        textureTable = supported11.ShaderDrawParameters && multiDrawIndirect && supported.DrawIndirectFirstInstance
            && supported12.DescriptorIndexing && supported12.RuntimeDescriptorArray && supported12.ShaderSampledImageArrayNonUniformIndexing
            && supported12.DescriptorBindingPartiallyBound && supported12.DescriptorBindingSampledImageUpdateAfterBind
            && supported12.DescriptorBindingUpdateUnusedWhilePending;
        AdapterName = System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr) properties.DeviceName);

        var deviceExtensions = new HashSet<string> { "VK_KHR_swapchain" };
        VulkanHelpers.AddMandatoryIfSupportedDeviceExtensions(deviceExtensions, physical);
        // Extensions that only add: points a shader gives no size are one pixel wide, and instance data may advance every
        // so many instances.
        var maintenance5 = new VkPhysicalDeviceMaintenance5Features();
        var divisors = new VkPhysicalDeviceVertexAttributeDivisorFeatures();
        var known = DeviceExtensions(physical);
        pushDescriptors = known.Contains(PushDescriptor) && Environment.GetEnvironmentVariable("CODEX_PUSH_DESCRIPTORS") != "0";
        if (pushDescriptors) deviceExtensions.Add(PushDescriptor);
        fullScreenControl = surfaceCapabilities2 && known.Contains(FullScreenExclusive);
        if (fullScreenControl) deviceExtensions.Add(FullScreenExclusive);
        void* optional = null;
        if (known.Contains("VK_KHR_maintenance5"))
        {
            var asked = new VkPhysicalDeviceFeatures2 { Next = &maintenance5 };
            physical.GetFeatures2(ref asked);
            if (maintenance5.Maintenance5)
            {
                deviceExtensions.Add("VK_KHR_maintenance5");
                optional = &maintenance5;
            }
        }
        string divisor = known.Contains("VK_KHR_vertex_attribute_divisor") ? "VK_KHR_vertex_attribute_divisor" : "VK_EXT_vertex_attribute_divisor";
        if (known.Contains(divisor))
        {
            var asked = new VkPhysicalDeviceFeatures2 { Next = &divisors };
            physical.GetFeatures2(ref asked);
            if (instanceRates = divisors.VertexAttributeInstanceRateDivisor)
            {
                deviceExtensions.Add(divisor);
                divisors.VertexAttributeInstanceRateZeroDivisor = false;
                divisors.Next = optional;
                optional = &divisors;
            }
        }
        var features = new VkPhysicalDeviceFeatures
        {
            SamplerAnisotropy = samplerAnisotropy,
            FillModeNonSolid = fillModeNonSolid,
            TextureCompressionBC = supported.TextureCompressionBC,
            IndependentBlend = supported.IndependentBlend,
            ShaderClipDistance = supported.ShaderClipDistance,
            DepthClamp = supported.DepthClamp,
            OcclusionQueryPrecise = occlusionQueryPrecise,
            MultiDrawIndirect = multiDrawIndirect,
            DrawIndirectFirstInstance = supported.DrawIndirectFirstInstance,
        };
        var vulkan11 = new VkPhysicalDeviceVulkan11Features { ShaderDrawParameters = supported11.ShaderDrawParameters, Next = optional };
        var vulkan12 = new VkPhysicalDeviceVulkan12Features
        {
            ScalarBlockLayout = true,
            HostQueryReset = true,
            DrawIndirectCount = drawIndirectCount,
            DescriptorIndexing = textureTable,
            RuntimeDescriptorArray = textureTable,
            ShaderSampledImageArrayNonUniformIndexing = textureTable,
            DescriptorBindingPartiallyBound = textureTable,
            DescriptorBindingSampledImageUpdateAfterBind = textureTable,
            DescriptorBindingUpdateUnusedWhilePending = textureTable,
            Next = &vulkan11,
        };
        var vulkan13 = new VkPhysicalDeviceVulkan13Features
        {
            DynamicRendering = true,
            Synchronization2 = true,
            ShaderDemoteToHelperInvocation = true,   // what discard compiles to; every Vulkan 1.3 device has it
            Next = &vulkan12,
        };
        float priority = 1f;
        var queueInfo = new VkDeviceQueueCreateInfo { QueueFamilyIndex = queueFamily, QueueCount = 1, QueuePriorities = &priority };
        device = physical.CreateDevice(new Device.CreateInfo
        {
            Extensions = deviceExtensions,
            QueueCreateInfos = new ReadOnlySpan<VkDeviceQueueCreateInfo>(&queueInfo, 1),
            Features = &features,
            Next = &vulkan13,
        });
        queue = device.GetQueue(queueFamily, 0);
        allocator = device.CreateVmaAllocator(new VmaAllocatorCreateInfo
        {
            Instance = instance,
            PhysicalDevice = physical,
            Device = device,
            VulkanApiVersion = (uint) VulkanHelpers.Api.VERSION_1_3,
        });

        for (int i = 0; i < FramesInFlight; i++)
        {
            var f = frames[i] = new Frame();
            f.Pool = device.CreateCommandPool(new VkCommandPoolCreateInfo
            {
                QueueFamilyIndex = queueFamily,
                Flags = VkCommandPoolCreateFlags.TransientBit,
            }, null);
            f.Upload = device.AllocateCommandBuffer(new VkCommandBufferAllocateInfo { CommandPool = f.Pool, Level = VkCommandBufferLevel.Primary });
            f.Main = device.AllocateCommandBuffer(new VkCommandBufferAllocateInfo { CommandPool = f.Pool, Level = VkCommandBufferLevel.Primary });
            f.Fence = device.CreateFence(new VkFenceCreateInfo(), null);
            f.Acquired = device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
        }

        self = GCHandle.Alloc(this, GCHandleType.Normal);
        current = this;

        CreatePipelineCache(properties);
        CreateTextureTable();
        BeginFrame();
        CreateDefaults();
        CreateSwapchain();
        CreateBackbuffer(ref parameters);
        BindBackbuffer();
    }

    public string AdapterName { get; }

    static Instance CreateInstance(HashSet<string> extensions, HashSet<string> layers) => Brutal.VulkanApi.Vulkan.CreateInstance(new Instance.CreateInfo
    {
        AppInfo = new VkApplicationInfo { ApiVersion = (int) VulkanHelpers.Api.VERSION_1_3 },
        Flags = extensions.Contains(Portability) ? VulkanHelpers.GetPlatformRequiredInstanceCreateFlags() : VkInstanceCreateFlags.None,
        EnabledExtensions = extensions,
        EnabledLayers = layers,
    });

    const string Portability = "VK_KHR_portability_enumeration", PushDescriptor = "VK_KHR_push_descriptor",
        SurfaceCapabilities2 = "VK_KHR_get_surface_capabilities2", FullScreenExclusive = "VK_EXT_full_screen_exclusive";

    static HashSet<string> InstanceExtensions()
    {
        var all = new VkExtensionProperties[Brutal.VulkanApi.Vulkan.EnumerateInstanceExtensionProperties_Count(default)];
        Brutal.VulkanApi.Vulkan.EnumerateInstanceExtensionProperties_Write(default, all);
        return Names(all);
    }

    static HashSet<string> DeviceExtensions(PhysicalDevice physical)
    {
        var all = new VkExtensionProperties[physical.EnumerateDeviceExtensionProperties_Count(default)];
        physical.EnumerateDeviceExtensionProperties_Write(default, all);
        return Names(all);
    }

    static HashSet<string> Names(VkExtensionProperties[] all)
    {
        var names = new HashSet<string>();
        fixed (VkExtensionProperties* e = all)
            for (int i = 0; i < all.Length; i++) names.Add(System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr) (&e[i])));   // (the name is what it begins with)
        return names;
    }

    static (PhysicalDevice, int) PickDevice(Instance instance, VkSurfaceKHR surface)
    {
        PhysicalDevice best = null;
        int bestFamily = -1, bestScore = int.MinValue;
        foreach (var candidate in instance.PhysicalDevices)
        {
            var properties = candidate.GetProperties();
            if (properties.ApiVersion < (int) VulkanHelpers.Api.VERSION_1_3) continue;
            if (!candidate.SupportsExtension("VK_KHR_swapchain")) continue;
            var families = new VkQueueFamilyProperties[candidate.GetQueueFamilyProperties_Count()];
            candidate.GetQueueFamilyProperties_Write(families);
            for (int i = 0; i < families.Length; i++)
            {
                if ((families[i].QueueFlags & (VkQueueFlags.GraphicsBit | VkQueueFlags.ComputeBit)) != (VkQueueFlags.GraphicsBit | VkQueueFlags.ComputeBit)) continue;
                if (!candidate.GetSurfaceSupportKHR(i, surface)) continue;
                int score = properties.DeviceType switch
                {
                    VkPhysicalDeviceType.DiscreteGpu => 3,
                    VkPhysicalDeviceType.IntegratedGpu => 2,
                    _ => 1,
                };
                if (score > bestScore) { best = candidate; bestFamily = i; bestScore = score; }
                break;
            }
        }
        if (best == null) throw new NoSuitableGraphicsDeviceException("No Vulkan 1.3 device can draw to the window.");
        return (best, bestFamily);
    }

    #region Swapchain

    void CreateSwapchain()
    {
        var old = swapchain;
        var capabilities = physical.GetSurfaceCapabilitiesKHR(surface);
        var extent = SurfaceExtent(capabilities);
        if (extent.Width == 0 || extent.Height == 0)
        {
            // Minimized: keep the old swapchain (or none) until the window has a size again.
            swapchainStale = true;
            return;
        }

        int count = Math.Max(capabilities.MinImageCount, 3);
        if (capabilities.MaxImageCount > 0) count = Math.Min(count, capabilities.MaxImageCount);

        Span<VkSurfaceFormatKHR> formats = stackalloc VkSurfaceFormatKHR[physical.GetSurfaceFormatsKHR_Count(surface)];
        physical.GetSurfaceFormatsKHR_Write(surface, formats);
        var chosen = formats[0];
        foreach (var f in formats)
            if (f.Format is VkFormat.B8G8R8A8UNorm or VkFormat.R8G8B8A8UNorm) { chosen = f; break; }

        Span<VkPresentModeKHR> modes = stackalloc VkPresentModeKHR[physical.GetSurfacePresentModesKHR_Count(surface)];
        physical.GetSurfacePresentModesKHR_Write(surface, modes);
        var mode = VkPresentModeKHR.FifoKHR;
        if (presentInterval == PresentInterval.Immediate)
        {
            if (modes.Contains(VkPresentModeKHR.MailboxKHR)) mode = VkPresentModeKHR.MailboxKHR;
            else if (modes.Contains(VkPresentModeKHR.ImmediateKHR)) mode = VkPresentModeKHR.ImmediateKHR;
        }

        var composite = (capabilities.SupportedCompositeAlpha & VkCompositeAlphaFlagsKHR.OpaqueBitKHR) != 0
            ? VkCompositeAlphaFlagsKHR.OpaqueBitKHR : VkCompositeAlphaFlagsKHR.InheritBitKHR;
        // Full screen is a window the size of the desktop. Left to itself a Windows driver may take the whole display for such a window,
        // and give it back and take it again at each minimize and restore: a game that hangs in there takes the desktop with it.
        var shared = new VkSurfaceFullScreenExclusiveInfoEXT { FullScreenExclusive = VkFullScreenExclusiveEXT.DisallowedEXT };
        swapchain = device.CreateSwapchainKHR(new VkSwapchainCreateInfoKHR
        {
            Next = fullScreenControl ? &shared : null,
            Surface = surface,
            MinImageCount = count,
            ImageFormat = chosen.Format,
            ImageColorSpace = chosen.ColorSpace,
            ImageExtent = extent,
            ImageArrayLayers = 1,
            ImageUsage = VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit,
            ImageSharingMode = VkSharingMode.Exclusive,
            // A phone held sideways says how its panel is turned. The game's picture is upright, so the system turns it.
            PreTransform = (capabilities.SupportedTransforms & VkSurfaceTransformFlagsKHR.IdentityBitKHR) != 0
                ? VkSurfaceTransformFlagsKHR.IdentityBitKHR : capabilities.CurrentTransform,
            CompositeAlpha = composite,
            PresentMode = mode,
            Clipped = true,
            OldSwapchain = old,
        }, null);
        if (!old.IsNull()) device.DestroySwapchainKHR(old, null);
        foreach (var s in presentReady) device.DestroySemaphore(s, null);

        swapImages = new VkImage[device.GetSwapchainImagesKHR_Count(swapchain)];
        device.GetSwapchainImagesKHR_Write(swapchain, swapImages);
        presentReady = new VkSemaphore[swapImages.Length];
        for (int i = 0; i < presentReady.Length; i++) presentReady[i] = device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
        swapExtent = extent;
        swapFormat = chosen.Format;
        swapchainStale = false;
    }

    /// <summary>The size a swapchain for the surface would have now; 0x0 while the window is minimized.</summary>
    VkExtent2D SurfaceExtent(in VkSurfaceCapabilitiesKHR capabilities)
    {
        var extent = capabilities.CurrentExtent;
        if (extent.Width == -1 || extent.Width == 0)
        {
            var (w, h) = SdlVulkan.DrawableSize(window);
            extent = new VkExtent2D(
                Math.Clamp(w, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width),
                Math.Clamp(h, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height));
        }
        return extent;
    }

    void RecreateSwapchain()
    {
        try
        {
            if (!surfaceLost || RenewSurface()) RebuildSwapchain();
        }
        catch (VkResultError e) when (e.Result == VkResult.ErrorSurfaceLostKHR)
        {
            // Gone while it was asked about: a new one the next frame.
            surfaceLost = swapchainStale = true;
        }
    }

    /// <summary>
    /// The window is about to have, or has, another surface below it (Android gives a game back from the background a new one):
    /// the next frame makes its own anew.
    /// </summary>
    public void LoseSurface()
    {
        lock (sync) surfaceLost = swapchainStale = true;
    }

    /// <summary>A new surface for the window. False while the window cannot have one, as in the background: nothing is presented then.</summary>
    bool RenewSurface()
    {
        WaitIdle();
        MarkSubmittedComplete();
        foreach (var s in presentReady) device.DestroySemaphore(s, null);
        presentReady = [];
        swapImages = [];
        if (!swapchain.IsNull()) device.DestroySwapchainKHR(swapchain, null);
        swapchain = default;
        if (!surface.IsNull()) instance.DestroySurfaceKHR(surface, null);
        surface = default;
        swapchainStale = true;
        try
        {
            surface = new VkSurfaceKHR((nint) SdlVulkan.CreateSurface(window, instance.VkHandle));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        if (!physical.GetSurfaceSupportKHR(queueFamily, surface)) throw new NoSuitableGraphicsDeviceException("The GPU cannot draw to the window's new surface.");
        surfaceLost = false;
        return true;
    }

    void RebuildSwapchain()
    {
        // Minimized: there is nothing to build, so don't stall the GPU for it every frame either.
        // Keep the swapchain marked stale; presenting is skipped until the window has a size again.
        var extent = SurfaceExtent(physical.GetSurfaceCapabilitiesKHR(surface));
        if (extent.Width == 0 || extent.Height == 0)
        {
            swapchainStale = true;
            return;
        }
        WaitIdle();
        MarkSubmittedComplete();
        CreateSwapchain();
    }

    public void GetDrawableSize(out int w, out int h) => (w, h) = SdlVulkan.DrawableSize(window);

    #endregion

    #region Backbuffer

    void CreateBackbuffer(ref Gpu.PresentationParameters parameters)
    {
        int w = Math.Max(1, parameters.backBufferWidth), h = Math.Max(1, parameters.backBufferHeight);
        backbuffer = new GpuTexture(this, GpuTexture.Kind.Texture2D, parameters.backBufferFormat, w, h, 1, 1, true);
        int samples = parameters.multiSampleCount;
        backbufferMsaa = samples > 1 ? new GpuRenderbuffer(this, w, h, Formats.Surface(parameters.backBufferFormat), samples, false) : null;
        backbufferDepth = parameters.depthStencilFormat != Microsoft.Xna.Framework.Graphics.DepthFormat.None
            ? new GpuRenderbuffer(this, w, h, ResolveDepthFormat(parameters.depthStencilFormat), Math.Max(1, samples), true)
            : null;
        backbufferParameters = new BackbufferInfo(w, h, parameters.backBufferFormat, parameters.depthStencilFormat, samples);
    }

    void DestroyBackbuffer()
    {
        backbuffer?.Destroy();
        backbufferMsaa?.Destroy();
        backbufferDepth?.Destroy();
        backbuffer = null; backbufferMsaa = null; backbufferDepth = null;
    }

    public void ResetBackbuffer(ref Gpu.PresentationParameters parameters)
    {
        EndRendering();
        bool rebind = boundToBackbuffer;
        // Hand the old backbuffer back before it goes: releasing it after Destroy would record a barrier on a null image.
        if (rebind) ReleaseTargets();
        DestroyBackbuffer();
        presentInterval = parameters.presentationInterval;
        CreateBackbuffer(ref parameters);
        swapchainStale = true;
        if (rebind) BindBackbuffer();
    }

    public void GetBackbufferSize(out int w, out int h) { w = backbufferParameters.Width; h = backbufferParameters.Height; }
    public SurfaceFormat BackbufferFormat => backbufferParameters.Format;
    public Microsoft.Xna.Framework.Graphics.DepthFormat BackbufferDepthFormat => backbufferParameters.DepthFormat;
    public int BackbufferMultiSampleCount => backbufferParameters.Samples;

    /// <summary>The depth format a <see cref="Microsoft.Xna.Framework.Graphics.DepthFormat"/> asks for, on what this GPU supports.</summary>
    internal VkFormat ResolveDepthFormat(Microsoft.Xna.Framework.Graphics.DepthFormat format)
    {
        VkFormat[] candidates = format switch
        {
            Microsoft.Xna.Framework.Graphics.DepthFormat.Depth16 => [VkFormat.D16UNorm, VkFormat.D32SFloat],
            Microsoft.Xna.Framework.Graphics.DepthFormat.Depth24 => [VkFormat.X8D24UNormPack32, VkFormat.D32SFloat, VkFormat.D24UNormS8UInt],
            _ => [VkFormat.D24UNormS8UInt, VkFormat.D32SFloatS8UInt],
        };
        foreach (var c in candidates)
            if ((physical.GetFormatProperties(c).OptimalTilingFeatures & VkFormatFeatureFlags.DepthStencilAttachmentBit) != 0)
                return c;
        throw new NotSupportedException("No depth format for " + format);
    }

    #endregion

    #region Frames

    void BeginFrame()
    {
        var f = frame;
        if (f.Pending)
        {
            WaitFence(f.Fence);
            device.ResetFences(new ReadOnlySpan<VkFence>(ref f.Fence));
            f.Pending = false;
            completedSerial = Math.Max(completedSerial, f.Serial);
        }
        Recycle(f);
        // Each chunk belongs to one frame: a chunk left half used by the frame before stays in that frame's list only, so
        // writing on into it here would let that frame's fence free it (and the next frame reuse it) while this frame's
        // draws still read it. Seen as skinned bodies stretched for a frame where many draws ran (a shootout).
        lock (sync) activeChunk = null;
        device.ResetCommandPool(f.Pool, VkCommandPoolResetFlags.None);
        ResetSetPools(f);
        f.Upload.Begin(new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit });
        f.Main.Begin(new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit });
        uploadsRecorded = false;
        // Uploads wait for every earlier use of what they write: one barrier at the top of the upload buffer.
        FullBarrier(f.Upload);
        ResetCommandState();
        PipelineCacheFrame();
    }

    /// <summary>Frees what the GPU finished with and returns the frame's ring chunks.</summary>
    void Recycle(Frame f)
    {
        foreach (var g in f.Garbage) Destroy(g);
        f.Garbage.Clear();
        foreach (var c in f.Chunks) ReleaseChunk(c);
        f.Chunks.Clear();
    }

    /// <summary>Ends the upload buffer with a barrier that makes its writes visible to the frame's work.</summary>
    void CloseUploads(CommandBuffer upload)
    {
        FullBarrier(upload);
        upload.End();
    }

    static void FullBarrier(CommandBuffer cmd)
    {
        var barrier = new VkMemoryBarrier2
        {
            SrcStageMask = VkPipelineStageFlags2.AllCommandsBit,
            SrcAccessMask = VkAccessFlags2.MemoryWriteBit,
            DstStageMask = VkPipelineStageFlags2.AllCommandsBit,
            DstAccessMask = VkAccessFlags2.MemoryReadBit | VkAccessFlags2.MemoryWriteBit,
        };
        cmd.PipelineBarrier2(new VkDependencyInfo { MemoryBarrierCount = 1, MemoryBarriers = &barrier });
    }

    /// <summary>
    /// Runs everything recorded so far and waits for it, then starts recording again in the same frame: for reads
    /// back to the CPU and for staging that has grown past its budget. Bound targets stay bound.
    /// </summary>
    public void Flush()
    {
        EndRendering();
        var f = frame;
        SuspendQueries();
        CloseUploads(f.Upload);
        f.Main.End();
        Submit(f, waitAcquire: false, imageIndex: -1);
        WaitFence(f.Fence);
        device.ResetFences(new ReadOnlySpan<VkFence>(ref f.Fence));
        f.Pending = false;
        MarkSubmittedComplete();
        completedSerial = recordingSerial;   // (this frame's too: it was submitted and waited for just now)
        recordingSerial++;
        BeginFrame();
        ResumeQueries();
    }

    /// <summary>
    /// The GPU is idle: every frame handed to it is finished. The one being recorded is not: a swapchain is rebuilt inside a present,
    /// before that frame's submit, and counting it as finished let the next frame write over buffers the GPU was still reading.
    /// </summary>
    void MarkSubmittedComplete()
    {
        completedSerial = recordingSerial - 1;
        foreach (var other in frames)
        {
            if (other.Pending && other != frame)
            {
                WaitFence(other.Fence);
                device.ResetFences(new ReadOnlySpan<VkFence>(ref other.Fence));
                other.Pending = false;
                Recycle(other);
            }
        }
    }

    void Submit(Frame f, bool waitAcquire, int imageIndex)
    {
        var buffers = stackalloc VkCommandBufferSubmitInfo[2];
        buffers[0] = new VkCommandBufferSubmitInfo { CommandBuffer = f.Upload };
        buffers[1] = new VkCommandBufferSubmitInfo { CommandBuffer = f.Main };
        var wait = new VkSemaphoreSubmitInfo { Semaphore = f.Acquired, StageMask = VkPipelineStageFlags2.AllTransferBit };
        var signal = imageIndex >= 0
            ? new VkSemaphoreSubmitInfo { Semaphore = presentReady[imageIndex], StageMask = VkPipelineStageFlags2.AllCommandsBit }
            : default;
        var submit = new VkSubmitInfo2
        {
            CommandBufferInfoCount = 2,
            CommandBufferInfos = buffers,
            WaitSemaphoreInfoCount = waitAcquire ? 1 : 0,
            WaitSemaphoreInfos = waitAcquire ? &wait : null,
            SignalSemaphoreInfoCount = imageIndex >= 0 ? 1 : 0,
            SignalSemaphoreInfos = imageIndex >= 0 ? &signal : null,
        };
        queue.Submit2(new Span<VkSubmitInfo2>(&submit, 1), f.Fence);
        f.Pending = true;
        f.Serial = recordingSerial;
    }

    public void SwapBuffers(Rectangle? source, Rectangle? destination)
    {
        EndRendering();
        var f = frame;
        if (swapchainStale || surfaceLost || swapchain.IsNull()) RecreateSwapchain();

        int imageIndex = -1;
        if (!swapchainStale)
        {
            // When no image is acquired (imageIndex stays -1), f.Acquired is left unsignaled and the submit below
            // neither waits on it nor signals a present semaphore, so the frame's semaphores stay balanced.
            var acquired = AcquireImage(f.Acquired, out imageIndex);
            if (Rebuild(acquired))
            {
                RecreateSwapchain();
                if (!swapchainStale)
                {
                    acquired = AcquireImage(f.Acquired, out imageIndex);
                    Rebuild(acquired);
                }
            }
            // No image came in time (seen as a dead game when this waited without end): not shown, and a new swapchain the next frame.
            if (acquired is VkResult.SuboptimalKHR or VkResult.Timeout) swapchainStale = true;
        }

        if (imageIndex >= 0) BlitToSwapchain(f.Main, swapImages[imageIndex], source, destination);

        SuspendQueries();
        CloseUploads(f.Upload);
        f.Main.End();
        Submit(f, waitAcquire: imageIndex >= 0, imageIndex);

        if (imageIndex >= 0)
        {
            var sc = swapchain;
            var ready = presentReady[imageIndex];
            var info = new VkPresentInfoKHR
            {
                WaitSemaphoreCount = 1,
                WaitSemaphores = &ready,
                SwapchainCount = 1,
                Swapchains = &sc,
                ImageIndices = &imageIndex,
            };
            // Called through the function table: Brutal's Queue.PresentKHR throws on VK_ERROR_OUT_OF_DATE_KHR,
            // which is a normal result here (minimize, restore, resize). On out-of-date the present's semaphore
            // wait still executes, so presentReady[imageIndex] is free again once the swapchain is rebuilt.
            var presented = queue.PInvoke.vkQueuePresentKHR.Invoke(queue.Handle, &info);
            if (presented == VkResult.SuboptimalKHR) swapchainStale = true;
            else if (!Rebuild(presented) && presented != VkResult.Success) ThrowVk(presented, "vkQueuePresentKHR");
        }

        recordingSerial++;
        frameIndex = (frameIndex + 1) % FramesInFlight;
        BeginFrame();
        ResumeQueries();
    }

    /// <summary>Whether <paramref name="result"/> says the swapchain, or the surface below it, is of no more use; marks it so.</summary>
    bool Rebuild(VkResult result)
    {
        if (result == VkResult.ErrorSurfaceLostKHR) surfaceLost = true;
        else if (result is not (VkResult.ErrorOutOfDateKHR or VkResult.ErrorFullScreenExclusiveModeLostEXT)) return false;
        return swapchainStale = true;
    }

    /// <summary>
    /// Acquires the next swapchain image, signalling <paramref name="signal"/>. Returns Success or SuboptimalKHR with an index,
    /// or ErrorOutOfDateKHR, ErrorSurfaceLostKHR, Timeout (and every other non-error result) with -1, in which case nothing is signalled.
    /// Other errors throw.
    /// </summary>
    VkResult AcquireImage(VkSemaphore signal, out int imageIndex)
    {
        // Through the function table: Brutal's AcquireNextImageKHR throws on VK_ERROR_OUT_OF_DATE_KHR.
        // In slices, as every wait (VulkanDevice.Waits): one that times out has signalled nothing and can be asked again.
        int index = -1;
        VkResult result;
        for (int waited = 0; ; )
        {
            result = device.PInvoke.vkAcquireNextImageKHR.Invoke(device.Handle, swapchain, (nint) WaitSlice * 1_000_000, signal, VkFence.NullHandle, &index);
            if (result != VkResult.Timeout || (waited += WaitSlice) >= AcquireLimit) break;
            AnswerWindow();
        }
        if (result is VkResult.Success or VkResult.SuboptimalKHR)
        {
            imageIndex = index;
            return result;
        }
        imageIndex = -1;
        if (result is VkResult.ErrorOutOfDateKHR or VkResult.ErrorSurfaceLostKHR or VkResult.ErrorFullScreenExclusiveModeLostEXT or VkResult.Timeout or VkResult.NotReady) return result;
        ThrowVk(result, "vkAcquireNextImageKHR");
        return result;
    }

    static void ThrowVk(VkResult result, string call) => throw new VkResultError(result, $"Vulkan call to {call} failed with error: {result}");

    void BlitToSwapchain(CommandBuffer cmd, VkImage target, Rectangle? source, Rectangle? destination)
    {
        var src = source ?? new Rectangle(0, 0, backbuffer.Width, backbuffer.Height);
        var dst = destination ?? new Rectangle(0, 0, swapExtent.Width, swapExtent.Height);
        backbuffer.Transition(cmd, 0, 1, 0, 1, VkImageLayout.TransferSrcOptimal);
        ImageBarrier(cmd, target, VkImageAspectFlags.ColorBit, 0, 1, 0, 1, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal);
        var clear = new VkClearColorValue { Float32 = new Brutal.Numerics.float4(0, 0, 0, 1) };
        var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 };
        if (dst.X != 0 || dst.Y != 0 || dst.Width != swapExtent.Width || dst.Height != swapExtent.Height)
            cmd.ClearColorImage(target, VkImageLayout.TransferDstOptimal, &clear, new ReadOnlySpan<VkImageSubresourceRange>(&range, 1));
        var blit = new VkImageBlit
        {
            SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
            DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
        };
        blit.SrcOffsets[0] = new VkOffset3D { X = src.X, Y = src.Y };
        blit.SrcOffsets[1] = new VkOffset3D { X = src.Right, Y = src.Bottom, Z = 1 };
        blit.DstOffsets[0] = new VkOffset3D { X = dst.X, Y = dst.Y };
        blit.DstOffsets[1] = new VkOffset3D { X = dst.Right, Y = dst.Bottom, Z = 1 };
        cmd.BlitImage(backbuffer.Image, VkImageLayout.TransferSrcOptimal, target, VkImageLayout.TransferDstOptimal,
            new ReadOnlySpan<VkImageBlit>(&blit, 1), VkFilter.Linear);
        ImageBarrier(cmd, target, VkImageAspectFlags.ColorBit, 0, 1, 0, 1, VkImageLayout.TransferDstOptimal, VkImageLayout.PresentSrcKHR);
        backbuffer.Transition(cmd, 0, 1, 0, 1, boundToBackbuffer ? VkImageLayout.ColorAttachmentOptimal : VkImageLayout.ShaderReadOnlyOptimal);
    }

    #endregion

    #region Barriers

    internal static void ImageBarrier(CommandBuffer cmd, VkImage image, VkImageAspectFlags aspect, int baseLevel, int levels,
        int baseLayer, int layers, VkImageLayout from, VkImageLayout to)
    {
        var barrier = new VkImageMemoryBarrier2
        {
            SrcStageMask = VkPipelineStageFlags2.AllCommandsBit,
            SrcAccessMask = VkAccessFlags2.MemoryWriteBit,
            DstStageMask = VkPipelineStageFlags2.AllCommandsBit,
            DstAccessMask = VkAccessFlags2.MemoryReadBit | VkAccessFlags2.MemoryWriteBit,
            OldLayout = from,
            NewLayout = to,
            SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
            DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
            Image = image,
            SubresourceRange = new VkImageSubresourceRange
            {
                AspectMask = aspect,
                BaseMipLevel = baseLevel,
                LevelCount = levels,
                BaseArrayLayer = baseLayer,
                LayerCount = layers,
            },
        };
        cmd.PipelineBarrier2(new VkDependencyInfo { ImageMemoryBarrierCount = 1, ImageMemoryBarriers = &barrier });
    }

    #endregion

    #region Garbage

    /// <summary>A Vulkan object freed once the GPU has finished the frame that last used it.</summary>
    internal struct Garbage
    {
        public VkBuffer Buffer;
        public VkImage Image;
        public VmaAllocation Allocation;
        public VkImageView View;
        public VkImageView[] Views;
        public VkQueryPool QueryPool;
    }

    internal void Defer(Garbage garbage) => frame.Garbage.Add(garbage);

    void Destroy(Garbage g)
    {
        if (g.Views != null) foreach (var v in g.Views) if (!v.IsNull()) device.DestroyImageView(v, null);
        if (!g.View.IsNull()) device.DestroyImageView(g.View, null);
        if (!g.Buffer.IsNull()) allocator.DestroyBuffer(g.Buffer, g.Allocation);
        if (!g.Image.IsNull()) allocator.DestroyImage(g.Image, g.Allocation);
        if (!g.QueryPool.IsNull()) device.DestroyQueryPool(g.QueryPool, null);
    }

    #endregion

    public void Dispose()
    {
        if (current != this) return;
        try
        {
            WaitIdle();
        }
        catch (TimeoutException)
        {
            // The GPU still holds everything, and destroying what it holds could hang in the driver again: the end of the process frees it.
            self.Free();
            current = null;
            return;
        }
        MarkSubmittedComplete();
        foreach (var f in frames)
        {
            Recycle(f);
            device.DestroyFence(f.Fence, null);
            device.DestroySemaphore(f.Acquired, null);
            device.DestroyCommandPool(f.Pool, null);
            foreach (var pool in f.SetPools) device.DestroyDescriptorPool(pool.Pool, null);
        }
        DestroyBackbuffer();
        DestroyDefaults();
        DestroyPipelines();
        DestroyTextureTable();
        DestroyPipelineCache();
        DestroyRing();
        foreach (var s in presentReady) device.DestroySemaphore(s, null);
        if (!swapchain.IsNull()) device.DestroySwapchainKHR(swapchain, null);
        instance.DestroySurfaceKHR(surface, null);
        device.DestroyVmaAllocator(allocator);
        device.Dispose();
        instance.Dispose();
        self.Free();
        current = null;
    }
}
