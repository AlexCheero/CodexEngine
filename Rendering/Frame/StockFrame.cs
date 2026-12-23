using CodexECS;
using CodexEngine.Cameras;

namespace CodexEngine.Rendering.Frame;

/// <summary>What <see cref="StockFrame"/> can do beyond its default list. Each is off until asked for.</summary>
[Flags]
public enum FrameExtras
{
    None = 0,
    /// <summary><see cref="MotionPass"/>: smoothing over time and motion blur follow what moves on its own.</summary>
    Motion = 1,
    /// <summary><see cref="DecalGatherSystem"/> and <see cref="DecalPass"/>: pictures laid on the opaque surfaces.</summary>
    Decals = 2,
    /// <summary><see cref="WaterPass"/> and <see cref="UnderwaterPass"/>.</summary>
    Water = 4,
    /// <summary><see cref="ParticleStepPass"/> and <see cref="ParticlePass"/>.</summary>
    Particles = 8,
    All = Motion | Decals | Water | Particles
}

/// <summary>
/// The engine's frame as a list of passes: a pipeline like any other, to take as it is, to change, or to leave for one of
/// the game's own over the same <see cref="FrameContext"/>.
/// </summary>
public static class StockFrame
{
    /// <summary>
    /// The default order: LateUpdate has CameraSystem, MeshGatherSystem and SceneryGatherSystem; Draw has the group "Frame". A frame that moves
    /// things itself lists TransformSystem before them.
    /// </summary>
    public static PipelineAsset Default() => Default(FrameExtras.None);

    /// <summary>
    /// The default order with the passes of <paramref name="extras"/> in it, each of which works with a part of the context that
    /// <see cref="Extend"/> makes. Without extras it is <see cref="Default()"/>, to the pass.
    /// </summary>
    public static PipelineAsset Default(FrameExtras extras)
    {
        var asset = new PipelineAsset()
            .Add<CameraSystem>(ESystemCategory.LateUpdate)
            .Add<MeshGatherSystem>(ESystemCategory.LateUpdate)
            .Add<SceneryGatherSystem>(ESystemCategory.LateUpdate);
        if (Has(FrameExtras.Decals)) asset.Add<DecalGatherSystem>(ESystemCategory.LateUpdate);
        var frame = asset.Group(ESystemCategory.Draw, "Frame");
        frame.Add<FrameBeginPass>();
        if (Has(FrameExtras.Motion)) frame.Add<MotionPass>();
        if (Has(FrameExtras.Particles)) frame.Add<ParticleStepPass>();
        frame.Add<LightClusterPass>();
        frame.Group("Shadows").Add<SunShadowPass>().Add<LocalShadowPass>();
        var scene = frame.Group("Scene").Add<SkyPass>().Add<TerrainPass>().Add<OpaquePass>().Add<OcclusionPass>();
        if (Has(FrameExtras.Decals)) scene.Add<DecalPass>();
        if (Has(FrameExtras.Water)) scene.Add<WaterPass>();
        scene.Add<TransparentPass>();
        if (Has(FrameExtras.Particles)) scene.Add<ParticlePass>();
        if (Has(FrameExtras.Water)) scene.Add<UnderwaterPass>();
        frame.Group("Finish").Add<TemporalResolvePass>().Add<PostPass>();
        return asset;
        bool Has(FrameExtras one) => (extras & one) != 0;
    }

    /// <summary>
    /// Makes the parts of the context the passes of <paramref name="extras"/> draw with; one that is there already is kept. The
    /// context disposes them.
    /// </summary>
    /// <param name="content">The game's content folder: decal looks are read from its Decals folder, effects from its Particles folder.</param>
    /// <param name="cache">Where compressed colour maps are kept between runs, or null.</param>
    public static void Extend(FrameContext frame, FrameExtras extras, string content = null, string cache = null)
    {
        string Folder(string name) => content == null ? null : Path.Combine(content, name);
        if ((extras & FrameExtras.Decals) != 0) frame.Decals ??= new DecalRenderer(frame.Gpu, new DecalLibrary(frame.Gpu, Folder("Decals"), cache));
        if ((extras & FrameExtras.Water) != 0) frame.Water ??= new WaterRenderer(frame.Gpu, frame.Effect("Water"));
        if ((extras & FrameExtras.Particles) != 0) frame.Particles ??= new ParticleSystem(frame.Gpu, new ParticleLibrary(Folder("Particles")), cache: cache);
        if ((extras & FrameExtras.Motion) != 0) frame.Motion ??= new ObjectMotion(frame.Gpu);
    }

    /// <summary>
    /// Gives the frame a tier and switches off the passes it does not use: temporal smoothing and local shadows, and the
    /// terrain's when the context has none. Occlusion
    /// stays on, as later passes need what it finishes, and asks the tier itself. Passes the list does not have are left out.
    /// The shadow maps are the game's to make again (<see cref="FrameContext.MakeShadows"/>).
    /// </summary>
    public static void Apply(PipelineHost host, RenderQuality quality)
    {
        host.World.Service<FrameContext>().Quality = quality;
        Switch<TemporalResolvePass>(host, quality.TemporalSmoothing);
        Switch<LocalShadowPass>(host, quality.LocalShadows > 0);
        Switch<TerrainPass>(host, host.World.Service<FrameContext>().HasTerrain);
    }

    static void Switch<TPass>(PipelineHost host, bool on) where TPass : FramePass
    {
        foreach (var registration in host.Pipeline.Registrations)
            if (registration.System is TPass) { host.Switch<TPass>(ESystemCategory.Draw, on); return; }
    }

    /// <summary>
    /// Runs every <see cref="FramePass.Check"/> of the host's Draw category that is on; throws listing what is wrong. Call it
    /// once the parts are made. From then on the frame checks itself again whenever its targets are made again.
    /// </summary>
    public static void Check(PipelineHost host)
    {
        var problems = new List<string>();
        // (a FramePass draws, so it stands in no other category)
        foreach (var registration in host.Pipeline.Registrations)
            if (registration.Runs && registration.System is FramePass pass) pass.Check(problems);
        if (problems.Count > 0)
            throw new InvalidOperationException("The frame cannot be drawn:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        host.World.Service<FrameContext>().Host = host;
    }
}
