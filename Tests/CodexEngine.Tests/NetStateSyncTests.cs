using CodexECS;
using CodexNetworking.History;
using CodexNetworking.Serialization;
using CodexNetworking.Sync.StateSync;
using CodexNetworking.Transport;
using CodexNetworking.Transport.Simulator;

namespace CodexEngine.Tests;

/// <summary>Server and clients of the state sync together over the simulated network: prediction, reconciliation, ghosts, events and messages.</summary>
static class NetStateSyncTests
{
    public struct Command { public int X, Y; }
    public struct Avatar : IComponent { public int X, Y; }
    public struct Drone : IComponent { public float X; public int Beat; }
    public struct Boom : IComponent { public int Power; }

    sealed class DroneBlend : IInterpolator<Drone>
    {
        public Drone Interpolate(in Drone from, in Drone to, float alpha) => new() { X = from.X + (to.X - from.X) * alpha, Beat = from.Beat };
    }

    static void Move(EcsWorld world, int id, in Command command)
    {
        ref var avatar = ref world.Get<Avatar>(id);
        avatar.X += Math.Clamp(command.X, -5, 5);
        avatar.Y += Math.Clamp(command.Y, -5, 5);
    }

    static (SimulationRegistry, ReplicationRegistry) Registries()
    {
        NetInterpolator<Drone>.Instance = new DroneBlend();
        var simulation = new SimulationRegistry();
        simulation.Register<NetworkId>();
        simulation.Register<NetworkOwner>();
        simulation.Register<Avatar>();
        simulation.Register<Drone>();
        simulation.Seal();
        var replication = new ReplicationRegistry();
        replication.Register<NetworkOwner>();
        replication.Register<Avatar>(ReplicationFlags.Predicted);
        replication.Register<Drone>(ReplicationFlags.Interpolated);
        replication.Register<Boom>(ReplicationFlags.Event);
        replication.Seal(simulation);
        return (simulation, replication);
    }

    /// <summary>The server's game: an avatar per connected client moved by its input, and drones that come and go.</summary>
    sealed class ServerGame : IServerStep<Command>
    {
        public StateSyncServer<Command> Server;
        public GhostTable Ghosts;
        public readonly int[] Avatars = new int[8];
        public readonly List<int> Drones = [];
        public Action<EcsWorld, int> Extra;
        public int Nudge;

        public void Step(EcsWorld world, int tick, ReadOnlySpan<Command> inputs, ReadOnlySpan<bool> connected)
        {
            for (int c = 0; c < connected.Length; c++)
            {
                if (connected[c] && Avatars[c] == 0)
                {
                    int id = Avatars[c] = world.Create();
                    world.Add(id, new Avatar { X = c * 100 });
                    world.Add(id, new NetworkOwner { Client = c });
                    Ghosts.Register(id);
                }
                else if (!connected[c] && Avatars[c] != 0)
                {
                    Ghosts.Release(world.Get<NetworkId>(Avatars[c]).Value);
                    world.Delete(Avatars[c]);
                    Avatars[c] = 0;
                }
                if (Avatars[c] != 0) Move(world, Avatars[c], inputs[c]);
            }
            if (Nudge != 0) { foreach (int id in Avatars) if (id != 0) world.Get<Avatar>(id).X += Nudge; Nudge = 0; }
            foreach (int id in Drones) { ref var drone = ref world.Get<Drone>(id); drone.X = tick + 1; drone.Beat = tick + 1; }
            Extra?.Invoke(world, tick);
        }

        public int AddDrone(EcsWorld world) { int id = world.Create(); world.Add(id, new Drone()); Ghosts.Register(id); Drones.Add(id); return id; }
    }

    sealed class ClientGame : IPredictionStep<Command>
    {
        public StateSyncClient<Command> Client;
        public EcsFilter Avatars;
        public int Resimulated;
        public void Step(EcsWorld world, int tick, in Command input, bool resimulating)
        {
            if (resimulating) Resimulated++;
            foreach (int id in Avatars) if (world.Have<NetworkOwner>(id) && world.Get<NetworkOwner>(id).Client == Client.ClientIndex) Move(world, id, input);
        }
    }

    sealed class Player
    {
        public StateSyncClient<Command> Client;
        public ClientGame Game;
        public readonly TickClock Clock = new(Dt);
        public Func<int, Command> Hands = tick => new Command { X = tick % 7 - 3, Y = tick / 10 % 3 - 1 };
        public readonly Dictionary<int, (int X, int Y)> Predicted = [];
        public EcsFilter Avatars;

        public int Mine()
        {
            foreach (int id in Avatars) if (Client.World.Have<NetworkOwner>(id) && Client.World.Get<NetworkOwner>(id).Client == Client.ClientIndex) return id;
            return 0;
        }
    }

    const double Dt = 1 / 60.0;
    static readonly Address ServerAddress = Address.IPv4(10, 0, 0, 1, 1);

    sealed class Session
    {
        public SimulatedNetwork Net;
        public StateSyncServer<Command> Server;
        public ServerGame Game = new();
        public List<Player> Players = [];
        public double Now;
        public Dictionary<(int Tick, int Client), (int X, int Y)> Truth = [];
        readonly NetConfig _net;
        readonly StateSyncConfig _config;

        public Session(ulong seed, int players, NetworkConditions conditions, StateSyncConfig config = null, NetConfig net = null)
        {
            _config = config ?? new StateSyncConfig();
            _net = net ?? new NetConfig { MaxClients = 4 };
            Net = new SimulatedNetwork(seed) { Conditions = conditions };
            var world = new EcsWorld();
            var (simulation, replication) = Registries();
            Game.Ghosts = new GhostTable(world);
            Server = new StateSyncServer<Command>(_net, Net.CreateSocket(ServerAddress), new XorShiftRandom(seed + 1), world, Game, simulation, replication, _config);
            Game.Server = Server;
            Game.Ghosts.Gate = Server;
            Server.Start();
            for (int i = 0; i < players; i++) Join(seed + 10 + (ulong)i);
        }

        public Player Join(ulong seed)
        {
            var world = new EcsWorld();
            var (simulation, replication) = Registries();
            var player = new Player { Game = new ClientGame(), Avatars = world.Filter().With<Avatar>().Build(gateSystem: false) };
            player.Game.Avatars = player.Avatars;
            player.Client = new StateSyncClient<Command>(_net, Net.CreateSocket(Address.IPv4(10, 0, 1, (byte)(Players.Count + 1), 1)), new XorShiftRandom(seed), world, player.Game, simulation, replication, _config);
            player.Game.Client = player.Client;
            player.Client.Connect(ServerAddress, Now);
            Players.Add(player);
            return player;
        }

        public void Run(int frames, Action frame = null)
        {
            for (int i = 0; i < frames; i++)
            {
                Now += Dt;
                Net.Update(Now);
                Server.Update(Now);
                Server.Step();
                for (int c = 0; c < Game.Avatars.Length && c < 4; c++) if (Game.Avatars[c] != 0) { var a = Server.World.Get<Avatar>(Game.Avatars[c]); Truth[(Server.Tick, c)] = (a.X, a.Y); }
                foreach (var player in Players)
                {
                    var client = player.Client;
                    client.Update(Now);
                    player.Clock.RateScale = client.RecommendedRateScale;
                    for (int ticks = player.Clock.Advance(Dt); ticks > 0; ticks--)
                    {
                        client.SubmitInput(player.Hands(client.Tick));
                        client.Advance();
                        int mine = client.IsReady ? player.Mine() : 0;
                        if (mine != 0) player.Predicted[client.Tick] = (client.World.Get<Avatar>(mine).X, client.World.Get<Avatar>(mine).Y);
                    }
                    client.SendInputs();
                    client.SendMessages();
                }
                frame?.Invoke();
            }
        }
    }

    [Test]
    public static void PredictionMatchesTheServerWithoutLoss()
    {
        var s = new Session(1, 2, NetworkConditions.Create(0.05, 0, 0, 0));
        Check.That(!s.Players[0].Client.IsReady && s.Players[0].Client.ClientIndex == -1, "nothing yet");
        s.Run(300);
        foreach (var player in s.Players) player.Predicted.Clear();
        int snaps = s.Players.Sum(p => p.Client.HardSnaps);
        s.Run(600);
        s.Run(30, () => { });
        foreach (var player in s.Players)
        {
            var client = player.Client;
            Check.That(client.IsReady && client.Tick > s.Server.Tick && client.LastAppliedTick <= s.Server.Tick && client.LastInputLead is >= 1 and <= 5, $"ahead of the server, in time: lead {client.LastInputLead}");
            int compared = 0;
            foreach (var (tick, where) in player.Predicted)
                if (tick <= s.Server.Tick) { Check.That(s.Truth[(tick, client.ClientIndex)] == where, $"client {client.ClientIndex}, tick {tick}: predicted {where}, was {s.Truth[(tick, client.ClientIndex)]}"); compared++; }
            Check.That(compared > 550 && client.Reconciliations > 500 && player.Game.Resimulated > 1000, $"{compared} ticks predicted right the first time");
        }
        Check.That(s.Players.Sum(p => p.Client.HardSnaps) == snaps && s.Server.InputLead(0) >= 1 && s.Server.IsClientConnected(1) && !s.Server.IsClientConnected(3) && !s.Server.IsClientConnected(-1), "steady");
        // Each sees the other where the server had it at the last snapshot.
        foreach (var player in s.Players)
            foreach (int id in player.Avatars)
            {
                int owner = player.Client.World.Get<NetworkOwner>(id).Client;
                if (owner == player.Client.ClientIndex) continue;
                var seen = player.Client.World.Get<Avatar>(id);
                Check.That(s.Truth[(player.Client.LastAppliedTick, owner)] == (seen.X, seen.Y), "the other avatar is the snapshot's");
            }
    }

    /// <summary>Loss, jitter, duplicates and drones coming and going: once the network is quiet every client holds the server's world.</summary>
    [Test]
    public static void ClientsConvergeAfterABadNetwork()
    {
        for (ulong seed = 1; seed <= 3; seed++)
        {
            var s = new Session(seed, 3, NetworkConditions.Create(0.04, 0.04, 0.1, 0.05), new StateSyncConfig { SnapshotEncodingLanes = seed == 2 ? 3 : 1, SnapshotInterval = seed == 3 ? 3 : 1 });
            var random = new Random((int)seed);
            for (int i = 0; i < 10; i++) s.Game.AddDrone(s.Server.World);
            s.Run(900, () =>
            {
                if (random.Next(8) == 0) s.Game.AddDrone(s.Server.World);
                if (random.Next(8) == 0 && s.Game.Drones.Count > 3)
                {
                    int at = random.Next(s.Game.Drones.Count), id = s.Game.Drones[at];
                    s.Game.Drones.RemoveAt(at);
                    s.Game.Ghosts.Release(s.Server.World.Get<NetworkId>(id).Value);
                    s.Server.World.Delete(id);
                }
            });
            s.Net.Conditions = NetworkConditions.Create(0.04, 0, 0, 0);
            s.Run(200);
            foreach (var player in s.Players)
            {
                var client = player.Client;
                Check.That(client.Ghosts.Count == s.Game.Drones.Count + 3, $"seed {seed}: {client.Ghosts.Count} ghosts for {s.Game.Drones.Count} drones and 3 avatars");
                foreach (int id in s.Game.Drones)
                {
                    Check.That(client.Ghosts.TryGetEntity(s.Server.World.Get<NetworkId>(id).Value, out Entity e), "every drone is there");
                    Check.That(client.World.Get<Drone>((int)(uint)e.Val).Beat == client.LastAppliedTick, "as of the last snapshot");
                }
                foreach (var (tick, where) in player.Predicted) if (tick > s.Server.Tick - 60 && tick <= s.Server.Tick) Check.That(s.Truth[(tick, client.ClientIndex)] == where, "prediction is right again");
                Check.That(client.Reader.MissingBaselines == 0, "no lost baselines");
            }
            Check.That(s.Game.Ghosts.Reused > 0, "ids came back into use");
        }
    }

    [Test]
    public static void AMispredictionIsCorrectedAndSmoothed()
    {
        var s = new Session(4, 1, NetworkConditions.Create(0.05, 0, 0, 0));
        s.Run(120);
        var player = s.Players[0];
        var client = player.Client;
        var smoother = new CorrectionSmoother<Avatar>(client.World, new AvatarMath()) { SnapMagnitude = 500 };
        client.World.Add(player.Mine(), new CorrectionOffset<Avatar>());
        smoother.Attach(client);
        s.Run(60);
        Check.That(smoother.Corrections == 0, "right predictions need no correction");
        s.Game.Nudge = 40; // something the client cannot foresee
        float drawn = smoother.Smoothed(player.Mine()).X, largest = 0;
        s.Run(40, () =>
        {
            smoother.Decay(Dt);
            float next = smoother.Smoothed(player.Mine()).X;
            largest = Math.Max(largest, Math.Abs(next - drawn));
            drawn = next;
        });
        Check.That(smoother.Corrections == 1 && smoother.LargestError == 40 && smoother.Snaps == 0, $"one correction of 40, not {smoother.LargestError}");
        Check.That(largest < 20 && client.World.Get<Avatar>(player.Mine()).X == s.Truth[(client.LastAppliedTick, 0)].X + Enumerable.Range(client.LastAppliedTick, client.Tick - client.LastAppliedTick).Sum(t => player.Hands(t).X), $"the simulation jumped, what is drawn moved at most {largest} a frame");
        Check.That(Math.Abs(drawn - client.World.Get<Avatar>(player.Mine()).X) <= 1, "and arrived");
        s.Game.Nudge = 9000;
        s.Run(20);
        Check.That(smoother.Snaps == 1 && smoother.Smoothed(player.Mine()).X == client.World.Get<Avatar>(player.Mine()).X, "a teleport is not smoothed");
        smoother.Detach(client);
        smoother.Detach<Command>(null);
        s.Game.Nudge = 40;
        s.Run(20);
        Check.That(smoother.Corrections == 2, "detached");
    }

    sealed class AvatarMath : IOffsetMath<Avatar>
    {
        public Avatar Difference(in Avatar before, in Avatar after) => new() { X = before.X - after.X, Y = before.Y - after.Y };
        public Avatar Add(in Avatar value, in Avatar offset) => new() { X = value.X + offset.X, Y = value.Y + offset.Y };
        public Avatar Scale(in Avatar offset, float factor) => new() { X = (int)(offset.X * factor), Y = (int)(offset.Y * factor) };
        public float Magnitude(in Avatar offset) => MathF.Sqrt((float)offset.X * offset.X + (float)offset.Y * offset.Y);
    }

    [Test]
    public static void InterpolationFollowsTheReceivedValues()
    {
        var s = new Session(4, 1, NetworkConditions.Create(0.05, 0.02, 0.05, 0), new StateSyncConfig { SnapshotInterval = 3, InterpolationDelayTicks = 6 });
        int drone = s.Game.AddDrone(s.Server.World);
        s.Players[0].Client.UpdateInterpolation(0);
        s.Run(120);
        var client = s.Players[0].Client;
        uint net = s.Server.World.Get<NetworkId>(drone).Value;
        client.Ghosts.TryGetEntity(net, out Entity e);
        for (int i = 0; i < 100; i++)
        {
            s.Run(1);
            double at = client.RenderTick(0.25);
            client.UpdateInterpolation(at);
            var shown = client.World.Get<Interpolated<Drone>>((int)(uint)e.Val);
            Check.That(client.LastRenderTick == at && at == client.LastAppliedTick - 6 + 0.25, "the time drawn");
            Check.That(shown.FromTick <= at && shown.ToTick >= at && shown.ToTick - shown.FromTick <= 15, $"between {shown.FromTick} and {shown.ToTick} for {at}");
            // (a drone's X is the tick it is of: the blend of two ticks is the time itself)
            Check.That(Math.Abs(shown.Value.X - at) < 1e-3 && shown.Value.Beat == shown.FromTick, $"{shown.Value.X} at {at}");
            Check.That(client.TrySample<Drone>(net, at, out var sampled) && sampled.X == shown.Value.X, "the same by hand");
        }
        Check.That(client.TrySample<Drone>(net, 1e6, out var last) && last.Beat == client.LastAppliedTick, "after the newest: the newest");
        Check.That(client.TrySample<Drone>(net, -5, out var first) && first.Beat < client.LastAppliedTick - 20, "before the oldest: the oldest");
        Check.That(!client.TrySample<Drone>(9999, 5, out _) && !client.TrySample<Interpolated<Drone>>(net, 5, out _), "unknown ghosts and components have none");
    }

    /// <summary>Every event reaches every client once, in order, lives one frame, and none is merged away.</summary>
    [Test]
    public static void EventsArriveOnceEachAndLiveOneFrame()
    {
        var s = new Session(6, 2, NetworkConditions.Create(0.04, 0.03, 0.1, 0.1));
        int drone = s.Game.AddDrone(s.Server.World);
        s.Run(120);
        int sent = 0;
        s.Game.Extra = (world, tick) => { if (tick % 3 == 0 && sent < 100) world.Add(drone, new Boom { Power = ++sent }); };
        uint net = s.Server.World.Get<NetworkId>(drone).Value;
        var seen = new List<int>[] { [], [] };
        s.Run(600, () =>
        {
            for (int c = 0; c < 2; c++)
            {
                var client = s.Players[c].Client;
                if (!client.Ghosts.TryGetEntity(net, out Entity e) || !client.World.Have<Boom>((int)(uint)e.Val)) continue;
                int power = client.World.Get<Boom>((int)(uint)e.Val).Power;
                if (seen[c].Count == 0 || seen[c][^1] != power) seen[c].Add(power);
            }
        });
        for (int c = 0; c < 2; c++)
        {
            Check.That(seen[c].SequenceEqual(Enumerable.Range(1, 100)), $"client {c} saw {seen[c].Count}: {string.Join(",", seen[c].Take(20))}");
            Check.That(s.Players[c].Client.EventsReceived == 100 && s.Players[c].Client.EventsDropped == 0, "received once each");
        }
        Check.That(s.Server.EventsQueued == 200 && !s.Server.World.Have<Boom>(drone), "queued once per client");
    }

    [Test]
    public static void AnEventMayOutrunItsGhost()
    {
        foreach (bool create in new[] { true, false })
        {
            var s = new Session(6, 1, NetworkConditions.Create(0.02, 0, 0, 0), new StateSyncConfig { EventsCreateGhosts = create, SnapshotInterval = 30 });
            s.Run(95);
            while (s.Server.Tick % 30 != 5) s.Run(1);
            int drone = 0;
            s.Game.Extra = (world, tick) => { if (drone == 0) { drone = s.Game.AddDrone(world); world.Add(drone, new Boom { Power = 3 }); } };
            s.Run(8);
            var client = s.Players[0].Client;
            uint net = s.Server.World.Get<NetworkId>(drone).Value;
            Check.That(client.EventsReceived == (create ? 1 : 0) && client.EventsDropped == (create ? 0 : 1), "delivered on a shell, or dropped");
            Check.That(client.Ghosts.TryGetEntity(net, out Entity shell) == create, "the shell");
            s.Run(40);
            Check.That(client.Ghosts.TryGetEntity(net, out Entity whole) && (!create || whole.Val == shell.Val) && client.World.Have<Drone>((int)(uint)whole.Val) && !client.World.Have<Boom>((int)(uint)whole.Val), "the snapshot fills it in");
        }
    }

    [Test]
    public static void MessagesAreReliableBothWays()
    {
        var s = new Session(8, 2, NetworkConditions.Create(0.04, 0.03, 0.15, 0.1));
        Check.That(!s.Players[0].Client.TrySendMessage([1]) && !s.Server.TrySendMessage(0, [1]) && !s.Server.TryReceiveMessage(0, out _), "not connected");
        s.Run(120);
        int up = 0, down = 0;
        List<int> gotUp = [], gotDown = [];
        s.Run(900, () =>
        {
            if (up < 200 && s.Players[0].Client.TrySendMessage(BitConverter.GetBytes(up))) up++;
            if (down < 200 && s.Server.TrySendMessage(s.Players[0].Client.ClientIndex, BitConverter.GetBytes(down))) down++;
            while (s.Server.TryReceiveMessage(s.Players[0].Client.ClientIndex, out var m)) gotUp.Add(BitConverter.ToInt32(m));
            while (s.Players[0].Client.TryReceiveMessage(out var m)) gotDown.Add(BitConverter.ToInt32(m));
        });
        Check.That(gotUp.SequenceEqual(Enumerable.Range(0, 200)) && gotDown.SequenceEqual(Enumerable.Range(0, 200)), $"{gotUp.Count} up, {gotDown.Count} down, in order");
        Check.That(!s.Players[1].Client.TryReceiveMessage(out _), "the other client got none");
    }

    /// <summary>A client that lost its connection and joins again gets messages and events as a new one does.</summary>
    [Test]
    public static void AReconnectedClientHearsMessagesAndEvents()
    {
        var s = new Session(8, 1, NetworkConditions.Create(0.02, 0, 0, 0));
        s.Run(60);
        var client = s.Players[0].Client;
        int drone = s.Game.AddDrone(s.Server.World);
        for (int i = 0; i < 5; i++) { s.Server.TrySendMessage(0, [(byte)i]); client.TrySendMessage([(byte)i]); }
        s.Game.Extra = (world, tick) => { if (tick % 10 == 0) world.Add(drone, new Boom { Power = tick }); };
        s.Run(60);
        int got = 0;
        while (client.TryReceiveMessage(out _)) got++;
        while (s.Server.TryReceiveMessage(0, out _)) got++;
        Check.That(got == 10 && client.EventsReceived >= 4, "the first time");
        client.Client.Disconnect();
        s.Run(30);
        Check.That(s.Server.ConnectedCount == 0, "gone");
        client.Connect(ServerAddress, s.Now);
        s.Run(60);
        Check.That(client.Client.IsConnected && client.LastAppliedTick > s.Server.Tick - 10, "back, with snapshots");
        long events = client.EventsReceived;
        s.Server.TrySendMessage(0, [42]);
        client.TrySendMessage([43]);
        s.Run(60);
        Check.That(client.TryReceiveMessage(out var down) && down is [42], "a message down");
        Check.That(s.Server.TryReceiveMessage(0, out var up) && up is [43], "a message up");
        Check.That(client.EventsReceived >= events + 4, $"events: {client.EventsReceived - events}");
    }

    [Test]
    public static void ALongStallIsAHardSnap()
    {
        var s = new Session(8, 1, NetworkConditions.Create(0.02, 0, 0, 0));
        s.Run(120);
        var client = s.Players[0].Client;
        int snaps = client.HardSnaps;
        // The client's process hangs for two seconds: the server runs on.
        for (int i = 0; i < 120; i++) { s.Now += Dt; s.Net.Update(s.Now); s.Server.Update(s.Now); s.Server.Step(); }
        s.Run(1);
        Check.That(client.HardSnaps > snaps && client.Tick >= s.Server.Tick - 1, "it restarts from the server's tick");
        s.Run(10);
        snaps = client.HardSnaps;
        s.Run(120);
        Check.That(client.HardSnaps == snaps && client.LastInputLead >= 1, "and goes on");
    }

    [Test]
    public static void ConnectsAndLeavesAreTold()
    {
        var s = new Session(8, 2, NetworkConditions.Create(0.02, 0, 0, 0));
        var log = new List<string>();
        s.Server.ClientConnected += c => log.Add("+" + c);
        s.Server.ClientDisconnected += c => log.Add("-" + c);
        s.Run(30);
        s.Players[1].Client.Dispose();
        s.Run(30);
        Check.That(log.Count == 3 && log[2] == "-" + s.Players[1].Client.ClientIndex && s.Server.ConnectedCount == 1 && s.Players[0].Client.Ghosts.Count == 1, "its avatar goes with it: " + string.Join(",", log));
        s.Server.Dispose();
        s.Net.Update(s.Now + 1);
        s.Players[0].Client.Update(s.Now + 1);
        Check.That(!s.Players[0].Client.Client.IsConnected, "the server closed");
    }

    [Test]
    public static void ConfigurationsAreValidated()
    {
        static bool Bad(Action<StateSyncConfig> change) { var c = new StateSyncConfig(); change(c); try { c.Validate(); return false; } catch (ArgumentException) { return true; } }
        new StateSyncConfig().Validate();
        Check.That(Bad(c => c.SnapshotInterval = 0) && Bad(c => c.SnapshotBudget = -1) && Bad(c => c.SnapshotEncodingLanes = 0) && Bad(c => c.ServerHistoryCapacity = 60) && Bad(c => c.ClientHistoryCapacity = 0) && Bad(c => c.InputBufferCapacity = 3)
            && Bad(c => c.InputRedundancy = 0) && Bad(c => c.InputRedundancy = 65) && Bad(c => c.TargetInputLead = -1) && Bad(c => c.InitialLead = 64) && Bad(c => c.CongestedBudgetFraction = 0) && Bad(c => c.CongestedBudgetFraction = 1.1)
            && Bad(c => c.InterpolationDelayTicks = -1) && Bad(c => c.MaxEventPacketsPerTick = 0) && Bad(c => c.EventChannel.Window = 3) && Bad(c => c.MessageChannel.MaxMessageSize = 0), "every bad value is refused");
    }

    /// <summary>Random bytes as inputs, snapshots, events and messages from a real peer: nothing throws and the session goes on. The first byte picks the reader.</summary>
    [Test]
    public static void GarbagePayloadsNeverThrow()
    {
        var s = new Session(8, 1, NetworkConditions.Create(0.02, 0, 0, 0));
        s.Run(60);
        var random = new Random(5);
        var client = s.Players[0].Client;
        for (int i = 0; i < 20000; i++)
        {
            var bytes = new byte[random.Next(0, 30)];
            random.NextBytes(bytes);
            if (bytes.Length > 0) bytes[0] = (byte)random.Next(0, 4);
            // (a reliable packet that parses would take the place of a real message; an input for a far tick closes the buffer)
            if (bytes.Length > 0 && bytes[0] is 1 or 2) { if (bytes.Length > 6) { bytes[1] = 1; bytes[4] = 200; } }
            else if (bytes.Length > 6) bytes[4] = 0x80;
            s.Server.OnPacket(0, 0, bytes);
            if (bytes.Length > 0 && bytes[0] == 0) continue; // (a snapshot with a random id is covered by the damaged snapshots)
            client.OnPacket(0, 0, bytes);
        }
        s.Players[0].Predicted.Clear();
        s.Run(120);
        Check.That(client.Client.IsConnected && client.LastAppliedTick > s.Server.Tick - 10, "still in session");
    }

    /// <summary>A burst of events larger than the reliable window arrives whole, and what is truly too much is counted.</summary>
    [Test]
    public static void ABurstOfEventsIsNotLost()
    {
        var s = new Session(21, 1, NetworkConditions.Create(0.05, 0.01, 0.05, 0));
        var drones = new List<int>();
        for (int i = 0; i < 300; i++) drones.Add(s.Game.AddDrone(s.Server.World));
        s.Run(120);
        var client = s.Players[0].Client;
        bool burst = true;
        s.Game.Extra = (world, tick) => { if (!burst) return; burst = false; foreach (int id in drones) world.Add(id, new Boom { Power = id }); };
        long power = 0; int seen = 0;
        var booms = client.World.Filter().With<Boom>().Build(gateSystem: false);
        s.Run(240, () => { foreach (int id in booms) { power += client.World.Get<Boom>(id).Power; seen++; } });
        Check.That(s.Server.EventsQueued == 300 && s.Server.EventsDropped == 0, $"queued {s.Server.EventsQueued}, dropped {s.Server.EventsDropped}");
        Check.That(client.EventsReceived == 300 && seen == 300 && power == drones.Sum(id => (long)id), $"received {client.EventsReceived}, seen {seen}");

        var config = new StateSyncConfig(); config.EventChannel.Backlog = 0;
        s = new Session(22, 1, NetworkConditions.Create(0.05, 0, 0, 0), config);
        for (int i = 0; i < 300; i++) s.Game.AddDrone(s.Server.World);
        s.Run(60);
        burst = true; drones = s.Game.Drones;
        s.Game.Extra = (world, tick) => { if (!burst) return; burst = false; foreach (int id in drones) world.Add(id, new Boom { Power = id }); };
        s.Run(60);
        Check.That(s.Server.EventsQueued == 64 && s.Server.EventsDropped == 236, $"without a backlog the rest is counted: {s.Server.EventsDropped}");
    }

    /// <summary>Several events of one kind for one entity are shown one a frame; a client that far behind still gets them all.</summary>
    [Test]
    public static void EventsWaitForAClientThatShowsThemOneByOne()
    {
        var s = new Session(23, 1, NetworkConditions.Create(0.05, 0, 0, 0));
        int drone = s.Game.AddDrone(s.Server.World);
        s.Run(60);
        // The frames stop (a loading screen) while packets still arrive: more than a window of them.
        var client = s.Players[0].Client;
        long before = client.EventsReceived;
        int sent = 0;
        s.Game.Extra = (world, tick) => { if (sent < 200) { world.Add(drone, new Boom { Power = ++sent }); } };
        var clock = s.Players[0];
        s.Players.Remove(clock);
        for (int i = 0; i < 200; i++) { s.Run(1); client.Update(s.Now); }
        s.Players.Add(clock);
        int last = 0;
        var booms = client.World.Filter().With<Boom>().Build(gateSystem: false);
        s.Run(400, () => { foreach (int id in booms) { int power = client.World.Get<Boom>(id).Power; Check.That(power >= last, "in order"); last = power; } });
        Check.That(client.EventsReceived - before == 200 && last == 200, $"received {client.EventsReceived - before}, the last {last}");
    }

    public struct Heavy { public Inline24<long> Words; }

    sealed class HeavyServer : IServerStep<Heavy>
    {
        public readonly Dictionary<int, long> Got = [];
        public void Step(EcsWorld world, int tick, ReadOnlySpan<Heavy> inputs, ReadOnlySpan<bool> connected) { if (connected[0]) Got[tick] = inputs[0].Words[23]; }
    }

    sealed class HeavyClient : IPredictionStep<Heavy> { public void Step(EcsWorld world, int tick, in Heavy input, bool resimulating) { } }

    /// <summary>Inputs of 192 bytes: eight of them, as the redundancy asks, are more than a packet; the newest that fit go.</summary>
    [Test]
    public static void InputsLargerThanAPacketTogetherStillGo()
    {
        var net = new SimulatedNetwork(4) { Conditions = NetworkConditions.Create(0.02, 0, 0, 0) };
        var netConfig = new NetConfig { MaxClients = 1 }; var config = new StateSyncConfig();
        var world = new EcsWorld(); var game = new HeavyServer();
        var (simulation, replication) = Registries();
        var server = new StateSyncServer<Heavy>(netConfig, net.CreateSocket(ServerAddress), new XorShiftRandom(1), world, game, simulation, replication, config);
        int ghost = world.Create(); world.Add(ghost, new Drone()); new GhostTable(world).Register(ghost);
        server.Start();
        (simulation, replication) = Registries();
        var client = new StateSyncClient<Heavy>(netConfig, net.CreateSocket(Address.IPv4(10, 0, 1, 1, 1)), new XorShiftRandom(2), new EcsWorld(), new HeavyClient(), simulation, replication, config);
        client.Connect(ServerAddress, 0);
        var random = new Random(1); var truth = new Dictionary<int, long>();
        for (int i = 1; i <= 200; i++)
        {
            net.Update(i * Dt); server.Update(i * Dt); server.Step(); client.Update(i * Dt);
            var input = new Heavy();
            for (int k = 0; k < 24; k++) input.Words[k] = random.NextInt64();
            if (client.IsReady) { truth[client.Tick] = input.Words[23]; client.SubmitInput(input); client.Advance(); }
            client.SendInputs();
        }
        int right = truth.Count(t => game.Got.TryGetValue(t.Key, out long got) && got == t.Value);
        Check.That(truth.Count > 100 && right > 100, $"the server played {right} of {truth.Count} inputs");
    }

    /// <summary>Events go reliably and may come long after the ghost has gone, or for one whose snapshot never came: no empty ghost stays.</summary>
    [Test]
    public static void ALateEventLeavesNoEmptyGhost()
    {
        int late = 0;
        for (ulong seed = 40; seed < 44; seed++)
        {
            var s = new Session(seed, 1, NetworkConditions.Create(0.05, 0.02, 0.35, 0));
            s.Run(60);
            var random = new Random((int)seed);
            var doomed = new List<int>();
            s.Game.Extra = (world, tick) =>
            {
                foreach (int id in doomed) { s.Game.Ghosts.Release(world.Get<NetworkId>(id).Value); world.Delete(id); }
                doomed.Clear();
                if (tick % 3 != 0 || tick > 400) return;
                // It says something in its last ticks; many are gone before a snapshot of them arrives.
                int drone = world.Create(); world.Add(drone, new Drone()); s.Game.Ghosts.Register(drone);
                world.Add(drone, new Boom { Power = 1 });
                doomed.Add(drone);
            };
            s.Run(400);
            s.Net.Conditions = NetworkConditions.Create(0.02, 0, 0, 0);
            s.Run(300);
            var client = s.Players[0].Client;
            Check.That(client.Ghosts.Count == 1, $"seed {seed}: only the player's avatar is left, not {client.Ghosts.Count}");
            Check.That(client.EventsReceived + client.EventsDropped == s.Server.EventsQueued, "every event came, shown or not");
            late += (int)client.EventsDropped;
        }
        Check.That(late > 20, $"{late} came too late");
    }

    /// <summary>The same client object connects again: what died in between is gone, what lives is there once, and it plays on.</summary>
    [Test]
    public static void AClientThatConnectsAgainStartsAnew()
    {
        var s = new Session(50, 1, NetworkConditions.Create(0.03, 0, 0, 0));
        for (int i = 0; i < 6; i++) s.Game.AddDrone(s.Server.World);
        s.Run(120);
        var player = s.Players[0]; var client = player.Client;
        Check.That(client.Ghosts.Count == 7, "all there");
        client.Client.Disconnect();
        s.Run(30);
        for (int i = 0; i < 4; i++) { int id = s.Game.Drones[0]; s.Game.Drones.RemoveAt(0); s.Game.Ghosts.Release(s.Server.World.Get<NetworkId>(id).Value); s.Server.World.Delete(id); }
        s.Run(30);
        client.Connect(ServerAddress, s.Now);
        s.Run(240);
        Check.That(client.IsReady && client.Ghosts.Count == 3, $"two drones and itself, not {client.Ghosts.Count}");
        int drones = 0; foreach (int id in client.World.Filter().With<Drone>().Build(gateSystem: false)) { drones++; Check.That(client.World.Get<Drone>(id).Beat > s.Server.Tick - 30, "kept up to date"); }
        Check.That(drones == 2 && player.Mine() != 0 && client.LastInputLead is >= 1 and <= 6 && client.Reader.MissingBaselines == 0, $"{drones} drones, lead {client.LastInputLead}");
    }

    [Test]
    public static void AnEventTooLargeForItsChannelIsCounted()
    {
        var config = new StateSyncConfig(); config.EventChannel.MaxMessageSize = 10;
        var s = new Session(51, 1, NetworkConditions.Create(0.02, 0, 0, 0), config);
        int drone = s.Game.AddDrone(s.Server.World);
        s.Run(60);
        bool once = true;
        s.Game.Extra = (world, tick) => { if (once) world.Add(drone, new Boom()); once = false; };
        s.Run(20);
        Check.That(s.Server.EventsDropped == 1 && s.Server.EventsQueued == 0, $"{s.Server.EventsDropped} dropped");
    }
}
