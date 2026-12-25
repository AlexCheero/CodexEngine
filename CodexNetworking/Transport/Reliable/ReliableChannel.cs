using System;
using System.Buffers.Binary;

namespace CodexNetworking.Transport.Reliable
{
    /// <summary>Tuning for one <see cref="ReliableChannel"/>. Both ends must use the same Window.</summary>
    public sealed class ReliableChannelConfig
    {
        /// <summary>Messages that may be unacknowledged at once. Power of two, at most 16384. The receive side starts
        /// at the same size and grows when its reader falls behind.</summary>
        public int Window = 64;

        /// <summary>Messages that wait for room in the window, for bursts whose sender cannot try again later. 0: a full window
        /// refuses the message. The memory is taken when it is first needed.</summary>
        public int Backlog;

        /// <summary>Largest message. Must fit in one packet with the 5 bytes of framing.</summary>
        public int MaxMessageSize = 512;

        /// <summary>Messages packed into one packet at most.</summary>
        public int MaxMessagesPerPacket = 32;

        /// <summary>Lower bound of the resend interval for messages whose packet was neither acked nor lost.</summary>
        public double MinResendInterval = 0.1;

        /// <summary>Resend interval is max(MinResendInterval, this * smoothed RTT).</summary>
        public double ResendRttMultiplier = 2.0;

        /// <summary>Sent packets remembered for ack and loss mapping. Power of two. Match NetConfig.AckBufferSize.</summary>
        public int PacketHistory = 256;

        public void Validate()
        {
            if (!IsPowerOfTwo(Window) || Window > 16384)
                throw new ArgumentOutOfRangeException(nameof(Window));
            if (Backlog < 0)
                throw new ArgumentOutOfRangeException(nameof(Backlog));
            if (MaxMessageSize < 1 || MaxMessageSize > ushort.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(MaxMessageSize));
            if (MaxMessagesPerPacket < 1 || MaxMessagesPerPacket > 255)
                throw new ArgumentOutOfRangeException(nameof(MaxMessagesPerPacket));
            if (!IsPowerOfTwo(PacketHistory))
                throw new ArgumentOutOfRangeException(nameof(PacketHistory));
            if (MinResendInterval <= 0 || ResendRttMultiplier <= 0)
                throw new ArgumentOutOfRangeException(nameof(MinResendInterval));
        }

        private static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;
    }

    /// <summary>
    /// Reliable, ordered messages on top of the unreliable packet layer, for handshake data, spawn
    /// tables and one-shot events. The channel owns no socket: the application asks it to fill a
    /// payload with <see cref="TryWritePacket"/>, sends that payload through <see cref="NetHost"/> or
    /// <see cref="NetClient"/>, reports the resulting sequence with <see cref="PacketSent"/>, and routes
    /// the transport's acked/lost callbacks and received payloads back in. Messages are delivered in
    /// send order with <see cref="TryDequeue"/>. One instance per connection, serving both directions.
    /// The window's buffers are allocated in the constructor. The transport acknowledges a packet whether or not its messages
    /// were dequeued yet, so the sender does not wait for a slow reader: what it did not dequeue is kept here, in up to
    /// <see cref="MostHeld"/> messages. Dequeue regularly.
    /// </summary>
    public sealed class ReliableChannel
    {
        private struct SendEntry
        {
            public bool Used;
            public bool Acked;
            public bool NeedsSend;
            public ushort Id;
            public int Length;
            public double LastSent;
            public byte[] Data;
        }

        private struct ReceiveEntry
        {
            public bool Used;
            public ushort Id;
            public int Length;
            public byte[] Data;
        }

        private struct WaitingEntry
        {
            public int Length;
            public byte[] Data;
        }

        private struct PacketEntry
        {
            public int Start;
            public int Count;
        }

        /// <summary>Per packet: message count. Per message: u16 id, u16 length.</summary>
        public const int PacketHeaderSize = 1;
        public const int MessageHeaderSize = 4;
        /// <summary>Messages kept for a reader that does not dequeue them. Beyond them messages are lost and the channel stops.</summary>
        public const int MostHeld = 16384;

        private readonly ReliableChannelConfig _config;
        private readonly SendEntry[] _send;
        private ReceiveEntry[] _receive; // a power of two, from Window up to MostHeld
        private WaitingEntry[] _waiting = Array.Empty<WaitingEntry>(); // a ring, grown up to Backlog
        private int _waitingHead, _waitingCount;
        private readonly int _windowMask;
        private readonly SequenceBuffer<PacketEntry> _packets;
        private readonly ushort[] _packetIds;
        private readonly int _packetIdMask;
        private readonly ushort[] _staged;
        private int _packetIdCursor;
        private int _stagedCount;
        private bool _stagedPending;
        private ushort _nextSendId;
        private ushort _oldestUnacked;
        private ushort _nextDeliverId;

        public ReliableChannel(ReliableChannelConfig config)
        {
            config.Validate();
            _config = config;
            _windowMask = config.Window - 1;
            _send = new SendEntry[config.Window];
            _receive = new ReceiveEntry[config.Window];
            for (int i = 0; i < config.Window; i++)
            {
                _send[i].Data = new byte[config.MaxMessageSize];
                _receive[i].Data = new byte[config.MaxMessageSize];
            }
            _packets = new SequenceBuffer<PacketEntry>(config.PacketHistory);
            int idCapacity = NextPowerOfTwo(config.PacketHistory * config.MaxMessagesPerPacket);
            _packetIds = new ushort[idCapacity];
            _packetIdMask = idCapacity - 1;
            _staged = new ushort[config.MaxMessagesPerPacket];
        }

        public ReliableChannelConfig Config => _config;

        /// <summary>Messages sent but not yet acknowledged, including ones waiting for their first send.</summary>
        public int UnackedCount => InWindow + _waitingCount;

        public bool CanSend => UnackedCount < _config.Window + _config.Backlog;

        /// <summary>Messages refused because the window and the backlog were full.</summary>
        public long Refused { get; private set; }

        private int InWindow => (ushort)(_nextSendId - _oldestUnacked);

        /// <summary>Smallest payload <see cref="TryWritePacket"/> can use for a message of the given size.</summary>
        public static int PacketSizeFor(int messageLength) => PacketHeaderSize + MessageHeaderSize + messageLength;

        public void Reset()
        {
            for (int i = 0; i < _send.Length; i++)
                _send[i].Used = false;
            for (int i = 0; i < _receive.Length; i++)
                _receive[i].Used = false;
            _waitingHead = 0;
            _waitingCount = 0;
            _packets.Clear();
            _packetIdCursor = 0;
            _stagedCount = 0;
            _stagedPending = false;
            _nextSendId = 0;
            _oldestUnacked = 0;
            _nextDeliverId = 0;
        }

        /// <summary>Queues a message. False when it is empty, too large, or the window and the backlog are full.</summary>
        public bool TrySend(ReadOnlySpan<byte> message)
        {
            if (message.Length == 0 || message.Length > _config.MaxMessageSize)
                return false;
            if (!CanSend)
            {
                Refused++;
                return false;
            }
            if (_waitingCount > 0 || InWindow >= _config.Window)
                Wait(message);
            else
                Admit(message);
            return true;
        }

        /// <summary>Counts a message its sender could not even make for this channel.</summary>
        internal void Refuse() => Refused++;

        private void Wait(ReadOnlySpan<byte> message)
        {
            if (_waitingCount == _waiting.Length)
            {
                var grown = new WaitingEntry[Math.Min(_config.Backlog, Math.Max(16, _waiting.Length * 2))];
                for (int i = 0; i < _waitingCount; i++)
                    grown[i] = _waiting[(_waitingHead + i) % _waiting.Length];
                _waiting = grown;
                _waitingHead = 0;
            }
            ref WaitingEntry entry = ref _waiting[(_waitingHead + _waitingCount++) % _waiting.Length];
            if (entry.Data == null || entry.Data.Length < message.Length)
                entry.Data = new byte[message.Length];
            entry.Length = message.Length;
            message.CopyTo(entry.Data);
        }

        private void AdmitWaiting()
        {
            while (_waitingCount > 0 && InWindow < _config.Window)
            {
                ref WaitingEntry entry = ref _waiting[_waitingHead];
                Admit(new ReadOnlySpan<byte>(entry.Data, 0, entry.Length));
                _waitingHead = (_waitingHead + 1) % _waiting.Length;
                _waitingCount--;
            }
        }

        private void Admit(ReadOnlySpan<byte> message)
        {
            ushort id = _nextSendId++;
            ref SendEntry entry = ref _send[id & _windowMask];
            entry.Used = true;
            entry.Acked = false;
            entry.NeedsSend = true;
            entry.Id = id;
            entry.Length = message.Length;
            entry.LastSent = double.NegativeInfinity;
            message.CopyTo(entry.Data);
        }

        /// <summary>
        /// Fills <paramref name="destination"/> with messages that need (re)sending, oldest first.
        /// Returns false when there is nothing to send right now. After a true result the caller must
        /// call <see cref="PacketSent"/> with the transport sequence, or <see cref="PacketDropped"/>.
        /// </summary>
        public bool TryWritePacket(Span<byte> destination, double now, double smoothedRtt, out int written)
        {
            written = 0;
            if (_stagedPending)
                throw new InvalidOperationException("PacketSent or PacketDropped must follow TryWritePacket");
            if (destination.Length < PacketSizeFor(1))
                return false;

            double interval = Math.Max(_config.MinResendInterval, _config.ResendRttMultiplier * smoothedRtt);
            int offset = PacketHeaderSize;
            int count = 0;
            for (ushort id = _oldestUnacked; id != _nextSendId && count < _config.MaxMessagesPerPacket; id++)
            {
                ref SendEntry entry = ref _send[id & _windowMask];
                if (!entry.Used || entry.Acked)
                    continue;
                if (!entry.NeedsSend && now - entry.LastSent < interval)
                    continue;
                int size = MessageHeaderSize + entry.Length;
                if (offset + size > destination.Length)
                    continue; // try a smaller one; this one goes in the next packet
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset), entry.Id);
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset + 2), (ushort)entry.Length);
                new ReadOnlySpan<byte>(entry.Data, 0, entry.Length).CopyTo(destination.Slice(offset + MessageHeaderSize));
                offset += size;
                entry.NeedsSend = false;
                entry.LastSent = now;
                _staged[count++] = id;
            }
            if (count == 0)
                return false;
            destination[0] = (byte)count;
            written = offset;
            _stagedCount = count;
            _stagedPending = true;
            return true;
        }

        /// <summary>Binds the last written packet to the transport sequence it was sent with.</summary>
        public void PacketSent(ushort sequence)
        {
            if (!_stagedPending)
                return;
            _stagedPending = false;
            ref PacketEntry packet = ref _packets.Insert(sequence);
            packet.Start = _packetIdCursor;
            packet.Count = _stagedCount;
            for (int i = 0; i < _stagedCount; i++)
                _packetIds[(_packetIdCursor + i) & _packetIdMask] = _staged[i];
            _packetIdCursor = (_packetIdCursor + _stagedCount) & _packetIdMask;
        }

        /// <summary>The last written packet was not sent; its messages go out again at once.</summary>
        public void PacketDropped()
        {
            if (!_stagedPending)
                return;
            _stagedPending = false;
            for (int i = 0; i < _stagedCount; i++)
                MarkForResend(_staged[i]);
        }

        /// <summary>Route <see cref="NetListener.OnPacketAcked"/> here. Unknown sequences are ignored.</summary>
        public void OnPacketAcked(ushort sequence)
        {
            if (!_packets.Exists(sequence))
                return;
            ref PacketEntry packet = ref _packets.Get(sequence);
            for (int i = 0; i < packet.Count; i++)
            {
                ushort id = _packetIds[(packet.Start + i) & _packetIdMask];
                ref SendEntry entry = ref _send[id & _windowMask];
                if (entry.Used && entry.Id == id)
                    entry.Acked = true;
            }
            _packets.Remove(sequence);
            while (_oldestUnacked != _nextSendId)
            {
                ref SendEntry head = ref _send[_oldestUnacked & _windowMask];
                if (!head.Acked)
                    break;
                head.Used = false;
                _oldestUnacked++;
            }
            AdmitWaiting();
        }

        /// <summary>Route <see cref="NetListener.OnPacketLost"/> here. Unknown sequences are ignored.</summary>
        public void OnPacketLost(ushort sequence)
        {
            if (!_packets.Exists(sequence))
                return;
            ref PacketEntry packet = ref _packets.Get(sequence);
            for (int i = 0; i < packet.Count; i++)
                MarkForResend(_packetIds[(packet.Start + i) & _packetIdMask]);
            _packets.Remove(sequence);
        }

        /// <summary>
        /// Parses a received channel payload and stores its messages. Returns false when the payload is
        /// malformed; whatever parsed before the error is kept. Call <see cref="TryDequeue"/> afterwards.
        /// </summary>
        public bool OnPacket(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < PacketHeaderSize)
                return false;
            int count = payload[0];
            int offset = PacketHeaderSize;
            for (int i = 0; i < count; i++)
            {
                if (offset + MessageHeaderSize > payload.Length)
                    return false;
                ushort id = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offset));
                int length = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offset + 2));
                offset += MessageHeaderSize;
                if (length == 0 || length > _config.MaxMessageSize || offset + length > payload.Length)
                    return false;
                Store(id, payload.Slice(offset, length));
                offset += length;
            }
            return true;
        }

        /// <summary>
        /// Next message in order, or false. The span stays valid until the next
        /// <see cref="OnPacket"/> or <see cref="TryDequeue"/>.
        /// </summary>
        public bool TryDequeue(out ReadOnlySpan<byte> message)
        {
            if (!TryPeek(out message))
                return false;
            Dequeue();
            return true;
        }

        /// <summary>Next message in order without consuming it, or false.</summary>
        public bool TryPeek(out ReadOnlySpan<byte> message)
        {
            ref ReceiveEntry entry = ref _receive[_nextDeliverId & (_receive.Length - 1)];
            if (!entry.Used || entry.Id != _nextDeliverId)
            {
                message = default;
                return false;
            }
            message = new ReadOnlySpan<byte>(entry.Data, 0, entry.Length);
            return true;
        }

        /// <summary>Consumes the message <see cref="TryPeek"/> returned.</summary>
        public void Dequeue()
        {
            ref ReceiveEntry entry = ref _receive[_nextDeliverId & (_receive.Length - 1)];
            if (!entry.Used || entry.Id != _nextDeliverId)
                return;
            entry.Used = false;
            _nextDeliverId++;
        }

        private void Store(ushort id, ReadOnlySpan<byte> bytes)
        {
            if (SequenceMath.LessThan(id, _nextDeliverId))
                return; // already delivered
            int ahead = SequenceMath.Diff(id, _nextDeliverId);
            if (ahead >= MostHeld)
                return; // nobody reads, or the packet is not from a sender with our window
            if (ahead >= _receive.Length)
                Hold(ahead + 1);
            ref ReceiveEntry entry = ref _receive[id & (_receive.Length - 1)];
            if (entry.Used)
                return; // duplicate (ids less than the ring's length apart never share an entry)
            entry.Data ??= new byte[_config.MaxMessageSize];
            entry.Used = true;
            entry.Id = id;
            entry.Length = bytes.Length;
            bytes.CopyTo(entry.Data);
        }

        // The reader is behind: a larger ring, each held message at its place in it.
        private void Hold(int count)
        {
            var grown = new ReceiveEntry[NextPowerOfTwo(count)];
            for (int i = 0; i < _receive.Length; i++)
            {
                ushort id = (ushort)(_nextDeliverId + i);
                grown[id & (grown.Length - 1)] = _receive[id & (_receive.Length - 1)];
            }
            _receive = grown;
        }

        private void MarkForResend(ushort id)
        {
            ref SendEntry entry = ref _send[id & _windowMask];
            if (entry.Used && entry.Id == id && !entry.Acked)
                entry.NeedsSend = true;
        }

        private static int NextPowerOfTwo(int value)
        {
            int result = 1;
            while (result < value)
                result <<= 1;
            return result;
        }
    }
}
