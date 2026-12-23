using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Runtime.Scenes;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// Puts the scenery of a baked scene that the main camera sees, or that may cast a shadow into its view, into the
/// <see cref="FrameContext"/>'s lists, beside what <see cref="MeshGatherSystem"/> put there. Each of the
/// <see cref="SceneSet"/>'s scenes' cells has a <see cref="VisibilityGrid"/>, made when the cell comes. A far cell's scenery is left out where a nearer cell is in. Nothing to do in a world
/// without a scene. The cells of a <see cref="LooseScenery"/> are drawn with them.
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
        /// <summary>A far cell's: whose each item is, by the place of that one in the cell's homes, and which homes a nearer cell shows now.</summary>
        public int[] Home;
        public bool[] Covered;
        /// <summary>One that is in no world: what is drawn of it is its own to say.</summary>
        public LooseScenery.Cell Loose;
        public Vector3 Tint = Vector3.One;
        public bool IsCovered(int item) => Loose != null ? Loose.Hidden[item] : Home != null && Covered[Home[item]];
    }

    readonly FrameContext frame;
    readonly List<Shown> cells = new();
    readonly Func<BoundingSphere, bool> casts;
    SceneSet scenes;
    LooseScenery loose;
    int revision = -1, looseRevision = -1, refilled;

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
        world.TryService(out SceneSet now); world.TryService(out LooseScenery beside);
        if (now == null && beside == null) return;
        if (now != scenes || beside != loose || now != null && now.Revision != revision || beside != null && beside.Revision != looseRevision) Sort(now, beside);
        if (cells.Count == 0 || frame.Library == null) return;
        // (in development: a mesh has other materials than when it was first seen)
        if (frame.Materials != null && frame.Materials.Refilled != refilled)
        {
            refilled = frame.Materials.Refilled;
            foreach (var shown in cells) Array.Clear(shown.Known);
        }
        // (without perspective nothing is smaller for being far away)
        bool flat = frame.Projection.M44 == 1;
        var view = new VisibilityView
        {
            Frustum = frame.Frustum, Eye = frame.Eye, Casts = casts, MinPixels = frame.SmallestDrawn / 2,
            PixelScale = flat ? 0 : frame.Area.Height / 2f * frame.Projection.M22,
        };
        foreach (var shown in cells)
        {
            if (shown.Loose != null && shown.Loose.Tint != shown.Tint) Dye(shown);
            var grid = shown.Grid;
            grid.Cull(in view, world.Jobs);
            for (int c = 0; c < grid.Cells; c++)
            {
                foreach (int i in grid.SeenIn(c))
                {
                    ref var item = ref shown.Items[i];
                    if (shown.IsCovered(i) || !Find(shown, i, ref item)) continue;
                    if (item.Opacity >= 1) frame.Opaque.Add() = item;
                    if (item.Opacity < 1 || item.Mesh.HasBlended || item.Materials is { SeenThrough: true }) frame.Blended.Add() = item;
                    Seen++;
                }
                foreach (int i in grid.CastersIn(c))
                {
                    ref var item = ref shown.Items[i];
                    if (shown.IsCovered(i) || !Find(shown, i, ref item)) continue;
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
        if (!frame.Library.TryGet(shown.Cell.Scenery[i].Mesh, out item.Mesh, out _)) return false;
        item.Materials = frame.Materials?.For(shown.Cell.Scenery[i].Mesh);
        return true;
    }

    /// <summary>Cells came or went: keeps the grids of those that stayed.</summary>
    void Sort(SceneSet now, LooseScenery beside)
    {
        if (now != scenes || beside != loose) cells.Clear();
        scenes = now; loose = beside;
        revision = now?.Revision ?? -1; looseRevision = beside?.Revision ?? -1;
        cells.RemoveAll(s => s.Loose != null ? !beside.Cells.Contains(s.Loose) : s.Revision != s.Cell.Revision || !now.All.Any(scene => scene.Active.Contains(s.Cell)));
        if (beside != null)
            foreach (var cell in beside.Cells)
            {
                if (cell.Of.Scenery.Length == 0 || cells.Exists(s => s.Loose == cell)) continue;
                var made = Make(cell.Of);
                made.Loose = cell;
                cells.Add(made);
            }
        if (now == null) return;
        foreach (var scene in now.All) foreach (var cell in scene.Active)
            if (cell.Scenery.Length > 0 && !cells.Exists(s => s.Cell == cell)) cells.Add(Make(cell));
        foreach (var scene in now.All) foreach (var shown in cells)
            if (shown.Home != null && scene.Active.Contains(shown.Cell))
                for (int h = 0; h < shown.Covered.Length; h++)
                    shown.Covered[h] = shown.Cell.Homes[h] is var home && scene.HasNearer(shown.Cell.Key.Level, home.X, home.Z);
    }

    static void Dye(Shown shown)
    {
        shown.Tint = shown.Loose.Tint;
        for (int i = 0; i < shown.Items.Length; i++) shown.Items[i].Tint = shown.Cell.Scenery[i].Tint.ToFramework() * shown.Tint;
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
        var made = new Shown(cell) { Grid = new VisibilityGrid(bounds), Items = items, Known = new bool[items.Length] };
        if (cell.Homes.Length == 0) return made;
        made.Home = new int[items.Length];
        made.Covered = new bool[cell.Homes.Length];
        int at = 0;
        for (int h = 0; h < cell.Homes.Length; h++) for (int k = 0; k < cell.Homes[h].Count; k++) made.Home[at++] = h;
        return made;
    }
}
