using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace CodexECS
{
    public interface IComponent { }

    static class ComponentIdCounter
    {
        internal static int Counter = -1;
    }

    // Everything here is fixed once the static constructor has run, and every property is get-only, so its backing field is
    // readonly: optimized code then sees Id as a number and IsTag / the Has flags as true or false, and compiles only the
    // branch the component takes. That is C#'s counterpart of a C++ template specialization (Docs/CodeGeneration.md).
    public static class ComponentMeta<T>
    {
        public static int Id { get; }

        public static bool IsTag { get; }

        // Whether the type has its own static Init, Cleanup or Copy.
        internal static readonly bool HasInit, HasCleanup, HasCopy;

        private static readonly T Default;
        public static T GetDefault()
        {
            var defaultValue = Default;
            if (HasInit)
                Init(ref defaultValue);
            return defaultValue;
        }

        private static void DefaultInit(ref T defaultValue) { }
        public delegate void InitDelegate(ref T instance);
        //Init methods should always assume that component is already inited
        public static InitDelegate Init { get; } = DefaultInit;
        
        private static void DefaultCleanup(ref T defaultValue) => defaultValue = Default;
        public delegate void CleanupDelegate(ref T instance);
        public static CleanupDelegate Cleanup { get; } = DefaultCleanup;

        /// <summary>What <see cref="Cleanup"/> does, without a delegate call for a component that has no Cleanup of its own.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Clean(ref T instance)
        {
            if (HasCleanup)
                Cleanup(ref instance);
            else
                instance = Default;
        }

        private static void DefaultCopy(in T source, ref T destination) => destination = source;
        public delegate void CopyDelegate(in T source, ref T destination);
        /// <summary>
        /// Copies an initialized component into an unowned or already-cleaned destination.
        /// Components with container ownership can provide a static Copy method to clone that
        /// storage; ordinary components retain value-assignment semantics.
        /// </summary>
        public static CopyDelegate Copy { get; } = DefaultCopy;

        /// <summary>What <see cref="Copy"/> does, without a delegate call for a component that has no Copy of its own.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void CopyTo(in T source, ref T destination)
        {
            if (HasCopy)
                Copy(in source, ref destination);
            else
                destination = source;
        }

        static ComponentMeta()
        {
            var type = typeof(T);
#if DEBUG
            if (ComponentMapping.HaveType(type))
                throw new EcsException(
                    "component type already registered. this may happen due to bug in EntityView.CallStaticCtorForComponentMeta");
#endif
            
            Id = Interlocked.Increment(ref ComponentIdCounter.Counter);
            ComponentMapping.Add(type, Id);
            var fields = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            IsTag = fields.Length == 0 && type.IsValueType && !type.IsEnum;

            if (!IsTag)
            {
                var defaultValueGetter = type.GetProperty(nameof(Default),
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (defaultValueGetter != null)
                    Default = (T)defaultValueGetter.GetValue(null);
                else
                    Default = default;

                var initMethod = type.GetMethod(nameof(Init), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                HasInit = initMethod != null;
                if (HasInit)
                    Init = (InitDelegate)Delegate.CreateDelegate(typeof(InitDelegate), initMethod);
                
                var cleanupMethod = type.GetMethod(nameof(Cleanup), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                HasCleanup = cleanupMethod != null;
                if (HasCleanup)
                    Cleanup = (CleanupDelegate)Delegate.CreateDelegate(typeof(CleanupDelegate), cleanupMethod);

                var copyMethod = type.GetMethod(nameof(Copy), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                HasCopy = copyMethod != null;
                if (HasCopy)
                    Copy = (CopyDelegate)Delegate.CreateDelegate(typeof(CopyDelegate), copyMethod);

                PoolFactory.Add(Id, CreateComponentsPool);
            }
            else
            {
                PoolFactory.Add(Id, CreateTagsPool);
            }
        }

        private static ComponentStorage CreateComponentsPool(EcsWorld world, int id) => new ComponentsPool<T>(world, id);

        private static ComponentStorage CreateTagsPool(EcsWorld world, int id) => new TagsPool<T>(world, id);
    }
}
