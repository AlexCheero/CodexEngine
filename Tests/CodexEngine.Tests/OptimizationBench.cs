using System.Diagnostics;
using CodexECS;
using CodexEngine.Navigation;
using CodexNetworking.FixedPoint;
using CodexNetworking.History;
using CodexNetworking.Serialization;
using CodexNetworking.Sync.StateSync;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace CodexEngine.Tests;

/// <summary>What the loops of Docs/CodeGeneration.md, 8 cost, with a digest of what each gave: a change meant only to be faster leaves it. Run by name only.</summary>
static class OptimizationBench
{
    static void Time(string name, string unit, double each, Action body, int runs)
    {
        for (int round = 0; round < 4; round++) { for (int i = 0; i < Math.Min(runs, 40); i++) body(); Thread.Sleep(120); }
        double best = double.MaxValue;
        for (int i = 0; i < runs; i++) { long at = Stopwatch.GetTimestamp(); body(); best = Math.Min(best, Stopwatch.GetElapsedTime(at).TotalNanoseconds); }
        Console.WriteLine($"     {name,-46} {best / each,10:F2} {unit}");
    }

    static ulong Mix(ulong hash, ulong value) => (hash ^ value) * 1099511628211 + (hash >> 29);

    /// <summary>A walk grid with walls and dear cells; <paramref name="field"/> adds a baked field.</summary>
    static ChunkedFlowGrid Grid(int chunks, double blocked, bool field)
    {
        const int size = 32;
        var random = new Random(5);
        var grid = new ChunkedFlowGrid(Vector2.Zero, size, 1);
        for (int z = 0; z < chunks; z++)
            for (int x = 0; x < chunks; x++)
            {
                var cost = new byte[size * size]; var codes = new byte[size * size];
                for (int i = 0; i < cost.Length; i++) { cost[i] = random.NextDouble() < blocked ? (byte)0 : (byte)random.Next(1, 4); codes[i] = (byte)(random.Next(12) is var c && c > 7 ? 255 : c); }
                grid.Add(new FlowChunk(x, z, size, cost, field ? [codes] : null));
            }
        return grid;
    }

    [Test]
    public static void BenchPathfinder()
    {
        foreach (var (name, blocked) in new[] { ("open", 0.0), ("a fifth blocked", .2), ("a third blocked", .33) })
        {
            var grid = Grid(8, blocked, false);
            using var finder = new GridPathfinder(grid);
            var random = new Random(3);
            var asked = Enumerable.Range(0, 12).Select(_ => (new Vector3(random.Next(256) + .5f, 0, random.Next(256) + .5f), new Vector3(random.Next(256) + .5f, 0, random.Next(256) + .5f))).ToArray();
            var corners = new Vector3[512];
            long expanded = 0; ulong hash = 0;
            foreach (var (a, b) in asked)
            {
                hash = Mix(hash, (ulong)finder.FindPath(a, b, corners, out int n)); expanded += finder.LastExpanded;
                for (int i = 0; i < n; i++) hash = Mix(hash, (ulong)BitConverter.SingleToUInt32Bits(corners[i].X) + ((ulong)BitConverter.SingleToUInt32Bits(corners[i].Z) << 32));
            }
            Time($"FindPath, {name}", "ns a cell", expanded, () => { foreach (var (a, b) in asked) finder.FindPath(a, b, corners, out _); }, 20);
            Console.WriteLine($"       {expanded / asked.Length} cells a query, digest {hash:x}");
        }
    }

    [Test]
    public static void BenchCrowdFields()
    {
        var grid = Grid(8, .1, true);
        var random = new Random(4);
        var at = Enumerable.Range(0, 4096).Select(_ => new Vector3(random.NextSingle() * 256, 0, random.NextSingle() * 256)).ToArray();
        ulong hash = 0; var sum = Vector2.Zero;
        foreach (var p in at) { var d = grid.Sample(0, p); hash = Mix(hash, BitConverter.SingleToUInt32Bits(d.X) + ((ulong)BitConverter.SingleToUInt32Bits(d.Y) << 32)); }
        Time("ChunkedFlowGrid.Sample", "ns", at.Length, () => { foreach (var p in at) sum += grid.Sample(0, p); }, 400);
        Console.WriteLine($"       digest {hash:x}");
        using var flee = new DynamicFlowField(grid);
        flee.StartFlee(new(128, 0, 128), 40);
        Check.That(SpinWait.SpinUntil(() => flee.Complete, 20000), "done");
        hash = 0;
        foreach (var p in at) { var d = flee.Sample(p); hash = Mix(hash, BitConverter.SingleToUInt32Bits(d.X) + ((ulong)BitConverter.SingleToUInt32Bits(d.Y) << 32)); }
        Time("DynamicFlowField.Sample", "ns", at.Length, () => { foreach (var p in at) sum += flee.Sample(p); }, 400);
        Time("StartFlee to its end, 64 chunks", "us", 1000, () => { flee.StartFlee(new(128, 0, 128), 40); SpinWait.SpinUntil(() => flee.Complete, 20000); }, 30);
        Console.WriteLine($"       digest {hash:x} {(float.IsNaN(sum.X) ? "!" : "")}");
        // The directions alone.
        const int side = 96;
        var cost = new byte[side * side]; var distance = new int[side * side]; var directions = new byte[side * side];
        for (int i = 0; i < cost.Length; i++) { cost[i] = random.NextDouble() < .15 ? (byte)0 : (byte)1; distance[i] = FlowIntegrator.Unreached; }
        cost[0] = 1; distance[0] = 0;
        FlowIntegrator.Integrate(side, side, cost, distance);
        Time("FlowIntegrator.Directions", "ns a cell", side * side, () => FlowIntegrator.Directions(side, side, cost, distance, directions), 600);
        hash = 0; foreach (byte d in directions) hash = Mix(hash, d);
        FlowIntegrator.Directions(side, side, cost, distance, directions, ascend: true); foreach (byte d in directions) hash = Mix(hash, d);
        Console.WriteLine($"       digest {hash:x}");
    }

    struct Pose : IComponent { public float X, Y, Z, Yaw; }
    struct Motion : IComponent { public float X, Y, Z; }
    struct Health : IComponent { public int Points, Armour; }
    struct Weapon : IComponent { public int Kind, Rounds, Reload; }
    struct Team : IComponent { public int Id; }
    struct Buff : IComponent { public int Kind, Until; }
    struct Secret : IComponent { public int Seed; }

    /// <summary>A full server: 1500 ghosts of six components, 32 clients, packets of 1200 bytes, a third of the ghosts moving.</summary>
    [Test]
    public static void BenchSnapshots()
    {
        foreach (var (name, clients, ghosts, budget) in new[] { ("1200 bytes", 32, 1500, 1200), ("all that changed", 8, 1500, 0) })
        {
            var simulation = new SimulationRegistry(); var replication = new ReplicationRegistry();
            simulation.Register<NetworkId>(); simulation.Register<NetworkOwner>();
            simulation.Register<Pose>(); simulation.Register<Motion>(); simulation.Register<Health>(); simulation.Register<Weapon>(); simulation.Register<Team>(); simulation.Register<Buff>(); simulation.Register<Secret>();
            simulation.Seal();
            replication.Register<NetworkOwner>();
            replication.Register<Pose>(ReplicationFlags.Interpolated); replication.Register<Motion>(ReplicationFlags.None); replication.Register<Health>(ReplicationFlags.None);
            replication.Register<Weapon>(ReplicationFlags.OwnerOnly); replication.Register<Team>(ReplicationFlags.None); replication.Register<Buff>(ReplicationFlags.None); replication.Register<Secret>(ReplicationFlags.ServerOnly);
            replication.Seal(simulation);
            var world = new EcsWorld(); var table = new GhostTable(world); var history = new StateHistory(64, simulation);
            var writer = new SnapshotWriter(replication, simulation, clients, 256);
            var random = new Random(6); var ids = new int[ghosts];
            for (int i = 0; i < ghosts; i++)
            {
                int id = ids[i] = world.Create();
                world.Add(id, new Pose { X = i }); world.Add(id, new Motion()); world.Add(id, new Health { Points = 100 }); world.Add(id, new Weapon { Kind = i % 5 }); world.Add(id, new Team { Id = i % 2 }); world.Add(id, new Secret { Seed = i });
                if (i % 4 == 0) world.Add(id, new Buff { Kind = i });
                if (i < clients) world.Add(id, new NetworkOwner { Client = i });
                table.Register(id);
            }
            var readerWorld = new EcsWorld(); var map = new GhostMap(readerWorld); var reader = new SnapshotReader(replication);
            var buffer = new byte[1 << 16];
            var waiting = new Queue<(int At, int Client, ushort Sequence)>();
            int tick = 0; ushort sequence = 0; ulong hash = 0; long write = 0, read = 0, bytes = 0, begin = 0, written = 0;
            double bestWrite = double.MaxValue, bestRead = double.MaxValue, bestBegin = double.MaxValue;
            for (int step = 0; step < 900; step++)
            {
                tick++;
                for (int i = tick % 3; i < ghosts; i += 3) { ref var pose = ref world.Get<Pose>(ids[i]); pose.X += .25f; pose.Yaw += .1f; world.Get<Motion>(ids[i]).Z = tick; }
                world.Get<Health>(ids[random.Next(ghosts)]).Points--;
                history.Save(world, tick); history.TryGet(tick, out var state);
                long t0 = Stopwatch.GetTimestamp();
                writer.BeginTick(state, tick);
                begin = Stopwatch.GetTimestamp() - t0;
                write = read = 0;
                while (waiting.TryPeek(out var w) && w.At <= tick) { waiting.Dequeue(); writer.OnPacketAcked(w.Client, w.Sequence); }
                for (int c = 0; c < clients; c++)
                {
                    long a = Stopwatch.GetTimestamp();
                    int size = writer.WriteSnapshot(c, history, 1, buffer, budget);
                    write += Stopwatch.GetTimestamp() - a;
                    if (size == 0) continue;
                    bytes += size; written++;
                    foreach (ulong word in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(buffer.AsSpan(0, size))) hash = Mix(hash, word);
                    writer.OnPacketSent(c, sequence); waiting.Enqueue((tick + 6, c, sequence++));
                    if (c != 1) continue;
                    a = Stopwatch.GetTimestamp();
                    Check.That(reader.Apply(readerWorld, map, buffer.AsSpan(0, size), out _), "it is read");
                    read += Stopwatch.GetTimestamp() - a;
                }
                if (step < 300) { if (step % 60 == 0) Thread.Sleep(100); continue; }
                bestWrite = Math.Min(bestWrite, write); bestRead = Math.Min(bestRead, read); bestBegin = Math.Min(bestBegin, begin);
            }
            double us = 1e6 / Stopwatch.Frequency;
            Console.WriteLine($"     {name}: BeginTick {bestBegin * us:F1} us, WriteSnapshot {bestWrite * us / clients:F1} us a client ({bestWrite * us / 1000:F2} ms for {clients}), Apply {bestRead * us:F1} us, {bytes / written} bytes, digest {hash:x}");
        }
    }

    /// <summary>A pass applied with its values changed (a new object), and with the same ones (its next surface).</summary>
    [Test(Gpu = true)]
    public static void BenchEffectApply()
    {
        var gpu = GpuLab.Device;
        using var effect = new Microsoft.Xna.Framework.Graphics.Effect(gpu, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Content", "Material.cfx")));
        var world = effect.Parameters.First(p => p.RowCount == 4 && p.ColumnCount == 4 && p.Elements.Count == 0);
        var pass = effect.CurrentTechnique.Passes[0];
        const int count = 200;
        int frame = 0;
        Time("SetValue(Matrix)", "ns", count, () => { for (int i = 0; i < count; i++) world.SetValue(Microsoft.Xna.Framework.Matrix.CreateTranslation(i, 0, 0)); }, 400);
        Time("Apply, one matrix changed", "ns", count, () => { for (int i = 0; i < count; i++) { world.SetValue(Microsoft.Xna.Framework.Matrix.CreateTranslation(i, frame, 0)); pass.Apply(); } frame++; if (frame % 4 == 0) gpu.Present(); }, 400);
        Time("Apply, nothing changed", "ns", count, () => { for (int i = 0; i < count; i++) pass.Apply(); frame++; if (frame % 4 == 0) gpu.Present(); }, 400);
        Console.WriteLine($"       {effect.Parameters.Count} parameters");
    }
}
