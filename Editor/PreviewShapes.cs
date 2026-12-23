using CodexEngine.Rendering;
using Foundry.Content;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>Meshes to look at a material on: a metre across, standing on the ground, white.</summary>
public static class PreviewShapes
{
    public static readonly string[] Names = ["sphere", "cube", "plane"];

    public static Geometry Of(string name) => name switch { "cube" => Cube(), "plane" => Plane(), _ => Sphere() };

    sealed class Maker
    {
        readonly List<float> positions = new(), normals = new(), tangents = new(), uvs = new();
        readonly List<int> indices = new();
        public int Count => positions.Count / 3;

        public void Corner(N.Vector3 at, N.Vector3 normal, N.Vector3 along, float u, float v)
        {
            positions.AddRange([at.X, at.Y, at.Z]); normals.AddRange([normal.X, normal.Y, normal.Z]);
            tangents.AddRange([along.X, along.Y, along.Z, 1]); uvs.AddRange([u, v]);
        }
        /// <summary>A grid of corners laid row by row from <paramref name="first"/>, as triangles.</summary>
        public void Rows(int first, int across, int down)
        {
            for (int y = 0; y < down; y++)
                for (int x = 0; x < across; x++)
                {
                    int a = first + y * (across + 1) + x, b = a + across + 1;
                    indices.AddRange([a, a + 1, b, a + 1, b + 1, b]);
                }
        }
        /// <summary>A square face round a point, as wide as twice its two half edges; uv 0 to 1, v down.</summary>
        public void Face(N.Vector3 middle, N.Vector3 right, N.Vector3 up, int cells, float tiles)
        {
            int first = Count;
            var normal = N.Vector3.Normalize(N.Vector3.Cross(right, up));
            for (int y = 0; y <= cells; y++)
                for (int x = 0; x <= cells; x++)
                {
                    float u = (float)x / cells, v = (float)y / cells;
                    Corner(middle + right * (u * 2 - 1) + up * (1 - v * 2), normal, N.Vector3.Normalize(right), u * tiles, v * tiles);
                }
            Rows(first, cells, cells);
        }
        public Geometry Done()
        {
            var colors = new uint[Count];
            Array.Fill(colors, uint.MaxValue);
            return new Geometry(positions.ToArray(), normals.ToArray(), tangents.ToArray(), uvs.ToArray(), colors, indices.ToArray(), [new DrawSurface(0, indices.Count, "", 0)]);
        }
    }

    static Geometry Sphere()
    {
        const int across = 64, down = 32;
        var m = new Maker();
        for (int y = 0; y <= down; y++)
            for (int x = 0; x <= across; x++)
            {
                float turn = MathF.Tau * x / across, fall = MathF.PI * y / down;
                var n = new N.Vector3(MathF.Sin(fall) * MathF.Cos(turn), MathF.Cos(fall), -MathF.Sin(fall) * MathF.Sin(turn));
                // (twice round and once down: a picture keeps about its shape)
                m.Corner(n * .5f + new N.Vector3(0, .5f, 0), n, new(-MathF.Sin(turn), 0, -MathF.Cos(turn)), 2f * x / across, (float)y / down);
            }
        m.Rows(0, across, down);
        return m.Done();
    }

    static Geometry Cube()
    {
        var m = new Maker();
        var up = new N.Vector3(0, .5f, 0);
        foreach (var n in new[] { N.Vector3.UnitX, -N.Vector3.UnitX, N.Vector3.UnitZ, -N.Vector3.UnitZ })
            m.Face(n * .5f + up, N.Vector3.Cross(N.Vector3.UnitY, n) * .5f, up, 1, 1);
        m.Face(up * 2, new(.5f, 0, 0), new(0, 0, -.5f), 1, 1);
        m.Face(default, new(.5f, 0, 0), new(0, 0, .5f), 1, 1);
        return m.Done();
    }

    static Geometry Plane()
    {
        var m = new Maker();
        m.Face(default, new(1, 0, 0), new(0, 0, -1), 1, 2);
        return m.Done();
    }
}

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
