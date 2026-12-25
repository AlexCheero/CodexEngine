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
/// An entity's mesh is partly there, without being blended: only a share of its pixels is drawn, which costs what a solid mesh costs. For things
/// that come and go (a draw distance, a level of detail, what stands before the camera). Take it off, or set 1, when the fade is over.
/// </summary>
public struct DitheredFade : IComponent
{
    [Range(0, 1), Tooltip("The share that is drawn. At 0 nothing is")] public float Shown;
    [Tooltip("Draws the pixels that another thing leaves out: two with Shown k and 1 - k, one of them with this, fill the place together")] public bool Complement;
    static DitheredFade Default => new() { Shown = 1 };
}

/// <summary>
/// Other materials for an entity's mesh than the mesh's own: one for all of it, or one for a surface. Read where the frame draws by
/// materials (the engine's <c>MaterialLibrary</c>); without them it does nothing.
/// </summary>
public struct MaterialOverride : IComponent
{
    /// <summary>The surfaces that can have one of their own.</summary>
    public const int MostSlots = 8;
    [AssetPath(".material.json"), Tooltip("For every surface without one below; empty: the mesh's own")] public Symbol Material;
    [AssetPath(".material.json"), Tooltip("For one surface of the mesh, in the order of its file; empty: the material above")] public Surfaces Slots;

    [System.Runtime.CompilerServices.InlineArray(MostSlots)]
    public struct Surfaces { Symbol first; }
}

/// <summary>Changes to an entity's materials that are its own: it still shares them, and their draws, with others.</summary>
public struct MaterialTweak : IComponent
{
    [Tooltip("Multiplies the base colour as it is displayed")] public Vector3 Color;
    [Tooltip("Multiplies the glow")] public Vector3 Emissive;
    [Range(0, 4), Tooltip("Multiplies the roughness")] public float Roughness;
    [Tooltip("Four numbers for a material's own effect, which knows what they mean")] public System.Numerics.Vector4 Custom;
    static MaterialTweak Default => new() { Color = Vector3.One, Emissive = Vector3.One, Roughness = 1 };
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
