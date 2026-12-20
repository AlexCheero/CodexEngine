using CodexECS;
using CodexEngine.Runtime.Entities;
using Matrix4x4 = System.Numerics.Matrix4x4;
using Vector3 = System.Numerics.Vector3;

// A namespace of its own, like the lights': a renderer that imports the cameras does not import the runtime's vectors.
namespace CodexEngine.Cameras;

/// <summary>
/// A view of the world from the entity's <see cref="WorldTransform"/>, looking along its -Z with +Y up. An ordinary
/// entity: the child of a car, part of a prefab or a scene, or moved by a game's controller through its
/// <see cref="LocalTransform"/>. The components here are for the picture: never simulation state, never replicated.
/// </summary>
public struct Camera : IComponent
{
    [Degrees, Range(0.02f, 3f), Tooltip("How much is seen from top to bottom; unused when Orthographic Height is above 0")]
    public float FieldOfView;
    public float Near, Far;
    [Tooltip("Above 0 the view is orthographic and this many metres high")] public float OrthographicHeight;
    [Tooltip("Among active cameras the highest draws")] public int Priority;
    static Camera Default => new() { FieldOfView = MathF.PI / 3, Near = 0.1f, Far = 1000 };
}

/// <summary>Beside a <see cref="Camera"/>: it is considered for drawing.</summary>
public struct ActiveCamera : IComponent { }

/// <summary>
/// On the one camera that draws. <see cref="CameraSystem"/> moves it when another wins. When the last
/// <see cref="ActiveCamera"/> goes it stays where it was, so the picture keeps its last view.
/// </summary>
[NotAuthored]
public struct MainCamera : IComponent { }

/// <summary>
/// A camera's view as worked out for this frame: what everything that draws reads, and the only thing it reads. A game
/// whose view is made another way (mirrored, handed over by a headset) lists a system of its own in place of
/// <see cref="CameraSystem"/> that writes this, moves <see cref="MainCamera"/> and makes <see cref="CamerasComposed"/>.
/// </summary>
[NotAuthored]
public struct CameraView : IComponent
{
    /// <summary>Right-handed, depth 0 to 1, row vectors. Not jittered.</summary>
    public Matrix4x4 View, Projection;
    public Vector3 Position, Forward, Up;
    /// <summary>Width over height.</summary>
    public float Aspect;
}

/// <summary>The size in pixels the main camera draws to. A service of the world: the window sets it.</summary>
public sealed class CameraTarget
{
    public int Width, Height;
    /// <summary>1 while there is no size (a minimized window).</summary>
    public float Aspect => Width > 0 && Height > 0 ? (float)Width / Height : 1;
}

/// <summary>Order mark: every active camera's <see cref="CameraView"/> is this frame's and <see cref="MainCamera"/> is on the one that draws.</summary>
public struct CamerasComposed { }

public static class Cameras
{
    /// <summary>The view of a camera that stands at <paramref name="at"/> (its scale does not count).</summary>
    public static void Compose(in Camera camera, in WorldTransform at, float aspect, out CameraView view)
    {
        view.Position = at.Position;
        view.Forward = Vector3.Transform(-Vector3.UnitZ, at.Rotation);
        view.Up = Vector3.Transform(Vector3.UnitY, at.Rotation);
        view.Aspect = aspect;
        view.View = Matrix4x4.CreateLookAt(at.Position, at.Position + view.Forward, view.Up);
        view.Projection = camera.OrthographicHeight > 0
            ? Matrix4x4.CreateOrthographic(camera.OrthographicHeight * aspect, camera.OrthographicHeight, camera.Near, camera.Far)
            : Matrix4x4.CreatePerspectiveFieldOfView(camera.FieldOfView, aspect, camera.Near, camera.Far);
    }
}

/// <summary>
/// Works out the <see cref="CameraView"/> of every <see cref="ActiveCamera"/> and gives <see cref="MainCamera"/> to the one
/// with the highest <see cref="Camera.Priority"/>, the lowest id among equals. Needs the world's <see cref="CameraTarget"/>
/// service. Not ticked while no camera is active.
/// </summary>
[System(ESystemCategory.LateUpdate)]
public sealed class CameraSystem : EcsSystem
{
    readonly CameraTarget target;
    readonly EcsFilter active, main;

    public CameraSystem(EcsWorld world)
    {
        target = world.Service<CameraTarget>();
        active = world.Filter().With<ActiveCamera>().With<Camera>().With<WorldTransform>().Build();
        main = world.Filter().With<MainCamera>().Build(gateSystem: false);
        Order().Needs<TransformsCurrent>(optional: true).Makes<CamerasComposed>();
    }

    public override void Tick(EcsWorld world)
    {
        float aspect = target.Aspect;
        int best = 0, priority = 0;
        foreach (int id in active)
        {
            ref readonly var camera = ref world.Get<Camera>(id);
            Cameras.Compose(in camera, in world.Get<WorldTransform>(id), aspect, out world.GetOrAddComponent<CameraView>(id));
            if (best != 0 && (camera.Priority < priority || camera.Priority == priority && id > best)) continue;
            best = id; priority = camera.Priority;
        }
        // (the filter can be ticked empty when its last camera went this tick)
        if (best == 0 || world.Have<MainCamera>(best)) return;
        world.RemoveAll<MainCamera>();
        world.Add<MainCamera>(best);
    }
}
