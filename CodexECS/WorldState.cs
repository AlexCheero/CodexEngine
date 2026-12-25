using System;

namespace CodexECS
{
    /// <summary>
    /// A copy of an <see cref="EcsWorld"/>'s slot bookkeeping and of a chosen set of component
    /// storages, written by <see cref="EcsWorld.CaptureState"/> and read back by
    /// <see cref="EcsWorld.RestoreState"/>. Only storages of unmanaged components can be captured:
    /// payloads are copied as plain values.
    ///
    /// Payload is sparse: each captured component keeps one 64-slot buffer per page that had owners at
    /// capture time and none for empty pages. Page buffers come from, and go back to, the state's
    /// <see cref="WorldStatePool"/>; states sharing a pool (a snapshot ring) trade them, so capturing
    /// allocates nothing once warm. Bookkeeping arrays grow on capture and never shrink.
    ///
    /// The read-only views let callers hash, compare and serialize a state without touching the
    /// world. Payload entries of slots whose membership bit is clear are stale and must be ignored.
    /// </summary>
    public sealed partial class WorldState
    {
        /// <summary>A state with a pool of its own.</summary>
        public WorldState() : this(new WorldStatePool()) { }

        /// <summary>A state taking its page buffers from <paramref name="pool"/>, shared with other states.</summary>
        public WorldState(WorldStatePool pool)
        {
            Pool = pool ?? throw new ArgumentNullException(nameof(pool));
        }

        /// <summary>Where this state's payload page buffers come from and go back to.</summary>
        public WorldStatePool Pool { get; }

        internal struct PageRecord
        {
            public ulong Reserved;
            public int Group;
            public int Next;
            public int Previous;
        }

        internal ulong[] AliveWordsArray = Array.Empty<ulong>();
        internal int AliveCount;
        internal uint[] VersionsArray = Array.Empty<uint>();
        internal PageRecord[] Pages = Array.Empty<PageRecord>();
        internal ulong[][] PageTypes = Array.Empty<ulong[]>();
        internal int[] PageTypesLength = Array.Empty<int>();
        internal int[] GroupHeads = Array.Empty<int>();
        internal int GroupHeadCount;
        internal int EmptyPages;
        internal int Live;
        internal int PagesUsed;
        internal int[] ComponentIdArray = Array.Empty<int>();
        internal StorageState[] StorageStates = Array.Empty<StorageState>();
        internal int ComponentCount;
        internal bool Captured;
        // A scoped capture (EcsWorld.CaptureState with a scope): the scope component's membership words at capture time,
        // and only the entities set in them hold captured components.
        internal ulong[] ScopeWordsArray = Array.Empty<ulong>();
        internal int ScopeId = -1;

        public bool IsCaptured => Captured;

        /// <summary>The scope component of a scoped capture (only entities owning it were captured), or -1.</summary>
        public int Scope => ScopeId;

        /// <summary>Pages the captured world had handed out; slots are PageCount × 64.</summary>
        public int PageCount => PagesUsed;

        public int SlotCount => PagesUsed << Layout.PageShift;

        public int EntitiesCount => Live;

        /// <summary>Component ids in the order they were passed to CaptureState.</summary>
        public ReadOnlySpan<int> ComponentIds => new ReadOnlySpan<int>(ComponentIdArray, 0, ComponentCount);

        /// <summary>One word per page; bit i set means slot (page × 64 + i) is alive.</summary>
        public ReadOnlySpan<ulong> AliveWords => new ReadOnlySpan<ulong>(AliveWordsArray, 0, PagesUsed);

        /// <summary>Version of every slot below SlotCount, alive or not.</summary>
        public ReadOnlySpan<uint> Versions => new ReadOnlySpan<uint>(VersionsArray, 0, SlotCount);

        // By component id: where it stood when last looked for. A hint only, checked at each use, so it needs no care when the
        // component set changes or readers on other threads write it.
        private int[] _places = Array.Empty<int>();

        public int IndexOf(int componentId)
        {
            int[] places = _places;
            if ((uint)componentId < (uint)places.Length)
            {
                int at = places[componentId];
                if ((uint)at < (uint)ComponentCount && ComponentIdArray[at] == componentId)
                    return at;
            }
            return Find(componentId);
        }

        private int Find(int componentId)
        {
            for (int i = 0; i < ComponentCount; i++)
            {
                if (ComponentIdArray[i] == componentId)
                {
                    int[] places = _places;
                    if (componentId >= places.Length)
                    {
                        Array.Resize(ref places, componentId + 16);
                        _places = places;
                    }
                    places[componentId] = i;
                    return i;
                }
            }
            return -1;
        }

        /// <summary>Membership words of a captured component, one per page.</summary>
        public ReadOnlySpan<ulong> MembershipWords(int componentId)
        {
            return new ReadOnlySpan<ulong>(StateFor(componentId).Words, 0, PagesUsed);
        }

        /// <summary>Number of slots owning the component at capture time.</summary>
        public int ComponentCountOf(int componentId) => StateFor(componentId).Count;

        /// <summary>
        /// The 64 payload values of one page of a captured data component. Entries whose membership
        /// bit is clear are stale; a page without owners reads as 64 default values. Throws when T is
        /// not the component's type or the component is a tag.
        /// </summary>
        public ReadOnlySpan<T> Payload<T>(int componentId, int page)
        {
            if (!(StateFor(componentId) is StorageState<T> typed))
                throw new EcsException($"component {componentId} is not a data component of type {typeof(T).Name}");
            T[] buffer = (uint)page < (uint)PagesUsed ? typed.Buffers[page]?.Data : null;
            return new ReadOnlySpan<T>(buffer ?? StorageState<T>.EmptyPage);
        }

        /// <summary>Payload page buffers this state holds (pages with owners, summed over its components).</summary>
        public int PayloadPages
        {
            get
            {
                int count = 0;
                for (int i = 0; i < ComponentCount; i++)
                    count += StorageStates[i].HeldPages;
                return count;
            }
        }

        /// <summary>Bytes of the payload page buffers this state holds.</summary>
        public long PayloadBytes
        {
            get
            {
                long bytes = 0;
                for (int i = 0; i < ComponentCount; i++)
                    bytes += (long)StorageStates[i].HeldPages * (StorageStates[i].ElementSize << Layout.PageShift);
                return bytes;
            }
        }

        /// <summary>
        /// Gives every payload page buffer back to the pool and marks the state as not captured. The
        /// bookkeeping arrays are kept for the next capture.
        /// </summary>
        public void Release()
        {
            Captured = false;
            for (int i = 0; i < ComponentCount; i++)
                StorageStates[i].ReleasePages(0);
        }

        private StorageState StateFor(int componentId)
        {
            int index = IndexOf(componentId);
            if (index < 0)
                throw new EcsException($"component {componentId} is not part of this state");
            return StorageStates[index];
        }

        // Sizes every buffer for a capture of `pages` pages and the given component set.
        internal void Begin(int pages, ReadOnlySpan<int> componentIds, EcsWorld world)
        {
            Captured = false;
            PagesUsed = pages;
            StateArrays.EnsureLength(ref AliveWordsArray, pages);
            StateArrays.EnsureLength(ref VersionsArray, pages << Layout.PageShift);
            StateArrays.EnsureLength(ref Pages, pages);
            StateArrays.EnsureLength(ref PageTypes, pages);
            StateArrays.EnsureLength(ref PageTypesLength, pages);

            bool sameSet = componentIds.Length == ComponentCount;
            for (int i = 0; sameSet && i < componentIds.Length; i++)
                sameSet = componentIds[i] == ComponentIdArray[i];
            if (!sameSet)
            {
                for (int i = 0; i < ComponentCount; i++)
                    StorageStates[i].ReleasePages(0);
                ComponentCount = componentIds.Length;
                StateArrays.EnsureLength(ref ComponentIdArray, ComponentCount);
                StorageStates = new StorageState[ComponentCount];
                for (int i = 0; i < ComponentCount; i++)
                {
                    ComponentIdArray[i] = componentIds[i];
                    StorageStates[i] = world.GetStorage(componentIds[i]).CreateState(Pool, componentIds[i]);
                }
            }
            for (int i = 0; i < ComponentCount; i++)
            {
                StorageStates[i].EnsurePages(pages);
                StorageStates[i].ReleasePages(pages);
            }
        }
    }

    internal static class StateArrays
    {
        internal static void EnsureLength<T>(ref T[] array, int length)
        {
            if (array.Length < length)
                Array.Resize(ref array, Math.Max(length, array.Length * 2));
        }
    }

    /// <summary>Captured membership of one storage; data components add a payload (see the generic subclass).</summary>
    internal class StorageState
    {
        internal ulong[] Words = Array.Empty<ulong>();
        internal int Count;

        internal virtual void EnsurePages(int pages) => StateArrays.EnsureLength(ref Words, pages);

        /// <summary>Gives back the page buffers of pages at or beyond <paramref name="from"/>.</summary>
        internal virtual void ReleasePages(int from) { }

        /// <summary>Gives back one page's buffer, if it holds one.</summary>
        internal virtual void ReleasePage(int page) { }

        /// <summary>Page buffers held.</summary>
        internal virtual int HeldPages => 0;

        /// <summary>Bytes per payload element; 0 for tags.</summary>
        internal virtual int ElementSize => 0;

        /// <summary>Raw bytes of one page of payload (64 elements). Empty for tags. The page must hold a buffer.</summary>
        internal virtual void CopyPageOut(int page, Span<byte> destination) { }

        /// <summary>Fills one page of payload from raw bytes, taking a buffer for it.</summary>
        internal virtual void CopyPageIn(int page, ReadOnlySpan<byte> source) { }
    }

    internal sealed class StorageState<T> : StorageState
    {
        internal static readonly int Stride = ComputeStride();

        /// <summary>What a page without a buffer reads as.</summary>
        internal static readonly T[] EmptyPage = new T[1 << Layout.PageShift];

        private readonly PageFreeList<T> _free;
        private int _held;

        /// <summary>One 64-slot buffer per captured page with owners, perhaps shared with other states of the pool (read
        /// only); null for pages without.</summary>
        internal SharedPage<T>[] Buffers = Array.Empty<SharedPage<T>>();

        internal StorageState(PageFreeList<T> free)
        {
            _free = free;
        }

        internal override void EnsurePages(int pages)
        {
            base.EnsurePages(pages);
            StateArrays.EnsureLength(ref Buffers, pages);
        }

        internal override int HeldPages => _held;

        /// <summary>A buffer of the page's own to write (none shared), taken from the pool. Contents are stale until written.</summary>
        internal T[] Own(int page)
        {
            ReleasePage(page);
            SharedPage<T> own = _free.Rent();
            Buffers[page] = own;
            _held++;
            return own.Data;
        }

        /// <summary>
        /// Captures 64 values of world page <paramref name="page"/> from <paramref name="segment"/> at
        /// <paramref name="offset"/>: when they are the bytes of the pool's newest capture of that page, that buffer is
        /// shared; else a buffer of its own is filled and becomes the newest.
        /// </summary>
        internal void Capture(int page, T[] segment, int offset)
        {
            int bytes = Stride << Layout.PageShift;
            ref SharedPage<T> slot = ref Buffers[page];
            SharedPage<T> last = page < _free.Last.Length ? _free.Last[page] : null;
            if (last != null && BytesOf(last.Data, bytes).SequenceEqual(BytesOf(segment, offset, bytes)))
            {
                if (slot == last)
                    return;
                last.Refs++;
                if (slot != null)
                    _free.Release(slot);
                else
                    _held++;
                slot = last;
                return;
            }
            if (slot != null)
                _free.Release(slot);
            else
                _held++;
            slot = _free.Rent();
            Array.Copy(segment, offset, slot.Data, 0, 1 << Layout.PageShift);
            _free.Remember(page, slot);
        }

        internal override void ReleasePage(int page)
        {
            ref SharedPage<T> buffer = ref Buffers[page];
            if (buffer != null)
            {
                _free.Release(buffer);
                buffer = null;
                _held--;
            }
        }

        internal override void ReleasePages(int from)
        {
            for (int p = from; p < Buffers.Length && _held > 0; p++)
                ReleasePage(p);
        }

        internal override int ElementSize => Stride;

        internal override void CopyPageOut(int page, Span<byte> destination)
        {
            int bytes = Stride << Layout.PageShift;
            BytesOf(Buffers[page].Data, bytes).CopyTo(destination.Slice(0, bytes));
        }

        internal override void CopyPageIn(int page, ReadOnlySpan<byte> source)
        {
            int bytes = Stride << Layout.PageShift;
            source.Slice(0, bytes).CopyTo(BytesOf(Own(page), bytes));
        }

        // The raw bytes of a page buffer (T is a plain value type: captured components are unmanaged).
        private static Span<byte> BytesOf(T[] buffer, int bytes) =>
            System.Runtime.InteropServices.MemoryMarshal.CreateSpan(
                ref System.Runtime.CompilerServices.Unsafe.As<T, byte>(
                    ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(buffer)), bytes);

        private static Span<byte> BytesOf(T[] buffer, int offset, int bytes) =>
            System.Runtime.InteropServices.MemoryMarshal.CreateSpan(
                ref System.Runtime.CompilerServices.Unsafe.As<T, byte>(ref buffer[offset]), bytes);

        // Managed stride of T without a generic constraint: the distance between two pinned elements.
        private static int ComputeStride()
        {
            var probe = new T[2];
            var handle = default(System.Runtime.InteropServices.GCHandle);
            try
            {
                handle = System.Runtime.InteropServices.GCHandle.Alloc(probe, System.Runtime.InteropServices.GCHandleType.Pinned);
                IntPtr first = System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(probe, 0);
                IntPtr second = System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(probe, 1);
                return (int)((long)second - (long)first);
            }
            catch (ArgumentException)
            {
                return 0; // holds references: cannot be pinned, and cannot be captured either
            }
            finally
            {
                if (handle.IsAllocated)
                    handle.Free();
            }
        }
    }
}
