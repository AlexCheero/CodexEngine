using CodexECS;
using CodexEngine.Runtime.Entities;
using Vector3 = System.Numerics.Vector3;

namespace CodexEngine.Lighting;

/// <summary>
/// The light from far away, sun or moon, shining along the -Z of the entity's <see cref="WorldTransform"/>. A scene holds
/// its sun as an entity; a frame is lit by the first one.
/// </summary>
public struct SunLight : IComponent
{
    /// <summary>Linear.</summary>
    public Vector3 Color;
    [Tooltip("Multiplies the colour")] public float Intensity;
    static SunLight Default => new() { Color = Vector3.One, Intensity = 1 };
}
