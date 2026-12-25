using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Decals;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// Puts every <see cref="MeshRef"/> the main camera sees, and every one that may cast a shadow into its view, into the
/// <see cref="FrameContext"/>'s lists. Needs that service in the world. A game that draws its meshes its own way leaves this
/// out and fills the lists, or none, itself.
/// </summary>
[System(ESystemCategory.LateUpdate)]
public sealed class MeshGatherSystem : EcsSystem
{
    readonly FrameContext frame;
    readonly FrameViewer viewer;
    readonly EcsFilter meshes;

    public MeshGatherSystem(EcsWorld world)
    {
        frame = world.Service<FrameContext>();
        viewer = new FrameViewer(world);
        // (nothing gates it: a world whose last mesh went must still have its lists cleared)
        meshes = world.Filter().With<MeshRef>().With<WorldTransform>().Build(gateSystem: false);
        Order().Needs<CamerasComposed>().Needs<TransformsCurrent>(optional: true).Makes<DrawListsFilled>();
    }

    public override void Tick(EcsWorld world)
    {
        // The lists still hold the frame before, which has been drawn by now: LateUpdate is after that frame's Draw and
        // before this one's. So they are cleared here, not by a pass of Draw, which would empty what was just gathered.
        frame.Opaque.Clear(); frame.Blended.Clear(); frame.Casters.Clear(); frame.ForgetTweaks(); frame.HasFades = false;
        // Draw has not begun, so the view and the sun in the context are still the last frame's: take this frame's first,
        // or what comes into view with a turn of the camera would appear a frame late.
        if (!viewer.Take(world, frame) || frame.Library == null) return;
        var sun = frame.SunShadows;
        if (sun != null) frame.PlaceSun();
        // How many pixels a metre is, one metre away or without perspective anywhere. (squared: no root for each mesh)
        bool flat = frame.Projection.M44 == 1;
        float pixels = frame.Projection.M22 * frame.Area.Height, least = pixels > 0 ? frame.SmallestDrawn / pixels : 0;
        least *= least;
        foreach (int id in meshes)
        {
            ref readonly var mesh = ref world.Get<MeshRef>(id);
            if (!frame.Library.TryGet(mesh.Mesh, out var batch, out var bounds)) continue;
            float fade = 0;
            if (world.Have<DitheredFade>(id))
            {
                ref readonly var its = ref world.Get<DitheredFade>(id);
                if (!(its.Shown > 0)) continue;
                if (its.Shown < 1) fade = its.Complement ? -its.Shown : its.Shown;
            }
            ref readonly var at = ref world.Get<WorldTransform>(id);
            bounds = new BoundingSphere((at.Position + System.Numerics.Vector3.Transform(bounds.Center.ToNumerics() * at.Scale, at.Rotation)).ToFramework(),
                bounds.Radius * MathF.Abs(at.Scale));
            if (least > 0 && bounds.Radius * bounds.Radius < least * (flat ? 1 : Vector3.DistanceSquared(bounds.Center, frame.Eye))) continue;
            bool seen = frame.Frustum.Intersects(bounds);
            // (without a sun map the local lights' atlas still looks for its casters here)
            // (a shadow map knows only solid: what is seen through as a whole casts none, or a car would be black behind its windows)
            // (nor does it know half a thing: the shadow goes when half of it has gone)
            bool casts = mesh.Opacity >= 1 && (fade == 0 || MathF.Abs(fade) >= .5f) && (sun != null ? sun.Reaches(bounds) : frame.LocalShadows != null);
            if (!seen && !casts) continue;
            var item = new DrawItem
            {
                Mesh = batch, Tint = mesh.Tint.ToFramework(), Opacity = mesh.Opacity, Fade = fade, Bounds = bounds, Entity = id,
                World = Matrix.CreateScale(at.Scale) * Matrix.CreateFromQuaternion(at.Rotation.ToFramework()) * Matrix.CreateTranslation(at.Position.ToFramework()),
            };
            if (frame.Decals != null && world.Have<DecalRefusal>(id)) item.Refuses = world.Get<DecalRefusal>(id).Layers;
            if (frame.Materials != null)
            {
                item.Materials = world.Have<MaterialOverride>(id) ? frame.Materials.For(mesh.Mesh, in world.Get<MaterialOverride>(id)) : frame.Materials.For(mesh.Mesh);
                if (item.Materials != null && world.Have<MaterialTweak>(id)) item.Tweak = frame.Tweak(in world.Get<MaterialTweak>(id));
            }
            if (seen)
            {
                frame.HasFades |= fade != 0;
                if (mesh.Opacity >= 1) frame.Opaque.Add() = item;
                if (mesh.Opacity < 1 || batch.HasBlended || item.Materials is { SeenThrough: true }) frame.Blended.Add() = item;
            }
            if (casts) frame.Casters.Add() = item;
        }
    }
}
