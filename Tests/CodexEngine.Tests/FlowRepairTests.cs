using CodexEngine.Navigation;

namespace CodexEngine.Tests;

/// <summary>A flow field made again round what changed is the one the whole map gives, to the last bit.</summary>
static class FlowRepairTests
{
    /// <summary>A map with its field, made whole.</summary>
    sealed class Map
    {
        public int W, H, Seed;
        public byte[] Cost, Directions;
        public int[] Distance;

        public Map Integrate()
        {
            Distance = new int[W * H];
            Array.Fill(Distance, FlowIntegrator.Unreached);
            Distance[Seed] = 0;
            FlowIntegrator.Integrate(W, H, Cost, Distance);
            Directions = new byte[W * H];
            FlowIntegrator.Directions(W, H, Cost, Distance, Directions);
            return this;
        }

        public Map Changed(Action<Map> change)
        {
            var now = new Map { W = W, H = H, Seed = Seed, Cost = (byte[])Cost.Clone() };
            change(now);
            return now.Integrate();
        }

        public void Fill(int x0, int z0, int x1, int z1, byte cost) { for (int z = z0; z < z1; z++) for (int x = x0; x < x1; x++) Cost[z * W + x] = cost; }
    }

    static Map Town(Random random, int w, int h)
    {
        var map = new Map { W = w, H = h, Cost = new byte[w * h] };
        byte[] costs = [1, 1, 1, 2, 3, 6, 9, 60, 250];
        Array.Fill(map.Cost, (byte)3);
        for (int i = 0; i < w * h / 60; i++)
        {
            int x = random.Next(w), z = random.Next(h);
            map.Fill(x, z, Math.Min(w, x + 1 + random.Next(9)), Math.Min(h, z + 1 + random.Next(9)), random.Next(3) == 0 ? (byte)0 : costs[random.Next(costs.Length)]);
        }
        map.Seed = random.Next(w * h);
        map.Cost[map.Seed] = 1;
        return map.Integrate();
    }

    static FlowRepair.Result Same(FlowRepair repair, Map was, Map now, ref int[] borders, byte[] directions, string what)
    {
        var before = (byte[])directions.Clone();
        var distance = new int[was.W * was.H];
        var done = repair.Repair(was.Cost, was.Seed, now.Cost, now.Seed, ref borders, directions, distance);
        Check.That(directions.AsSpan().SequenceEqual(now.Directions), $"{what}: the directions are the whole map's");
        Check.That(borders.AsSpan().SequenceEqual(repair.Borders(now.Distance)), $"{what}: and so are the distances at the borders");
        for (int i = 0; i < before.Length; i++)
            if (before[i] != directions[i]) Check.That(done.Touched[i / was.W / 16 * repair.Columns + i % was.W / 16], $"{what}: cell {i} changed and its chunk is told");
        return done;
    }

    [Test]
    public static void ARepairedFieldIsTheWholeMaps()
    {
        var random = new Random(7);
        for (int round = 0; round < 60; round++)
        {
            // (a last chunk that is not whole, and one of a single cell, too)
            int w = 16 * random.Next(3, 8) + random.Next(3), h = 16 * random.Next(3, 8) + random.Next(3);
            var map = Town(random, w, h);
            var repair = new FlowRepair(w, h, 16);
            var borders = repair.Borders(map.Distance);
            var directions = (byte[])map.Directions.Clone();
            // (one repair starts from what the last left)
            for (int change = 0; change < 4; change++)
            {
                var now = map.Changed(m =>
                {
                    for (int k = random.Next(1, 4); k > 0; k--)
                    {
                        int x = random.Next(w), z = random.Next(h);
                        m.Fill(x, z, Math.Min(w, x + 1 + random.Next(12)), Math.Min(h, z + 1 + random.Next(12)), (byte)(random.Next(2) == 0 ? 0 : random.Next(1, 10)));
                    }
                    if (random.Next(5) == 0) m.Seed = random.Next(w * h);
                });
                Same(repair, map, now, ref borders, directions, $"town {round}, change {change}");
                map = now;
            }
        }
    }

    [Test]
    public static void ItReachesAsFarAsTheChangeDoes()
    {
        // Two halves with a wall between and a bridge in it: closing the bridge reaches all of the far half, a hut on the near one's edge a chunk or two.
        var map = new Map { W = 160, H = 160, Cost = new byte[160 * 160], Seed = 80 * 160 + 20 };
        map.Fill(0, 0, 160, 160, 1);
        map.Fill(80, 0, 82, 160, 0);
        map.Fill(80, 78, 82, 82, 1);
        map.Integrate();
        var repair = new FlowRepair(160, 160, 16);

        var borders = repair.Borders(map.Distance);
        var hut = map.Changed(m => m.Fill(3, 150, 6, 153, 0));
        var done = Same(repair, map, hut, ref borders, (byte[])map.Directions.Clone(), "a hut in a corner");
        Check.That(!done.Whole && done.Solved.Count(s => s) <= 4, $"it is made again in {done.Solved.Count(s => s)} chunks");

        borders = repair.Borders(map.Distance);
        var shut = map.Changed(m => m.Fill(80, 78, 82, 82, 0));
        done = Same(repair, map, shut, ref borders, (byte[])map.Directions.Clone(), "the bridge shut");
        Check.That(done.Solved[5 * 10 + 9] && shut.Directions[80 * 160 + 150] == FlowDirections.None, "nobody gets off the far half");

        borders = repair.Borders(map.Distance);
        done = Same(repair, map, map.Changed(_ => { }), ref borders, (byte[])map.Directions.Clone(), "nothing");
        Check.That(done.Rounds == 0 && !done.Solved.Contains(true), "nothing changed, nothing done");
    }
}
