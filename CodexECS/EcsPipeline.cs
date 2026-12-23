using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace CodexECS
{
    /// <summary>
    /// Owns and executes ECS systems independently from any engine-specific update loop.
    /// Filters resolved with gateSystem enabled while a system is being constructed are
    /// used to avoid ticking that system when none of its gating filters can produce work.
    /// Systems with no gating filters run regardless of filter emptiness.
    /// A group's systems can be put into named nodes, to any depth (BeginGroup, EndGroup). A node is a name, a switch
    /// and a pause rule over a run of systems: the group ticks exactly as the flat list of its systems does.
    /// </summary>
    public sealed partial class EcsPipeline<TGroup> : IDisposable where TGroup : struct, Enum
    {
        public sealed class Registration
        {
            private readonly EcsFilter[] _filters;
            private bool _active, _nonPausable;

            public EcsSystem System { get; }
            /// <summary>How the pipeline runs it, which follows from its base class and its declaration.</summary>
            public SystemKind Kind { get; }
            /// <summary>The node the system was registered in; the group's root when it is in none.</summary>
            public Node Parent { get; }
            /// <summary>
            /// The system's own switch. It runs when every node above it is active too (Runs). Setting it does not
            /// check the order again: PipelineHost.Switch does, or call CheckOrder.
            /// </summary>
            public bool Active
            {
                get => _active;
                set { _active = value; Refresh(); }
            }
            /// <summary>The system's own pause rule. It also ticks while paused when a node above it is non-pausable (RunsPaused).</summary>
            public bool NonPausable
            {
                get => _nonPausable;
                set { _nonPausable = value; Refresh(); }
            }
            /// <summary>It and every node above it are active. Kept up to date by the switches, so that a tick only reads it.</summary>
            public bool Runs { get; private set; }
            /// <summary>It or a node above it is non-pausable.</summary>
            public bool RunsPaused { get; private set; }
            /// <summary>
            /// Stopwatch ticks spent in Tick and how often it ran, while the pipeline's Profile is on. A batch system
            /// has its own Begin and End here, and of the time its group's batches took the share it used of them.
            /// </summary>
            public long ProfiledTicks { get; internal set; }
            public int ProfiledRuns { get; internal set; }
            /// <summary>Stopwatch ticks the sync point before this system spent finishing jobs and playing back commands.</summary>
            public long ProfiledSyncTicks { get; internal set; }
            /// <summary>Bytes it allocated on the calling thread in those ticks: of a system that ticks there. Batch and job systems run on several threads and are not counted.</summary>
            public long ProfiledBytes { get; internal set; }
            public IReadOnlyList<EcsFilter> Filters => _filters;
            /// <summary>
            /// What the system declared, with what follows from its order statements: a mark it needs is read; one it makes
            /// or ends, the system itself and those it is said to stand after or before are written. Null when it declares nothing.
            /// </summary>
            public ComponentAccess Effective => System.Access;

            internal Registration(EcsSystem system, Node parent, bool active, bool nonPausable, EcsFilter[] filters)
            {
                System = system;
                Kind = KindOf(system);
                Parent = parent;
                _active = active;
                _nonPausable = nonPausable;
                _filters = filters;
                Refresh();
            }

            internal void Refresh()
            {
                Runs = _active && Parent.Runs;
                RunsPaused = _nonPausable || Parent.RunsPaused;
            }
        }

        /// <summary>
        /// A named run of a group's systems: the registrations [First, End) of the group's list, those of the nodes
        /// inside it included. Each group has a root node with no name that holds all of it.
        /// </summary>
        public sealed class Node
        {
            private readonly List<Node> _children = new();
            private bool _active, _sequential;

            /// <summary>The list of the group the node is in, which First and End index.</summary>
            internal readonly List<Registration> Registrations;
            /// <summary>It and every node above it are active.</summary>
            internal bool Runs { get; private set; }
            /// <summary>It or a node above it is non-pausable.</summary>
            internal bool RunsPaused { get; }
            /// <summary>It or a node above it is sequential.</summary>
            internal bool RunsSequential { get; private set; }

            /// <summary>Empty for a group's root.</summary>
            public string Name { get; }
            /// <summary>The names from the root down, joined by '/'. Empty for a group's root.</summary>
            public string Path { get; }
            /// <summary>Null for a group's root.</summary>
            public Node Parent { get; }
            public IReadOnlyList<Node> Children => _children;
            /// <summary>The index of the node's first registration in the group's list.</summary>
            public int First { get; }
            /// <summary>One past the index of its last.</summary>
            public int End { get; private set; }
            public bool NonPausable { get; }

            /// <summary>
            /// The node's own switch. Off, nothing below it runs; what is below keeps its own switches. Setting it does
            /// not check the order again: PipelineHost.Switch does, or call CheckOrder.
            /// </summary>
            public bool Active
            {
                get => _active;
                set
                {
                    _active = value;
                    Refresh();
                    for (int i = First; i < End; i++)
                        Registrations[i].Refresh();
                }
            }

            /// <summary>
            /// The detached groups and job systems below it run on the calling thread at their turn, as the pipeline's
            /// Sequential does for all. A detached group across the border of such a node runs there as a whole.
            /// </summary>
            public bool Sequential
            {
                get => _sequential;
                set
                {
                    _sequential = value;
                    Refresh();
                }
            }

            /// <summary>The sum over the node's systems, worked out when read.</summary>
            public long ProfiledTicks
            {
                get
                {
                    long ticks = 0;
                    for (int i = First; i < End; i++)
                        ticks += Registrations[i].ProfiledTicks;
                    return ticks;
                }
            }

            internal Node(List<Registration> registrations, Node parent, string name, bool active, bool nonPausable)
            {
                Registrations = registrations;
                Parent = parent;
                Name = name;
                Path = string.IsNullOrEmpty(parent?.Path) ? name : parent.Path + "/" + name;
                First = End = registrations.Count;
                _active = active;
                NonPausable = nonPausable;
                Runs = active && (parent == null || parent.Runs);
                RunsPaused = nonPausable || parent != null && parent.RunsPaused;
                RunsSequential = parent != null && parent.RunsSequential;
                parent?._children.Add(this);
            }

            internal Node Child(string name)
            {
                for (int i = 0; i < _children.Count; i++)
                    if (_children[i].Name == name)
                        return _children[i];
                return null;
            }

            /// <summary>A registration was added to the node: it and every node above it end one later.</summary>
            internal void Grow()
            {
                for (var node = this; node != null; node = node.Parent)
                    node.End++;
            }

            private void Refresh()
            {
                Runs = _active && (Parent == null || Parent.Runs);
                RunsSequential = _sequential || Parent != null && Parent.RunsSequential;
                for (int i = 0; i < _children.Count; i++)
                    _children[i].Refresh();
            }
        }

        private readonly struct CapturedFilter
        {
            public readonly EcsFilter Filter;
            public readonly FilterMasks Masks;

            public CapturedFilter(EcsFilter filter, in FilterMasks masks)
            {
                Filter = filter;
                Masks = new FilterMasks
                {
                    Includes = masks.Includes.Duplicate(),
                    Excludes = masks.Excludes.Duplicate()
                };
            }
        }

        private sealed class GroupState : IDisposable
        {
            public readonly List<Registration> Registrations = new();
            public readonly Dictionary<Type, Registration> RegistrationsByType = new();
            public readonly SystemGraph Graph = new();
            public readonly Node Root;
            /// <summary>The node that Register adds to.</summary>
            public Node Current;
            /// <summary>Which loop ticks it, worked out at the first tick after a Register.</summary>
            public GroupLoop Loop;
            /// <summary>Null unless it ticks in stages.</summary>
            public StagePlan Plan;

            public GroupState() => Current = Root = new Node(Registrations, null, "", true, false);

            public void Dispose() => Graph.Dispose();
        }

        /// <summary>
        /// Gating without cached emptiness: a system with captured filters runs when at least one of them
        /// matches an entity at the moment it is considered, so changes made by earlier systems of the same
        /// Tick are observed. IsEmpty scans until the first match.
        /// </summary>
        private sealed class SystemGraph : IDisposable
        {
            private readonly List<EcsFilter[]> _filtersBySystem = new();

            public void AddSystem(int systemIndex, List<CapturedFilter> filters)
            {
                while (_filtersBySystem.Count <= systemIndex)
                    _filtersBySystem.Add(null);
                if (filters.Count == 0)
                    return;
                var systemFilters = new EcsFilter[filters.Count];
                for (int i = 0; i < filters.Count; i++)
                    systemFilters[i] = filters[i].Filter;
                _filtersBySystem[systemIndex] = systemFilters;
            }

            public bool ShouldRun(int systemIndex)
            {
                var filters = _filtersBySystem[systemIndex];
                if (filters == null)
                    return true;
                for (int i = 0; i < filters.Length; i++)
                {
                    if (!filters[i].IsEmpty)
                        return true;
                }
                return false;
            }

            public void Dispose() => _filtersBySystem.Clear();
        }

        private sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
        {
            public static readonly ReferenceComparer<T> Instance = new();

            public bool Equals(T x, T y) => ReferenceEquals(x, y);
            public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
        }

        private readonly Dictionary<TGroup, GroupState> _groups;
        private readonly List<Registration> _registrations = new();
        // The batch systems of the group being ticked, and where each is registered.
        private readonly BatchGroup _batchGroup = new();
        private readonly List<EcsBatchSystem> _batchSystems = new();
        private readonly List<Registration> _batchRegistrations = new();
        private long[] _batchTicks = new long[4];
        private bool _disposed;

        public EcsWorld World { get; }
        public bool IsPaused { get; private set; }
        /// <summary>Accumulates each system's tick time in its registration.</summary>
        public bool Profile { get; set; }
        /// <summary>Stopwatch ticks spent in the sync points that end groups, while Profile is on.</summary>
        public long ProfiledGroupSyncTicks { get; private set; }
        /// <summary>Told around the tick of every system that ticks on the calling thread, while Profile is on: what times the GPU's part of a pass. Null: nothing is told.</summary>
        public SystemProbe Probe { get; set; }
        public IReadOnlyList<Registration> Registrations => _registrations;
        /// <summary>What PipelineAsset.Build, or the host's last switch, found odd in the order and let pass.</summary>
        public IReadOnlyList<OrderProblem> OrderWarnings { get; internal set; } = Array.Empty<OrderProblem>();
        private readonly List<string> _accessWarnings = new();
        /// <summary>What a checked build found odd in the declarations as systems were registered; empty in any other build.</summary>
        public IReadOnlyList<string> AccessWarnings => _accessWarnings;
#if PERFORMANCE_BENCHMARK
        public Action<TGroup, EcsSystem, long> SystemTicked;
#endif

        public EcsPipeline(EcsWorld world, params TGroup[] groups)
        {
            World = world ?? throw new ArgumentNullException(nameof(world));
#if CODEX_ACCESS_CHECKS
            _batchGroup.Checks = true;
#endif
            if (groups == null)
                throw new ArgumentNullException(nameof(groups));

            _groups = new Dictionary<TGroup, GroupState>(groups.Length);
            for (int i = 0; i < groups.Length; i++)
            {
                if (_groups.ContainsKey(groups[i]))
                    throw new ArgumentException($"Group '{groups[i]}' was supplied more than once.", nameof(groups));

                _groups.Add(groups[i], new GroupState());
            }
        }

        /// <summary>
        /// Opens a node: what is registered in the group until the matching EndGroup goes into it. Nodes nest. The name
        /// has no '/' and is used once among the nodes beside it.
        /// </summary>
        public Node BeginGroup(TGroup group, string name, bool active = true, bool nonPausable = false)
        {
            ThrowIfDisposed();
            var state = GetGroup(group);
            if (string.IsNullOrWhiteSpace(name) || name.Contains('/'))
                throw new ArgumentException($"'{name}' cannot name a group: a name is not empty and has no '/'.", nameof(name));
            if (state.Current.Child(name) is { } there)
                throw new InvalidOperationException($"Group '{group}' already has '{there.Path}'.");
            return state.Current = new Node(state.Registrations, state.Current, name, active, nonPausable);
        }

        /// <summary>Closes the node opened last in the group.</summary>
        public void EndGroup(TGroup group)
        {
            ThrowIfDisposed();
            var state = GetGroup(group);
            if (state.Current.Parent == null)
                throw new InvalidOperationException($"EndGroup of '{group}' without a BeginGroup.");
            state.Current = state.Current.Parent;
        }

        /// <summary>The node that holds all of a group.</summary>
        public Node Root(TGroup group)
        {
            ThrowIfDisposed();
            return GetGroup(group).Root;
        }

        /// <summary>The node at a path such as "Frame/Shadows", or null. A caller that needs it every tick keeps it.</summary>
        public Node Find(TGroup group, string path)
        {
            ThrowIfDisposed();
            if (path == null)
                throw new ArgumentNullException(nameof(path));
            var node = GetGroup(group).Root;
            if (path.Length == 0)
                return node;
            foreach (var name in path.Split('/'))
            {
                node = node.Child(name);
                if (node == null)
                    return null;
            }
            return node;
        }

        public Registration Register(
            TGroup group,
            Func<EcsWorld, EcsSystem> factory,
            bool active = true,
            bool nonPausable = false)
        {
            ThrowIfDisposed();
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));

            var state = GetGroup(group);
            var capturedFilters = new List<CapturedFilter>();
            var capturedFilterSet = new HashSet<EcsFilter>(ReferenceComparer<EcsFilter>.Instance);

            void CaptureFilter(EcsFilter filter, FilterMasks masks)
            {
                if (filter != null && capturedFilterSet.Add(filter))
                    capturedFilters.Add(new CapturedFilter(filter, masks));
            }

            EcsSystem system;
            World.FilterResolved += CaptureFilter;
#if CODEX_ACCESS_CHECKS
            var takenServices = new List<Type>();
            World.ServiceTaken += takenServices.Add;
#endif
            try
            {
                system = factory(World);
            }
            finally
            {
                World.FilterResolved -= CaptureFilter;
#if CODEX_ACCESS_CHECKS
                World.ServiceTaken -= takenServices.Add;
#endif
            }

            if (system == null)
                throw new InvalidOperationException("The system factory returned null.");

            var systemType = system.GetType();
            if (state.RegistrationsByType.ContainsKey(systemType) && systemType != typeof(SyncPointSystem))
                throw new InvalidOperationException(
                    $"System '{systemType.FullName}' is already registered in group '{group}'.");

            var filters = new EcsFilter[capturedFilters.Count];
            for (int i = 0; i < capturedFilters.Count; i++)
                filters[i] = capturedFilters[i].Filter;

            var registration = new Registration(system, state.Current, active, nonPausable, filters);
            system.Access?.IncludeOrder(PipelineOrder.FactsOf(system, null, 0, active));
#if CODEX_ACCESS_CHECKS
            CheckServices(system, takenServices);
#endif
            var systemIndex = state.Registrations.Count;
            state.Registrations.Add(registration);
            state.Current.Grow();
            state.RegistrationsByType.TryAdd(systemType, registration);
            state.Loop = GroupLoop.Unknown;
            state.Graph.AddSystem(systemIndex, capturedFilters);
            _registrations.Add(registration);
            return registration;
        }

#if CODEX_ACCESS_CHECKS
        // What a system does with a service it holds is not seen, so it is asked about where it takes it.
        private void CheckServices(EcsSystem system, List<Type> taken)
        {
            if (system.Access == null || AccessCheck.Undeclared(system, taken) is not { } service)
                return;
            string name = system.GetType().Name,
                said = $"{name} takes {service.Name} with world.Service and does not declare it: use ReadService or WriteService.";
            if (system.Access.IsDetached)
                throw new EcsAccessException(system.GetType(), service, AccessProblem.UndeclaredService, said);
            _accessWarnings.Add(said);
        }
#endif

        public Registration GetRegistration<TSystem>(TGroup group) where TSystem : EcsSystem
        {
            return GetRegistration(group, typeof(TSystem));
        }

        public Registration GetRegistration(TGroup group, Type systemType)
        {
            ThrowIfDisposed();
            if (systemType == null)
                throw new ArgumentNullException(nameof(systemType));

            var state = GetGroup(group);
            if (!state.RegistrationsByType.TryGetValue(systemType, out var registration))
                throw new KeyNotFoundException(
                    $"System '{systemType.FullName}' is not registered in group '{group}'.");

            return registration;
        }

        /// <summary>
        /// Adds what is wrong with the order of the groups' systems, by what the systems state (EcsSystem.Order). The
        /// groups are given in the order they tick and share their marks. A pipeline built from an asset is checked by
        /// Build; one filled by hand calls this after its last Register. `category` tells which category a group is,
        /// to find systems listed in one they are not for; null leaves that out.
        /// </summary>
        public void CheckOrder(List<OrderProblem> problems, Func<TGroup, ESystemCategory> category, params TGroup[] sequence)
        {
            ThrowIfDisposed();
            if (problems == null)
                throw new ArgumentNullException(nameof(problems));
            var facts = new List<OrderFacts>();
            foreach (var group in sequence)
                foreach (var registration in GetGroup(group).Registrations)
                    facts.Add(PipelineOrder.FactsOf(registration.System, registration.Parent.Path,
                        category != null ? category(group) : 0, registration.Runs));
            PipelineOrder.Check(facts, problems);
        }

        /// <summary>
        /// Initializes active systems in registration order. Initialization is deliberately
        /// not filter-pruned because it commonly creates the first matching entities.
        /// </summary>
        public void Initialize(TGroup group)
        {
            ThrowIfDisposed();
            var state = GetGroup(group);
            ThrowIfOpen(group, state);
            var registrations = state.Registrations;
            for (int i = 0; i < registrations.Count; i++)
            {
                var registration = registrations[i];
                if (!registration.Runs)
                    continue;

                World.Lock();
                try
                {
                    registration.System.Init(World);
                }
                finally
                {
                    World.Unlock();
                }
            }
        }

        /// <summary>
        /// Ticks runnable systems in registration order, whatever nodes they are in. A paused pipeline only ticks
        /// non-pausable systems unless force is true.
        /// A system that declares no component access is a sync point: every job on component data is finished
        /// and every command buffer played back before it is considered. A declaring system receives the unfinished
        /// jobs that conflict with it as its Dependency and may leave jobs running. The group ends with a
        /// sync point, so nothing runs across groups.
        /// Batch systems that stand next to each other run as one parallel group (see EcsBatchSystem), which is
        /// a sync point at its start and at its end.
        /// Batch systems that are Detached, and job systems (EcsJobSystem), are no sync points: each such group or system
        /// starts after the entries before it that it conflicts with and runs beside the others, on the calling thread
        /// when it is small. The result is that of running the list in order, whatever the number of threads. What one of
        /// them throws is thrown here by the next sync point; what stands between may have run by then.
        /// </summary>
        public void Tick(TGroup group, bool force = false)
        {
            ThrowIfDisposed();
            var state = GetGroup(group);
            TickNode(group, state, state.Root, force);
        }

        /// <summary>
        /// Ticks only the systems of one node of the group, under the same rules; it too ends with a sync point. A run of
        /// batch systems that goes past the node's border is cut there. A node that is off, or below one that is, runs nothing.
        /// </summary>
        public void Tick(TGroup group, Node node, bool force = false)
        {
            ThrowIfDisposed();
            if (node == null)
                throw new ArgumentNullException(nameof(node));
            var state = GetGroup(group);
            if (!ReferenceEquals(node.Registrations, state.Registrations))
                throw new ArgumentException($"'{node.Path}' is not a node of this pipeline's group '{group}'.", nameof(node));
            TickNode(group, state, node, force);
        }

        private void TickNode(TGroup group, GroupState state, Node node, bool force)
        {
            ThrowIfOpen(group, state);
            if (state.Loop != GroupLoop.Flat && Staged(state))
            {
                TickStages(group, state, node, force);
                return;
            }
            // (TickStages has this loop's branch for a plain system again: here nothing may be added to what each system costs)
            var world = World;

            try
            {
                for (int i = node.First; i < node.End; i++)
                {
                    var registration = state.Registrations[i];
                    if (!registration.Runs || (IsPaused && !force && !registration.RunsPaused))
                        continue;
                    var system = registration.System;
                    if (system is EcsBatchSystem)
                    {
                        i = TickBatchGroup(state, i, node.End, force);
                        continue;
                    }
                    var access = system.Access;
                    // Pending commands can change which filters match, so an exclusive system is gated after them.
                    if (access == null && world.NeedsSync)
                    {
                        var waited = Profile ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
                        world.Sync();
                        if (Profile)
                            registration.ProfiledSyncTicks += System.Diagnostics.Stopwatch.GetTimestamp() - waited;
                    }
                    if (!state.Graph.ShouldRun(i))
                        continue;
                    if (access != null && world.Jobs != null)
                        system.Dependency = world.Dependencies.Get(access);

                    long bytes = 0;
                    var started = Profile ? ProfileBegin(system, out bytes) : 0L;
#if PERFORMANCE_BENCHMARK
                    var benchmarkStart = SystemTicked != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
#endif
                    world.Lock();
                    try
                    {
#if CODEX_ACCESS_CHECKS
                        // (an exclusive system runs in whatever scope the pipeline is ticked in: none, as a rule)
                        var scope = access == null ? AccessCheck.Current : AccessCheck.Enter(world, system, ScopeKind.InTurn);
                        try { system.Tick(world); }
                        finally { AccessCheck.Leave(in scope); }
#else
                        system.Tick(world);
#endif
                    }
                    finally
                    {
                        // Unlock is the reactive flush boundary between systems. Filter
                        // emptiness changes raised during the flush dirty the graph before
                        // the next registration is considered.
                        world.Unlock();
                        if (access != null)
                        {
                            if (world.Jobs != null)
                                world.Dependencies.Add(access, system.Dependency);
                            system.Dependency = default;
                        }
                        if (Profile)
                            ProfileEnd(registration, started, bytes);
#if PERFORMANCE_BENCHMARK
                        SystemTicked?.Invoke(group, registration.System,
                            System.Diagnostics.Stopwatch.GetTimestamp() - benchmarkStart);
#endif
                    }
                }
            }
            finally
            {
                if (world.NeedsSync)
                {
                    var waited = Profile ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
                    world.Sync();
                    if (Profile)
                        ProfiledGroupSyncTicks += System.Diagnostics.Stopwatch.GetTimestamp() - waited;
                }
            }
        }

        // Runs the batch systems registered from `first` on, and before `end`, as one group and returns the index of the last.
        private int TickBatchGroup(GroupState state, int first, int end, bool force)
        {
            var world = World;
            int last = first;
            _batchSystems.Clear();
            _batchRegistrations.Clear();
            if (world.NeedsSync)
            {
                var waited = Profile ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
                world.Sync();
                if (Profile)
                    state.Registrations[first].ProfiledSyncTicks += System.Diagnostics.Stopwatch.GetTimestamp() - waited;
            }
            for (int i = first; i < end; i++)
            {
                var registration = state.Registrations[i];
                if (!(registration.System is EcsBatchSystem member) || i > first && !member.JoinsGroup)
                    break;
                last = i;
                if (!registration.Runs || (IsPaused && !force && !registration.RunsPaused) || !state.Graph.ShouldRun(i))
                    continue;
                _batchSystems.Add(member);
                _batchRegistrations.Add(registration);
            }
            if (_batchSystems.Count == 0)
                return last;
            long[] ticks = null;
            if (Profile)
            {
                if (_batchTicks.Length < _batchSystems.Count)
                    _batchTicks = new long[_batchSystems.Count];
                Array.Clear(_batchTicks, 0, _batchSystems.Count);
                ticks = _batchTicks;
            }
            try
            {
                _batchGroup.Run(world, _batchSystems, ticks);
            }
            finally
            {
                if (Profile)
                    for (int i = 0; i < _batchRegistrations.Count; i++)
                    {
                        _batchRegistrations[i].ProfiledTicks += ticks[i];
                        _batchRegistrations[i].ProfiledRuns++;
                    }
            }
            return last;
        }

        // (the probe's own work is not in what is measured; Profile may be switched off by the system itself: then nothing is added)
        private long ProfileBegin(EcsSystem system, out long bytes)
        {
            Probe?.Begin(system);
            bytes = GC.GetAllocatedBytesForCurrentThread();
            return System.Diagnostics.Stopwatch.GetTimestamp();
        }

        private void ProfileEnd(Registration registration, long started, long bytes)
        {
            if (started != 0)
            {
                registration.ProfiledTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
                registration.ProfiledBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
                registration.ProfiledRuns++;
                Probe?.End(registration.System);
            }
        }

        public void ResetProfile()
        {
            ProfiledGroupSyncTicks = 0;
            foreach (var state in _groups.Values)
                if (state.Plan != null)
                    state.Plan.Wall = state.Plan.Ticks = 0;
            for (int i = 0; i < _registrations.Count; i++)
            {
                _registrations[i].ProfiledTicks = 0;
                _registrations[i].ProfiledRuns = 0;
                _registrations[i].ProfiledSyncTicks = 0;
                _registrations[i].ProfiledBytes = 0;
            }
        }

        public void Pause()
        {
            ThrowIfDisposed();
            IsPaused = true;
        }

        public void Unpause()
        {
            ThrowIfDisposed();
            IsPaused = false;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            foreach (var state in _groups.Values)
                state.Dispose();

            Exception firstException = null;
            var disposedSystems = new HashSet<EcsSystem>(ReferenceComparer<EcsSystem>.Instance);
            for (int i = 0; i < _registrations.Count; i++)
            {
                var system = _registrations[i].System;
                if (!(system is IDisposable disposable) || !disposedSystems.Add(system))
                    continue;

                try
                {
                    disposable.Dispose();
                }
                catch (Exception exception)
                {
                    if (firstException == null)
                        firstException = exception;
                }
            }

            if (firstException != null)
                throw firstException;
        }

        private GroupState GetGroup(TGroup group)
        {
            if (!_groups.TryGetValue(group, out var state))
                throw new ArgumentOutOfRangeException(nameof(group), group, "The group is not part of this pipeline.");

            return state;
        }

        private static void ThrowIfOpen(TGroup group, GroupState state)
        {
            if (state.Current.Parent != null)
                throw new InvalidOperationException($"'{state.Current.Path}' of group '{group}' was begun and never ended (EndGroup).");
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(GetType().FullName);
        }
    }
}
