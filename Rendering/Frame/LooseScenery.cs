using CodexEngine.Runtime.Scenes;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// Cells of a baked scene that are drawn without being in the world (<see cref="SceneReader"/>), for a tool that shows them and says itself which of
/// their pieces are left out. A service of the world: <see cref="SceneryGatherSystem"/> draws them beside the <see cref="SceneSet"/>'s.
/// </summary>
public sealed class LooseScenery
{
    public sealed class Cell(SceneCell of)
    {
        public readonly SceneCell Of = of;
        /// <summary>For each piece of its scenery: it is not drawn. May change at any time.</summary>
        public bool[] Hidden = new bool[of.Scenery.Length];
        /// <summary>What the colours of all of it are multiplied by.</summary>
        public Vector3 Tint = Vector3.One;
    }

    public readonly List<Cell> Cells = new();
    /// <summary>To be raised after <see cref="Cells"/> changed.</summary>
    public int Revision;
}
