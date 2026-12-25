using System;
using CodexECS;
using CodexNetworking.Serialization;

namespace CodexNetworking.Sync.StateSync
{
    /// <summary>Says whether a released network id may be handed out again: no client still holds the ghost it named
    /// or has any of it on the way (<see cref="StateSyncServer{TInput}"/> answers for its connected clients).</summary>
    public interface IGhostIdGate
    {
        bool CanReuse(uint netId);
    }

    /// <summary>
    /// Server-side allocation of network ids and lookup from id to entity. Ids are dense, so the
    /// lookup is an array that grows only when a new maximum is reached. Released ids wait in a
    /// queue, oldest first, and are handed out again once <see cref="Gate"/> allows it, so every
    /// table indexed by id (here, in the snapshot writer, on each client) stays as large as the
    /// ghosts alive at once plus the ones still being forgotten; without a gate ids are never reused.
    /// Also serves as the server's <see cref="INetEntityMap"/>.
    /// </summary>
    public sealed class GhostTable : INetEntityMap
    {
        private readonly EcsWorld _world;
        private Entity[] _entities = new Entity[256];
        private uint _next = 1;
        private uint[] _free = new uint[256];
        private int _freeHead, _freeCount;

        public GhostTable(EcsWorld world) => _world = world ?? throw new ArgumentNullException(nameof(world));

        /// <summary>Decides when a released id comes back; null: never.</summary>
        public IGhostIdGate Gate;

        /// <summary>Ids stay under this, as clients refuse the rest (<see cref="GhostMap.IdLimit"/>).</summary>
        public uint IdLimit = NetworkId.DefaultLimit;

        /// <summary>Highest id handed out so far.</summary>
        public uint LastId => _next - 1;

        /// <summary>Released ids not handed out again yet.</summary>
        public int Waiting => _freeCount;

        /// <summary>Ids handed out again so far (diagnostics).</summary>
        public long Reused { get; private set; }

        /// <summary>Makes the entity a ghost: adds <see cref="NetworkId"/> and records the mapping.</summary>
        public uint Register(int entityId)
        {
            uint id;
            if (_freeCount > 0 && Gate != null && Gate.CanReuse(_free[_freeHead]))
            {
                id = _free[_freeHead];
                _freeHead = (_freeHead + 1) % _free.Length;
                _freeCount--;
                Reused++;
            }
            else if (_next >= IdLimit)
                throw new InvalidOperationException($"all {IdLimit - 1} network ids are used: set Gate so that released ones come back, or raise IdLimit here and on the clients");
            else
                id = _next++;
            if (id >= _entities.Length)
                Array.Resize(ref _entities, Math.Max((int)id + 1, _entities.Length * 2));
            _entities[id] = _world.GetById(entityId);
            _world.Add(entityId, new NetworkId { Value = id });
            return id;
        }

        /// <summary>Forgets a ghost; call when its entity is deleted or stops being a ghost. The id waits to be reused.</summary>
        public void Release(uint id)
        {
            if (id == 0 || id >= _entities.Length || _entities[id].Val == 0)
                return;
            _entities[id] = default;
            if (_freeCount == _free.Length)
            {
                var grown = new uint[_free.Length * 2];
                for (int i = 0; i < _freeCount; i++)
                    grown[i] = _free[(_freeHead + i) % _free.Length];
                _free = grown;
                _freeHead = 0;
            }
            _free[(_freeHead + _freeCount) % _free.Length] = id;
            _freeCount++;
        }

        /// <summary>Releases the ids of ghosts whose entities were deleted since (a pass over the ids in use). Returns how many.</summary>
        public int ReleaseDead()
        {
            int released = 0;
            for (uint id = 1; id < _next; id++)
            {
                Entity entity = _entities[id];
                if (entity.Val != 0 && !_world.IsEntityValid(entity))
                {
                    Release(id);
                    released++;
                }
            }
            return released;
        }

        public bool TryGetEntity(uint id, out Entity entity)
        {
            if (id == 0 || id >= _entities.Length)
            {
                entity = default;
                return false;
            }
            entity = _entities[id];
            return entity.Val != 0 && _world.IsEntityValid(entity);
        }

        public bool TryToNet(Entity entity, out uint netId)
        {
            netId = 0;
            if (!_world.IsEntityValid(entity))
                return false;
            int slot = (int)(uint)entity.Val;
            if (!_world.Have<NetworkId>(slot))
                return false;
            netId = _world.Get<NetworkId>(slot).Value;
            return netId != 0;
        }

        public bool TryToLocal(uint netId, out Entity entity) => TryGetEntity(netId, out entity);
    }

    /// <summary>
    /// Client-side mapping from network id to the local ghost entity. Filled by the snapshot reader.
    /// </summary>
    public sealed class GhostMap : INetEntityMap
    {
        private readonly EcsWorld _world;
        private Entity[] _entities = new Entity[256];
        private int _count;
        private uint _maxId;

        public GhostMap(EcsWorld world) => _world = world ?? throw new ArgumentNullException(nameof(world));

        /// <summary>Ids from here up are refused: no server hands them out (<see cref="GhostTable.IdLimit"/>), and tables on this
        /// side are indexed by them.</summary>
        public uint IdLimit = NetworkId.DefaultLimit;

        /// <summary>Ghosts currently mapped.</summary>
        public int Count => _count;

        public int Capacity => _entities.Length;

        /// <summary>Highest id ever mapped; iterate 1..MaxId with <see cref="TryGetEntity"/>.</summary>
        public uint MaxId => _maxId;

        public bool TryGetEntity(uint netId, out Entity entity)
        {
            if (netId == 0 || netId >= _entities.Length)
            {
                entity = default;
                return false;
            }
            entity = _entities[netId];
            if (entity.Val == 0)
                return false;
            if (_world.IsEntityValid(entity))
                return true;
            // The game deleted the local entity behind our back: drop the mapping.
            _entities[netId] = default;
            _count--;
            Lost++;
            entity = default;
            return false;
        }

        public void Set(uint netId, Entity entity)
        {
            if (netId >= IdLimit)
                throw new ArgumentOutOfRangeException(nameof(netId));
            if (netId >= _entities.Length)
                Array.Resize(ref _entities, Math.Max((int)netId + 1, _entities.Length * 2));
            if (_entities[netId].Val == 0)
                _count++;
            _entities[netId] = entity;
            if (netId > _maxId)
                _maxId = netId;
        }

        public void Remove(uint netId)
        {
            if (netId < _entities.Length && _entities[netId].Val != 0)
            {
                _entities[netId] = default;
                _count--;
            }
        }

        public bool TryToNet(Entity entity, out uint netId)
        {
            netId = 0;
            if (!_world.IsEntityValid(entity))
                return false;
            int slot = (int)(uint)entity.Val;
            if (!_world.Have<NetworkId>(slot))
                return false;
            netId = _world.Get<NetworkId>(slot).Value;
            return netId != 0;
        }

        /// <summary>
        /// An entity field naming a ghost this client has not received yet (it comes later in the same
        /// snapshot, or in a later one) is mapped to an empty ghost made on the spot, holding only its
        /// <see cref="NetworkId"/>, which the ghost's own snapshot fills in. Without it such a field
        /// reads as null, and a delta carries the null forward until the field changes on the server.
        /// A shell for a ghost that never becomes relevant stays empty (no despawn reaches a ghost the
        /// client was never sent).
        /// </summary>
        public bool ShellsForReferences;

        /// <summary>Mappings dropped because the local entity was deleted by something else (a rollback, the game) (diagnostics).</summary>
        public long Lost { get; private set; }

        /// <summary>Shells made by <see cref="ShellsForReferences"/> so far (diagnostics).</summary>
        public long ShellsMade { get; private set; }

        public bool TryToLocal(uint netId, out Entity entity)
        {
            if (TryGetEntity(netId, out entity))
                return true;
            if (!ShellsForReferences || netId == 0 || netId >= IdLimit)
                return false;
            int id = _world.Create();
            _world.Add(id, new NetworkId { Value = netId });
            entity = _world.GetById(id);
            Set(netId, entity);
            ShellsMade++;
            return true;
        }
    }
}
