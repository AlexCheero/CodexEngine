using CodexECS;
using CodexEngine.Diagnostics;

namespace CodexEngine.Runtime.Entities;

/// <summary>
/// Per-entity managed view state (playbook 12.3): an array indexed by entity id holding the
/// object and the version of the entity it was made for. A slot whose version no longer matches the live entity is
/// stale: <see cref="Get"/> treats it as empty, and <see cref="Sweep"/> (once a frame) disposes the stale ones. Never
/// keyed by object reference or by an id that changes with the entity's form.
/// </summary>
public sealed class EntityTable<T> : IDisposable where T : class
{
    T[] items = new T[64];
    uint[] versions = new uint[64];
    readonly Action<T> release;
    int count;

    /// <param name="release">Frees a slot's object when its entity is gone (null: nothing to free).</param>
    public EntityTable(Action<T> release = null) => this.release = release;

    /// <summary>Slots in use.</summary>
    public int Count => count;

    /// <summary>The object made for this live entity, or null (none yet, or made for an earlier entity in the slot).</summary>
    public T Get(EcsWorld world, int id)
    {
        if (id <= 0 || id >= items.Length || items[id] == null) return null;
        return Live(world, id) ? items[id] : null;
    }

    /// <summary>Puts the object for this live entity in its slot (a stale object there is released first).</summary>
    public void Set(EcsWorld world, int id, T value)
    {
        if (id >= items.Length)
        {
            // (to the highest entity id the view has met: the views' pools growing)
            long before = GC.GetAllocatedBytesForCurrentThread();
            int size = items.Length;
            while (size <= id) size *= 2;
            Array.Resize(ref items, size);
            Array.Resize(ref versions, size);
            PoolGrowth.Since(before);
        }
        if (items[id] != null && !ReferenceEquals(items[id], value)) { Free(id); }
        if (items[id] == null && value != null) count++;
        items[id] = value;
        versions[id] = world.GetById(id).GetVersion();
    }

    /// <summary>One past the highest slot (for a view's own sweep with <see cref="Peek"/>).</summary>
    public int Length => items.Length;

    /// <summary>The object in a slot whatever entity it was made for (null: empty).</summary>
    public T Peek(int id) => id > 0 && id < items.Length ? items[id] : null;

    /// <summary>Releases the object of this slot now (its entity lost what the view drew).</summary>
    public void Remove(int id)
    {
        if (id > 0 && id < items.Length && items[id] != null) Free(id);
    }

    /// <summary>Releases every slot whose entity is gone or was replaced (deleted entities raise no remove event, 12.5).</summary>
    public void Sweep(EcsWorld world)
    {
        if (count == 0) return;
        for (int id = 1; id < items.Length; id++)
            if (items[id] != null && !Live(world, id)) Free(id);
    }

    bool Live(EcsWorld world, int id) => world.IsIdValid(id) && world.GetById(id).GetVersion() == versions[id];

    void Free(int id)
    {
        release?.Invoke(items[id]);
        items[id] = null;
        count--;
    }

    public void Dispose()
    {
        for (int id = 1; id < items.Length; id++) if (items[id] != null) Free(id);
    }
}
