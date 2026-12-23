using System.Numerics;
using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Decals;

/// <summary>One decal of a <see cref="DecalPool"/>. Start from <see cref="At"/>.</summary>
public struct DecalMark
{
    public Symbol Look;
    /// <summary>In the world, or in <see cref="Parent"/>'s space when it has one.</summary>
    public Vector3 Position;
    public Quaternion Rotation;
    public Vector3 HalfSize, Tint, Emission;
    public float Opacity;
    /// <summary>When it was laid and how long it lasts on the clock its pool is swept by; a duration of 0 lasts until its place is needed. <see cref="Fade"/>: the seconds at the end over which it goes out.</summary>
    public float Start, Duration, Fade;
    public short Priority;
    public byte Layer, Variant;
    /// <summary>What it is stuck to (a door, a car): it moves with that entity's <see cref="WorldTransform"/> and goes when the entity does. <see cref="DecalPool.Stick"/> sets it.</summary>
    public Entity Parent;
    public readonly bool Stuck => Parent.Val != 0;

    /// <summary>A mark on a surface: <paramref name="size"/> across, looking for surfaces half as deep either way.</summary>
    public static DecalMark At(Symbol look, Vector3 point, Vector3 normal, float size, float spin, float now) => new()
    {
        Look = look, Position = point, Rotation = DecalPlace.On(normal, spin), HalfSize = new(size * .5f, size * .5f, size * .25f),
        Tint = Vector3.One, Opacity = 1, Start = now,
    };
}

/// <summary>
/// Many small marks that come and go without an entity each: bullet holes, blood, tyre marks. It holds a fixed number. When it is
/// full a new one takes the place of the least important (<see cref="DecalMark.Priority"/>), the oldest of those, and is itself
/// refused when all there matter more. No allocation after it is made, and nothing of a renderer in it, so the simulation may
/// fill it. Give it to a world as a service (or several to <c>FrameContext.DecalPools</c>) to have it drawn.
/// </summary>
public sealed class DecalPool
{
    readonly DecalMark[] marks;
    readonly uint[] order;
    uint laid;

    public DecalPool(int capacity = 1024)
    {
        marks = new DecalMark[Math.Max(1, capacity)];
        order = new uint[marks.Length];
    }

    public int Capacity => marks.Length;
    public int Count { get; private set; }
    /// <summary>In no order; <see cref="Age"/> tells which came first.</summary>
    public ReadOnlySpan<DecalMark> Marks => marks.AsSpan(0, Count);
    /// <summary>Counts up with each mark laid (and wraps round): the higher, the later.</summary>
    public uint Age(int mark) => order[mark];

    /// <summary>False when it is full of marks that matter more.</summary>
    public bool Add(in DecalMark mark)
    {
        int at = Count;
        if (at == marks.Length)
        {
            at = 0;
            for (int i = 1; i < marks.Length; i++)
                if (marks[i].Priority < marks[at].Priority || marks[i].Priority == marks[at].Priority && laid - order[i] > laid - order[at]) at = i;
            if (marks[at].Priority > mark.Priority) return false;
        }
        else Count++;
        marks[at] = mark;
        order[at] = laid++;
        return true;
    }

    /// <summary>Adds a mark given in the world and sticks it to an entity, whose <see cref="WorldTransform"/> it moves with from now on.</summary>
    public bool Stick(in DecalMark mark, EcsWorld world, int parent)
    {
        var stuck = mark;
        ref readonly var at = ref world.Get<WorldTransform>(parent);
        var back = Quaternion.Conjugate(at.Rotation);
        stuck.Position = Vector3.Transform(mark.Position - at.Position, back) / at.Scale;
        stuck.Rotation = back * mark.Rotation;
        stuck.HalfSize = mark.HalfSize / at.Scale;
        stuck.Parent = world.GetById(parent);
        return Add(in stuck);
    }

    /// <summary>Where a mark is now. False when what it was stuck to is gone.</summary>
    public static bool Place(in DecalMark mark, EcsWorld world, out Vector3 position, out Quaternion rotation, out float scale)
    {
        position = mark.Position; rotation = mark.Rotation; scale = 1;
        if (!mark.Stuck) return true;
        int parent = (int)(uint)mark.Parent.Val;
        if (world == null || !world.IsEntityValid(mark.Parent) || !world.Have<WorldTransform>(parent)) return false;
        ref readonly var at = ref world.Get<WorldTransform>(parent);
        position = at.Position + Vector3.Transform(mark.Position * at.Scale, at.Rotation);
        rotation = at.Rotation * mark.Rotation;
        scale = at.Scale;
        return true;
    }

    /// <summary>Lets go of those whose time is over and, given their world, of those whose parent is gone.</summary>
    public void Sweep(float now, EcsWorld world = null)
    {
        for (int i = Count - 1; i >= 0; i--)
        {
            ref readonly var m = ref marks[i];
            bool over = m.Duration > 0 && now - m.Start >= m.Duration;
            if (!over && world != null && m.Stuck) over = !world.IsEntityValid(m.Parent);
            if (over) RemoveAt(i);
        }
    }

    public void RemoveAt(int mark)
    {
        Count--;
        marks[mark] = marks[Count];
        order[mark] = order[Count];
    }

    /// <summary>Takes away the marks round a place (rain, a repair), and says how many.</summary>
    public int Clear(Vector3 center, float radius)
    {
        int before = Count;
        for (int i = Count - 1; i >= 0; i--)
            if (!marks[i].Stuck && Vector3.DistanceSquared(marks[i].Position, center) < radius * radius) RemoveAt(i);
        return before - Count;
    }

    public void Clear() => Count = 0;

    /// <summary>How much of one is left to see at a time: whole, then going out over its last <paramref name="fade"/> seconds.</summary>
    public static float Strength(float now, float start, float duration, float fade)
    {
        if (duration <= 0) return 1;
        float left = start + duration - now;
        return left <= 0 ? 0 : fade > 0 ? Math.Min(1, left / fade) : 1;
    }
}
