using System.Numerics;
using CodexECS;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using CodexEngine.Waters;
using Solid = CodexEngine.Runtime.Vector3;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Quaternion = System.Numerics.Quaternion;

namespace PondSample;

/// <summary>The solver's upright body of a <see cref="Walker"/>. Made by <see cref="WalkSystem"/>; it goes with the component.</summary>
public struct WalkerBody : IComponent
{
    public CharacterMotor Motor;
    /// <summary>The feet a tick ago, for a picture between two ticks.</summary>
    public Vector3 Was;
    static void Cleanup(ref WalkerBody b) { b.Motor?.Dispose(); b = default; }
}

/// <summary>Moves the walkers by their input: over the ground, up steps, slower the deeper they stand in water.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class WalkSystem : EcsSystem
{
    const float Height = 1.8f, Radius = .3f, Gravity = 9.81f;
    readonly CollisionWorld physics;
    readonly WaterField water;
    readonly EcsFilter fresh, walkers;
    readonly List<int> make = new();

    public WalkSystem(EcsWorld world)
    {
        physics = world.Service<CollisionWorld>();
        water = world.Service<WaterField>();
        fresh = world.Filter().With<Walker>().With<LocalTransform>().Without<WalkerBody>().Build();
        walkers = world.Filter().With<Walker>().With<WalkerInput>().With<WalkerBody>().Build();
    }

    public override void Tick(EcsWorld world)
    {
        make.Clear();
        foreach (int id in fresh) make.Add(id);
        foreach (int id in make)
        {
            var feet = world.Get<LocalTransform>(id).Position;
            world.Add(id, new WalkerBody { Motor = physics.CreateCharacterMotor(Solid.FromNumerics(feet), Height, Radius, 50, .35f, .02f, Layers.Walker, Layers.Solid), Was = feet });
        }
        foreach (int id in walkers)
        {
            ref var walker = ref world.Get<Walker>(id);
            ref var body = ref world.Get<WalkerBody>(id);
            ref readonly var input = ref world.Get<WalkerInput>(id);
            body.Was = body.Motor.Feet.ToNumerics();

            var way = Vector3.Transform(new(input.Move.X, 0, -input.Move.Y), Quaternion.CreateFromAxisAngle(Vector3.UnitY, walker.Yaw));
            float deep = Math.Clamp(water.Depth(body.Was), 0, 1.4f);
            way *= walker.Speed * (1 - .5f * deep);

            if (body.Motor.Supported && walker.Rise <= 0) walker.Rise = input.Jump ? walker.JumpSpeed : -.5f;
            else walker.Rise = body.Motor.Ceiling && walker.Rise > 0 ? 0 : walker.Rise - Gravity * PondSession.TickSeconds;

            var feet = body.Motor.Move(new Solid(way.X, walker.Rise, way.Z), PondSession.TickSeconds).ToNumerics();
            Transforms.Set(world, id, new LocalTransform { Position = feet, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, walker.Yaw), Scale = 1 });
        }
    }
}

/// <summary>Opens or closes the door the walker looks at.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class UseSystem : EcsSystem
{
    const float Reach = 2.4f;
    readonly EcsFilter walkers, doors;

    public UseSystem(EcsWorld world)
    {
        walkers = world.Filter().With<Walker>().With<WalkerInput>().With<LocalTransform>().Build();
        doors = world.Filter().With<Door>().With<WorldTransform>().Build();
        Order().After<WalkSystem>();
    }

    public override void Tick(EcsWorld world)
    {
        foreach (int id in walkers)
        {
            if (!world.Get<WalkerInput>(id).Use) continue;
            int door = InReach(world, doors, id);
            if (door == 0) continue;
            ref var opened = ref world.Get<Door>(door);
            opened.Open = !opened.Open;
        }
    }

    /// <summary>The nearest door before the walker's eyes, or 0. The client asks too, for its hint.</summary>
    public static int InReach(EcsWorld world, EcsFilter doors, int walker)
    {
        ref readonly var who = ref world.Get<Walker>(walker);
        var eyes = world.Get<LocalTransform>(walker).Position + new Vector3(0, who.EyeHeight, 0);
        var look = Vector3.Transform(-Vector3.UnitZ, who.Facing);
        int found = 0;
        float nearest = Reach;
        foreach (int id in doors)
        {
            var way = world.Get<WorldTransform>(id).Position - eyes;
            // (how high it is does not matter: a door is as tall as who opens it)
            float away = new Vector2(way.X, way.Z).Length();
            if (away >= nearest || way.X * look.X + way.Z * look.Z < .5f * away * new Vector2(look.X, look.Z).Length()) continue;
            nearest = away; found = id;
        }
        return found;
    }
}

/// <summary>Throws a ball from the walker's hand, and takes the oldest away when too many lie about.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class ThrowSystem : EcsSystem
{
    const float Speed = 13;
    readonly PrefabLibrary prefabs;
    readonly EcsFilter walkers, balls;
    readonly List<int> throwing = new();

    public ThrowSystem(EcsWorld world)
    {
        prefabs = world.Service<PrefabLibrary>();
        walkers = world.Filter().With<Walker>().With<WalkerInput>().With<LocalTransform>().Build();
        balls = world.Filter().With<Thrown>().Build(gateSystem: false);
        Order().After<WalkSystem>();
    }

    public override void Tick(EcsWorld world)
    {
        throwing.Clear();
        foreach (int id in walkers) if (world.Get<WalkerInput>(id).Throw) throwing.Add(id);
        foreach (int id in throwing)
        {
            var walker = world.Get<Walker>(id);
            int count = 0, oldest = 0, newest = 0;
            foreach (int ball in balls)
            {
                int number = world.Get<Thrown>(ball).Number;
                count++;
                newest = Math.Max(newest, number);
                if (oldest == 0 || number < world.Get<Thrown>(oldest).Number) oldest = ball;
            }
            if (count >= Math.Max(1, walker.MostBalls)) world.Delete(oldest);

            var look = Vector3.Transform(-Vector3.UnitZ, walker.Facing);
            var hand = world.Get<LocalTransform>(id).Position + new Vector3(0, walker.EyeHeight - .15f, 0) + look * .55f;
            int made = prefabs.Spawn(world, "Ball");
            Transforms.Set(world, made, new LocalTransform { Position = hand, Rotation = Quaternion.Identity, Scale = 1 });
            world.Get<Thrown>(made).Number = newest + 1;
            world.Add(made, new Launch { Velocity = look * Speed + new Vector3(0, 1.2f, 0) });
            Cue.Add(world, CueKind.Throw, hand, look, .6f);
        }
    }
}
