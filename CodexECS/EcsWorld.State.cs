using System;

namespace CodexECS
{
    // State capture and restore. Additive to the storage code: nothing here changes how entities are
    // allocated or how components are stored; it copies that state out and writes it back.
    public partial class EcsWorld
    {
        // Per page: slots that keep their identity through a restore (alive afterwards, same version as now).
        private ulong[] _restoreKeep = Array.Empty<ulong>();

        /// <summary>
        /// Copies the slot bookkeeping (alive set, versions, page and group allocation) and the listed
        /// component storages into <paramref name="state"/>. Storages of listed components that were
        /// never used are created, so a later restore has a target. Pending deferred deletes and
        /// reactions are flushed first. The world must not be locked.
        /// Listed components must be unmanaged (checked in DEBUG).
        /// </summary>
        public void CaptureState(WorldState state, ReadOnlySpan<int> componentIds) => CaptureState(state, componentIds, -1);

        /// <summary>
        /// <see cref="CaptureState(WorldState, ReadOnlySpan{int})"/> limited to the entities that own
        /// <paramref name="scopeComponentId"/> (any component, simulation state or not; -1 for every entity): the listed
        /// components are captured on those entities only, as if no other entity owned them, so a world with many entities
        /// and few in scope captures little. Such a state is for <see cref="RestoreValues"/>, which then puts back the
        /// values of the entities that were in scope at capture time and leaves every other entity alone;
        /// <see cref="RestoreState"/> refuses it. A state-sync client keeps its prediction history this way: only the
        /// entities it predicts.
        /// </summary>
        public void CaptureState(WorldState state, ReadOnlySpan<int> componentIds, int scopeComponentId)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));
            if (IsLocked)
                throw new EcsException("CaptureState: the world is locked");
            FlushReactives();

            int pages = _pagesUsed;
            state.Begin(pages, componentIds, this);
            ulong[] scope = null;
            state.ScopeId = scopeComponentId;
            if (scopeComponentId >= 0)
            {
                StateArrays.EnsureLength(ref state.ScopeWordsArray, pages);
                scope = state.ScopeWordsArray;
                ComponentStorage scoped = FindStorage(scopeComponentId);
                int have = scoped == null ? 0 : Math.Min(pages, scoped.Words.Length);
                if (have > 0)
                    Array.Copy(scoped.Words, scope, have);
                if (have < pages)
                    Array.Clear(scope, have, pages - have);
            }

            Array.Copy(Alive.Words, state.AliveWordsArray, pages);
            state.AliveCount = Alive.Length;
            Array.Copy(Versions, state.VersionsArray, pages << Layout.PageShift);

            for (int p = 0; p < pages; p++)
            {
                ref PageInfo info = ref _pageInfo[p];
                state.Pages[p] = new WorldState.PageRecord
                {
                    Reserved = info.Reserved,
                    Group = info.Group,
                    Next = info.Next,
                    Previous = info.Previous,
                };
                int typesLength = info.Types == null ? 0 : info.Types.Length;
                if (typesLength > 0)
                {
                    ref ulong[] copy = ref state.PageTypes[p];
                    if (copy == null || copy.Length < typesLength)
                        copy = new ulong[typesLength];
                    Array.Copy(info.Types, copy, typesLength);
                }
                state.PageTypesLength[p] = typesLength;
            }

            StateArrays.EnsureLength(ref state.GroupHeads, _groupHeads.Length);
            Array.Copy(_groupHeads, state.GroupHeads, _groupHeads.Length);
            state.GroupHeadCount = _groupHeads.Length;
            state.EmptyPages = _emptyPages;
            state.Live = _live;
            state.PagesUsed = pages;

            for (int i = 0; i < state.ComponentCount; i++)
            {
                ComponentStorage storage = GetStorage(state.ComponentIdArray[i]);
                StorageState storageState = state.StorageStates[i];
                storage.CaptureMembership(storageState, pages, scope);
                storage.CapturePayload(storageState, pages);
            }
            state.Captured = true;
        }

        // ---- live views: what CaptureState would copy, read in place (hashing the world without a capture) ----

        /// <summary>
        /// Alive words of the live world, one per handed-out page: what <see cref="CaptureState"/> copies into
        /// <see cref="WorldState.AliveWords"/>. Call <see cref="FlushReactives"/> first (CaptureState does);
        /// valid until the next structural change.
        /// </summary>
        public ReadOnlySpan<ulong> LiveAliveWords => new ReadOnlySpan<ulong>(Alive.Words, 0, _pagesUsed);

        /// <summary>Versions of every handed-out slot, as <see cref="WorldState.Versions"/>.</summary>
        public ReadOnlySpan<uint> LiveVersions => new ReadOnlySpan<uint>(Versions, 0, _pagesUsed << Layout.PageShift);

        /// <summary>
        /// Membership words of a component in the live world, one per handed-out page, as
        /// <see cref="WorldState.MembershipWords"/>. Empty when the component was never used in this world
        /// (a capture would hold zero words for it: read the missing pages as 0).
        /// </summary>
        public ReadOnlySpan<ulong> LiveMembershipWords(int componentId)
        {
            ComponentStorage storage = FindStorage(componentId);
            if (storage == null)
                return ReadOnlySpan<ulong>.Empty;
            return new ReadOnlySpan<ulong>(storage.Words, 0, Math.Min(_pagesUsed, storage.Words.Length));
        }

        /// <summary>
        /// The 64 live values of one page of a data component, as <see cref="WorldState.Payload{T}"/> reads them
        /// from a capture of this world. Entries whose membership bit is clear are stale; a page whose storage
        /// segment was never allocated reads as default values. Throws when T is not the component's type.
        /// </summary>
        public ReadOnlySpan<T> LivePayload<T>(int componentId, int page)
        {
            ComponentStorage storage = FindStorage(componentId);
            if (storage == null)
                return new ReadOnlySpan<T>(StorageState<T>.EmptyPage);
            if (!(storage is ComponentsPool<T> pool))
                throw new EcsException($"component {componentId} is not a data component of type {typeof(T).Name}");
#if CODEX_ACCESS_CHECKS
            AccessCheck.Read(this, componentId, page << Layout.PageShift);
#endif
            int segmentIndex = page >> (Layout.SegmentShift - Layout.PageShift);
            T[] segment = (uint)segmentIndex < (uint)pool.Segments.Length ? pool.Segments[segmentIndex] : null;
            if (segment == null)
                return new ReadOnlySpan<T>(StorageState<T>.EmptyPage);
            return new ReadOnlySpan<T>(segment, (page << Layout.PageShift) & Layout.SegmentMask, 1 << Layout.PageShift);
        }

        /// <summary>
        /// Puts back the values of the state's components, and only those, on the entities that are alive both now and
        /// in the capture with the same version: such an entity gets each listed component it had then (its captured
        /// value) and loses each it did not have. Every other entity, the alive set, versions and every storage outside
        /// the state are left as they are, so entities made or deleted since the capture stay made or deleted. For a
        /// state-sync client, whose entities come and go with snapshots and whose rollback only re-predicts component
        /// values: a full <see cref="RestoreState"/> there would delete the ghosts made since the restored tick and
        /// bring despawned ones back with their old versions, so a handle to one could come back naming another.
        /// No reactions run. The world must not be locked.
        /// </summary>
        public void RestoreValues(WorldState state)
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Structure(this, null, "world.RestoreValues");
#endif
            if (state == null)
                throw new ArgumentNullException(nameof(state));
            if (!state.Captured)
                throw new EcsException("RestoreValues: the state was never captured");
            if (IsLocked)
                throw new EcsException("RestoreValues: the world is locked");
            FlushReactives();
            int pages = Math.Min(state.PagesUsed, _pagesUsed);
            StateArrays.EnsureLength(ref _restoreKeep, pages);
            for (int p = 0; p < pages; p++)
            {
                ulong alive = Alive.Words[p] & state.AliveWordsArray[p];
                ulong keep = 0;
                while (alive != 0)
                {
                    int bit = Bits.TrailingZeros(alive);
                    alive &= alive - 1;
                    int id = (p << Layout.PageShift) | bit;
                    if (Versions[id] == state.VersionsArray[id])
                        keep |= 1UL << bit;
                }
                // A scoped capture holds the entities in scope then: the rest are left as they are.
                if (state.ScopeId >= 0)
                    keep &= state.ScopeWordsArray[p];
                _restoreKeep[p] = keep;
            }
            for (int i = 0; i < state.ComponentCount; i++)
                GetStorage(state.ComponentIdArray[i]).RestoreValues(state.StorageStates[i], _restoreKeep, pages);
        }

        internal void NoteComponentAdded(int id, int typeId) => OnComponentAdded(id, typeId);

        internal void NoteComponentRemoved(int id) => _componentCounts[id]--;

        /// <summary>
        /// Puts the world back into a captured state. Listed storages are restored exactly. Storages
        /// outside the state keep their components only on slots that are alive after the restore with
        /// an unchanged version; on dead or reused slots they are removed with Cleanup, without
        /// reactions. Pages handed out after the capture are emptied. Entity handles captured in the
        /// state stay valid; handles created after the capture become
        /// invalid until the same slot is used again: changes repeated after the restore give the same handles.
        /// Pending deferred deletes and reactions are flushed first. The world must not be locked.
        /// Restoring into a different world than the captured one is allowed; only allocation grouping
        /// of later entities may differ.
        /// </summary>
        public void RestoreState(WorldState state)
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Structure(this, null, "world.RestoreState");
#endif
            if (state == null)
                throw new ArgumentNullException(nameof(state));
            if (!state.Captured)
                throw new EcsException("RestoreState: the state was never captured");
            if (state.ScopeId >= 0)
                throw new EcsException("RestoreState: a scoped capture holds part of the world; use RestoreValues");
            if (IsLocked)
                throw new EcsException("RestoreState: the world is locked");
            FlushReactives();

            int pages = state.PagesUsed;
            while (_pages < pages)
                Grow();
            int totalPages = Math.Max(_pagesUsed, pages);
            int totalSlots = totalPages << Layout.PageShift;

            // Listed storages must exist, also when restoring into a fresh world.
            for (int i = 0; i < state.ComponentCount; i++)
                GetStorage(state.ComponentIdArray[i]);

            // 1. Slots that keep their identity.
            StateArrays.EnsureLength(ref _restoreKeep, pages);
            for (int p = 0; p < pages; p++)
            {
                ulong alive = state.AliveWordsArray[p];
                ulong keep = 0;
                while (alive != 0)
                {
                    int bit = Bits.TrailingZeros(alive);
                    alive &= alive - 1;
                    int id = (p << Layout.PageShift) | bit;
                    if (Versions[id] == state.VersionsArray[id])
                        keep |= 1UL << bit;
                }
                _restoreKeep[p] = keep;
            }

            // 2. Storages: restore the listed ones, prune the others.
            ComponentStorage[] storages = Storages;
            for (int typeId = 0; typeId < storages.Length; typeId++)
            {
                ComponentStorage storage = storages[typeId];
                if (storage == null)
                    continue;
                int index = state.IndexOf(typeId);
                if (index < 0)
                {
                    storage.Prune(_restoreKeep, pages, totalPages);
                }
                else
                {
                    StorageState storageState = state.StorageStates[index];
                    storage.RestoreMembership(storageState.Words, pages, storageState.Count);
                    storage.RestorePayload(storageState, pages);
                }
            }

            // 3. Alive set and versions. Slots beyond the captured pages go back to never used, as they were at the capture:
            //    the same changes made again must give the same handles, or a peer that rolled back differs from one that did not.
            Alive.RestoreMembership(state.AliveWordsArray, pages, state.AliveCount);
            Array.Copy(state.VersionsArray, Versions, pages << Layout.PageShift);
            Array.Clear(Versions, pages << Layout.PageShift, (totalPages - pages) << Layout.PageShift);

            // 4. Page bookkeeping.
            for (int p = 0; p < pages; p++)
            {
                ref PageInfo info = ref _pageInfo[p];
                WorldState.PageRecord record = state.Pages[p];
                info.Reserved = record.Reserved;
                info.Group = record.Group;
                info.Next = record.Next;
                info.Previous = record.Previous;
                // "Types ever on this page" only grows: surviving components outside the state are still there.
                int typesLength = state.PageTypesLength[p];
                if (typesLength > 0)
                {
                    if (info.Types == null || info.Types.Length < typesLength)
                        Array.Resize(ref info.Types, typesLength);
                    ulong[] captured = state.PageTypes[p];
                    for (int w = 0; w < typesLength; w++)
                        info.Types[w] |= captured[w];
                }
            }
            for (int p = pages; p < totalPages; p++)
            {
                ref PageInfo info = ref _pageInfo[p];
                info.Reserved = 0;
                info.Group = -1;
                info.Next = -1;
                info.Previous = -1;
                if (info.Types != null)
                    Array.Clear(info.Types, 0, info.Types.Length);
            }

            // 5. Group lists and counters.
            if (_groupHeads.Length < state.GroupHeadCount)
                Array.Resize(ref _groupHeads, state.GroupHeadCount);
            Array.Copy(state.GroupHeads, _groupHeads, state.GroupHeadCount);
            for (int i = state.GroupHeadCount; i < _groupHeads.Length; i++)
                _groupHeads[i] = -1;
            _emptyPages = state.EmptyPages;
            _live = state.Live;
            _pagesUsed = pages;

            // 6. Per-slot component counts from what is actually stored now.
            Array.Clear(_componentCounts, 0, totalSlots);
            for (int typeId = 0; typeId < storages.Length; typeId++)
            {
                ComponentStorage storage = storages[typeId];
                if (storage == null)
                    continue;
                ulong[] words = storage.Words;
                int limit = Math.Min(totalPages, words.Length);
                for (int p = 0; p < limit; p++)
                {
                    ulong bits = words[p];
                    while (bits != 0)
                    {
                        int id = (p << Layout.PageShift) | Bits.TrailingZeros(bits);
                        bits &= bits - 1;
                        _componentCounts[id]++;
                    }
                }
            }
        }
    }
}
