using System.Diagnostics;
using CodexEngine.Navigation;

namespace CodexEngine.Tests;

/// <summary>The integrator against the plain loop its doc describes: every distance the same, whatever the grid's shape.</summary>
static class FlowIntegratorTests
{
    static readonly int[] StepCost = [10, 14, 10, 14, 10, 14, 10, 14];

    // (compiled as the engine's was, so that BenchFlowIntegrator compares the loops)
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    static void Plain(int w, int h, ReadOnlySpan<byte> cost, Span<int> distance, ReadOnlySpan<int> penalty, FlowQueue queue)
    {
        queue.Clear();
        for (int i = 0; i < w * h; i++) if (distance[i] != FlowIntegrator.Unreached && cost[i] != 0) queue.Enqueue(i, distance[i]);
        while (queue.TryDequeue(out int i, out int d))
        {
            if (d != distance[i]) continue;
            int x = i % w, z = i / w;
            for (int k = 0; k < 8; k++)
            {
                int nx = x + FlowDirections.Dx[k], nz = z + FlowDirections.Dz[k];
                if ((uint)nx >= (uint)w || (uint)nz >= (uint)h) continue;
                int j = nz * w + nx;
                byte c = cost[j];
                if (c == 0) continue;
                if ((k & 1) == 1 && (cost[z * w + nx] == 0 || cost[nz * w + x] == 0)) continue;
                int nd = d + StepCost[k] * c + (penalty.IsEmpty ? 0 : penalty[j]);
                if (nd < distance[j]) { distance[j] = nd; queue.Enqueue(j, nd); }
            }
        }
    }

    static (byte[] Cost, int[] Seeds, int[] Penalty) Map(Random random, int w, int h, double blocked)
    {
        var cost = new byte[w * h]; var penalty = new int[w * h]; var seeds = new int[w * h];
        Array.Fill(seeds, FlowIntegrator.Unreached);
        for (int i = 0; i < cost.Length; i++)
        {
            cost[i] = random.NextDouble() < blocked ? (byte)0 : random.Next(4) == 0 ? (byte)random.Next(1, 256) : (byte)1;
            penalty[i] = random.Next(3) == 0 ? random.Next(200) : 0;
        }
        for (int s = 0; s < 3; s++) seeds[random.Next(seeds.Length)] = random.Next(50);
        return (cost, seeds, penalty);
    }

    [Test]
    public static void EveryDistanceIsThePlainLoops()
    {
        var random = new Random(5); var queue = new FlowQueue(); int reached = 0;
        for (int round = 0; round < 600; round++)
        {
            int w = round < 100 ? 1 + round % 4 : random.Next(1, 40), h = round < 100 ? 1 + round / 4 % 4 : random.Next(1, 40);
            var (cost, seeds, penalty) = Map(random, w, h, random.NextDouble() * .5);
            foreach (var price in new[] { null, penalty })
            {
                int[] plain = (int[])seeds.Clone(), fast = (int[])seeds.Clone();
                Plain(w, h, cost, plain, price, queue);
                FlowIntegrator.Integrate(w, h, cost, fast, price, queue);
                Check.That(plain.AsSpan().SequenceEqual(fast), $"round {round}, {w} x {h}, {(price == null ? "no " : "")}penalty");
                reached += plain.Count(d => d != FlowIntegrator.Unreached);
            }
        }
        Check.That(reached > 100_000, $"the maps have ways: {reached} cells reached");
        bool refused = false;
        try { FlowIntegrator.Integrate(4, 4, new byte[15], new int[16]); } catch (ArgumentException) { refused = true; }
        Check.That(refused, "a grid that is too small is refused");
    }

    [Test]
    public static void BenchFlowIntegrator()
    {
        const int size = 96;
        var (cost, seeds, penalty) = Map(new Random(7), size, size, .15); var queue = new FlowQueue(); var distance = new int[size * size];
        foreach (var (name, body) in new (string, Action)[] {
            ("plain loop", () => { seeds.CopyTo(distance, 0); Plain(size, size, cost, distance, default, queue); }),
            ("Integrate", () => { seeds.CopyTo(distance, 0); FlowIntegrator.Integrate(size, size, cost, distance, default, queue); }),
            ("plain loop, penalties", () => { seeds.CopyTo(distance, 0); Plain(size, size, cost, distance, penalty, queue); }),
            ("Integrate, penalties", () => { seeds.CopyTo(distance, 0); FlowIntegrator.Integrate(size, size, cost, distance, penalty, queue); }) })
        {
            for (int round = 0; round < 4; round++) { for (int i = 0; i < 40; i++) body(); Thread.Sleep(120); }
            double best = double.MaxValue;
            for (int i = 0; i < 1000; i++) { long at = Stopwatch.GetTimestamp(); body(); best = Math.Min(best, Stopwatch.GetElapsedTime(at).TotalMicroseconds); }
            Console.WriteLine($"     {name,-26} {best,8:F0} us for {size} x {size} cells");
        }
    }

    /// <summary>The quick loop over the inner cells gives each what the rule for one cell gives, up and down hill, on grids of any shape.</summary>
    [Test]
    public static void DirectionsAreThoseOfEachCell()
    {
        var random = new Random(12);
        for (int round = 0; round < 300; round++)
        {
            int w = random.Next(1, 14), h = random.Next(1, 14);
            // Few distances, so that ties are common, some in blocked cells.
            byte[] cost = [.. Enumerable.Range(0, w * h).Select(_ => (byte)random.Next(4))];
            int[] distance = [.. Enumerable.Range(0, w * h).Select(_ => random.Next(6) is var d && d == 5 ? FlowIntegrator.Unreached : d)];
            var got = new byte[w * h];
            foreach (bool ascend in new[] { false, true })
            {
                FlowIntegrator.Directions(w, h, cost, distance, got, ascend);
                for (int i = 0; i < got.Length; i++) Check.That(got[i] == FlowIntegrator.DirectionAt(w, h, cost, distance, i % w, i / w, ascend), $"round {round}, cell {i % w}, {i / w} of {w} x {h}");
            }
        }
        bool refused = false;
        try { FlowIntegrator.Directions(4, 4, new byte[16], new int[16], new byte[15]); } catch (ArgumentException) { refused = true; }
        Check.That(refused, "a grid too small is refused");
    }
}
