using System;

namespace CodexECS
{
    /// <summary>
    /// Free lists of the 64-slot payload pages that <see cref="WorldState"/>s keep, one list per component
    /// type. A state takes a page buffer when a captured page has owners and gives it back when the page is
    /// empty at a later capture (or the state is released), so states that share a pool trade buffers
    /// instead of allocating: a ring of snapshots (CodexNetworking's StateHistory) that shares one pool
    /// allocates nothing per tick once it is warm, as long as the world does not grow. A capture whose page
    /// has the same bytes as the newest capture of that page in the same pool shares its buffer (counted
    /// references), so a ring's memory grows with what changes between ticks, not with what is captured.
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

        /// <summary>Bytes of the page buffers held by states or remembered as a page's newest capture, each counted once
        /// however many states share it (payload only).</summary>
        public long LiveBytes
        {
            get
            {
                long bytes = 0;
                foreach (PageFreeList list in _lists)
                {
                    if (list != null)
                        bytes += (long)list.Live * list.PageBytes;
                }
                return bytes;
            }
        }

        /// <summary>The pool's growth so far: page buffers made and its own lists grown. A capture allocates only when the
        /// pool grows, at a new peak of pages held, which with shared pages follows how much changes between ticks.</summary>
        public int PagesMade
        {
            get
            {
                int count = 0;
                foreach (PageFreeList list in _lists)
                    count += list?.Made ?? 0;
                return count;
            }
        }

        /// <summary>Bytes of one component's live page buffers (see <see cref="LiveBytes"/>).</summary>
        public long LiveBytesOf(int componentId)
        {
            PageFreeList list = componentId < _lists.Length ? _lists[componentId] : null;
            return list == null ? 0 : (long)list.Live * list.PageBytes;
        }

        /// <summary>Drops every free buffer (they are left to the GC) and forgets the newest captures kept for sharing.
        /// Buffers held by states are not touched.</summary>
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
        internal abstract int Live { get; }
        internal abstract int Made { get; }
        internal abstract int PageBytes { get; }
        internal abstract void Clear();
    }

    /// <summary>A captured page's 64 values, held by every state whose capture of that page had these bytes (and by its
    /// list as the newest capture of the page). Back on the free list when nothing holds it.</summary>
    internal sealed class SharedPage<T>
    {
        internal readonly T[] Data = new T[1 << Layout.PageShift];
        internal int Refs;
    }

    internal sealed class PageFreeList<T> : PageFreeList
    {
        private SharedPage<T>[] _items = new SharedPage<T>[16];
        private int _count, _live;

        /// <summary>By world page: the newest capture of it (holding a reference), which a later capture of the same bytes
        /// shares instead of copying.</summary>
        internal SharedPage<T>[] Last = Array.Empty<SharedPage<T>>();

        internal override int Count => _count;
        internal override int Live => _live;
        internal override int Made => _made;
        private int _made;
        internal override int PageBytes => StorageState<T>.Stride << Layout.PageShift;

        /// <summary>A page held once (by the caller).</summary>
        internal SharedPage<T> Rent()
        {
            SharedPage<T> page;
            if (_count == 0)
            {
                page = new SharedPage<T>();
                _made++;
            }
            else
            {
                page = _items[--_count];
                _items[_count] = null;
            }
            page.Refs = 1;
            _live++;
            return page;
        }

        internal void Release(SharedPage<T> page)
        {
            if (--page.Refs > 0)
                return;
            _live--;
            if (_count == _items.Length)
            {
                Array.Resize(ref _items, _items.Length * 2);
                _made++;
            }
            _items[_count++] = page;
        }

        /// <summary>Makes <paramref name="page"/> the newest capture of world page <paramref name="index"/>.</summary>
        internal void Remember(int index, SharedPage<T> page)
        {
            if (index >= Last.Length)
            {
                Array.Resize(ref Last, Math.Max(index + 1, Math.Max(16, Last.Length * 2)));
                _made++;
            }
            ref SharedPage<T> slot = ref Last[index];
            if (slot == page)
                return;
            page.Refs++;
            if (slot != null)
                Release(slot);
            slot = page;
        }

        internal override void Clear()
        {
            for (int i = 0; i < Last.Length; i++)
            {
                if (Last[i] != null)
                {
                    Release(Last[i]);
                    Last[i] = null;
                }
            }
            Array.Clear(_items, 0, _count);
            _count = 0;
        }
    }
}
