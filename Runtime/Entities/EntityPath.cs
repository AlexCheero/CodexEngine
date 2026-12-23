using CodexECS;

namespace CodexEngine.Runtime.Entities;

/// <summary>
/// One entity named from another by the tree and the <see cref="Name"/>s, for a component's link that a prefab or scene file
/// keeps: an <see cref="Entity"/> is not saved, a path is. "Door" is a child, "Frame/Door" one below that, ".." the parent,
/// "../Wheel" a sibling, "/Body/Seat" starts at the top of the tree, "." is the entity itself.
/// </summary>
public static class EntityPath
{
    /// <summary>The entity <paramref name="path"/> leads to from <paramref name="from"/>, or 0. Allocates nothing.</summary>
    public static int Find(EcsWorld world, int from, Symbol path)
    {
        if (path.IsEmpty || !world.IsIdValid(from)) return 0;
        var rest = path.ToString().AsSpan();
        int at = from;
        if (rest[0] == '/')
        {
            for (int up = world.ParentOf(at); up != 0; up = world.ParentOf(up)) at = up;
            rest = rest[1..];
        }
        while (rest.Length > 0 && at != 0)
        {
            int cut = rest.IndexOf('/');
            var step = cut < 0 ? rest : rest[..cut];
            rest = cut < 0 ? default : rest[(cut + 1)..];
            if (step.Length == 0 || step.SequenceEqual(".")) continue;
            at = step.SequenceEqual("..") ? world.ParentOf(at) : Child(world, at, step);
        }
        return at;
    }

    static int Child(EcsWorld world, int parent, ReadOnlySpan<char> name)
    {
        foreach (int id in world.ChildrenOf(parent))
            if (world.Have<Name>(id) && name.SequenceEqual(world.Get<Name>(id).Value.ToString())) return id;
        return 0;
    }
}

static class EntityIds
{
    /// <summary>The slot an entity handle names: check it with IsEntityValid first.</summary>
    internal static int Slot(this in Entity entity) => (int)(uint)entity.Val;
}
