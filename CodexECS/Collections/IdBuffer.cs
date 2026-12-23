using System;

namespace CodexECS
{
    /// <summary>
    /// A growable list of entity ids for a system's per-tick scratch, so the field holding it stays readonly: cleared each tick,
    /// grown by doubling to the busiest tick once, so the steady state allocates nothing.
    /// </summary>
    public sealed class IdBuffer
    {
        private int[] items;

        public IdBuffer(int capacity = 64) => items = new int[Math.Max(1, capacity)];

        public int Count { get; private set; }

        public int this[int index] => items[index];

        public void Clear() => Count = 0;

        /// <summary>Sorts the ids ascending (no allocation: an int span).</summary>
        public void Sort() => items.AsSpan(0, Count).Sort();

        public void Add(int id)
        {
            if (Count == items.Length) Array.Resize(ref items, items.Length * 2);
            items[Count++] = id;
        }

        /// <summary>Swaps two entries (an insertion sort by another key).</summary>
        public void Swap(int a, int b) => (items[a], items[b]) = (items[b], items[a]);

        /// <summary>Removes the id at an index, keeping the order of the rest.</summary>
        public void RemoveAt(int index)
        {
            Array.Copy(items, index + 1, items, index, Count - index - 1);
            Count--;
        }

        /// <summary>Drops repeats from a sorted buffer (ascending, each id once).</summary>
        public void Distinct()
        {
            if (Count < 2) return;
            int write = 1;
            for (int read = 1; read < Count; read++) if (items[read] != items[write - 1]) items[write++] = items[read];
            Count = write;
        }
    }

    /// <summary>A growable list of 64-bit sort keys for a system's per-tick scratch (as <see cref="IdBuffer"/>): cleared each tick, sorted in place.</summary>
    public sealed class KeyBuffer
    {
        private long[] items;

        public KeyBuffer(int capacity = 64) => items = new long[Math.Max(1, capacity)];

        public int Count { get; private set; }

        public long this[int index] => items[index];

        public void Clear() => Count = 0;

        /// <summary>Sorts the keys ascending (no allocation: a long span).</summary>
        public void Sort() => items.AsSpan(0, Count).Sort();

        public void Add(long key)
        {
            if (Count == items.Length) Array.Resize(ref items, items.Length * 2);
            items[Count++] = key;
        }
    }
}
