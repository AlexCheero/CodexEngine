namespace CodexECS
{
    /// <summary>
    /// A place in the list where every job is finished and every recorded command applied: a detached or job system after
    /// it sees what those before it recorded. It declares nothing and does nothing, which is what makes the pipeline
    /// synchronize before it. Unlike other systems it can stand in a category more than once.
    /// </summary>
    [System(ESystemCategory.Init | ESystemCategory.Update | ESystemCategory.LateUpdate | ESystemCategory.FixedUpdate |
            ESystemCategory.LateFixedUpdate | ESystemCategory.OnEnable | ESystemCategory.OnDisable |
            ESystemCategory.Reactive | ESystemCategory.Draw)]
    public sealed class SyncPointSystem : EcsSystem
    {
        public SyncPointSystem(EcsWorld world) { }
    }
}
