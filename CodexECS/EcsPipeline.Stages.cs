using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace CodexECS
{
    // The tick of a group that has detached batch systems or job systems. The list and the declarations alone fix the sync
    // points: before an exclusive system, before and after a batch group that is not detached, at the end. Between two of
    // them (a stage) no entity is made or deleted and no component added or removed, so what does not conflict can overlap
    // in any way and the world after the stage is that of running it in list order on one thread.
    public sealed partial class EcsPipeline<TGroup>
    {
        private enum GroupLoop : byte { Unknown, Flat, Staged }

        /// <summary>What a group that ticks in stages knows about its list. Made again when a system was registered.</summary>
        private sealed class StagePlan
        {
            /// <summary>By place in the list: the job system or detached group it belongs to, or null.</summary>
            public StageEntry[] Entries;
            /// <summary>By place in the list, for batch systems that are not detached: where such systems stop following each other.</summary>
            public int[] BatchEnd;
            /// <summary>Stopwatch ticks of the ticks since the last ResetProfile, and how many there were.</summary>
            public long Wall;
            public int Ticks;
        }

        // The entries begun since the last sync point, in list order, with the group they are in.
        private readonly List<StageEntry> _inFlight = new();
        private List<Registration> _inFlightOf;

        /// <summary>
        /// Everything runs on the calling thread, in list order, with the same sync points and so the same result: what
        /// would be a job of a detached group or job system runs at its turn. Batch groups that are not detached keep
        /// using the world's threads.
        /// </summary>
        public bool Sequential { get; set; }

        /// <summary>
        /// Stopwatch ticks. A job system, or a detached group of one batch, that takes less than this on average runs on the
        /// calling thread: handing it over would cost as much. 20 microseconds; 0 schedules whatever can be. It cannot
        /// change a result.
        /// </summary>
        public long InlineBelow { get; set; } = Math.Max(1, Stopwatch.Frequency / 50_000);

        /// <summary>The group has a detached batch system or a job system, so parts of it can run beside each other.</summary>
        public bool RunsStages(TGroup group) => Staged(GetGroup(group));

        // Says no to a declaration that cannot be meant, before the system is in the list.
        private static SystemKind KindOf(EcsSystem system)
        {
            var access = system.Access;
            string name = system.GetType().Name;
            if (system is EcsJobSystem)
                return access != null ? SystemKind.Job : throw new InvalidOperationException(
                    $"{name} is an EcsJobSystem and declares nothing: another thread runs it beside others, so it has to say what it touches (Read, Write, ReadService, WriteService or Declare in the constructor).");
            bool detached = access != null && access.IsDetached;
            if (system is EcsBatchSystem)
            {
                if (detached && access.IsEmpty && !access.IsNothing)
                    throw new InvalidOperationException(
                        $"{name} is detached and declares nothing that it reads or writes. If it really touches no component and no service, say so: Declare().Detached().Nothing().");
                return detached ? SystemKind.DetachedBatch : SystemKind.Batch;
            }
            if (detached)
                throw new InvalidOperationException(
                    $"{name} says Detached and is neither an EcsBatchSystem nor an EcsJobSystem: a plain system ticks on the calling thread.");
            return access != null ? SystemKind.InTurn : SystemKind.Exclusive;
        }

        private static bool Staged(GroupState state)
        {
            if (state.Loop == GroupLoop.Unknown)
                Plan(state);
            return state.Loop == GroupLoop.Staged;
        }

        private static void Plan(GroupState state)
        {
            var list = state.Registrations;
            state.Loop = GroupLoop.Flat;
            state.Plan = null;
            if (!list.Exists(static registration => registration.Kind >= SystemKind.DetachedBatch))
                return;
            var plan = new StagePlan { Entries = new StageEntry[list.Count], BatchEnd = new int[list.Count] };
            var members = new List<EcsBatchSystem>();
            for (int i = 0; i < list.Count;)
            {
                int end = i + 1;
                switch (list[i].Kind)
                {
                    case SystemKind.Job:
                        plan.Entries[i] = new JobEntry((EcsJobSystem)list[i].System, i);
                        break;
                    case SystemKind.Batch:
                        // (whether they join each other is asked as they tick)
                        while (end < list.Count && list[end].Kind == SystemKind.Batch) end++;
                        for (int k = i; k < end; k++) plan.BatchEnd[k] = end;
                        break;
                    case SystemKind.DetachedBatch:
                        while (end < list.Count && list[end].Kind == SystemKind.DetachedBatch && ((EcsBatchSystem)list[end].System).JoinsGroup) end++;
                        members.Clear();
                        for (int k = i; k < end; k++) members.Add((EcsBatchSystem)list[k].System);
                        var group = new DetachedGroup(members, i);
                        for (int k = i; k < end; k++) plan.Entries[k] = group;
                        break;
                }
                i = end;
            }
            state.Plan = plan;
            state.Loop = GroupLoop.Staged;
        }

        private void TickStages(TGroup group, GroupState state, Node node, bool force)
        {
            var world = World;
            var plan = state.Plan;
            var list = state.Registrations;
            long began = Profile ? Stopwatch.GetTimestamp() : 0;
            StartShuffle();
            try
            {
                // (what is registered meanwhile ticks from the next time on: the plan does not have it)
                for (int i = node.First, last = node.End; i < last; i++)
                {
                    if (plan.Entries[i] is { } entry)
                    {
                        int end = Math.Min(entry.End, last);
                        Begin(group, state, entry, i, end, force);
                        i = end - 1;
                        continue;
                    }
                    var registration = list[i];
                    if (!registration.Runs || (IsPaused && !force && !registration.RunsPaused))
                        continue;
                    var system = registration.System;
                    if (registration.Kind == SystemKind.Batch)
                    {
                        SyncPoint(registration);
                        i = TickBatchGroup(state, i, Math.Min(plan.BatchEnd[i], last), force);
                        continue;
                    }
                    var access = system.Access;
                    if (access == null)
                        SyncPoint(registration);
                    if (!state.Graph.ShouldRun(i))
                        continue;
                    if (access != null)
                    {
                        RunHeld(access);
                        if (world.Jobs != null)
                            system.Dependency = world.Dependencies.Get(access);
                    }
                    TickInTurn(group, registration, access);
                }
            }
            finally
            {
                try { SyncPoint(null); }
                finally
                {
                    if (Profile)
                    {
                        plan.Wall += Stopwatch.GetTimestamp() - began;
                        plan.Ticks++;
                    }
                }
            }
        }

        // One plain system, as the loop of a group without stages runs it.
        private void TickInTurn(TGroup group, Registration registration, ComponentAccess access)
        {
            var world = World;
            var system = registration.System;
            long started = Profile ? Stopwatch.GetTimestamp() : 0;
#if PERFORMANCE_BENCHMARK
            var benchmarkStart = SystemTicked != null ? Stopwatch.GetTimestamp() : 0L;
#endif
            world.Lock();
            try
            {
#if CODEX_ACCESS_CHECKS
                var scope = access == null ? AccessCheck.Current : AccessCheck.Enter(world, system, ScopeKind.InTurn);
                try { system.Tick(world); }
                finally { AccessCheck.Leave(in scope); }
#else
                system.Tick(world);
#endif
            }
            finally
            {
                world.Unlock();
                if (access != null)
                {
                    if (world.Jobs != null)
                        world.Dependencies.Add(access, system.Dependency);
                    system.Dependency = default;
                }
                if (Profile)
                {
                    registration.ProfiledTicks += Stopwatch.GetTimestamp() - started;
                    registration.ProfiledRuns++;
                }
#if PERFORMANCE_BENCHMARK
                SystemTicked?.Invoke(group, system, Stopwatch.GetTimestamp() - benchmarkStart);
#endif
            }
        }

        // A job system or detached group at its turn: its members that run in [first, end) of the list are gathered, its
        // commands get their place, and it runs here or becomes jobs behind what it conflicts with.
        private void Begin(TGroup group, GroupState state, StageEntry entry, int first, int end, bool force)
        {
            var world = World;
            bool sequential = Sequential;
            entry.Clear();
            for (int i = first; i < end; i++)
            {
                var registration = state.Registrations[i];
                // (nothing can change what a filter matches before the next sync point: asked now or by the job, it is the same)
                if (!registration.Runs || (IsPaused && !force && !registration.RunsPaused) || !state.Graph.ShouldRun(i))
                    continue;
                entry.Take(i - entry.First);
                sequential |= registration.Parent.RunsSequential;
            }
            if (entry.Count == 0)
                return;
            entry.Prepare(world);
            entry.Commands = world.CreateCommandBuffer();
            entry.Profiled = Profile;
            entry.Timed = entry.Profiled || entry.Small;
#if PERFORMANCE_BENCHMARK
            entry.Timed |= SystemTicked != null;
            _inFlightGroup = group;
#endif
            // (an exclusive system may have ticked another group since the last)
            _inFlightOf = state.Registrations;
            _inFlight.Add(entry);
            var jobs = world.Jobs;
            var dependency = jobs != null ? world.Dependencies.Get(entry.Access) : default;
            if (jobs != null && !sequential && !(entry.Small && entry.Smoothed < InlineBelow))
            {
                RunHeld(entry.Access);
                world.Dependencies.Add(entry.Access, entry.Schedule(jobs, dependency));
                return;
            }
            dependency.Complete();
            if (_shuffle != 0 && (jobs == null || sequential))
            {
                _held.Add(entry);
                return;
            }
            RunHeld(entry.Access);
            uint inOrder = 0;
            entry.RunInline(ref inOrder);
        }

        // Ends the stage: whatever is still running or held is finished, its times are kept, what it threw is thrown here
        // (the first in list order, before what other jobs threw), and the commands are applied. `before` is the entry that
        // needs it, null at the end of the group.
        private void SyncPoint(Registration before)
        {
            var world = World;
            if (_inFlight.Count == 0 && !world.NeedsSync)
                return;
            long waited = Profile ? Stopwatch.GetTimestamp() : 0;
            RunHeld(null);
            ExceptionDispatchInfo failure = null, other = null;
            try { world.Dependencies.CompleteAll(); }
            catch (Exception exception) { other = ExceptionDispatchInfo.Capture(exception); }
            for (int i = 0; i < _inFlight.Count; i++)
            {
                var entry = _inFlight[i];
                var thrown = entry.Settle();
                failure ??= thrown;
                if (!entry.Timed)
                    continue;
                for (int k = 0; k < entry.Count; k++)
                {
                    var registration = _inFlightOf[entry.First + entry.Member(k)];
                    if (entry.Profiled)
                    {
                        registration.ProfiledTicks += entry.Ticks(k);
                        registration.ProfiledRuns++;
                    }
#if PERFORMANCE_BENCHMARK
                    SystemTicked?.Invoke(_inFlightGroup, registration.System, entry.Ticks(k));
#endif
                }
            }
            _inFlight.Clear();
            failure ??= other;
            // (a failure in the middle still applies the commands at the end of the group, which comes here again)
            if (failure != null && before != null)
                failure.Throw();
            try { world.Sync(); }
            finally
            {
                if (Profile)
                {
                    long spent = Stopwatch.GetTimestamp() - waited;
                    if (before != null) before.ProfiledSyncTicks += spent;
                    else ProfiledGroupSyncTicks += spent;
                }
                failure?.Throw();
            }
        }
#if PERFORMANCE_BENCHMARK
        private TGroup _inFlightGroup;
#endif
    }
}
