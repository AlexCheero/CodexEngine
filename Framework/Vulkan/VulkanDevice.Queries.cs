using System;
using System.Collections.Generic;
using Brutal.VulkanApi;

namespace CodexEngine.Framework.Vulkan;

/// <summary>
/// An occlusion query: the samples that passed the depth and stencil tests between Begin and End.
/// A measurement may cross a submit (a <see cref="VulkanDevice.Flush"/> or a frame end) while it is open: it is then ended
/// there and resumed in the next slot of the pool, and the result sums the slots.
/// </summary>
internal sealed class GpuQuery
{
    /// <summary>Slots in the pool: one per submit a single measurement may span.</summary>
    public const int Slots = 8;
    public VkQueryPool Pool;
    /// <summary>The slot being written (while active) or last written.</summary>
    public int Slot = -1;
    /// <summary>Slots holding the current measurement, from <see cref="FirstSlot"/>.</summary>
    public int FirstSlot, SlotCount;
    /// <summary>The serial of the commands that last wrote a slot of the measurement.</summary>
    public long Serial;
    public bool Active, HasResult;
    /// <summary>A slot is begun in the command buffer being recorded.</summary>
    public bool Open;
    public ulong Result;
}

internal sealed unsafe partial class VulkanDevice
{
    readonly List<GpuQuery> activeQueries = [];

    public GpuQuery CreateQuery() => new()
    {
        Pool = device.CreateQueryPool(new VkQueryPoolCreateInfo { QueryType = VkQueryType.Occlusion, QueryCount = GpuQuery.Slots }, null),
    };

    public void DestroyQuery(GpuQuery q)
    {
        if (q.Active) EndQuery(q);
        frame.Garbage.Add(new Garbage { QueryPool = q.Pool });
        q.Pool = default;
    }

    public void BeginQuery(GpuQuery q)
    {
        if (q.Active) return;
        q.Active = true;
        q.HasResult = false;
        q.Result = 0;
        q.FirstSlot = (q.Slot + 1) % GpuQuery.Slots;
        q.SlotCount = 0;
        activeQueries.Add(q);
        // Queries stay outside render pass instances: one begun inside a pass would have to end in that same pass.
        EndRendering();
        StartSlot(q);
    }

    public void EndQuery(GpuQuery q)
    {
        if (!q.Active) return;
        EndRendering();
        if (q.Open) frame.Main.EndQuery(q.Pool, q.Slot);
        q.Open = false;
        q.Serial = recordingSerial;
        q.Active = false;
        activeQueries.Remove(q);
    }

    void StartSlot(GpuQuery q)
    {
        q.Slot = (q.FirstSlot + q.SlotCount) % GpuQuery.Slots;
        q.SlotCount++;
        // Reset on the queue, ordered after every earlier use of the slot: nothing waits on the CPU.
        var cmd = frame.Main;
        cmd.ResetQueryPool(q.Pool, q.Slot, 1);
        cmd.BeginQuery(q.Pool, q.Slot, occlusionQueryPrecise ? VkQueryControlFlags.PreciseBit : VkQueryControlFlags.None);
        q.Open = true;
        q.Serial = recordingSerial;
    }

    /// <summary>Ends the open measurements before the main command buffer closes (a query cannot cross command buffers).</summary>
    void SuspendQueries()
    {
        foreach (var q in activeQueries)
        {
            if (!q.Open) continue;
            frame.Main.EndQuery(q.Pool, q.Slot);
            q.Open = false;
            q.Serial = recordingSerial;
        }
    }

    /// <summary>Carries the open measurements into the freshly begun command buffer, each in its next slot.</summary>
    void ResumeQueries()
    {
        foreach (var q in activeQueries)
        {
            // A measurement spanning more submits than the pool has slots stops counting there rather than overwrite
            // its own first slot: the result then covers its first Slots submits.
            if (q.SlotCount >= GpuQuery.Slots) continue;
            StartSlot(q);
        }
    }

    public bool QueryComplete(GpuQuery q)
    {
        if (q.Active) return false;
        if (q.HasResult || q.SlotCount == 0) return true;
        if (!SerialComplete(q.Serial)) return false;
        ReadQuery(q);
        return true;
    }

    public ulong QueryPixelCount(GpuQuery q)
    {
        if (q.Active) return 0;
        if (q.HasResult || q.SlotCount == 0) return q.Result;
        WaitSerial(q.Serial);
        ReadQuery(q);
        return q.Result;
    }

    void ReadQuery(GpuQuery q)
    {
        ulong total = 0, value = 0;
        var bytes = new ReadOnlySpan<byte>(&value, sizeof(ulong));
        for (int i = 0; i < q.SlotCount; i++)
        {
            int slot = (q.FirstSlot + i) % GpuQuery.Slots;
            device.GetQueryPoolResults(q.Pool, slot, 1, bytes, (Brutal.ByteSize64) (ulong) sizeof(ulong),
                VkQueryResultFlags._64Bit | VkQueryResultFlags.WaitBit);
            total += value;
        }
        q.Result = total;
        q.HasResult = true;
    }

    /// <summary>Whether the GPU has finished the commands recorded under <paramref name="serial"/>, without waiting.</summary>
    bool SerialComplete(long serial)
    {
        if (serial <= completedSerial) return true;
        if (serial >= recordingSerial) return false;
        foreach (var f in frames)
        {
            // Submits on the one queue finish in order: a signalled later frame means the earlier ones are done too.
            if (f.Pending && f.Serial >= serial && device.GetFenceStatus(f.Fence) == VkResult.Success)
            {
                completedSerial = Math.Max(completedSerial, f.Serial);
                return true;
            }
        }
        return false;
    }

    /// <summary>Blocks until the GPU has finished the commands recorded under <paramref name="serial"/>.</summary>
    void WaitSerial(long serial)
    {
        if (serial <= completedSerial) return;
        if (serial >= recordingSerial)
        {
            Flush();
            return;
        }
        foreach (var f in frames)
        {
            if (f.Pending && f.Serial >= serial)
            {
                // Left pending: BeginFrame waits on the signalled fence again (at once) and resets it.
                device.WaitForFences(new ReadOnlySpan<VkFence>(ref f.Fence), true, -1);
                completedSerial = Math.Max(completedSerial, f.Serial);
                return;
            }
        }
    }
}
