using System.Runtime.CompilerServices;

namespace CodexEngine.Diagnostics;

/// <summary>
/// Pools and caches growing to the busiest moment, counted where it happens (main thread) with the bytes it took, so that a check
/// of "a frame allocates nothing once warm" can allow them as measured. Around the line that grows:
/// <code>long before = GC.GetAllocatedBytesForCurrentThread(); Array.Resize(ref items, n); PoolGrowth.Since(before);</code>
/// Each growth is bounded by what a scene can hold at once; none may take more than its budget: <see cref="Most"/>, or what its
/// site states from what it makes. One over budget is counted in <see cref="Over"/>, so a <c>new</c> per use or a one-off bake
/// hidden behind a pool's growth shows.
/// </summary>
public static class PoolGrowth
{
    /// <summary>The most one growth with no budget of its own may take.</summary>
    public const long Most = 1 << 20;
    public static int Count, Over;
    public static long Bytes, Largest;
    /// <summary>Where the largest growth (since <see cref="Largest"/> was last reset) and the last one over budget were
    /// (the site's file and member: kept as given, no string made in a frame), and that one's bytes and budget.</summary>
    public static string LargestFile = "", LargestMember = "", OverFile = "", OverMember = "";
    public static long OverBytes, OverBudget;
    public static string Site(string file, string member) => Path.GetFileNameWithoutExtension(file) + "." + member;
    /// <summary>What was made on worker threads for a cache bounded by the content, and what that took there: not the main thread's,
    /// so no part of a frame, reported beside it.</summary>
    public static int OnWorkers;
    public static long WorkerBytes;

    // The last growths' ends (the thread's allocated bytes then) and sizes, for the nested ones.
    static readonly long[] RecentEnds = new long[8], Recent = new long[8];
    static int next;

    /// <summary>Counts what this thread (the main thread) allocated since <paramref name="before"/> (<c>GC.GetAllocatedBytesForCurrentThread</c>)
    /// against <paramref name="budget"/>.</summary>
    public static void Since(long before, long budget = Most,
        [CallerFilePath] string file = "", [CallerMemberName] string member = "")
    {
        long now = GC.GetAllocatedBytesForCurrentThread(), bytes = now - before;
        // (a growth inside this one, e.g. an entity table resized while a copy is made, is counted once, by its own site)
        for (int k = 0; k < Recent.Length; k++) if (RecentEnds[k] > before) bytes -= Recent[k];
        RecentEnds[next] = now; Recent[next] = bytes; next = (next + 1) % Recent.Length;
        Count++;
        Bytes += bytes;
        if (bytes > Largest) { Largest = bytes; LargestFile = file; LargestMember = member; }
        if (bytes > budget) { Over++; OverFile = file; OverMember = member; OverBytes = bytes; OverBudget = budget; }
    }

    /// <summary>Something made on a worker, <paramref name="bytes"/> allocated there.</summary>
    public static void OnWorker(long bytes)
    {
        Interlocked.Increment(ref OnWorkers);
        Interlocked.Add(ref WorkerBytes, bytes);
    }
}
