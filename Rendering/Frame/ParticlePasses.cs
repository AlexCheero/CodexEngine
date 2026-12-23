using CodexECS;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// Moves <see cref="FrameContext.Particles"/> on by <see cref="FrameContext.Delta"/> and puts the alpha ones in order for this frame's view.
/// Before the first pass that draws, as it dispatches. Emitters that meet the scene meet what the last frame showed.
/// </summary>
[System(ESystemCategory.Draw)]
public sealed class ParticleStepPass : FramePass
{
    public ParticleStepPass(EcsWorld world) : base(world) =>
        Order().Needs<FrameOpen>().Makes<ParticlesMoved>().Before<SunShadowPass>().Before<LocalShadowPass>().Before<SkyPass>();

    public override void Tick(EcsWorld world)
    {
        var last = Frame.Last;
        bool seen = last.Surfaces is { IsDisposed: false } && last.Surfaces == Frame.Occlusion?.Surfaces;
        Frame.Particles.MeetPicture(seen ? last.Surfaces : null, last.View, last.Projection, last.Eye);
        Frame.Particles.Update(Frame.Delta);
        if (Frame.Quality.SortedParticles) Frame.Particles.Sort(Frame.View * Frame.Jittered);
    }

    public override void Check(List<string> problems) => Want(Frame.Particles, nameof(Frame.Particles), problems);
}

/// <summary>
/// Draws <see cref="FrameContext.Particles"/> over the scene after the glass: first the alpha ones, in the sun, the sky and the local lights as
/// far as each is <see cref="ParticleEmitter.Lit"/>, then those that add light.
/// </summary>
[System(ESystemCategory.Draw)]
public sealed class ParticlePass : FramePass
{
    public ParticlePass(EcsWorld world) : base(world) =>
        Order().Needs<ParticlesMoved>().Needs<ClustersBuilt>().Needs<SurfaceDepthReady>().After<TransparentPass>().Before<TemporalResolvePass>().Before<PostPass>();

    public override void Tick(EcsWorld world)
    {
        var surfaces = Frame.Occlusion.Surfaces;
        if (Frame.Particles.Alive > 0)
        {
            var with = Frame.ParticleSurface;
            var p = with.Effect.Parameters;
            Frame.BindLight(with.Effect);
            p["EyePosition"]?.SetValue(Frame.Eye);
            // (without perspective there is no depth to fade by)
            p["SceneDepths"]?.SetValue(Frame.Perspective ? surfaces : null);
            p["SceneDepthShare"]?.SetValue(Frame.Perspective ? 1f : 0);
            var clip = Frame.View * Frame.Jittered;
            Frame.Particles.Draw(with, clip, Frame.Scene.Height, ParticleBlend.Alpha);
            Frame.Particles.Draw(with, clip, Frame.Scene.Height, ParticleBlend.Additive);
            p["SceneDepths"]?.SetValue((Microsoft.Xna.Framework.Graphics.Texture2D)null);
        }
        Frame.Last = Frame.Perspective ? (surfaces, Frame.View, Frame.Jittered, Frame.Eye) : default;
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.Particles, nameof(Frame.Particles), problems);
        Want(Frame.Occlusion, nameof(Frame.Occlusion), problems);
        Want(Frame.Lights, nameof(Frame.Lights), problems);
    }
}
