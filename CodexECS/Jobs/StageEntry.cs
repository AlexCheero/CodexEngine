using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace CodexECS
{
    /// <summary>
    /// One entry of a pipeline's list that can run beside what follows it, a job system or a detached batch group, with
    /// what its jobs share. Made once with the pipeline and used every tick.
    /// Who touches what: the calling thread fills it (Clear, Take, Prepare) before it schedules a job of it and reads it
    /// again (Settle) after the sync point that finished them all; scheduling and completing go through the scheduler's
    /// lock, which publishes both. In between only its jobs touch it, and those of a group are chained: Begin, then the
    /// batches, then End. What several batches write at once is written with Interlocked.
    /// </summary>
    internal abstract class StageEntry
    {
        /// <summary>The registrations [First, End) of the group's list.</summary>
        public readonly int First, End;
        /// <summary>What its systems have together, those that sit a tick out included: it must not depend on a tick.</summary>
        public readonly ComponentAccess Access = new ComponentAccess();

        public EntityCommandBuffer Commands;
        /// <summary>Its systems are timed: for the profile, or to tell whether a small one is worth a job.</summary>
        public bool Timed;
        /// <summary>The times go into the registrations' profile.</summary>
        public bool Profiled;
        /// <summary>A running average of what it takes, in Stopwatch ticks. Kept only while it is small.</summary>
        public long Smoothed;

        protected EcsWorld World;
        private ExceptionDispatchInfo _error;

        protected StageEntry(int first, int end)
        {
            First = first;
            End = end;
        }

        public abstract EcsSystem System(int member);
        /// <summary>How many systems take part this tick, and which.</summary>
        public abstract int Count { get; }
        public abstract int Member(int index);
        public abstract void Clear();
        public abstract void Take(int member);
        /// <summary>One batch at most: whether it is worth another thread depends on the time it takes.</summary>
        public abstract bool Small { get; }
        public virtual void Prepare(EcsWorld world) => World = world;

        /// <summary>On the calling thread, all of it. With a random number other than 0 its batches run in an order made from it.</summary>
        public abstract void RunInline(ref uint random);
        /// <summary>As jobs after `after`; returns the last.</summary>
        public abstract JobHandle Schedule(JobScheduler jobs, JobHandle after);

        /// <summary>Stopwatch ticks of one that took part, after the run.</summary>
        public abstract long Ticks(int index);

        // Its jobs never fail in the scheduler's eyes: the failure waits here for the sync point, whichever of them it was.
        protected void Fail(Exception exception) => Interlocked.CompareExchange(ref _error, ExceptionDispatchInfo.Capture(exception), null);
        protected bool Failed => Volatile.Read(ref _error) != null;

        /// <summary>After its jobs: returns what they threw, or null, and lets go of what the tick lent it.</summary>
        public ExceptionDispatchInfo Settle()
        {
            if (Timed && Small)
            {
                long spent = 0;
                for (int i = 0; i < Count; i++) spent += Ticks(i);
                Smoothed += (spent - Smoothed) / 8;
            }
            Commands = null;
            var error = _error;
            _error = null;
            return error;
        }

        /// <summary>The next of a row of random numbers; it is never 0 when it did not start at 0.</summary>
        public static uint Next(ref uint random)
        {
            random ^= random << 13;
            random ^= random >> 17;
            random ^= random << 5;
            return random;
        }
    }

    /// <summary>A job system in its place in the list.</summary>
    internal sealed class JobEntry : StageEntry
    {
        private readonly EcsJobSystem _system;
        private readonly Action _run;
        private bool _taken;
        private long _spent;

        public JobEntry(EcsJobSystem system, int at) : base(at, at + 1)
        {
            _system = system;
            _run = Run;
            Access.Include(system.Access);
        }

        public override EcsSystem System(int member) => _system;
        public override int Count => _taken ? 1 : 0;
        public override int Member(int index) => 0;
        public override void Clear() => _taken = false;
        public override void Take(int member) => _taken = true;
        public override bool Small => true;
        public override long Ticks(int index) => _spent;
        public override void RunInline(ref uint random) => Run();
        public override JobHandle Schedule(JobScheduler jobs, JobHandle after) => jobs.Schedule(_run, after);

        private void Run()
        {
            long started = Timed ? Stopwatch.GetTimestamp() : 0;
#if CODEX_ACCESS_CHECKS
            var scope = AccessCheck.Enter(World, _system, ScopeKind.Job);
#endif
            try
            {
                _system.RunJob(Commands);
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
#if CODEX_ACCESS_CHECKS
            AccessCheck.Leave(in scope);
#endif
            if (Timed) _spent = Stopwatch.GetTimestamp() - started;
        }
    }

    /// <summary>
    /// Neighbouring detached batch systems: as BatchGroup, with Begin and End as jobs too, and nothing applied or waited
    /// for in between. One for each group of the list, as two can be running at once.
    /// </summary>
    internal sealed class DetachedGroup : StageEntry
    {
        private readonly EcsBatchSystem[] _members;
        // Whether a member has a Begin or an End of its own: a group without one is spared that job.
        private readonly bool[] _begins, _ends;
        private readonly int[] _running;
        // By place in _running: whether Begin let it take part, and its time in Begin and End and in the batches.
        private readonly bool[] _takesPart;
        private readonly long[] _edge, _spent;
        private readonly Action _begin, _end;
        private readonly Action<int, int> _batches;
        private int[] _order = Array.Empty<int>();
        private int _count, _pages, _pagesPerBatch, _batchCount;
        // From the first batch begun to the last one done.
        private long _batchesFrom, _batchesTo;

        public DetachedGroup(List<EcsBatchSystem> members, int first) : base(first, first + members.Count)
        {
            _members = members.ToArray();
            int count = _members.Length;
            _begins = new bool[count];
            _ends = new bool[count];
            _running = new int[count];
            _takesPart = new bool[count];
            _edge = new long[count];
            _spent = new long[count];
            for (int i = 0; i < count; i++)
            {
                var type = _members[i].GetType();
                _begins[i] = Overrides(type, nameof(EcsBatchSystem.Begin));
                _ends[i] = Overrides(type, nameof(EcsBatchSystem.End));
                Access.Include(_members[i].Access);
            }
            _begin = Begin;
            _end = EndAll;
            _batches = Batches;
        }

        private static bool Overrides(Type type, string method) =>
            type.GetMethod(method, new[] { typeof(EcsWorld) })?.DeclaringType != typeof(EcsBatchSystem);

        public override EcsSystem System(int member) => _members[member];
        public override int Count => _count;
        public override int Member(int index) => _running[index];
        public override void Clear() => _count = 0;
        public override void Take(int member) => _running[_count++] = member;
        public override bool Small => _batchCount <= 1;

        // The pages cannot change before the next sync point, and the number of batches never asks how many threads there are.
        public override void Prepare(EcsWorld world)
        {
            base.Prepare(world);
            _pages = world.PageCount;
            _pagesPerBatch = Math.Max(1, _members[_running[0]].PagesPerBatch);
            _batchCount = (_pages + _pagesPerBatch - 1) / _pagesPerBatch;
            _batchesFrom = _batchesTo = 0;
            for (int i = 0; i < _count; i++)
            {
                _takesPart[i] = true;
                _edge[i] = _spent[i] = 0;
            }
        }

        public override void RunInline(ref uint random)
        {
            Begin();
            if (random == 0)
                Batches(0, _batchCount);
            else
            {
                if (_order.Length < _batchCount) _order = new int[Math.Max(_batchCount, _order.Length * 2)];
                for (int i = 0; i < _batchCount; i++)
                {
                    int at = (int)(Next(ref random) % (uint)(i + 1));
                    _order[i] = _order[at];
                    _order[at] = i;
                }
                for (int i = 0; i < _batchCount; i++) Batches(_order[i], _order[i] + 1);
            }
            EndAll();
        }

        public override JobHandle Schedule(JobScheduler jobs, JobHandle after)
        {
            bool begins = false, ends = false;
            for (int i = 0; i < _count; i++)
            {
                begins |= _begins[_running[i]];
                ends |= _ends[_running[i]];
            }
            if (begins) after = jobs.Schedule(_begin, after);
            // (a batch a slice, so that a thread that finishes early takes what is left)
            after = jobs.ScheduleRange(_batchCount, 1, _batches, after, _batchCount);
            return ends ? jobs.Schedule(_end, after) : after;
        }

        private void Begin()
        {
            try
            {
                for (int i = 0; i < _count; i++)
                {
                    var member = _members[_running[i]];
                    long started = Timed ? Stopwatch.GetTimestamp() : 0;
#if CODEX_ACCESS_CHECKS
                    var scope = AccessCheck.Enter(World, member, ScopeKind.GroupEdge);
                    try { _takesPart[i] = member.Begin(World); }
                    finally { AccessCheck.Leave(in scope); }
#else
                    _takesPart[i] = member.Begin(World);
#endif
                    if (Timed) _edge[i] += Stopwatch.GetTimestamp() - started;
                }
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
        }

        private void Batches(int first, int end)
        {
            if (Timed) Interlocked.CompareExchange(ref _batchesFrom, Stopwatch.GetTimestamp(), 0);
            try
            {
                for (int batch = first; batch < end; batch++)
                {
                    // (what failed is not carried further: the batches of other threads stop at their next)
                    if (Failed) return;
                    int firstPage = batch * _pagesPerBatch, endPage = Math.Min(_pages, firstPage + _pagesPerBatch);
                    for (int i = 0; i < _count; i++)
                    {
                        if (!_takesPart[i]) continue;
                        var member = _members[_running[i]];
                        long started = Timed ? Stopwatch.GetTimestamp() : 0;
#if CODEX_ACCESS_CHECKS
                        var scope = AccessCheck.Enter(new AccessScope
                        {
                            World = World, System = member, Access = member.Access, Kind = ScopeKind.Batch,
                            FirstId = firstPage << Layout.PageShift, EndId = endPage << Layout.PageShift, Group = Access
                        });
                        try { member.Run(new EcsFilter.Batch(member.Entities, firstPage, endPage, batch), Commands); }
                        finally { AccessCheck.Leave(in scope); }
#else
                        member.Run(new EcsFilter.Batch(member.Entities, firstPage, endPage, batch), Commands);
#endif
                        if (Timed) Interlocked.Add(ref _spent[i], Stopwatch.GetTimestamp() - started);
                    }
                }
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
            if (!Timed) return;
            long now = Stopwatch.GetTimestamp(), last = Volatile.Read(ref _batchesTo);
            while (last < now)
            {
                long seen = Interlocked.CompareExchange(ref _batchesTo, now, last);
                if (seen == last) return;
                last = seen;
            }
        }

        private void EndAll()
        {
            if (Failed) return;
            try
            {
                for (int i = 0; i < _count; i++)
                {
                    if (!_takesPart[i]) continue;
                    var member = _members[_running[i]];
                    long started = Timed ? Stopwatch.GetTimestamp() : 0;
#if CODEX_ACCESS_CHECKS
                    var scope = AccessCheck.Enter(World, member, ScopeKind.GroupEdge);
                    try { member.End(World); }
                    finally { AccessCheck.Leave(in scope); }
#else
                    member.End(World);
#endif
                    if (Timed) _edge[i] += Stopwatch.GetTimestamp() - started;
                }
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
        }

        // Its own Begin and End, and of the time the batches took the share of processor time it had in them.
        public override long Ticks(int index)
        {
            long all = 0;
            for (int i = 0; i < _count; i++) all += _spent[i];
            return _edge[index] + (all > 0 ? (long)((double)Math.Max(0, _batchesTo - _batchesFrom) * _spent[index] / all) : 0);
        }
    }
}
