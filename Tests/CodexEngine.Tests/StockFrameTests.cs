using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

/// <summary>A game's own pass, between the opaque meshes and the occlusion.</summary>
[System(ESystemCategory.Draw)]
public sealed class DecalTestPass : FramePass
{
    public DecalTestPass(EcsWorld world) : base(world) => Order().Needs<OpaqueDrawn>().Before<OcclusionPass>();
    public override void Check(List<string> problems) => problems.Add("the decals say so");
}

/// <summary>The stock frame's order and what its checks say, without a device: nothing here is ticked.</summary>
static class StockFrameTests
{
    const ESystemCategory Draw = ESystemCategory.Draw;

    static EcsWorld Empty(out FrameContext frame)
    {
        var world = new EcsWorld();
        world.SetService(frame = new FrameContext());
        world.SetService(new CameraTarget { Width = 100, Height = 100 });
        return world;
    }

    static PipelineHost Host(PipelineAsset asset, out FrameContext frame) => new(Empty(out frame), asset);

    static string Thrown<T>(Action act) where T : Exception
    {
        try { act(); }
        catch (T e) { return e.Message; }
        throw new InvalidOperationException($"no {typeof(T).Name}");
    }

    static bool Runs<T>(PipelineHost host) => host.Pipeline.Registrations.Single(r => r.System is T).Runs;

    static PipelineEntry Entry<T>() => new() { Name = typeof(T).FullName };

    [Test]
    public static void TheStockFrameBuilds()
    {
        using var host = Host(StockFrame.Default(), out _);
        var order = host.Pipeline.Registrations.Select(r => r.System).OfType<FramePass>().Select(p => p.GetType()).ToArray();
        Type[] wanted = [typeof(FrameBeginPass), typeof(LightClusterPass), typeof(SunShadowPass), typeof(LocalShadowPass), typeof(SkyPass), typeof(TerrainPass),
            typeof(OpaquePass), typeof(OcclusionPass), typeof(TransparentPass), typeof(TemporalResolvePass), typeof(PostPass)];
        Check.That(order.SequenceEqual(wanted), string.Join(", ", order.Select(t => t.Name)));
    }

    [Test]
    public static void TheExtrasStandWhereTheirPicturesBelong()
    {
        using var host = Host(StockFrame.Default(FrameExtras.All), out _);
        var order = host.Pipeline.Registrations.Select(r => r.System).OfType<FramePass>().Select(p => p.GetType()).ToArray();
        Type[] wanted = [typeof(FrameBeginPass), typeof(MotionPass), typeof(ParticleStepPass), typeof(LightClusterPass), typeof(SunShadowPass), typeof(LocalShadowPass), typeof(SkyPass),
            typeof(TerrainPass), typeof(OpaquePass), typeof(OcclusionPass), typeof(DecalPass), typeof(WaterPass), typeof(TransparentPass), typeof(ParticlePass), typeof(UnderwaterPass),
            typeof(TemporalResolvePass), typeof(PostPass)];
        Check.That(order.SequenceEqual(wanted), string.Join(", ", order.Select(t => t.Name)));
        foreach (var one in new[] { FrameExtras.Motion, FrameExtras.Decals, FrameExtras.Water, FrameExtras.Particles }) Host(StockFrame.Default(one), out _).Dispose();
    }

    [Test]
    public static void ItIsTheSameReadBackFromItsFile()
    {
        var asset = PipelineAsset.Parse(StockFrame.Default().ToJson());
        Check.That(asset.Find(Draw, "Frame/Finish").Children.Count == 2 && asset.ToJson() == StockFrame.Default().ToJson(), asset.ToJson());
    }

    [Test]
    public static void SwappedPassesFailNamingBoth()
    {
        var asset = StockFrame.Default();
        var scene = asset.Find(Draw, "Frame/Scene").Children;
        (scene[2], scene[3]) = (scene[3], scene[2]);
        string said = Thrown<PipelineOrderException>(() => Host(asset, out _).Dispose());
        Check.That(said.Contains(nameof(OpaquePass)) && said.Contains(nameof(OcclusionPass)), said);
    }

    [Test]
    public static void AGamesPassGoesInBetween()
    {
        var asset = StockFrame.Default();
        asset.Find(Draw, "Frame/Scene").Children.Insert(3, Entry<DecalTestPass>());
        Host(asset, out _).Dispose();

        // (too early, it fails)
        asset = StockFrame.Default();
        asset.Find(Draw, "Frame/Scene").Children.Insert(2, Entry<DecalTestPass>());
        string said = Thrown<PipelineOrderException>(() => Host(asset, out _).Dispose());
        Check.That(said.Contains(nameof(DecalTestPass)) && said.Contains(nameof(OpaquePass)), said);
    }

    [Test]
    public static void PartsThatAreMissingAreNamed()
    {
        var asset = StockFrame.Default();
        asset.Find(Draw, "Frame/Scene").Children.Insert(3, Entry<DecalTestPass>());
        using var host = Host(asset, out var frame);
        StockFrame.Apply(host, RenderQuality.Ultra with { TemporalSmoothing = true, MultiSampleCount = 0, LocalShadows = 4 });
        string said = Thrown<InvalidOperationException>(() => StockFrame.Check(host));
        foreach (string line in new[] { "SunShadowPass is on and FrameContext.SunShadows is null", "LocalShadowPass is on and FrameContext.LocalShadows is null",
            "OpaquePass is on and FrameContext.Meshes is null", "PostPass is on and FrameContext.Post is null",
            "TemporalResolvePass is on and FrameContext.Temporal is null", "the decals say so" })
            Check.That(said.Contains(line), $"'{line}' in: {said}");

        // A pass that is off asks for nothing.
        host.Switch<SunShadowPass>(Draw, false);
        said = Thrown<InvalidOperationException>(() => StockFrame.Check(host));
        Check.That(!said.Contains(nameof(SunShadowPass)), said);
    }

    [Test]
    public static void ATierSwitchesItsPasses()
    {
        using var host = Host(StockFrame.Default(), out var frame);
        var tier = RenderQuality.Ultra with { TemporalSmoothing = false, MultiSampleCount = 4, LocalShadows = 0, AmbientOcclusion = false };
        StockFrame.Apply(host, tier);
        Check.That(frame.Quality == tier && !Runs<TemporalResolvePass>(host) && !Runs<LocalShadowPass>(host), "both off");
        Check.That(Runs<OcclusionPass>(host), "later passes need the depth it finishes");
        StockFrame.Apply(host, tier with { TemporalSmoothing = true, MultiSampleCount = 0, LocalShadows = 4 });
        Check.That(Runs<TemporalResolvePass>(host) && Runs<LocalShadowPass>(host), "on again");
        StockFrame.Apply(host, tier with { TemporalSmoothing = true, MultiSampleCount = 4 });
        Check.That(Thrown<InvalidOperationException>(() => StockFrame.Check(host)).Contains("temporal smoothing and multisampling"), "one of them");
    }

    [Test]
    public static void WhatIsSeenThroughIsDrawnFromTheBack()
    {
        var pass = new TransparentPass(Empty(out var frame));
        frame.Eye = new Vector3(0, 0, 5); frame.Forward = Vector3.Forward;
        // (more than its arrays begin with)
        for (int i = 0; i < 100; i++) frame.Blended.Add().Bounds = new BoundingSphere(new Vector3(i, 0, -(i * 37 % 100)), 1);
        var order = pass.Sort(frame.Blended);
        Check.That(order.Length == 100, $"{order.Length}");
        for (int i = 1; i < order.Length; i++)
            Check.That(frame.Blended.Items[order[i - 1]].Bounds.Center.Z < frame.Blended.Items[order[i]].Bounds.Center.Z, $"the {i}th is nearer");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) pass.Sort(frame.Blended);
        long made = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(made == 0, $"sorting allocates {made} bytes");
    }
}
