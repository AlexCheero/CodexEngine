using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Lighting;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Tests;

using Compose = CodexEngine.Cameras.Cameras;
using Framework = Microsoft.Xna.Framework;
using Matrix4x4 = System.Numerics.Matrix4x4;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

/// <summary>Camera components: the matrices, and which camera draws.</summary>
static class CameraTests
{
    const ESystemCategory Cat = ESystemCategory.LateUpdate;
    static readonly Camera Plain = new() { FieldOfView = MathF.PI / 2, Near = 1, Far = 101 };

    static void Same(in Matrix4x4 a, in Matrix4x4 b, float tolerance, string what)
    {
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++)
            Check.Near(a[r, c], b[r, c], tolerance * MathF.Max(1, MathF.Abs(b[r, c])), $"{what}: M{r + 1}{c + 1}");
    }

    static WorldTransform At(Vector3 position, Quaternion? turn = null, float scale = 1) => new() { Position = position, Rotation = turn ?? Quaternion.Identity, Scale = scale };

    [Test]
    public static void PerspectiveByHand()
    {
        // (a quarter turn to the left: -Z comes to -X; the scale does not count)
        var at = At(new(10, 2, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), 5);
        Compose.Compose(in Plain, in at, 2, out var view);
        Same(view.View, new Matrix4x4(0, 0, 1, 0, 0, 1, 0, 0, -1, 0, 0, 0, 3, -2, -10, 1), 1e-5f, "view");
        Same(view.Projection, new Matrix4x4(.5f, 0, 0, 0, 0, 1, 0, 0, 0, 0, -1.01f, -1, 0, 0, -1.01f, 0), 1e-5f, "projection");
        Check.That((view.Forward - new Vector3(-1, 0, 0)).Length() < 1e-5f && (view.Up - Vector3.UnitY).Length() < 1e-5f && view.Position == at.Position && view.Aspect == 2, "the rest of the view");
        var clip = Vector4.Transform(new Vector4(9, 2, 3, 1), view.View * view.Projection);
        Check.Near(clip.Z / clip.W, 0, 1e-5f, "the near plane is depth 0");
        clip = Vector4.Transform(new Vector4(-91, 2, 3, 1), view.View * view.Projection);
        Check.Near(clip.Z / clip.W, 1, 1e-5f, "the far plane is depth 1");
    }

    [Test]
    public static void OrthographicByHand()
    {
        var camera = Plain with { OrthographicHeight = 10 };
        Compose.Compose(in camera, At(new(0, 0, 5)), 2, out var view);
        Same(view.View, new Matrix4x4(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, -5, 1), 1e-5f, "view");
        Same(view.Projection, new Matrix4x4(.1f, 0, 0, 0, 0, .2f, 0, 0, 0, 0, -.01f, 0, 0, 0, -.01f, 1), 1e-6f, "projection");
    }

    [Test]
    public static void TheFrameworksNumbers()
    {
        foreach (float aspect in new[] { .5f, 1, 16f / 9 })
        foreach (float field in new[] { .02f, MathF.PI / 3, 3 })
        foreach (float high in new[] { 0, 12f })
        {
            var camera = new Camera { FieldOfView = field, Near = .1f, Far = 9000, OrthographicHeight = high };
            var at = At(new(-310.5f, 42, 1730), Quaternion.CreateFromYawPitchRoll(.7f, -.4f, .2f));
            Compose.Compose(in camera, in at, aspect, out var view);
            var eye = at.Position.ToFramework();
            Same(view.View, Framework.Matrix.CreateLookAt(eye, eye + view.Forward.ToFramework(), view.Up.ToFramework()).ToNumerics(), 1e-5f, "view");
            Same(view.Projection, (high > 0 ? Framework.Matrix.CreateOrthographic(high * aspect, high, .1f, 9000)
                : Framework.Matrix.CreatePerspectiveFieldOfView(field, aspect, .1f, 9000)).ToNumerics(), 1e-5f, "projection");
            Same(view.View.ToFramework().ToNumerics(), view.View, 0, "there and back");
        }
    }

    static (EcsWorld World, EcsPipeline<ESystemCategory> Pipeline, CameraTarget Target) Make()
    {
        var world = new EcsWorld();
        var target = new CameraTarget { Width = 200, Height = 100 };
        world.SetService(target);
        var pipeline = new EcsPipeline<ESystemCategory>(world, Cat) { Profile = true };
        pipeline.Register(Cat, w => new CameraSystem(w));
        return (world, pipeline, target);
    }

    static int Put(EcsWorld world, int priority, bool active = true)
    {
        int id = world.Create();
        world.Add(id, Plain with { Priority = priority });
        world.Add(id, At(new(id, 0, 0)));
        if (active) world.Add<ActiveCamera>(id);
        return id;
    }

    static void Draws(EcsWorld world, int expected, string what)
    {
        var main = world.Filter().With<MainCamera>().Build(gateSystem: false);
        var ids = new List<int>();
        foreach (int id in main) ids.Add(id);
        Check.That(ids.Count == 1 && ids[0] == expected, $"{what}: camera {expected} draws, not {string.Join(", ", ids)}");
    }

    [Test]
    public static void TheHighestPriorityDrawsThenTheLowestId()
    {
        var (world, pipeline, target) = Make();
        int a = Put(world, 0), b = Put(world, 5), c = Put(world, 5), off = Put(world, 9, active: false);
        pipeline.Tick(Cat);
        Draws(world, b, "of two equals the first made");
        Check.That(world.Get<CameraView>(c).Position.X == c && world.Get<CameraView>(a).Aspect == 2, "every active camera has its view");
        Check.That(!world.Have<CameraView>(off), "one that is not active has none");
        world.Get<Camera>(c).Priority = 6;
        pipeline.Tick(Cat);
        Draws(world, c, "raised");
        world.Remove<ActiveCamera>(c);
        pipeline.Tick(Cat);
        Draws(world, b, "no longer active");
        world.Delete(b);
        pipeline.Tick(Cat);
        Draws(world, a, "deleted");
        // (the order the filter holds them in does not count)
        world.Add<ActiveCamera>(c);
        world.Get<Camera>(c).Priority = world.Get<Camera>(a).Priority;
        pipeline.Tick(Cat);
        Draws(world, a, "an equal that came later");
        target.Width = target.Height = 0;
        pipeline.Tick(Cat);
        Check.That(world.Get<CameraView>(a).Aspect == 1, "a window of no size");
    }

    [Test]
    public static void WithoutAnActiveCameraTheSystemRests()
    {
        var (world, pipeline, _) = Make();
        int id = Put(world, 0, active: false);
        pipeline.Tick(Cat);
        Check.That(!world.Have<CameraView>(id) && !world.HasAny<MainCamera>(), "nothing is worked out");
        Check.That(Runs(pipeline) == 0, "not ticked");
        world.Add<ActiveCamera>(id);
        pipeline.Tick(Cat);
        Check.That(Runs(pipeline) == 1, "ticked once there is one");
        world.Remove<ActiveCamera>(id);
        pipeline.Tick(Cat);
        Check.That(Runs(pipeline) == 1 && world.Have<MainCamera>(id), "at rest again, the last view kept");
    }

    static int Runs(EcsPipeline<ESystemCategory> pipeline) => pipeline.Registrations[0].ProfiledRuns;

    [Test]
    public static void WhatAnAuthorSees()
    {
        var known = new ComponentCatalog();
        foreach (var name in new[] { "Camera", "ActiveCamera", "SunLight" }) Check.That(known.Find(name) != null, name + " can be authored");
        foreach (var name in new[] { "MainCamera", "CameraView" }) Check.That(known.Find(name) == null, name + " cannot");
    }

    [Test]
    public static void NoGarbage()
    {
        var (world, pipeline, _) = Make();
        int a = Put(world, 0), b = Put(world, 1);
        for (int i = 0; i < 200; i++) Turn(i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) Turn(i);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(bytes == 0, $"1000 ticks with the cameras taking turns allocate {bytes} bytes");
        void Turn(int i) { world.Get<Camera>(a).Priority = i % 3; pipeline.Tick(Cat); }
    }
}
