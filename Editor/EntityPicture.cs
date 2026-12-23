using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Decals;
using CodexEngine.Lighting;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Entities;
using CodexEngine.Waters;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// The picture of the open prefab or scene: the engine's stock frame over a world of the picture's own, which holds a
/// camera, a sun and a copy of every mesh, local light, decal and water surface. Nothing is added to the document's world. A scene's own sun lights it.
/// </summary>
public sealed class EntityPicture : IDisposable
{
    static readonly RenderQuality Tier = RenderQuality.Ultra with { TemporalSmoothing = false, MultiSampleCount = 4, LocalShadows = 8, LocalShadowFaces = 24, LightShafts = false };

    /// <summary>What a scene may hold beside its meshes. (Particles are a game's to play: the particle mode shows those.)</summary>
    const FrameExtras Extras = FrameExtras.Decals | FrameExtras.Water;

    readonly EcsWorld world = new();
    readonly EditorView view;
    readonly FrameContext frame;
    readonly PipelineHost host;
    /// <summary>The copies of a document's meshes, one for each in turn.</summary>
    sealed class Copies
    {
        public readonly List<int> Ids = new();
        /// <summary>The document's change they were made after.</summary>
        public int Revision = -1;
        /// <summary>Its own sun, or 0.</summary>
        public int Sun;
    }
    readonly Dictionary<EntityDocument, Copies> copies = new();
    readonly List<EntityDocument> shown = new(), gone = new();
    /// <summary>The grounds, the open scene's first.</summary>
    readonly List<(Runtime.Terrains.Terrain Of, TerrainRenderer Drawn)> grounds = new();
    readonly List<Runtime.Terrains.Terrain> wantedGrounds = new();
    /// <summary>Those of far cells, which come last: the scene's own ground, whose they are and which level's.</summary>
    readonly List<(Runtime.Terrains.Terrain Own, FarView Far, int Level)> farGrounds = new();
    readonly List<Runtime.Terrains.Terrain> under = new();
    readonly LooseScenery distant = new();
    readonly Dictionary<FarView.Cell, LooseScenery.Cell> distantCells = new();
    readonly List<FarView.Cell> gonePast = new();
    readonly Dictionary<FarView, int> seenFar = new();
    readonly List<FarView> fars = new();
    readonly HashSet<string> groundKeys = new(StringComparer.OrdinalIgnoreCase);
    readonly int sun;
    float shadowReach;
    readonly GraphicsDevice gpu;
    readonly string content;
    /// <summary>The project's, kept here while the view shows meshes without them.</summary>
    readonly MaterialLibrary materials;
    bool looksRead;
    /// <summary>The layer shown over the ground.</summary>
    string layer;

    /// <param name="content">The project's content folder: the ground's pictures are named from there.</param>
    public EntityPicture(GraphicsDevice gpu, EditorView view, MeshCache meshes, string content)
    {
        this.view = view; this.gpu = gpu; this.content = content;
        // (the cache finds the textures: they lie in folders of their own beside the meshes)
        frame = new FrameContext(gpu, Path.Combine(AppContext.BaseDirectory, "Content"), "")
        {
            SkyColor = new(.36f, .38f, .43f),
            Backdrop = EditorView.LinearOf(EditorView.Ground),
            // (a scene has thousands of things that far away are a dot)
            SmallestDrawn = 3,
        };
        frame.Library = new MeshLibrary(name => meshes.BatchOf(frame.Meshes, name));
        frame.Materials = materials = new MaterialLibrary(frame, content);
        world.SetService(frame);
        world.SetService(view);
        world.SetService(distant);
        frame.LightWorlds.Add(world);
        // (without the folder: the project's decal looks are read when a document first has a decal)
        StockFrame.Extend(frame, Extras);

        int camera = world.Create();
        world.Add<CameraView>(camera); world.Add<MainCamera>(camera);
        sun = world.Create();
        world.Add<SunLight>(sun); world.Add<WorldTransform>(sun);

        // The stock frame with two changes: the camera is the view's, and the lines that stand among the meshes are drawn
        // into the scene, where its depth is.
        var asset = StockFrame.Default(Extras);
        asset[ESystemCategory.LateUpdate][0] = new PipelineEntry { Name = typeof(EditorCameraSystem).FullName };
        asset.Find(ESystemCategory.Draw, "Frame/Scene").Children.Add(new PipelineEntry { Name = typeof(EditorLinesPass).FullName });
        host = new PipelineHost(world, asset);
        Reach();
        StockFrame.Apply(host, Tier);
        StockFrame.Check(host);
    }

    /// <summary>Draws the document into the view's area of the back buffer, with the lines gathered for among its meshes.</summary>
    /// <param name="layer">A layer of the terrain to lay over the ground in colours, or null.</param>
    /// <param name="together">The scenes shown, the document among them; null: it alone.</param>
    /// <param name="moved">Its entities stand elsewhere than its last change left them, for this picture only.</param>
    public void Draw(EntityDocument document, string layer = null, IReadOnlyList<SceneDocument> together = null, bool moved = false)
    {
        if (moved && copies.TryGetValue(document, out var before)) before.Revision = -1;
        shown.Clear();
        shown.Add(document);
        if (together != null) foreach (var other in together) if (other != document) shown.Add(other);
        Grounds(layer);
        Distant();
        Copy();
        Shine();
        Reach();
        frame.Area = view.Area;
        frame.Materials = view.Materials ? materials : null;
        if (frame.LightWorlds.Count > 0 != view.LocalLights) { if (view.LocalLights) frame.LightWorlds.Add(world); else frame.LightWorlds.Clear(); }
        host.Tick(ESystemCategory.LateUpdate);
        host.Tick(ESystemCategory.Draw);
        if (moved) copies[document].Revision = -1;
    }

    /// <summary>Files of the content folder changed: every mesh is made anew from the cache when it is next drawn, and what is of materials among them is read again.</summary>
    public void Forget(IReadOnlyList<string> changed)
    {
        frame.Library.Clear();
        foreach (string path in changed) materials.Reload(path);
    }

    /// <summary>Materials or which mesh has which changed, and no mesh.</summary>
    public void ReloadMaterial(string path) => materials.Reload(path);

    /// <summary>Textures of materials are still being read.</summary>
    public bool Loading => materials.Waiting > 0;

    void Grounds(string wanted)
    {
        wantedGrounds.Clear(); groundKeys.Clear();
        // (two scenes on one terrain: the first one's is drawn)
        foreach (var d in shown)
            if ((d as SceneDocument)?.Terrain is { } ground && groundKeys.Add(ground.Key)) wantedGrounds.Add(ground.Terrain);
        farGrounds.Clear();
        int own0 = wantedGrounds.Count;
        // (the coarser grounds of what is only seen from afar, after all others)
        foreach (var d in shown)
            if (d is SceneDocument { Far: { } far, Terrain: { } over } && wantedGrounds.IndexOf(over.Terrain) is >= 0 and var place && place < own0)
                for (int i = 0; i < far.Grounds.Count; i++) { wantedGrounds.Add(far.Grounds[i]); farGrounds.Add((over.Terrain, far, i)); }
        bool same = grounds.Count == wantedGrounds.Count;
        for (int i = 0; same && i < grounds.Count; i++) same = grounds[i].Of == wantedGrounds[i];
        if (!same)
        {
            bool had = grounds.Count > 0;
            // (the colours of a layer are the open scene's)
            if (had) grounds[0].Drawn.ShowLayer(null);
            layer = null;
            var were = grounds.ToList();
            grounds.Clear();
            foreach (var terrain in wantedGrounds)
            {
                int at = were.FindIndex(g => g.Of == terrain);
                grounds.Add((terrain, at >= 0 ? were[at].Drawn : new TerrainRenderer(gpu, frame.Effect("Terrain"), terrain, content)));
                if (at >= 0) were.RemoveAt(at);
            }
            foreach (var (_, drawn) in were) drawn.Dispose();
            frame.Terrain = grounds.Count > 0 ? grounds[0].Drawn : null;
            frame.MoreTerrains.Clear();
            for (int i = 1; i < grounds.Count; i++) frame.MoreTerrains.Add(grounds[i].Drawn);
            for (int i = 0; i < farGrounds.Count; i++)
            {
                var (over, far, level) = farGrounds[i];
                under.Clear(); under.Add(over);
                for (int l = 0; l < level; l++) under.Add(far.Grounds[l]);
                grounds[own0 + i].Drawn.Under = under.ToArray();
                // (its edge need not be as high as that of the finer one beside it)
                grounds[own0 + i].Drawn.DeeperSkirt = 5 * (level + 1);
            }
            if (had != grounds.Count > 0) StockFrame.Apply(host, Tier);
        }
        // (of the open scene only: another's ground has no colours)
        var own = (shown[0] as SceneDocument)?.Terrain?.Terrain;
        if (own == null || layer == wanted) return;
        layer = wanted;
        int index = wanted == null ? -1 : own.Settings.LayerIndex(wanted);
        if (index < 0) frame.Terrain.ShowLayer(null);
        else frame.Terrain.ShowLayer(own.Layer(wanted), TerrainTools.Palette(own.Settings.Layers[index]));
    }

    /// <summary>What is out of date is as if seen through amber glass.</summary>
    static readonly Vector3 OldTint = new(1.15f, .72f, .34f);

    /// <summary>The far cells of the scenes shown, for the system that draws scenery.</summary>
    void Distant()
    {
        fars.Clear();
        foreach (var d in shown) if ((d as SceneDocument)?.Far is { } far) fars.Add(far);
        bool same = fars.Count == seenFar.Count;
        foreach (var far in fars) same &= seenFar.TryGetValue(far, out int was) && was == far.Revision;
        if (!same)
        {
            seenFar.Clear(); gonePast.Clear();
            foreach (var cell in distantCells.Keys)
            {
                bool there = false;
                foreach (var far in fars) there |= far.Contains(cell);
                if (!there) gonePast.Add(cell);
            }
            foreach (var cell in gonePast) { distant.Cells.Remove(distantCells[cell]); distantCells.Remove(cell); }
            foreach (var far in fars)
            {
                seenFar[far] = far.Revision;
                foreach (var cell in far.Cells)
                    if (!distantCells.ContainsKey(cell)) distant.Cells.Add(distantCells[cell] = new LooseScenery.Cell(cell.Baked) { Hidden = cell.Hidden });
            }
            distant.Revision++;
        }
        foreach (var (cell, drawn) in distantCells) drawn.Tint = cell.Age == FarAge.Old ? OldTint : Vector3.One;
    }

    /// <summary>Brings the copies in step with what is shown: only those of documents that changed are gone through.</summary>
    void Copy()
    {
        gone.Clear();
        foreach (var d in copies.Keys) if (!shown.Contains(d)) gone.Add(d);
        foreach (var d in gone) { Cut(copies[d].Ids, 0); copies.Remove(d); }
        foreach (var d in shown)
        {
            if (!copies.TryGetValue(d, out var its)) copies[d] = its = new Copies();
            if (its.Revision == d.Revision) continue;
            its.Revision = d.Revision;
            Copy(d, its);
        }
    }

    void Cut(List<int> ids, int to) { for (int i = ids.Count - 1; i >= to; i--) { world.Delete(ids[i]); ids.RemoveAt(i); } }

    void Copy(EntityDocument document, Copies its)
    {
        int used = 0;
        its.Sun = 0;
        foreach (int id in document.Shown())
        {
            if (its.Sun == 0 && document is SceneDocument && document.World.Have<SunLight>(id)) its.Sun = id;
            bool mesh = document.World.Have<MeshRef>(id);
            if (!mesh && !document.World.Have<LocalLight>(id) && !document.World.Have<Decal>(id) && !document.World.Have<WaterSurface>(id)) continue;
            if (used == its.Ids.Count) its.Ids.Add(world.Create());
            int copy = its.Ids[used++];
            Take<MeshRef>(document.World, id, copy);
            Take<MaterialOverride>(document.World, id, copy);
            Take<MaterialTweak>(document.World, id, copy);
            Take<LocalLight>(document.World, id, copy);
            Take<Decal>(document.World, id, copy);
            if (!looksRead && document.World.Have<Decal>(id)) ReadLooks();
            Take<WaterSurface>(document.World, id, copy);
            Take<WaterLook>(document.World, id, copy);
            world.GetOrAddComponent<WorldTransform>(copy) = document.World.Get<WorldTransform>(id);
        }
        Cut(its.Ids, used);
    }

    /// <summary>The project's decal looks. Files that do not read leave the scene without decals, and say why.</summary>
    void ReadLooks()
    {
        looksRead = true;
        try
        {
            var library = new DecalLibrary(gpu, Path.Combine(content, "Decals"));
            frame.Decals.Library.Dispose(); frame.Decals.Dispose();
            frame.Decals = new DecalRenderer(gpu, library);
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { Console.Error.WriteLine($"Decals: {e.Message}"); }
    }

    void Take<T>(EcsWorld from, int id, int copy) where T : struct, IComponent
    {
        if (from.Have<T>(id)) world.GetOrAddComponent<T>(copy) = from.Get<T>(id);
        else if (world.Have<T>(copy)) world.Remove<T>(copy);
    }

    /// <summary>The sun of the first document that has one, or the view's own.</summary>
    void Shine()
    {
        foreach (var d in shown)
        {
            if (copies[d].Sun is not (not 0 and var own)) continue;
            world.Get<SunLight>(sun) = d.World.Get<SunLight>(own);
            world.Get<WorldTransform>(sun) = d.World.Get<WorldTransform>(own);
            return;
        }
        world.Get<SunLight>(sun) = new SunLight { Color = new(1, .96f, .88f), Intensity = 1 };
        world.Get<WorldTransform>(sun) = new WorldTransform { Rotation = N.Quaternion.CreateFromYawPitchRoll(2.6f, -.9f, 0), Scale = 1 };
    }

    /// <summary>Shadow maps that cover what the view shows, be it a cup or a ship: made again when that changes by much.</summary>
    void Reach()
    {
        float wanted = MathF.Pow(2, MathF.Ceiling(MathF.Log2(Math.Clamp(view.ShadowReach, 4, 2048))));
        if (wanted <= shadowReach && wanted >= shadowReach / 4) return;
        shadowReach = wanted;
        frame.Quality = Tier;
        frame.MakeShadows(wanted, wanted * 2);
    }

    public void Dispose() { host.Dispose(); frame.Materials = materials; frame.Dispose(); }
}

/// <summary>The editor's camera in place of CameraSystem: the view as <see cref="EditorView"/> has it.</summary>
[System(ESystemCategory.LateUpdate)]
public sealed class EditorCameraSystem : EcsSystem
{
    readonly EditorView view;
    readonly EcsFilter cameras;

    public EditorCameraSystem(EcsWorld world)
    {
        view = world.Service<EditorView>();
        cameras = world.Filter().With<MainCamera>().With<CameraView>().Build();
        Order().Makes<CamerasComposed>();
    }

    public override void Tick(EcsWorld world)
    {
        foreach (int id in cameras)
            world.Get<CameraView>(id) = new CameraView
            {
                View = view.ViewMatrix.ToNumerics(), Projection = view.Projection.ToNumerics(),
                Position = view.Eye, Forward = view.Forward, Up = view.Up, Aspect = (float)view.Area.Width / view.Area.Height,
            };
    }
}

/// <summary>The lines that stand among the meshes: the grid, the spheres of fields.</summary>
[System(ESystemCategory.Draw)]
public sealed class EditorLinesPass : FramePass
{
    readonly EditorView view;

    public EditorLinesPass(EcsWorld world) : base(world)
    {
        view = world.Service<EditorView>();
        Order().Needs<SceneDrawn>().Before<PostPass>();
    }

    public override void Tick(EcsWorld world) => view.DrawInside(linear: true);
}
