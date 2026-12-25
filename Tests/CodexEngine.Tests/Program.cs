using System.Diagnostics;
using System.Reflection;

namespace CodexEngine.Tests;

/// <summary>Marks a public static method with no parameters as a test.</summary>
[AttributeUsage(AttributeTargets.Method)]
sealed class TestAttribute : Attribute
{
    /// <summary>It opens a graphics device: only a run with --gpu includes it.</summary>
    public bool Gpu { get; init; }
}

sealed class TestFailure(string message) : Exception(message);

static class Check
{
    public static void That(bool condition, string what)
    {
        if (!condition) throw new TestFailure(what);
    }

    public static void Near(float actual, float expected, float tolerance, string what)
    {
        if (!(MathF.Abs(actual - expected) <= tolerance)) throw new TestFailure($"{what}: {actual} (expected {expected} ± {tolerance})");
    }
}

static class Program
{
    static int Main(string[] args)
    {
        bool gpu = args.Contains("--gpu");
        args = [.. args.Where(a => a != "--gpu")];
        // [filter] [--gpu] [--shard i/n]: shard i (from 1) of n takes every n-th test, so n processes run the suite side by side.
        int shard = 0, shards = 1, at = Array.IndexOf(args, "--shard");
        if (at >= 0)
        {
            var parts = at + 1 < args.Length ? args[at + 1].Split('/') : [];
            if (parts.Length != 2 || !int.TryParse(parts[0], out shard) || !int.TryParse(parts[1], out shards) || shard < 1 || shard > shards)
            {
                Console.Error.WriteLine("--shard takes i/n with 1 <= i <= n");
                return 2;
            }
            shard--;
            args = [.. args[..at], .. args[(at + 2)..]];
        }
        string filter = args.Length > 0 ? args[0] : null;
        var tests = typeof(Program).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() is { } test && (gpu || !test.Gpu))
            .Where(m => filter == null || (m.DeclaringType!.Name + "." + m.Name).Contains(filter, StringComparison.OrdinalIgnoreCase))
            // (the benchmarks take their time and prove nothing by passing: only a filter that names them runs them)
            .Where(m => !m.Name.StartsWith("Bench") || filter != null && filter.Contains("Bench", StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.DeclaringType!.Name, StringComparer.Ordinal).ThenBy(m => m.MetadataToken)
            .Where((_, i) => i % shards == shard)
            .ToList();
        int failed = 0;
        foreach (var test in tests)
        {
            string name = test.DeclaringType!.Name + "." + test.Name;
            var clock = Stopwatch.StartNew();
            try
            {
                test.Invoke(null, null);
                Console.WriteLine($"PASS {name} ({clock.ElapsedMilliseconds} ms)");
            }
            catch (TargetInvocationException e)
            {
                failed++;
                Console.WriteLine($"FAIL {name}: {(e.InnerException is TestFailure f ? f.Message : e.InnerException?.ToString())}");
            }
        }
        Console.WriteLine($"{tests.Count - failed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}
