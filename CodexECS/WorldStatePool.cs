using System;

namespace CodexECS
{
    /// <summary>
    /// Free lists of the 64-slot payload pages that <see cref="WorldState"/>s keep, one list per component
    /// type. A state takes a page buffer when a captured page has owners and gives it back when the page is
    /// empty at a later capture (or the state is released), so states that share a pool trade buffers
    /// instead of allocating: a ring of snapshots (CodexNetworking's StateHistory) that shares one pool
    /// allocates nothing per tick once it is warm, as long as the world does not grow.
    /// Not thread-safe: the states sharing a pool must capture and restore on one thread at a time.
    /// </summary>
    public sealed class WorldStatePool
    {
        // Indexed by component id; null until a state captures that component.
        private PageFreeList[] _lists = Array.Empty<PageFreeList>();

        /// <summary>Page buffers waiting in the free lists.</summary>
        public int FreePages
        {
            get
            {
                int count = 0;
                foreach (PageFreeList list in _lists)
                    count += list?.Count ?? 0;
                return count;
            }
        }

        /// <summary>Bytes held by the free lists' page buffers (payload only).</summary>
        public long FreeBytes
        {
            get
            {
                long bytes = 0;
                foreach (PageFreeList list in _lists)
                {
                    if (list != null)
                        bytes += (long)list.Count * list.PageBytes;
                }
                return bytes;
            }
        }

        /// <summary>Drops every free buffer (they are left to the GC). Buffers held by states are not touched.</summary>
        public void Trim()
        {
            foreach (PageFreeList list in _lists)
                list?.Clear();
        }

        internal PageFreeList<T> For<T>(int componentId)
        {
            if (componentId >= _lists.Length)
                Array.Resize(ref _lists, Math.Max(componentId + 1, Math.Max(16, _lists.Length * 2)));
            ref PageFreeList list = ref _lists[componentId];
            if (list == null)
                list = new PageFreeList<T>();
            return (PageFreeList<T>)list;
        }
    }

    internal abstract class PageFreeList
    {
        internal abstract int Count { get; }
        internal abstract int PageBytes { get; }
        internal abstract void Clear();
    }

    internal sealed class PageFreeList<T> : PageFreeList
    {
        private T[][] _items = new T[16][];
        private int _count;

        internal override int Count => _count;
        internal override int PageBytes => StorageState<T>.Stride << Layout.PageShift;

        internal T[] Rent()
        {
            if (_count == 0)
                return new T[1 << Layout.PageShift];
            T[] page = _items[--_count];
            _items[_count] = null;
            return page;
        }

        internal void Return(T[] page)
        {
            if (_count == _items.Length)
                Array.Resize(ref _items, _items.Length * 2);
            _items[_count++] = page;
        }

        internal override void Clear()
        {
            Array.Clear(_items, 0, _count);
            _count = 0;
        }
    }
}
