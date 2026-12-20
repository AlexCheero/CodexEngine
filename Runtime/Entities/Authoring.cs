using CodexECS;

namespace CodexEngine.Runtime.Entities;

// (the engine has its own by these names)
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// What every game's prefabs share, and how a component tells the editor about its fields. The editor needs none of
// these attributes: without them a field shows by its type alone.

/// <summary>What an entity is called in its prefab's tree.</summary>
public struct Name : IComponent
{
    public Symbol Value;
}

/// <summary>Where an entity is in its parent's space (in the world's without a parent).</summary>
public struct LocalTransform : IComponent
{
    public Quaternion Rotation;
    public Vector3 Position;
    public float Scale;
    static LocalTransform Default => new() { Rotation = Quaternion.Identity, Scale = 1 };
}

/// <summary>Where an entity is in the world: worked out from the <see cref="LocalTransform"/>s by <see cref="Transforms"/>.</summary>
[NotAuthored]
public struct WorldTransform : IComponent
{
    public Quaternion Rotation;
    public Vector3 Position;
    public float Scale;
    static WorldTransform Default => new() { Rotation = Quaternion.Identity, Scale = 1 };
}

/// <summary>A mesh drawn at the entity: a .brm file under the project's content folder.</summary>
public struct MeshRef : IComponent
{
    [AssetPath(".brm")] public Symbol Mesh;
    [Tooltip("Multiplies the mesh's colours")] public Vector3 Tint;
    [Tooltip("Below 1 it is seen through")] public float Opacity;
    static MeshRef Default => new() { Tint = Vector3.One, Opacity = 1 };
}

/// <summary>
/// This entity and all below it are only read from the prefab (a seat's place, a grip): spawning makes no entity of them.
/// For what is the same on every copy and never moves by itself.
/// </summary>
public struct PrefabOnly : IComponent { }

/// <summary>On a spawned entity: the entity of the prefab world it was copied from (<see cref="PrefabLibrary.World"/>).</summary>
[NotAuthored]
public struct FromPrefab : IComponent
{
    public Entity Source;
}

/// <summary>A component the editor does not offer or save: worked out at run time.</summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class NotAuthoredAttribute : Attribute { }

/// <summary>What a field means, shown while the mouse is on it.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Struct)]
public sealed class TooltipAttribute(string text) : Attribute { public string Text => text; }

/// <summary>The least and the most a number may be.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class RangeAttribute(float min, float max) : Attribute { public float Min => min; public float Max => max; }

/// <summary>An angle kept in radians and shown in degrees.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class DegreesAttribute : Attribute { }

/// <summary>A <see cref="Symbol"/> that names a file of this ending under the content folder, or a folder there when the ending is empty.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class AssetPathAttribute(string extension) : Attribute { public string Extension => extension; }

/// <summary>A length drawn as a sphere about the entity, its edge dragged in the view.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class SphereAttribute : Attribute { }

/// <summary>A <see cref="Vector3"/> of half extents drawn as a box about the entity, turned with it, its faces dragged in the view.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class BoxAttribute : Attribute { }

/// <summary>The entities right under one with this component are the points of a line, in their order; each is moved like any entity.</summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class PathAttribute : Attribute { }
