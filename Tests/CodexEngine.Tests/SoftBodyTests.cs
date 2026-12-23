using CodexECS;
using CodexEngine.Dynamics;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;
using Q = CodexEngine.Runtime.Quaternion;
using V = CodexEngine.Runtime.Vector3;

namespace CodexEngine.Tests;

/// <summary>Cloth: what is pinned stays, the rest hangs, the wind moves it, its entity carries it.</summary>
static class SoftBodyTests
{
    [Test]
    public static void ACurtainHangsFromItsPins()
    {
        using var world = new CollisionWorld();
        using var mesh = SoftMesh.Sheet(2, 1, 8, 4, (_, y) => y == 0, new SoftMaterial());
        var cloth = world.CreateSoftBody(mesh, new V(0, 5, 0), Q.AngleAxis(90, new V(1, 0, 0)), 1, new SoftMotion { Damping = 1 });
        for (int i = 0; i < 600; i++) world.Step(1 / 60f);
        var at = new N.Vector3[cloth.VertexCount];
        var normals = new N.Vector3[cloth.VertexCount];
        cloth.CopyVertices(at, normals);
        // (it was made lying flat, its top row at z = .5)
        Check.Near((at[0] - new N.Vector3(-1, 5, .5f)).Length(), 0, .01f, "a pinned corner stays");
        float low = at[^1].Y;
        Check.That(low < 4.15f && low > 3.9f, $"the rest hangs a metre below ({low})");
        Check.Near(normals[20].Length(), 1, .001f, "it has normals");
        var none = CodexAllocations(() => cloth.CopyVertices(at, normals));
        Check.That(none == 0, "reading allocates nothing");
        cloth.Dispose();
        Check.That(!cloth.IsLive, "it goes");
    }

    static long CodexAllocations(Action work)
    {
        work();
        long before = GC.GetAllocatedBytesForCurrentThread();
        work();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Test]
    public static void AFlagFollowsItsPoleAndTheWind()
    {
        using var physics = new CollisionWorld();
        var world = new EcsWorld();
        world.SetService(physics);
        world.SetService(new Wind { Velocity = new(0, 0, 8), Gusts = 0 });
        EcsSystem[] systems = [new ClothSystem(world), new PhysicsStepSystem(world)];
        int pole = world.Create();
        world.Add(pole, new LocalTransform { Position = new(0, 5, 0), Rotation = N.Quaternion.Identity, Scale = 1 });
        world.Add(pole, ComponentMeta<Cloth>.GetDefault());
        for (int i = 0; i < 240; i++)
        {
            if (i == 120) { world.Get<LocalTransform>(pole).Position = new(1, 5, 0); Transforms.Update(world, pole); }
            world.Add(world.Create(), new PhysicsStepRequest { Dt = 1 / 60f, Substeps = 1 });
            foreach (var s in systems) { s.Tick(world); world.Sync(); }
        }
        var body = world.Get<ClothRef>(pole).Body;
        var at = new N.Vector3[body.VertexCount];
        body.CopyVertices(at, default);
        Check.Near((at[0] - new N.Vector3(0, 5.6f, 0)).Length(), 0, .03f, "the pole carries its edge");
        Check.That(at[16].Z > .3f, "the free edge streams downwind");
        world.Remove<Cloth>(pole);
        systems[0].Tick(world);
        Check.That(!world.Have<ClothRef>(pole) && !body.IsLive, "it goes with its component");
    }

    /// <summary>The wind is the same for the same time and place, and near its steady value.</summary>
    [Test]
    public static void WindIsRepeatable()
    {
        Wind a = new() { Velocity = new(5, 0, 0), Time = 3.5 }, b = new() { Velocity = new(5, 0, 0), Time = 3.5 };
        N.Vector3 sum = default;
        for (int i = 0; i < 1000; i++)
        {
            var place = new N.Vector3(i * .73f, 0, i * .31f);
            Check.That(a.At(place) == b.At(place), "the same");
            sum += a.At(place) / 1000;
        }
        Check.Near(sum.X, 5, .3f, "its mean is the steady wind");
    }
}
