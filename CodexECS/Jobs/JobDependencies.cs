using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace CodexECS
{
    /// <summary>
    /// Numbers for the types that are used as names of shared things in a declared access: a service, an order mark, a
    /// system. They are apart from the component ids, whose count every filter mask pays for.
    /// </summary>
    internal static class ResourceIds
    {
        private static readonly Dictionary<Type, int> _ids = new Dictionary<Type, int>();
        private static readonly List<Type> _types = new List<Type>();

        /// <summary>Asked while systems are made, not in a tick.</summary>
        public static int Of(Type type)
        {
            if (type == null)
                throw new ArgumentNullException(nameof(type));
            lock (_ids)
            {
                if (!_ids.TryGetValue(type, out int id))
                {
                    _ids.Add(type, id = _types.Count);
                    _types.Add(type);
                }
                return id;
            }
        }

        public static Type TypeOf(int id)
        {
            lock (_ids)
                return _types[id];
        }
    }

    /// <summary>
    /// What a system or job reads and writes: components by type, and resources, which are any types used as names (a
    /// service, an order mark, a system). A component type that is never added to an entity can stand for a shared
    /// thing too, such as the bodies of a physics world.
    /// </summary>
    public sealed class ComponentAccess
    {
        internal readonly List<int> Reads = new List<int>(4), Writes = new List<int>(4);
        internal readonly List<int> ResourceReads = new List<int>(), ResourceWrites = new List<int>();
        internal bool IsDetached, IsNothing;

        public ComponentAccess Read<T>() => Read(ComponentMeta<T>.Id);
        public ComponentAccess Write<T>() => Write(ComponentMeta<T>.Id);

        public ComponentAccess Read(int typeId)
        {
            Read(Reads, Writes, typeId);
            return this;
        }

        public ComponentAccess Write(int typeId)
        {
            Write(Reads, Writes, typeId);
            return this;
        }

        /// <summary>Reads the shared thing T names. For a service, EcsSystem.ReadService declares and fetches it at once.</summary>
        public ComponentAccess ReadResource<T>() => ReadResource(typeof(T));
        public ComponentAccess WriteResource<T>() => WriteResource(typeof(T));

        public ComponentAccess ReadResource(Type type)
        {
            Read(ResourceReads, ResourceWrites, ResourceIds.Of(type));
            return this;
        }

        public ComponentAccess WriteResource(Type type)
        {
            Write(ResourceReads, ResourceWrites, ResourceIds.Of(type));
            return this;
        }

        /// <summary>
        /// For a batch system: its group runs as jobs beside the systems after it that it does not conflict with, in
        /// place of the pipeline waiting for it. What it records as commands is applied at the next sync point.
        /// </summary>
        public ComponentAccess Detached()
        {
            IsDetached = true;
            return this;
        }

        /// <summary>Says that declaring neither a component nor a resource is meant: a detached system must say one or the other.</summary>
        public ComponentAccess Nothing()
        {
            IsNothing = true;
            return this;
        }

        /// <summary>It reads the component or writes it.</summary>
        public bool Touches<T>() => Writes.Contains(ComponentMeta<T>.Id) || Reads.Contains(ComponentMeta<T>.Id);
        public bool MayWrite<T>() => Writes.Contains(ComponentMeta<T>.Id);
        /// <summary>It reads the shared thing T names or writes it.</summary>
        public bool TouchesResource<T>() => TouchesResource(typeof(T));
        public bool TouchesResource(Type type) => MayWriteResource(type) || ResourceReads.Contains(ResourceIds.Of(type));
        public bool MayWriteResource<T>() => MayWriteResource(typeof(T));
        public bool MayWriteResource(Type type) => ResourceWrites.Contains(ResourceIds.Of(type));

        internal bool IsEmpty => Reads.Count + Writes.Count + ResourceReads.Count + ResourceWrites.Count == 0;

        /// <summary>True when one side writes a component or a resource the other reads or writes.</summary>
        public bool ConflictsWith(ComponentAccess other) =>
            Conflict(Reads, Writes, other.Reads, other.Writes) ||
            Conflict(ResourceReads, ResourceWrites, other.ResourceReads, other.ResourceWrites);

        /// <summary>The components and resources that make the two conflict.</summary>
        internal List<Type> CausesWith(ComponentAccess other)
        {
            var causes = new List<Type>();
            void Add(List<int> writes, List<int> reads, List<int> theirWrites, List<int> theirReads, Func<int, Type> typeOf)
            {
                foreach (int id in writes)
                    if (theirWrites.Contains(id) || theirReads.Contains(id)) causes.Add(typeOf(id));
                foreach (int id in reads)
                    if (theirWrites.Contains(id)) causes.Add(typeOf(id));
            }
            Add(Writes, Reads, other.Writes, other.Reads, ComponentMapping.GetTypeForId);
            Add(ResourceWrites, ResourceReads, other.ResourceWrites, other.ResourceReads, ResourceIds.TypeOf);
            return causes;
        }

        private static bool Conflict(List<int> reads, List<int> writes, List<int> otherReads, List<int> otherWrites)
        {
            foreach (int id in writes)
                if (otherWrites.Contains(id) || otherReads.Contains(id))
                    return true;
            foreach (int id in reads)
                if (otherWrites.Contains(id))
                    return true;
            return false;
        }

#if CODEX_ACCESS_CHECKS
        internal void Clear()
        {
            Reads.Clear();
            Writes.Clear();
            ResourceReads.Clear();
            ResourceWrites.Clear();
        }
#endif

        /// <summary>Adds everything another access has: a group's is that of its members together.</summary>
        internal void Include(ComponentAccess other)
        {
            foreach (int id in other.Reads) Read(id);
            foreach (int id in other.Writes) Write(id);
            foreach (int id in other.ResourceReads) Read(ResourceReads, ResourceWrites, id);
            foreach (int id in other.ResourceWrites) Write(ResourceReads, ResourceWrites, id);
        }

        /// <summary>
        /// What a system states about its order is a conflict too: whoever needs a mark waits for whoever makes or ends
        /// it, and a system said to stand after or before another does not overlap it. The pipeline does this as it registers a system.
        /// </summary>
        public void IncludeOrder(OrderFacts order)
        {
            WriteResource(order.System);
            if (order.Needs != null)
                foreach (var (mark, _) in order.Needs) ReadResource(mark);
            WriteAll(order.Makes);
            WriteAll(order.Ends);
            WriteAll(order.After);
            WriteAll(order.Before);
        }

        private void WriteAll(List<Type> types)
        {
            if (types != null)
                foreach (var type in types) WriteResource(type);
        }

        private static void Read(List<int> reads, List<int> writes, int id)
        {
            if (!reads.Contains(id) && !writes.Contains(id))
                reads.Add(id);
        }

        private static void Write(List<int> reads, List<int> writes, int id)
        {
            reads.Remove(id);
            if (!writes.Contains(id))
                writes.Add(id);
        }
    }

    /// <summary>
    /// The jobs still touching each component type and each resource. A new job waits for the last writer of everything it
    /// uses and for the readers of everything it writes; jobs that only share reads run together.
    /// A failure is not lost here: a job that failed is kept until the sync point that rethrows what it threw.
    /// </summary>
    public sealed class JobDependencies
    {
        /// <summary>By component or resource id: the last writer, and the readers since.</summary>
        private sealed class Uses
        {
            public JobHandle[] Writers = Array.Empty<JobHandle>();
            public List<JobHandle>[] Readers = Array.Empty<List<JobHandle>>();

            public void Reserve(int id)
            {
                if (id < Writers.Length)
                    return;
                int size = Math.Max(id + 1, Math.Max(32, Writers.Length * 2));
                Array.Resize(ref Writers, size);
                Array.Resize(ref Readers, size);
            }
        }

        private readonly EcsWorld _world;
        private readonly Uses _components = new Uses(), _resources = new Uses();
        // The component ids with a recorded job, and the resources as ~id: one list, so that Any stays one look.
        private readonly List<int> _touched = new List<int>(16);
        private readonly List<JobHandle> _scratch = new List<JobHandle>(8);
        // Jobs that a sync point finishes whether or not their access was recorded: those that walk the world's storage,
        // and those that another job took the place of above before they were done.
        private readonly List<JobHandle> _walking = new List<JobHandle>(8);

        internal JobDependencies(EcsWorld world) => _world = world;

        /// <summary>A handle for every unfinished job this access must wait for.</summary>
        public JobHandle Get(ComponentAccess access)
        {
            if (_touched.Count == 0)
                return default;
            _scratch.Clear();
            Collect(_components, access.Reads, access.Writes);
            Collect(_resources, access.ResourceReads, access.ResourceWrites);
            if (_scratch.Count == 0)
                return default;
            var combined = _world.Jobs.Combine(_scratch);
            _scratch.Clear();
            return combined;
        }

        private void Collect(Uses uses, List<int> reads, List<int> writes)
        {
            foreach (int id in reads)
                if (id < uses.Writers.Length && !uses.Writers[id].IsCompleted)
                    _scratch.Add(uses.Writers[id]);
            foreach (int id in writes)
            {
                if (id >= uses.Writers.Length)
                    continue;
                if (!uses.Writers[id].IsCompleted)
                    _scratch.Add(uses.Writers[id]);
                var readers = uses.Readers[id];
                if (readers == null)
                    continue;
                foreach (var reader in readers)
                    if (!reader.IsCompleted)
                        _scratch.Add(reader);
            }
        }

        /// <summary>Records handle as the newest job using this access.</summary>
        public void Add(ComponentAccess access, JobHandle handle)
        {
            if (handle.IsSettled)
                return;
            Record(_components, access.Reads, access.Writes, handle, 0);
            Record(_resources, access.ResourceReads, access.ResourceWrites, handle, ~0);
        }

        // flip: 0 for components and ~0 for resources, which turns an id into its entry of _touched.
        private void Record(Uses uses, List<int> reads, List<int> writes, JobHandle handle, int flip)
        {
            foreach (int id in writes)
            {
                uses.Reserve(id);
                var readers = uses.Readers[id];
                if (uses.Writers[id].Job == null && (readers == null || readers.Count == 0))
                    _touched.Add(id ^ flip);
                Track(uses.Writers[id]);
                uses.Writers[id] = handle;
                if (readers == null)
                    continue;
                foreach (var reader in readers)
                    Track(reader);
                readers.Clear();
            }
            foreach (int id in reads)
            {
                uses.Reserve(id);
                var readers = uses.Readers[id] ??= new List<JobHandle>(4);
                if (uses.Writers[id].Job == null && readers.Count == 0)
                    _touched.Add(id ^ flip);
                for (int i = readers.Count - 1; i >= 0; i--)
                    if (readers[i].IsSettled)
                        readers.RemoveAt(i);
                readers.Add(handle);
            }
        }

        /// <summary>Finishes every job this access must wait for.</summary>
        public void Complete(ComponentAccess access) => Get(access).Complete();

        /// <summary>True while a recorded job may be unfinished.</summary>
        public bool Any => _touched.Count != 0 || _walking.Count != 0;

        // A filter job reads membership words and payload arrays, so no structural change may happen under it.
        // Owning thread only, as all of this class.
        internal void Track(JobHandle handle)
        {
            if (handle.IsSettled)
                return;
            for (int i = _walking.Count - 1; i >= 0; i--)
            {
                if (_walking[i].Equals(handle))
                    return;
                if (_walking[i].IsSettled)
                    _walking.RemoveAt(i);
            }
            _walking.Add(handle);
        }

        /// <summary>
        /// Finishes every recorded job and forgets them, then rethrows the first failure among them. A job that was
        /// scheduled without being recorded here touches no component data, so it keeps running: whoever scheduled it
        /// completes it.
        /// </summary>
        public void CompleteAll()
        {
            ExceptionDispatchInfo failure = null;
            // Completing a handle runs queued jobs on this thread while it waits, and such a job may sync the world
            // again or schedule more work. So each round takes the recorded handles out first, forgets them, and only
            // then completes them; anything recorded meanwhile is finished by the next round. A nested call works on
            // its own snapshot and never sees this one's lists change under it.
            while (_touched.Count != 0 || _walking.Count != 0)
            {
                int count = _walking.Count;
                foreach (int entry in _touched)
                    count += 1 + ((entry < 0 ? _resources.Readers[~entry] : _components.Readers[entry])?.Count ?? 0);
                var handles = System.Buffers.ArrayPool<JobHandle>.Shared.Rent(count);
                int taken = 0;
                foreach (var walking in _walking)
                    handles[taken++] = walking;
                foreach (int entry in _touched)
                {
                    var uses = entry < 0 ? _resources : _components;
                    int id = entry < 0 ? ~entry : entry;
                    handles[taken++] = uses.Writers[id];
                    uses.Writers[id] = default;
                    var readers = uses.Readers[id];
                    if (readers == null)
                        continue;
                    foreach (var reader in readers)
                        handles[taken++] = reader;
                    readers.Clear();
                }
                _touched.Clear();
                _walking.Clear();
                for (int i = 0; i < taken; i++)
                    try
                    {
                        handles[i].Complete();
                    }
                    // (the others still have to finish: nothing may run on past a sync point)
                    catch (Exception e)
                    {
                        failure ??= ExceptionDispatchInfo.Capture(e);
                    }
                Array.Clear(handles, 0, taken);
                System.Buffers.ArrayPool<JobHandle>.Shared.Return(handles);
            }
            failure?.Throw();
        }
    }
}
