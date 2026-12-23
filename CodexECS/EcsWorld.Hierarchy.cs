using System;
using System.Runtime.CompilerServices;

namespace CodexECS
{
    /// <summary>
    /// An entity's place in a tree: its parent, its first and last child and its neighbours among its parent's children.
    /// Written only by <see cref="EcsWorld.SetParent"/>, <see cref="EcsWorld.Detach"/> and <see cref="EcsWorld.Delete"/>;
    /// everything else reads it, or walks it with <see cref="EcsWorld.ChildrenOf"/>. Unmanaged, so it can be captured and
    /// rolled back like any component.
    ///
    /// There is one kind of child. What differs is only where it lies in memory: children made together
    /// (<see cref="EcsWorld.CreateConsecutive"/>, as prefabs are) have consecutive slots, so walking them reads the next
    /// element of each component's array; one attached later is a link like any other, wherever its slot is.
    /// </summary>
    public struct Hierarchy : IComponent
    {
        public Entity Parent, FirstChild, LastChild, Previous, Next;
        public int ChildCount;
        public int Pad0;
    }

    public partial class EcsWorld
    {
        /// <summary>The entity's parent, or 0.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ParentOf(int id) => Have<Hierarchy>(id) ? Look<Hierarchy>(id).Parent.GetId() : 0;

        public int ChildCount(int id) => Have<Hierarchy>(id) ? Look<Hierarchy>(id).ChildCount : 0;

        /// <summary>The topmost entity above this one (itself when it has no parent).</summary>
        public int RootOf(int id)
        {
            for (int up = ParentOf(id); up != 0; up = ParentOf(id))
                id = up;
            return id;
        }

        /// <summary>Whether <paramref name="id"/> is <paramref name="ancestor"/> or somewhere below it.</summary>
        public bool IsWithin(int id, int ancestor)
        {
            for (; id != 0; id = ParentOf(id))
                if (id == ancestor)
                    return true;
            return false;
        }

        /// <summary>
        /// Makes <paramref name="child"/> the last child of <paramref name="parent"/> (0: of nothing), taking it from the
        /// parent it had. Its own children come along. Transforms are left as they are.
        /// </summary>
        public void SetParent(int child, int parent)
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Structure(this, typeof(Hierarchy), "world.SetParent");
#endif
            if (!IsIdValid(child) || parent != 0 && !IsIdValid(parent))
                throw new EcsException($"SetParent({child}, {parent}): not alive");
            if (parent != 0 && IsWithin(parent, child))
                throw new EcsException($"SetParent({child}, {parent}): the parent is below the child");
            Detach(child);
            if (parent == 0)
                return;
            // (refs stay valid: component arrays never move)
            ref var c = ref GetOrAddComponent<Hierarchy>(child);
            ref var p = ref GetOrAddComponent<Hierarchy>(parent);
            var me = GetById(child);
            c.Parent = GetById(parent);
            c.Previous = p.LastChild;
            c.Next = default;
            if (p.ChildCount == 0)
                p.FirstChild = me;
            else
                Get<Hierarchy>(p.LastChild.GetId()).Next = me;
            p.LastChild = me;
            p.ChildCount++;
        }

        /// <summary>Takes an entity, with everything below it, out of its parent. Nothing when it has none.</summary>
        public void Detach(int child)
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Structure(this, typeof(Hierarchy), "world.Detach");
#endif
            if (!Have<Hierarchy>(child))
                return;
            ref var c = ref Get<Hierarchy>(child);
            int parent = c.Parent.GetId();
            if (parent == 0)
                return;
            ref var p = ref Get<Hierarchy>(parent);
            int previous = c.Previous.GetId(), next = c.Next.GetId();
            if (previous != 0) Get<Hierarchy>(previous).Next = c.Next; else p.FirstChild = c.Next;
            if (next != 0) Get<Hierarchy>(next).Previous = c.Previous; else p.LastChild = c.Previous;
            p.ChildCount--;
            c.Parent = c.Previous = c.Next = default;
        }

        /// <summary>The children of an entity in order, however they came to be its children. Don't change that entity's children inside the loop.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ChildRange ChildrenOf(int id) => new ChildRange(this, id);

        /// <summary>Everything below an entity (not itself), each parent before its children.</summary>
        public DescendantRange DescendantsOf(int id) => new DescendantRange(this, id);

        public readonly struct ChildRange
        {
            private readonly EcsWorld _world;
            private readonly int _parent;
            internal ChildRange(EcsWorld world, int parent) { _world = world; _parent = parent; }
            public Enumerator GetEnumerator() => new Enumerator(_world, _parent);

            public struct Enumerator
            {
                private readonly EcsWorld _world;
                private int _next;

                internal Enumerator(EcsWorld world, int parent)
                {
                    _world = world;
                    _next = world.Have<Hierarchy>(parent) ? world.Look<Hierarchy>(parent).FirstChild.GetId() : 0;
                    Current = 0;
                }

                public int Current { get; private set; }

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                public bool MoveNext()
                {
                    if (_next == 0)
                        return false;
                    Current = _next;
                    _next = _world.Look<Hierarchy>(Current).Next.GetId();
                    return true;
                }
            }
        }

        public readonly struct DescendantRange
        {
            private readonly EcsWorld _world;
            private readonly int _root;
            internal DescendantRange(EcsWorld world, int root) { _world = world; _root = root; }
            public Enumerator GetEnumerator() => new Enumerator(_world, _root);

            public struct Enumerator
            {
                private readonly EcsWorld _world;
                private readonly int _root;

                internal Enumerator(EcsWorld world, int root)
                {
                    _world = world;
                    _root = root;
                    Current = root;
                }

                public int Current { get; private set; }

                public bool MoveNext()
                {
                    if (!_world.Have<Hierarchy>(Current))
                        return false;
                    int down = _world.Look<Hierarchy>(Current).FirstChild.GetId();
                    if (down != 0)
                    {
                        Current = down;
                        return true;
                    }
                    // Up until something has a next sibling; at the root the walk is over.
                    while (Current != _root)
                    {
                        ref readonly var at = ref _world.Look<Hierarchy>(Current);
                        int next = at.Next.GetId();
                        if (next != 0)
                        {
                            Current = next;
                            return true;
                        }
                        Current = at.Parent.GetId();
                    }
                    return false;
                }
            }
        }

        /// <summary>
        /// Makes ids.Length entities with consecutive slots (each run of up to 64; longer ones are several runs), without
        /// components: give them theirs with <see cref="AddComponents"/>. Slot order is memory order for every component,
        /// so what is made this way and walked in order is read in order. <paramref name="groupMask"/> names the allocation
        /// group, as in <see cref="CreateWithComponents(in BitMask, in BitMask)"/>.
        /// </summary>
        public void CreateConsecutive(Span<int> ids, in BitMask groupMask)
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Structure(this, null, "world.CreateConsecutive");
#endif
            int group = GroupFor(in groupMask);
            while (ids.Length > 0)
            {
                int n = Math.Min(ids.Length, 1 << Layout.PageShift);
                int first = AllocateRun(group, n);
                for (int i = 0; i < n; i++)
                    ids[i] = first + i;
                ids = ids.Slice(n);
            }
        }

        /// <summary>Adds the components of a mask the entity does not have, with their defaults, as creating it with them would.</summary>
        public void AddComponents(int id, in BitMask mask)
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Structure(this, null, "world.AddComponents");
#endif
            foreach (var componentId in mask)
                if (!Have(componentId, id))
                    ComponentMapping.GetDispatcher(componentId).AddDefault(this, id);
        }

        /// <summary>The same for one component, by its type's id.</summary>
        public void AddComponent(int componentId, int id)
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Structure(this, ComponentMapping.GetTypeForId(componentId), "world.AddComponent");
#endif
            if (!Have(componentId, id))
                ComponentMapping.GetDispatcher(componentId).AddDefault(this, id);
        }

        // Pages of a group looked at for a gap before a page of its own is taken: a spawn never walks a long list.
        private const int RunSearch = 16;

        private int AllocateRun(int group, int n)
        {
            int p = _groupHeads[group];
            for (int tries = 0; p >= 0 && tries < RunSearch; tries++, p = _pageInfo[p].Next)
            {
                int found = TakeRun(p, n);
                if (found >= 0)
                    return found;
            }
            // (page 0 keeps its first slot back, so a whole page does not fit there: the next one is taken)
            while (true)
            {
                int found = TakeRun(AcquirePage(group), n);
                if (found >= 0)
                    return found;
            }
        }

        // n consecutive free slots of a page that is in its group's list, or -1.
        private int TakeRun(int p, int n)
        {
            ulong used = Alive.Words[p] | _pageInfo[p].Reserved;
            // Bit i of starts: slots i .. i + have - 1 are free.
            ulong starts = ~used;
            for (int have = 1; have < n && starts != 0;)
            {
                int step = Math.Min(have, n - have);
                starts &= starts >> step;
                have += step;
            }
            if (starts == 0)
                return -1;
            int local = Bits.TrailingZeros(starts);
            ulong bits = (n == 64 ? ulong.MaxValue : (1UL << n) - 1) << local;
            int first = (p << Layout.PageShift) | local;
            for (int i = 0; i < n; i++)
                Alive.Set(first + i);
            if ((used | bits) == ulong.MaxValue)
                DetachPage(p);
            _live += n;
            return first;
        }

        // Delete of an entity and of everything below it, children first; a lone entity goes as it always did.
        private void DestroyTree(int id)
        {
            var links = FindStorage(ComponentMeta<Hierarchy>.Id);
            if (links == null || !links.Has(id))
            {
                DestroyNow(id);
                return;
            }
            Detach(id);
            int at = id;
            while (true)
            {
                ref var h = ref Get<Hierarchy>(at);
                int down = h.FirstChild.GetId();
                if (down != 0)
                {
                    at = down;
                    continue;
                }
                int parent = h.Parent.GetId();
                var next = h.Next;
                DestroyNow(at);
                if (at == id)
                    return;
                Get<Hierarchy>(parent).FirstChild = next;
                at = next.GetId() != 0 ? next.GetId() : parent;
            }
        }
    }
}
