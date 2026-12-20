using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Runtime.Scenes;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// Puts the scenery of a baked scene that the main camera sees, or that may cast a shadow into its view, into the
/// <see cref="FrameContext"/>'s lists, beside what <see cref="MeshGatherSystem"/> put there. Each of the
/// <see cref="SceneSet"/>'s scenes' cells has a <see cref="VisibilityGrid"/>, made when the cell comes. Nothing to do in a world
/// without a scene.
/// </summary>
[System(ESystemCategory.LateUpdate)]
public sealed class SceneryGatherSystem : EcsSystem
{
    sealed class Shown(SceneCell cell)
    {
        public readonly SceneCell Cell = cell;
        public readonly int Revision = cell.Revision;
        public VisibilityGrid Grid;
        /// <summary>As they are drawn; a mesh is looked up when its item is first seen.</summary>
        public DrawItem[] Items;
        public bool[] Known;
    }

    readonly FrameContext frame;
    readonly List<Shown> cells = new();
    readonly Func<BoundingSphere, bool> casts;
    SceneSet scenes;
    int revision = -1;

    /// <summary>How many items the last tick put into the lists: seen, and casting.</summary>
    internal int Seen, Casting;

    public SceneryGatherSystem(EcsWorld world)
    {
        frame = world.Service<FrameContext>();
        casts = bounds => frame.SunShadows != null ? frame.SunShadows.Reaches(bounds) : frame.LocalShadows != null;
        // (the lists are cleared, and the view taken, by what fills them first)
        Order().Needs<CamerasComposed>().Needs<DrawListsFilled>();
    }

    public override void Tick(EcsWorld world)
    {
        Seen = Casting = 0;
        if (!world.TryService(out SceneSet now)) return;
        if (now != scenes || now.Revision != revision) Sort(now);
        if (cells.Count == 0 || frame.Library == null) return;
        // (without perspective nothing is smaller for being far away)
        bool flat = frame.Projection.M44 == 1;
        var view = new VisibilityView
        {
            Frustum = frame.Frustum, Eye = frame.Eye, Casts = casts, MinPixels = frame.SmallestDrawn / 2,
            PixelScale = flat ? 0 : frame.Area.Height / 2f * frame.Projection.M22,
        };
        foreach (var shown in cells)
        {
            var grid = shown.Grid;
            grid.Cull(in view, world.Jobs);
            for (int c = 0; c < grid.Cells; c++)
            {
                foreach (int i in grid.SeenIn(c))
                {
                    ref var item = ref shown.Items[i];
                    if (!Find(shown, i, ref item)) continue;
                    if (item.Opacity >= 1) frame.Opaque.Add() = item;
                    if (item.Opacity < 1 || item.Mesh.HasBlended) frame.Blended.Add() = item;
                    Seen++;
                }
                foreach (int i in grid.CastersIn(c))
                {
                    ref var item = ref shown.Items[i];
                    if (!Find(shown, i, ref item)) continue;
                    frame.Casters.Add() = item;
                    Casting++;
                }
            }
        }
    }

    bool Find(Shown shown, int i, ref DrawItem item)
    {
        if (shown.Known[i]) return item.Mesh != null;
        shown.Known[i] = true;
        return frame.Library.TryGet(shown.Cell.Scenery[i].Mesh, out item.Mesh, out _);
    }

    /// <summary>Cells came or went: keeps the grids of those that stayed.</summary>
    void Sort(SceneSet now)
    {
        if (now != scenes) cells.Clear();
        scenes = now; revision = now.Revision;
        cells.RemoveAll(s => s.Revision != s.Cell.Revision || !now.All.Any(scene => scene.Active.Contains(s.Cell)));
        foreach (var scene in now.All) foreach (var cell in scene.Active)
            if (cell.Scenery.Length > 0 && !cells.Exists(s => s.Cell == cell)) cells.Add(Make(cell));
    }

    static Shown Make(SceneCell cell)
    {
        var from = cell.Scenery;
        var bounds = new VisibilityItem[from.Length];
        var items = new DrawItem[from.Length];
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var item = ref from[i];
            var ball = new BoundingSphere(item.Center.ToFramework(), item.Radius);
            // (a shadow map knows only solid: what is seen through as a whole casts none)
            bounds[i] = new() { Bounds = ball, Traits = item.Opacity >= 1 ? VisibilityTraits.Caster : VisibilityTraits.None };
            items[i] = new()
            {
                Tint = item.Tint.ToFramework(), Opacity = item.Opacity, Bounds = ball,
                World = Matrix.CreateScale(item.At.Scale) * Matrix.CreateFromQuaternion(item.At.Rotation.ToFramework()) * Matrix.CreateTranslation(item.At.Position.ToFramework()),
            };
        }
        return new(cell) { Grid = new VisibilityGrid(bounds), Items = items, Known = new bool[items.Length] };
    }
}
