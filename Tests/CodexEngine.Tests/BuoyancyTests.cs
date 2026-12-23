using CodexECS;
using CodexEngine.Dynamics;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>Bodies in water float by their weight and are carried by it.</summary>
static class BuoyancyTests
{
    sealed class Pool : IDisposable
    {
        public readonly CollisionWorld Physics = new();
        public readonly EcsWorld World = new();
        public readonly WaterHeights Heights = new();
        public readonly int Water;
        readonly EcsSystem[] systems;

        public Pool(N.Vector3 flow = default, Symbol surface = default)
        {
            World.SetService(Physics);
            World.SetService(Heights);
            systems = [new PhysicsBodySystem(World), new BuoyancySystem(World), new PhysicsStepSystem(World), new BodyPlaceSystem(World)];
            Water = World.Create();
            var water = ComponentMeta<WaterVolume>.GetDefault();
            water.HalfExtents = new(20, 5, 20); water.Flow = flow; water.Surface = surface;
            World.Add(Water, water);
            World.Add(Water, new WorldTransform { Position = new(0, -5, 0), Rotation = N.Quaternion.Identity, Scale = 1 });
        }

        public int Crate(float mass, float y, float buoyancy = 0)
        {
            int id = World.Create();
            var body = ComponentMeta<PhysicsBody>.GetDefault();
            body.HalfExtents = new(.5f); body.Mass = mass;
            World.Add(id, body);
            World.Add(id, new WorldTransform { Position = new(0, y, 0), Rotation = N.Quaternion.Identity, Scale = 1 });
            var floating = ComponentMeta<Floating>.GetDefault();
            floating.Buoyancy = buoyancy;
            World.Add(id, floating);
            return id;
        }

        public N.Vector3 At(int id) => World.Get<WorldTransform>(id).Position;

        public void Run(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                World.Add(World.Create(), new PhysicsStepRequest { Dt = 1 / 60f, Substeps = 1 });
                foreach (var s in systems) { s.Tick(World); World.Sync(); }
            }
        }

        public void Dispose() { Physics.Dispose(); }
    }

    /// <summary>A cubic metre of 250 kg floats three quarters out; one of 2000 kg sinks.</summary>
    [Test]
    public static void ThingsFloatByTheirDensity()
    {
        using var pool = new Pool();
        int cork = pool.Crate(250, 1), stone = pool.Crate(2000, 0);
        pool.World.Get<WorldTransform>(stone).Position.X = 5;
        pool.Run(900);
        Check.Near(pool.At(cork).Y, .25f, .06f, "a quarter of it is under");
        Check.Near(pool.World.Get<Submersion>(cork).Share, .25f, .06f, "as it is told");
        Check.That(pool.At(stone).Y < -8, "the stone goes down");
    }

    [Test]
    public static void CurrentsCarryWhatFloats()
    {
        using var pool = new Pool(new(1, 0, 0));
        int raft = pool.Crate(500, 0);
        pool.Run(600);
        Check.That(pool.At(raft).X > 2, "it drifts along");
    }

    /// <summary>A surface that the game raises lifts what is on it, though it slept.</summary>
    [Test]
    public static void WavesLiftWhatFloats()
    {
        using var pool = new Pool(surface: "swell");
        float level = 0;
        pool.Heights.Set("swell", (_, _) => level);
        int raft = pool.Crate(500, 0);
        pool.Run(600);
        float was = pool.At(raft).Y;
        level = 1.5f;
        pool.Run(600);
        Check.Near(pool.At(raft).Y - was, 1.5f, .1f, "it rises with the water");
        Check.Near(pool.World.Get<Submersion>(raft).Surface, 1.5f, .001f, "the surface is told");
    }
}
