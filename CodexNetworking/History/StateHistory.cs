using System;
using CodexECS;

namespace CodexNetworking.History
{
    /// <summary>
    /// Ring of world snapshots keyed by tick. Saving tick T overwrites the slot of tick T - Capacity,
    /// so the newest Capacity ticks are restorable. Restoring to a tick invalidates every newer entry,
    /// since the resimulation that follows will rewrite them.
    ///
    /// Snapshots are sparse (<see cref="WorldState"/>): one 64-slot buffer per page with owners per
    /// component. Every snapshot of the ring takes its page buffers from one <see cref="WorldStatePool"/>,
    /// so a warm ring allocates nothing per tick while the world does not grow.
    ///
    /// Capacity 0 turns the history off: nothing is kept, <see cref="Save"/> does nothing and every
    /// lookup fails (<see cref="SimulationLoop.Rollback"/> returns false; hashing the current tick reads
    /// the live world, <see cref="WorldHash.Compute(EcsWorld, SimulationRegistry)"/>).
    /// </summary>
    public sealed class StateHistory
    {
        private readonly SimulationRegistry _registry;
        private readonly WorldState[] _states;
        private readonly int[] _ticks;
        private readonly bool[] _used;
        private readonly int _mask;
        private int _newestTick;
        private bool _any;

        /// <param name="capacity">A power of two, or 0 for no history.</param>
        public StateHistory(int capacity, SimulationRegistry registry) : this(capacity, registry, new WorldStatePool()) { }

        /// <summary>A history whose snapshots take their page buffers from <paramref name="pool"/> (shareable with other histories on the same thread).</summary>
        /// <param name="capacity">A power of two, or 0 for no history.</param>
        public StateHistory(int capacity, SimulationRegistry registry, WorldStatePool pool)
        {
            if (capacity < 0 || (capacity & (capacity - 1)) != 0)
                throw new ArgumentException("capacity must be a power of two or 0", nameof(capacity));
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            if (!registry.IsSealed)
                throw new ArgumentException("registry must be sealed", nameof(registry));
            Pool = pool ?? throw new ArgumentNullException(nameof(pool));
            _states = new WorldState[capacity];
            _ticks = new int[capacity];
            _used = new bool[capacity];
            _mask = capacity - 1;
            for (int i = 0; i < capacity; i++)
                _states[i] = new WorldState(pool);
        }

        public int Capacity => _states.Length;

        /// <summary>False with capacity 0: nothing is saved.</summary>
        public bool IsEnabled => _states.Length > 0;

        /// <summary>The page buffer pool the snapshots share.</summary>
        public WorldStatePool Pool { get; }

        /// <summary>Payload bytes the ring's snapshots hold (not counting the pool's free buffers).</summary>
        public long PayloadBytes
        {
            get
            {
                long bytes = 0;
                for (int i = 0; i < _states.Length; i++)
                    bytes += _states[i].PayloadBytes;
                return bytes;
            }
        }

        public SimulationRegistry Registry => _registry;

        public bool IsEmpty => !_any;

        /// <summary>Newest saved tick; meaningless while empty.</summary>
        public int NewestTick => _newestTick;

        /// <summary>Oldest tick that is still restorable; meaningless while empty.</summary>
        public int OldestTick
        {
            get
            {
                int oldest = _newestTick;
                for (int t = _newestTick - 1; t > _newestTick - _states.Length; t--)
                {
                    int slot = t & _mask;
                    if (!_used[slot] || _ticks[slot] != t)
                        break;
                    oldest = t;
                }
                return oldest;
            }
        }

        /// <summary>Captures the world as the state of <paramref name="tick"/>. Does nothing with capacity 0.</summary>
        public void Save(EcsWorld world, int tick)
        {
            if (_states.Length == 0)
                return;
            int slot = tick & _mask;
            world.CaptureState(_states[slot], _registry.ComponentIds, Scope);
            _ticks[slot] = tick;
            _used[slot] = true;
            if (!_any || tick > _newestTick)
                _newestTick = tick;
            _any = true;
        }

        public bool Contains(int tick)
        {
            if (_states.Length == 0)
                return false;
            int slot = tick & _mask;
            return _used[slot] && _ticks[slot] == tick;
        }

        public bool TryGet(int tick, out WorldState state)
        {
            if (_states.Length == 0)
            {
                state = null;
                return false;
            }
            int slot = tick & _mask;
            if (_used[slot] && _ticks[slot] == tick)
            {
                state = _states[slot];
                return true;
            }
            state = null;
            return false;
        }

        /// <summary>Restores the world to <paramref name="tick"/> and forgets every newer snapshot.</summary>
        /// <summary>
        /// Restores with <see cref="EcsWorld.RestoreValues"/> (the components' values on entities alive then and now)
        /// instead of <see cref="EcsWorld.RestoreState"/> (the whole entity set): a state-sync client's history, whose
        /// entities come and go with snapshots, not with what it predicts.
        /// </summary>
        public bool ValuesOnly;

        /// <summary>
        /// A component id: the snapshots hold the registry's components of the entities owning it only
        /// (<see cref="EcsWorld.CaptureState(WorldState, ReadOnlySpan{int}, int)"/>), and a restore puts back those
        /// entities' values only (needs <see cref="ValuesOnly"/>). -1 (the default): every entity. A predicting
        /// client scopes its history to what it predicts, so a rollback neither costs a capture of every ghost nor puts
        /// back older values on ghosts a snapshot did not mention. Set before the first save.
        /// </summary>
        public int Scope = -1;

        public bool TryRestore(EcsWorld world, int tick)
        {
            if (!TryGet(tick, out WorldState state))
                return false;
            if (ValuesOnly || state.Scope >= 0)
                world.RestoreValues(state);
            else
                world.RestoreState(state);
            for (int t = tick + 1; t <= _newestTick; t++)
            {
                int slot = t & _mask;
                if (_ticks[slot] == t)
                    _used[slot] = false;
            }
            _newestTick = tick;
            return true;
        }

        /// <summary>Forgets every snapshot. Their page buffers stay with them for the next saves (see <see cref="Release"/>).</summary>
        public void Clear()
        {
            Array.Clear(_used, 0, _used.Length);
            _any = false;
            _newestTick = 0;
        }

        /// <summary>Forgets every snapshot and gives their page buffers back to the pool.</summary>
        public void Release()
        {
            Clear();
            for (int i = 0; i < _states.Length; i++)
                _states[i].Release();
        }
    }
}
