using System;
using System.Collections.Generic;
using CodexECS;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;

namespace CodexEngine.Dynamics
{
    /// <summary>
    /// A box of water, its top face the surface. A body with <see cref="Floating"/> inside it is carried, slowed and drawn along.
    /// </summary>
    public struct WaterVolume : IComponent
    {
        [Box] public N.Vector3 HalfExtents;
        [Tooltip("kg/m³: fresh water 1000, the sea 1025"), Range(1, 20000)] public float Density;
        [Tooltip("The current, in m/s, in this entity's space")] public N.Vector3 Flow;
        [Tooltip("How much it slows what moves through it"), Range(0, 10)] public float Drag;
        [Range(0, 10)] public float TurnDrag;
        [Tooltip("A height function the game registered with WaterHeights, for waves and tides. Empty: flat")] public Symbol Surface;
        static WaterVolume Default => new() { HalfExtents = new(10, 2, 10), Density = 1000, Drag = .5f, TurnDrag = .05f };
    }

    /// <summary>Makes an entity's body (<see cref="BodyRef"/>) feel the water it is in.</summary>
    public struct Floating : IComponent
    {
        [Tooltip("0: floats by its weight and size, as real things do. 1 hangs in the water, 2 floats half out, below 1 sinks"), Range(0, 10)] public float Buoyancy;
        [Tooltip("Times the water's own drag"), Range(0, 10)] public float Drag;
        [Tooltip("Metres between the points the surface's tilt is felt from: about its length"), Range(.01f, 100)] public float Span;
        static Floating Default => new() { Drag = 1, Span = 1 };
    }

    /// <summary>How deep a <see cref="Floating"/> body is, after <see cref="BuoyancySystem"/>: for splashes, swimming, sounds.</summary>
    [NotAuthored]
    public struct Submersion : IComponent
    {
        /// <summary>The share of its volume under water, 0 to 1.</summary>
        public float Share;
        /// <summary>The surface's height above it, in the world. Only while <see cref="Water"/> is something.</summary>
        public float Surface;
        /// <summary>The volume it is in, or none.</summary>
        public Entity Water;
    }

    /// <summary>The surface's height over (x, z) of the world, in metres above the volume's top. Called on the simulation's thread; allocate nothing, and give the same for the same tick.</summary>
    public delegate float WaterHeight(float x, float z);

    /// <summary>A service with the height functions <see cref="WaterVolume.Surface"/> names.</summary>
    public sealed class WaterHeights
    {
        readonly Dictionary<Symbol, WaterHeight> surfaces = new();
        public void Set(Symbol name, WaterHeight height) => surfaces[name] = height;
        public WaterHeight Find(Symbol name) => surfaces.TryGetValue(name, out var h) ? h : null;
    }

    /// <summary>Where the surface over a point is and which way it faces there.</summary>
    public readonly record struct WaterPoint(N.Vector3 Position, N.Vector3 Normal);

    public static class WaterQueries
    {
        /// <summary>The volume whose surface is highest among those that hold <paramref name="point"/> or have it above them, or 0. A point over the water counts: check the height.</summary>
        public static int VolumeAt(EcsWorld world, EcsFilter volumes, N.Vector3 point, WaterHeights heights, float span, out WaterPoint surface)
        {
            int found = 0;
            surface = default;
            foreach (int id in volumes)
            {
                ref readonly var water = ref world.Get<WaterVolume>(id);
                ref readonly var place = ref world.Get<WorldTransform>(id);
                var half = water.HalfExtents * place.Scale;
                var local = N.Vector3.Transform(point - place.Position, N.Quaternion.Conjugate(place.Rotation));
                if (MathF.Abs(local.X) > half.X || MathF.Abs(local.Z) > half.Z || local.Y < -half.Y) continue;
                var up = N.Vector3.Transform(N.Vector3.UnitY, place.Rotation);
                var at = place.Position + N.Vector3.Transform(new(local.X, half.Y, local.Z), place.Rotation);
                var normal = up;
                if (!water.Surface.IsEmpty && heights?.Find(water.Surface) is { } height)
                {
                    float h = span * .5f, x = at.X, z = at.Z;
                    float dx = height(x + h, z) - height(x - h, z), dz = height(x, z + h) - height(x, z - h);
                    at.Y += height(x, z);
                    normal = N.Vector3.Normalize(new(-dx / span, 1, -dz / span));
                }
                if (found != 0 && at.Y <= surface.Position.Y) continue;
                found = id;
                surface = new(at, normal);
            }
            return found;
        }
    }

    /// <summary>
    /// Floats every <see cref="Floating"/> body by the part of it that is under water. List it after PhysicsBodySystem and before
    /// PhysicsStepSystem. Bodies asleep in still water cost nothing; waves and currents keep theirs awake. Every body
    /// looks at every volume, so make a sea one volume rather than hundreds.
    /// </summary>
    [System(ESystemCategory.FixedUpdate)]
    public sealed class BuoyancySystem : EcsSystem
    {
        readonly WaterHeights heights;
        readonly EcsFilter floating, volumes, requests, unread;
        readonly ComponentsPool<BodyRef> refs;
        readonly List<int> ids = new();

        public BuoyancySystem(EcsWorld world)
        {
            world.TryService(out heights);
            floating = world.Filter().With<Floating>().With<BodyRef>().With<Submersion>().Build();
            unread = world.Filter().With<Floating>().With<BodyRef>().Without<Submersion>().Build();
            volumes = world.Filter().With<WaterVolume>().With<WorldTransform>().Build(gateSystem: false);
            requests = world.Filter().With<PhysicsStepRequest>().Build();
            refs = world.GetComponentsPool<BodyRef>();
            Order().Needs<BodiesMade>();
        }

        public override void Tick(EcsWorld world)
        {
            ids.Clear();
            foreach (int id in unread) ids.Add(id);
            foreach (int id in ids) world.Add(id, default(Submersion));
            float dt = EntityBodies.PendingTime(world, requests);
            if (!(dt > 0)) return;
            foreach (int id in floating)
            {
                if (!refs[id].IsLive) continue;
                var body = refs[id].Body;
                ref readonly var how = ref world.Get<Floating>(id);
                ref var state = ref world.Get<Submersion>(id);
                int at = WaterQueries.VolumeAt(world, volumes, body.CenterOfMass.ToNumerics(), heights, Math.Max(.01f, how.Span), out var surface);
                if (at == 0) { state = default; continue; }
                ref readonly var water = ref world.Get<WaterVolume>(at);
                bool moving = water.Flow != default || !water.Surface.IsEmpty;
                if (body.IsSleeping && !moving && state.Water.Val == world.GetById(at).Val && state.Surface == surface.Position.Y) continue;
                state.Water = world.GetById(at);
                state.Surface = surface.Position.Y;
                var flow = N.Vector3.Transform(water.Flow, world.Get<WorldTransform>(at).Rotation);
                state.Share = body.Float(Vector3.FromNumerics(surface.Position), Vector3.FromNumerics(surface.Normal), water.Density, how.Buoyancy,
                    water.Drag * how.Drag, water.TurnDrag * how.Drag, Vector3.FromNumerics(flow), dt);
            }
        }
    }
}

namespace CodexEngine.Runtime
{
    public readonly partial struct RigidBody
    {
        /// <summary>The body's centre of mass, in the world.</summary>
        public Vector3 CenterOfMass => CollisionWorld.Managed(World.Bodies.GetCenterOfMassPosition(Id));

        /// <summary>
        /// Lets a fluid whose surface is the plane through <paramref name="surface"/> act on the body for <paramref name="dt"/> seconds:
        /// what is under it is lifted, slowed and carried by <paramref name="flow"/>. The lift is by <paramref name="density"/> (kg/m³) and the body's
        /// own volume and mass, or with a <paramref name="buoyancy"/> above 0 so many times what would hold it up wholly under water.
        /// Returns the share of the body that is under.
        /// </summary>
        public float Float(Vector3 surface, Vector3 normal, float density, float buoyancy, float drag, float turnDrag, Vector3 flow, float dt)
        {
            if (!InWorld || !(dt > 0)) return 0;
            var body = World.BodyOf(Id);
            if (!body.IsDynamic()) return 0;
            body.GetSubmergedVolume(CollisionWorld.Native(surface), CollisionWorld.Native(normal), out float whole, out float under, out var centre);
            if (!(under > 0) || !(whole > 0)) return 0;
            if (!(buoyancy > 0)) buoyancy = density * whole * body.GetMotionPropertiesUnchecked().GetInverseMass();
            World.TouchBody(Id);
            if (IsSleeping) World.Bodies.ActivateBody(Id);
            body.ApplyBuoyancyImpulse(whole, under, centre, buoyancy, drag, turnDrag, CollisionWorld.Native(flow), CollisionWorld.Native(World.Gravity), dt);
            return Math.Min(1, under / whole);
        }
    }
}
