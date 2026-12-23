#if DEBUG
using System;
#endif
using System.Runtime.CompilerServices;
using EntityType = System.Int32;

namespace CodexECS
{
    // A versioned handle: [version:32][id:32]. Plain ids are slots; id 0 is never used, so default(Entity) is null.
    // The version advances on every delete of the slot: a stale handle matches again only after 2^32 reuses of
    // one slot. Loops carry plain ids and build handles only when asked.
    public struct Entity : System.IEquatable<Entity>
    {
        public long Val;

        public Entity(long entity) => Val = entity;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(Entity other) => Val == other.Val;
        public override bool Equals(object obj) => obj is Entity other && Val == other.Val;
        public override int GetHashCode() => Val.GetHashCode();
    }

    /// <summary>What an <see cref="Entity"/> handle says: its slot, its version, and whether it names anything.</summary>
    public static class EntityExtension
    {
        internal const int BitSizeIdSize = 32;
        internal const long VersionMask = unchecked((long)0xFFFF_FFFF_0000_0000UL);
        internal const long IdMask = 0xFFFF_FFFFL;
        internal const EntityType NullId = 0;
        internal const long VersionIncrement = 1L << BitSizeIdSize;

        internal static readonly Entity NullEntity = default;

#if DEBUG
        internal static string ToString(this in Entity entity) => $"Entity({entity.GetId()} v{entity.GetVersion()})";
#endif

        /// <summary>The slot id, for pools and command buffers within this tick: another entity may have the slot later, so never store it across ticks.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static EntityType GetId(this in Entity entity) => (EntityType)(uint)entity.Val;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void SetId(this ref Entity entity, in EntityType id)
        {
#if DEBUG && !ECS_PERF_TEST
            if (id <= NullId)
                throw new EcsException("set overflow id");
#endif
            entity.Val = (uint)id | (entity.Val & VersionMask);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void SetNullId(this ref Entity entity) => entity.Val &= VersionMask;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsNull(this in Entity entity) => entity.GetId() == NullId;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint GetVersion(this in Entity entity) => (uint)((ulong)entity.Val >> BitSizeIdSize);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void IncrementVersion(this ref Entity entity) => entity.Val = unchecked(entity.Val + VersionIncrement);

        /// <summary>The live slot id, or 0 when the handle is null or its entity is gone.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static EntityType Live(this EcsWorld world, Entity entity) => !entity.IsNull() && world.IsEntityValid(entity) ? entity.GetId() : NullId;

        /// <summary>
        /// Deletes a row entity (one that is a record of its component <typeparamref name="T"/>: a modifier, a grant, a cast) so that
        /// the rest of the running system no longer sees it. The pipeline holds the world lock across a system's whole Tick, so
        /// <c>Delete</c> is deferred to its end: until then the row keeps its component, its filters list it and <c>Have</c> says yes,
        /// and a loop that deletes and makes rows again in one tick reads both the old and the new. Removing the component first takes
        /// the row out at once; the emptied entity goes when the lock ends. Call it on a snapshot of ids, not inside a loop over a
        /// filter of <typeparamref name="T"/>.
        /// </summary>
        public static void DeleteRow<T>(this EcsWorld world, int id) where T : struct, IComponent
        {
            if (world.Have<T>(id)) world.Remove<T>(id);
            if (world.IsIdValid(id)) world.Delete(id);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static Entity Make(int id, uint version) => new Entity((long)(((ulong)version << BitSizeIdSize) | (uint)id));
    }
}
