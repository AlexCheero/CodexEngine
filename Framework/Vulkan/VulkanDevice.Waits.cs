using System;
using System.Threading;
using System.Threading.Tasks;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using SDL3;

namespace CodexEngine.Framework.Vulkan;

// Waiting for the GPU. The thread that waits is as a rule the window's own, and a driver that is minimizing or restoring the window may
// need an answer from it before the GPU goes on: a wait without end there is a game that hangs for good. So every wait goes in slices,
// the window's messages are let through between them, and one that gets nowhere ends in an error that says so.
internal sealed unsafe partial class VulkanDevice
{
    /// <summary>One slice of a wait (milliseconds). A wait that ends within the first, as nearly all do, costs what a plain one does.</summary>
    const int WaitSlice = 100;
    /// <summary>
    /// The longest wait for the GPU (milliseconds), far beyond any real work. Counted in slices, not by the clock: a PC that slept meanwhile
    /// has used up one slice.
    /// </summary>
    const int WaitLimit = 30_000;

    /// <summary>A wait went past <see cref="WaitLimit"/>: the GPU is given up, and nothing waits for it again.</summary>
    bool stuck;

    /// <summary>The window's messages are being let through inside a wait: a paint among them must not draw.</summary>
    public static bool AnsweringWindow { get; private set; }

    /// <summary>Waits until the GPU has signalled <paramref name="fence"/>; the fence stays signalled.</summary>
    void WaitFence(VkFence fence)
    {
        if (stuck || !Signalled(fence, WaitLimit)) GiveUp("a submitted frame");
    }

    /// <summary>Waits for <paramref name="fence"/>, at most <paramref name="limit"/> milliseconds. False when it was not signalled by then.</summary>
    bool Signalled(VkFence fence, int limit)
    {
        for (int waited = 0; waited < limit; waited += WaitSlice)
        {
            // (Timeout is a result, not an error: the binding throws only for errors, such as a lost device)
            if (device.WaitForFences(new ReadOnlySpan<VkFence>(ref fence), true, (nint) WaitSlice * 1_000_000) == VkResult.Success) return true;
            AnswerWindow();
        }
        return false;
    }

    /// <summary>
    /// Waits until the GPU has nothing left to do, presents included. Vulkan's own call for it has no limit, so it runs on a thread of its
    /// own; the caller waits here all the while, so nothing else uses the queue. For rare events only: a new swapchain, the end.
    /// </summary>
    void WaitIdle()
    {
        foreach (var f in frames)
            if (f.Pending) WaitFence(f.Fence);
        if (stuck) GiveUp("the queue");
        var idle = Task.Factory.StartNew(() => device.WaitIdle(), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var tasks = new[] { idle };
        for (int waited = 0; waited < WaitLimit; waited += WaitSlice)
        {
            if (Task.WaitAny(tasks, WaitSlice) == 0)
            {
                idle.GetAwaiter().GetResult();   // (throws what the call threw, as it was)
                return;
            }
            AnswerWindow();
        }
        GiveUp("the queue");
    }

    void GiveUp(string what)
    {
        stuck = true;
        throw new TimeoutException($"The GPU did not finish {what} within {WaitLimit / 1000} s. The graphics driver hangs; the game cannot go on.");
    }

    /// <summary>Lets the window answer the system and the driver. What arrives for the game stays queued for its next tick.</summary>
    static void AnswerWindow()
    {
        if (AnsweringWindow || !SDL.SDL_IsMainThread()) return;
        AnsweringWindow = true;
        try { SDL.SDL_PumpEvents(); }
        finally { AnsweringWindow = false; }
    }
}
