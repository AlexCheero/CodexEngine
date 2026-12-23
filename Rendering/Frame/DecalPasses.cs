using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Decals;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// Lists the <see cref="Decal"/> entities in view and the marks of the world's <see cref="DecalPool"/> and
/// <see cref="FrameContext.DecalPools"/> for <see cref="DecalPass"/>. Their lives are read off the world's
/// <see cref="DecalClock"/>, or <see cref="FrameContext.Seconds"/> without one.
/// </summary>
[System(ESystemCategory.LateUpdate)]
public sealed class DecalGatherSystem : EcsSystem
{
    readonly FrameContext frame;
    readonly FrameViewer viewer;
    readonly EcsFilter decals;

    public DecalGatherSystem(EcsWorld world)
    {
        frame = world.Service<FrameContext>();
        viewer = new FrameViewer(world);
        decals = world.Filter().With<Decal>().With<WorldTransform>().Build(gateSystem: false);
        Order().Needs<CamerasComposed>().Needs<TransformsCurrent>(optional: true);
    }

    public override void Tick(EcsWorld world)
    {
        var to = frame.Decals;
        if (to == null) return;
        // (the view of this frame, as MeshGatherSystem takes it: Draw has not begun)
        viewer.Take(world, frame);
        to.Begin(frame.Frustum, frame.Eye, frame.Projection.M22 * frame.Size.Y * .5f);
        float now = world.TryService(out DecalClock clock) ? clock.Now : frame.Seconds;
        foreach (int id in decals)
        {
            ref readonly var d = ref world.Get<Decal>(id);
            ref readonly var at = ref world.Get<WorldTransform>(id);
            float strength = world.Have<DecalLife>(id) ? world.Get<DecalLife>(id).Strength(now) : 1;
            to.Add(d.Look, at.Position.ToFramework(), at.Rotation.ToFramework(), (d.HalfSize * at.Scale).ToFramework(), d.Tint.ToFramework(),
                d.Opacity * strength, d.Emission.ToFramework(), d.Priority, d.Layer, d.Variant, (uint)id);
        }
        // (marks lie over the entities of their priority: they came to what was there)
        if (world.TryService(out DecalPool pool)) Add(world, pool, now);
        for (int i = 0; i < frame.DecalPools.Count; i++) Add(world, frame.DecalPools[i], now);
    }

    void Add(EcsWorld world, DecalPool pool, float now)
    {
        pool.Sweep(now, world);
        var marks = pool.Marks;
        for (int i = 0; i < marks.Length; i++)
        {
            ref readonly var m = ref marks[i];
            if (!DecalPool.Place(in m, world, out var position, out var rotation, out float scale)) continue;
            frame.Decals.Add(m.Look, position.ToFramework(), rotation.ToFramework(), (m.HalfSize * scale).ToFramework(), m.Tint.ToFramework(),
                m.Opacity * DecalPool.Strength(now, m.Start, m.Duration, m.Fade), m.Emission.ToFramework(), m.Priority, m.Layer, m.Variant, 1u << 31 | pool.Age(i));
        }
    }
}

/// <summary>Draws <see cref="FrameContext.Decals"/> over the opaque surfaces, under the frame's light. A view without perspective has no depth to lay them by: there they are left out.</summary>
[System(ESystemCategory.Draw)]
public sealed class DecalPass : FramePass
{
    public DecalPass(EcsWorld world) : base(world) => Order().Needs<SurfaceDepthReady>().Needs<ClustersBuilt>().Before<TransparentPass>();

    public override void Tick(EcsWorld world)
    {
        if (!Frame.Perspective || Frame.Decals == null) return;
        var effect = Frame.DecalSurface.Effect;
        Frame.BindLight(effect);
        effect.Parameters["DecalEye"].SetValue(Frame.Eye);
        Frame.Decals.Draw(Frame.DecalSurface, Frame.View, Frame.Jittered, Frame.Occlusion.Surfaces, Frame.Quality.DecalBudget);
    }

    public override void Check(List<string> problems)
    {
        Want(Frame.Decals, nameof(Frame.Decals), problems);
        Want(Frame.Occlusion, nameof(Frame.Occlusion), problems);
        Want(Frame.Lights, nameof(Frame.Lights), problems);
    }
}
