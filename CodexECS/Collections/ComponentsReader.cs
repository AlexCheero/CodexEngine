using System.Runtime.CompilerServices;

namespace CodexECS
{
    /// <summary>
    /// The read half of a component's pool: what a system that only reads T gets from EcsSystem.Read, so that a write
    /// it did not declare does not compile. An element costs what the pool's costs.
    /// </summary>
    public readonly struct ComponentsReader<T>
    {
        internal readonly ComponentsPool<T> Pool;

        internal ComponentsReader(ComponentsPool<T> pool) => Pool = pool;

        /// <summary>The entity must own the component. Unchecked in release, checked in DEBUG.</summary>
        public ref readonly T this[int id]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref Pool.Peek(id);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Has(int id) => Pool.Has(id);

        /// <summary>Number of entities that own the component.</summary>
        public int Length => Pool.Length;
    }
}
