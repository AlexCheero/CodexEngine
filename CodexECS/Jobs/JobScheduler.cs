using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace CodexECS
{
    /// <summary>
    /// Work given to a JobScheduler. The default handle is already complete. A handle may be copied and kept after
    /// its job finished: the scheduler reuses the job object under a new version, and a handle of an earlier version
    /// reads as complete.
    /// </summary>
    public readonly struct JobHandle : IEquatable<JobHandle>
    {
        internal readonly JobScheduler.Job Job;
        internal readonly int Version;

        internal JobHandle(JobScheduler.Job job, int version)
        {
            Job = job;
            Version = version;
        }

        // State before version: a reused job gets its new version before its new state is released, so a state read
        // from a later use comes with that use's version (see JobScheduler.RentLocked).
        public bool IsCompleted => Job == null || Volatile.Read(ref Job.State) == JobScheduler.Done ||
                                   Volatile.Read(ref Job.Version) != Version;

        // Complete, with no failure that nobody was told of yet. The error is written before the state that reads Done, and
        // a failed job's object is not reused.
        internal bool IsSettled => IsCompleted &&
                                   (Job == null || Volatile.Read(ref Job.Version) != Version || Job.Error == null);

        /// <summary>Runs or waits for the job and everything it depends on, then rethrows its failure.</summary>
        public void Complete()
        {
            if (Job != null)
                Job.Owner.Complete(this);
        }

        public bool Equals(JobHandle other) => ReferenceEquals(Job, other.Job) && Version == other.Version;
        public override bool Equals(object obj) => obj is JobHandle other && Equals(other);
        public override int GetHashCode() => Job == null ? 0 : Job.GetHashCode() * 31 + Version;
    }

    /// <summary>
    /// Worker threads that run jobs in dependency order. A job is one call, or a range cut into batches that
    /// several threads share. Scheduling returns at once; a thread that completes a handle runs queued batches
    /// itself while it waits, so the scheduling thread is one of the workers.
    /// Batches of a range are fixed slices in index order, whatever thread runs them: a job that writes only
    /// what its own slice owns gives the same result on any number of threads.
    /// Workers inherit the constructing thread's execution context.
    /// Job objects are pooled: scheduling allocates nothing once the pool has grown to the most jobs unfinished or
    /// still held by a thread at one time (see RentLocked). A failed job is not reused.
    /// </summary>
    public sealed class JobScheduler : IDisposable
    {
        internal const int Waiting = 0, Ready = 1, Done = 2;

        internal sealed class Job
        {
            internal JobScheduler Owner;
            internal Action Single;
            internal Action<int, int> Range;
            internal Action<EcsFilter.Batch> Entities;
            internal EcsFilter Filter;
            internal int Count, Batches, PagesPerBatch;
            // Left to the workers by threads that wait for something else (ScheduleBackground).
            internal bool Background;
            // Claimed and finished batches; threads advance both without the gate.
            internal int NextBatch, Finished;
            // Unfinished dependencies and the jobs waiting on this one; both guarded by the gate.
            internal int Pending;
            internal readonly List<Job> Dependents = new List<Job>(2);
            internal int State;
            // Raised each time the object is reused; handles of an earlier use then read as complete.
            internal int Version;
            // Threads in RunBatches for this job: raised under the gate as a thread takes it, lowered (Interlocked)
            // at the thread's last touch.
            internal int Users;
            internal ExceptionDispatchInfo Error;
#if CODEX_ACCESS_CHECKS
            // What the code that scheduled it may touch, which is what the job may.
            internal AccessScope Scope;
#endif

            internal void Execute(int batch)
            {
                if (Range != null)
                    Range((int)((long)Count * batch / Batches), (int)((long)Count * (batch + 1) / Batches));
                else if (Entities != null)
                {
                    int first = batch * PagesPerBatch;
                    Entities(new EcsFilter.Batch(Filter, first, Math.Min(Count, first + PagesPerBatch), batch));
                }
                else
                    Single();
            }
        }

        [ThreadStatic] private static int _threadIndex;

        private readonly object _gate = new object();
        private readonly List<Job> _ready = new List<Job>(16);
        // Job objects to hand out, and finished ones not yet handed back; both guarded by the gate.
        private readonly List<Job> _free = new List<Job>(32);
        private readonly List<Job> _finished = new List<Job>(32);
        private readonly Thread[] _threads;
        private readonly SemaphoreSlim _wake = new SemaphoreSlim(0);
        private int _idle, _waiters, _outstanding;
        private ExceptionDispatchInfo _unobserved;
        private volatile bool _stopping;

        /// <summary>Threads that can run batches, counting the one that schedules and completes.</summary>
        public int ThreadCount => _threads.Length + 1;

        /// <summary>Zero on a thread that is not a worker, otherwise the worker's index below ThreadCount.</summary>
        public static int CurrentThreadIndex => _threadIndex;

        /// <summary>True while any scheduled job has not finished.</summary>
        public bool Busy => Volatile.Read(ref _outstanding) != 0;

        public JobScheduler(int maxThreads)
        {
            if (maxThreads < 1)
                throw new ArgumentOutOfRangeException(nameof(maxThreads));
            int helpers = Math.Min(maxThreads, Environment.ProcessorCount) - 1;
            _threads = new Thread[helpers];
            for (int i = 0; i < helpers; i++)
            {
                int index = i + 1;
                _threads[i] = new Thread(() => Work(index)) { IsBackground = true, Name = "Codex job " + index };
                _threads[i].Start();
            }
        }

        /// <summary>Schedules one call after dependsOn.</summary>
        public JobHandle Schedule(Action body, JobHandle dependsOn = default)
        {
            if (body == null)
                throw new ArgumentNullException(nameof(body));
            lock (_gate)
            {
                var job = RentLocked();
                job.Single = body;
                job.Batches = 1;
                return SubmitLocked(job, dependsOn, false);
            }
        }

        /// <summary>
        /// Schedules one long call the workers run beside everything else: a thread that waits for another job does
        /// not pick it up meanwhile, so it never lengthens that wait. Completing its own handle runs it there if no
        /// worker has begun it.
        /// </summary>
        public JobHandle ScheduleBackground(Action body, JobHandle dependsOn = default)
        {
            if (body == null)
                throw new ArgumentNullException(nameof(body));
            lock (_gate)
            {
                var job = RentLocked();
                job.Single = body;
                job.Batches = 1;
                job.Background = true;
                return SubmitLocked(job, dependsOn, false);
            }
        }

        /// <summary>
        /// Schedules body(start, end) over [0, count) in at most maxBatches slices of at least minimumPerBatch
        /// items. More batches than threads let threads that finish early take what is left.
        /// </summary>
        public JobHandle ScheduleRange(int count, int minimumPerBatch, Action<int, int> body, JobHandle dependsOn = default,
            int maxBatches = 0)
        {
            if (body == null)
                throw new ArgumentNullException(nameof(body));
            if (count < 0)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (minimumPerBatch < 1)
                throw new ArgumentOutOfRangeException(nameof(minimumPerBatch));
            if (count == 0)
                return dependsOn;
            if (maxBatches <= 0)
                maxBatches = ThreadCount * 4;
            int batches = Math.Max(1, Math.Min(count / minimumPerBatch, maxBatches));
            lock (_gate)
            {
                var job = RentLocked();
                job.Range = body;
                job.Count = count;
                job.Batches = batches;
                return SubmitLocked(job, dependsOn, false);
            }
        }

        internal JobHandle ScheduleEntities(EcsFilter filter, Action<EcsFilter.Batch> body, int pagesPerBatch, JobHandle dependsOn)
        {
            if (body == null)
                throw new ArgumentNullException(nameof(body));
            if (pagesPerBatch < 1)
                throw new ArgumentOutOfRangeException(nameof(pagesPerBatch));
            int pages = filter.World.PageCount;
            if (pages == 0)
                return dependsOn;
            lock (_gate)
            {
                var job = RentLocked();
                job.Entities = body;
                job.Filter = filter;
                job.Count = pages;
                job.PagesPerBatch = pagesPerBatch;
                job.Batches = (pages + pagesPerBatch - 1) / pagesPerBatch;
                return SubmitLocked(job, dependsOn, false);
            }
        }

        /// <summary>
        /// Runs body(start, end) over [0, count) on up to ThreadCount threads and returns when every slice has
        /// finished: one slice per thread, each at least minimumPerLane items. A failure is rethrown here.
        /// </summary>
        public void Run(int count, int minimumPerLane, Action<int, int> body)
        {
            if (body == null)
                throw new ArgumentNullException(nameof(body));
            if (count < 0)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (minimumPerLane < 1)
                throw new ArgumentOutOfRangeException(nameof(minimumPerLane));
            if (count == 0)
                return;
            int lanes = Math.Max(1, Math.Min(count / minimumPerLane, ThreadCount));
            if (lanes == 1)
            {
                body(0, count);
                return;
            }
            JobHandle handle;
            lock (_gate)
            {
                var job = RentLocked();
                job.Range = body;
                job.Count = count;
                job.Batches = lanes;
                handle = SubmitLocked(job, default, true);
            }
            Complete(handle);
        }

        /// <summary>A handle that completes when both do.</summary>
        public JobHandle Combine(JobHandle first, JobHandle second)
        {
            if (first.IsCompleted)
                return second;
            if (second.IsCompleted || first.Equals(second))
                return first;
            lock (_gate)
            {
                if (_stopping)
                    throw new ObjectDisposedException(nameof(JobScheduler));
                var job = RentLocked();
                var handle = new JobHandle(job, job.Version);
                Depend(job, first);
                Depend(job, second);
                _outstanding++;
                if (job.Pending == 0)
                    MakeReady(job, false);
                return handle;
            }
        }

        /// <summary>A handle that completes when all of them do.</summary>
        public JobHandle Combine(List<JobHandle> handles)
        {
            JobHandle only = default;
            int unfinished = 0;
            for (int i = 0; i < handles.Count; i++)
            {
                if (handles[i].IsCompleted || unfinished == 1 && handles[i].Equals(only))
                    continue;
                if (unfinished++ == 0)
                    only = handles[i];
            }
            if (unfinished <= 1)
                return only;
            lock (_gate)
            {
                if (_stopping)
                    throw new ObjectDisposedException(nameof(JobScheduler));
                var job = RentLocked();
                var handle = new JobHandle(job, job.Version);
                for (int i = 0; i < handles.Count; i++)
                    Depend(job, handles[i]);
                _outstanding++;
                if (job.Pending == 0)
                    MakeReady(job, false);
                return handle;
            }
        }

        // The gate is held. A handle of an earlier use of its job object is complete: nothing to wait for.
        private void Depend(Job job, JobHandle on)
        {
            var other = on.Job;
            if (other == null || other.Version != on.Version || other.State == Done)
                return;
            if (other.Owner != this)
                throw new InvalidOperationException("A job cannot depend on another scheduler's job.");
            other.Dependents.Add(job);
            job.Pending++;
        }

        // The gate is held. The handle takes the version first: a job with nothing to wait for may finish in here.
        private JobHandle SubmitLocked(Job job, JobHandle dependsOn, bool callerRuns)
        {
            if (_stopping)
            {
                job.Single = null;
                job.Range = null;
                job.Entities = null;
                job.Filter = null;
                job.Count = job.Batches = job.PagesPerBatch = 0;
                job.Background = false;
                _free.Add(job);
                throw new ObjectDisposedException(nameof(JobScheduler));
            }
#if CODEX_ACCESS_CHECKS
            job.Scope = AccessCheck.ForJob();
#endif
            var handle = new JobHandle(job, job.Version);
            _outstanding++;
            Depend(job, dependsOn);
            if (job.Pending == 0)
                MakeReady(job, callerRuns);
            return handle;
        }

        // The gate is held. A fresh or reused job object; allocates only while the pool is still growing.
        //
        // A finished job is reused once nothing but handles can reach it. Who can hold a Job object, and when:
        // - another job's Dependents list: only until that job is done (Finish walks and clears it before anything
        //   waiting on it can finish), and the ready queue: Finish takes the job out;
        // - a thread running its batches (RunBatches): from taking the job under the gate (TakeLocked, or Complete
        //   choosing the awaited job), where Users is raised, to its last touch of the job, where Users is lowered
        //   (Interlocked: a full fence after every access). The thread that finishes the last batch lowers it inside
        //   Finish, under the gate, so the job is free again by the time anyone waiting on it wakes up;
        // - a JobHandle: anywhere, for ever. A handle only reads State and Version without the gate; whatever acts on
        //   a handle (Depend, Complete) checks the version under the gate before it touches the job.
        // A done job with Users == 0, seen under the gate, so has no thread left in it, and none can come: it is out of
        // the queue, and taking a job happens under the gate. Reuse raises Version and then releases the new State
        // (Volatile.Write). A handle that reads a state of the later use (Volatile.Read: acquire) therefore reads the
        // new version and calls itself complete; one that reads the old state reads Done. Either way it is right: the
        // job it was made for has finished. The version would have to wrap around 2^32 uses for a kept handle to
        // alias a new job. Handles take the version before a job is made ready (SubmitLocked, Combine), never after it
        // may have finished.
        // A failed job is never reused: its handle keeps the failure for Complete to rethrow, as before pooling (the
        // error path may allocate).
        // The pool must hold the jobs unfinished at once plus the finished ones threads still hold: a thread lets go
        // a moment after the last batch it claimed, or later when the system suspends it there, at most one job per
        // thread outside nested Completes. So whenever the pool must grow it grows by a spare for each thread as
        // well: once it covers the most jobs in flight, a thread descheduled at a bad moment does not make it grow.
        private Job RentLocked()
        {
            if (_free.Count == 0)
                Recycle();
            int last = _free.Count - 1;
            if (last < 0)
            {
                for (int i = 0; i < ThreadCount; i++)
                    _free.Add(new Job { Owner = this });
                return new Job { Owner = this };
            }
            var job = _free[last];
            _free.RemoveAt(last);
            return job;
        }

        // The gate is held. Moves the finished jobs no thread holds to the free list.
        private void Recycle()
        {
            int kept = 0;
            for (int i = 0; i < _finished.Count; i++)
            {
                var job = _finished[i];
                if (Volatile.Read(ref job.Users) != 0)
                {
                    _finished[kept++] = job;
                    continue;
                }
                if (job.Error != null)
                    continue;
                job.Single = null;
                job.Range = null;
                job.Entities = null;
                job.Filter = null;
                job.Count = job.Batches = job.PagesPerBatch = 0;
                job.Background = false;
#if CODEX_ACCESS_CHECKS
                job.Scope = default;
#endif
                job.NextBatch = job.Finished = job.Pending = 0;
                job.Dependents.Clear();
                Volatile.Write(ref job.Version, job.Version + 1);
                Volatile.Write(ref job.State, Waiting);
                _free.Add(job);
            }
            _finished.RemoveRange(kept, _finished.Count - kept);
        }

        // The gate is held.
        private void MakeReady(Job job, bool callerRuns)
        {
            if (job.Batches == 0)
            {
                Finish(job, false);
                return;
            }
            Volatile.Write(ref job.State, Ready);
            _ready.Add(job);
            int wake = Math.Min(callerRuns ? job.Batches - 1 : job.Batches, Volatile.Read(ref _idle));
            if (wake > 0)
                _wake.Release(wake);
            if (_waiters > 0)
                Monitor.PulseAll(_gate);
        }

        // leaving: the calling thread ran the last batch and lets go of the job here, under the gate.
        private void Finish(Job job, bool leaving)
        {
            lock (_gate)
            {
                Volatile.Write(ref job.State, Done);
                if (job.Batches != 0)
                    _ready.Remove(job);
                _outstanding--;
                if (job.Error != null && _unobserved == null)
                    _unobserved = job.Error;
                // Nothing joins the list once the job is done; a dependent made ready here may finish at once and walk
                // its own list, never this one.
                var dependents = job.Dependents;
                for (int i = 0; i < dependents.Count; i++)
                    if (--dependents[i].Pending == 0)
                        MakeReady(dependents[i], false);
                dependents.Clear();
                _finished.Add(job);
                if (leaving)
                    Interlocked.Decrement(ref job.Users);
                if (_waiters > 0)
                    Monitor.PulseAll(_gate);
            }
        }

        // A job with batches nobody has claimed, or null; the caller is counted among its users and must pass it to
        // RunBatches. Exhausted jobs leave the queue here.
        private Job Take()
        {
            lock (_gate)
                return TakeLocked();
        }

        // The gate is held. Without background the jobs of ScheduleBackground stay in the queue for a worker.
        private Job TakeLocked(bool background = true)
        {
#if CODEX_ACCESS_CHECKS
            if (_fuzz != 0)
                return TakeAnyLocked(background);
#endif
            for (int i = 0; i < _ready.Count; i++)
            {
                var job = _ready[i];
                if (Volatile.Read(ref job.NextBatch) < job.Batches)
                {
                    if (job.Background && !background)
                        continue;
                    Interlocked.Increment(ref job.Users);
                    return job;
                }
                _ready.RemoveAt(i--);
            }
            return null;
        }

#if CODEX_ACCESS_CHECKS
        private uint _fuzz;
        [ThreadStatic] private static uint _yields;

        /// <summary>
        /// Not 0, in a checked build: the job a thread takes is a random one of those that are ready, not the first, and
        /// threads now and then give way before they claim a batch. What the declarations allow to overlap then does so in
        /// more ways. Unlike EcsPipeline.ShuffleSeed it does not repeat: it is for long runs. Set it while no job runs.
        /// </summary>
        public uint FuzzSeed
        {
            get => _fuzz;
            set => _fuzz = value;
        }

        // The gate is held. (The seed itself moves on; it cannot become 0.)
        private Job TakeAnyLocked(bool background)
        {
            Job chosen = null;
            uint seen = 0;
            for (int i = 0; i < _ready.Count; i++)
            {
                var job = _ready[i];
                if (Volatile.Read(ref job.NextBatch) >= job.Batches)
                    _ready.RemoveAt(i--);
                else if ((background || !job.Background) && StageEntry.Next(ref _fuzz) % ++seen == 0)
                    chosen = job;
            }
            if (chosen != null)
                Interlocked.Increment(ref chosen.Users);
            return chosen;
        }

        private void GiveWay()
        {
            if (_fuzz == 0)
                return;
            if (_yields == 0)
                _yields = (uint)(_threadIndex + 1) * 0x9E3779B9u;
            uint next = StageEntry.Next(ref _yields) % 16;
            if (next == 0)
                Thread.Sleep(0);
            else if (next < 4)
                Thread.SpinWait((int)next * 200);
        }
#endif

        // The calling thread is counted in job.Users; it touches the job no more once this returns.
        private void RunBatches(Job job)
        {
            while (true)
            {
                if (Volatile.Read(ref job.NextBatch) >= job.Batches)
                    break;
#if CODEX_ACCESS_CHECKS
                GiveWay();
#endif
                int batch = Interlocked.Increment(ref job.NextBatch) - 1;
                if (batch >= job.Batches)
                    break;
#if CODEX_ACCESS_CHECKS
                // (put back whatever was there: a thread that waits runs this in the middle of a system)
                var scope = AccessCheck.Enter(in job.Scope);
#endif
                try
                {
                    job.Execute(batch);
                }
                catch (Exception e)
                {
                    Interlocked.CompareExchange(ref job.Error, ExceptionDispatchInfo.Capture(e), null);
                }
#if CODEX_ACCESS_CHECKS
                AccessCheck.Leave(in scope);
#endif
                if (Interlocked.Increment(ref job.Finished) == job.Batches)
                {
                    Finish(job, true);
                    return;
                }
            }
            Interlocked.Decrement(ref job.Users);
        }

        private void Work(int index)
        {
            _threadIndex = index;
            while (true)
            {
                var job = Take();
                if (job != null)
                {
                    RunBatches(job);
                    continue;
                }
                if (_stopping)
                    return;
                // Announce idleness, then look again: a job queued in between is found here and one queued
                // afterwards releases the semaphore.
                Interlocked.Increment(ref _idle);
                job = Take();
                if (job == null && !_stopping)
                    _wake.Wait();
                Interlocked.Decrement(ref _idle);
                if (job != null)
                    RunBatches(job);
            }
        }

        internal void Complete(JobHandle handle)
        {
            var job = handle.Job;
            ExceptionDispatchInfo error;
            while (true)
            {
                Job run;
                lock (_gate)
                {
                    // The job object was reused since the handle was made: the handle's job finished without failing.
                    if (job.Version != handle.Version)
                        return;
                    if (job.State == Done)
                    {
                        error = job.Error;
                        if (error == null)
                            return;
                        if (_unobserved == error)
                            _unobserved = null;
                        job.Error = null;
                        break;
                    }
                    // The awaited job's own batches first, then whatever is queued: its dependencies may be there.
                    // A background job only while the awaited one still waits for something, which that may be.
                    if (job.State == Ready && Volatile.Read(ref job.NextBatch) < job.Batches)
                    {
                        run = job;
                        Interlocked.Increment(ref job.Users);
                    }
                    else
                        run = TakeLocked(job.State == Waiting || _threads.Length == 0);
                    if (run == null)
                    {
                        _waiters++;
                        Monitor.Wait(_gate);
                        _waiters--;
                        continue;
                    }
                }
                RunBatches(run);
            }
            error.Throw();
        }

        /// <summary>Runs or waits for every scheduled job, then rethrows the first failure nobody has seen.</summary>
        public void CompleteAll()
        {
            while (true)
            {
                Job job;
                lock (_gate)
                {
                    if (_outstanding == 0)
                        break;
                    job = TakeLocked();
                    if (job == null)
                    {
                        _waiters++;
                        Monitor.Wait(_gate);
                        _waiters--;
                        continue;
                    }
                }
                RunBatches(job);
            }
            if (_unobserved == null)
                return;
            ExceptionDispatchInfo error;
            lock (_gate)
            {
                error = _unobserved;
                _unobserved = null;
            }
            error?.Throw();
        }

        public void Dispose()
        {
            if (_stopping)
                return;
            try
            {
                CompleteAll();
            }
            finally
            {
                lock (_gate)
                    _stopping = true;
                if (_threads.Length > 0)
                    _wake.Release(_threads.Length);
                foreach (var thread in _threads)
                    thread.Join();
                _wake.Dispose();
            }
        }
    }
}
