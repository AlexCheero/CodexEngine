using System;
using CodexEngine.Framework.Vulkan;

namespace Microsoft.Xna.Framework.Graphics;

/// <summary>
/// The GPU's time for what is drawn between <see cref="Begin"/> and <see cref="End"/>: from when all before it is done to when it is
/// done itself, so the times of neighbours do not overlap. Read some frames later with <see cref="TryRead"/>, which never waits.
/// On the thread that draws; allocates nothing after it is made. Two of them may stand inside each other.
/// </summary>
public sealed class GpuTimer : GraphicsResource
{
    GpuStamps stamps;

    /// <summary>The GPU can be asked for the time. Where it cannot, a timer measures nothing.</summary>
    public static bool IsSupported(GraphicsDevice device) => Gpu.Device(device.GLDevice).HasTimestamps;

    public GpuTimer(GraphicsDevice graphicsDevice)
    {
        GraphicsDevice = graphicsDevice ?? throw new ArgumentNullException(nameof(graphicsDevice));
        if (IsSupported(graphicsDevice)) stamps = Gpu.Device(graphicsDevice.GLDevice).CreateStamps();
    }

    /// <summary>False when nothing is measured this time: the results of the last eight were not read yet, or there are no timestamps.</summary>
    public bool Begin() => stamps != null && Gpu.Device(GraphicsDevice.GLDevice).BeginStamps(stamps);
    public void End() { if (stamps != null) Gpu.Device(GraphicsDevice.GLDevice).EndStamps(stamps); }

    /// <summary>The oldest measurement not read yet, once the GPU has done it; ask until it says false.</summary>
    public bool TryRead(out double milliseconds)
    {
        milliseconds = 0;
        return stamps != null && Gpu.Device(GraphicsDevice.GLDevice).ReadStamps(stamps, out milliseconds);
    }

    protected override void Dispose(bool disposing)
    {
        if (!IsDisposed && stamps != null)
        {
            VulkanDevice.Current?.DestroyStamps(stamps);
            stamps = null;
        }
        base.Dispose(disposing);
    }
}
