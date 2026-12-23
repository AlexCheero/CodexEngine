using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// Plays a state machine on an entity: say which (<see cref="Controller"/>), set its parameters by number
/// (<see cref="AnimatorProgram.FindParameter"/>) or through <see cref="AnimatorLibrary"/>, and <see cref="AnimatorSystem"/> does the
/// rest. The pose is in <see cref="AnimatedPoses"/>.
/// </summary>
public struct Animator : IComponent
{
    /// <summary>The file's key in the library's folder (<c>People/walker</c>).</summary>
    [AssetPath(AnimatorFile.Extension)] public Symbol Controller;
    [Tooltip("Multiplies the time: 0 stands still")] public float Speed;
    [Tooltip("Off: states, events and root motion run on and no pose is made (a body no one sees)")] public bool Posed;
    public AnimatorValues Values;
    static Animator Default => new() { Speed = 1, Posed = true };

    /// <summary>A parameter by its number.</summary>
    [UnscopedRef] public ref float this[int parameter] => ref Values.Parameters[parameter];
    /// <summary>Sets a trigger: it stays set until a transition uses it.</summary>
    public void Fire(int trigger) => Values.Parameters[trigger] = 1;
}

/// <summary>What the machine keeps between ticks. Not a person's to set.</summary>
public struct AnimatorValues
{
    internal ParameterValues Parameters;
    internal LayerStates Layers;
    /// <summary>The library's number of the running controller, plus one; 0: not begun.</summary>
    internal int Running;

    [UnscopedRef] public ref LayerState Layer(int layer) => ref Layers[layer];
}

/// <summary>With it, the entity's clips' events of this tick are here, until the next.</summary>
[NotAuthored]
public struct AnimatorEvents : IComponent
{
    /// <summary>How many are in <see cref="List"/>, and how many more there was no room for.</summary>
    public int Count, Missed;
    public FiredEvents List;
}

/// <summary>With it, how far this tick's clips carry the body, in the body's own frame and size: for the system that moves it to take.</summary>
[NotAuthored]
public struct RootMotion : IComponent
{
    public Vector3 Move;
    public Quaternion Turn;
    static RootMotion Default => new() { Turn = Quaternion.Identity };
}

/// <summary>Where a limb of the controller (<see cref="AnimatorFile.Limbs"/>) shall go, in model space.</summary>
public struct LimbGoal
{
    public Vector3 Position, Pole;
    public Quaternion Rotation;
    public float Weight, TurnWeight;
}
[InlineArray(AnimatorProgram.MaxLimbs)] public struct LimbGoals { LimbGoal first; }

/// <summary>With it, the controller's limbs and look reach for these after the pose is made.</summary>
[NotAuthored]
public struct AnimatorIk : IComponent
{
    public LimbGoals Limbs;
    public Vector3 Look;
    public float LookWeight;
}
