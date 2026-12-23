using System;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace CodexEngine.Framework.Vulkan;

/// <summary>Pairs of GPU timestamps, used round and round: each measurement takes the next pair the GPU is done with.</summary>
internal sealed class GpuStamps
{
    /// <summary>Measurements that can be on their way: two frames in flight, and a frame that is submitted in several parts.</summary>
    public const int Slots = 8;
    public VkQueryPool Pool;
    /// <summary>The submit that wrote a slot's second timestamp; 0: the slot holds nothing to read.</summary>
    public readonly long[] Serials = new long[Slots];
    public int Next, Oldest;
    public bool Open;
}

internal sealed unsafe partial class VulkanDevice
{
    int timestampBits = -1;

    /// <summary>How many bits of a timestamp count on the queue; 0: it has none.</summary>
    int TimestampBits
    {
        get
        {
            if (timestampBits >= 0) return timestampBits;
            var families = new VkQueueFamilyProperties[physical.GetQueueFamilyProperties_Count()];
            physical.GetQueueFamilyProperties_Write(families);
            return timestampBits = (int) families[queueFamily].TimestampValidBits;
        }
    }

    public bool HasTimestamps => TimestampBits > 0 && limits.TimestampPeriod > 0;

    public GpuStamps CreateStamps() => new()
    {
        Pool = device.CreateQueryPool(new VkQueryPoolCreateInfo { QueryType = VkQueryType.Timestamp, QueryCount = GpuStamps.Slots * 2 }, null),
    };

    public void DestroyStamps(GpuStamps s)
    {
        frame.Garbage.Add(new Garbage { QueryPool = s.Pool });
        s.Pool = default;
    }

    /// <summary>False, and nothing measured, when every pair is still on its way.</summary>
    public bool BeginStamps(GpuStamps s)
    {
        if (s.Open || s.Serials[s.Next] != 0) return false;
        // The reset goes with the uploads, which run before the frame's work: it may not stand inside a render pass, and this way none
        // is ended for it. Timestamps may stand inside one.
        lock (sync) frame.Upload.ResetQueryPool(s.Pool, s.Next * 2, 2);
        frame.Main.WriteTimestamp2(VkPipelineStageFlags2.AllCommandsBit, s.Pool, s.Next * 2);
        s.Open = true;
        return true;
    }

    public void EndStamps(GpuStamps s)
    {
        if (!s.Open) return;
        frame.Main.WriteTimestamp2(VkPipelineStageFlags2.AllCommandsBit, s.Pool, s.Next * 2 + 1);
        s.Open = false;
        s.Serials[s.Next] = recordingSerial;
        s.Next = (s.Next + 1) % GpuStamps.Slots;
    }

    /// <summary>The oldest measurement not read yet, when the GPU is done with it. Never waits.</summary>
    public bool ReadStamps(GpuStamps s, out double milliseconds)
    {
        milliseconds = 0;
        long serial = s.Serials[s.Oldest];
        if (serial == 0 || !SerialComplete(serial)) return false;
        ulong* values = stackalloc ulong[2];
        device.GetQueryPoolResults(s.Pool, s.Oldest * 2, 2, new ReadOnlySpan<byte>(values, 2 * sizeof(ulong)), (Brutal.ByteSize64) (ulong) sizeof(ulong), VkQueryResultFlags._64Bit);
        s.Serials[s.Oldest] = 0;
        s.Oldest = (s.Oldest + 1) % GpuStamps.Slots;
        // (the counter may have gone round between the two)
        ulong mask = TimestampBits >= 64 ? ulong.MaxValue : (1ul << TimestampBits) - 1;
        milliseconds = ((values[1] - values[0]) & mask) * (double) limits.TimestampPeriod / 1e6;
        return true;
    }
}
