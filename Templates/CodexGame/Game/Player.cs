using CodexECS;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace CodexGame;

/// <summary>The collision layers, as the game numbers them.</summary>
public static class Layers
{
    public const byte World = 0, Things = 1, Player = 2;
    public const int Solid = 1 << World | 1 << Things;
}

/// <summary>Who the player is. The entity stands at their feet.</summary>
public struct Player : IComponent
{
    /// <summary>Radians. 0 looks along -Z; yaw grows to the left, pitch upward.</summary>
    [Degrees] public float Yaw, Pitch;
    [Tooltip("Metres a second"), Range(0, 20)] public float Speed;
    [Range(0, 20)] public float JumpSpeed;
    [Tooltip("Metres from the feet to the eyes"), Range(.5f, 2.5f)] public float EyeHeight;
    /// <summary>Upward speed, as jumps and falls have made it.</summary>
    public float Rise;
    static Player Default => new() { Speed = 4.5f, JumpSpeed = 4.6f, EyeHeight = 1.65f };
}

/// <summary>What the player is asked to do in this tick: the client writes it, a recording or the network could too.</summary>
public struct PlayerInput : IComponent
{
    /// <summary>Right and ahead, no longer than 1.</summary>
    public Vector2 Move;
    public bool Jump;
}

/// <summary>Where a scene puts the player, looking along its -Z.</summary>
public struct SpawnPoint : IComponent { }

/// <summary>The solver's upright body of a <see cref="Player"/>; it goes with the component.</summary>
public struct PlayerBody : IComponent
{
    public CharacterMotor Motor;
    /// <summary>The feet a tick ago, for a picture between two ticks.</summary>
    public Vector3 Was;
    static void Cleanup(ref PlayerBody b) { b.Motor?.Dispose(); b = default; }
}

/// <summary>Walks the player by their input.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class PlayerMoveSystem : EcsSystem
{
    const float Gravity = 9.81f;
    readonly CollisionWorld physics;
    readonly EcsFilter fresh, players;
    readonly List<int> make = new();

    public PlayerMoveSystem(EcsWorld world)
    {
        physics = world.Service<CollisionWorld>();
        fresh = world.Filter().With<Player>().With<LocalTransform>().Without<PlayerBody>().Build();
        players = world.Filter().With<Player>().With<PlayerInput>().With<PlayerBody>().Build();
    }

    public override void Tick(EcsWorld world)
    {
        // (components are added after the loop over the filter they change)
        make.Clear();
        foreach (int id in fresh) make.Add(id);
        foreach (int id in make)
        {
            var feet = world.Get<LocalTransform>(id).Position;
            var motor = physics.CreateCharacterMotor(CodexEngine.Runtime.Vector3.FromNumerics(feet), height: 1.8f, radius: .3f, slopeDegrees: 50, stepHeight: .35f, padding: .02f, Layers.Player, Layers.Solid);
            world.Add(id, new PlayerBody { Motor = motor, Was = feet });
        }
        foreach (int id in players)
        {
            ref var player = ref world.Get<Player>(id);
            ref var body = ref world.Get<PlayerBody>(id);
            ref readonly var input = ref world.Get<PlayerInput>(id);
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, player.Yaw);
            var way = Vector3.Transform(new(input.Move.X, 0, -input.Move.Y), turn) * player.Speed;
            if (body.Motor.Supported && player.Rise <= 0) player.Rise = input.Jump ? player.JumpSpeed : -.5f;
            else player.Rise = body.Motor.Ceiling && player.Rise > 0 ? 0 : player.Rise - Gravity * GameSession.TickSeconds;
            body.Was = body.Motor.Feet.ToNumerics();
            var feet = body.Motor.Move(new(way.X, player.Rise, way.Z), GameSession.TickSeconds).ToNumerics();
            Transforms.Set(world, id, new LocalTransform { Position = feet, Rotation = turn, Scale = 1 });
        }
    }
}
