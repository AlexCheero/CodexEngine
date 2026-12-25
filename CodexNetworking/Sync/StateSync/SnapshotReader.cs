using System;
using CodexECS;
using CodexNetworking.Serialization;

namespace CodexNetworking.Sync.StateSync
{
    /// <summary>Header of a snapshot packet.</summary>
    public struct SnapshotHeader
    {
        public int Tick;
        public int Client;
        /// <summary>Ticks the client's newest input arrived before the server needed it; negative means late.</summary>
        public int InputLead;
        public int GhostCount;
        /// <summary>Bits per ghost id in this packet.</summary>
        public int IdBits;
    }

    /// <summary>
    /// Client side of state replication: applies snapshot packets from <see cref="SnapshotWriter"/>
    /// to the local world, spawning, updating and despawning ghosts through a <see cref="GhostMap"/>.
    /// Out-of-order packets are applied too; the caller decides whether an older tick is still
    /// wanted (see <see cref="SnapshotHeader.Tick"/>). Malformed packets return false and may have
    /// been partially applied.
    /// </summary>
    public sealed class SnapshotReader
    {
        private readonly ReplicationRegistry _registry;
        private readonly ReplicationRegistry.ReceivedHistory _history;
        private readonly bool[] _mask;
        // The component mask each ghost came with, by net id and tick: what a delta's "same components as its baseline"
        // refers to. Kept apart from the received values, which go with a despawn: a snapshot from before the despawn may
        // still arrive after it, and must be read to its end, because the server counts it as received. Twice the
        // baseline window, so that a late snapshot finds its baseline too.
        private const int MaskHistoryLength = 2 * ReplicationRegistry.ReceivedHistoryLength;
        private readonly int _maskWords;
        private MaskRing[] _masks = Array.Empty<MaskRing>(); // by net id

        // By net id: 1 + the newest tick whose snapshot removed the ghost, or 0. Reliable events come late, after it.
        private int[] _gone = Array.Empty<int>();

        private struct MaskRing
        {
            public int[] Ticks; // tick + 1; 0: none
            public ulong[] Words; // _maskWords per tick
        }

        public SnapshotReader(ReplicationRegistry registry)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            if (!registry.IsSealed)
                throw new ArgumentException("registry must be sealed", nameof(registry));
            _history = registry.CreateReceivedHistory();
            _mask = new bool[registry.Count];
            _maskWords = (registry.Count + 63) >> 6;
        }

        /// <summary>The values received per ghost and component, also the source for interpolation.</summary>
        public ReplicationRegistry.ReceivedHistory History => _history;

        /// <summary>
        /// Ghost component updates that could not be decoded for lack of a baseline since the last
        /// reset. Must stay zero: the server only uses baselines this client acknowledged.
        /// </summary>
        public int MissingBaselines { get; private set; }

        /// <summary>Despawn and hide records applied (diagnostics).</summary>
        public long Despawns { get; private set; }

        /// <summary>
        /// Deltas in out-of-order snapshots (recorded, not applied) whose baseline was already
        /// forgotten: the ghost was despawned or hidden by a newer snapshot in the meantime. Normal
        /// under reordering, and harmless because the server never uses such a tick as a baseline.
        /// </summary>
        public int StaleDeltas { get; private set; }

        /// <summary>Details of the most recent missing baseline, for diagnostics.</summary>
        public uint LastMissingNetId { get; private set; }
        public int LastMissingTick { get; private set; }
        public int LastMissingBaselineTick { get; private set; }
        public bool LastMissingWasKnown { get; private set; }
        public bool LastMissingWasApply { get; private set; }

        /// <summary>
        /// A snapshot of <paramref name="tick"/> or a later one removed the ghost: what was sent about it at that tick (an
        /// event) speaks of a ghost that is no more, or of an earlier one with its id.
        /// </summary>
        public bool WasRemovedSince(uint netId, int tick) => netId < _gone.Length && _gone[netId] > tick;

        /// <summary>Forgets everything received, for a new session with a server.</summary>
        public void Reset()
        {
            for (uint netId = 0; netId < Math.Max(_masks.Length, _gone.Length); netId++)
                _registry.ForgetGhost(_history, netId);
            Array.Clear(_masks);
            Array.Clear(_gone);
        }

        public void ResetStats()
        {
            MissingBaselines = 0;
            StaleDeltas = 0;
        }

        private void NoteMissing(uint netId, int tick, int baselineTick, bool known, bool apply)
        {
            if (!apply)
            {
                StaleDeltas++;
                return;
            }
            MissingBaselines++;
            LastMissingNetId = netId;
            LastMissingTick = tick;
            LastMissingBaselineTick = baselineTick;
            LastMissingWasKnown = known;
            LastMissingWasApply = apply;
        }

        public static bool TryReadHeader(ReadOnlySpan<byte> payload, out SnapshotHeader header)
        {
            header = default;
            var reader = new BitReader(payload);
            return ReadHeader(ref reader, out header);
        }

        private static bool ReadHeader(ref BitReader reader, out SnapshotHeader header)
        {
            header = default;
            if (!reader.ReadInt32(out header.Tick) || !reader.ReadBits(16, out uint client) ||
                !reader.ReadSignedBits(8, out header.InputLead) || !reader.ReadBits(16, out uint count) ||
                !reader.ReadBits(SnapshotWriter.IdBitsBits, out uint idBits) || idBits < 1 || idBits > 32)
                return false;
            header.Client = (int)client;
            header.GhostCount = (int)count;
            header.IdBits = (int)idBits;
            return true;
        }

        /// <summary>
        /// Applies a snapshot to the world. <paramref name="apply"/> false parses and stores received
        /// values without touching entities (used while a client is not yet reconciling).
        /// </summary>
        public bool Apply(EcsWorld world, GhostMap map, ReadOnlySpan<byte> payload, out SnapshotHeader header, bool apply = true)
        {
            var reader = new BitReader(payload);
            if (!ReadHeader(ref reader, out header))
                return false;
            int componentCount = _registry.Count;

            for (int g = 0; g < header.GhostCount; g++)
            {
                if (!reader.ReadBits(header.IdBits, out uint netId) || !reader.ReadBits(2, out uint kind) || netId == 0 || netId >= map.IdLimit)
                    return false;
                if (kind == 0)
                {
                    Despawn(world, map, netId, header.Tick, apply);
                    continue;
                }
                int baselineTick = -1;
                if (kind == 2)
                {
                    // The baseline travels as its age in ticks; zero would be the snapshot itself.
                    if (!reader.ReadBits(SnapshotWriter.BaselineAgeBits, out uint age) || age == 0)
                        return false;
                    baselineTick = header.Tick - (int)age;
                }
                // Which form the values come in: the owner's (this client owns or controls the ghost) or the others'.
                if (!reader.ReadBool(out bool owner))
                    return false;
                // The component mask, or (against a baseline) one bit saying it is the baseline's: what was received for that tick.
                bool sameMask = false;
                if (kind == 2 && !reader.ReadBool(out sameMask))
                    return false;
                int entityId = -1;
                bool known = map.TryGetEntity(netId, out Entity entity);
                if (sameMask)
                {
                    // Without that mask nothing says how long this ghost's record is: the rest cannot be read.
                    if (!TryRecallMask(netId, baselineTick))
                    {
                        NoteMissing(netId, header.Tick, baselineTick, known, apply);
                        return false;
                    }
                }
                else
                {
                    for (int i = 0; i < componentCount; i++)
                    {
                        if (!reader.ReadBool(out _mask[i]))
                            return false;
                    }
                }
                RememberMask(netId, header.Tick);
                if (apply)
                {
                    if (known)
                    {
                        entityId = (int)(uint)entity.Val;
                    }
                    else
                    {
                        entityId = world.Create();
                        world.Add(entityId, new NetworkId { Value = netId });
                        map.Set(netId, world.GetById(entityId));
                    }
                }
                _registry.EnsureGhostCapacity(_history, netId);

                for (int i = 0; i < componentCount; i++)
                {
                    object store = _history.Stores[i];
                    if (!_mask[i])
                    {
                        // Absent on the server: remove here too. Events are never in snapshots and
                        // live on the client by their own one-frame rule, so they are left alone.
                        if (apply && !_registry.IsEventAt(i))
                            _registry.RemoverAt(i)(world, entityId);
                        continue;
                    }
                    bool isDelta = false;
                    bool changed = true;
                    if (kind == 2)
                    {
                        if (!reader.ReadBool(out isDelta))
                            return false;
                        if (isDelta && !reader.ReadBool(out changed))
                            return false;
                    }
                    if (isDelta && !changed)
                    {
                        // Unchanged since the baseline: nothing on the wire, the value is the baseline's.
                        if (!_registry.CarrierAt(i)(world, entityId, netId, header.Tick, baselineTick, apply, store))
                            NoteMissing(netId, header.Tick, baselineTick, known, apply);
                        continue;
                    }
                    if (!_registry.ApplierAt(i)(ref reader, world, entityId, netId, header.Tick, isDelta, baselineTick, apply, owner, map, store))
                    {
                        if (reader.Overflowed)
                            return false;
                        NoteMissing(netId, header.Tick, baselineTick, known, apply);
                    }
                }
            }
            return !reader.Overflowed;
        }

        private void RememberMask(uint netId, int tick)
        {
            if (netId >= _masks.Length)
                Array.Resize(ref _masks, Math.Max((int)netId + 1, Math.Max(256, _masks.Length * 2)));
            ref MaskRing ring = ref _masks[netId];
            ring.Ticks ??= new int[MaskHistoryLength];
            ring.Words ??= new ulong[MaskHistoryLength * _maskWords];
            int entry = tick & (MaskHistoryLength - 1);
            ring.Ticks[entry] = tick + 1;
            Span<ulong> words = ring.Words.AsSpan(entry * _maskWords, _maskWords);
            words.Clear();
            for (int i = 0; i < _mask.Length; i++)
            {
                if (_mask[i])
                    words[i >> 6] |= 1UL << (i & 63);
            }
        }

        private bool TryRecallMask(uint netId, int tick)
        {
            int entry = tick & (MaskHistoryLength - 1);
            if (netId >= _masks.Length || _masks[netId].Ticks == null || _masks[netId].Ticks[entry] != tick + 1)
                return false;
            ulong[] words = _masks[netId].Words;
            for (int i = 0; i < _mask.Length; i++)
                _mask[i] = (words[entry * _maskWords + (i >> 6)] & (1UL << (i & 63))) != 0;
            return true;
        }

        private void Despawn(EcsWorld world, GhostMap map, uint netId, int tick, bool apply)
        {
            if (netId >= _gone.Length)
                Array.Resize(ref _gone, Math.Max((int)netId + 1, Math.Max(256, _gone.Length * 2)));
            _gone[netId] = Math.Max(_gone[netId], tick + 1);
            // A despawn in a snapshot that is only recorded (it arrived out of order) changes
            // nothing: either a newer snapshot already removed the ghost, or the ghost came back
            // into view since (see SnapshotWriter.DespawnIrrelevant) and its newer values, the
            // baselines of the deltas to come, must stay.
            if (!apply)
                return;
            Despawns++;
            _registry.ForgetGhost(_history, netId);
            if (map.TryGetEntity(netId, out Entity entity))
            {
                world.Delete((int)(uint)entity.Val);
                map.Remove(netId);
            }
        }
    }
}
