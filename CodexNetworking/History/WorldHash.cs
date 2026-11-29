using System;
using System.Runtime.InteropServices;
using CodexECS;

namespace CodexNetworking.History
{
    /// <summary>
    /// Hash of a captured simulation state: slot bookkeeping plus every registered component in the
    /// registry's stable order, payload bytes only for slots that own the component. Two peers whose
    /// hashes differ at the same tick have desynchronized. The live overload hashes a world in place
    /// and equals the hash of a capture of it bit for bit, so hashing needs no snapshot.
    /// </summary>
    public static class WorldHash
    {
        public static ulong Compute(WorldState state, SimulationRegistry registry)
        {
            if (!state.IsCaptured)
                throw new InvalidOperationException("state was never captured");
            StateHasher hasher = StateHasher.Create();
            hasher.Add(state.PageCount);
            hasher.Add(state.EntitiesCount);
            hasher.Add(MemoryMarshal.AsBytes(state.AliveWords));
            hasher.Add(MemoryMarshal.AsBytes(state.Versions));

            int count = registry.Count;
            for (int i = 0; i < count; i++)
            {
                int componentId = registry.ComponentIdAt(i);
                ReadOnlySpan<ulong> words = state.MembershipWords(componentId);
                hasher.Add(MemoryMarshal.AsBytes(words));
                SimulationRegistry.PayloadHasher hashPayload = registry.HasherAt(i);
                if (hashPayload == null)
                    continue;
                for (int page = 0; page < words.Length; page++)
                {
                    ulong bits = words[page];
                    if (bits != 0)
                        hashPayload(state, componentId, page, bits, ref hasher);
                }
            }
            return hasher.Hash;
        }

        /// <summary>
        /// Hash of the live world, equal to <see cref="Compute(WorldState, SimulationRegistry)"/> of a
        /// capture of it with the registry's components (same fields, same order, same bytes). Like
        /// <see cref="EcsWorld.CaptureState"/> it flushes pending deferred deletes and reactions first;
        /// the world must not be locked. Allocates nothing.
        /// </summary>
        public static ulong Compute(EcsWorld world, SimulationRegistry registry)
        {
            if (world == null)
                throw new ArgumentNullException(nameof(world));
            if (!registry.IsSealed)
                throw new InvalidOperationException("SimulationRegistry must be sealed before use");
            if (world.IsLocked)
                throw new InvalidOperationException("the world is locked");
            world.FlushReactives();
            int pages = world.StoragePageCount;
            StateHasher hasher = StateHasher.Create();
            hasher.Add(pages);
            hasher.Add(world.EntitiesCount);
            hasher.Add(MemoryMarshal.AsBytes(world.LiveAliveWords));
            hasher.Add(MemoryMarshal.AsBytes(world.LiveVersions));

            int count = registry.Count;
            for (int i = 0; i < count; i++)
            {
                int componentId = registry.ComponentIdAt(i);
                ReadOnlySpan<ulong> words = world.LiveMembershipWords(componentId);
                hasher.Add(MemoryMarshal.AsBytes(words));
                // A capture holds a word for every page; a storage never used (or shorter) has zeros there.
                for (int page = words.Length; page < pages; page++)
                    hasher.Add(0UL);
                SimulationRegistry.LivePayloadHasher hashPayload = registry.LiveHasherAt(i);
                if (hashPayload == null)
                    continue;
                for (int page = 0; page < words.Length; page++)
                {
                    ulong bits = words[page];
                    if (bits != 0)
                        hashPayload(world, componentId, page, bits, ref hasher);
                }
            }
            return hasher.Hash;
        }
    }
}
