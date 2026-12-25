using CodexNetworking.Transport;
using CodexNetworking.Transport.Crypto;
using CodexNetworking.Transport.Reliable;
using CodexNetworking.Transport.Simulator;

namespace CodexEngine.Tests;

/// <summary>The transport's parts on their own: addresses, sequences, acks, rates, fragments, packet headers, the reliable channel and the simulated network.</summary>
static class NetTransportPartsTests
{
    static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }

    // ---- addresses ----

    [Test]
    public static void AddressesParsePrintAndConvert()
    {
        Check.That(Address.TryParseIPv4("192.168.0.255", 80, out Address a) && a == Address.IPv4(192, 168, 0, 255, 80) && a.ToString() == "192.168.0.255:80", "dotted");
        foreach (string bad in new[] { null, "", "1.2.3", "1.2.3.4.5", "1.2.3.256", "1..2.3", ".1.2.3", "1.2.3.", "1.2.3.x", "1.2.3.4 ", "99999999999.1.1.1", "::1" })
            Check.That(!Address.TryParseIPv4(bad, 1, out Address none) && none.IsNone, $"'{bad}' is refused");
        byte[] v6 = [.. Enumerable.Range(0x20, 16).Select(i => (byte)i)], back = new byte[16];
        Address six = Address.FromBytes(v6, 443);
        Check.That(six.Family == AddressFamily.IPv6 && six.ByteLength == 16 && six.WriteBytes(back) == 16 && back.AsSpan().SequenceEqual(v6), "IPv6 bytes round trip");
        Check.That(six.ToString() == "[2021:2223:2425:2627:2829:2a2b:2c2d:2e2f]:443", six.ToString());
        Check.That(Address.FromBytes([10, 0, 0, 7], 5) == Address.IPv4(10, 0, 0, 7, 5) && a.WriteBytes(back) == 4 && back[0] == 192 && back[3] == 255 && a.ByteLength == 4, "IPv4 bytes");
        Check.That(Address.None.WriteBytes(back) == 0 && Address.None.ByteLength == 0 && Address.None.ToString() == "none" && Throws<ArgumentException>(() => Address.FromBytes(new byte[5], 1)), "none, and a wrong length");
        Check.That(Address.Loopback(9) == Address.IPv4(127, 0, 0, 1, 9) && Address.Any(9) == Address.IPv4(0, 0, 0, 0, 9) && a.WithPort(81) != a && a.WithPort(81).WithPort(80) == a, "loopback, any, ports");
        Check.That(a.Equals((object)a) && !a.Equals("x") && a.GetHashCode() == Address.IPv4(192, 168, 0, 255, 80).GetHashCode() && new Address(AddressFamily.IPv6, 0, a.Lo, 80) != a, "equality covers the family");
        Check.That(UdpSocket.ToAddress(UdpSocket.ToEndPoint(six)) == six && UdpSocket.ToAddress(new System.Net.IPEndPoint(System.Net.IPAddress.Parse("::ffff:1.2.3.4"), 6)) == Address.IPv4(1, 2, 3, 4, 6), "end points; a mapped IPv4 is IPv4");
        Check.That(UdpSocket.TryResolve("10.1.2.3", 7, out Address literal) && literal == Address.IPv4(10, 1, 2, 3, 7), "a literal needs no lookup");
    }

    /// <summary>Random sets and removes over few keys (long probe runs, wrapping round the table) against a Dictionary.</summary>
    [Test]
    public static void TheAddressMapBehavesAsADictionary()
    {
        var random = new Random(1);
        for (int round = 0; round < 30; round++)
        {
            var map = new AddressMap(8);
            Check.That(map.Capacity == 16, "twice the entries, at least 16");
            var model = new Dictionary<Address, int>();
            Address Key() => Address.IPv4(10, 0, 0, (byte)random.Next(4), (ushort)(5000 + random.Next(6)));
            for (int i = 0; i < 2000; i++)
            {
                Address key = Key();
                if (random.Next(2) == 0 && (model.Count < 15 || model.ContainsKey(key))) { map.Set(key, i); model[key] = i; }
                else Check.That(map.Remove(key) == model.Remove(key), "remove says whether it was there");
                Check.That(map.Count == model.Count, "count");
                foreach (var pair in model) Check.That(map.TryGet(pair.Key, out int value) && value == pair.Value, "every entry is still found");
                key = Key();
                Check.That(map.Contains(key) == model.ContainsKey(key) && map.TryGet(key, out int v) == model.ContainsKey(key) && (model.ContainsKey(key) || v == -1), "no others are");
            }
            map.Clear();
            Check.That(map.Count == 0 && model.Keys.All(k => !map.Contains(k)), "cleared");
        }
        var full = new AddressMap(1);
        for (int i = 0; i < 16; i++) full.Set(Address.Loopback((ushort)i), i);
        Check.That(!full.Contains(Address.Loopback(99)) && Throws<InvalidOperationException>(() => full.Set(Address.Loopback(99), 1)), "a full table refuses a new key");
        full.Set(Address.Loopback(3), 33);
        Check.That(full.TryGet(Address.Loopback(3), out int over) && over == 33 && Throws<ArgumentOutOfRangeException>(() => new AddressMap(0)), "and overwrites a known one");
    }

    // ---- sequences ----

    [Test]
    public static void SequencesCompareAcrossTheWrap()
    {
        var random = new Random(2);
        for (int i = 0; i < 100000; i++)
        {
            ushort b = (ushort)random.Next(65536);
            int distance = random.Next(-32767, 32768);
            ushort a = (ushort)(b + distance);
            Check.That(SequenceMath.GreaterThan(a, b) == distance > 0 && SequenceMath.LessThan(a, b) == distance < 0 && SequenceMath.Diff(a, b) == distance, $"{a} against {b}");
        }
    }

    [Test]
    public static void TheSequenceBufferForgetsWhatLeavesItsWindow()
    {
        var random = new Random(3);
        var buffer = new SequenceBuffer<int>(32);
        Check.That(!buffer.Any && !buffer.Exists(0) && !buffer.IsStale(9) && buffer.Size == 32, "empty");
        var model = new Dictionary<int, int>(); // by unwrapped sequence
        int newest = 65000;
        buffer.Insert((ushort)newest) = 0;
        model[newest] = 0;
        for (int i = 1; i < 40000; i++)
        {
            int sequence = newest + (random.Next(200) == 0 ? random.Next(20, 5000) : random.Next(-31, 4));
            buffer.Insert((ushort)sequence) = i;
            model[sequence] = i;
            newest = Math.Max(newest, sequence);
            foreach (int old in model.Keys.Where(k => k <= newest - 32).ToArray()) model.Remove(old);
            if (random.Next(5) == 0) { int gone = newest - random.Next(32); buffer.Remove((ushort)gone); model.Remove(gone); }
            Check.That(buffer.Newest == (ushort)newest && buffer.Any, "newest");
            for (int s = newest - 40; s <= newest + 40; s++)
            {
                Check.That(buffer.Exists((ushort)s) == model.TryGetValue(s, out int value) && (!model.ContainsKey(s) || buffer.Get((ushort)s) == value), $"{s} with newest {newest}");
                Check.That(buffer.IsStale((ushort)s) == s < newest - 31, "stale");
            }
        }
        buffer.Clear();
        Check.That(!buffer.Any && !buffer.Exists((ushort)newest) && Throws<ArgumentException>(() => new SequenceBuffer<int>(12)) && Throws<ArgumentException>(() => new SequenceBuffer<int>(0)), "cleared; sizes are powers of two");
    }

    // ---- acks ----

    sealed class AckLog : NetListener
    {
        public List<ushort> Acked = [], Lost = [];
        public override void OnPacketAcked(int connection, ushort sequence) => Acked.Add(sequence);
        public override void OnPacketLost(int connection, ushort sequence) => Lost.Add(sequence);
    }

    /// <summary>Two ends exchange 70,000 packets (past the 16-bit wrap) over a lossy, reordering link: every packet is reported
    /// exactly once, an acked one was received, and losses are only late or lost ones.</summary>
    [Test]
    public static void EveryPacketIsAckedOrLostExactlyOnceAcrossTheWrap()
    {
        var random = new Random(4);
        PacketAcks left = new(256, 1.0, 32), right = new(256, 1.0, 32);
        AckLog leftLog = new(), rightLog = new();
        var status = new Dictionary<int, char>(); // unwrapped sequence of left -> . a l
        var received = new HashSet<int>();
        var wire = new List<(double At, int Sent, ushort Sequence, ushort Ack, ulong Bits, bool ToRight)>();
        int ackedSeen = 0, lostSeen = 0;
        const int count = 70000;
        double now = 0;
        void Resolve(int newest)
        {
            int Unwrap(ushort s) => newest - (ushort)((ushort)newest - s);
            for (; ackedSeen < leftLog.Acked.Count; ackedSeen++)
            {
                int s = Unwrap(leftLog.Acked[ackedSeen]);
                Check.That(status[s] == '.' && received.Contains(s), $"{s} acked once, and only if it arrived");
                status[s] = 'a';
            }
            for (; lostSeen < leftLog.Lost.Count; lostSeen++)
            {
                int s = Unwrap(leftLog.Lost[lostSeen]);
                Check.That(status[s] == '.', $"{s} lost once");
                status[s] = 'l';
            }
        }
        for (int i = 0; i < count; i++)
        {
            now += 1 / 60.0;
            left.GetAckHeader(out ushort ack, out ulong bits);
            ushort sequence = left.OnSend(now, 100, true, leftLog, 0);
            Check.That(sequence == (ushort)i, "sequences count up");
            status[i] = '.';
            if (random.Next(100) >= 5) wire.Add((now + 0.05 + random.NextDouble() * 0.05, i, sequence, ack, bits, true));
            right.GetAckHeader(out ack, out bits);
            ushort back = right.OnSend(now, 50, false, rightLog, 0);
            if (random.Next(100) >= 5) wire.Add((now + 0.05 + random.NextDouble() * 0.05, i, back, ack, bits, false));
            for (int k = 0; k < wire.Count; k++)
            {
                var packet = wire[k];
                if (packet.At > now) continue;
                wire.RemoveAt(k--);
                if (packet.ToRight)
                {
                    Check.That(right.OnReceive(packet.Sequence, now, 100) && right.HasReceived(packet.Sequence), "a new packet is accepted");
                    Check.That(!right.OnReceive(packet.Sequence, now, 100), "a duplicate is not");
                    received.Add(packet.Sent);
                    right.ProcessAcks(packet.Ack, packet.Bits, now, rightLog, 0);
                }
                else if (left.OnReceive(packet.Sequence, now, 50)) left.ProcessAcks(packet.Ack, packet.Bits, now, leftLog, 0);
            }
            left.Update(now, leftLog, 0);
            right.Update(now, rightLog, 0);
            Resolve(i);
        }
        left.Update(now + 2, leftLog, 0);
        Resolve(count - 1);
        int acked = status.Values.Count(c => c == 'a'), lost = status.Values.Count(c => c == 'l');
        Check.That(acked + lost == count, "nothing is left unresolved");
        Check.That(lost > count * 0.04 && lost < count * 0.06, $"about the 5% the link drops: {lost}");
        Check.That(rightLog.Acked.Count == 0 && rightLog.Lost.Count == 0, "packets sent without notify stay silent");
        ConnectionStats stats = left.Stats;
        Check.That(stats.PacketsSent == count && stats.BytesSent == count * 100L && stats.PacketsAcked == acked && stats.PacketsLost == lost, "the counters agree");
        Check.That(stats.SmoothedRtt is > 0.1 and < 0.25 && Math.Abs(stats.PacketLossFraction - lost / (double)count) < 1e-9, $"round trip {stats.SmoothedRtt}");
        Check.That(right.IsStale((ushort)(right.NewestReceived - 300)) && right.HasReceivedAny, "an old sequence is stale");
        left.Reset();
        Check.That(left.NextSequence == 0 && !left.HasReceivedAny && left.Stats.PacketsSent == 0 && new ConnectionStats().PacketLossFraction == 0, "reset");
    }

    [Test]
    public static void LossIsDeclaredByReorderAndByTime()
    {
        var log = new AckLog();
        var acks = new PacketAcks(64, 1.0, 8);
        for (int i = 0; i < 12; i++) acks.OnSend(0, 10, true, log, 0);
        acks.ProcessAcks(8, 1, 0.1, log, 0);
        Check.That(log.Acked is [8] && log.Lost.Count == 0, "eight newer is still inside the window of 8");
        acks.ProcessAcks(9, 1, 0.1, log, 0);
        Check.That(log.Lost is [0], "nine newer: the first is lost");
        acks.ProcessAcks(0, 1, 0.2, log, 0);
        Check.That(log.Acked.Count == 2 && acks.Stats.PacketsLost == 1, "a late ack does not change a loss");
        acks.Update(1.0, log, 0);
        Check.That(log.Lost.Count == 1, "exactly the timeout is not over it");
        acks.Update(1.01, log, 0);
        Check.That(log.Lost.SequenceEqual(new ushort[] { 0, 1, 2, 3, 4, 5, 6, 7, 10, 11 }), "the rest go by time");
        acks.ProcessAcks(500, ulong.MaxValue, 1.1, log, 0);
        Check.That(log.Acked.Count == 2, "acks of what was never sent are ignored");
        for (int i = 0; i < 65; i++) acks.OnSend(2, 1, true, log, 0);
        Check.That(log.Lost.Count == 11, "an unresolved packet is reported lost before its slot is reused");
        new PacketAcks(64, 1, 8).GetAckHeader(out _, out ulong none);
        Check.That(none == 0, "nothing received acks nothing");
    }

    // ---- rates and congestion ----

    [Test]
    public static void TheMeterMeasuresAOneSecondWindow()
    {
        var meter = new BandwidthMeter();
        Check.That(meter.Rate(5) == 0, "no traffic");
        double now = 5;
        for (int i = 0; i < 300; i++) { now += 0.01; meter.Add(100, now); }
        Check.That(Math.Abs(meter.Rate(now) - 10000) < 1100, $"10 kB a second: {meter.Rate(now)}");
        Check.That(meter.Rate(now + 0.5) is > 3500 and < 6000, "half a second later about half is in the window");
        Check.That(meter.Rate(now + 1.2) == 0 && meter.Rate(now) == 0, "after a second nothing; time does not run back");
        meter.Add(50, 1000);
        Check.That(meter.Rate(1000) > 0, "a long gap clears the window and starts over");
        meter.Reset();
        meter.Add(9, -3);
        Check.That(meter.Rate(-3) > 0, "time before zero");
    }

    [Test]
    public static void CongestionFollowsTheRoundTripAndAdaptsItsRecovery()
    {
        var control = new CongestionControl(0.25, 4, 1, 10, 5);
        control.Reset(0);
        control.Update(0.1, 0.1);
        Check.That(!control.IsCongested && control.RecoveryTime == 4, "calm");
        control.Update(6, 0.1);
        control.Update(12, 0.1);
        control.Update(18, 0.1);
        Check.That(control.RecoveryTime == 1, "calm periods halve the recovery down to the minimum");
        control.Update(20, 0.3);
        Check.That(control.IsCongested && control.RecoveryTime == 1, "over the threshold at once; not a relapse");
        control.Update(20.5, 0.1);
        control.Update(21.4, 0.1);
        Check.That(control.IsCongested, "not calm for long enough");
        control.Update(21.45, 0.4);
        control.Update(21.5, 0.1);
        control.Update(22.4, 0.1);
        Check.That(control.IsCongested, "a spike starts the wait again");
        control.Update(22.6, 0.1);
        Check.That(!control.IsCongested, "recovered");
        double expected = 1, now = 23;
        for (int i = 0; i < 6; i++)
        {
            control.Update(now += 0.1, 0.5);
            expected = Math.Min(10, expected * 2);
            Check.That(control.IsCongested && control.RecoveryTime == expected, $"relapse {i} doubles the recovery up to the maximum");
            control.Update(now += 0.1, 0);
            control.Update(now += expected + 0.01, 0);
            Check.That(!control.IsCongested, "recovered after the longer wait");
        }
        control.Reset(now);
        Check.That(control.RecoveryTime == 4 && !control.IsCongested, "reset");
    }

    // ---- fragments ----

    [Test]
    public static void FragmentsReassembleInAnyOrderInterleaved()
    {
        var random = new Random(5);
        const int size = 50;
        var assembler = new FragmentAssembler(4, 64, size);
        for (int round = 0; round < 400; round++)
        {
            // Three messages at once, their fragments shuffled together, some twice.
            var parts = new List<(ushort Sequence, byte Index, byte Count, byte[] Data)>();
            var messages = new Dictionary<ushort, byte[]>();
            for (int m = 0; m < 3; m++)
            {
                ushort sequence = (ushort)(65500 + round * 3 + m);
                var message = new byte[random.Next(size + 1, size * (random.Next(4) == 0 ? 64 : 6) + 1)];
                random.NextBytes(message);
                messages[sequence] = message;
                int count = (message.Length + size - 1) / size;
                for (int i = 0; i < count; i++) parts.Add((sequence, (byte)i, (byte)count, message[(i * size)..Math.Min(message.Length, (i + 1) * size)]));
            }
            var order = parts.Concat(parts.Where(_ => random.Next(5) == 0)).OrderBy(_ => random.Next()).ToArray();
            var seen = new HashSet<(ushort, byte)>();
            foreach (var part in order)
            {
                if (!messages.ContainsKey(part.Sequence)) continue;
                seen.Add((part.Sequence, part.Index));
                bool complete = assembler.TryAdd(part.Sequence, part.Index, part.Count, part.Data, out var whole);
                Check.That(complete == (seen.Count(s => s.Item1 == part.Sequence) == part.Count), "complete with its last missing fragment");
                if (complete) { Check.That(whole.SequenceEqual(messages[part.Sequence]), "the message"); messages.Remove(part.Sequence); }
            }
            Check.That(messages.Count == 0, "all three arrived");
        }
    }

    [Test]
    public static void MalformedFragmentsAreRefused()
    {
        var assembler = new FragmentAssembler(4, 8, 10);
        bool Add(int sequence, int index, int count, int length) => assembler.TryAdd((ushort)sequence, (byte)index, (byte)count, new byte[length], out _);
        Check.That(!Add(1, 0, 1, 10) && !Add(1, 0, 9, 10) && !Add(1, 2, 2, 10) && !Add(1, 0, 0, 10), "counts and indices out of range");
        Check.That(!Add(1, 0, 2, 9) && !Add(1, 0, 2, 11) && !Add(1, 1, 2, 0) && !Add(1, 1, 2, 11), "an inner fragment is full, the last one is not empty nor longer");
        Check.That(!Add(1, 0, 3, 10) && !Add(1, 1, 2, 5) && !Add(1, 1, 3, 10), "a different count for the same message is ignored");
        Check.That(Add(1, 2, 3, 1), "and does not spoil it");
        Add(20, 0, 2, 10);
        Check.That(!Add(10, 0, 2, 10) && !Add(10, 1, 2, 10), "a message older than the window");
        assembler.Reset();
        Check.That(!Add(20, 1, 2, 10) && Throws<ArgumentOutOfRangeException>(() => new FragmentAssembler(4, 65, 10)) && Throws<ArgumentOutOfRangeException>(() => new FragmentAssembler(4, 1, 10)), "reset forgets the first half");
    }

    // ---- packet headers ----

    [Test]
    public static void HeadersRoundTripAndShortOnesAreRefused()
    {
        var random = new Random(6);
        var buffer = new byte[256];
        for (int i = 0; i < 2000; i++)
        {
            var header = new SessionHeader
            {
                Type = (PacketType)random.Next(5, 9), SessionId = (uint)random.NextInt64(1L << 32), Sequence = (ushort)random.Next(65536), Ack = (ushort)random.Next(65536),
                AckBits = (ulong)random.NextInt64() * 2 + 1,
            };
            if (header.Type == PacketType.Fragment) { header.FragmentIndex = (byte)random.Next(64); header.FragmentCount = (byte)random.Next(65); }
            int size = Protocol.WriteSessionHeader(buffer, 77, header);
            Check.That(size == (header.Type == PacketType.Fragment ? Protocol.FragmentHeaderSize : Protocol.SessionHeaderSize), "size");
            Check.That(Protocol.TryReadPrefix(buffer, 77, out PacketType type) && type == header.Type && !Protocol.TryReadPrefix(buffer, 78, out _), "prefix");
            Check.That(Protocol.TryReadSessionHeader(buffer.AsSpan(0, size), out SessionHeader back, out int read) && read == size && back.Equals(header), "every field");
            Check.That(!Protocol.TryReadSessionHeader(buffer.AsSpan(0, size - 1), out _, out _), "one byte short");
        }
        for (int type = 0; type < 256; type++)
        {
            buffer[4] = (byte)type;
            Check.That(Protocol.TryReadPrefix(buffer, 77, out _) == type is >= 1 and <= 8, "known types only");
        }
        Check.That(!Protocol.TryReadPrefix(buffer.AsSpan(0, 4), 77, out _), "shorter than the prefix");

        int challenge = Protocol.WriteChallenge(buffer, 77, PacketType.Challenge, 123456789012345, 987654321098765);
        Check.That(challenge == Protocol.ChallengeSize && Protocol.TryReadChallenge(buffer.AsSpan(0, challenge), out ulong client, out ulong server) && client == 123456789012345 && server == 987654321098765 && !Protocol.TryReadChallenge(buffer.AsSpan(0, challenge - 1), out _, out _), "challenge");
        int denied = Protocol.WriteDenied(buffer, 77, 5, DisconnectReason.ServerFull);
        Check.That(Protocol.TryReadDenied(buffer.AsSpan(0, denied), out client, out DisconnectReason reason) && client == 5 && reason == DisconnectReason.ServerFull && !Protocol.TryReadDenied(buffer.AsSpan(0, denied - 1), out _, out _), "denied");
        Array.Fill(buffer, (byte)9);
        int request = Protocol.WriteConnectRequest(buffer, 77, 42, default);
        Check.That(request == 64 && buffer.AsSpan(13, 51).IndexOfAnyExcept((byte)0) < 0 && Protocol.TryReadConnectRequest(buffer.AsSpan(0, request), false, out client, out var token) && client == 42 && token.IsEmpty, "a request is padded with zeros");
        Check.That(request > Protocol.ChallengeSize + Protocol.HandshakeTagSize && !Protocol.TryReadConnectRequest(buffer.AsSpan(0, 63), false, out _, out _) && !Protocol.TryReadConnectRequest(buffer.AsSpan(0, 64), true, out _, out _), "and larger than its answer: no amplification");
        var tokenBytes = new byte[ConnectToken.Size];
        random.NextBytes(tokenBytes);
        request = Protocol.WriteConnectRequest(buffer, 77, 43, tokenBytes);
        Check.That(request == 128 && Protocol.TryReadConnectRequest(buffer.AsSpan(0, request), true, out _, out token) && token.SequenceEqual(tokenBytes), "with a token");

        var ids = new HashSet<uint>();
        for (ulong i = 0; i < 1000; i++) Check.That(ids.Add(Protocol.DeriveSessionId(i, 5)), "session ids differ");
    }

    [Test]
    public static void HandshakeTagsVerify()
    {
        var buffer = new byte[64];
        byte[] key = new byte[32];
        key[3] = 7;
        int length = Protocol.WriteChallenge(buffer, 1, PacketType.Challenge, 2, 3);
        int full = Protocol.SealHandshake(buffer, length, key, SessionKeys.PurposeChallenge);
        Check.That(full == length + 16 && Protocol.VerifyHandshake(buffer.AsSpan(0, full), length, key, SessionKeys.PurposeChallenge), "sealed and verified");
        Check.That(!Protocol.VerifyHandshake(buffer.AsSpan(0, full - 1), length, key, SessionKeys.PurposeChallenge) && !Protocol.VerifyHandshake(buffer.AsSpan(0, full), length, key, SessionKeys.PurposeDenied), "cut, and for another purpose");
        buffer[6] ^= 1;
        Check.That(!Protocol.VerifyHandshake(buffer.AsSpan(0, full), length, key, SessionKeys.PurposeChallenge), "changed");
    }

    [Test]
    public static void ConfigurationsAreValidated()
    {
        static bool Bad(Action<NetConfig> change) { var c = new NetConfig(); change(c); return Throws<ArgumentException>(c.Validate); }
        new NetConfig().Validate();
        Check.That(Bad(c => c.Mtu = 127) && Bad(c => c.Mtu = 65508) && Bad(c => c.MaxClients = 0) && Bad(c => c.MaxClients = 4097) && Bad(c => c.MaxPendingConnections = 0) && Bad(c => c.AckBufferSize = 100)
            && Bad(c => c.AckBufferSize = 32) && Bad(c => c.ReassemblyBufferSize = 3) && Bad(c => c.MaxFragments = 65) && Bad(c => c.MaxFragments = 1) && Bad(c => c.LossReorderWindow = 256) && Bad(c => c.LossReorderWindow = 0)
            && Bad(c => c.DisconnectRedundancy = 0) && Bad(c => c.KeepAliveInterval = 0) && Bad(c => c.LossTimeout = -1) && Bad(c => c.CongestionMaxRecoverySeconds = 5) && Bad(c => c.CongestionMinRecoverySeconds = 11)
            && Bad(c => c.Encryption = EncryptionMode.PreSharedKey) && Bad(c => { c.Encryption = EncryptionMode.PreSharedKey; c.PreSharedKey = new byte[31]; }) && Bad(c => { c.Encryption = EncryptionMode.ConnectToken; c.TokenKey = new byte[3]; })
            && Bad(c => c.TokenReplayMemory = 0) && Bad(c => c.UnixTime = null), "every bad value is refused");
        var plain = new NetConfig();
        var sealedConfig = new NetConfig { Encryption = EncryptionMode.PreSharedKey, PreSharedKey = new byte[32] };
        Check.That(plain.MaxPayloadSize == 1200 - 21 && sealedConfig.MaxPayloadSize == plain.MaxPayloadSize - 16 && plain.MaxMessageSize == (1200 - 23) * 16 && plain.ConnectRequestSize == 64 && new NetConfig { Encryption = EncryptionMode.ConnectToken }.ConnectRequestSize == 128, "sizes");
        static bool BadChannel(Action<ReliableChannelConfig> change) { var c = new ReliableChannelConfig(); change(c); return Throws<ArgumentOutOfRangeException>(c.Validate); }
        Check.That(BadChannel(c => c.Window = 3) && BadChannel(c => c.Window = 32768) && BadChannel(c => c.MaxMessageSize = 0) && BadChannel(c => c.MaxMessageSize = 65536) && BadChannel(c => c.MaxMessagesPerPacket = 256) && BadChannel(c => c.MaxMessagesPerPacket = 0) && BadChannel(c => c.PacketHistory = 7) && BadChannel(c => c.MinResendInterval = 0), "the channel's too");
    }

    // ---- reliable channel ----

    static byte[] Message(int i) { var m = new byte[4 + i * 37 % 60]; BitConverter.TryWriteBytes(m, i); for (int k = 4; k < m.Length; k++) m[k] = (byte)(i + k); return m; }

    /// <summary>Tens of thousands of messages each way over a link that drops, duplicates and reorders, past the wrap of the message ids: in order, once, intact.</summary>
    [Test]
    public static void TheChannelDeliversEverythingInOrderOverABadLink()
    {
        var random = new Random(7);
        var config = new ReliableChannelConfig { Window = 256, MaxMessageSize = 64 };
        ReliableChannel sender = new(config), receiver = new(config);
        AckLog log = new();
        var acks = new PacketAcks(256, 0.5, 32);
        var wire = new List<(double At, ushort Sequence, byte[] Data)>();
        var buffer = new byte[1100];
        int sent = 0, got = 0;
        double now = 0;
        ushort newest = 0;
        bool any = false;
        const int count = 70000;
        int steps = 0;
        while (got < count && steps++ < 100000)
        {
            now += 0.02;
            while (sent < count && sender.TrySend(Message(sent))) sent++;
            Check.That(sender.UnackedCount <= 256 && (sent == count || !sender.CanSend), "the window bounds what is under way");
            for (int p = 0; p < 24 && sender.TryWritePacket(buffer, now, 0.05, out int written); p++)
            {
                if (random.Next(50) == 0) { sender.PacketDropped(); continue; }
                ushort sequence = acks.OnSend(now, written, true, log, 0);
                sender.PacketSent(sequence);
                if (random.Next(10) != 0) wire.Add((now + random.NextDouble() * 0.05, sequence, buffer[..written]));
                if (random.Next(20) == 0) wire.Add((now + 0.05, sequence, buffer[..written]));
            }
            for (int k = wire.Count - 1; k >= 0; k--)
            {
                if (wire[k].At > now) continue;
                Check.That(receiver.OnPacket(wire[k].Data), "well formed");
                // (acked one by one: which acks travel is the transport's business)
                if (random.Next(10) != 0) acks.ProcessAcks(wire[k].Sequence, 1, now, log, 0);
                newest = any && SequenceMath.LessThan(wire[k].Sequence, newest) ? newest : wire[k].Sequence;
                any = true;
                wire.RemoveAt(k);
            }
            acks.Update(now, log, 0);
            foreach (ushort s in log.Acked) sender.OnPacketAcked(s);
            foreach (ushort s in log.Lost) sender.OnPacketLost(s);
            log.Acked.Clear();
            log.Lost.Clear();
            while (receiver.TryPeek(out var peeked))
            {
                Check.That(peeked.SequenceEqual(Message(got)), $"message {got} in order and intact");
                if (got++ % 2 == 0) receiver.Dequeue();
                else Check.That(receiver.TryDequeue(out var same) && same.SequenceEqual(Message(got - 1)), "a peek does not consume");
            }
        }
        Check.That(got == count, $"all delivered: {got}");
    }

    [Test]
    public static void TheChannelKeepsItsRules()
    {
        var config = new ReliableChannelConfig { Window = 4, MaxMessageSize = 16 };
        var channel = new ReliableChannel(config);
        var buffer = new byte[100];
        Check.That(!channel.TrySend(default) && !channel.TrySend(new byte[17]) && !channel.TryWritePacket(buffer, 0, 0, out _), "empty and oversized messages are refused; nothing to write");
        channel.TrySend([1, 1, 1, 1, 1, 1]);
        channel.TrySend([2]);
        Check.That(!channel.TryWritePacket(new byte[5], 0, 0, out _), "no room for one byte");
        Check.That(channel.TryWritePacket(new byte[8], 0, 0, out int written) && written == ReliableChannel.PacketSizeFor(1), "a smaller message goes when the first does not fit");
        Check.That(Throws<InvalidOperationException>(() => channel.TryWritePacket(new byte[50], 0, 0, out _)), "each packet must be reported");
        channel.PacketSent(10);
        Check.That(channel.TryWritePacket(buffer, 0, 0, out written) && written == ReliableChannel.PacketSizeFor(6), "the first goes next");
        channel.PacketSent(11);
        Check.That(!channel.TryWritePacket(buffer, 0.05, 0, out _), "not again before the resend interval");
        Check.That(!channel.TryWritePacket(buffer, 0.15, 0.1, out _) && channel.TryWritePacket(buffer, 0.25, 0.1, out written) && buffer[0] == 2, "twice the round trip later both go again");
        channel.PacketSent(12);
        channel.OnPacketAcked(10);
        Check.That(channel.UnackedCount == 2, "the second acked, the first still holds the window");
        channel.OnPacketAcked(11);
        channel.OnPacketAcked(99);
        channel.OnPacketLost(12);
        channel.OnPacketLost(98);
        Check.That(channel.UnackedCount == 0 && !channel.TryWritePacket(buffer, 9, 0, out _), "all acked; losing the copy changes nothing");
        channel.PacketSent(13);
        channel.PacketDropped();

        for (int i = 0; i < 4; i++) Check.That(channel.TrySend([(byte)i]), "room");
        Check.That(!channel.CanSend && !channel.TrySend([9]), "the window is full");
        channel.TryWritePacket(buffer, 10, 0, out written);
        channel.PacketSent(20);
        channel.OnPacketLost(20);
        Check.That(channel.TryWritePacket(buffer, 10, 0, out _), "a lost packet's messages go at once");
        channel.PacketDropped();
        Check.That(channel.TryWritePacket(buffer, 10, 0, out _), "so do those of a packet that was not sent");
        channel.PacketSent(21);
        channel.Reset();
        Check.That(channel.UnackedCount == 0 && !channel.TryDequeue(out _) && !channel.TryWritePacket(buffer, 11, 0, out _), "reset");
        channel.Dequeue();
        Check.That(ReferenceEquals(channel.Config, config), "config");
    }

    [Test]
    public static void MalformedChannelPayloadsAreRefused()
    {
        var channel = new ReliableChannel(new ReliableChannelConfig { Window = 4, MaxMessageSize = 8 });
        Check.That(!channel.OnPacket(default) && channel.OnPacket(new byte[] { 0 }), "empty; no messages");
        Check.That(!channel.OnPacket(new byte[] { 1, 0, 0, 1 }) && !channel.OnPacket(new byte[] { 1, 0, 0, 0, 0 }) && !channel.OnPacket(new byte[] { 1, 0, 0, 9, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }) && !channel.OnPacket(new byte[] { 1, 0, 0, 3, 0, 1, 2 }), "cut header, empty, too long, cut body");
        Check.That(!channel.OnPacket(new byte[] { 2, 0, 0, 1, 0, 42, 1 }) && channel.TryDequeue(out var kept) && kept is [42], "what parsed before the error is kept");
        Check.That(channel.OnPacket(new byte[] { 1, 5, 0, 1, 0, 1 }) && channel.OnPacket(new byte[] { 1, 0, 0, 1, 0, 1 }) && !channel.TryPeek(out _), "beyond the window and already delivered: dropped");
        Check.That(channel.OnPacket(new byte[] { 1, 1, 0, 1, 0, 7 }) && channel.OnPacket(new byte[] { 1, 1, 0, 1, 0, 8 }) && channel.TryDequeue(out kept) && kept is [7], "a duplicate does not overwrite");
        var random = new Random(8);
        for (int i = 0; i < 20000; i++)
        {
            var bytes = new byte[random.Next(0, 40)];
            random.NextBytes(bytes);
            if (bytes.Length > 4) { bytes[2] = 0; bytes[4] = 0; }
            channel.OnPacket(bytes);
            while (channel.TryDequeue(out var message)) Check.That(message.Length is >= 1 and <= 8, "only messages of a valid size come out");
        }
    }

    // ---- the simulated network ----

    [Test]
    public static void TheSimulatorDelaysDropsDuplicatesAndReorders()
    {
        List<int> Run(ulong seed, NetworkConditions conditions, int count, out SimulatedNetwork network, out List<double> delays)
        {
            network = new SimulatedNetwork(seed, 8192) { Conditions = conditions };
            SimulatedSocket a = network.CreateSocket(Address.Loopback(1)), b = network.CreateSocket(Address.Loopback(2));
            var got = new List<int>();
            delays = [];
            var buffer = new byte[100];
            for (int i = 0; i < count + 200; i++)
            {
                network.Update(i * 0.01);
                while (b.TryReceive(buffer, out int length, out Address from))
                {
                    int value = BitConverter.ToInt32(buffer);
                    Check.That(length == 8 && from == a.LocalAddress && BitConverter.ToInt32(buffer, 4) == ~value, "intact, from the sender");
                    got.Add(value);
                    delays.Add((i - value) * 0.01);
                }
                if (i < count) Check.That(a.Send([.. BitConverter.GetBytes(i), .. BitConverter.GetBytes(~i)], b.LocalAddress), "sent");
            }
            return got;
        }
        var perfect = Run(1, NetworkConditions.Perfect, 500, out _, out _);
        Check.That(perfect.SequenceEqual(Enumerable.Range(0, 500)), "a perfect link keeps the order");
        var rough = NetworkConditions.Create(0.05, 0.06, 0.2, 0.1);
        var first = Run(5, rough, 4000, out SimulatedNetwork network, out var delays);
        Check.That(first.SequenceEqual(Run(5, rough, 4000, out _, out _)) && !first.SequenceEqual(Run(6, rough, 4000, out _, out _)), "the same seed gives the same run");
        int distinct = first.Distinct().Count();
        Check.That(distinct is > 3100 and < 3300 && first.Count - distinct is > 250 and < 400, $"a fifth lost ({distinct} arrived), a tenth of the rest twice ({first.Count - distinct})");
        Check.That(delays.Min() >= 0.05 - 1e-9 && delays.Max() <= 0.12 + 1e-9 && first.Zip(first.Skip(1)).Any(p => p.First > p.Second), "within latency and jitter, reordered");
        Check.That(network.Delivered == first.Count && network.Dropped == 4000 - distinct && network.Duplicated == first.Count - distinct && network.InFlight == 0, "the counters");
    }

    [Test]
    public static void SimulatedSocketsFollowTheSocketContract()
    {
        var network = new SimulatedNetwork(1, 4, 100);
        SimulatedSocket a = network.CreateSocket(Address.Loopback(1)), b = network.CreateSocket(Address.Loopback(2));
        Check.That(Throws<InvalidOperationException>(() => network.CreateSocket(Address.Loopback(1))) && Throws<ArgumentException>(() => network.CreateSocket(Address.None)), "addresses are unique");
        Check.That(!a.Send(default, b.LocalAddress) && !a.Send(new byte[101], b.LocalAddress) && network.MaxDatagramSize == 100 && network.Capacity == 4, "empty and oversized datagrams are refused");
        a.Send(new byte[60], b.LocalAddress);
        a.Send(new byte[20], b.LocalAddress);
        a.Send(new byte[5], Address.Loopback(9));
        network.Update(1);
        Check.That(b.Pending == 2 && network.Dropped == 1 && b.TryReceive(new byte[50], out int length, out _) && length == 20 && !b.TryReceive(new byte[50], out _, out _), "one that does not fit the buffer is dropped, not cut");
        for (int i = 0; i < 6; i++) a.Send(new byte[1], b.LocalAddress);
        Check.That(network.InFlight == 4 && network.Dropped == 3, "a full network drops");
        network.DropInFlight();
        Check.That(network.InFlight == 0 && network.Dropped == 7, "dropped on demand");
        a.Send(new byte[1], b.LocalAddress);
        network.Update(2);
        a.Send(new byte[1], b.LocalAddress);
        b.Dispose();
        b.Dispose();
        network.Update(3);
        Check.That(!b.Send(new byte[1], a.LocalAddress) && network.InFlight == 0, "a closed socket neither sends nor receives");
        network.CreateSocket(Address.Loopback(2));
        for (int i = 0; i < 4; i++) a.Send(new byte[1], b.LocalAddress);
        Check.That(network.InFlight == 4, "its address and every buffer are free again");
    }

    /// <summary>
    /// The transport acknowledges a packet whether or not its messages were read, so a sender's window moves on while a slow reader
    /// falls behind: nothing may be lost, and the channel must not stop for good.
    /// </summary>
    [Test]
    public static void ASlowReaderLosesNothing()
    {
        var config = new ReliableChannelConfig { Window = 4, MaxMessageSize = 16 };
        ReliableChannel sender = new(config), receiver = new(config);
        var buffer = new byte[400];
        ushort sequence = 0;
        int sent = 0, got = 0;
        void Read(int most) { while (most-- > 0 && receiver.TryDequeue(out var m)) { Check.That(BitConverter.ToInt32(m) == got && m.Length == 4 + got % 9, $"message {got}"); got++; } }
        for (int round = 0; round < 50; round++)
        {
            for (int i = 0; i < 4; i++) { var m = new byte[4 + sent % 9]; BitConverter.TryWriteBytes(m, sent); Check.That(sender.TrySend(m), "room"); sent++; }
            Check.That(sender.TryWritePacket(buffer, round, 0, out int size), "a packet");
            sender.PacketSent(sequence);
            receiver.OnPacket(buffer.AsSpan(0, size)); receiver.OnPacket(buffer.AsSpan(0, size));
            sender.OnPacketAcked(sequence++);
            Read(1);
        }
        Check.That(got == 50 && sent == 200, "it read one of four");
        Read(1000);
        Check.That(got == 200, $"the rest was kept: {got} of 200");
        receiver.Reset();
        Check.That(!receiver.TryPeek(out _), "reset");
        // A message far ahead of anything a sender could have under way is not kept room for.
        long before = GC.GetAllocatedBytesForCurrentThread();
        Check.That(receiver.OnPacket([1, 0xFF, 0x7F, 1, 0, 9]) && GC.GetAllocatedBytesForCurrentThread() - before < 1000, "ignored");
    }

    /// <summary>With a backlog, what does not fit the window waits its turn, in order, across the wrap of the ids.</summary>
    [Test]
    public static void ABacklogHoldsWhatTheWindowDoesNot()
    {
        var config = new ReliableChannelConfig { Window = 4, MaxMessageSize = 16, Backlog = 100 };
        ReliableChannel sender = new(config), receiver = new(config);
        var buffer = new byte[400];
        ushort sequence = 0;
        int sent = 0, got = 0;
        bool Send() { var m = new byte[4 + sent % 9]; BitConverter.TryWriteBytes(m, sent); if (!sender.TrySend(m)) return false; sent++; return true; }
        while (Send()) { }
        Check.That(sent == 104 && sender.UnackedCount == 104 && !sender.CanSend && sender.Refused == 1, $"the window and the backlog are full: {sent}");
        for (int round = 0; got < 70_000; round++)
        {
            Check.That(sender.TryWritePacket(buffer, round, 0, out int size), "a packet");
            sender.PacketSent(sequence);
            if (round % 7 == 3) sender.OnPacketLost(sequence++);
            else { receiver.OnPacket(buffer.AsSpan(0, size)); sender.OnPacketAcked(sequence++); }
            while (receiver.TryDequeue(out var m)) { Check.That(BitConverter.ToInt32(m) == got && m.Length == 4 + got % 9, $"message {got}"); got++; }
            for (int i = 0; i < round % 9; i++) Send();
        }
        sender.Reset();
        Check.That(sender.UnackedCount == 0 && sender.CanSend && !sender.TryWritePacket(buffer, 1e6, 0, out _), "reset");
        Check.That(Throws<ArgumentOutOfRangeException>(() => new ReliableChannelConfig { Backlog = -1 }.Validate()), "validated");
    }
}
