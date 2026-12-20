using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Lighting;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// The picture of the open prefab or scene: the engine's stock frame over a world of the picture's own, which holds a
/// camera, a sun and a copy of every mesh. Nothing is added to the document's world. A scene's own sun lights it.
/// </summary>
public sealed class EntityPicture : IDisposable
{
    static readonly RenderQuality Tier = RenderQuality.Ultra with { TemporalSmoothing = false, MultiSampleCount = 4, LocalShadows = 0, LightShafts = false };

    readonly EcsWorld world = new();
    readonly EditorView view;
    readonly FrameContext frame;
    readonly PipelineHost host;
    /// <summary>The copies, one for each mesh of the document in turn.</summary>
    readonly List<int> copies = new();
    readonly int sun;
    float shadowReach;
    /// <summary>What the copies are of.</summary>
    EntityDocument shown;
    int revision;
    readonly GraphicsDevice gpu;
    readonly string content;
    /// <summary>The layer shown over the ground.</summary>
    string layer;

    /// <param name="content">The project's content folder: the ground's pictures are named from there.</param>
    public EntityPicture(GraphicsDevice gpu, EditorView view, MeshCache meshes, string content)
    {
        this.view = view; this.gpu = gpu; this.content = content;
        // (the cache finds the textures: they lie in folders of their own beside the meshes)
        frame = new FrameContext(gpu, Path.Combine(AppContext.BaseDirectory, "Content"), "")
        {
            SkyColor = new(.36f, .38f, .43f),
            Backdrop = EditorView.LinearOf(EditorView.Ground),
            // (a scene has thousands of things that far away are a dot)
            SmallestDrawn = 3,
        };
        frame.Library = new MeshLibrary(name => meshes.BatchOf(frame.Meshes, name));
        world.SetService(frame);
        world.SetService(view);

        int camera = world.Create();
        world.Add<CameraView>(camera); world.Add<MainCamera>(camera);
        sun = world.Create();
        world.Add<SunLight>(sun); world.Add<WorldTransform>(sun);

        // The stock frame with two changes: the camera is the view's, and the lines that stand among the meshes are drawn
        // into the scene, where its depth is.
        var asset = StockFrame.Default();
        asset[ESystemCategory.LateUpdate][0] = new PipelineEntry { Name = typeof(EditorCameraSystem).FullName };
        asset.Find(ESystemCategory.Draw, "Frame/Scene").Children.Add(new PipelineEntry { Name = typeof(EditorLinesPass).FullName });
        host = new PipelineHost(world, asset);
        Reach();
        StockFrame.Apply(host, Tier);
        StockFrame.Check(host);
    }

    /// <summary>Draws the document into the view's area of the back buffer, with the lines gathered for among its meshes.</summary>
    /// <param name="layer">A layer of the terrain to lay over the ground in colours, or null.</param>
    public void Draw(EntityDocument document, string layer = null)
    {
        Ground((document as SceneDocument)?.Terrain?.Terrain, layer);
        if (shown != document || revision != document.Revision) Copy(document);
        shown = document; revision = document.Revision;
        Reach();
        frame.Area = view.Area;
        host.Tick(ESystemCategory.LateUpdate);
        host.Tick(ESystemCategory.Draw);
    }

    void Ground(Runtime.Terrains.Terrain terrain, string wanted)
    {
        if (frame.Terrain?.Terrain != terrain)
        {
            frame.Terrain?.Dispose();
            frame.Terrain = terrain == null ? null : new TerrainRenderer(gpu, frame.Effect("Terrain"), terrain, content);
            layer = null;
            StockFrame.Apply(host, Tier);
        }
        if (frame.Terrain == null || layer == wanted) return;
        layer = wanted;
        int index = wanted == null ? -1 : terrain.Settings.LayerIndex(wanted);
        if (index < 0) frame.Terrain.ShowLayer(null);
        else frame.Terrain.ShowLayer(terrain.Layer(wanted), TerrainTools.Palette(terrain.Settings.Layers[index]));
    }

    void Copy(EntityDocument document)
    {
        int used = 0, own = 0;
        foreach (int id in document.Shown()) Take(id);
        for (int i = copies.Count - 1; i >= used; i--) { world.Delete(copies[i]); copies.RemoveAt(i); }
        world.Get<SunLight>(sun) = own != 0 ? document.World.Get<SunLight>(own) : new SunLight { Color = new(1, .96f, .88f), Intensity = 1 };
        world.Get<WorldTransform>(sun) = own != 0 ? document.World.Get<WorldTransform>(own) : new WorldTransform { Rotation = N.Quaternion.CreateFromYawPitchRoll(2.6f, -.9f, 0), Scale = 1 };

        void Take(int id)
        {
            if (own == 0 && document is SceneDocument && document.World.Have<SunLight>(id)) own = id;
            if (!document.World.Have<MeshRef>(id)) return;
            if (used == copies.Count) copies.Add(world.Create());
            int copy = copies[used++];
            world.GetOrAddComponent<MeshRef>(copy) = document.World.Get<MeshRef>(id);
            world.GetOrAddComponent<WorldTransform>(copy) = document.World.Get<WorldTransform>(id);
        }
    }

    /// <summary>Shadow maps that cover what the view shows, be it a cup or a ship: made again when that changes by much.</summary>
    void Reach()
    {
        float wanted = MathF.Pow(2, MathF.Ceiling(MathF.Log2(Math.Clamp(view.ShadowReach, 4, 2048))));
        if (wanted <= shadowReach && wanted >= shadowReach / 4) return;
        shadowReach = wanted;
        frame.Quality = Tier;
        frame.MakeShadows(wanted, wanted * 2);
    }

    public void Dispose() { host.Dispose(); frame.Dispose(); }
}

/// <summary>The editor's camera in place of CameraSystem: the view as <see cref="EditorView"/> has it.</summary>
[System(ESystemCategory.LateUpdate)]
public sealed class EditorCameraSystem : EcsSystem
{
    readonly EditorView view;
    readonly EcsFilter cameras;

    public EditorCameraSystem(EcsWorld world)
    {
        view = world.Service<EditorView>();
        cameras = world.Filter().With<MainCamera>().With<CameraView>().Build();
        Order().Makes<CamerasComposed>();
    }

    public override void Tick(EcsWorld world)
    {
        foreach (int id in cameras)
            world.Get<CameraView>(id) = new CameraView
            {
                View = view.ViewMatrix.ToNumerics(), Projection = view.Projection.ToNumerics(),
                Position = view.Eye, Forward = view.Forward, Up = view.Up, Aspect = (float)view.Area.Width / view.Area.Height,
            };
    }
}

/// <summary>The lines that stand among the meshes: the grid, the spheres of fields.</summary>
[System(ESystemCategory.Draw)]
public sealed class EditorLinesPass : FramePass
{
    readonly EditorView view;

    public EditorLinesPass(EcsWorld world) : base(world)
    {
        view = world.Service<EditorView>();
        Order().Needs<SceneDrawn>().Before<PostPass>();
    }

    public override void Tick(EcsWorld world) => view.DrawInside(linear: true);
}
