using CodexEngine.Waters;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>What the water mirrors where neither the scene on screen nor a cube shows anything. The first that is there is taken.</summary>
public struct WaterSky
{
    /// <summary>The picture sky the frame draws.</summary>
    public CrossCubeSkybox Cross;
    /// <summary>Or the scattered one, multiplied by <see cref="Share"/>.</summary>
    public ScatteredSky Scattered;
    public float Share;
    /// <summary>Or this light all round, linear.</summary>
    public Vector3 Plain;
}

/// <summary>
/// Draws the surfaces of a <see cref="WaterField"/> (Shaders/Water.slang): one mesh of rings round the eye, fine under it and coarse at
/// the horizon, moved by the same waves the field tells the simulation. Drawn over the finished opaque scene, whose picture and
/// depth it copies first to bend and to mirror; it writes colour and depth, so smoothing over time, depth of field and soft particles
/// take the water as a surface. <see cref="DrawUnder"/> then colours the picture of an eye that is under it.
/// Views with perspective only. Allocates nothing once its first frame is drawn.
/// </summary>
public sealed class WaterRenderer : IDisposable
{
    const int Sectors = 16;
    const float Reach = 24000;

    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly EffectTechnique water, copy, under;
    readonly VertexPositionTexture[] triangle = [new(new(-1, 1, 0), new(0, 0)), new(new(3, 1, 0), new(2, 0)), new(new(-1, -3, 0), new(0, 2))];
    static readonly VertexDeclaration Layout = new(new VertexElement(0, VertexElementFormat.Vector2, VertexElementUsage.Position, 0));
    readonly Vector4[] waves = new Vector4[WaterSwell.Most], phases = new Vector4[WaterSwell.Most / 4];
    VertexBuffer points;
    IndexBuffer indices;
    WaterWaves wind;
    RenderTarget2D behind;
    int segments, rings;

    /// <summary>The effect, for a game that sets more on it, or <see cref="FrameContext.BindLight"/>.</summary>
    public Effect Material => effect;
    /// <summary>Points round the eye: 96 is coarse, 160 fine. The rings follow, so the cells stay square.</summary>
    public int Detail { get; set; } = 160;
    /// <summary>Mirrors what is on screen, by rays through its depth.</summary>
    public bool Reflections { get; set; } = true;
    /// <summary>A cube of what stands round the eye, mirrored where the screen shows nothing; null: none.</summary>
    public LocalReflections Surroundings { get; set; }
    /// <summary>How hard it rains, 0 to 1: rings on the water near the eye.</summary>
    public float Rain { get; set; }
    /// <summary>The way the small waves run over the ground (x, z). It is taken when the first water is drawn.</summary>
    public Vector2 WindWay { get; set; } = new(1, .3f);
    public WaterSky Sky;

    /// <param name="effectPath">Water.cfx, or a game's own effect with its techniques Water, Copy and Under and its parameters.</param>
    public WaterRenderer(GraphicsDevice gpu, string effectPath)
    {
        this.gpu = gpu;
        effect = new Effect(gpu, File.ReadAllBytes(effectPath));
        water = effect.Techniques["Water"]; copy = effect.Techniques["Copy"]; under = effect.Techniques["Under"];
        effect.Parameters["CopyColour"].SetValue((Texture2D)null);
    }

    /// <summary>The rings' distances from under the eye for a mesh of so many segments: even at first, then each cell as long as it is wide.</summary>
    internal static List<float> Rings(int segments)
    {
        var at = new List<float> { 0 };
        float wide = MathF.Tau / segments;
        while (at[^1] < Reach) at.Add(at[^1] + MathF.Max(.12f, at[^1] * wide));
        return at;
    }

    void Mesh()
    {
        int round = Math.Clamp(Detail, 32, 512) / Sectors * Sectors;
        if (round == segments) return;
        points?.Dispose(); indices?.Dispose();
        segments = round;
        var far = Rings(round);
        rings = far.Count;
        var list = new Vector2[(round + 1) * rings];
        for (int r = 0; r < rings; r++)
            for (int s = 0; s <= round; s++) list[r * (round + 1) + s] = new(s * MathF.Tau / round, far[r]);
        points = new VertexBuffer(gpu, Layout, list.Length, BufferUsage.WriteOnly);
        points.SetData(list);
        var order = new int[round * (rings - 1) * 6];
        int n = 0, wedge = round / Sectors;
        for (int sector = 0; sector < Sectors; sector++)
            for (int r = 0; r < rings - 1; r++)
                for (int s = sector * wedge; s < (sector + 1) * wedge; s++)
                {
                    int a = r * (round + 1) + s, b = a + 1, c = a + round + 1, d = c + 1;
                    // (the angle runs from +x toward +z: clockwise seen from above)
                    order[n++] = a; order[n++] = c; order[n++] = d;
                    order[n++] = a; order[n++] = d; order[n++] = b;
                }
        indices = new IndexBuffer(gpu, IndexElementSize.ThirtyTwoBits, order.Length, BufferUsage.WriteOnly);
        indices.SetData(order);
    }

    /// <summary>Gives an effect that includes WaterSwell.inc.slang a surface's long waves, with their phases at (x, z): where the shader reckons from.</summary>
    public void BindSwell(Effect to, WaterSwell swell, double x, double z, double seconds)
    {
        var from = swell.Waves;
        for (int i = 0; i < waves.Length; i++)
        {
            waves[i] = i < from.Length ? new(from[i].X, from[i].Y, from[i].Z, from[i].W) : Vector4.Zero;
            float phase = i < from.Length ? swell.Phase(i, x, z, seconds) : 0;
            ref var four = ref phases[i >> 2];
            switch (i & 3) { case 0: four.X = phase; break; case 1: four.Y = phase; break; case 2: four.Z = phase; break; default: four.W = phase; break; }
        }
        to.Parameters["SwellWaves"].SetValue(waves);
        to.Parameters["SwellPhases"].SetValue(phases);
        to.Parameters["SwellSum"].SetValue(new Vector2(from.Length, swell.Choppiness));
    }

    /// <summary>
    /// Draws every surface in view into the scene and the surface target beside it. The frame's light must have been set on
    /// <see cref="Material"/>. Ends with the scene alone bound.
    /// </summary>
    /// <param name="projection">With the jitter the scene was drawn with.</param>
    /// <param name="seconds">The water's time: the field's own, or the time between two ticks the frame shows.</param>
    public void Draw(WaterField field, RenderTarget2D scene, ScreenSpaceAmbientOcclusion surfaces, Matrix view, Matrix projection, Vector3 eye,
        BoundingFrustum frustum, double seconds)
    {
        bool any = false;
        for (int i = 0; i < field.Count; i++) any |= Seen(field[i], frustum);
        if (!any) return;
        Mesh();
        // (the small waves' own target: before the scene is taken up again)
        wind ??= new WaterWaves(gpu, WindWay);
        wind.Update(seconds);
        Copy(scene, surfaces.Surfaces);

        surfaces.BeginLate(scene);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.Default; gpu.RasterizerState = RasterizerState.CullNone;
        var p = effect.Parameters;
        Common(view, projection, eye, seconds);
        effect.CurrentTechnique = water;
        gpu.SetVertexBuffer(points);
        gpu.Indices = indices;
        for (int i = 0; i < field.Count; i++)
        {
            var body = field[i];
            if (!Seen(body, frustum)) continue;
            BindSwell(effect, body.Swell, eye.X, eye.Z, seconds);
            wind.Bind(effect, body.Surface.Wind > 0 ? WaterWaves.SlopeFor(body.Surface.Wind) : 0);
            Dress(in body.Look);
            p["WaterPlace"].SetValue(new Vector2(body.Place.Y - eye.Y, segments));
            p["WaterRegion"].SetValue(body.Endless ? Vector4.Zero : new Vector4(body.Place.X - eye.X, body.Place.Z - eye.Z, body.Surface.Size.X * .5f, body.Surface.Size.Y * .5f));
            p["WaterAlong"].SetValue(new Vector2(body.Along.X, body.Along.Y));
            p["WaterTime"].SetValue(new Vector4((float)(seconds % 3600), Rain, Reflections ? 1 : 0, body.Look.CrestFoam));
            water.Passes[0].Apply();
            Sweep(body, frustum, eye);
        }
        surfaces.EndLate();
        Leave();
    }

    /// <summary>
    /// Colours the picture as seen from under the surface when the eye, or the lower edge of its glass, is under it; returns
    /// whether it did. After all that stands in the water is drawn, with the scene bound, which it leaves bound.
    /// </summary>
    /// <param name="near">The view's near plane.</param>
    public bool DrawUnder(WaterField field, RenderTarget2D scene, ScreenSpaceAmbientOcclusion surfaces, Matrix view, Matrix projection, Vector3 eye,
        float near, double seconds)
    {
        WaterBody within = null;
        float over = 0;
        System.Numerics.Vector3 faces = default;
        // (the farthest corner of the near plane, which goes under first)
        float reach = near * (1 + 1 / MathF.Abs(projection.M22) + 1 / MathF.Abs(projection.M11));
        for (int i = 0; i < field.Count; i++)
        {
            var body = field[i];
            if (eye.Y > body.Place.Y + body.Swell.Highest + reach || !body.Covers(eye.X, eye.Z)) continue;
            float up = body.Height(eye.X, eye.Z, seconds, out var normal) - eye.Y;
            if (up < -reach || within != null && up <= over) continue;
            (within, over, faces) = (body, up, normal);
        }
        if (within == null) return false;
        Copy(scene, surfaces.Surfaces);
        gpu.SetRenderTarget(scene);
        Common(view, projection, eye, seconds);
        Dress(in within.Look);
        effect.Parameters["UnderLean"].SetValue(new Vector4(over, -faces.X / faces.Y, -faces.Z / faces.Y, near));
        gpu.BlendState = ColourOver; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
        effect.CurrentTechnique = under;
        under.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, triangle, 0, 1);
        Leave();
        return true;
    }

    /// <summary>By coverage; the scene's alpha stays.</summary>
    static readonly BlendState ColourOver = new()
    {
        Name = "CodexEngine.UnderWater", ColorSourceBlend = Blend.SourceAlpha, ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One,
    };

    void Common(Matrix view, Matrix projection, Vector3 eye, double seconds)
    {
        var p = effect.Parameters;
        new ViewRays(view, projection).Bind(effect, behind.Width, behind.Height);
        p["WorldClip"].SetValue(view * projection);
        p["ViewRight"].SetValue(new Vector3(view.M11, view.M21, view.M31)); p["ViewUp"].SetValue(new Vector3(view.M12, view.M22, view.M32));
        view.Translation = Vector3.Zero;
        p["WaterClip"].SetValue(view * projection);
        p["WaterEye"].SetValue(eye);
        p["Behind"].SetValue(behind); p["BehindDepths"].SetValue(behind);
        var cross = Sky.Cross;
        if (cross != null)
        {
            p["SkyCross"].SetValue(cross.Cross); p["SkyTurn"].SetValue(cross.Turn);
            // (what the sky pass draws from an encoded picture, decoded as it does)
            p["SkyGain"].SetValue(new Vector4(cross.DrawGain, 2));
        }
        else p["SkyGain"].SetValue(new Vector4(Sky.Plain, 0));
        if (cross == null && Sky.Scattered != null) Sky.Scattered.Bind(effect, Sky.Share);
        else p["ScatteredSkySun"].SetValue(Vector4.Zero);
        if (Surroundings is { Ready: true }) Surroundings.Bind(effect); else p["ReflectionPlace"].SetValue(Vector4.Zero);
    }

    void Dress(in WaterLook look)
    {
        var p = effect.Parameters;
        p["Absorption"].SetValue(look.Absorption.ToFramework()); p["Body"].SetValue(look.Body.ToFramework()); p["Glow"].SetValue(look.Glow.ToFramework());
        p["WaterMore"].SetValue(new Vector4(look.Murk, look.Refraction, look.ShoreFoam, look.Edge));
    }

    /// <summary>The scene and its depth in one picture that can be read while the scene is drawn into.</summary>
    void Copy(RenderTarget2D scene, Texture2D depths)
    {
        if (behind == null || behind.Width != scene.Width || behind.Height != scene.Height)
        {
            behind?.Dispose();
            behind = new RenderTarget2D(gpu, scene.Width, scene.Height, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        }
        // (the light just bound stays: only the copy's own two textures are set here)
        effect.Parameters["Behind"].SetValue((Texture2D)null); effect.Parameters["BehindDepths"].SetValue((Texture2D)null);
        gpu.SetVertexBuffer(null);
        gpu.SetRenderTarget(behind);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
        effect.Parameters["CopyColour"].SetValue(scene); effect.Parameters["CopyDepth"].SetValue(depths);
        effect.CurrentTechnique = copy;
        copy.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, triangle, 0, 1);
        effect.Parameters["CopyColour"].SetValue((Texture2D)null); effect.Parameters["CopyDepth"].SetValue((Texture2D)null);
    }

    void Leave()
    {
        effect.Parameters["Behind"].SetValue((Texture2D)null); effect.Parameters["BehindDepths"].SetValue((Texture2D)null);
        gpu.BlendState = BlendState.Opaque;
    }

    static bool Seen(WaterBody body, BoundingFrustum frustum)
    {
        if (body.Endless) return true;
        var half = new Vector3(new Vector2(body.Surface.Size.X, body.Surface.Size.Y).Length() * .5f, body.Swell.Highest, 0);
        half.Z = half.X;
        var at = body.Place.ToFramework();
        return frustum.Intersects(new BoundingBox(at - half, at + half));
    }

    /// <summary>Draws the wedges of the mesh that may be in view, those side by side in one call.</summary>
    void Sweep(WaterBody body, BoundingFrustum frustum, Vector3 eye)
    {
        int each = indices.IndexCount / Sectors, first = -1;
        for (int sector = 0; sector <= Sectors; sector++)
        {
            bool shown = sector < Sectors && Shown(sector, body, frustum, eye);
            if (shown) { if (first < 0) first = sector; continue; }
            if (first >= 0) gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, points.VertexCount, first * each, (sector - first) * each / 3);
            first = -1;
        }
    }

    static bool Shown(int sector, WaterBody body, BoundingFrustum frustum, Vector3 eye)
    {
        // A wedge past one side of the view with all its corners, waves and all, is not in it.
        float up = body.Swell.Highest * 2 + .1f, a = sector * MathF.Tau / Sectors, b = (sector + 1) * MathF.Tau / Sectors;
        var under = new Vector3(eye.X, body.Place.Y, eye.Z);
        // (the chord between the two far corners cuts into the wedge: they are taken out past it)
        const float Far = Reach * 1.03f;
        var c = under + new Vector3(MathF.Cos(a) * Far, 0, MathF.Sin(a) * Far);
        var d = under + new Vector3(MathF.Cos(b) * Far, 0, MathF.Sin(b) * Far);
        return !(Past(frustum.Left) || Past(frustum.Right) || Past(frustum.Top) || Past(frustum.Bottom) || Past(frustum.Near));

        bool Past(in Plane side) => side.DotCoordinate(under) > up && side.DotCoordinate(c) > up && side.DotCoordinate(d) > up;
    }

    public void Dispose() { points?.Dispose(); indices?.Dispose(); wind?.Dispose(); behind?.Dispose(); effect.Dispose(); }
}
