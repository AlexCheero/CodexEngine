
namespace CodexECS
{
    //TODO: add check that Includes and Excludes doesn't intersects
    public abstract class EcsSystem
    {
        protected static int Id<T>() => ComponentMeta<T>.Id;

        public virtual void Init(EcsWorld world) { }
        public virtual void Tick(EcsWorld world) { }

        // Jobs. A system that declares nothing is exclusive: the pipeline finishes every job and plays back
        // every command buffer before it ticks, and it may touch anything.
        // A system that declares what it reads and writes ticks while jobs on other data are still running, and
        // may leave its own jobs running. In exchange it must
        //  - schedule with Dependency and store the handle of what it scheduled back into Dependency;
        //  - call CompleteDependency before touching the declared components on the owning thread;
        //  - record structural changes in a command buffer instead of making them.
        // Registering completes the declaration: with the system itself and what it states about its order
        // (ComponentAccess.IncludeOrder).
        internal ComponentAccess Access;

        /// <summary>Starts or extends this system's declaration. Call from the constructor.</summary>
        protected ComponentAccess Declare() => Access ??= new ComponentAccess();

        // Access by construction: a system gets what it touches from the call that declares it, so the declaration cannot
        // leave out what the code uses. All of these are for the constructor.

        /// <summary>Declares that the system reads T and gives the components to read.</summary>
        protected ComponentsReader<T> Read<T>(EcsWorld world)
        {
            ThrowIfTag<T>("Read");
            Declare().Read<T>();
            return world.GetComponentsReader<T>();
        }

        /// <summary>Declares that the system writes T (or reads and writes it) and gives the components.</summary>
        protected ComponentsPool<T> Write<T>(EcsWorld world)
        {
            ThrowIfTag<T>("Write");
            Declare().Write<T>();
            return world.GetComponentsPool<T>();
        }

        /// <summary>
        /// Declares that the system reads the service and fetches it. That it only reads it is the system's promise:
        /// nothing checks what is done to the object.
        /// </summary>
        protected T ReadService<T>(EcsWorld world) where T : class
        {
            Declare().ReadResource<T>();
            return world.Service<T>();
        }

        /// <summary>Declares that the system changes the service, or uses scratch it keeps, and fetches it.</summary>
        protected T WriteService<T>(EcsWorld world) where T : class
        {
            Declare().WriteResource<T>();
            return world.Service<T>();
        }

        private void ThrowIfTag<T>(string call)
        {
            if (ComponentMeta<T>.IsTag)
                throw new EcsException($"{GetType().Name}: {call}<{typeof(T).Name}> has nothing to give, {typeof(T).Name} is a tag. " +
                                       "Which entities have it cannot change under a declaring system: that needs no declaration.");
        }

        internal SystemOrder Ordering;

        /// <summary>
        /// Starts or extends what this system states about its place in the tick: what must have happened before it and
        /// what it makes. Call from the constructor; it is checked when the pipeline is made and costs a tick nothing.
        /// </summary>
        protected SystemOrder Order() => Ordering ??= new SystemOrder();

        /// <summary>
        /// Before Tick: the unfinished jobs of earlier systems that conflict with this system's declaration.
        /// After Tick: the jobs this system left running, which later systems that conflict will wait for.
        /// </summary>
        protected internal JobHandle Dependency { get; set; }

        /// <summary>Finishes the jobs this system must wait for and clears Dependency.</summary>
        protected void CompleteDependency()
        {
            Dependency.Complete();
            Dependency = default;
        }
    }
}
