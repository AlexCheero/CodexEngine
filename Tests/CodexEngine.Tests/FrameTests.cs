using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Lighting;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

using N = System.Numerics;

/// <summary>The frame's shared state and what fills its lists, without a device.</summary>
static class FrameTests
{
    const ESystemCategory Cat = ESystemCategory.LateUpdate;

    sealed class Scene
    {
        public readonly EcsWorld World = new();
        public readonly FrameContext Frame = new();
        public readonly EcsPipeline<ESystemCategory> Pipeline;
        public readonly int Camera;
        public int Loads;

        public Scene()
        {
            // (balls of radius 1 about (0, 1, 0))
            Frame.Library = new MeshLibrary(name =>
            {
                Loads++;
                if (name.StartsWith("none")) throw new FileNotFoundException(name + " is not there (as this test wants)");
                return new StaticMeshRenderer.Batch(new BoundingSphere(new Vector3(0, 1, 0), 1));
            });
            World.SetService(Frame);
            World.SetService(new CameraTarget { Width = 100, Height = 100 });
            Pipeline = new EcsPipeline<ESystemCategory>(World, Cat);
            Pipeline.Register(Cat, w => new CameraSystem(w));
            Pipeline.Register(Cat, w => new MeshGatherSystem(w));
            Camera = World.Create();
            World.Add(Camera, new Camera { FieldOfView = MathF.PI / 2, Near = .1f, Far = 100 });
            World.Add(Camera, new WorldTransform { Rotation = N.Quaternion.Identity, Scale = 1 });
            World.Add<ActiveCamera>(Camera);
        }

        public int Put(string mesh, float x, float y, float z, float opacity = 1, float scale = 1)
        {
            int id = World.Create();
            World.Add(id, new MeshRef { Mesh = mesh, Tint = new(1, .5f, .25f), Opacity = opacity });
            World.Add(id, new WorldTransform { Position = new(x, y, z), Rotation = N.Quaternion.Identity, Scale = scale });
            return id;
        }

        public void Tick() => Pipeline.Tick(Cat);

        public string Seen(DrawList list) => string.Join(",", list.Items.Take(list.Count).Select(i => i.Entity).Order());
    }

    [Test]
    public static void AListGrowsAndKeepsItsArray()
    {
        var list = new DrawList();
        int first = list.Items.Length;
        for (int i = 0; i < first * 3; i++) list.Add().Entity = i;
        Check.That(list.Count == first * 3 && list.Items.Length == first * 4, $"{list.Count} in {list.Items.Length}");
        for (int i = 0; i < list.Count; i++) Check.That(list.Items[i].Entity == i, "kept over growing");
        var items = list.Items;
        list.Clear();
        Check.That(list.Count == 0 && list.Add().Entity == 0 && list.Items == items, "an item after clearing is empty, in the same array");
    }

    [Test]
    public static void WhatTheCameraSeesIsGathered()
    {
        var s = new Scene();
        int ahead = s.Put("ball", 0, 0, -10), glass = s.Put("ball", 2, 0, -10, opacity: .5f);
        s.Put("ball", 0, 0, 10);
        s.Put("none", 0, 0, -10);
        s.Put("", 0, 0, -10);
        // (out of view by its place, in view by its size)
        int big = s.Put("ball", 40, 0, -10, scale: 30);
        s.Tick();
        Check.That(s.Seen(s.Frame.Opaque) == $"{ahead},{big}" && s.Seen(s.Frame.Blended) == $"{glass}", $"opaque {s.Seen(s.Frame.Opaque)}, blended {s.Seen(s.Frame.Blended)}");
        Check.That(s.Frame.Casters.Count == 0, "no shadow map, no casters");
        ref readonly var item = ref s.Frame.Blended.Items[0];
        Check.That(item.Opacity == .5f && item.Tint == new Vector3(1, .5f, .25f) && item.Mesh != null, "what the MeshRef says");
        Check.That(item.World.Translation == new Vector3(2, 0, -10) && item.Bounds.Center == new Vector3(2, 1, -10) && item.Bounds.Radius == 1, $"its place {item.World.Translation}, bounds {item.Bounds}");
        s.Tick();
        Check.That(s.Frame.Opaque.Count == 2 && s.Loads == 2, "gathered anew each frame, each file asked for once");
    }

    [Test]
    public static void PlacedLikeItsBounds()
    {
        var s = new Scene();
        int id = s.Put("ball", 1, 2, -20, scale: 3);
        s.World.Get<WorldTransform>(id).Rotation = N.Quaternion.CreateFromYawPitchRoll(.4f, 1.1f, -.6f);
        s.Tick();
        ref readonly var item = ref s.Frame.Opaque.Items[0];
        Check.That((Vector3.Transform(new Vector3(0, 1, 0), item.World) - item.Bounds.Center).Length() < 1e-4f && item.Bounds.Radius == 3, "the matrix and the bounds put the mesh in one place");
    }

    [Test]
    public static void ATurnOfTheCameraCountsAtOnce()
    {
        var s = new Scene();
        int ahead = s.Put("ball", 0, 0, -10), behind = s.Put("ball", 0, 0, 10);
        s.Tick();
        Check.That(s.Seen(s.Frame.Opaque) == $"{ahead}", "ahead");
        s.World.Get<WorldTransform>(s.Camera).Rotation = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, MathF.PI);
        s.Tick();
        Check.That(s.Seen(s.Frame.Opaque) == $"{behind}", "the same frame it turned");
        Check.That((s.Frame.Forward - new Vector3(0, 0, 1)).Length() < 1e-5f && s.Frame.Frustum.Matrix == s.Frame.View * s.Frame.Projection, "the context has the view");
    }

    [Test]
    public static void TheListsEmptyWithTheWorld()
    {
        var s = new Scene();
        int id = s.Put("ball", 0, 0, -10);
        s.Tick();
        s.World.Delete(id);
        s.Tick();
        Check.That(s.Frame.Opaque.Count == 0, "the last mesh went");
        s.Put("ball", 0, 0, -10);
        s.Tick();
        s.World.Delete(s.Camera);
        s.Tick();
        Check.That(s.Frame.Opaque.Count == 0, "the last camera went");
    }

    [Test]
    public static void TheSunOfTheScene()
    {
        var s = new Scene();
        s.Frame.SunColor = new Vector3(9);
        s.Tick();
        Check.That(s.Frame.SunColor == new Vector3(9), "without one it is the game's");
        int sun = s.World.Create();
        s.World.Add(sun, new SunLight { Color = new(1, .5f, 0), Intensity = 2 });
        // (looking straight down, so the sun stands overhead)
        s.World.Add(sun, new WorldTransform { Rotation = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitX, -MathF.PI / 2), Scale = 1 });
        s.Tick();
        Check.That(s.Frame.SunColor == new Vector3(2, 1, 0) && (s.Frame.SunDirection - Vector3.Up).Length() < 1e-5f, $"{s.Frame.SunColor} from {s.Frame.SunDirection}");
    }

    [Test]
    public static void GatheringBeforeTheCamerasIsRefused()
    {
        var world = new EcsWorld();
        world.SetService(new FrameContext());
        world.SetService(new CameraTarget());
        static PipelineAsset List(params Type[] systems)
        {
            var asset = new PipelineAsset();
            foreach (var system in systems) asset.Add(Cat, system);
            return asset;
        }
        string thrown = null;
        try { List(typeof(MeshGatherSystem), typeof(CameraSystem)).Build(world); } catch (PipelineOrderException e) { thrown = e.Message; }
        Check.That(thrown != null && thrown.Contains(nameof(CamerasComposed)), $"the message names the mark: {thrown}");
        List(typeof(TransformSystem), typeof(CameraSystem), typeof(MeshGatherSystem)).Build(world);
    }

    [Test]
    public static void TheEnginesEffectsComeWithABuild()
    {
        foreach (var name in new[] { "Surface", "AmbientOcclusion", "Temporal", "Post", "ShadowTiles", "CrossCubeSky" })
            Check.That(File.Exists(Path.Combine(AppContext.BaseDirectory, "Content", name + ".cfx")), name + ".cfx is in Content beside the program");
    }

    [Test]
    public static void NoGarbage()
    {
        var s = new Scene();
        for (int i = 0; i < 1000; i++) s.Put(i % 2 == 0 ? "ball" : "none", i % 20 - 10, 0, -20 - i % 50, i % 5 == 0 ? .5f : 1);
        for (int i = 0; i < 100; i++) s.Tick();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) s.Tick();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(s.Frame.Opaque.Count + s.Frame.Blended.Count > 300, "there is something to gather");
        Check.That(bytes == 0, $"200 frames of 1000 meshes allocate {bytes} bytes");
    }
}
