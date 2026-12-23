using System;
using System.Runtime.CompilerServices;
#if ENABLE_IL2CPP
using Unity.IL2CPP.CompilerServices;
#endif

namespace CodexECS
{
    /// <summary>
    /// One page of a filter: 64 entity slots and the bits of those that match. A pool gives the page's components as a span
    /// of 64 with <see cref="ChunkPages.Page{T}"/>: slot i of the page is index i of every pool's span, so the spans of
    /// different components line up. Slots whose bit is clear belong to other entities (or to none): reading them is safe,
    /// writing them is not, except on a <see cref="Full"/> page.
    /// </summary>
    public readonly struct FilterChunk
    {
        public readonly int Page;
        /// <summary>Bit i set: the entity in slot <see cref="Base"/> + i matches the filter.</summary>
        public readonly ulong Mask;

        internal FilterChunk(int page, ulong mask)
        {
            Page = page;
            Mask = mask;
        }

        /// <summary>The entity id (slot) of the page's first slot.</summary>
        public int Base => Page << Layout.PageShift;
        /// <summary>Every slot of the page matches: spans may be written whole.</summary>
        public bool Full => Mask == ulong.MaxValue;
        public int Count => Bits.PopCount(Mask);
    }

    public static class ChunkPages
    {
        /// <summary>The 64 components of the chunk's page (every include of the filter has its page allocated).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Span<T> Page<T>(this ComponentsPool<T> pool, in FilterChunk chunk)
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Write(pool.World, pool.TypeId, chunk.Base);
#endif
            int page = chunk.Page;
            T[] segment = pool.Segments[page >> (Layout.SegmentShift - Layout.PageShift)];
            return new Span<T>(segment, (page << Layout.PageShift) & Layout.SegmentMask, 1 << Layout.PageShift);
        }

        /// <summary>The same 64 components to read only.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ReadOnlySpan<T> Page<T>(this ComponentsReader<T> reader, in FilterChunk chunk)
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Read(reader.Pool.World, reader.Pool.TypeId, chunk.Base);
#endif
            int page = chunk.Page;
            T[] segment = reader.Pool.Segments[page >> (Layout.SegmentShift - Layout.PageShift)];
            return new ReadOnlySpan<T>(segment, (page << Layout.PageShift) & Layout.SegmentMask, 1 << Layout.PageShift);
        }
    }

    // Page-at-a-time loops: foreach (var c in filter.Chunks()) { var a = pool.Page(c); for (ulong m = c.Mask; ...) }
    // or in a batch system: foreach (var c in batch.Chunks()). Pages with no match are skipped through the chunk summaries.
    public sealed partial class EcsFilter
    {
        /// <summary>The filter's pages with at least one match, in slot order. Locks the world for the loop, as Rows does.</summary>
        public ChunkRange Chunks() => new ChunkRange(this, 0, World.PageCount, true);

        /// <summary>The filter's non-empty pages in [firstPage, endPage).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ulong ChunkPages(int chunk)
        {
            var includes = Includes;
            ulong pages = includes[0].NonEmpty[chunk];
            for (int i = 1; i < includes.Length; i++)
                pages &= includes[i].NonEmpty[chunk];
            return pages;
        }

        public readonly struct ChunkRange
        {
            private readonly EcsFilter _filter;
            private readonly int _first, _end;
            private readonly bool _locks;

            internal ChunkRange(EcsFilter filter, int firstPage, int endPage, bool locks)
            {
                _filter = filter;
                _first = firstPage;
                _end = endPage;
                _locks = locks;
            }

            public ChunkEnumerator GetEnumerator() => new ChunkEnumerator(_filter, _first, _end, _locks);
        }

#if ENABLE_IL2CPP
        [Il2CppSetOption(Option.NullChecks, false)]
        [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
#endif
        public ref struct ChunkEnumerator
        {
            private readonly EcsFilter _filter;
            private readonly int _first, _end, _lastChunk;
            private int _chunk;
            private ulong _pages;
            private bool _locked;

            internal ChunkEnumerator(EcsFilter filter, int firstPage, int endPage, bool locks)
            {
                _filter = filter;
                endPage = Math.Min(endPage, filter.World.PageCount);
                _first = firstPage;
                _end = endPage;
                _chunk = (firstPage >> 6) - 1;
                _lastChunk = endPage > firstPage ? (endPage - 1) >> 6 : -1;
                _pages = 0;
                Current = default;
                _locked = locks;
                if (locks)
                    filter.World.Lock();
            }

            public FilterChunk Current { get; private set; }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext()
            {
                while (true)
                {
                    while (_pages == 0)
                    {
                        if (++_chunk > _lastChunk)
                            return false;
                        _pages = _filter.ChunkPages(_chunk) & Range(_chunk);
                    }
                    int page = (_chunk << 6) | Bits.TrailingZeros(_pages);
                    _pages &= _pages - 1;
                    ulong word = _filter.PageWord(page);
                    if (word != 0)
                    {
                        Current = new FilterChunk(page, word);
                        return true;
                    }
                }
            }

            // The pages of chunk c inside [_first, _end).
            private ulong Range(int c)
            {
                int from = _first - (c << 6), to = _end - (c << 6);
                ulong mask = from <= 0 ? ulong.MaxValue : ~0UL << from;
                if (to < 64)
                    mask &= (1UL << to) - 1;
                return mask;
            }

            public void Dispose()
            {
                if (!_locked)
                    return;
                _locked = false;
                _filter.World.Unlock();
            }
        }
    }
}
