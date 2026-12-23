using CodexEngine.Rendering;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>A material on a mesh, in the engine's stock frame over a world of its own: a camera, a sun that can be turned, a lamp and the mesh.</summary>
public sealed class MaterialPicture : IDisposable
{
    static readonly RenderQuality Tier = RenderQuality.Ultra with { TemporalSmoothing = false, MultiSampleCount = 4, LocalShadows = 1, LightShafts = false };

    readonly CodexECS.EcsWorld world = new();
    readonly EditorView view;
    readonly Rendering.Frame.FrameContext frame;
    readonly CodexECS.PipelineHost host;
    readonly int sun, shown, lamp;
    float shadowReach;
    double clock;

    public readonly MaterialLibrary Materials;
    /// <summary>The way the sun stands: radians round, and over the horizon.</summary>
    public float Turn = 2.6f, Height = .9f;
    /// <summary>A white lamp close by, for its highlight.</summary>
    public bool Lamp;

    public MaterialPicture(Microsoft.Xna.Framework.Graphics.GraphicsDevice gpu, EditorView view, MeshCache meshes, string content)
    {
        this.view = view;
        frame = new Rendering.Frame.FrameContext(gpu, Path.Combine(AppContext.BaseDirectory, "Content"), "")
        {
            SkyColor = new(.36f, .38f, .43f), Backdrop = EditorView.LinearOf(EditorView.Ground),
        };
        frame.Materials = Materials = new MaterialLibrary(frame, content);
        frame.Library = new Rendering.Frame.MeshLibrary(name => name[0] == '#' ? new EditorMesh(PreviewShapes.Of(name[1..]), _ => frame.Meshes.Texture("")).Batch(frame.Meshes) : meshes.BatchOf(frame.Meshes, name));
        world.SetService(frame);
        world.SetService(view);
        frame.LightWorlds.Add(world);

        int camera = world.Create();
        world.Add<Cameras.CameraView>(camera); world.Add<Cameras.MainCamera>(camera);
        sun = world.Create(); world.Add<Lighting.SunLight>(sun); world.Add<Runtime.Entities.WorldTransform>(sun);
        shown = world.Create(); world.Add<Runtime.Entities.MeshRef>(shown); world.Add<Runtime.Entities.MaterialOverride>(shown); world.Add<Runtime.Entities.WorldTransform>(shown);
        lamp = world.Create();

        var asset = Rendering.Frame.StockFrame.Default();
        asset[CodexECS.ESystemCategory.LateUpdate][0] = new CodexECS.PipelineEntry { Name = typeof(EditorCameraSystem).FullName };
        asset.Find(CodexECS.ESystemCategory.Draw, "Frame/Scene").Children.Add(new CodexECS.PipelineEntry { Name = typeof(EditorLinesPass).FullName });
        host = new CodexECS.PipelineHost(world, asset);
        Reach();
        Rendering.Frame.StockFrame.Apply(host, Tier);
        Rendering.Frame.StockFrame.Check(host);
    }

    /// <summary>Draws it into the view's area of the back buffer.</summary>
    /// <param name="mesh">A .brm from the content folder, or one of <see cref="PreviewShapes"/> after a #.</param>
    public void Draw(string mesh, string material, float dt)
    {
        clock += dt;
        frame.Seconds = (float)(clock % 3600); frame.Delta = dt;
        var name = Runtime.Entities.Symbol.Of(mesh);
        ref var its = ref world.Get<Runtime.Entities.MeshRef>(shown);
        its = new() { Mesh = name, Tint = N.Vector3.One, Opacity = 1 };
        // (a mesh that has the material on some of its surfaces is shown as it is, with the others beside it)
        var wanted = Runtime.Entities.Symbol.Of(material);
        world.Get<Runtime.Entities.MaterialOverride>(shown) = new() { Material = Has(name, material) ? default : wanted };
        world.Get<Runtime.Entities.WorldTransform>(shown) = new() { Rotation = N.Quaternion.Identity, Scale = 1 };
        world.Get<Lighting.SunLight>(sun) = new() { Color = new(1, .96f, .88f), Intensity = 1.6f };
        world.Get<Runtime.Entities.WorldTransform>(sun) = new() { Rotation = N.Quaternion.CreateFromYawPitchRoll(Turn, -Height, 0), Scale = 1 };
        if (Lamp)
        {
            float reach = view.Distance;
            var light = Lighting.LocalLight.Point(view.Target + (view.Right * .5f + view.Up * .5f - view.Forward * .5f) * reach, new N.Vector3(.5f) * (reach * reach), reach * 3);
            light.Traits |= Lighting.LightTraits.CastsShadows;
            world.GetOrAddComponent<Lighting.LocalLight>(lamp) = light;
        }
        else if (world.Have<Lighting.LocalLight>(lamp)) world.Remove<Lighting.LocalLight>(lamp);
        Reach();
        frame.Area = view.Area;
        host.Tick(CodexECS.ESystemCategory.LateUpdate);
        host.Tick(CodexECS.ESystemCategory.Draw);
    }

    bool Has(Runtime.Entities.Symbol mesh, string material)
    {
        if (mesh.ToString()[0] == '#' || Materials.For(mesh) is not { } own) return false;
        for (int i = 0; i < Runtime.Entities.MaterialOverride.MostSlots * 8; i++) if (own.Of(i) is { } one && one.Name.Equals(material, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public void Forget(IReadOnlyList<string> changed)
    {
        frame.Library.Clear();
        foreach (string path in changed) Materials.Reload(path);
    }

    void Reach()
    {
        float wanted = MathF.Pow(2, MathF.Ceiling(MathF.Log2(Math.Clamp(view.ShadowReach, 4, 2048))));
        if (wanted <= shadowReach && wanted >= shadowReach / 4) return;
        shadowReach = wanted;
        frame.Quality = Tier;
        frame.MakeShadows(wanted, wanted * 2);
    }

    public void Dispose() { host.Dispose(); frame.Dispose(); }
}
