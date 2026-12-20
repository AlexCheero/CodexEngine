using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Scenes;

/// <summary>On a scene's root: how its files are cut up.</summary>
public struct SceneGrid : IComponent
{
    [Tooltip("The side of a source cell, in metres. 0: no cells, all in one file")] public float CellSize;
}

/// <summary>On an entity right under a scene's root: it is kept, with all below it, in that layer's file.</summary>
public struct SceneLayer : IComponent
{
    [Tooltip("The layer: the name of its file under layers/")] public Symbol Name;
}

/// <summary>An entity that stands on the ground: put back on it when the ground under it is changed.</summary>
public struct GroundSnap : IComponent
{
    [Tooltip("How far above the ground it stands")] public float Offset;
    [Tooltip("It leans with the slope")] public bool Lean;
}

/// <summary>On an entity made as the image of another, by the editor with symmetry on: what is done to one is done to the others too.</summary>
public struct SymmetryOf : IComponent
{
    [Tooltip("The id in the scene of the one they are images of")] public int StableId;
    [Tooltip("Which image it is, from 1")] public byte Index;
}

/// <summary>On what a scene spawned: which of the scene's entities it is (<see cref="SceneSource.StableIdOf"/>), the same on every run.</summary>
[NotAuthored]
public struct FromScene : IComponent
{
    public int StableId;
    /// <summary>Which scene, where a world has several (<see cref="NumberOf"/>): an id is one of its own scene.</summary>
    public int Scene;

    /// <summary>A scene's number by its name, the same on every run and machine.</summary>
    public static int NumberOf(string scene)
    {
        uint hash = 2166136261;
        foreach (char c in scene) hash = (hash ^ c) * 16777619;
        return (int)hash;
    }
}
