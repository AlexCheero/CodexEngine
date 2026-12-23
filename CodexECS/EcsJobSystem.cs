namespace CodexECS
{
    /// <summary>
    /// A system whose tick is one job: it runs on whichever thread is free, after the entries of the pipeline before it
    /// that it conflicts with, and beside the others. What it touches comes from its declaration, which it must have
    /// (Declare, or Read, Write, ReadService and WriteService in the constructor). It is for work over many entities in
    /// one pass, or none, that another thread can take: work that each entity does by itself is an EcsBatchSystem.
    /// </summary>
    public abstract class EcsJobSystem : EcsSystem
    {
        /// <summary>
        /// On any thread. Iterate filters with filter.All and change structure only through the commands, which the next
        /// sync point applies. A job of its own (world.Jobs.ScheduleRange) must be complete before this returns.
        /// </summary>
        protected abstract void Run(EntityCommandBuffer commands);

        internal void RunJob(EntityCommandBuffer commands) => Run(commands);

        /// <summary>Outside a pipeline: runs on the calling thread and applies its commands. The world's jobs must be finished.</summary>
        public sealed override void Tick(EcsWorld world)
        {
            Run(world.CreateCommandBuffer());
            world.Sync();
        }
    }

    /// <summary>How a pipeline runs a system.</summary>
    public enum SystemKind
    {
        /// <summary>Declares nothing: every job is finished and every command applied before it ticks on the calling thread.</summary>
        Exclusive,
        /// <summary>Declares its access: ticks on the calling thread in its turn, beside running jobs it does not conflict with.</summary>
        InTurn,
        /// <summary>A batch system: with its neighbours one parallel group that the pipeline waits for.</summary>
        Batch,
        /// <summary>A batch system that declares its access and is Detached: its group runs beside what follows it.</summary>
        DetachedBatch,
        /// <summary>An EcsJobSystem: one job beside what follows it.</summary>
        Job,
    }
}
