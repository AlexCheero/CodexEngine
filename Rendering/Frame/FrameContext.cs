using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Lighting;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// What the systems that draw a frame share: the view, the sun, the targets, the lists of what to draw and the engine's
/// rendering parts. A service of the world whose Draw category is ticked, so a game's pass reads and writes the same things
/// the stock ones do.
/// </summary>
public sealed class FrameContext : IDisposable
{
    public readonly GraphicsDevice Gpu;
    /// <summary>The game sets it; passes read it. After a change of tier call <see cref="MakeShadows"/> again.</summary>
    public RenderQuality Quality = RenderQuality.High;
    /// <summary>The picture's clock and the time since the last frame: the game sets them before it ticks Draw.</summary>
    public float Seconds, Delta;
    /// <summary>Where the picture goes; null is the back buffer.</summary>
    public RenderTarget2D Output;
    /// <summary>
    /// The part of <see cref="Output"/> it fills; empty is all of it. For the rest to stay as it was, the output must keep
    /// its contents (<see cref="RenderTargetUsage.PreserveContents"/>, for the back buffer in the presentation parameters).
    /// </summary>
    public Rectangle Area;
    /// <summary>
    /// A mesh that would be fewer pixels across than this is left out by <see cref="MeshGatherSystem"/>, with its shadow, and
    /// one fewer texels across out of that cascade of the sun's shadows. 0: none is.
    /// </summary>
    public float SmallestDrawn;

    // This frame's camera (Look). Jittered is what the scene is drawn with: the projection itself unless edges are
    // smoothed over time.
    public Matrix View = Matrix.Identity, Projection = Start, Jittered = Start;
    // (a view that can be drawn with, for frames before there is a camera)
    static readonly Matrix Start = Matrix.CreatePerspectiveFieldOfView(MathHelper.PiOver4, 1, .1f, 1000);
    /// <summary>Where the pattern of dithered fades is this frame, for an effect's <c>DitherShift</c>: zero, unless <see cref="RenderQuality.SmoothDither"/> has it move.</summary>
    public Vector2 DitherShift;
    int ditherFrame;
    /// <summary>The frame draws something with a <see cref="DrawItem.Fade"/>. <see cref="MeshGatherSystem"/> says so; a system that adds such items itself sets it too.</summary>
    public bool HasFades;
    internal void MoveDither()
    {
        bool moves = SmoothsInTime && Quality.SmoothDither;
        DitherShift = moves ? DitherPattern.Shift(ditherFrame++) : Vector2.Zero;
        if (Temporal != null) Temporal.Fades = moves && HasFades;
    }
    public Vector3 Eye, Forward = Vector3.Forward;
    /// <summary>What the camera sees. One object, set anew each frame.</summary>
    public readonly BoundingFrustum Frustum = new(Start);

    /// <summary>
    /// Unit vector from a surface toward the sun, as <see cref="DirectionalShadowMap"/> and the shaders take it: against
    /// the way a <see cref="SunLight"/> shines. Without such an entity the sun is as the game left it.
    /// </summary>
    public Vector3 SunDirection = Vector3.Up;
    /// <summary>Linear, the sun's intensity in it.</summary>
    public Vector3 SunColor = Vector3.One;
    /// <summary>Linear light from all round, strongest from above.</summary>
    public Vector3 SkyColor = new(.3f, .33f, .38f);
    /// <summary>Linear: what shows behind everything when there is no <see cref="Sky"/>.</summary>
    public Vector3 Backdrop = new(.3f, .33f, .38f);
    /// <summary>How far occlusion looks round a surface, in world units, and how dark it makes it (0 to 1).</summary>
    public float OcclusionRadius = .3f, OcclusionStrength = .4f;

    /// <summary>The scene in linear light, before post-processing. <see cref="FrameBeginPass"/> makes it.</summary>
    public RenderTarget2D Scene;
    /// <summary>The picture so far: what the next full-screen pass reads.</summary>
    public Texture2D Shown;

    // The parts. The context owns what stands here when it is disposed; whoever replaces one or sets it to null disposes the
    // old one. A pass whose part is null must be off.
    public DirectionalShadowMap SunShadows;
    public ClusteredLights Lights;
    public LocalShadowAtlas LocalShadows;
    public ScreenSpaceAmbientOcclusion Occlusion;
    public TemporalAntialiasing Temporal;
    public PostProcessing Post;
    public PostStack Stack = PostStack.Identity;
    public CrossCubeSkybox Sky;
    public StaticMeshRenderer Meshes;
    public MeshLibrary Library;
    /// <summary>The ground, when the game has a terrain. After setting it or taking it off call <see cref="StockFrame.Apply"/> again.</summary>
    public TerrainRenderer Terrain;
    /// <summary>Other grounds beside it, each a terrain of its own. Call <see cref="StockFrame.Apply"/> again after the first one comes or the last one goes.</summary>
    public readonly List<TerrainRenderer> MoreTerrains = new();
    internal bool HasTerrain => Terrain != null || MoreTerrains.Count > 0;

    /// <summary>
    /// Follows what moves on its own, for smoothing over time and motion blur; null (the default) follows the camera alone.
    /// Made by <see cref="StockFrame.Extend"/>. A pass of the game's between <see cref="ObjectsTracked"/> and
    /// <see cref="SceneDrawn"/> tracks what it draws with it, and its opaque shaders write the numbers to SV_Target2 while
    /// <see cref="NumbersObjects"/> is true (or its blend state leaves that target out).
    /// </summary>
    public ObjectMotion Motion;
    /// <summary>The opaque pass being drawn has the target of object numbers bound.</summary>
    public bool NumbersObjects => Occlusion?.Ids != null;
    bool motionFinished;
    /// <summary>The motion of this frame, its table made at the first call; null when nothing is followed.</summary>
    internal ObjectMotion FinishMotion()
    {
        if (Motion == null || !NumbersObjects) return null;
        if (!motionFinished) { Motion.Finish(View, Projection); motionFinished = true; }
        return Motion;
    }
    internal void BeginMotion()
    {
        bool follow = Motion != null && Quality.MovingObjects && SmoothsInTimeOrBlurs && Quality.MultiSampleCount <= 1;
        if (Occlusion != null) Occlusion.ObjectIds = follow;
        motionFinished = false;
        Motion?.Begin(follow);
    }
    bool SmoothsInTimeOrBlurs => Perspective && (Quality.TemporalSmoothing || Stack.MotionBlur[0] > 0);

    /// <summary>
    /// Decals over the opaque surfaces; null: none. Made by <see cref="StockFrame.Extend"/>, or by the game with its own library.
    /// </summary>
    public DecalRenderer Decals;
    /// <summary>The light they are drawn in: the stock one, or a game's techniques over Decals.inc.slang, which then belong to the game.</summary>
    public DecalMaterial DecalSurface { get => decalSurface ??= new DecalMaterial(stockDecals = new Effect(Gpu, File.ReadAllBytes(Effect("Decals"))), "DecalTable", "DecalBound"); set => decalSurface = value; }
    DecalMaterial decalSurface;
    Effect stockDecals;
    /// <summary>Pools drawn beside the world's own <see cref="CodexEngine.Decals.DecalPool"/> service.</summary>
    public readonly List<CodexEngine.Decals.DecalPool> DecalPools = new();

    /// <summary>Draws the world's water; null: none. Made by <see cref="StockFrame.Extend"/>.</summary>
    public WaterRenderer Water;
    /// <summary>The surfaces this frame draws, at its time.</summary>
    public readonly CodexEngine.Waters.WaterField Waters = new();

    /// <summary>
    /// Particles in the frame's light; null: none. The game plays its effects (<see cref="ParticleSystem.Play"/>), the frame moves and draws them.
    /// Made by <see cref="StockFrame.Extend"/>, or by the game with its own library.
    /// </summary>
    public ParticleSystem Particles;
    /// <summary>How they are drawn: the stock light, or a game's techniques over ParticleCard.inc.slang, which then belong to the game.</summary>
    public ParticleMaterial ParticleSurface { get => particleSurface ??= StockParticles(); set => particleSurface = value; }
    ParticleMaterial particleSurface;
    Effect stockParticles;
    /// <summary>The view <see cref="ScreenSpaceAmbientOcclusion.Surfaces"/> was drawn from by the last frame, for particles that meet what it shows; the texture is null before there is one.</summary>
    internal (Texture2D Surfaces, Matrix View, Matrix Projection, Vector3 Eye) Last;

    ParticleMaterial StockParticles()
    {
        stockParticles = new Effect(Gpu, File.ReadAllBytes(Effect("ParticlesLit")));
        string table = Gpu.SupportsTextureTable() ? "Pages" : "";
        return new ParticleMaterial(stockParticles, "Surface" + table, "Glow" + table, "SurfaceTrail" + table, "GlowTrail" + table) { KeepsAlpha = true };
    }

    /// <summary>
    /// Material files on the meshes' surfaces; null (the default): meshes are drawn by their own textures and colours. Set it
    /// before the first mesh is loaded. The context disposes it.
    /// </summary>
    public MaterialLibrary Materials;
    /// <summary>The draws of the stock pass that is on, with materials. A pass has them to itself from its Begin to its last draw.</summary>
    public MaterialDraws MaterialDraws => materialDraws ??= new MaterialDraws();
    MaterialDraws materialDraws;
    MaterialTweak[] tweaks = [new() { Color = System.Numerics.Vector3.One, Emissive = System.Numerics.Vector3.One, Roughness = 1 }, default];
    int tweakCount = 1;

    /// <summary>Keeps an entity's changes to its materials for this frame's draws; the answer is a <see cref="DrawItem.Tweak"/>.</summary>
    public int Tweak(in MaterialTweak tweak)
    {
        if (tweakCount == tweaks.Length) { long before = GC.GetAllocatedBytesForCurrentThread(); Array.Resize(ref tweaks, tweakCount * 2); CodexEngine.Diagnostics.PoolGrowth.Since(before); }
        tweaks[tweakCount] = tweak;
        return tweakCount++;
    }
    internal ref readonly MaterialTweak TweakOf(int place) => ref tweaks[place < tweakCount ? place : 0];
    /// <summary>With the lists they belong to.</summary>
    internal void ForgetTweaks() => tweakCount = 1;

    /// <summary>
    /// What the frame draws. <see cref="Blended"/> holds meshes seen through as a whole (<see cref="DrawItem.Opacity"/>
    /// below 1) and, a second time, those of <see cref="Opaque"/> that have glass in them. Filled in LateUpdate and cleared
    /// there by the one that fills them (<see cref="MeshGatherSystem"/>), never by a pass: a Draw without a LateUpdate
    /// before it then draws the same picture again.
    /// </summary>
    public readonly DrawList Opaque = new(), Blended = new(), Casters = new();
    /// <summary>The worlds whose <see cref="LocalLight"/>s light the frame.</summary>
    public readonly List<EcsWorld> LightWorlds = new();

    readonly string effects;

    /// <summary>The shadow maps hold this frame's shadows: set by their passes, so what is lit does without when one is off.</summary>
    internal bool SunShadowsReady, LocalShadowsReady;
    /// <summary>The pipeline to check again when the targets were made again (<see cref="StockFrame.Check"/>).</summary>
    internal PipelineHost Host;
    StockSurface surface;
    RenderTarget2D picture;
    SpriteBatch copier;
    /// <summary>The samples <see cref="Scene"/> was asked for: the device may have given fewer.</summary>
    int samples;

    /// <summary>
    /// Makes the parts that need nothing from the game. The rest stay null until the game makes them: the shadow maps
    /// (<see cref="MakeShadows"/>), <see cref="Sky"/> with its picture and <see cref="Library"/> with its folder.
    /// </summary>
    /// <param name="effects">The folder of the engine's compiled effects: <c>Content</c> beside the program, where a build puts them.</param>
    /// <param name="textures">The folder of the meshes' <c>.btex</c> textures.</param>
    public FrameContext(GraphicsDevice gpu, string effects, string textures)
    {
        Gpu = gpu;
        this.effects = effects;
        try
        {
            Lights = new ClusteredLights(gpu);
            Occlusion = new ScreenSpaceAmbientOcclusion(gpu, Effect("AmbientOcclusion"));
            Temporal = new TemporalAntialiasing(gpu, Effect("Temporal"));
            Post = new PostProcessing(gpu, Effect("Post")) { LinearScene = true };
            Meshes = new StaticMeshRenderer(gpu, Effect("Surface"), textures, "StaticLit", "StaticFrame");
        }
        catch { Dispose(); throw; }
    }

    /// <summary>For tests without a device: no parts.</summary>
    internal FrameContext() { }

    /// <summary>The file of one of the engine's compiled effects: "Terrain" for a <see cref="TerrainRenderer"/>.</summary>
    public string Effect(string name) => Path.Combine(effects, name + ".cfx");

    /// <summary>
    /// The sun's shadow map and the local lights' atlas as <see cref="Quality"/> asks for them, in place of the old ones. A
    /// tier without local shadows leaves <see cref="LocalShadows"/> null.
    /// </summary>
    /// <param name="radius">Half the width the sun's widest cascade covers, in world units.</param>
    /// <param name="casterDepth">How far along the light casters are looked for, on either side of the view.</param>
    public void MakeShadows(float radius, float casterDepth)
    {
        SunShadows?.Dispose(); SunShadows = null;
        LocalShadows?.Dispose(); LocalShadows = null;
        // (the meshes' effect holds the old maps, and draws the new ones before it is given those)
        Meshes.Material.Parameters["ShadowTexture"].SetValue((Texture2D)null);
        LocalShadowAtlas.BindNone(Meshes.Material, Meshes.Texture(""));
        SunShadows = new DirectionalShadowMap(Gpu, SunDirection, Quality.ShadowResolution, radius, casterDepth, Quality.ShadowCascades, Quality.ShadowFilter);
        if (Quality.LocalShadows > 0)
            LocalShadows = new LocalShadowAtlas(Gpu, Effect("ShadowTiles"), Quality.LocalShadowResolution, Quality.LocalShadows) { FacesPerFrame = Quality.LocalShadowFaces };
    }

    /// <summary>Takes a camera's view. <see cref="Jittered"/> is the plain projection until a pass shifts it.</summary>
    public void Look(in CameraView view)
    {
        View = view.View.ToFramework();
        Projection = Jittered = view.Projection.ToFramework();
        Eye = view.Position.ToFramework();
        Forward = view.Forward.ToFramework();
        Frustum.Matrix = View * Projection;
    }

    /// <summary>The view has perspective: smoothing over time and occlusion read depth that only such a view has.</summary>
    internal bool Perspective => Projection.M34 != 0;
    internal bool SmoothsInTime => Quality.TemporalSmoothing && Perspective;

    /// <summary>The size of the picture: <see cref="Area"/>, or all of <see cref="Output"/>.</summary>
    internal Point Size => !Area.IsEmpty ? new(Area.Width, Area.Height) : Output != null ? new(Output.Width, Output.Height)
        : new(Gpu.PresentationParameters.BackBufferWidth, Gpu.PresentationParameters.BackBufferHeight);

    /// <summary>Makes <see cref="Scene"/> anew when the size or the tier changed. True when it did.</summary>
    internal bool MakeScene()
    {
        var size = Size;
        int wide = Math.Max(1, size.X), high = Math.Max(1, size.Y);
        if (Scene != null && Scene.Width == wide && Scene.Height == high && samples == Quality.MultiSampleCount) return false;
        Scene?.Dispose(); Scene = null;
        samples = Quality.MultiSampleCount;
        // (kept contents: the passes leave the scene for other targets and come back to it)
        Scene = new RenderTarget2D(Gpu, wide, high, false, SurfaceFormat.HalfVector4, DepthFormat.Depth24Stencil8, samples, RenderTargetUsage.PreserveContents);
        return true;
    }

    /// <summary>What the stock passes set on the meshes' effect.</summary>
    internal StockSurface Surface => surface != null && surface.Meshes == Meshes ? surface : surface = new StockSurface(Meshes);

    /// <summary>
    /// Gives an effect the frame's light: the sun with its shadows, the sky, the local lights with theirs, and the occlusion the
    /// opaque pass found. For one that includes StockLight.inc.slang, or DirectionalShadows, LocalLights and LocalShadows on their own; what
    /// it does not have is left out. Call it before the effect's draws, each frame.
    /// </summary>
    public void BindLight(Effect effect)
    {
        var p = effect.Parameters;
        if (p["ShadowMetrics"] is { } metrics)
        {
            if (SunShadows != null) SunShadows.BindReceiver(effect, SunShadowsReady);
            else { p["SunDirection"].SetValue(SunDirection); metrics.SetValue(Vector4.Zero); }
        }
        Lights.Bind(effect);
        if (LocalShadowsReady) LocalShadows.BindReceiver(effect);
        else LocalShadowAtlas.BindNone(effect, Meshes.Texture(""));
        p["SunColor"]?.SetValue(SunColor);
        p["SkyColor"]?.SetValue(SkyColor);
        if (p["OcclusionMask"] is not { } mask) return;
        var obstruction = Occlusion?.Obstruction;
        mask.SetValue(obstruction);
        p["OcclusionShare"].SetValue(obstruction != null ? 1f : 0);
    }

    /// <summary>Where post-processing draws: <see cref="Output"/> itself, or a picture <see cref="Show"/> puts into <see cref="Area"/>.</summary>
    internal RenderTarget2D Canvas()
    {
        if (Area.IsEmpty) return Output;
        if (picture == null || picture.Width != Area.Width || picture.Height != Area.Height)
        {
            picture?.Dispose(); picture = null;
            picture = new RenderTarget2D(Gpu, Area.Width, Area.Height, false, SurfaceFormat.Color, DepthFormat.None);
        }
        return picture;
    }

    internal void Show()
    {
        if (Area.IsEmpty) return;
        Gpu.SetRenderTarget(Output);
        copier ??= new SpriteBatch(Gpu);
        copier.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
        copier.Draw(picture, Area, Color.White);
        copier.End();
    }

    /// <summary>Turns the sun's shadow map to the sun and places it for the view. The same view places it the same.</summary>
    internal void PlaceSun()
    {
        if (SunShadows.Direction != Vector3.Normalize(SunDirection)) SunShadows.Aim(SunDirection);
        SunShadows.Position(Eye, Forward);
    }

    /// <summary>The terrain's patches for this frame's view and its sun.</summary>
    internal void SeeTerrain()
    {
        if (SunShadows != null) PlaceSun();
        // (without perspective size on the screen says nothing: all at the finest level)
        var view = new VisibilityView { Frustum = Frustum, Eye = Eye, PixelScale = Perspective ? Scene.Height * .5f * Projection.M22 : 0, CasterVolume = SunShadows?.Reach };
        if (Terrain != null) See(Terrain);
        foreach (var more in MoreTerrains) See(more);
        void See(TerrainRenderer terrain) { terrain.Update(); terrain.Cull(in view); }
    }

    internal void DrawTerrainCasters(DirectionalShadowMap map)
    {
        Terrain?.DrawCasters(map);
        foreach (var more in MoreTerrains) more.DrawCasters(map);
    }

    internal void DrawTerrainCasters(LocalShadowAtlas atlas)
    {
        Terrain?.DrawCasters(atlas);
        foreach (var more in MoreTerrains) more.DrawCasters(atlas);
    }

    /// <summary>Takes the sun of an entity.</summary>
    public void Shine(in SunLight sun, in WorldTransform at)
    {
        SunDirection = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, at.Rotation).ToFramework();
        SunColor = (sun.Color * sun.Intensity).ToFramework();
    }

    public void Dispose()
    {
        foreach (var more in MoreTerrains) more.Dispose();
        MoreTerrains.Clear();
        Motion?.Dispose(); Motion = null;
        Materials?.Dispose(); Materials = null; materialDraws?.Dispose(); materialDraws = null;
        Decals?.Library.Dispose(); Decals?.Dispose(); Decals = null; stockDecals?.Dispose(); stockDecals = null; decalSurface = null;
        Water?.Dispose(); Water = null;
        Particles?.Dispose(); Particles = null; stockParticles?.Dispose(); stockParticles = null; particleSurface = null; Last = default;
        Terrain?.Dispose(); Library?.Dispose(); Meshes?.Dispose(); Sky?.Dispose(); Post?.Dispose(); Temporal?.Dispose(); Occlusion?.Dispose();
        LocalShadows?.Dispose(); Lights?.Dispose(); SunShadows?.Dispose(); Scene?.Dispose(); picture?.Dispose(); copier?.Dispose();
        Terrain = null; Library = null; Meshes = null; Sky = null; Post = null; Temporal = null; Occlusion = null;
        LocalShadows = null; Lights = null; SunShadows = null; Scene = null; Shown = null; picture = null; copier = null;
    }
}

/// <summary>
/// Finds the main camera and the sun of a world for a <see cref="FrameContext"/>. Both the system that gathers (it culls by
/// them, before Draw) and the pass that opens the frame take them, so either works without the other.
/// </summary>
internal sealed class FrameViewer(EcsWorld world)
{
    readonly EcsFilter cameras = world.Filter().With<MainCamera>().With<CameraView>().Build(gateSystem: false);
    readonly EcsFilter suns = world.Filter().With<SunLight>().With<WorldTransform>().Build(gateSystem: false);

    /// <summary>False, with everything left as it was, when no camera draws.</summary>
    public bool Take(EcsWorld world, FrameContext frame)
    {
        int sun = First(suns), camera = First(cameras);
        if (camera == 0) return false;
        if (sun != 0) frame.Shine(in world.Get<SunLight>(sun), in world.Get<WorldTransform>(sun));
        frame.Look(in world.Get<CameraView>(camera));
        return true;
    }

    /// <summary>The lowest id: a filter's own order changes as entities come and go.</summary>
    static int First(EcsFilter filter)
    {
        int first = 0;
        foreach (int id in filter) if (first == 0 || id < first) first = id;
        return first;
    }
}
