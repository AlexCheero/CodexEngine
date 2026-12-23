using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Waters;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// Draws the world's <see cref="WaterSurface"/>s with <see cref="FrameContext.Water"/>, over the opaque surfaces and their decals and under
/// what is seen through. It draws them at <see cref="FrameContext.Seconds"/>, so that clock must be the one the simulation's <see cref="WaterField"/>
/// runs by. A view without perspective has no water.
/// </summary>
[System(ESystemCategory.Draw)]
public sealed class WaterPass : FramePass
{
    readonly EcsFilter surfaces;

    public WaterPass(EcsWorld world) : base(world)
    {
        surfaces = world.Filter().With<WaterSurface>().With<WorldTransform>().Build(gateSystem: false);
        Order().Needs<SurfaceDepthReady>().Needs<ClustersBuilt>().After<DecalPass>().Before<TransparentPass>().Makes<WaterDrawn>();
    }

    public override void Tick(EcsWorld world)
    {
        // (a field of the picture's own: the simulation's keeps what its tick saw)
        Frame.Waters.Refresh(world, surfaces);
        Frame.Waters.Seconds = Frame.Seconds;
        if (!Frame.Perspective || Frame.Waters.Count == 0) return;
        var water = Frame.Water;
        water.Reflections = Frame.Quality.WaterReflections;
        water.Detail = Frame.Quality.WaterDetail;
        // (what the game gave it stays; without anything the frame's own sky)
        if (water.Sky.Scattered == null) { water.Sky.Cross = Frame.Sky; water.Sky.Plain = Frame.Backdrop; }
        Frame.BindLight(water.Material);
        water.Draw(Frame.Waters, Frame.Scene, Frame.Occlusion, Frame.View, Frame.Jittered, Frame.Eye, Frame.Frustum, Frame.Seconds);
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.Water, nameof(Frame.Water), problems);
        Want(Frame.Occlusion, nameof(Frame.Occlusion), problems);
        Want(Frame.Lights, nameof(Frame.Lights), problems);
        WantKeptScene(problems);
    }
}

/// <summary>Colours the picture while the eye is under one of the surfaces, after all that stands in the water is drawn.</summary>
[System(ESystemCategory.Draw)]
public sealed class UnderwaterPass : FramePass
{
    public UnderwaterPass(EcsWorld world) : base(world) =>
        Order().Needs<WaterDrawn>().Needs<SceneDrawn>().After<ParticlePass>().Before<TemporalResolvePass>().Before<PostPass>();

    public override void Tick(EcsWorld world)
    {
        if (!Frame.Perspective || Frame.Waters.Count == 0) return;
        // The near plane out of the projection: depth 0 lies there.
        float near = Frame.Projection.M43 / Frame.Projection.M33;
        Frame.Water.DrawUnder(Frame.Waters, Frame.Scene, Frame.Occlusion, Frame.View, Frame.Jittered, Frame.Eye, near, Frame.Seconds);
    }

    public override void Check(List<string> problems) => Want(Frame.Water, nameof(Frame.Water), problems);
}
