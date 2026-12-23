using System.Collections.Generic;

namespace CodexECS
{
    // A test of the declarations without threads: what may overlap runs in another order that the declarations allow.
    public sealed partial class EcsPipeline<TGroup>
    {
        private uint _shuffle, _random;
        private int _shuffledTicks;
        // Entries whose turn has come and that have not run yet, in list order, and which of them have to run now.
        private readonly List<StageEntry> _held = new();
        private readonly List<bool> _due = new();

        /// <summary>
        /// Not 0: what runs inline because there are no threads (world.Jobs is null) or because it is Sequential runs as
        /// late as its declarations allow, in a random order that respects them, and a detached group's batches in a random
        /// order. All on the calling thread, and the same for the same seed and number of ticks since it was set. Complete
        /// declarations give the same world as with 0; a missing one gives another, every time. For tests.
        /// </summary>
        public uint ShuffleSeed
        {
            get => _shuffle;
            set
            {
                _shuffle = value;
                _shuffledTicks = 0;
            }
        }

        private void StartShuffle()
        {
            if (_shuffle == 0)
                return;
            _random = _shuffle * 0x9E3779B9u ^ (uint)++_shuffledTicks * 0x85EBCA6Bu;
            if (_random == 0) _random = 1;
        }

        // Runs the held entries that conflict with the access, after the earlier held ones those conflict with; all with null.
        private void RunHeld(ComponentAccess access)
        {
            if (_held.Count == 0)
                return;
            _due.Clear();
            for (int i = 0; i < _held.Count; i++)
                _due.Add(access == null || _held[i].Access.ConflictsWith(access));
            for (int i = _held.Count - 1; i > 0; i--)
                for (int k = 0; _due[i] && k < i; k++)
                    if (!_due[k] && _held[k].Access.ConflictsWith(_held[i].Access))
                        _due[k] = true;
            while (true)
            {
                int ready = 0, chosen = -1;
                for (int i = 0; i < _held.Count; i++)
                    if (_due[i] && !Waits(i) && StageEntry.Next(ref _random) % (uint)++ready == 0)
                        chosen = i;
                if (chosen < 0)
                    return;
                var entry = _held[chosen];
                _held.RemoveAt(chosen);
                _due.RemoveAt(chosen);
                entry.RunInline(ref _random);
            }
        }

        private bool Waits(int held)
        {
            for (int i = 0; i < held; i++)
                if (_held[i].Access.ConflictsWith(_held[held].Access))
                    return true;
            return false;
        }
    }
}
