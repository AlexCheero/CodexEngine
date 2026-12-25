using CodexECS;
using CodexEngine.Cameras;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// A system that draws a part of the frame, on the world's <see cref="FrameContext"/>. The stock ones each call one of the
/// rendering parts; a game's own stands in the same list.
/// </summary>
public abstract class FramePass : EcsSystem
{
    protected readonly FrameContext Frame;
    protected FramePass(EcsWorld world) { Frame = world.Service<FrameContext>(); }

    /// <summary>
    /// Called by <see cref="StockFrame.Check"/>, and again when the targets were made again: add a line for each thing that is
    /// wrong. <see cref="FrameContext.Scene"/> is null before the first frame.
    /// </summary>
    public virtual void Check(List<string> problems) { }

    /// <summary>A line when a part this pass calls is missing.</summary>
    protected void Want(object part, string name, List<string> problems)
    {
        if (part == null) problems.Add($"{GetType().Name} is on and FrameContext.{name} is null.");
    }

    /// <summary>The same for the meshes' renderer, whose effect must also be the stock one.</summary>
    private protected void WantSurface(List<string> problems)
    {
        Want(Frame.Meshes, nameof(Frame.Meshes), problems);
        if (Frame.Meshes != null && !Frame.Surface.Complete)
            problems.Add($"{GetType().Name} draws with Surface.slang, and FrameContext.Meshes was made with another effect: give that its own pass.");
    }

    /// <summary>A line when the scene would lose its contents while a pass draws into another target.</summary>
    private protected void WantKeptScene(List<string> problems)
    {
        if (Frame.Scene != null && Frame.Scene.RenderTargetUsage != RenderTargetUsage.PreserveContents)
            problems.Add($"{GetType().Name} leaves FrameContext.Scene and comes back to it: it must be made with RenderTargetUsage.PreserveContents.");
    }
}

/// <summary>Takes the camera and the sun, and makes the scene's target for the picture's size and the tier.</summary>
[System(ESystemCategory.Draw)]
public sealed class FrameBeginPass : FramePass
{
    readonly FrameViewer viewer;

    public FrameBeginPass(EcsWorld world) : base(world)
    {
        viewer = new FrameViewer(world);
        Order().Needs<CamerasComposed>().Needs<DrawListsFilled>(optional: true).Makes<FrameOpen>();
    }

    public override void Tick(EcsWorld world)
    {
        // (no camera: the last view again. The lists are not touched: MeshGatherSystem cleared and filled them for this frame)
        if (!viewer.Take(world, Frame)) Frame.Jittered = Frame.Projection;
        if (Frame.MakeScene() && Frame.Host != null) StockFrame.Check(Frame.Host);
        if (Frame.SmoothsInTime) Frame.Jittered = Frame.Temporal.Jitter(Frame.Projection, Frame.Scene.Width, Frame.Scene.Height);
        Frame.MoveDither();
        if (Frame.HasTerrain) Frame.SeeTerrain();
        Frame.Materials?.Update();
        Frame.Shown = null;
        Frame.SunShadowsReady = Frame.LocalShadowsReady = false;
    }

    public override void Check(List<string> problems)
    {
        if (Frame.Quality == null) { problems.Add("FrameContext.Quality is null."); return; }
        if (Frame.Quality.TemporalSmoothing) Want(Frame.Temporal, nameof(Frame.Temporal), problems);
        if (Frame.Quality.TemporalSmoothing && Frame.Quality.MultiSampleCount > 0)
            problems.Add("FrameContext.Quality asks for temporal smoothing and multisampling: a tier takes one of them.");
    }
}

/// <summary>
/// Starts <see cref="FrameContext.Motion"/> and numbers the entities of <see cref="FrameContext.Opaque"/> that moved. A wheel or a
/// door that is an entity of its own is followed as one.
/// </summary>
[System(ESystemCategory.Draw)]
public sealed class MotionPass : FramePass
{
    /// <summary>By entity.</summary>
    Mover[] movers = new Mover[256];

    public MotionPass(EcsWorld world) : base(world) => Order().Needs<FrameOpen>().Makes<ObjectsTracked>().Before<SkyPass>();

    public override void Tick(EcsWorld world)
    {
        Frame.BeginMotion();
        for (int i = 0; i < Frame.Opaque.Count; i++)
        {
            ref var item = ref Frame.Opaque.Items[i];
            // (scenery has no entity, and does not move)
            if (item.Entity == 0) { item.Motion = 0; continue; }
            if (item.Entity >= movers.Length) Array.Resize(ref movers, Math.Max(item.Entity + 1, movers.Length * 2));
            item.Motion = Frame.Motion.Track(ref movers[item.Entity], item.World.ToNumerics());
        }
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.Motion, nameof(Frame.Motion), problems);
        Want(Frame.Occlusion, nameof(Frame.Occlusion), problems);
    }
}

/// <summary>Sorts the local lights of <see cref="FrameContext.LightWorlds"/> into the view's clusters.</summary>
[System(ESystemCategory.Draw)]
public sealed class LightClusterPass : FramePass
{
    public LightClusterPass(EcsWorld world) : base(world) => Order().Needs<FrameOpen>().Makes<ClustersBuilt>();

    public override void Tick(EcsWorld world)
    {
        Frame.Lights.Begin();
        for (int i = 0; i < Frame.LightWorlds.Count; i++) Frame.Lights.Collect(Frame.LightWorlds[i], Frame.Seconds);
        Frame.Lights.Build(Frame.View, Frame.Jittered, world.Jobs);
    }

    public override void Check(List<string> problems) => Want(Frame.Lights, nameof(Frame.Lights), problems);
}

/// <summary>Draws the casters into the sun's shadow map.</summary>
[System(ESystemCategory.Draw)]
public sealed class SunShadowPass : FramePass
{
    public SunShadowPass(EcsWorld world) : base(world) => Order().Needs<FrameOpen>().Makes<SunShadowsDrawn>();

    public override void Tick(EcsWorld world)
    {
        var map = Frame.SunShadows;
        var technique = Frame.Surface.Shadow;
        Frame.PlaceSun();
        Look();
        float smallest = Frame.SmallestDrawn;
        map.Begin();
        for (int cascade = 0; cascade < map.Cascades; cascade++)
        {
            map.BeginCascade(cascade);
            Frame.DrawTerrainCasters(map);
            Frame.Meshes.Camera(map.ViewProjection, Matrix.Identity, Frame.Eye);
            bool own = Frame.Materials != null;
            if (own) Frame.MaterialDraws.Begin(Frame, MaterialPass.Shadow, map.ViewProjection);
            for (int i = 0; i < Frame.Casters.Count; i++)
            {
                ref readonly var item = ref Frame.Casters.Items[i];
                // (one that small in a cascade leaves no more than a flicker in it)
                if (item.Bounds.Radius * 2 < smallest * map.Texel || !map.Intersects(item.Bounds) || !Falls(item.Bounds)) continue;
                Frame.Meshes.Draw(item.Mesh, item.World, technique, everySurface: true, item.Materials);
                if (own) Frame.MaterialDraws.Add(in item);
            }
            if (own) Frame.MaterialDraws.End();
        }
        Frame.SunShadowsReady = true;
    }

    /// <summary>The sides of the view and, for each, whether the light leads away from it.</summary>
    readonly Plane[] sides = new Plane[6];
    readonly bool[] away = new bool[6];

    void Look()
    {
        var view = Frame.Frustum;
        sides[0] = view.Near; sides[1] = view.Far; sides[2] = view.Left; sides[3] = view.Right; sides[4] = view.Top; sides[5] = view.Bottom;
        // (the planes face outwards, and light goes against the sun's direction)
        for (int i = 0; i < 6; i++) away[i] = Vector3.Dot(sides[i].Normal, Frame.SunShadows.Direction) <= 0;
    }

    /// <summary>Whether the shadow of something can be in view: not when it is past a side and the light leads it no nearer.</summary>
    bool Falls(in BoundingSphere bounds)
    {
        for (int i = 0; i < 6; i++) if (away[i] && sides[i].DotCoordinate(bounds.Center) > bounds.Radius) return false;
        return true;
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.SunShadows, nameof(Frame.SunShadows), problems);
        WantSurface(problems);
    }
}

/// <summary>Draws the casters round the local lights that matter most into their shadow tiles.</summary>
[System(ESystemCategory.Draw)]
public sealed class LocalShadowPass : FramePass
{
    public LocalShadowPass(EcsWorld world) : base(world) => Order().Needs<ClustersBuilt>().Makes<LocalShadowsDrawn>();

    public override void Tick(EcsWorld world)
    {
        var atlas = Frame.LocalShadows;
        var technique = Frame.Surface.Shadow;
        atlas.Select(Frame.Lights, Frame.Eye, Frame.Frustum);
        atlas.Begin();
        while (atlas.NextFace())
        {
            Frame.DrawTerrainCasters(atlas);
            Frame.Meshes.Camera(atlas.ViewProjection, Matrix.Identity, Frame.Eye);
            bool own = Frame.Materials != null;
            if (own) Frame.MaterialDraws.Begin(Frame, MaterialPass.Shadow, atlas.ViewProjection);
            for (int i = 0; i < Frame.Casters.Count; i++)
            {
                ref readonly var item = ref Frame.Casters.Items[i];
                if (!atlas.Intersects(item.Bounds)) continue;
                Frame.Meshes.Draw(item.Mesh, item.World, technique, everySurface: true, item.Materials);
                if (own) Frame.MaterialDraws.Add(in item);
            }
            if (own) Frame.MaterialDraws.End();
        }
        atlas.Apply(Frame.Lights);
        Frame.LocalShadowsReady = true;
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.LocalShadows, nameof(Frame.LocalShadows), problems);
        Want(Frame.Lights, nameof(Frame.Lights), problems);
        WantSurface(problems);
    }
}

/// <summary>
/// Binds and clears the scene and the surface target beside it, with the sky, or with
/// <see cref="FrameContext.Backdrop"/> when there is none.
/// </summary>
[System(ESystemCategory.Draw)]
public sealed class SkyPass : FramePass
{
    public SkyPass(EcsWorld world) : base(world) => Order().Needs<FrameOpen>().Makes<SceneOpen>();

    public override void Tick(EcsWorld world)
    {
        if (Frame.Sky != null)
        {
            Frame.Occlusion.BeginScene(Frame.Scene);
            Frame.Sky.LinearOutput = true;
            Frame.Sky.Draw(Frame.View, Frame.Jittered, ScreenSpaceAmbientOcclusion.SceneOnly);
            return;
        }
        Frame.Gpu.SetRenderTarget(Frame.Scene);
        Frame.Gpu.Clear(ClearOptions.Target | ClearOptions.DepthBuffer | ClearOptions.Stencil, new Vector4(Frame.Backdrop, 1), 1, 0);
        Frame.Occlusion.BeginOpaque(Frame.Scene);
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.Occlusion, nameof(Frame.Occlusion), problems);
        WantKeptScene(problems);
    }
}

/// <summary>
/// Draws <see cref="FrameContext.Terrain"/> and those beside it under the light the meshes have. <see cref="StockFrame.Apply"/> switches it off when there
/// is none.
/// </summary>
[System(ESystemCategory.Draw)]
public sealed class TerrainPass : FramePass
{
    readonly Vector3[] sky = new Vector3[6];
    static readonly BlendState WithoutNumbers = new() { Name = "CodexEngine.WithoutNumbers", ColorWriteChannels2 = ColorWriteChannels.None };

    public TerrainPass(EcsWorld world) : base(world) => Order().Needs<SceneOpen>().Needs<ClustersBuilt>()
        .Needs<SunShadowsDrawn>(optional: true).Needs<LocalShadowsDrawn>(optional: true).After<SkyPass>().Before<OcclusionPass>();

    public override void Tick(EcsWorld world)
    {
        if (Frame.Terrain != null) Draw(Frame.Terrain);
        foreach (var more in Frame.MoreTerrains) Draw(more);
    }

    void Draw(TerrainRenderer terrain)
    {
        var effect = terrain.Material;
        Frame.BindLight(effect);
        // (as Lit.frag.inc.slang spreads the sky's light: all of it from above, less from the sides and least from below)
        sky[0] = sky[1] = sky[4] = sky[5] = Frame.SkyColor * .7f;
        sky[2] = Frame.SkyColor; sky[3] = Frame.SkyColor * .4f;
        effect.Parameters["AmbientCube"].SetValue(sky);
        // (its effect writes no object numbers: the ground's stay 0)
        terrain.Blend = Frame.NumbersObjects ? WithoutNumbers : BlendState.Opaque;
        terrain.Draw(Frame.View, Frame.Jittered, Frame.Eye);
    }

    public override void Check(List<string> problems)
    {
        if (!Frame.HasTerrain) Want(Frame.Terrain, nameof(Frame.Terrain), problems);
        Want(Frame.Lights, nameof(Frame.Lights), problems);
        Want(Frame.Meshes, nameof(Frame.Meshes), problems);
    }
}

/// <summary>Draws <see cref="FrameContext.Opaque"/>, lit by the sun, the sky and the local lights.</summary>
[System(ESystemCategory.Draw)]
public sealed class OpaquePass : FramePass
{
    public OpaquePass(EcsWorld world) : base(world) => Order().Needs<SceneOpen>().Needs<ClustersBuilt>()
        .Needs<SunShadowsDrawn>(optional: true).Needs<LocalShadowsDrawn>(optional: true).Makes<OpaqueDrawn>();

    public override void Tick(EcsWorld world)
    {
        var surface = Frame.Surface;
        surface.Light(Frame);
        var technique = Frame.NumbersObjects ? surface.LitMoving : surface.Lit;
        bool refuse = Frame.Decals != null, own = Frame.Materials != null;
        if (own) Frame.MaterialDraws.Begin(Frame, MaterialPass.Opaque, Frame.View * Frame.Jittered);
        for (int i = 0; i < Frame.Opaque.Count; i++)
        {
            ref readonly var item = ref Frame.Opaque.Items[i];
            surface.Paint(in item);
            if (refuse) Frame.Gpu.DepthStencilState = DecalReceivers.Refusing(item.Refuses);
            Frame.Meshes.Draw(item.Mesh, item.World, technique, false, item.Materials);
            if (own) Frame.MaterialDraws.Add(in item);
        }
        if (refuse) Frame.Gpu.DepthStencilState = DepthStencilState.Default;
        if (own) Frame.MaterialDraws.End();
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.Lights, nameof(Frame.Lights), problems);
        WantSurface(problems);
    }
}

/// <summary>
/// Ends the opaque part: darkens the sky's light where surfaces close in on each other when the tier asks for it. Always
/// on: what follows reads the surface target it finishes. A view without perspective takes no occlusion.
/// </summary>
[System(ESystemCategory.Draw)]
public sealed class OcclusionPass : FramePass
{
    public OcclusionPass(EcsWorld world) : base(world) => Order().Needs<OpaqueDrawn>().Makes<SurfaceDepthReady>();

    public override void Tick(EcsWorld world)
    {
        if (Frame.Quality.AmbientOcclusion && Frame.Perspective)
            Frame.Occlusion.Apply(Frame.Jittered, Frame.OcclusionRadius, Frame.OcclusionStrength);
        else Frame.Occlusion.EndOpaque();
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.Occlusion, nameof(Frame.Occlusion), problems);
        WantKeptScene(problems);
    }
}

/// <summary>Draws <see cref="FrameContext.Blended"/>, the furthest first.</summary>
[System(ESystemCategory.Draw)]
public sealed class TransparentPass : FramePass
{
    float[] nearness = new float[64];
    int[] order = new int[64];

    /// <summary>How many surfaces with materials each mesh has here, in the order they are drawn.</summary>
    int[] glazed = new int[64];

    public TransparentPass(EcsWorld world) : base(world) => Order().Needs<SurfaceDepthReady>().Makes<SceneDrawn>();

    public override void Tick(EcsWorld world)
    {
        var list = Frame.Blended;
        if (list.Count == 0) return;
        Sort(list);
        var surface = Frame.Surface;
        surface.Light(Frame);
        bool own = Frame.Materials != null;
        if (own)
        {
            if (glazed.Length < list.Count) glazed = new int[list.Items.Length];
            Frame.MaterialDraws.Begin(Frame, MaterialPass.Glass, Frame.View * Frame.Jittered);
            for (int i = 0; i < list.Count; i++) glazed[i] = Frame.MaterialDraws.Add(in list.Items[order[i]]);
        }
        for (int i = 0, at = 0; i < list.Count; i++)
        {
            ref readonly var item = ref list.Items[order[i]];
            surface.Paint(in item);
            // (one that is solid as a whole is in the opaque list too: here only its glass)
            Frame.Meshes.DrawBlended(item.Mesh, item.World, surface.Glass, everySurface: item.Opacity < 1, item.Materials);
            if (!own || glazed[i] == 0) continue;
            Frame.Gpu.BlendState = StaticMeshRenderer.Over; Frame.Gpu.DepthStencilState = DepthStencilState.DepthRead;
            Frame.MaterialDraws.Draw(at, glazed[i]);
            at += glazed[i];
            Frame.Gpu.BlendState = BlendState.Opaque; Frame.Gpu.DepthStencilState = DepthStencilState.Default;
        }
    }

    /// <summary>The order to draw the list in: from the back, along the view.</summary>
    internal ReadOnlySpan<int> Sort(DrawList list)
    {
        if (order.Length < list.Count) { nearness = new float[list.Items.Length]; order = new int[list.Items.Length]; }
        for (int i = 0; i < list.Count; i++)
        {
            nearness[i] = -Vector3.Dot(list.Items[i].Bounds.Center - Frame.Eye, Frame.Forward);
            order[i] = i;
        }
        Array.Sort(nearness, order, 0, list.Count);
        return order.AsSpan(0, list.Count);
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.Lights, nameof(Frame.Lights), problems);
        WantSurface(problems);
    }
}

/// <summary>Gathers the jittered frames into one. <see cref="StockFrame.Apply"/> switches it off for a tier without temporal smoothing.</summary>
[System(ESystemCategory.Draw)]
public sealed class TemporalResolvePass : FramePass
{
    public TemporalResolvePass(EcsWorld world) : base(world) =>
        Order().Needs<SceneDrawn>().Needs<SurfaceDepthReady>().Makes<SceneResolved>();

    public override void Tick(EcsWorld world)
    {
        // (a view without perspective has no depth to follow surfaces by, and was not jittered)
        if (Frame.SmoothsInTime) Frame.Shown = Frame.Temporal.Resolve(Frame.Scene, Frame.Occlusion.Surfaces, Frame.View, Frame.Projection, Frame.Occlusion.Ids, Frame.FinishMotion());
        else Frame.Temporal.Reset();
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.Temporal, nameof(Frame.Temporal), problems);
        Want(Frame.Occlusion, nameof(Frame.Occlusion), problems);
        if (Frame.Scene is { MultiSampleCount: > 0 })
            problems.Add($"{nameof(TemporalResolvePass)} is on and the scene is multisampled: it takes the place of multisampling (StockFrame.Apply switches it by the tier).");
    }
}

/// <summary>Takes the picture through the post stack to <see cref="FrameContext.Output"/>.</summary>
[System(ESystemCategory.Draw)]
public sealed class PostPass : FramePass
{
    public PostPass(EcsWorld world) : base(world) =>
        Order().Needs<SceneDrawn>().Needs<SceneResolved>(optional: true).After<TemporalResolvePass>().Makes<FrameShown>();

    public override void Tick(EcsWorld world)
    {
        var post = Frame.Post;
        post.LinearScene = true;
        post.EdgeSmoothing = Frame.Quality.EdgeSmoothing;
        post.Depth = Frame.Perspective ? Frame.Occlusion?.Surfaces : null;
        if (Frame.Perspective) post.Camera(Frame.View, Frame.Projection);
        if (Frame.Motion != null) { post.Objects = Frame.FinishMotion(); post.ObjectIds = post.Objects != null ? Frame.Occlusion.Ids : null; }
        post.FrameSeconds = Frame.Delta;
        post.Render(Frame.Shown ?? Frame.Scene, Frame.Stack, Frame.Canvas());
        Frame.Show();
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.Post, nameof(Frame.Post), problems);
        Want(Frame.Stack, nameof(Frame.Stack), problems);
    }
}
