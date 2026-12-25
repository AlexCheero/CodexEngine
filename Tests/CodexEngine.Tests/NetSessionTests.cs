using CodexNetworking.Transport;
using CodexNetworking.Transport.Crypto;
using CodexNetworking.Transport.Simulator;

namespace CodexEngine.Tests;

/// <summary>NetHost and NetClient over the simulated network: handshake, traffic, loss, encryption, tokens, timeouts and hostile packets.</summary>
static class NetSessionTests
{
    /// <summary>Records everything a host or client reports; payloads by (connection, sequence).</summary>
    sealed class Recorder : NetListener
    {
        public List<string> Log = [];
        public List<(int Connection, ushort Sequence, byte[] Payload)> Packets = [];
        public Dictionary<(int, ushort), int> Acked = [], Lost = [];
        public Action<int> WhenConnected, WhenPacket;
        public override void OnConnected(int connection) { Log.Add($"+{connection}"); WhenConnected?.Invoke(connection); }
        public override void OnDisconnected(int connection, DisconnectReason reason) => Log.Add($"-{connection} {reason}");
        public override void OnPacket(int connection, ushort sequence, ReadOnlySpan<byte> payload) { Packets.Add((connection, sequence, payload.ToArray())); WhenPacket?.Invoke(connection); }
        public override void OnPacketAcked(int connection, ushort sequence) => Acked[(connection, sequence)] = Acked.GetValueOrDefault((connection, sequence)) + 1;
        public override void OnPacketLost(int connection, ushort sequence) => Lost[(connection, sequence)] = Lost.GetValueOrDefault((connection, sequence)) + 1;
    }

    /// <summary>A socket whose outgoing datagrams can be watched, changed or swallowed.</summary>
    sealed class Tap(IUdpSocket inner) : IUdpSocket
    {
        public Func<byte[], byte[]> Outgoing;
        public Address LocalAddress => inner.LocalAddress;
        public bool TryReceive(Span<byte> buffer, out int received, out Address from) => inner.TryReceive(buffer, out received, out from);
        public bool Send(ReadOnlySpan<byte> data, in Address to)
        {
            byte[] bytes = data.ToArray();
            if (Outgoing != null) bytes = Outgoing(bytes);
            return bytes == null || inner.Send(bytes, to);
        }
        public void Replay(byte[] data, in Address to) => inner.Send(data, to);
        public void Dispose() => inner.Dispose();
    }

    sealed class Setup
    {
        public SimulatedNetwork Net;
        public NetHost Host;
        public Recorder HostLog = new();
        public List<NetClient> Clients = [];
        public List<Recorder> Logs = [];
        public List<Tap> Taps = [];
        public Tap HostTap;
        public double Now;
        public static readonly Address HostAddress = Address.IPv4(10, 0, 0, 1, 7000);

        public Setup(NetConfig config, ulong seed = 1, int clients = 1, NetworkConditions? conditions = null, NetConfig clientConfig = null)
        {
            Net = new SimulatedNetwork(seed) { Conditions = conditions ?? NetworkConditions.Create(0.02, 0, 0, 0) };
            HostTap = new Tap(Net.CreateSocket(HostAddress));
            Host = new NetHost(config, HostTap, new XorShiftRandom(seed + 100), HostLog);
            for (int i = 0; i < clients; i++) AddClient(clientConfig ?? config, seed + 200 + (ulong)i);
        }

        public NetClient AddClient(NetConfig config, ulong seed)
        {
            var tap = new Tap(Net.CreateSocket(Address.IPv4(10, 0, 1, (byte)(Clients.Count + 1), 9000)));
            var log = new Recorder();
            var client = new NetClient(config, tap, new XorShiftRandom(seed), log);
            Clients.Add(client);
            Logs.Add(log);
            Taps.Add(tap);
            return client;
        }

        public void Run(double seconds, Action step = null, double dt = 0.01)
        {
            for (double end = Now + seconds; Now < end - 1e-9;)
            {
                Now += dt;
                Net.Update(Now);
                Host.Update(Now);
                foreach (var client in Clients) client.Update(Now);
                step?.Invoke();
            }
        }
    }

    static NetConfig Keyed() => new() { Encryption = EncryptionMode.PreSharedKey, PreSharedKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)] };
    static byte[] Payload(int seed, int length) { var b = new byte[length]; new Random(seed).NextBytes(b); return b; }

    [Test]
    public static void ClientsConnectTalkAndLeave()
    {
        foreach (var config in new[] { new NetConfig(), Keyed() })
        {
            var s = new Setup(config, clients: 3);
            foreach (var client in s.Clients) client.Connect(Setup.HostAddress, 0);
            Check.That(s.Clients[0].State == ClientState.SendingConnectRequest && !s.Clients[0].TrySend(new byte[1], out _), "not connected yet: nothing to send on");
            s.Run(0.2);
            Check.That(s.Clients.All(c => c.IsConnected && c.ServerAddress == Setup.HostAddress) && s.Host.ConnectedCount == 3 && s.HostLog.Log.SequenceEqual(["+0", "+1", "+2"]) && s.Logs.All(l => l.Log is ["+0"]), "all connected, reported once");
            Check.That(s.Host.GetAddress(1) == s.Clients[1].LocalAddress && s.Host.GetAddress(5) == Address.None && !s.Host.IsConnected(-1) && s.Host.GetClientId(0) == 0, "who is where");
            Check.That(s.Host.TrySend(1, Payload(1, 100), out ushort sequence) && s.Clients[2].TrySend(Payload(2, 200), out _), "sent");
            s.Run(0.05);
            Check.That(s.Logs[1].Packets is [(0, var got, var bytes)] && got == sequence && bytes.AsSpan().SequenceEqual(Payload(1, 100)) && s.Logs[0].Packets.Count == 0 && s.Logs[2].Packets.Count == 0, "only the addressed client gets it");
            Check.That(s.HostLog.Packets is [(2, _, var up)] && up.AsSpan().SequenceEqual(Payload(2, 200)), "the host knows who sent it");
            s.Run(0.3);
            Check.That(s.HostLog.Acked.Count == 1 && s.HostLog.Acked[(1, sequence)] == 1 && s.HostLog.Lost.Count == 0, "acked by the keep-alives");
            Check.That(Math.Abs(s.Host.GetStats(1).SmoothedRtt - 0.04) < 0.12 && !s.Host.IsCongested(1) && !s.Clients[1].IsCongested && s.Host.GetStats(9).PacketsSent == 0, "statistics");

            s.Clients[0].Disconnect();
            s.Host.Disconnect(1);
            s.Host.Disconnect(1);
            s.Run(0.1);
            Check.That(s.HostLog.Log.Skip(3).SequenceEqual(["-1 LocalRequest", "-0 RemoteRequest"]) && s.Logs[0].Log[^1] == "-0 LocalRequest" && s.Logs[1].Log[^1] == "-0 RemoteRequest", string.Join(",", s.HostLog.Log));
            Check.That(s.Host.ConnectedCount == 1 && !s.Host.TrySend(0, new byte[1], out _) && s.Clients[2].IsConnected, "the third stays");
            s.Clients[0].Connect(Setup.HostAddress, s.Now);
            s.Run(0.2);
            Check.That(s.Clients[0].IsConnected && s.Host.GetAddress(0) == s.Clients[0].LocalAddress, "a client can come back, into the freed slot");
            s.Host.Dispose();
            s.Host.Dispose();
            foreach (var client in s.Clients) { s.Net.Update(s.Now += 0.05); client.Update(s.Now); }
            Check.That(s.Clients.All(c => c.State == ClientState.Disconnected) && !s.Host.TrySend(2, new byte[1], out _), "closing the host tells everyone");
            s.Clients[0].Dispose();
            s.Clients[0].Connect(Setup.HostAddress, s.Now);
            s.Clients[0].Update(s.Now);
            Check.That(s.Clients[0].State == ClientState.Disconnected, "a disposed client stays closed");
        }
    }

    /// <summary>Payloads of all sizes, both ways, over loss, duplication, jitter and more than one wrap of the sequence: each arrives at most
    /// once and intact, and the sender hears exactly one of acked (then it arrived) or lost.</summary>
    [Test]
    public static void PayloadsSurviveABadLinkAndEveryOneIsAccountedFor()
    {
        foreach (var config in new[] { new NetConfig { Mtu = 200, MaxFragments = 8 }, Keyed() })
        {
            config.Mtu = 200;
            var s = new Setup(config, 9, conditions: NetworkConditions.Create(0.03, 0.03, 0.05, 0.05));
            s.Clients[0].Connect(Setup.HostAddress, 0);
            for (int i = 0; i < 300 && s.Host.ConnectedCount == 0 | !s.Clients[0].IsConnected; i++) s.Run(0.01);
            Check.That(s.Clients[0].IsConnected, "connected in spite of the loss");
            var random = new Random(4);
            Dictionary<ushort, int> down = [], up = [];
            int seed = 0;
            void Send(Dictionary<ushort, int> sent, bool fromHost)
            {
                int length = random.Next(4) == 0 ? random.Next(config.MaxPayloadSize + 1, config.MaxMessageSize + 1) : random.Next(4, config.MaxPayloadSize + 1);
                byte[] payload = Payload(seed, length);
                BitConverter.TryWriteBytes(payload, seed);
                ushort sequence;
                Check.That(fromHost ? s.Host.TrySend(0, payload, out sequence) : s.Clients[0].TrySend(payload, out sequence), "sent");
                Check.That(sent.TryAdd(sequence, seed++), "sequence used once");
            }
            s.Run(20, () => { Send(down, true); Send(up, false); });
            s.Run(2);
            void Verify(Dictionary<ushort, int> sent, Recorder sender, Recorder receiver)
            {
                Check.That(receiver.Packets.Select(p => p.Sequence).Distinct().Count() == receiver.Packets.Count, "no payload arrives twice");
                foreach (var (_, sequence, payload) in receiver.Packets)
                {
                    byte[] expected = Payload(sent[sequence], payload.Length);
                    BitConverter.TryWriteBytes(expected, sent[sequence]);
                    Check.That(payload.AsSpan().SequenceEqual(expected), $"packet {sequence} is intact");
                }
                var arrived = receiver.Packets.Select(p => p.Sequence).ToHashSet();
                foreach (ushort sequence in sent.Keys)
                {
                    int acked = sender.Acked.GetValueOrDefault((0, sequence)), lost = sender.Lost.GetValueOrDefault((0, sequence));
                    Check.That(acked + lost == 1, $"{sequence}: {acked} acks, {lost} losses");
                    Check.That(acked == 0 || arrived.Contains(sequence), "an acked packet arrived");
                }
                Check.That(sender.Acked.Count > sent.Count * 0.75, $"most arrive: {sender.Acked.Count} of {sent.Count}");
            }
            Verify(down, s.HostLog, s.Logs[0]);
            Verify(up, s.Logs[0], s.HostLog);
            Check.That(!s.Host.TrySend(0, default, out _) && !s.Host.TrySend(0, new byte[config.MaxMessageSize + 1], out _) && s.Host.TrySend(0, new byte[config.MaxMessageSize], out _), "the size limits");
        }
    }

    [Test]
    public static void EncryptedSessionsOutliveTheSequenceWrap()
    {
        var s = new Setup(Keyed());
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(0.2);
        for (int i = 0; i < 1400; i++)
        {
            for (int k = 0; k < 50; k++) s.Clients[0].TrySend(BitConverter.GetBytes(i * 50 + k), out _);
            s.Run(0.01);
        }
        s.Run(0.2);
        Check.That(s.HostLog.Packets.Count == 70000 && s.HostLog.Packets.Select(p => BitConverter.ToInt32(p.Payload)).SequenceEqual(Enumerable.Range(0, 70000)), "70,000 sealed packets all open, in order");
    }

    [Test]
    public static void SilenceTimesOutOnBothSides()
    {
        var s = new Setup(new NetConfig { ConnectionTimeout = 1 });
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(3);
        Check.That(s.Clients[0].IsConnected && s.Host.ConnectedCount == 1, "keep-alives hold an idle session");
        s.Host.TrySend(0, new byte[8], out ushort last);
        s.Net.Conditions = NetworkConditions.Create(0, 0, 1, 0);
        s.Net.DropInFlight();
        s.Run(0.9);
        Check.That(s.Clients[0].IsConnected, "not before the timeout");
        s.Run(0.3);
        Check.That(s.Logs[0].Log[^1] == "-0 Timeout" && s.HostLog.Log[^1] == "-0 Timeout" && s.Host.ConnectedCount == 0, "then both give up");
        Check.That(s.HostLog.Lost.ContainsKey((0, last)), "the packet under way was reported lost");
        s.Net.Conditions = NetworkConditions.Perfect;
        s.Clients[0].Connect(Setup.HostAddress, s.Now);
        s.Run(0.2);
        Check.That(s.Clients[0].IsConnected, "and it can connect again");
    }

    [Test]
    public static void HandshakesRetryAndGiveUp()
    {
        var s = new Setup(new NetConfig { ConnectTimeout = 2 }, conditions: NetworkConditions.Create(0, 0, 1, 0));
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(1.9);
        Check.That(s.Clients[0].State == ClientState.SendingConnectRequest, "still trying");
        s.Run(0.3);
        Check.That(s.Logs[0].Log is ["-0 ConnectTimeout"] && s.Clients[0].State == ClientState.Disconnected, "gave up");
        s.Clients[0].Connect(Setup.HostAddress, s.Now);
        s.Clients[0].Disconnect();
        s.Clients[0].Disconnect();
        Check.That(s.Logs[0].Log is [_, "-0 LocalRequest"], "stopping a handshake is reported once");
        for (ulong seed = 1; seed <= 60; seed++)
        {
            var rough = new Setup(new NetConfig(), seed, conditions: NetworkConditions.Create(0.02, 0.02, 0.4, 0.2));
            rough.Clients[0].Connect(Setup.HostAddress, 0);
            rough.Run(5);
            Check.That(rough.Clients[0].IsConnected && rough.HostLog.Log is ["+0"] && rough.Logs[0].Log is ["+0"], $"seed {seed}: 40% loss only delays the handshake");
        }
    }

    [Test]
    public static void AFullServerSaysSo()
    {
        foreach (var make in new Func<NetConfig>[] { () => new NetConfig(), Keyed })
        {
            var config = make();
            config.MaxClients = 1;
            var s = new Setup(config, clients: 3);
            s.Clients[1].Connect(Setup.HostAddress, 0);
            s.Clients[2].Connect(Setup.HostAddress, 0); // both are challenged while a slot is free: the second is turned away at the response
            s.Run(0.2);
            Check.That(s.Host.ConnectedCount == 1 && s.Logs.Count(l => l.Log is ["-0 ServerFull"]) == 1, "the last step refuses");
            s.Clients[0].Connect(Setup.HostAddress, s.Now);
            s.Run(0.2);
            Check.That(s.Logs[0].Log is ["-0 ServerFull"] && s.Clients[0].State == ClientState.Disconnected, "and so does the first");
        }
    }

    [Test]
    public static void AWrongKeyOrProtocolNeverConnects()
    {
        var other = Keyed();
        other.PreSharedKey = new byte[32];
        var s = new Setup(Keyed(), clientConfig: other);
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(6);
        Check.That(s.Logs[0].Log is ["-0 ConnectTimeout"] && s.HostLog.Log.Count == 0 && s.Clients[0].RejectedHandshakes > 5, "the client does not believe a stranger's challenge");

        // A client that skips its check still fails at the host.
        s = new Setup(Keyed());
        s.Taps[0].Outgoing = d => { if (d[4] == (byte)PacketType.ChallengeResponse) d[^1] ^= 1; return d; };
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(6);
        Check.That(s.Host.RejectedHandshakes > 5 && s.Host.ConnectedCount == 0 && s.Logs[0].Log is ["-0 ConnectTimeout"], "a forged response is refused");

        s = new Setup(new NetConfig(), clientConfig: new NetConfig { ProtocolId = 5 });
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(6);
        Check.That(s.Logs[0].Log is ["-0 ConnectTimeout"] && s.HostLog.Log.Count == 0, "another protocol is not answered");
    }

    [Test]
    public static void TamperedReplayedAndForgedTrafficIsIgnored()
    {
        var random = new Random(3);
        var s = new Setup(Keyed());
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(0.2);
        var replay = new List<byte[]>();
        s.Taps[0].Outgoing = d => { replay.Add([.. d]); if (random.Next(2) == 0) d[random.Next(5, d.Length)] ^= (byte)(1 << random.Next(8)); return d; };
        int sent = 0;
        s.Run(3, () => s.Clients[0].TrySend(BitConverter.GetBytes(sent++), out _));
        s.Taps[0].Outgoing = null;
        var values = s.HostLog.Packets.Select(p => BitConverter.ToInt32(p.Payload)).ToArray();
        Check.That(s.Host.ConnectedCount == 1 && values.Length > sent * 0.4 && values.Length < sent * 0.6, $"half were changed on the way and dropped: {values.Length} of {sent}");
        Check.That(values.Zip(values.Skip(1)).All(p => p.First < p.Second) && s.HostLog.Packets.All(p => p.Payload.Length == 4), "what arrives is genuine");
        // Everything once more, from the client's own address: a replay adds only packets whose originals never got through.
        int before = s.HostLog.Packets.Count;
        var again = new HashSet<int>(values);
        foreach (byte[] datagram in replay) s.Taps[0].Send(datagram, Setup.HostAddress);
        s.Run(0.1);
        Check.That(s.HostLog.Packets.Skip(before).All(p => again.Add(BitConverter.ToInt32(p.Payload))), "no payload is delivered twice");
        // A forged disconnect and a spoofed payload with a real header but no key.
        var forged = (byte[])replay[^1].Clone();
        forged[4] = (byte)PacketType.Disconnect;
        s.Taps[0].Send(forged, Setup.HostAddress);
        s.Taps[0].Send(forged.AsSpan(0, Protocol.SessionHeaderSize), Setup.HostAddress);
        s.Run(0.1);
        Check.That(s.Host.ConnectedCount == 1, "a forged disconnect does nothing");
    }

    /// <summary>Random and mutated datagrams at both ends, from strangers and from the peer's own address: no exception, and the plain session goes on.</summary>
    [Test]
    public static void HostileDatagramsNeverThrow()
    {
        foreach (var make in new Func<NetConfig>[] { () => new NetConfig { Mtu = 300 }, Keyed })
        {
            var random = new Random(12);
            var s = new Setup(make());
            s.Clients[0].Connect(Setup.HostAddress, 0);
            s.Run(0.2);
            using SimulatedSocket stranger = s.Net.CreateSocket(Address.IPv4(66, 6, 6, 6, 6));
            var genuine = new List<byte[]>();
            byte[] Keep(byte[] d) { if (genuine.Count < 100) genuine.Add([.. d]); return d; }
            s.Taps[0].Outgoing = Keep;
            s.HostTap.Outgoing = Keep;
            int sent = 0;
            s.Run(4, () =>
            {
                if (random.Next(3) == 0) s.Clients[0].TrySend(Payload(sent++, random.Next(1, 700)), out _);
                if (random.Next(3) == 0) s.Host.TrySend(0, Payload(sent++, random.Next(1, 700)), out _);
                if (genuine.Count < 100) return;
                for (int i = 0; i < 20; i++)
                {
                    byte[] d = [.. genuine[random.Next(genuine.Count)]];
                    if (random.Next(3) == 0) { d = new byte[random.Next(1, 200)]; random.NextBytes(d); BitConverter.TryWriteBytes(d.Length >= 4 ? d : new byte[4], s.Host.Config.ProtocolId); if (d.Length > 4) d[4] = (byte)random.Next(10); }
                    // (from the peer's address a plain session trusts its header, so there only the body and the length are changed)
                    else if (d[4] != (byte)PacketType.Disconnect) { for (int k = random.Next(1, 4); k > 0; k--) d[random.Next(Math.Min(d.Length - 1, 23), d.Length)] ^= (byte)random.Next(1, 256); if (random.Next(3) == 0) d = d[..random.Next(1, d.Length)]; }
                    if (random.Next(2) == 0) stranger.Send(d, random.Next(2) == 0 ? Setup.HostAddress : s.Clients[0].LocalAddress);
                    else if (random.Next(2) == 0) s.Taps[0].Send(d, Setup.HostAddress);
                    else s.HostTap.Send(d, s.Clients[0].LocalAddress);
                }
            });
            Check.That(s.Host.IsConnected(0) && s.Clients[0].IsConnected, "the session is still up");
            s.Clients[0].TrySend([1, 2, 3], out _);
            s.Run(0.1);
            Check.That(s.HostLog.Packets[^1].Payload is [1, 2, 3], "and still carries payloads");
        }
    }

    [Test]
    public static void AFloodOfRequestsCannotKeepAClientOut()
    {
        var s = new Setup(new NetConfig { MaxPendingConnections = 4 });
        var datagram = new byte[64];
        for (int i = 0; i < 40; i++)
        {
            SimulatedSocket spoof = s.Net.CreateSocket(Address.IPv4(50, 0, 0, (byte)i, 1));
            Protocol.WriteConnectRequest(datagram, s.Host.Config.ProtocolId, (ulong)i + 1, default);
            spoof.Send(datagram, Setup.HostAddress);
            s.Net.Update(s.Now += 0.03);
            s.Host.Update(s.Now);
        }
        s.Clients[0].Connect(Setup.HostAddress, s.Now);
        s.Run(0.3);
        Check.That(s.Clients[0].IsConnected && s.HostLog.Log is ["+0"], "the oldest half-open handshake makes room");
    }

    // ---- connect tokens ----

    static readonly byte[] TokenKey = [.. Enumerable.Range(50, 32).Select(i => (byte)i)];

    static (NetConfig Host, NetConfig Client) TokenConfigs(Func<long> clock) =>
        (new NetConfig { Encryption = EncryptionMode.ConnectToken, TokenKey = TokenKey, UnixTime = clock, MaxClients = 2 }, new NetConfig { Encryption = EncryptionMode.ConnectToken, UnixTime = clock });

    [Test]
    public static void TokensAdmitTheirClientOnce()
    {
        long unix = 1000;
        var (hostConfig, clientConfig) = TokenConfigs(() => unix);
        var s = new Setup(hostConfig, clients: 4, clientConfig: clientConfig, conditions: NetworkConditions.Create(0.02, 0.01, 0.1, 0.1));
        var random = new XorShiftRandom(8);
        ConnectToken Token(ulong id, long expires, byte[] key = null) => ConnectTokenFactory.Create(key ?? TokenKey, hostConfig.ProtocolId, id, expires, random);
        ConnectToken first = Token(777, 1010);
        s.Clients[0].Connect(Setup.HostAddress, 0, first);
        s.Run(2);
        Check.That(s.Clients[0].IsConnected && s.Host.GetClientId(0) == 777 && s.Host.RejectedTokens == 0, "admitted, with the id its token carries");
        s.Host.TrySend(0, Payload(1, 3000), out _);
        s.Clients[0].TrySend(Payload(2, 50), out _);
        s.Run(1);
        Check.That(s.HostLog.Packets.Count <= 1 && s.HostLog.Packets.All(p => p.Payload.AsSpan().SequenceEqual(Payload(2, 50))), "traffic under the token's keys");
        s.Clients[1].Connect(Setup.HostAddress, s.Now, first);
        s.Clients[2].Connect(Setup.HostAddress, s.Now, Token(1, 999));
        s.Clients[3].Connect(Setup.HostAddress, s.Now, Token(2, 1010, new byte[32]));
        s.Run(6);
        Check.That(s.Logs.Skip(1).All(l => l.Log is ["-0 ConnectTimeout"]) && s.Host.RejectedTokens > 30 && s.Host.ConnectedCount == 1, "a used, an expired and a forged token are not");
        s.Clients[0].Disconnect();
        s.Run(0.5);
        Check.That(s.Host.GetClientId(0) == 0, "the id goes with the client");

        static bool Throws<T>(Action a) where T : Exception { try { a(); return false; } catch (T) { return true; } }
        Check.That(Throws<InvalidOperationException>(() => s.Clients[0].Connect(Setup.HostAddress, 0)) && Throws<ArgumentNullException>(() => s.Clients[0].Connect(Setup.HostAddress, 0, null)), "a token is required");
        Check.That(Throws<InvalidOperationException>(() => new Setup(new NetConfig()).Clients[0].Connect(Setup.HostAddress, 0, first)) && Throws<ArgumentException>(() => new Setup(clientConfig)), "and only in token mode; the host needs the key");
    }

    [Test]
    public static void AFullServerDeniesATokenUnderItsOwnKeys()
    {
        var (hostConfig, clientConfig) = TokenConfigs(() => 5);
        hostConfig.MaxClients = 1;
        var s = new Setup(hostConfig, clients: 2, clientConfig: clientConfig);
        var random = new XorShiftRandom(8);
        for (int i = 0; i < 2; i++) { s.Clients[i].Connect(Setup.HostAddress, s.Now, ConnectTokenFactory.Create(TokenKey, hostConfig.ProtocolId, (ulong)i, 100, random)); s.Run(0.3); }
        Check.That(s.Clients[0].IsConnected && s.Logs[1].Log is ["-0 ServerFull"], "denied at once, by a denial the client can verify");
    }

    /// <summary>Callbacks may end the session they are called for.</summary>
    [Test]
    public static void AListenerMayDisconnectFromItsCallbacks()
    {
        var s = new Setup(new NetConfig());
        s.HostLog.WhenConnected = i => s.Host.Disconnect(i);
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(0.3);
        Check.That(s.HostLog.Log.Take(2).SequenceEqual(["+0", "-0 LocalRequest"]) && s.Host.ConnectedCount == 0, "from OnConnected on the host");
        s = new Setup(new NetConfig());
        s.Logs[0].WhenConnected = _ => s.Clients[0].Disconnect();
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(0.3);
        Check.That(s.Logs[0].Log.SequenceEqual(["+0", "-0 LocalRequest"]) && s.HostLog.Log.SequenceEqual(["+0", "-0 RemoteRequest"]), "from OnConnected on the client");
        s = new Setup(new NetConfig());
        s.HostLog.WhenPacket = i => s.Host.Disconnect(i);
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(0.2);
        s.Clients[0].TrySend([1], out _);
        s.Clients[0].TrySend([2], out _);
        s.Run(0.1);
        Check.That(s.HostLog.Packets.Count == 1 && s.Logs[0].Log[^1] == "-0 RemoteRequest", "from OnPacket: nothing after it");
    }

    // ---- real sockets ----

    static IEnumerable<IUdpSocket> Pair(int kind, int maxDatagram)
    {
        for (int i = 0; i < 2; i++)
            yield return kind == 0 ? new UdpSocket(Address.Loopback(0), maxDatagram) : new NativeUdpSocket(Address.Loopback(0), maxDatagram);
    }

    static bool ReceiveWithin(IUdpSocket socket, Span<byte> buffer, out int length, out Address from)
    {
        // Loopback delivery is immediate in practice; the wait only covers a busy machine.
        for (int i = 0; i < 200; i++)
        {
            if (socket.TryReceive(buffer, out length, out from)) return true;
            Thread.Sleep(1);
        }
        length = 0;
        from = default;
        return false;
    }

    [Test]
    public static void RealSocketsCarryDatagrams()
    {
        for (int kind = 0; kind < 2; kind++)
        {
            if (kind == 1 && !NativeUdpSocket.IsSupported) continue;
            var pair = Pair(kind, 512).ToArray();
            IUdpSocket a = pair[0], b = pair[1];
            var buffer = new byte[512];
            Check.That(a.LocalAddress.Port != 0 && a.LocalAddress != b.LocalAddress && !b.TryReceive(buffer, out _, out _), "bound to its own port, nothing pending");
            for (int i = 1; i <= 512; i += 73)
            {
                Check.That(a.Send(Payload(i, i), b.LocalAddress), "sent");
                Check.That(ReceiveWithin(b, buffer, out int length, out Address from) && length == i && from == a.LocalAddress && buffer.AsSpan(0, i).SequenceEqual(Payload(i, i)), $"{i} bytes across");
            }
            Check.That(!a.Send(default, b.LocalAddress) && !a.Send(new byte[1], Address.None), "nothing, and to nowhere");
            a.Dispose();
            Check.That(!a.Send(new byte[1], b.LocalAddress) && !a.TryReceive(buffer, out _, out _), "closed");
            b.Dispose();
        }
        using IUdpSocket fallback = NativeUdpSocket.CreateOrFallback(Address.Loopback(0));
        Check.That(fallback is NativeUdpSocket == NativeUdpSocket.IsSupported, "the native one where it runs");
        static bool Refused(Action a) { try { a(); return false; } catch (ArgumentException) { return true; } }
        Check.That(Refused(() => new UdpSocket(Address.None)) && (!NativeUdpSocket.IsSupported || Refused(() => new NativeUdpSocket(Address.FromBytes(new byte[16], 0)))), "bad addresses");
    }

    /// <summary>Anyone can send an empty datagram, or one larger than the protocol allows: it is skipped, and what follows still arrives.</summary>
    [Test]
    public static void EmptyAndOversizedDatagramsDoNotBlockARealSocket()
    {
        for (int kind = 0; kind < 2; kind++)
        {
            if (kind == 1 && !NativeUdpSocket.IsSupported) continue;
            using IUdpSocket socket = Pair(kind, 100).First();
            using var stranger = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
            var target = UdpSocket.ToEndPoint(socket.LocalAddress);
            var buffer = new byte[2000];
            stranger.SendTo([], target);
            stranger.SendTo([1, 2, 3], target);
            Check.That(ReceiveWithin(socket, buffer, out int length, out _) && length == 3, $"socket {kind}: the datagram after an empty one");
            stranger.SendTo(new byte[101], target);
            stranger.SendTo([4, 5], target);
            Check.That(ReceiveWithin(socket, buffer, out length, out _) && length == 2, $"socket {kind}: an oversized datagram is dropped, not cut to {length}");
            stranger.SendTo(new byte[60], target);
            stranger.SendTo([6], target);
            Check.That(ReceiveWithin(socket, buffer.AsSpan(0, 50), out length, out _) && length == 1, "so is one larger than the caller's buffer");
        }
    }

    [Test]
    public static void AnIpv6SocketTalksToIpv4()
    {
        if (!System.Net.Sockets.Socket.OSSupportsIPv6) return;
        UdpSocket six;
        try { six = new UdpSocket(Address.FromBytes(new byte[16], 0)); }
        catch (System.Net.Sockets.SocketException) { return; } // (a machine without IPv6)
        using var four = new UdpSocket(Address.Loopback(0));
        var buffer = new byte[10];
        Check.That(six.Send([7, 8], four.LocalAddress) && ReceiveWithin(four, buffer, out int length, out Address from) && length == 2, "dual mode sends to IPv4");
        Check.That(four.Send([9], Address.Loopback(six.LocalAddress.Port)) && ReceiveWithin(six, buffer, out length, out from) && from == four.LocalAddress, "and reports an IPv4 sender as IPv4");
        six.Dispose();
    }

    [Test]
    public static void ASessionRunsOverRealSockets()
    {
        var config = Keyed();
        var hostLog = new Recorder();
        var clientLog = new Recorder();
        using var host = new NetHost(config, NativeUdpSocket.CreateOrFallback(Address.Loopback(0)), new XorShiftRandom(1), hostLog);
        using var client = new NetClient(config, new UdpSocket(Address.Loopback(0)), new XorShiftRandom(2), clientLog);
        double now = 0;
        void Until(Func<bool> done) { for (int i = 0; i < 400 && !done(); i++) { now += 0.005; host.Update(now); client.Update(now); Thread.Sleep(1); } }
        client.Connect(host.LocalAddress, 0);
        Until(() => client.IsConnected);
        Check.That(client.IsConnected && host.ConnectedCount == 1, "connected");
        client.TrySend(Payload(5, 10000), out _);
        host.TrySend(0, Payload(6, 100), out _);
        Until(() => hostLog.Packets.Count > 0 && clientLog.Packets.Count > 0);
        Check.That(hostLog.Packets is [(0, _, var big)] && big.AsSpan().SequenceEqual(Payload(5, 10000)) && clientLog.Packets is [(0, _, var small)] && small.AsSpan().SequenceEqual(Payload(6, 100)), "a fragmented message up, a small one down");
        client.Disconnect();
        Until(() => host.ConnectedCount == 0);
        Check.That(hostLog.Log[^1] == "-0 RemoteRequest", "and it closes");
    }

    /// <summary>A denial is one datagram: when it is lost, the client's next try is answered again, not taken for a replayed token.</summary>
    [Test]
    public static void ALostDenialIsSentAgain()
    {
        foreach (bool tokens in new[] { false, true })
            foreach (bool late in new[] { false, true })
            {
                var (hostConfig, clientConfig) = tokens ? TokenConfigs(() => 5) : (new NetConfig(), new NetConfig());
                hostConfig.MaxClients = 1;
                var s = new Setup(hostConfig, clients: 2, clientConfig: clientConfig);
                var random = new XorShiftRandom(8);
                void Connect(int i)
                {
                    if (tokens) s.Clients[i].Connect(Setup.HostAddress, s.Now, ConnectTokenFactory.Create(TokenKey, hostConfig.ProtocolId, (ulong)i, 100, random));
                    else s.Clients[i].Connect(Setup.HostAddress, s.Now);
                }
                int swallowed = 0;
                s.HostTap.Outgoing = bytes => Protocol.TryReadPrefix(bytes, hostConfig.ProtocolId, out var type) && type == PacketType.Denied && swallowed++ < 2 ? null : bytes;
                Connect(0);
                if (!late) s.Run(0.3); // (late: both are challenged while the slot is free, and one is refused at its answer)
                Connect(1);
                s.Run(3);
                Check.That(s.Host.ConnectedCount == 1 && s.Logs.Count(l => l.Log is ["-0 ServerFull"]) == 1 && swallowed > 2, $"tokens {tokens}, late {late}: told in the end: {string.Join(", ", s.Logs.SelectMany(l => l.Log))}");
                Check.That(s.Host.RejectedTokens == 0, "its token was never a replay");
            }
    }

    /// <summary>Old datagrams sent again by somebody else do not keep a silent client connected.</summary>
    [Test]
    public static void ReplayedPacketsDoNotKeepASessionAlive()
    {
        var s = new Setup(Keyed());
        s.Clients[0].Connect(Setup.HostAddress, 0);
        s.Run(0.5);
        var caught = new List<byte[]>();
        s.Taps[0].Outgoing = bytes => { caught.Add(bytes); return bytes; };
        s.Clients[0].TrySend(Payload(1, 40), out _);
        s.Clients[0].TrySend(Payload(2, 3000), out _);
        s.Run(0.2);
        int whole = caught.Count;
        s.Taps[0].Outgoing = _ => null;
        s.Run(20, () => { foreach (var bytes in caught.Take(whole)) s.Taps[0].Replay(bytes, Setup.HostAddress); });
        Check.That(s.HostLog.Log.Contains("-0 Timeout") && s.HostLog.Packets.Count == 2, $"timed out: {string.Join(", ", s.HostLog.Log)}");
    }
}
