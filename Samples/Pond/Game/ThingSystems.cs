using System.Numerics;
using CodexECS;
using CodexEngine.Dynamics;
using CodexEngine.Lighting;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using CodexEngine.Waters;
using Solid = CodexEngine.Runtime.Vector3;
using Vector3 = System.Numerics.Vector3;

namespace PondSample;

/// <summary>Turns the motor of a door's hinge to where the door should be. The joint does the rest.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class DoorSystem : EcsSystem
{
    readonly EcsFilter doors;
    readonly List<int> moved = new();

    public DoorSystem(EcsWorld world)
    {
        doors = world.Filter().With<Door>().With<HingeJoint>().With<WorldTransform>().Build();
        Order().After<UseSystem>().Before<JointSystem>();
    }

    public override void Tick(EcsWorld world)
    {
        moved.Clear();
        foreach (int id in doors)
        {
            ref readonly var door = ref world.Get<Door>(id);
            ref var hinge = ref world.Get<HingeJoint>(id);
            float target = door.Open ? door.OpenAngle : 0;
            if (hinge.Motor.Target == target) continue;
            hinge.Motor.Target = target;
            moved.Add(id);
        }
        foreach (int id in moved) Cue.Add(world, CueKind.Door, world.Get<WorldTransform>(id).Position, Vector3.UnitY, .7f);
    }
}

/// <summary>Moves the water's own clock on, so that what floats feels the waves the picture shows.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class WaterClockSystem(EcsWorld world) : EcsSystem
{
    readonly WaterField water = world.Service<WaterField>();
    public override void Tick(EcsWorld world) => water.Seconds += PondSession.TickSeconds;
}

/// <summary>Gives new bodies the speed they were made with.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class LaunchSystem : EcsSystem
{
    readonly EcsFilter waiting;
    readonly List<int> ids = new();

    public LaunchSystem(EcsWorld world)
    {
        waiting = world.Filter().With<Launch>().With<BodyRef>().Build();
        Order().Needs<BodiesMade>().Before<PhysicsStepSystem>();
    }

    public override void Tick(EcsWorld world)
    {
        ids.Clear();
        foreach (int id in waiting) ids.Add(id);
        foreach (int id in ids)
        {
            world.Get<BodyRef>(id).Body.SetLinearVelocity(Solid.FromNumerics(world.Get<Launch>(id).Velocity));
            world.Remove<Launch>(id);
        }
    }
}

/// <summary>Tells of what falls into the water.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class SplashSystem : EcsSystem
{
    readonly EcsFilter floating;
    readonly List<(Vector3 At, float Strength)> fell = new();

    public SplashSystem(EcsWorld world)
    {
        floating = world.Filter().With<Splashes>().With<Submersion>().With<BodyRef>().Build();
        Order().After<BuoyancySystem>().Needs<PhysicsStepped>();
    }

    public override void Tick(EcsWorld world)
    {
        fell.Clear();
        foreach (int id in floating)
        {
            ref var splashes = ref world.Get<Splashes>(id);
            ref readonly var how = ref world.Get<Submersion>(id);
            bool now = how.Share > .02f, came = now && !splashes.In;
            splashes.In = now;
            if (!came || !world.Get<BodyRef>(id).IsLive) continue;
            var body = world.Get<BodyRef>(id).Body;
            float down = -body.LinearVelocity.y;
            if (down < .8f) continue;
            var at = world.Get<WorldTransform>(id).Position;
            fell.Add((at with { Y = how.Surface }, down / 8));
        }
        foreach (var (at, strength) in fell) Cue.Add(world, CueKind.Splash, at, Vector3.UnitY, strength);
    }
}

/// <summary>Tells of balls that hit something, with the point and the way out of the surface, for a mark.</summary>
[System(ESystemCategory.FixedUpdate)]
public sealed class KnockSystem : EcsSystem
{
    readonly CollisionWorld physics;
    readonly EcsFilter balls;
    readonly List<(Vector3 At, Vector3 Normal, float Strength)> hits = new();

    public KnockSystem(EcsWorld world)
    {
        physics = world.Service<CollisionWorld>();
        balls = world.Filter().With<Thrown>().With<BodyRef>().With<WorldTransform>().Build();
        Order().Needs<PhysicsStepped>();
    }

    public override void Tick(EcsWorld world)
    {
        hits.Clear();
        foreach (int id in balls)
        {
            if (!world.Get<BodyRef>(id).IsLive) continue;
            ref var ball = ref world.Get<Thrown>(id);
            var was = ball.Velocity;
            var now = world.Get<BodyRef>(id).Body.LinearVelocity.ToNumerics();
            ball.Velocity = now;
            float change = (now - was).Length();
            if (change < 2.5f || was.LengthSquared() < 4 || (world.Have<Submersion>(id) && world.Get<Submersion>(id).Share > 0)) continue;
            // (scenery only: a mark on a thing that moves would have to go with it)
            var way = Vector3.Normalize(was);
            var from = world.Get<WorldTransform>(id).Position - way * .3f;
            if (physics.Raycast(Solid.FromNumerics(from), Solid.FromNumerics(way), out var hit, 1, 1 << Layers.World, QueryTriggerInteraction.Ignore))
                hits.Add((hit.point.ToNumerics(), hit.normal.ToNumerics(), change / 14));
        }
        foreach (var (at, normal, strength) in hits) Cue.Add(world, CueKind.Knock, at, normal, strength);
    }
}

/// <summary>Keeps every lantern's light where the lantern is.</summary>
[System(ESystemCategory.LateFixedUpdate)]
public sealed class LanternSystem : EcsSystem
{
    readonly EcsFilter lanterns;

    public LanternSystem(EcsWorld world)
    {
        lanterns = world.Filter().With<Lantern>().With<LocalLight>().With<WorldTransform>().Build();
        Order().Needs<TransformsCurrent>();
    }

    public override void Tick(EcsWorld world)
    {
        foreach (int id in lanterns)
        {
            ref readonly var place = ref world.Get<WorldTransform>(id);
            world.Get<LocalLight>(id).Position = place.Position + Vector3.Transform(world.Get<Lantern>(id).Offset * place.Scale, place.Rotation);
        }
    }
}
