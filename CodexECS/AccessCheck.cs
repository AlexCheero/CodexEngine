using System;
using System.Collections.Generic;

namespace CodexECS
{
    /// <summary>What a system did that it did not declare, or that it may not do where it did it.</summary>
    public enum AccessProblem
    {
        /// <summary>It took a writable reference to a component it does not declare to write.</summary>
        UndeclaredWrite,
        /// <summary>It read a component it does not declare.</summary>
        UndeclaredRead,
        /// <summary>A batch took a writable reference to a component of an entity that is not its own.</summary>
        OtherEntityWrite,
        /// <summary>A batch read a component of another entity that the systems of its group write.</summary>
        OtherEntityRead,
        /// <summary>It created or deleted an entity, added or removed a component or made a sync point.</summary>
        StructuralChange,
        /// <summary>On a worker's code path, it used what only the world's owning thread may: a filter's foreach, the world's lock.</summary>
        OwningThreadOnly,
        /// <summary>It took a command buffer of its own where it is given one.</summary>
        CommandBuffer,
        /// <summary>It fetched a service it does not declare.</summary>
        UndeclaredService,
        /// <summary>It touched a component before the jobs it has to wait for were finished.</summary>
        UnfinishedDependency,
    }

    /// <summary>
    /// A system broke its own declaration. Thrown only by a checked build (the Checked configuration, symbol
    /// CODEX_ACCESS_CHECKS), on the first tick that does it, whatever the number of threads.
    /// </summary>
    public sealed class EcsAccessException : EcsException
    {
        public Type System { get; }
        /// <summary>The component or service it is about, or null.</summary>
        public Type Subject { get; }
        public AccessProblem Problem { get; }

        public EcsAccessException(Type system, Type subject, AccessProblem problem, string message) : base(message)
        {
            System = system;
            Subject = subject;
            Problem = problem;
        }
    }

#if CODEX_ACCESS_CHECKS
    internal enum ScopeKind : byte
    {
        /// <summary>A plain system's Tick, on the owning thread.</summary>
        InTurn,
        /// <summary>A batch of a group.</summary>
        Batch,
        /// <summary>Begin or End of a group's member.</summary>
        GroupEdge,
        /// <summary>A job system, or a job that a declaring system scheduled.</summary>
        Job,
    }

    /// <summary>What the code now running on a thread may touch. With no system: anything (setup, an exclusive system, a game's own loop).</summary>
    internal struct AccessScope
    {
        public EcsWorld World;
        public EcsSystem System;
        public ComponentAccess Access;
        public ScopeKind Kind;
        /// <summary>Batch: the ids [FirstId, EndId) are its own.</summary>
        public int FirstId, EndId;
        /// <summary>Batch: what the members of the group have together.</summary>
        public ComponentAccess Group;
    }

    /// <summary>
    /// The trap: component access, structural changes, locks and service lookups ask here whether the running system
    /// declared what it does. A scope is entered around the code of a declaring system and what was there before is put
    /// back after it: a thread that waits for a job runs batches of others in the middle of a system.
    /// </summary>
    internal static class AccessCheck
    {
        [ThreadStatic] private static AccessScope _current;

        public static AccessScope Current => _current;

        public static AccessScope Enter(in AccessScope next)
        {
            var was = _current;
            _current = next;
            return was;
        }

        public static AccessScope Enter(EcsWorld world, EcsSystem system, ScopeKind kind) =>
            Enter(new AccessScope { World = world, System = system, Access = system.Access, Kind = kind });

        public static void Leave(in AccessScope was) => _current = was;

        /// <summary>The scope a job runs in: that of the code that schedules it, only no longer on the owning thread.</summary>
        public static AccessScope ForJob()
        {
            var scope = _current;
            if (scope.Kind == ScopeKind.InTurn)
                scope.Kind = ScopeKind.Job;
            return scope;
        }

        // Another world is not what the declaration is about.
        private static bool Free(in AccessScope scope, EcsWorld world) => scope.System == null || scope.World != world;

        public static void Write(EcsWorld world, int typeId, int id)
        {
            ref var scope = ref _current;
            if (Free(in scope, world))
                return;
            Writes(ref scope, typeId, id);
            if (scope.Kind == ScopeKind.Batch && (id < scope.FirstId || id >= scope.EndId))
                Throw(in scope, TypeOf(typeId), AccessProblem.OtherEntityWrite,
                    $"writes another entity's {Name(typeId)} from a batch (entity {id}, the batch has {scope.FirstId} to {scope.EndId - 1}): record a command or do it in End");
        }

        /// <summary>Any element of the component to write, with no telling which: rows, a borrowed directory of pages.</summary>
        public static void WriteAny(EcsWorld world, int typeId)
        {
            ref var scope = ref _current;
            if (!Free(in scope, world))
                Writes(ref scope, typeId, -1);
        }

        private static void Writes(ref AccessScope scope, int typeId, int id)
        {
            if (!scope.Access.Writes.Contains(typeId))
                Throw(in scope, TypeOf(typeId), AccessProblem.UndeclaredWrite,
                    $"takes a writable reference to {Name(typeId)}{(id >= 0 ? $" of entity {id}" : "")} and declares no write of it: " +
                    $"get the components from Write<{Name(typeId)}>(world), or from Read<{Name(typeId)}>(world) if it only reads them");
            Ready(in scope, typeId);
        }

        public static void Read(EcsWorld world, int typeId, int id)
        {
            ref var scope = ref _current;
            if (Free(in scope, world))
                return;
            if (!scope.Access.Writes.Contains(typeId) && !scope.Access.Reads.Contains(typeId))
                Throw(in scope, TypeOf(typeId), AccessProblem.UndeclaredRead,
                    $"reads {Name(typeId)} of entity {id} and does not declare it: get the components from Read<{Name(typeId)}>(world)");
            if (scope.Kind == ScopeKind.Batch && (id < scope.FirstId || id >= scope.EndId) && scope.Group.Writes.Contains(typeId))
                Throw(in scope, TypeOf(typeId), AccessProblem.OtherEntityRead,
                    $"reads {Name(typeId)} of entity {id}, which another batch may be writing: the group writes it and this batch has {scope.FirstId} to {scope.EndId - 1}. Read it in End, or from a copy an earlier group made");
            Ready(in scope, typeId);
        }

        private static void Ready(in AccessScope scope, int typeId)
        {
            if (scope.Kind == ScopeKind.InTurn && !scope.System.Dependency.IsCompleted)
                Throw(in scope, TypeOf(typeId), AccessProblem.UnfinishedDependency,
                    $"touches {Name(typeId)} while jobs on it may be running: call CompleteDependency() first");
        }

        public static void Structure(EcsWorld world, Type subject, string what)
        {
            ref var scope = ref _current;
            if (Free(in scope, world))
                return;
            string of = subject != null ? $" ({subject.Name})" : "";
            Throw(in scope, subject, AccessProblem.StructuralChange, scope.Kind == ScopeKind.InTurn
                    ? $"calls {what}{of}: record it in a command buffer (world.CreateCommandBuffer), or declare nothing"
                    : $"calls {what}{of}: record it in the command buffer given to Run");
        }

        /// <summary>For what takes the world's lock or a pooled iterator, neither of which another thread may touch.</summary>
        public static void OwningThread(EcsWorld world, string what)
        {
            ref var scope = ref _current;
            if (!Free(in scope, world) && scope.Kind != ScopeKind.InTurn)
                Throw(in scope, null, AccessProblem.OwningThreadOnly, $"{what} on a worker's path, also when this run is on the owning thread");
        }

        public static void Buffer(EcsWorld world)
        {
            ref var scope = ref _current;
            if (!Free(in scope, world) && scope.Kind != ScopeKind.InTurn)
                Throw(in scope, typeof(EntityCommandBuffer), AccessProblem.CommandBuffer, "makes an EntityCommandBuffer of its own: use the one given to Run");
        }

        public static void Service(EcsWorld world, Type service)
        {
            ref var scope = ref _current;
            if (!Free(in scope, world) && !scope.Access.TouchesResource(service))
                Throw(in scope, service, AccessProblem.UndeclaredService,
                    $"fetches the service {service.Name} and does not declare it: take it in the constructor with ReadService or WriteService");
        }

        /// <summary>The first service a system took in its constructor and did not declare, or null.</summary>
        public static Type Undeclared(EcsSystem system, List<Type> taken)
        {
            foreach (var service in taken)
                if (!system.Access.TouchesResource(service))
                    return service;
            return null;
        }

        private static Type TypeOf(int typeId) => ComponentMapping.GetTypeForId(typeId);
        private static string Name(int typeId) => TypeOf(typeId).Name;

        private static void Throw(in AccessScope scope, Type subject, AccessProblem problem, string message)
        {
            var system = scope.System.GetType();
            throw new EcsAccessException(system, subject, problem, $"{system.Name} {message}.");
        }
    }
#endif
}
