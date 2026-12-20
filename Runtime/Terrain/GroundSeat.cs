using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Runtime.Terrains;

// (the engine has its own by these names)
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>Where an entity with a <see cref="GroundSnap"/> stands on a terrain: the one rule for the editor, a bake and a game.</summary>
public static class GroundSeat
{
    /// <summary>Puts a place on the ground below or above it. One that leans keeps its heading. False, and nothing done, where no tile is loaded.</summary>
    public static bool TrySeat(Terrain terrain, in GroundSnap snap, ref WorldTransform at)
    {
        if (!terrain.TryHeight(at.Position.X, at.Position.Z, out float height)) return false;
        at.Position.Y = height + snap.Offset;
        if (!snap.Lean) return true;
        terrain.TryNormal(at.Position.X, at.Position.Z, out var up);
        // (its turn about the vertical alone)
        var heading = new Quaternion(0, at.Rotation.Y, 0, at.Rotation.W);
        heading = heading.LengthSquared() < 1e-8f ? Quaternion.Identity : Quaternion.Normalize(heading);
        var axis = Vector3.Cross(Vector3.UnitY, up);
        var lean = Quaternion.Normalize(new Quaternion(axis, 1 + up.Y));
        at.Rotation = Quaternion.Normalize(lean * heading);
        return true;
    }
}
