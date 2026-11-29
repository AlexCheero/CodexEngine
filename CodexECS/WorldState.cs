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

        public bool IsCaptured => Captured;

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

        public int IndexOf(int componentId)
        {
            for (int i = 0; i < ComponentCount; i++)
            {
                if (ComponentIdArray[i] == componentId)
                    return i;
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
            T[] buffer = (uint)page < (uint)PagesUsed ? typed.Buffers[page] : null;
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

        /// <summary>One 64-slot buffer per captured page with owners; null for pages without.</summary>
        internal T[][] Buffers = Array.Empty<T[]>();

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

        /// <summary>The page's buffer, taken from the pool when it has none. Contents are stale until written.</summary>
        internal T[] Acquire(int page)
        {
            ref T[] buffer = ref Buffers[page];
            if (buffer == null)
            {
                buffer = _free.Rent();
                _held++;
            }
            return buffer;
        }

        internal override void ReleasePage(int page)
        {
            ref T[] buffer = ref Buffers[page];
            if (buffer != null)
            {
                _free.Return(buffer);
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
            BytesOf(Buffers[page], bytes).CopyTo(destination.Slice(0, bytes));
        }

        internal override void CopyPageIn(int page, ReadOnlySpan<byte> source)
        {
            int bytes = Stride << Layout.PageShift;
            source.Slice(0, bytes).CopyTo(BytesOf(Acquire(page), bytes));
        }

        // The raw bytes of a page buffer (T is a plain value type: captured components are unmanaged).
        private static Span<byte> BytesOf(T[] buffer, int bytes) =>
            System.Runtime.InteropServices.MemoryMarshal.CreateSpan(
                ref System.Runtime.CompilerServices.Unsafe.As<T, byte>(
                    ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(buffer)), bytes);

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
