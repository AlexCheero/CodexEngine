using System.Runtime.InteropServices;
using CodexECS;
using CodexNetworking.FixedPoint;
using CodexNetworking.History;
using CodexNetworking.Serialization;
using CodexNetworking.Sync.StateSync;
using CodexNetworking.Transport.Reliable;

namespace CodexEngine.Tests;

/// <summary>The snapshot writer and reader against each other over a simulated lossy pipe, network ids, relevance and priorities.</summary>
static class NetSnapshotTests
{
    public struct Spot : IComponent { public Fix64 X, Y; }
    public struct Health : IComponent { public int Points, Armor; }
    /// <summary>Goes to the owner only.</summary>
    public struct Purse : IComponent { public int Gold; }
    /// <summary>Never leaves the server.</summary>
    public struct Plan : IComponent { public int Step; }
    public struct Frozen : IComponent { }
    public struct Aim : IComponent { public Entity Target; public int Since; }
    public struct Cargo : IComponent { public Buffer64<int> Items; }
    public struct Bang : IComponent { public int Power; }

    /// <summary>What a generated serializer does for an entity field: it travels as a network id.</summary>
    sealed class AimSerializer : INetSerializer<Aim>
    {
        public void Write(ref BitWriter writer, in Aim value, INetEntityMap entities) => WriteDelta(ref writer, default, value, entities);
        public bool Read(ref BitReader reader, out Aim value, INetEntityMap entities) => ReadDelta(ref reader, default, out value, entities);
        public void WriteDelta(ref BitWriter writer, in Aim baseline, in Aim value, INetEntityMap entities)
        {
            if (writer.WriteBool(baseline.Target.Val != value.Target.Val) && baseline.Target.Val != value.Target.Val) EntitySerialization.WriteEntity(ref writer, value.Target, entities);
            writer.WriteInt32(value.Since);
        }
        public bool ReadDelta(ref BitReader reader, in Aim baseline, out Aim value, INetEntityMap entities)
        {
            value = baseline;
            return reader.ReadBool(out bool changed) && (!changed || EntitySerialization.ReadEntity(ref reader, entities, out value.Target)) && reader.ReadInt32(out value.Since);
        }
    }

    static (SimulationRegistry, ReplicationRegistry) Registries()
    {
        NetSerializer<Aim>.Instance = new AimSerializer();
        var simulation = new SimulationRegistry();
        simulation.Register<NetworkId>();
        simulation.Register<NetworkOwner>();
        simulation.Register<NetworkController>();
        simulation.Register<Spot>();
        simulation.Register<Health>();
        simulation.Register<Purse>();
        simulation.Register<Plan>();
        simulation.Register<Frozen>();
        simulation.Register<Aim>();
        simulation.Register<Cargo>();
        simulation.Seal();
        var replication = new ReplicationRegistry();
        replication.Register<Spot>(ReplicationFlags.Interpolated);
        replication.Register<Health>();
        replication.Register<Purse>(ReplicationFlags.OwnerOnly);
        replication.Register<Plan>(ReplicationFlags.ServerOnly);
        replication.Register<Frozen>();
        replication.Register<Aim>();
        replication.Register<Cargo>();
        replication.Register<Bang>(ReplicationFlags.Event);
        replication.Register<Spot>();
        replication.Seal(simulation);
        replication.Seal(simulation);
        return (simulation, replication);
    }

    /// <summary>One server world, one writer, and a client world per client behind a pipe with delay, loss, duplicates and reordering.</summary>
    sealed class Bench
    {
        public readonly EcsWorld Server = new();
        public readonly GhostTable Ghosts;
        public readonly StateHistory History;
        public readonly SnapshotWriter Writer;
        public readonly SimulationRegistry Simulation;
        public readonly ReplicationRegistry Replication;
        public readonly Peer[] Peers;
        public readonly Random Random;
        public int Tick;
        public int BufferSize = 1 << 16, Budget;
        public double Loss = 0.15;
        public int Delay = 5;
        ushort _sequence;

        public sealed class Peer(ReplicationRegistry replication)
        {
            public readonly EcsWorld World = new();
            public GhostMap Map;
            public readonly SnapshotReader Reader = new(replication);
            public List<(int At, int Tick, ushort Sequence, byte[] Data)> Wire = [];
            public List<(int At, ushort Sequence, bool Ok)> Reports = [];
            public int Newest = -1, Applied;
            public long Bytes;
        }

        public Bench(int seed, int clients = 1)
        {
            Random = new Random(seed);
            (Simulation, Replication) = Registries();
            Ghosts = new GhostTable(Server);
            History = new StateHistory(64, Simulation);
            Writer = new SnapshotWriter(Replication, Simulation, clients, 256);
            Peers = new Peer[clients];
            for (int i = 0; i < clients; i++) { Peers[i] = new Peer(Replication); Peers[i].Map = new GhostMap(Peers[i].World) { ShellsForReferences = true }; }
        }

        public int Spawn(int owner = -1)
        {
            int id = Server.Create();
            Server.Add(id, new Spot { X = Random.Next(100), Y = Random.Next(100) });
            if (owner >= 0) Server.Add(id, new NetworkOwner { Client = owner });
            Ghosts.Register(id);
            return id;
        }

        public void Kill(int id)
        {
            Ghosts.Release(Server.Get<NetworkId>(id).Value);
            Server.Delete(id);
        }

        /// <summary>One tick: capture, write to every client, deliver what is due, report what arrived. <paramref name="applied"/> runs after each snapshot applied in order.</summary>
        public void Step(Action<int, int> applied = null)
        {
            Tick++;
            History.Save(Server, Tick);
            History.TryGet(Tick, out var state);
            Writer.BeginTick(state, Tick);
            var buffer = new byte[BufferSize];
            for (int c = 0; c < Peers.Length; c++)
            {
                Peer peer = Peers[c];
                int size = Writer.WriteSnapshot(c, History, 3, buffer, Budget);
                if (size > 0)
                {
                    ushort sequence = _sequence++;
                    Writer.OnPacketSent(c, sequence);
                    peer.Bytes += size;
                    bool lost = Random.NextDouble() < Loss;
                    int at = Tick + (Delay == 0 ? 0 : Random.Next(1, Delay));
                    if (!lost) peer.Wire.Add((at, Tick, sequence, buffer[..size]));
                    else peer.Reports.Add((Tick + 2 * Delay, sequence, false));
                }
                foreach (var packet in peer.Wire.Where(p => p.At <= Tick).OrderBy(_ => Random.Next()).ToArray())
                {
                    peer.Wire.Remove(packet);
                    peer.Reports.Add((Tick + (Delay == 0 ? 0 : Random.Next(1, Delay)), packet.Sequence, true));
                    bool inOrder = packet.Tick > peer.Newest;
                    Check.That(peer.Reader.Apply(peer.World, peer.Map, packet.Data, out var header, inOrder), $"tick {packet.Tick} reads");
                    Check.That(header.Tick == packet.Tick && header.Client == c && header.InputLead == 3 && header.GhostCount > 0, "the header");
                    if (!inOrder) continue;
                    peer.Newest = packet.Tick;
                    peer.Applied++;
                    applied?.Invoke(c, packet.Tick);
                }
                foreach (var report in peer.Reports.Where(r => r.At <= Tick).ToArray())
                {
                    peer.Reports.Remove(report);
                    if (report.Ok) Writer.OnPacketAcked(c, report.Sequence); else Writer.OnPacketLost(c, report.Sequence);
                    Writer.OnPacketAcked(c, report.Sequence); // (told twice: the second says nothing)
                }
            }
        }

        /// <summary>The client's ghost has exactly what the server's had at that tick, as far as this client may know. Null when it does.</summary>
        public string Differs(int client, uint netId, int tick)
        {
            Peer peer = Peers[client];
            History.TryGet(tick, out var state);
            int slot = SlotOf(state, netId);
            if (slot < 0) return "not on the server";
            if (!peer.Map.TryGetEntity(netId, out Entity entity)) return "missing";
            int local = (int)(uint)entity.Val;
            bool Is<T>(Predicate<T> mine) where T : unmanaged, IComponent => Had(state, slot, out T value) && mine(value);
            bool owned = Is<NetworkOwner>(o => o.Client == client) || Is<NetworkController>(o => o.Client == client);
            string Same<T>(bool visible, Func<T, T, bool> same = null) where T : unmanaged, IComponent
            {
                bool expected = Had(state, slot, out T value) && visible, got = peer.World.Have<T>(local);
                if (expected != got) return $"{typeof(T).Name} {(got ? "should not be there" : "missing")}";
                if (!got || ComponentMeta<T>.IsTag) return null;
                T mine = peer.World.Get<T>(local);
                return (same ?? Bytes)(value, mine) ? null : $"{typeof(T).Name} differs";
            }
            bool SameAim(Aim server, Aim mine)
            {
                if (server.Since != mine.Since) return false;
                int target = (int)(uint)server.Target.Val;
                uint wanted = 0;
                if (target > 0 && state.Versions[target] == (uint)((ulong)server.Target.Val >> 32) && (state.AliveWords[target >> 6] >> (target & 63) & 1) != 0 && Had(state, target, out NetworkId id)) wanted = id.Value;
                // (a target that died since: its ghost may still be here until the despawn arrives)
                return wanted == 0 || peer.Map.TryToNet(mine.Target, out uint got) && got == wanted;
            }
            return Same<Spot>(true) ?? Same<Health>(true) ?? Same<Purse>(owned) ?? Same<Plan>(false) ?? Same<Frozen>(true) ?? Same<Aim>(true, SameAim) ?? Same<Cargo>(true);
        }

        static bool Bytes<T>(T a, T b) where T : unmanaged => MemoryMarshal.AsBytes(new ReadOnlySpan<T>(ref a)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(ref b)));

        public static bool Had<T>(WorldState state, int slot, out T value) where T : unmanaged, IComponent
        {
            value = default;
            int id = ComponentMeta<T>.Id;
            if ((state.MembershipWords(id)[slot >> 6] >> (slot & 63) & 1) == 0) return false;
            if (!ComponentMeta<T>.IsTag) value = state.Payload<T>(id, slot >> 6)[slot & 63];
            return true;
        }

        public static int SlotOf(WorldState state, uint netId)
        {
            for (int slot = 1; slot < state.SlotCount; slot++) if ((state.AliveWords[slot >> 6] >> (slot & 63) & 1) != 0 && Had(state, slot, out NetworkId id) && id.Value == netId) return slot;
            return -1;
        }

        public List<uint> Alive(int tick)
        {
            History.TryGet(tick, out var state);
            var ids = new List<uint>();
            for (int slot = 1; slot < state.SlotCount; slot++) if ((state.AliveWords[slot >> 6] >> (slot & 63) & 1) != 0 && Had(state, slot, out NetworkId id)) ids.Add(id.Value);
            return ids;
        }
    }

    static void Toggle<T>(EcsWorld world, int id, T value) where T : unmanaged, IComponent
    {
        if (world.Have<T>(id)) world.Remove<T>(id);
        else world.Add(id, value);
    }

    /// <summary>Anything that can happen to the ghosts of a server in a tick.</summary>
    static void Mutate(Bench b, List<int> ghosts)
    {
        var r = b.Random;
        var world = b.Server;
        if (r.Next(6) == 0 && ghosts.Count < 45) ghosts.Add(b.Spawn(r.Next(4) - 1));
        if (r.Next(10) == 0 && ghosts.Count > 5) { int at = r.Next(ghosts.Count); b.Kill(ghosts[at]); ghosts.RemoveAt(at); }
        for (int k = r.Next(8); k > 0; k--)
        {
            int id = ghosts[r.Next(ghosts.Count)];
            switch (r.Next(12))
            {
                case 0: case 1: case 2: if (world.Have<Spot>(id)) world.Get<Spot>(id).X += r.Next(-3, 4); break;
                case 3: Toggle(world, id, new Health { Points = r.Next(5), Armor = r.Next() }); break;
                case 4: Toggle(world, id, new Purse { Gold = r.Next() }); break;
                case 5: Toggle(world, id, new Plan { Step = r.Next() }); break;
                case 6: Toggle(world, id, new Frozen()); break;
                case 7: Toggle(world, id, new Aim { Target = world.GetById(ghosts[r.Next(ghosts.Count)]), Since = b.Tick }); break;
                case 8: if (world.Have<Aim>(id)) world.Get<Aim>(id) = new Aim { Target = r.Next(4) == 0 ? default : world.GetById(ghosts[r.Next(ghosts.Count)]), Since = b.Tick }; break;
                case 9: if (world.Have<NetworkOwner>(id)) world.Get<NetworkOwner>(id).Client = r.Next(3) - 1; else world.Add(id, new NetworkOwner { Client = r.Next(2) }); break;
                case 10: Toggle(world, id, new NetworkController { Client = r.Next(2) }); break;
                case 11: Toggle(world, id, new Spot { X = r.Next(9) }); break;
            }
        }
    }

    /// <summary>Hundreds of ticks of every kind of change under loss and reordering: after each snapshot the client holds exactly the server's state of that tick.</summary>
    [Test]
    public static void EverySnapshotReproducesTheServersTick()
    {
        for (int seed = 0; seed < 6; seed++)
        {
            var b = new Bench(seed, 2);
            var ghosts = new List<int>();
            for (int i = 0; i < 20; i++) ghosts.Add(b.Spawn(i % 3 - 1));
            void Verify(int client, int tick)
            {
                foreach (uint id in b.Alive(tick))
                    Check.That(b.Differs(client, id, tick) is not { } why, $"seed {seed}, client {client}, tick {tick}, ghost {id}: {b.Differs(client, id, tick)}");
            }
            for (int t = 0; t < 400; t++) { Mutate(b, ghosts); b.Step(Verify); }
            b.Loss = 0;
            for (int t = 0; t < 40; t++) b.Step(Verify);
            foreach (var peer in b.Peers)
            {
                var alive = b.Alive(b.Tick).ToHashSet();
                for (uint id = 1; id <= peer.Map.MaxId; id++) Check.That(!peer.Map.TryGetEntity(id, out Entity e) || alive.Contains(id) || !peer.World.Have<Spot>((int)(uint)e.Val) && !peer.World.Have<Health>((int)(uint)e.Val), $"seed {seed}: ghost {id} died on the server and is gone here");
                Check.That(peer.Reader.MissingBaselines == 0 && peer.Applied > 200 && peer.Reader.Despawns > 10, $"no delta without its baseline ({peer.Reader.MissingBaselines}), {peer.Applied} applied");
            }
            Check.That(b.Writer.DeltaGhosts > b.Writer.FullGhosts * 5 && b.Writer.SameMasks > 0, $"mostly deltas: {b.Writer.DeltaGhosts} to {b.Writer.FullGhosts}");
        }
    }

    [Test]
    public static void AnUnchangedWorldCostsAlmostNothing()
    {
        var b = new Bench(1) { Loss = 0, Delay = 2 };
        for (int i = 0; i < 40; i++) { int id = b.Spawn(); b.Server.Add(id, new Health { Points = 100, Armor = i }); }
        b.Step();
        long full = b.Peers[0].Bytes;
        for (int i = 0; i < 5; i++) b.Step();
        long before = b.Peers[0].Bytes;
        b.Step();
        long idle = b.Peers[0].Bytes - before;
        Check.That(idle < full / 4 && idle * 8 <= SnapshotWriter.HeaderBits + 8 + 40 * (6 + 2 + 5 + 1 + 1 + 4), $"{idle} bytes for 40 unchanged ghosts, {full} in full");
        var masks = new Bench(1) { Loss = 0, Delay = 2 };
        masks.Writer.CompactMasks = false;
        for (int i = 0; i < 40; i++) { int id = masks.Spawn(); masks.Server.Add(id, new Health { Points = 100, Armor = i }); }
        for (int i = 0; i < 6; i++) masks.Step();
        before = masks.Peers[0].Bytes;
        masks.Step((c, tick) => { foreach (uint id in masks.Alive(tick)) Check.That(masks.Differs(c, id, tick) == null, "still right"); });
        Check.That(masks.Peers[0].Bytes - before > idle && masks.Writer.SameMasks == 0, "full masks cost more");
    }

    /// <summary>With a small budget every ghost still gets its turn, and once the world rests the client catches up with it.</summary>
    [Test]
    public static void ASmallBudgetStarvesNobody()
    {
        foreach (bool priority in new[] { true, false })
        {
            var b = new Bench(3) { Loss = 0.1, Budget = 200, BufferSize = 4000 };
            b.Writer.UsePriority = priority;
            var ids = new List<int>();
            for (int i = 0; i < 60; i++) { ids.Add(b.Spawn()); b.Server.Add(ids[^1], new Health()); }
            var last = new Dictionary<uint, int>();
            int worst = 0;
            for (int t = 0; t < 400; t++)
            {
                foreach (int id in ids) b.Server.Get<Health>(id).Points = b.Tick + 1; // (a changing value tells which tick the client's is from)
                b.Step((c, tick) =>
                {
                    if (tick < 100) return;
                    foreach (int id in ids)
                    {
                        uint net = b.Server.Get<NetworkId>(id).Value;
                        if (b.Peers[0].Map.TryGetEntity(net, out Entity e)) worst = Math.Max(worst, tick - b.Peers[0].World.Get<Health>((int)(uint)e.Val).Points);
                        else worst = int.MaxValue;
                    }
                });
            }
            if (priority) Check.That(worst < 32, $"the stalest ghost was {worst} ticks old");
            for (int t = 0; t < 100; t++) b.Step();
            if (!priority) continue;
            foreach (uint id in b.Alive(b.Tick)) Check.That(b.Differs(0, id, b.Tick) == null, $"ghost {id} caught up: {b.Differs(0, id, b.Tick)}");
            Check.That(b.Peers[0].Reader.MissingBaselines == 0, "every baseline was there");
            Check.That(b.Writer.PriorityOf(0, 1) >= 0 && b.Writer.LastAckedTick(0, 1) > 300 && b.Writer.LastAckedTick(0, 9999) == -1, "diagnostics");
        }
    }

    [Test]
    public static void AGhostLargerThanTheBudgetGoesAlone()
    {
        var b = new Bench(3) { Loss = 0, Delay = 0, Budget = 120, BufferSize = 4000 };
        int big = b.Spawn();
        var cargo = new Cargo();
        for (int i = 0; i < 64; i++) cargo.Items.Add(i * 7);
        b.Server.Add(big, cargo);
        for (int i = 0; i < 5; i++) b.Spawn();
        for (int i = 0; i < 6; i++) b.Step();
        Check.That(b.Writer.OversizedSent >= 1, "sent over the soft budget");
        foreach (uint id in b.Alive(b.Tick)) Check.That(b.Differs(0, id, b.Tick) == null, $"ghost {id} is whole");
    }

    /// <summary>A client that acknowledges late: a refresh keeps the baseline inside the window, so old ghosts do not go in full again.</summary>
    [Test]
    public static void RefreshesKeepBaselinesAlive()
    {
        long Fulls(int refreshAge)
        {
            var b = new Bench(5) { Loss = 0.02, Budget = 170, BufferSize = 4000, Delay = 3 };
            b.Writer.RefreshAge = refreshAge;
            var ids = new List<int>();
            for (int i = 0; i < 150; i++) { ids.Add(b.Spawn()); b.Server.Add(ids[^1], new Health()); }
            b.Writer.Weight = new FavourLowIds();
            for (int t = 0; t < 500; t++) { foreach (int id in ids) if (b.Random.Next(4) == 0) b.Server.Get<Health>(id).Points++; b.Step(); }
            if (refreshAge > 0) Check.That(b.Writer.Refreshes > 0, "refreshes were sent");
            else Check.That(b.Writer.Refreshes == 0, "turned off");
            return b.Writer.ExpiredFulls;
        }
        long with = Fulls(16), without = Fulls(0);
        Check.That(with < without, $"{with} fulls for expired baselines with refreshes, {without} without");
    }

    sealed class FavourLowIds : IPriorityWeight { public int WeightOf(WorldState state, int slot, uint netId) => netId < 30 ? 50 : 1; }

    sealed class PerViewer : IPriorityWeight, IViewerWeight
    {
        public int WeightOf(WorldState state, int slot, uint netId) => throw new InvalidOperationException("the viewer's form is preferred");
        public int WeightOf(int client, WorldState state, int slot, uint netId) => netId % 2 == client ? 100 : 1;
    }

    [Test]
    public static void ViewerWeightsDecideWhatEachClientSeesFirst()
    {
        var b = new Bench(5, 2) { Loss = 0, Delay = 0, Budget = 100 };
        b.Writer.Weight = new PerViewer();
        for (int i = 0; i < 20; i++) b.Spawn();
        b.Step();
        for (int c = 0; c < 2; c++)
        {
            var seen = Enumerable.Range(1, 20).Where(id => b.Peers[c].Map.TryGetEntity((uint)id, out _)).ToArray();
            Check.That(seen.Length is > 1 and < 11 && seen.All(id => id % 2 == c), $"client {c} got {string.Join(",", seen)}");
        }
    }

    [Test]
    public static void IrrelevantGhostsAreKeptOrHidden()
    {
        foreach (bool despawn in new[] { false, true })
        {
            var b = new Bench(7) { Loss = 0.2 };
            var relevance = new ExplicitRelevance(1);
            b.Writer.Relevance = relevance;
            b.Writer.DespawnIrrelevant = despawn;
            for (int i = 0; i < 10; i++) b.Server.Add(b.Spawn(), new Health { Points = i });
            for (int i = 0; i < 40; i++) b.Step();
            var client = b.Peers[0];
            Check.That(client.Map.Count == 10, "all there");
            var visible = new bool[11];
            Array.Fill(visible, true);
            for (int t = 0; t < 500; t++)
            {
                uint id = (uint)b.Random.Next(1, 11);
                if (b.Random.Next(3) == 0) { visible[id] = !visible[id]; if (visible[id]) relevance.Show(0, id); else relevance.Hide(0, id); }
                b.Ghosts.TryGetEntity(id, out Entity e);
                b.Server.Get<Health>((int)(uint)e.Val).Points++;
                b.Step((c, tick) =>
                {
                    if (tick != b.Tick) return; // (an older snapshot reflects the visibility of its own tick)
                    for (uint g = 1; g <= 10; g++)
                        if (visible[g]) Check.That(b.Differs(0, g, tick) == null, $"a visible ghost is current: {g} {b.Differs(0, g, tick)}");
                });
            }
            for (int i = 0; i < 60; i++) b.Step();
            for (uint g = 1; g <= 10; g++)
            {
                bool there = client.Map.TryGetEntity(g, out _);
                Check.That(there == (visible[g] || !despawn), $"hidden ghosts {(despawn ? "are removed" : "stay as last seen")}: {g} visible {visible[g]}, there {there}");
            }
            Check.That(b.Writer.HidesSent > 0 == despawn && client.Reader.MissingBaselines == 0, "hides are counted");
        }
        var explicitOnes = new ExplicitRelevance(2, visibleByDefault: false);
        explicitOnes.Show(0, 700);
        Check.That(explicitOnes.IsVisible(0, 700) && !explicitOnes.IsVisible(0, 699) && !explicitOnes.IsVisible(1, 700), "hidden by default, one shown to one client");
        explicitOnes.Reset(0, 700);
        explicitOnes.Reset(1, 5000);
        Check.That(!explicitOnes.IsVisible(0, 700), "reset to the default");
        explicitOnes.Hide(1, 3);
        explicitOnes.SetDefault(1, true);
        Check.That(explicitOnes.IsVisible(1, 3) && explicitOnes.IsRelevant(1, null, 0, 3), "a new default clears the exceptions");
    }

    // ---- network ids ----

    [Test]
    public static void ReleasedIdsWaitUntilEveryClientForgotTheGhost()
    {
        var b = new Bench(9) { Loss = 0.1 };
        b.Ghosts.Gate = new Gate(b.Writer);
        var ids = new List<int>();
        for (int i = 0; i < 12; i++) ids.Add(b.Spawn());
        for (int t = 0; t < 3000; t++)
        {
            if (b.Random.Next(4) == 0) { int at = b.Random.Next(ids.Count); b.Kill(ids[at]); ids[at] = b.Spawn(); }
            foreach (int id in ids) b.Server.Get<Spot>(id).Y += 1;
            b.Step((c, tick) => { foreach (uint id in b.Alive(tick)) Check.That(b.Differs(c, id, tick) == null, $"ghost {id} at {tick}: {b.Differs(c, id, tick)}"); });
        }
        Check.That(b.Ghosts.Reused > 400 && b.Ghosts.LastId < 100, $"{b.Ghosts.Reused} ids reused, the highest is {b.Ghosts.LastId}");
        Check.That(b.Peers[0].Reader.MissingBaselines == 0, "a reused id is a new ghost, not a delta of the old one");

        var never = new GhostTable(b.Server);
        int one = b.Server.Create(), two = b.Server.Create(), three = b.Server.Create();
        uint first = never.Register(one);
        Check.That(first == 1 && never.TryGetEntity(1, out Entity found) && (int)(uint)found.Val == one && never.TryToNet(found, out uint net) && net == 1 && never.TryToLocal(1, out _), "registered");
        never.Release(first);
        never.Release(first);
        never.Release(0);
        never.Release(77);
        Check.That(never.Waiting == 1 && !never.TryGetEntity(1, out _) && !never.TryGetEntity(0, out _) && !never.TryGetEntity(999, out _) && never.Register(two) == 2, "without a gate an id is never reused");
        never.Register(three);
        b.Server.Delete(two);
        Check.That(never.ReleaseDead() == 1 && never.ReleaseDead() == 0 && never.Waiting == 2 && never.LastId == 3, "the dead are released once");
        Check.That(!never.TryToNet(default, out _), "null has no id");
        for (int i = 0; i < 600; i++) { int id = b.Server.Create(); never.Release(never.Register(id)); }
        never.Gate = new Gate(null);
        var order = new List<uint>();
        for (int i = 0; i < 5; i++) order.Add(never.Register(b.Server.Create()));
        Check.That(order.SequenceEqual(new uint[] { 1, 2, 4, 5, 6 }), "handed out again oldest first: " + string.Join(",", order));
    }

    sealed class Gate(SnapshotWriter writer) : IGhostIdGate { public bool CanReuse(uint netId) => writer == null || writer.HasForgotten(0, netId); }

    [Test]
    public static void TheClientMapSurvivesLocalDeletes()
    {
        var world = new EcsWorld();
        var map = new GhostMap(world);
        int id = world.Create();
        world.Add(id, new NetworkId { Value = 400 });
        map.Set(400, world.GetById(id));
        map.Set(400, world.GetById(id));
        Check.That(map.Count == 1 && map.MaxId == 400 && map.Capacity > 400 && map.TryToNet(world.GetById(id), out uint net) && net == 400, "mapped");
        world.Delete(id);
        Check.That(!map.TryGetEntity(400, out _) && map.Lost == 1 && map.Count == 0 && !map.TryGetEntity(400, out _) && map.Lost == 1, "the game deleted it: dropped once");
        Check.That(!map.TryToLocal(5, out _), "no shell unless asked for");
        map.ShellsForReferences = true;
        Check.That(map.TryToLocal(5, out Entity shell) && map.TryToLocal(5, out Entity same) && shell.Val == same.Val && map.ShellsMade == 1 && !map.TryToLocal(0, out _) && world.Get<NetworkId>((int)(uint)shell.Val).Value == 5, "one shell per id");
        map.Remove(5);
        map.Remove(5);
        map.Remove(9000);
        Check.That(map.Count == 0 && !map.TryToNet(default, out _) && !map.TryToNet(world.GetById(world.Create()), out _), "removed; an entity that is no ghost has no id");
    }

    // ---- malformed input and rules ----

    /// <summary>Snapshots cut short or with flipped bits: refused or read as something else, never an exception. Ids stay small, as the header's id width is kept.</summary>
    [Test]
    public static void DamagedSnapshotsNeverThrow()
    {
        var b = new Bench(2) { Loss = 0, Delay = 0 };
        var ghosts = new List<int>();
        for (int i = 0; i < 10; i++) ghosts.Add(b.Spawn(i % 2));
        var random = new Random(1);
        var fresh = new List<byte[]>();
        var buffer = new byte[4000];
        for (int t = 0; t < 60; t++)
        {
            Mutate(b, ghosts);
            b.Step();
            int size = b.Writer.WriteSnapshot(0, b.History, 0, buffer);
            b.Writer.DiscardStaged(0);
            fresh.Add(buffer[..size]);
        }
        int refused = 0, cut = 0;
        for (int i = 0; i < 6000; i++)
        {
            byte[] data = [.. fresh[random.Next(fresh.Count)]];
            var world = new EcsWorld();
            var reader = new SnapshotReader(b.Replication);
            var map = new GhostMap(world);
            if (i % 2 == 0)
            {
                data = data[..random.Next(data.Length)];
                cut++;
                if (!reader.Apply(world, map, data, out _)) refused++;
                continue;
            }
            for (int k = random.Next(1, 5); k > 0; k--) { int bit = random.Next(SnapshotWriter.HeaderBits, data.Length * 8); data[bit / 8] ^= (byte)(1 << bit % 8); }
            reader.Apply(world, map, data, out _);
        }
        Check.That(refused == cut, $"every cut snapshot is refused: {refused} of {cut}");
        Check.That(!SnapshotReader.TryReadHeader(new byte[9], out _) && !SnapshotReader.TryReadHeader(new byte[40], out _), "no header, and an id width of zero");
    }

    [Test]
    public static void ADeltaWithoutItsBaselineIsNoted()
    {
        var b = new Bench(2) { Loss = 0, Delay = 0 };
        int id = b.Spawn();
        b.Server.Add(id, new Health { Points = 3 });
        b.Step();
        b.Server.Get<Health>(id).Points = 4;
        b.Tick++;
        b.History.Save(b.Server, b.Tick);
        b.History.TryGet(b.Tick, out var state);
        b.Writer.BeginTick(state, b.Tick);
        var buffer = new byte[500];
        int size = b.Writer.WriteSnapshot(0, b.History, 0, buffer);
        bool threw = false;
        try { b.Writer.WriteSnapshot(0, b.History, 0, buffer); } catch (InvalidOperationException) { threw = true; }
        Check.That(threw, "a staged packet must be reported first");
        b.Writer.DiscardStaged(0);
        b.Writer.DiscardStaged(0);
        var world = new EcsWorld();
        var reader = new SnapshotReader(b.Replication);
        reader.Apply(world, new GhostMap(world), buffer.AsSpan(0, size), out _);
        reader.Apply(world, new GhostMap(world), buffer.AsSpan(0, size), out _, apply: false);
        Check.That(size > 0 && !world.Filter().With<Health>().Build(gateSystem: false).GetEnumerator().MoveNext(), "nothing is made up");
        Check.That(b.Writer.HasForgotten(0, 1) == false && b.Writer.HasForgotten(0, 5000) && b.Writer.Tick == b.Tick, "the writer knows what the client holds");
        b.Writer.ResetClient(0);
        Check.That(b.Writer.LastAckedTick(0, 1) == -1, "reset forgets it");
        reader.ResetStats();
        Check.That(reader.MissingBaselines == 0 && reader.StaleDeltas == 0, "statistics reset");
        threw = false;
        try { new SnapshotWriter(b.Replication, b.Simulation, 1).WriteSnapshot(0, b.History, 0, buffer); } catch (InvalidOperationException) { threw = true; }
        Check.That(threw, "BeginTick comes first");
    }

    [Test]
    public static void TheReplicationRegistryChecksWhatItIsGiven()
    {
        var (simulation, replication) = Registries();
        Check.That(replication.IsSealed && replication.Count == 8 && replication.MaskBits == 8, "eight components");
        for (int i = 1; i < 8; i++) Check.That(string.CompareOrdinal(replication.NameAt(i - 1), replication.NameAt(i)) < 0, "in name order");
        int spot = replication.IndexOf(ComponentMeta<Spot>.Id);
        Check.That(replication.FlagsAt(spot) == ReplicationFlags.Interpolated && replication.IsInterpolatedAt(spot) && !replication.IsEventAt(spot) && replication.IsEventAt(replication.IndexOf(ComponentMeta<Bang>.Id)) && replication.IndexOf(ComponentMeta<NetworkId>.Id) == -1, "flags");
        static bool Throws<T>(Action a) where T : Exception { try { a(); return false; } catch (T) { return true; } }
        Check.That(Throws<InvalidOperationException>(() => replication.Register<NetworkId>()) && Throws<InvalidOperationException>(() => new ReplicationRegistry().CreateReceivedHistory()), "sealed; not sealed");
        var missing = new ReplicationRegistry();
        missing.Register<Bang>(ReplicationFlags.None);
        Check.That(Throws<InvalidOperationException>(() => missing.Seal(simulation)) && Throws<ArgumentException>(() => missing.Seal(new SimulationRegistry())), "not simulation state; an open registry");
        var bare = new SimulationRegistry();
        bare.Seal();
        Check.That(Throws<InvalidOperationException>(() => new ReplicationRegistry().Seal(bare)), "NetworkId is needed");
        Check.That(Throws<ArgumentException>(() => new SnapshotReader(new ReplicationRegistry())) && Throws<ArgumentException>(() => new SnapshotWriter(new ReplicationRegistry(), simulation, 1)), "readers and writers want it sealed");
    }

    // ---- relevance ----

    static void At(in Spot spot, out Fix64 x, out Fix64 y, out Fix64 z) { x = spot.X; y = spot.Y; z = 0; }

    /// <summary>The grid index answers exactly as a plain distance test, over worlds of any size, cells of any size and negative coordinates.</summary>
    [Test]
    public static void GridAndRadiusRelevanceAgree()
    {
        var (simulation, _) = Registries();
        var random = new FixRandom(4);
        foreach (int cell in new[] { 1, 7, 50, 1000 })
        {
            var world = new EcsWorld();
            var grid = new GridRelevance<Spot>(3, cell, At);
            var radius = new RadiusRelevance<Spot>(3, At);
            var pool = new WorldStatePool();
            for (int round = 0; round < 6; round++)
            {
                for (int i = 0; i < 90; i++)
                {
                    int id = world.Create();
                    if (random.NextInt(10) == 0) world.Add(id, new Health());
                    else world.Add(id, new Spot { X = random.Range(-100, 100), Y = random.Range(-100, 100) });
                }
                for (int c = 0; c < 2; c++)
                {
                    Fix64 x = random.Range(-100, 100), y = random.Range(-100, 100), z = random.Range(0, 20), r = random.Range(0, 80);
                    grid.SetViewpoint(c, x, y, z, r);
                    radius.SetViewpoint(c, x, y, z, r);
                }
                var state = new WorldState(pool);
                world.CaptureState(state, simulation.ComponentIds);
                grid.Prepare(state);
                int near = 0;
                for (int c = 0; c < 3; c++)
                    for (int slot = 1; slot < state.SlotCount; slot++)
                    {
                        if ((state.AliveWords[slot >> 6] >> (slot & 63) & 1) == 0) continue;
                        bool expected = radius.IsRelevant(c, state, slot, 1);
                        Check.That(grid.IsRelevant(c, state, slot, 1) == expected, $"cell {cell}, client {c}, slot {slot}");
                        if (c == 2 || !Bench.Had(state, slot, out Spot _)) Check.That(expected, "no viewpoint sees everything; no position is always relevant");
                        else if (expected) near++;
                    }
                Check.That(near > 0 && grid.CellCount > 0, "some are near");
            }
        }
        var one = new RadiusRelevance<Spot>(1, At);
        var flat = new GridRelevance<Spot>(1, 5, At);
        var spots = new EcsWorld();
        int far = spots.Create();
        spots.Add(far, new Spot { X = 10 });
        var there = new WorldState(new WorldStatePool());
        spots.CaptureState(there, simulation.ComponentIds);
        one.SetViewpoint(0, 0, 0, 10);
        flat.SetViewpoint(0, 0, 0, 10);
        flat.Prepare(there);
        Check.That(one.IsRelevant(0, there, far, 1) && flat.IsRelevant(0, there, far, 1), "the edge belongs to the circle");
        one.SetViewpoint(0, 0, 0, 9);
        flat.SetViewpoint(0, 0, 0, 9);
        flat.Prepare(there);
        Check.That(!one.IsRelevant(0, there, far, 1) && !flat.IsRelevant(0, there, far, 1), "beyond it does not");
        one.ClearViewpoint(0);
        flat.ClearViewpoint(0);
        Check.That(one.IsRelevant(0, there, far, 1) && flat.IsRelevant(0, there, far, 1), "a cleared viewpoint sees all");
    }

    [Test]
    public static void PrioritiesAccumulatePerClient()
    {
        var priorities = new PriorityAccumulator(2);
        Check.That(priorities.Get(0, 5) == 0 && priorities.Accumulate(0, 5, 3) == 3 && priorities.Accumulate(0, 5, 4) == 7 && priorities.Get(0, 5) == 7 && priorities.Get(1, 5) == 0, "summed");
        Check.That(priorities.Accumulate(0, 5000, 1) == 1 && priorities.Get(0, 5) == 7, "a high id grows the table");
        priorities.Reset(0, 5);
        priorities.Reset(1, 5);
        priorities.ResetClient(1);
        Check.That(priorities.Get(0, 5) == 0 && priorities.Get(0, 5000) == 1, "one reset");
        priorities.ResetClient(0);
        Check.That(priorities.Get(0, 5000) == 0, "all reset");
    }

    // ---- events ----

    [Test]
    public static void EventsGoThroughTheReliableChannelOncePerEntity()
    {
        var b = new Bench(1) { Loss = 0, Delay = 0 };
        var relevance = new ExplicitRelevance(1);
        b.Writer.Relevance = relevance;
        int a = b.Spawn(), c = b.Spawn(), none = b.Server.Create();
        b.Server.Add(a, new Bang { Power = 5 });
        b.Server.Add(c, new Bang { Power = 6 });
        b.Server.Add(none, new Bang { Power = 7 });
        relevance.Hide(0, 2);
        b.Step();
        Check.That(!b.Peers[0].World.Filter().With<Bang>().Build(gateSystem: false).GetEnumerator().MoveNext(), "never in a snapshot");
        var channel = new ReliableChannel(new ReliableChannelConfig { Window = 8, MaxMessageSize = 64 });
        Check.That(b.Writer.WriteEvents(0, b.Server, channel, new byte[64]) == 1, "one relevant ghost with an event");
        Check.That(b.Writer.WriteEvents(0, b.Server, channel, new byte[4]) == 0, "one that does not fit the buffer is not sent");
        b.Writer.ClearEvents(b.Server);
        Check.That(!b.Server.Have<Bang>(a) && !b.Server.Have<Bang>(none), "cleared from the world");
    }

    /// <summary>A snapshot that arrived though the transport gave it up: the ghosts it brought are still taken away when they die or are hidden.</summary>
    [Test]
    public static void AGhostWhoseSnapshotWasWronglyGivenUpIsRemoved()
    {
        foreach (bool hide in new[] { false, true })
        {
            var b = new Bench(3) { Loss = 0, Delay = 0 };
            var relevance = new ExplicitRelevance(1);
            b.Writer.Relevance = relevance; b.Writer.DespawnIrrelevant = true;
            b.Ghosts.Gate = new Gate(b.Writer);
            var client = b.Peers[0];
            int id = b.Spawn();
            uint net = b.Server.Get<NetworkId>(id).Value;
            var buffer = new byte[1024];
            ushort sequence = 0;
            int Send(bool arrives, bool? reported)
            {
                b.Tick++;
                b.History.Save(b.Server, b.Tick); b.History.TryGet(b.Tick, out var state);
                b.Writer.BeginTick(state, b.Tick);
                int size = b.Writer.WriteSnapshot(0, b.History, 0, buffer);
                if (size == 0) return 0;
                b.Writer.OnPacketSent(0, ++sequence);
                if (arrives) Check.That(client.Reader.Apply(client.World, client.Map, buffer.AsSpan(0, size), out _), "it reads");
                if (reported == true) b.Writer.OnPacketAcked(0, sequence);
                if (reported == false) b.Writer.OnPacketLost(0, sequence);
                return size;
            }
            Send(arrives: true, reported: false);
            Check.That(client.Map.TryGetEntity(net, out _) && b.Writer.LastAckedTick(0, net) == -1, "the client has it, the server does not know");
            if (hide) relevance.Hide(0, net); else b.Kill(id);
            for (int i = 0; i < 200; i++) { b.Tick++; b.History.Save(b.Server, b.Tick); }
            b.History.TryGet(b.Tick, out var later); b.Writer.BeginTick(later, b.Tick);
            Check.That(!b.Writer.HasForgotten(0, net), "so its id is not free, however long ago that was");
            Check.That(Send(arrives: false, reported: false) > 0 && Send(arrives: true, reported: true) > 0, "it is told until it says it heard");
            Check.That(!client.Map.TryGetEntity(net, out _) && client.Map.Count == 0, $"gone (hidden: {hide})");
            Check.That(Send(true, true) == 0, "and that is all");
            if (!hide) continue;
            relevance.Show(0, net);
            Send(true, true);
            Check.That(client.Map.TryGetEntity(net, out _) && b.Writer.LastAckedTick(0, net) == b.Tick, "shown again");
        }
    }

    /// <summary>An id no server hands out is a damaged packet: refused before any table grows to hold it.</summary>
    [Test]
    public static void HugeNetworkIdsAreRefused()
    {
        var (_, replication) = Registries();
        foreach (uint net in new[] { NetworkId.DefaultLimit, 100_000_000u, 0x7FFFFFFFu, 0x80000000u, uint.MaxValue })
            foreach (uint kind in new[] { 0u, 1u, 2u })
                foreach (bool apply in new[] { true, false })
                {
                    var world = new EcsWorld(); var map = new GhostMap(world); var reader = new SnapshotReader(replication);
                    var bytes = new byte[64];
                    var w = new BitWriter(bytes);
                    w.WriteInt32(5); w.WriteBits(0, 16); w.WriteSignedBits(0, 8); w.WriteBits(1, 16); w.WriteBits(32, SnapshotWriter.IdBitsBits);
                    w.WriteBits(net, 32); w.WriteBits(kind, 2);
                    w.Flush();
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    Check.That(!reader.Apply(world, map, bytes, out _, apply), $"{net} is refused");
                    long took = GC.GetAllocatedBytesForCurrentThread() - before;
                    Check.That(took < 10_000 && map.Count == 0 && map.Capacity <= 256, $"{net}: {took} bytes");
                }
        var here = new EcsWorld();
        var small = new GhostMap(here) { ShellsForReferences = true, IdLimit = 10 };
        Check.That(small.TryToLocal(9, out _) && !small.TryToLocal(10, out _) && !small.TryToLocal(uint.MaxValue, out _) && small.ShellsMade == 1, "nor does a reference make one");
        var table = new GhostTable(here) { IdLimit = 3 };
        table.Register(here.Create()); table.Register(here.Create());
        bool thrown = false;
        try { table.Register(here.Create()); } catch (InvalidOperationException) { thrown = true; }
        Check.That(thrown && table.LastId == 2, "a server that runs out says so, rather than sending what clients refuse");
    }

    /// <summary>More ghosts in the packets under way than the ring of sent ids holds: an acknowledgement whose ids are overwritten counts for nothing.</summary>
    [Test]
    public static void AnAcknowledgementWithOverwrittenIdsIsIgnored()
    {
        var b = new Bench(5);
        // Room for 1 packet x 256 ids: the second packet of 200 wraps over the first one's.
        var writer = new SnapshotWriter(b.Replication, b.Simulation, 1, 1);
        for (int i = 0; i < 400; i++) b.Spawn();
        var buffer = new byte[1 << 16];
        b.Tick = 1;
        b.History.Save(b.Server, 1); b.History.TryGet(1, out var state);
        writer.BeginTick(state, 1);
        writer.WriteSnapshot(0, b.History, 0, buffer);
        writer.OnPacketSent(0, 1);
        writer.OnPacketAcked(0, 1);
        int acked = 0;
        for (uint id = 1; id <= 400; id++) if (writer.LastAckedTick(0, id) >= 0) acked++;
        Check.That(acked == 0, $"{acked} of 400 ghosts count as received by a record that lost some of its ids");
    }

    /// <summary>The candidates a packet takes come in the order a full sort gives, however many are taken at a time.</summary>
    [Test]
    public static void TheFirstCandidatesComeInOrder()
    {
        var random = new Random(31);
        for (int round = 0; round < 400; round++)
        {
            int count = random.Next(1, 700), spread = random.Next(1, 4) switch { 1 => 2, 2 => 40, _ => int.MaxValue };
            var items = Enumerable.Range(1, count).Select(i => new SnapshotWriter.Candidate { NetId = (uint)i, Priority = random.Next(spread) }).ToArray();
            if (round % 5 == 0) Array.Sort(items, (a, b) => a.Priority.CompareTo(b.Priority)); else if (round % 5 == 1) random.Shuffle(items);
            var expected = items.OrderByDescending(c => c.Priority).ThenBy(c => c.NetId).ToArray();
            for (int from = 0; from < count;)
            {
                int take = Math.Min(random.Next(1, 200), count - from);
                SnapshotWriter.SortFirst(items, from, count, take);
                for (int i = from; i < from + take; i++) Check.That(items[i].NetId == expected[i].NetId, $"round {round}: place {i} of {count}");
                from += take;
            }
        }
    }
}
