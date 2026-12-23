using System;
using System.Collections.Generic;
using System.Threading;

namespace CodexECS
{
    public partial class EcsWorld
    {
        private JobDependencies _dependencies;
        private readonly List<EntityCommandBuffer> _commandBuffers = new List<EntityCommandBuffer>(4);
        private int _commandBuffersInUse;
        private object[] _services = Array.Empty<object>();

        /// <summary>The scheduler for this world's jobs, or null when everything runs on the owning thread.</summary>
        public JobScheduler Jobs { get; set; }

        /// <summary>Which unfinished jobs touch which component types.</summary>
        public JobDependencies Dependencies => _dependencies ??= new JobDependencies(this);

        /// <summary>
        /// A command buffer that the next Sync plays back, after the buffers handed out before it.
        /// Take it on the owning thread; jobs may then record into it.
        /// </summary>
        public EntityCommandBuffer CreateCommandBuffer()
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Buffer(this);
#endif
            if (_commandBuffersInUse == _commandBuffers.Count)
            {
                var made = new EntityCommandBuffer(this, Jobs?.ThreadCount ?? 1);
                foreach (var reserve in _commandReserves)
                    reserve(made);
                _commandBuffers.Add(made);
            }
            return _commandBuffers[_commandBuffersInUse++];
        }

        private readonly List<Action<EntityCommandBuffer>> _commandReserves = new List<Action<EntityCommandBuffer>>();

        private static class CommandReserve<T>
        {
            public static readonly Action<EntityCommandBuffer> Run = buffer => buffer.Reserve<T>();
        }

        /// <summary>
        /// Reserves room for commands that add or set a T in every command buffer the world has handed out and will
        /// hand out (<see cref="EntityCommandBuffer.Reserve{T}"/>): a system that records a T in its batches calls it
        /// once at setup, so the first such command on each thread, maybe many ticks in, allocates nothing.
        /// </summary>
        public void ReserveCommands<T>()
        {
            var reserve = CommandReserve<T>.Run;
            if (_commandReserves.Contains(reserve))
                return;
            _commandReserves.Add(reserve);
            foreach (var buffer in _commandBuffers)
                reserve(buffer);
        }

        /// <summary>True when a job recorded in Dependencies may be unfinished or a command buffer waits for playback.</summary>
        public bool NeedsSync => _commandBuffersInUse != 0 || _dependencies != null && _dependencies.Any;

        /// <summary>
        /// A sync point: finishes every job recorded in Dependencies, then applies the command buffers in the
        /// order they were taken. Structural changes made directly on the owning thread are safe after it.
        /// </summary>
        public void Sync()
        {
#if CODEX_ACCESS_CHECKS
            AccessCheck.Structure(this, null, "world.Sync");
#endif
            _dependencies?.CompleteAll();
            if (_commandBuffersInUse == 0)
                return;
            int count = _commandBuffersInUse;
            _commandBuffersInUse = 0;
            Lock();
            try
            {
                for (int i = 0; i < count; i++)
                    _commandBuffers[i].Playback();
            }
            finally
            {
                Unlock();
            }
        }

        private static int _serviceTypes;

        private static class ServiceSlot<T>
        {
            internal static readonly int Index = Interlocked.Increment(ref _serviceTypes) - 1;
        }

        /// <summary>
        /// Shared objects that systems built from a pipeline asset look up by type: a physics world, level
        /// geometry, catalogs. Systems take only the world in their constructor.
        /// </summary>
        public void SetService<T>(T service) where T : class
        {
            int index = ServiceSlot<T>.Index;
            if (index >= _services.Length)
                Array.Resize(ref _services, Math.Max(index + 1, Math.Max(8, _services.Length * 2)));
            _services[index] = service;
        }

        public T Service<T>() where T : class =>
            TryService<T>(out var service) ? service
                : throw new EcsException($"the world has no {typeof(T).Name} service");

#if CODEX_ACCESS_CHECKS
        /// <summary>Told of every service that is looked up: the pipeline listens while it constructs a system.</summary>
        internal event Action<Type> ServiceTaken;
#endif

        public bool TryService<T>(out T service) where T : class
        {
#if CODEX_ACCESS_CHECKS
            ServiceTaken?.Invoke(typeof(T));
            AccessCheck.Service(this, typeof(T));
#endif
            int index = ServiceSlot<T>.Index;
            service = index < _services.Length ? (T)_services[index] : null;
            return service != null;
        }
    }
}
