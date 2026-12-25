using CodexECS;
using CodexNetworking.FixedPoint;
using CodexNetworking.History;
using CodexNetworking.Serialization;
using CodexNetworking.Sync.InputSync;
using CodexNetworking.Transport;
using CodexNetworking.Transport.Simulator;

namespace CodexEngine.Tests;

/// <summary>Deterministic lockstep with rollback: sessions against each other over a lossy pipe, and the relay with joins, leaves and rejoins.</summary>
static class NetInputSyncTests
{
    public struct Pad { public sbyte X, Y; public byte Fire; }
    public struct Pawn : IComponent { public Fix64 X, Y; public int Peer, Hits; }
    public struct Shot : IComponent { public Fix64 X, Dx; public int Left, From; }
    public struct Luck : IComponent { public FixRandom Random; }

    static SimulationRegistry Registry()
    {
        var registry = new SimulationRegistry();
        registry.Register<Pawn>();
        registry.Register<Shot>();
        registry.Register<Luck>();
        registry.Seal();
        return registry;
    }

    /// <summary>Pawns move and shoot by their inputs; at most a few dozen entities at once.</summary>
    sealed class Game : IInputStep<Pad>
    {
        public readonly EcsWorld World = new();
        readonly EcsFilter _pawns, _shots, _luck;
        public int Resimulated;

        public Game(int peers, bool empty = false)
        {
            _pawns = World.Filter().With<Pawn>().Build(gateSystem: false);
            _shots = World.Filter().With<Shot>().Build(gateSystem: false);
            _luck = World.Filter().With<Luck>().Build(gateSystem: false);
            if (empty) return;
            World.Add(World.Create(), new Luck { Random = new FixRandom(5) });
            for (int i = 0; i < peers; i++) World.Add(World.Create(), new Pawn { Peer = i, X = i * 10 });
        }

        static List<int> Sorted(EcsFilter filter) { var ids = new List<int>(); foreach (int id in filter) ids.Add(id); ids.Sort(); return ids; }

        public void Step(EcsWorld world, int tick, ReadOnlySpan<Pad> inputs, bool resimulating)
        {
            if (resimulating) Resimulated++;
            ref var luck = ref world.Get<Luck>(Sorted(_luck)[0]);
            FixRandom random = luck.Random;
            foreach (int id in Sorted(_shots))
            {
                ref var shot = ref world.Get<Shot>(id);
                shot.X += shot.Dx;
                bool over = --shot.Left <= 0;
                foreach (int target in _pawns)
                {
                    ref var pawn = ref world.Get<Pawn>(target);
                    if (pawn.Peer != shot.From && Fix64.Abs(pawn.X - shot.X) < 1) { pawn.Hits++; over = true; }
                }
                if (over) world.Delete(id);
            }
            var pawns = Sorted(_pawns);
            foreach (int id in pawns)
            {
                Pawn pawn = world.Get<Pawn>(id);
                Pad pad = inputs[pawn.Peer];
                pawn.X += pad.X * Fix64.Half + random.Range(0, Fix64.FromFraction(1, 10));
                pawn.Y += pad.Y * Fix64.Half;
                world.Get<Pawn>(id) = pawn;
                if (pad.Fire != 0 && world.EntitiesCount < 50)
                    world.Add(world.Create(), new Shot { X = pawn.X, Dx = random.NextBool() ? 2 : -2, Left = random.NextInt(3, 12), From = pawn.Peer });
            }
            world.Get<Luck>(Sorted(_luck)[0]).Random = random;
        }
    }

    static Pad Press(int peer, int tick, Random random) => new() { X = (sbyte)random.Next(-1, 2), Y = (sbyte)(tick / 20 % 3 - 1), Fire = (byte)(random.Next(12) == 0 ? 1 : 0) };

    /// <summary>Sessions connected each to each by a pipe with delay and loss.</summary>
    sealed class Mesh
    {
        public InputSyncSession<Pad>[] Sessions;
        public Game[] Games;
        public Random Random;
        public double Loss;
        public int Delay = 3;
        public int Turn;
        public List<(int Tick, int From, int By)> Desyncs = [];
        readonly List<(int At, int From, int To, bool Hash, byte[] Data)> _wire = [];
        public readonly Random[] Hands;

        public Mesh(InputSyncConfig config, int seed)
        {
            Random = new Random(seed);
            Sessions = new InputSyncSession<Pad>[config.PeerCount];
            Games = new Game[config.PeerCount];
            Hands = new Random[config.PeerCount];
            for (int p = 0; p < config.PeerCount; p++)
            {
                int me = p;
                Hands[p] = new Random(seed * 100 + p);
                Games[p] = new Game(config.PeerCount);
                Sessions[p] = new InputSyncSession<Pad>(Games[p].World, Games[p], Registry(), config, p);
                Sessions[p].Desynced += (tick, peer) => Desyncs.Add((tick, peer, me));
                Sessions[p].RollbackFailed += tick => throw new InvalidOperationException($"rollback to {tick} failed");
                Sessions[p].Start(allPeersPresent: true);
            }
        }

        public void Run(int turns, Func<int, bool> plays = null)
        {
            var buffer = new byte[1200];
            for (int end = Turn + turns; Turn < end; Turn++)
            {
                foreach (var packet in _wire.Where(w => w.At <= Turn).OrderBy(_ => Random.Next()).ToArray())
                {
                    _wire.Remove(packet);
                    if (packet.Hash) Check.That(Sessions[packet.To].ReceiveHash(packet.From, packet.Data), "a hash");
                    else Check.That(Sessions[packet.To].ReceiveInputs(packet.From, packet.Data), "inputs");
                }
                for (int p = 0; p < Sessions.Length; p++)
                {
                    if (plays != null && !plays(p)) continue;
                    var session = Sessions[p];
                    if (!session.TryGetInput(p, session.LocalInputTick, out _, out _)) session.SubmitLocalInput(Press(p, session.LocalInputTick, Hands[p]));
                    session.TryAdvance();
                    void Send(int size, bool hash)
                    {
                        if (size == 0) return;
                        for (int to = 0; to < Sessions.Length; to++)
                            if (to != p && (hash || Random.NextDouble() >= Loss)) _wire.Add((Turn + 1 + Random.Next(Delay), p, to, hash, buffer[..size]));
                    }
                    Send(session.WriteInputs(buffer), false);
                    Send(session.WriteHash(buffer), true);
                }
            }
        }

        public int VerifyHashes()
        {
            int compared = 0;
            int confirmed = Sessions.Min(s => Math.Min(s.ConfirmedTick + 1, s.Tick));
            for (int tick = Math.Max(0, confirmed - 60); tick <= confirmed; tick++)
            {
                if (!Sessions[0].Loop.TryHash(tick, out ulong hash)) continue;
                bool all = true;
                foreach (var s in Sessions) { if (!s.Loop.TryHash(tick, out ulong other)) { all = false; continue; } if (!s.HasPendingRollback) Check.That(other == hash, $"peer {s.LocalPeer} at tick {tick}"); }
                if (all) compared++;
            }
            return compared;
        }
    }

    [Test]
    public static void PeersAgreeUnderLossWithRollback()
    {
        for (int seed = 1; seed <= 4; seed++)
        {
            var config = new InputSyncConfig { PeerCount = 2 + seed % 3, HashInterval = 10, InputDelay = seed % 3 };
            var mesh = new Mesh(config, seed) { Loss = 0.2, Delay = 5 };
            for (int i = 0; i < 20; i++) { mesh.Run(40); Check.That(mesh.VerifyHashes() > 5, "ticks compared"); }
            Check.That(mesh.Desyncs.Count == 0, $"seed {seed}: no desync, not {string.Join(",", mesh.Desyncs.Take(3))}");
            Check.That(mesh.Sessions.All(s => s.Tick > 500) && mesh.Sessions.Sum(s => s.RollbackCount) > 50 && mesh.Games.Sum(g => g.Resimulated) == mesh.Sessions.Sum(s => s.ResimulatedTicks), $"seed {seed}: at tick {mesh.Sessions[0].Tick} after {mesh.Turn} turns, rolled back {mesh.Sessions[0].RollbackCount} times");
            // What everyone simulated is what each one pressed.
            var last = mesh.Sessions[0];
            for (int tick = last.ConfirmedTick - 50; tick <= last.ConfirmedTick; tick++)
                for (int p = 0; p < config.PeerCount; p++)
                    Check.That(last.TryGetInput(p, tick, out Pad here, out bool sure) && sure && mesh.Sessions[p].TryGetInput(p, tick, out Pad pressed, out _) && here.Equals(pressed), $"input of {p} at {tick}");
        }
    }

    [Test]
    public static void WithoutARollbackWindowItIsPlainLockstep()
    {
        var mesh = new Mesh(new InputSyncConfig { PeerCount = 3, MaxRollbackTicks = 0, InputDelay = 4, HashInterval = 7 }, 5) { Loss = 0.1, Delay = 3 };
        mesh.Run(800);
        Check.That(mesh.Sessions.All(s => s.RollbackCount == 0 && s.Tick > 400) && mesh.Sessions.Any(s => s.Stalls > 0) && mesh.VerifyHashes() > 20 && mesh.Desyncs.Count == 0, "it waits instead of guessing");
        Check.That(mesh.Sessions.Max(s => s.Tick) - mesh.Sessions.Min(s => s.Tick) <= 10, "nobody runs away");
    }

    [Test]
    public static void ASilentPeerStallsTheOthersUntilItIsDropped()
    {
        var mesh = new Mesh(new InputSyncConfig { PeerCount = 3, HashInterval = 10 }, 6);
        mesh.Run(100);
        mesh.Run(100, p => p != 2);
        int stuck = mesh.Sessions[0].Tick;
        mesh.Run(20, p => p != 2);
        Check.That(mesh.Sessions[0].Tick == stuck && mesh.Sessions[1].Tick == stuck, "at the end of the rollback window");
        int from = mesh.Sessions[0].ConfirmedThrough(2) + 1;
        Check.That(mesh.Sessions[1].ConfirmedThrough(2) + 1 == from, "both have the same of its inputs");
        foreach (var s in mesh.Sessions.Take(2)) { s.DropPeer(2, from); s.DropPeer(2, from + 5); }
        mesh.Run(200, p => p != 2);
        var a = mesh.Sessions[0];
        Check.That(a.Tick > stuck + 150 && a.IsPeerDropped(2) && !a.IsPeerActive(2) && !a.IsPeerAbsent(2) && a.DroppedFromOf(2) == from && a.CanRejoin(2) && a.IntervalCount(2) == 1 && a.LastClosedDrop(2) == from && a.LastPastDrop(2) == -1, "dropped, they go on");
        a.Loop.TryHash(a.ConfirmedTick - 5, out ulong x);
        mesh.Sessions[1].Loop.TryHash(a.ConfirmedTick - 5, out ulong y);
        Check.That(x == y && x != 0 && mesh.Desyncs.Count == 0, "and agree");
    }

    [Test]
    public static void ADesyncIsReportedByEveryPeer()
    {
        var mesh = new Mesh(new InputSyncConfig { PeerCount = 3, HashInterval = 10 }, 7) { Loss = 0.1 };
        mesh.Run(100);
        Check.That(mesh.Desyncs.Count == 0, "fine so far");
        int tick = mesh.Sessions[1].Tick;
        // (changed in the present and every snapshot a rollback could go back to: a bug would do the same)
        var broken = mesh.Sessions[1];
        broken.Loop.Rollback(tick, () => { foreach (int id in broken.World.Filter().With<Pawn>().Build(gateSystem: false)) broken.World.Get<Pawn>(id).Hits += 1; });
        for (int i = 0; i < 12; i++) { mesh.Run(1); if (mesh.VerifyDiffers(1)) break; broken.Loop.Rollback(broken.Tick, () => { foreach (int id in broken.World.Filter().With<Pawn>().Build(gateSystem: false)) broken.World.Get<Pawn>(id).Hits += 1; }); }
        mesh.Run(80);
        Check.That(mesh.Desyncs.Any(d => d.By == 0 && d.From == 1) && mesh.Desyncs.Any(d => d.By == 2 && d.From == 1) && mesh.Desyncs.Any(d => d.By == 1), "all three notice, and name the peer");
        Check.That(!mesh.Desyncs.Any(d => d.By == 0 && d.From == 2) && mesh.Desyncs.All(d => d.Tick >= tick - 10), "the sound peers agree with each other");
    }

    static bool VerifyDiffers(this Mesh mesh, int peer)
    {
        int tick = Math.Min(mesh.Sessions[0].ConfirmedTick, mesh.Sessions[peer].ConfirmedTick);
        return mesh.Sessions[0].Loop.TryHash(tick, out ulong a) && mesh.Sessions[peer].Loop.TryHash(tick, out ulong b) && a != b;
    }

    public struct Heavy { public Inline24<long> Words; }

    sealed class Summer : IInputStep<Heavy>
    {
        public readonly EcsWorld World = new();
        public readonly int Id;
        public Summer() { Id = World.Create(); World.Add(Id, new Pawn()); }
        public void Step(EcsWorld world, int tick, ReadOnlySpan<Heavy> inputs, bool resimulating) { foreach (var i in inputs) world.Get<Pawn>(Id).X = Fix64.FromRaw(world.Get<Pawn>(Id).X.Raw * 31 + i.Words[0] + i.Words[23]); }
    }

    /// <summary>More unacknowledged inputs than a packet holds (here each is 192 bytes): the oldest that fit go first, so the peers catch up.</summary>
    [Test]
    public static void InputsThatDoNotFitOnePacketGoInSeveral()
    {
        var config = new InputSyncConfig { PeerCount = 2, HashInterval = 10, MaxRollbackTicks = 16, InputDelay = 4 };
        Summer[] games = [new(), new()];
        var sessions = games.Select((g, i) => new InputSyncSession<Heavy>(g.World, g, Registry(), config, i)).ToArray();
        int desyncs = 0;
        foreach (var s in sessions) { s.Desynced += (_, _) => desyncs++; s.Start(true); }
        var buffer = new byte[1177];
        var random = new Random(1);
        for (int turn = 0; turn < 300; turn++)
            for (int p = 0; p < 2; p++)
            {
                var s = sessions[p];
                var input = new Heavy();
                input.Words[0] = random.NextInt64(); input.Words[23] = random.NextInt64();
                if (!s.TryGetInput(p, s.LocalInputTick, out _, out _)) s.SubmitLocalInput(input);
                s.TryAdvance();
                int size = s.WriteInputs(buffer);
                Check.That(size > 0, "there is always something to send");
                if (turn is < 40 or > 60) Check.That(sessions[1 - p].ReceiveInputs(p, buffer.AsSpan(0, size)), "it reads");
                size = s.WriteHash(buffer);
                if (size > 0) sessions[1 - p].ReceiveHash(p, buffer.AsSpan(0, size));
            }
        Check.That(sessions.All(s => s.Tick > 230) && desyncs == 0, $"they go on after an outage: tick {sessions[0].Tick}");
        Check.That(sessions[0].WriteInputRange(1, 100, 180, buffer) is > 1000 and <= 1177 && sessions[0].WriteInputRange(1, 100, 100, new byte[100]) == 0 && sessions[0].WriteInputRange(9, 0, 5, buffer) == 0, "a range goes as far as it fits");
    }

    [Test]
    public static void ALeaderIsToldToSlowDown()
    {
        var mesh = new Mesh(new InputSyncConfig { PeerCount = 2, MaxRollbackTicks = 20, HistoryCapacity = 128 }, 8) { Delay = 1 };
        mesh.Run(30);
        mesh.Run(12, p => p == 0); // peer 0 runs 12 ticks alone
        mesh.Run(30);
        double lead = mesh.Sessions[0].Tick - mesh.Sessions[1].Tick;
        Check.That(lead > 8 && mesh.Sessions[0].FrameAdvantage > 3 && mesh.Sessions[1].FrameAdvantage < -3, $"{lead} ticks ahead: {mesh.Sessions[0].FrameAdvantage}, {mesh.Sessions[1].FrameAdvantage}");
        Check.That(mesh.Sessions[0].RecommendedRateScale is < 1 and >= 0.9 && mesh.Sessions[1].RecommendedRateScale is > 1 and <= 1.1, "one slows down, the other speeds up");
        mesh.Run(12, p => p == 1);
        mesh.Run(20);
        Check.That(mesh.Sessions.All(s => s.RecommendedRateScale == 1 && Math.Abs(s.FrameAdvantage) <= 1), "level again");
    }

    [Test]
    public static void MalformedPacketsAreRefused()
    {
        var mesh = new Mesh(new InputSyncConfig { PeerCount = 2 }, 9);
        mesh.Run(50);
        var s = mesh.Sessions[0];
        var buffer = new byte[1200];
        int size = mesh.Sessions[1].WriteInputs(buffer);
        for (int cut = 0; cut < size; cut++) Check.That(!s.ReceiveInputs(1, buffer.AsSpan(0, cut)), $"cut at {cut}");
        Check.That(!s.ReceiveInputs(0, buffer.AsSpan(0, size)) && !s.ReceiveInputs(2, buffer.AsSpan(0, size)) && !s.ReceiveInputs(-1, buffer.AsSpan(0, size)) && !s.ReceiveInputs(1, 7, buffer.AsSpan(0, size)), "from nobody, or in our own name");
        Check.That(!s.ReceiveHash(1, buffer.AsSpan(0, 11)) && !s.ReceiveHash(0, buffer.AsSpan(0, 12)) && !s.ReceiveHash(5, buffer.AsSpan(0, 12)) && s.ReceiveHash(1, new byte[12]), "hashes");
        Check.That(!s.ApplyPeerTable(new byte[3]) && !s.ApplyPeerTable(new byte[] { 0, 0, 0, 0, 1, 2 }), "tables");
        var random = new Random(2);
        int tick = s.Tick;
        for (int i = 0; i < 20000; i++)
        {
            var bytes = new byte[random.Next(0, 60)];
            random.NextBytes(bytes);
            if (bytes.Length > 3) bytes[3] |= 0x80; // (a negative tick: one from the future would rightly be taken as the peer's)
            Check.That(!s.ReceiveInputs(1, bytes), "no garbage gets in");
            s.ReceiveHash(1, bytes);
        }
        mesh.Run(100);
        Check.That(s.Tick > tick + 80 && mesh.VerifyHashes() > 10 && mesh.Desyncs.Count == 0, "the session goes on");
        bool threw = false;
        try { _ = new InputSyncSession<Pad>(new EcsWorld(), new Game(1), Registry(), new InputSyncConfig(), 2); } catch (ArgumentOutOfRangeException) { threw = true; }
        Check.That(threw, "a peer index out of range");
    }

    [Test]
    public static void ThePeerTableCarriesJoinsAndDrops()
    {
        var config = new InputSyncConfig { PeerCount = 4, MaxIntervalsPerPeer = 3 };
        InputSyncSession<Pad> Make(int peer) { var game = new Game(4); return new InputSyncSession<Pad>(game.World, game, Registry(), config, peer); }
        InputSyncSession<Pad> host = Make(0), other = Make(1);
        host.Start();
        Check.That(host.PeerTableKnown && host.IsPeerActive(0) && host.IsPeerAbsent(1) && host.IntervalCount(1) == 0 && host.StartTick == 0, "the host starts alone");
        for (int i = 0; i < 60; i++) { host.SubmitLocalInput(default); Check.That(host.TryAdvance(), "nobody to wait for"); }
        other.StartFromHost(null, 0);
        Check.That(!other.TryAdvance() && other.Stalls == 1, "a joiner waits for the table");
        Check.That(host.SetPeerJoinTick(1, 62) && !host.SetPeerJoinTick(1, 62) && !host.SetPeerJoinTick(1, 70) && !host.SetPeerJoinTick(1, InputSyncSession<Pad>.Absent), "one join; not while active");
        host.DropPeer(2, 5);
        Check.That(!host.SetPeerJoinTick(2, 9) && host.LastClosedDrop(2) == -1, "a peer that left before joining cannot");
        host.DropPeer(1, 65);
        Check.That(!host.SetPeerJoinTick(1, 64) && host.SetPeerJoinTick(1, 80) && host.JoinTickOf(1) == 80 && host.LastPastDrop(1) == 65 && host.IntervalCount(1) == 2, "a rejoin after the drop");
        host.DropPeer(1, 70); // (before its join: closes empty at the join)
        Check.That(host.DroppedFromOf(1) == 80 && host.SetPeerJoinTick(1, 90) && host.IntervalCount(1) == 3, "a third time");
        host.DropPeer(1, 95);
        Check.That(!host.CanRejoin(1) && !host.SetPeerJoinTick(1, 100), "no room for a fourth");
        var table = new byte[200];
        int size = host.WritePeerTable(table);
        int version = other.PeerTableVersion;
        Check.That(size == 4 + 4 + 8 * 5 && host.WritePeerTable(new byte[10]) == 0, $"the table's size {size}");
        Check.That(other.ApplyPeerTable(table.AsSpan(0, size)) && other.PeerTableKnown && other.PeerTableTick == host.Tick && other.PeerTableVersion > version, "applied");
        for (int p = 0; p < 4; p++)
            Check.That(other.JoinTickOf(p) == host.JoinTickOf(p) && other.DroppedFromOf(p) == host.DroppedFromOf(p) && other.IntervalCount(p) == host.IntervalCount(p) && other.LastPastDrop(p) == host.LastPastDrop(p), $"peer {p} is the same on both");
        version = other.PeerTableVersion;
        Check.That(other.ApplyPeerTable(table.AsSpan(0, size)) && other.PeerTableVersion == version, "again changes nothing");
        host.SetLocalSpectator();
        Check.That(host.IsPeerDropped(0), "a spectator has no inputs");
    }

    [Test]
    public static void ConfigurationsAreValidated()
    {
        static bool Bad(Action<InputSyncConfig> change) { var c = new InputSyncConfig(); change(c); try { c.Validate(); return false; } catch (ArgumentException) { return true; } }
        new InputSyncConfig().Validate();
        new InputSyncConfig { PeerCount = 1, MaxRollbackTicks = 0, HistoryCapacity = 0 }.Validate();
        Check.That(Bad(c => c.PeerCount = 0) && Bad(c => c.PeerCount = 65) && Bad(c => c.InputDelay = -1) && Bad(c => c.InputDelay = 61) && Bad(c => c.MaxRollbackTicks = -1) && Bad(c => c.RedundantInputs = 0) && Bad(c => c.HashInterval = 0)
            && Bad(c => c.HistoryCapacity = 0) && Bad(c => c.HistoryCapacity = 100) && Bad(c => c.HistoryCapacity = 32) && Bad(c => c.InputBufferCapacity = 128) && Bad(c => c.PeerTimeout = 0) && Bad(c => c.HostResendEveryPumps = 0)
            && Bad(c => c.PaceGain = -1) && Bad(c => c.MaxPaceAdjust = 0.6) && Bad(c => c.MaxIntervalsPerPeer = 0) && Bad(c => c.JoinMode = JoinMode.InputReplay) && Bad(c => c.JoinChannel.Window = 5), "every bad value is refused");
    }

    // ---- the relay ----

    static readonly Address HostAddress = Address.IPv4(10, 0, 0, 1, 1);

    sealed class Relay
    {
        public sealed class Guest { public InputSyncClientLink<Pad> Link; public Game Game; public bool Frozen; public Random Hands; }

        public SimulatedNetwork Net;
        public InputSyncRelayHost<Pad> Host;
        public InputSyncSession<Pad> Session;
        public List<Guest> Guests = [];
        public double Now;
        public List<string> Desyncs = [];
        readonly InputSyncConfig _config;
        readonly NetConfig _net = new() { MaxClients = 8 };
        readonly Random _hands = new(1);

        public Relay(InputSyncConfig config, ulong seed, NetworkConditions conditions)
        {
            _config = config;
            Net = new SimulatedNetwork(seed) { Conditions = conditions };
            var game = new Game(config.PeerCount);
            Session = Make(game, 0);
            Session.Start();
            Host = new InputSyncRelayHost<Pad>(_net, Net.CreateSocket(HostAddress), new XorShiftRandom(seed), Session);
        }

        InputSyncSession<Pad> Make(Game game, int peer)
        {
            var session = new InputSyncSession<Pad>(game.World, game, Registry(), _config, peer);
            session.Desynced += (tick, from) => Desyncs.Add($"{peer} against {from} at {tick}");
            session.RollbackFailed += tick => Desyncs.Add($"{peer} cannot go back to {tick}");
            return session;
        }

        public Guest Join(ulong identity = 0)
        {
            var guest = new Guest { Hands = new Random(Guests.Count + 50) };
            guest.Link = new InputSyncClientLink<Pad>(_net, Net.CreateSocket(Address.IPv4(10, 0, 1, (byte)(Guests.Count + 1), 1)), new XorShiftRandom((ulong)Guests.Count + 70), _config, peer =>
            {
                guest.Game = new Game(_config.PeerCount, empty: _config.JoinMode == JoinMode.Snapshot);
                return Make(guest.Game, peer);
            });
            if (identity != 0) guest.Link.Identity = identity;
            guest.Link.Connect(HostAddress, Now);
            Guests.Add(guest);
            return guest;
        }

        static void Play(InputSyncSession<Pad> session, Random hands, int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                if (!session.TryGetInput(session.LocalPeer, session.LocalInputTick, out _, out _)) session.SubmitLocalInput(Press(session.LocalPeer, session.LocalInputTick, hands));
                if (!session.TryAdvance()) return;
            }
        }

        public void Run(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                Now += 1 / 60.0;
                Net.Update(Now);
                Host.Update(Now);
                Play(Session, _hands, 1);
                Host.Pump();
                foreach (var guest in Guests)
                {
                    if (guest.Frozen) continue;
                    guest.Link.Update(Now);
                    // (one behind the host simulates faster until it caught up)
                    if (guest.Link.Session != null) Play(guest.Link.Session, guest.Hands, guest.Link.Session.Tick < Session.Tick - 2 ? 6 : 1);
                    guest.Link.Pump();
                }
            }
        }

        public void Verify(string what)
        {
            Check.That(Desyncs.Count == 0, $"{what}: {string.Join("; ", Desyncs.Take(3))}");
            var sessions = Guests.Where(g => !g.Frozen && g.Link.Joined && g.Link.Client.IsConnected).Select(g => g.Link.Session).Append(Session).ToArray();
            int tick = sessions.Min(s => Math.Min(s.ConfirmedTick, s.Tick)) - 1;
            Check.That(Session.Loop.TryHash(tick, out ulong hash), $"{what}: tick {tick} is in the history");
            foreach (var s in sessions) Check.That(s.Loop.TryHash(tick, out ulong other) && other == hash, $"{what}: peer {s.LocalPeer} at tick {tick}");
        }
    }

    [Test]
    public static void GuestsJoinARunningGame()
    {
        foreach (var mode in new[] { JoinMode.Snapshot, JoinMode.InputReplay })
        {
            var config = new InputSyncConfig { PeerCount = 4, HashInterval = 10, JoinMode = mode, KeepInputLog = mode == JoinMode.InputReplay };
            var relay = new Relay(config, 3, NetworkConditions.Create(0.02, 0.02, 0.05, 0.02));
            relay.Run(100);
            var a = relay.Join();
            relay.Run(120);
            Check.That(a.Link.Joined && a.Link.Peer == 1 && relay.Host.ActivePeers == 2 && relay.Host.ConnectedPeers == 2 && relay.Host.IdentityOf(1) == a.Link.Identity, $"{mode}: the first is in");
            Check.That(mode == JoinMode.InputReplay || a.Link.SnapshotSize > 0 && a.Link.SnapshotReceived == a.Link.SnapshotSize, "by a snapshot");
            relay.Verify($"{mode}, one guest");
            relay.Run(600); // (longer than the input ring: a replay must not lose the old inputs to the new ones)
            var b = relay.Join();
            var c = relay.Join();
            relay.Run(400);
            Check.That(b.Link.Joined && c.Link.Joined && relay.Host.ActivePeers == 4, $"{mode}: all are in");
            relay.Verify($"{mode}, three guests");
            var late = relay.Join();
            relay.Run(60);
            Check.That(!late.Link.Joined && late.Link.Peer == -1 && !late.Link.Client.IsConnected, "a fifth is turned away");
            Check.That(relay.Session.Tick > 1100 && a.Link.Session.RollbackCount > 0, $"{mode}: it ran on: {relay.Session.Tick}");
        }
    }

    [Test]
    public static void AGuestLeavesAndComesBackUnderItsIdentity()
    {
        foreach (var mode in new[] { JoinMode.Snapshot, JoinMode.InputReplay })
        {
            var config = new InputSyncConfig { PeerCount = 3, HashInterval = 10, PeerTimeout = 1, JoinMode = mode, KeepInputLog = mode == JoinMode.InputReplay };
            var relay = new Relay(config, 4, NetworkConditions.Create(0.02, 0.01, 0.03, 0));
            var a = relay.Join(111);
            var b = relay.Join(222);
            relay.Run(300);
            Check.That(a.Link.Joined && b.Link.Joined, "both in");
            relay.Verify("two guests");
            int peer = b.Link.Peer;
            b.Link.Dispose();
            relay.Run(150);
            Check.That(relay.Session.IsPeerDropped(peer) && relay.Host.ActivePeers == 2, "one left");
            relay.Verify($"{mode}, one left");
            var again = relay.Join(222);
            relay.Run(300);
            Check.That(again.Link.Joined && again.Link.Peer == peer && relay.Host.Rejoins == 1 && relay.Host.ActivePeers == 3, $"{mode}: back as the same peer");
            Check.That(a.Link.Session.IntervalCount(peer) == 2, "the others know both of its times");
            relay.Verify($"{mode}, it came back");
            // One that hangs is dropped after the timeout, and the rest play on.
            again.Frozen = true;
            int tick = relay.Session.Tick;
            relay.Run(300);
            Check.That(relay.Host.TimedOut == 1 && relay.Session.Tick > tick + 150 && relay.Host.ActivePeers == 2, "a silent guest is timed out");
            relay.Verify($"{mode}, one hung");
            relay.Host.Dispose();
            relay.Run(10);
            Check.That(!a.Link.Client.IsConnected, "the host closed");
        }
    }

    /// <summary>Bursts of heavy loss: what the senders' redundancy no longer covers comes from the host's buffers.</summary>
    [Test]
    public static void TheHostFillsGaps()
    {
        var relay = new Relay(new InputSyncConfig { PeerCount = 3, HashInterval = 10, RedundantInputs = 1, HostResendDelayTicks = 4, HistoryCapacity = 128 }, 5, NetworkConditions.Create(0.03, 0.02, 0.02, 0));
        var a = relay.Join();
        var b = relay.Join();
        relay.Run(200);
        for (int i = 0; i < 12; i++)
        {
            relay.Net.Conditions = NetworkConditions.Create(0.03, 0.02, 0.5, 0);
            relay.Run(20);
            relay.Net.Conditions = NetworkConditions.Create(0.03, 0.02, 0.02, 0);
            relay.Run(60);
        }
        relay.Verify("after the bursts");
        Check.That(relay.Host.GapFills > 0 && a.Link.Joined && b.Link.Joined && relay.Session.Tick > 800, $"{relay.Host.GapFills} gaps filled, tick {relay.Session.Tick}");
    }

    [Test]
    public static void GarbageFromAGuestNeverThrows()
    {
        var relay = new Relay(new InputSyncConfig { PeerCount = 3, HashInterval = 10 }, 6, NetworkConditions.Create(0.02, 0, 0, 0));
        var a = relay.Join();
        relay.Run(120);
        var random = new Random(3);
        for (int i = 0; i < 20000; i++)
        {
            var bytes = new byte[random.Next(0, 40)];
            random.NextBytes(bytes);
            if (bytes.Length > 1) { bytes[0] = (byte)random.Next(0, 9); bytes[1] = (byte)random.Next(0, 4); }
            if (bytes.Length > 5) bytes[5] |= 0x80; // (negative ticks only: others would be taken for this guest's own inputs)
            relay.Host.OnPacket(0, 0, bytes);
            // (control and join packets are the host's word)
            if (bytes.Length > 1 && bytes[0] is InputSyncPacket.Control or InputSyncPacket.Join) continue;
            a.Link.OnPacket(0, 0, bytes);
        }
        relay.Run(120);
        relay.Verify("after the garbage");
        static bool Throws(Action x) { try { x(); return false; } catch (ArgumentException) { return true; } }
        var session = a.Link.Session;
        Check.That(Throws(() => new InputSyncRelayHost<Pad>(new NetConfig(), relay.Net.CreateSocket(Address.Loopback(3)), new XorShiftRandom(1), session)), "only peer 0 hosts");
        var big = new InputSyncSession<Pad>(new EcsWorld(), new Game(1), Registry(), new InputSyncConfig { PeerCount = 64, MaxIntervalsPerPeer = 16 }, 0);
        Check.That(Throws(() => new InputSyncRelayHost<Pad>(new NetConfig { MaxFragments = 2, Mtu = 1200 }, relay.Net.CreateSocket(Address.Loopback(4)), new XorShiftRandom(1), big)) && Throws(() => new InputSyncRelayHost<Pad>(new NetConfig { Mtu = 500 }, relay.Net.CreateSocket(Address.Loopback(5)), new XorShiftRandom(1), relay.Session)), "a table or a join message that does not fit");
    }

    /// <summary>The same link connecting again introduces itself anew: it gets its old index and a new session at the host's tick.</summary>
    [Test]
    public static void ALinkReconnectsUnderItsIdentity()
    {
        foreach (var mode in new[] { JoinMode.Snapshot, JoinMode.InputReplay })
        {
            var config = new InputSyncConfig { PeerCount = 3, HashInterval = 10, PeerTimeout = 1, JoinMode = mode, KeepInputLog = mode == JoinMode.InputReplay };
            var relay = new Relay(config, 5, NetworkConditions.Create(0.02, 0.01, 0.03, 0));
            var a = relay.Join();
            var b = relay.Join();
            relay.Run(300);
            int peer = b.Link.Peer;
            var before = b.Link.Session;
            Check.That(a.Link.Joined && b.Link.Joined, "both in");
            for (int again = 1; again <= 3; again++) // (three times: by then its first inputs have left the host's ring)
            {
                b.Link.Client.Disconnect();
                relay.Run(120);
                Check.That(relay.Session.IsPeerDropped(peer) && b.Link.Session == before, $"{mode}: gone, its last session still there to look at");
                b.Link.Connect(HostAddress, relay.Now);
                relay.Run(300);
                Check.That(b.Link.Joined && b.Link.Peer == peer && b.Link.Session != before && relay.Host.Rejoins == again, $"{mode}: back as the same peer in a new session");
                before = b.Link.Session;
                relay.Verify($"{mode}, it came back");
            }
        }
    }
}
