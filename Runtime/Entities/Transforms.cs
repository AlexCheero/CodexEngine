using System.Runtime.CompilerServices;
using CodexECS;

namespace CodexEngine.Runtime.Entities;

// (the engine has its own by these names)
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// On the top of a tree whose <see cref="WorldTransform"/>s are out of date: <see cref="TransformSystem"/> brings them up to
/// date and takes it off. Given by <see cref="Transforms.Set"/> and <see cref="Transforms.Touch"/>. Not simulation state.
/// </summary>
[NotAuthored]
public struct TransformMoved : IComponent { }

/// <summary>Order mark: every <see cref="WorldTransform"/> is where this tick's moves put it.</summary>
public struct TransformsCurrent { }

/// <summary>
/// World transforms from local ones, down the trees. A <see cref="WorldTransform"/> is worked out, never simulation state:
/// after a rollback call <see cref="TouchAll"/>.
/// </summary>
public static class Transforms
{
    static readonly WorldTransform Origin = new() { Rotation = Quaternion.Identity, Scale = 1 };

    /// <summary>An entity's place given its parent's.</summary>
    public static WorldTransform Compose(in WorldTransform parent, in LocalTransform local) => new()
    {
        Rotation = parent.Rotation * local.Rotation,
        Position = parent.Position + Vector3.Transform(local.Position * parent.Scale, parent.Rotation),
        Scale = parent.Scale * local.Scale,
    };

    /// <summary>The local transform that puts an entity at <paramref name="world"/> under that parent.</summary>
    public static LocalTransform Relative(in WorldTransform parent, in WorldTransform world)
    {
        var back = Quaternion.Conjugate(parent.Rotation);
        return new()
        {
            Rotation = Quaternion.Normalize(back * world.Rotation),
            Position = Vector3.Transform(world.Position - parent.Position, back) / parent.Scale,
            Scale = world.Scale / parent.Scale,
        };
    }

    /// <summary>The same by the parent's id (0: none), as its <see cref="WorldTransform"/> is now.</summary>
    public static LocalTransform Relative(EcsWorld world, int parent, in WorldTransform place)
    {
        var above = PlaceOf(world, parent);
        return Relative(in above, in place);
    }

    // ---------------------------------------------------------------- moving things
    /// <summary>Moves an entity in its parent's space; what is below it follows when <see cref="TransformSystem"/> ticks.</summary>
    public static void Set(EcsWorld world, int id, in LocalTransform local)
    {
        world.GetOrAddComponent<LocalTransform>(id) = local;
        world.TryAdd<TransformMoved>(id);
    }

    /// <summary>
    /// Says that an entity's place was changed by hand, so what is below it follows. For a driven root: one without a
    /// <see cref="LocalTransform"/>, whose <see cref="WorldTransform"/> the game writes from pose components of its own.
    /// </summary>
    public static void Touch(EcsWorld world, int id) => world.TryAdd<TransformMoved>(id);

    sealed class RestoreFilters(EcsWorld world)
    {
        public readonly EcsFilter Trees = world.Filter().With<Hierarchy>().Build(gateSystem: false);
        public readonly EcsFilter Lone = world.Filter().With<LocalTransform>().Without<Hierarchy>().Build(gateSystem: false);
    }
    static readonly ConditionalWeakTable<EcsWorld, RestoreFilters> restoreFilters = new();

    /// <summary>
    /// After a rollback or a jump in time: everything that stands under nothing and has children or a
    /// <see cref="LocalTransform"/> is worked out again at the next tick. The game writes its driven roots' places itself.
    /// </summary>
    public static void TouchAll(EcsWorld world)
    {
        if (!restoreFilters.TryGetValue(world, out var filters)) restoreFilters.Add(world, filters = new RestoreFilters(world));
        foreach (int id in filters.Trees)
            if (world.ParentOf(id) == 0 && (world.ChildCount(id) > 0 || world.Have<LocalTransform>(id))) world.TryAdd<TransformMoved>(id);
        foreach (int id in filters.Lone) world.TryAdd<TransformMoved>(id);
    }

    /// <summary>
    /// <see cref="EcsWorld.SetParent"/> (0: no parent) that leaves the entity, with all below it, where it stands in the
    /// world: its <see cref="LocalTransform"/> is written to fit. Moves still waiting for the system count.
    /// </summary>
    public static void SetParentKeepingPlace(EcsWorld world, int child, int parent)
    {
        // (one that is dead is SetParent's to refuse, before anything is written)
        if (world.IsIdValid(child) && (parent == 0 || world.IsIdValid(parent)))
        {
            Refresh(world, child);
            Refresh(world, parent);
        }
        world.SetParent(child, parent);
        var local = Relative(world, parent, in world.Get<WorldTransform>(child));
        world.GetOrAddComponent<LocalTransform>(child) = local;
    }

    /// <summary>Brings an entity's place up to date now, with the tree that holds it, when something above it moved or it has none yet.</summary>
    internal static void Refresh(EcsWorld world, int id)
    {
        int top = 0;
        for (int at = id; at != 0; at = world.ParentOf(at))
            if (world.Have<TransformMoved>(at) || !world.Have<WorldTransform>(at)) top = at;
        if (top != 0) UpdateMoved(world, top);
    }

    // ---------------------------------------------------------------- down the trees
    /// <summary>
    /// Writes the <see cref="WorldTransform"/> of <paramref name="root"/> and of everything below it (added where missing).
    /// Walks parents before children; for children made together that is memory order.
    /// </summary>
    public static void Update(EcsWorld world, int root)
    {
        Place(world, root, world.ParentOf(root));
        UpdateBelow(world, root);
    }

    /// <summary>The same for what is below <paramref name="root"/> only: its own <see cref="WorldTransform"/> is taken as it is.</summary>
    public static void UpdateBelow(EcsWorld world, int root)
    {
        foreach (int id in world.DescendantsOf(root)) Place(world, id, world.ParentOf(id));
    }

    /// <summary>The tree of a tagged entity: a driven one keeps the place it was given.</summary>
    internal static void UpdateMoved(EcsWorld world, int id)
    {
        if (world.Have<LocalTransform>(id) || !world.Have<WorldTransform>(id)) Update(world, id);
        else UpdateBelow(world, id);
    }

    static WorldTransform PlaceOf(EcsWorld world, int id) => id != 0 && world.Have<WorldTransform>(id) ? world.Get<WorldTransform>(id) : Origin;

    static void Place(EcsWorld world, int id, int parent)
    {
        ref var to = ref world.GetOrAddComponent<WorldTransform>(id);
        var from = PlaceOf(world, parent);
        to = world.Have<LocalTransform>(id) ? Compose(in from, in world.Get<LocalTransform>(id)) : from;
    }
}

/// <summary>
/// Brings the <see cref="WorldTransform"/>s of every tree that moved up to date. Gated by <see cref="TransformMoved"/>: a
/// tick in which nothing moved does not run it. List it after the systems that move things and before those that read
/// places; in LateUpdate too when a frame's own systems move things.
/// </summary>
[System(ESystemCategory.LateFixedUpdate | ESystemCategory.LateUpdate)]
public sealed class TransformSystem : EcsSystem
{
    readonly EcsFilter moved;

    /// <summary>How many trees it has gone down since it was made.</summary>
    internal long Trees;

    public TransformSystem(EcsWorld world)
    {
        moved = world.Filter().With<TransformMoved>().Build();
        Order().Makes<TransformsCurrent>();
    }

    public override void Tick(EcsWorld world)
    {
        // (the tags stay until all are done: one below another is told by them)
        foreach (int id in moved)
        {
            if (IsCovered(world, id)) continue;
            Transforms.UpdateMoved(world, id);
            Trees++;
        }
        world.RemoveAll<TransformMoved>();
    }

    static bool IsCovered(EcsWorld world, int id)
    {
        for (int up = world.ParentOf(id); up != 0; up = world.ParentOf(up)) if (world.Have<TransformMoved>(up)) return true;
        return false;
    }
}
