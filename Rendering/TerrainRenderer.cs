using CodexEngine.Runtime.Terrains;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// Draws a <see cref="Runtime.Terrains.Terrain"/>: square patches of 32 by 32 cells with four levels of detail, each a
/// <see cref="VisibilityItem"/>, under the light every surface has (Shaders/LitSurface.inc.slang). It follows the terrain's tiles and
/// edits by itself: only the patches a change touched are uploaded again.
/// <para>
/// A frame: <see cref="Update"/>, <see cref="Cull"/>, <see cref="DrawCasters(DirectionalShadowMap)"/> in each cascade, then the light's
/// bindings on <see cref="Material"/> and <see cref="Draw"/>. The stock frame does that for <see cref="Frame.FrameContext.Terrain"/>.
/// </para>
/// </summary>
public sealed class TerrainRenderer : IDisposable
{
    sealed class Tile : IDisposable
    {
        public TerrainTile Source;
        public int Revision = -1, MaterialRevision = -1;
        /// <summary>The grids as last drawn, to find what a change touched.</summary>
        public ushort[] Heights;
        public byte[] Weights;
        public VertexBuffer Points;
        public VisibilityItem[] Items;
        public VisibilityGrid Patches;
        public bool[] Stale;
        /// <summary>The places in the settings' list of the tile's four materials, -1 for none.</summary>
        public readonly int[] Materials = [-1, -1, -1, -1];
        public Texture2D Overlay;
        public int OverlayRevision = -1;
        public void Dispose() { Points?.Dispose(); Overlay?.Dispose(); }
    }

    readonly GraphicsDevice gpu;
    readonly Effect shader;
    /// <summary>The same effect for the shadow maps, with no texture ever set: the maps themselves are on the other one.</summary>
    readonly Effect caster;
    readonly EffectParameter viewProjection, eye, tileOrigin, places, overlay, overlayScale, casterMatrix, casterOrigin;
    readonly EffectParameter[] albedos = new EffectParameter[4], normals = new EffectParameter[4];
    readonly Func<string, TextureUse, Texture2D> load;
    readonly Dictionary<string, Texture2D> textures = new(StringComparer.OrdinalIgnoreCase);
    readonly Texture2D flat;
    readonly Texture2D[] plain;
    readonly IndexBuffer[] levels = new IndexBuffer[TerrainMesh.Levels];
    readonly Dictionary<(int X, int Z), Tile> tiles = new();
    readonly List<(int X, int Z)> gone = new();
    /// <summary>What changed since the last update, in samples of the world's grid: first and last.</summary>
    readonly List<(int X0, int Z0, int X1, int Z1)> touched = new();
    readonly TerrainPoint[] points;
    readonly Vector4[] material = new Vector4[4];
    readonly int side, across, cellsAcross;
    int seen;
    TerrainLayer shown;
    readonly Color[] palette = new Color[256];
    Color[] cells;

    static readonly int[] MaterialSlots = [0, 6, 7, 8, 9, 10, 11, 12];
    /// <summary>What a material without a picture is drawn in, by its place in the list, so that two can be told apart.</summary>
    static readonly Color[] Plain = [new(104, 124, 78), new(128, 120, 108), new(150, 122, 84), new(176, 166, 136), new(92, 96, 104), new(118, 84, 66), new(196, 198, 202), new(70, 92, 88)];
    /// <summary>The colour of a material without a picture.</summary>
    public static Color PlainColor(int material) => Plain[Math.Max(material, 0) % Plain.Length];

    /// <param name="effect">The compiled effect, Terrain.cfx.</param>
    /// <param name="texture">A texture by the path the settings' materials name, or null for none. The renderer owns it then.</param>
    public TerrainRenderer(GraphicsDevice gpu, string effect, Terrain terrain, Func<string, TextureUse, Texture2D> texture)
    {
        this.gpu = gpu; Terrain = terrain; load = texture;
        var code = File.ReadAllBytes(effect);
        shader = new Effect(gpu, code); caster = new Effect(gpu, code);
        shader.CurrentTechnique = shader.Techniques["TerrainLit"]; caster.CurrentTechnique = caster.Techniques["TerrainShadow"];
        casterMatrix = caster.Parameters["ViewProjection"]; casterOrigin = caster.Parameters["TileOrigin"];
        viewProjection = shader.Parameters["ViewProjection"]; eye = shader.Parameters["Eye"];
        tileOrigin = shader.Parameters["TileOrigin"]; places = shader.Parameters["MaterialPlaces"];
        overlay = shader.Parameters["Overlay"]; overlayScale = shader.Parameters["OverlayScale"];
        for (int i = 0; i < 4; i++) { albedos[i] = shader.Parameters["Albedo" + i]; normals[i] = shader.Parameters["Normal" + i]; }
        flat = One(new Color(128, 128, 255));
        plain = Array.ConvertAll(Plain, One);
        cellsAcross = terrain.Settings.TileSamples - 1;
        side = TerrainMesh.SideOf(terrain.Settings.TileSamples);
        across = cellsAcross / side;
        points = new TerrainPoint[TerrainMesh.PointsOf(side)];
        for (int level = 0; level < levels.Length; level++)
        {
            var indices = TerrainMesh.Indices(side, level);
            levels[level] = new IndexBuffer(gpu, IndexElementSize.SixteenBits, indices.Length, BufferUsage.WriteOnly);
            levels[level].SetData(indices);
        }
        // (no baked light: what comes from all round is the cube's)
        shader.Parameters["UseAmbientCube"].SetValue(1f);

        Texture2D One(Color color) { var made = new Texture2D(gpu, 1, 1); made.SetData([color]); return made; }
    }

    /// <summary>The same with the materials' pictures (PNG, JPEG) under a folder. <paramref name="cache"/>: where they are kept compressed for the next run, or null.</summary>
    public TerrainRenderer(GraphicsDevice gpu, string effect, Terrain terrain, string content, string cache = null)
        : this(gpu, effect, terrain, (name, use) => TexturePreparation.Load(gpu, Path.Combine(content, name), use, cache)) { }

    public Terrain Terrain { get; }
    /// <summary>The effect, for what lights it: DirectionalShadowMap, ClusteredLights, LocalShadowAtlas, Atmosphere, and the colours of LitSurface.inc.slang.</summary>
    public Effect Material => shader;
    /// <summary>
    /// The radius of a patch on the screen, in pixels, below which its second, third and fourth level of detail is drawn. Set it
    /// before the first <see cref="Update"/>.
    /// </summary>
    public Vector3 CoarserBelow { get; set; } = new(120, 60, 30);
    /// <summary>Patches drawn by the last <see cref="Draw"/>, and their triangles.</summary>
    public int DrawnPatches { get; private set; }
    public int DrawnTriangles { get; private set; }

    /// <summary>
    /// Lays a layer over the ground, each value in its colour (256 of them at most, seen through by their alpha); null takes it off.
    /// </summary>
    public void ShowLayer(TerrainLayer layer, ReadOnlySpan<Color> colors = default)
    {
        shown = layer;
        if (layer == null) return;
        Array.Clear(palette);
        colors.CopyTo(palette);
        foreach (var tile in tiles.Values) tile.OverlayRevision = -1;
    }

    /// <summary>Takes up the terrain's changes since the last time. Before anything is drawn in the frame.</summary>
    public void Update()
    {
        if (seen == Terrain.Changes) return;
        seen = Terrain.Changes;
        touched.Clear(); gone.Clear();
        foreach (var (at, _) in tiles) if (Terrain.Tile(at.X, at.Z) == null) gone.Add(at);
        foreach (var at in gone) { tiles[at].Dispose(); tiles.Remove(at); Touch(at.X, at.Z, 0, 0, cellsAcross, cellsAcross); }
        foreach (var source in Terrain.Tiles)
        {
            var at = (source.X, source.Z);
            if (!tiles.TryGetValue(at, out var tile)) { tiles[at] = tile = Make(); Touch(source.X, source.Z, 0, 0, cellsAcross, cellsAcross); }
            tile.Source = source;
            TakeHeights(tile);
            TakeMaterials(tile);
        }
        // (a normal takes the samples beside it, those beyond the tile's edge too)
        foreach (var (x0, z0, x1, z1) in touched)
            foreach (var ((x, z), tile) in tiles)
                Mark(tile, x0 - 1 - x * cellsAcross, z0 - 1 - z * cellsAcross, x1 + 1 - x * cellsAcross, z1 + 1 - z * cellsAcross);
        foreach (var tile in tiles.Values) Fill(tile);
    }

    void Touch(int x, int z, int x0, int z0, int x1, int z1) => touched.Add((x * cellsAcross + x0, z * cellsAcross + z0, x * cellsAcross + x1, z * cellsAcross + z1));

    void TakeHeights(Tile tile)
    {
        var source = tile.Source;
        int revision = Terrain.Revision(source.X, source.Z);
        if (tile.Revision == revision) return;
        if (tile.Revision >= 0 && Difference<ushort>(tile.Heights, source.Heights, 1) is var (x0, z0, x1, z1)) Touch(source.X, source.Z, x0, z0, x1, z1);
        source.Heights.CopyTo(tile.Heights, 0);
        tile.Revision = revision;
    }

    void TakeMaterials(Tile tile)
    {
        var source = tile.Source;
        int revision = Terrain.MaterialRevision(source.X, source.Z);
        if (tile.MaterialRevision == revision) return;
        tile.MaterialRevision = revision;
        for (int i = 0; i < 4; i++) tile.Materials[i] = i < source.Materials.Length ? IndexOf(source.Materials[i]) : -1;
        if (source.Weights == null || tile.Weights == null)
        {
            if (source.Weights != tile.Weights) Mark(tile, 0, 0, cellsAcross, cellsAcross);
            tile.Weights = source.Weights?.ToArray();
            return;
        }
        if (Difference<byte>(tile.Weights, source.Weights, 4) is not var (x0, z0, x1, z1)) return;
        Mark(tile, x0, z0, x1, z1);
        source.Weights.CopyTo(tile.Weights, 0);
    }

    int IndexOf(string name)
    {
        var all = Terrain.Settings.Materials;
        for (int i = 0; i < all.Length; i++) if (all[i].Name == name) return i;
        return -1;
    }

    Tile Make()
    {
        int samples = Terrain.Settings.TileSamples * Terrain.Settings.TileSamples;
        return new Tile
        {
            Heights = new ushort[samples], Items = new VisibilityItem[across * across], Stale = new bool[across * across],
            Points = new VertexBuffer(gpu, TerrainPoint.Layout, across * across * points.Length, BufferUsage.WriteOnly),
        };
    }

    /// <summary>The rectangle in which two grids of a tile differ, or null.</summary>
    (int X0, int Z0, int X1, int Z1)? Difference<T>(ReadOnlySpan<T> was, ReadOnlySpan<T> now, int each) where T : unmanaged, IEquatable<T>
    {
        int n = Terrain.Settings.TileSamples, row = n * each, x0 = int.MaxValue, z0 = -1, x1 = -1, z1 = -1;
        for (int z = 0; z < n; z++)
        {
            var a = was.Slice(z * row, row); var b = now.Slice(z * row, row);
            int first = a.CommonPrefixLength(b);
            if (first == row) continue;
            int last = row - 1;
            while (a[last].Equals(b[last])) last--;
            if (z0 < 0) z0 = z;
            z1 = z; x0 = Math.Min(x0, first / each); x1 = Math.Max(x1, last / each);
        }
        return z0 < 0 ? null : (x0, z0, x1, z1);
    }

    /// <summary>The patches with a sample in a rectangle of the tile's own are to be made again.</summary>
    void Mark(Tile tile, int x0, int z0, int x1, int z1)
    {
        if (x1 < 0 || z1 < 0 || x0 > cellsAcross || z0 > cellsAcross) return;
        for (int pz = 0; pz < across; pz++)
            for (int px = 0; px < across; px++)
                if (px * side <= x1 && (px + 1) * side >= x0 && pz * side <= z1 && (pz + 1) * side >= z0) tile.Stale[pz * across + px] = true;
    }

    void Fill(Tile tile)
    {
        bool moved = false;
        var origin = OriginOf(tile);
        int stride = TerrainPoint.Layout.VertexStride;
        for (int p = 0; p < tile.Stale.Length; p++)
        {
            if (!tile.Stale[p]) continue;
            tile.Stale[p] = false;
            var (min, max) = TerrainMesh.Fill(Terrain, tile.Source, p % across * side, p / across * side, side, points);
            tile.Points.SetData(p * points.Length * stride, points, 0, points.Length, stride);
            var bounds = BoundingSphere.CreateFromBoundingBox(new(min + origin, max + origin));
            if (bounds == tile.Items[p].Bounds) continue;
            tile.Items[p] = new VisibilityItem { Bounds = bounds, CoarserBelow = CoarserBelow, Traits = VisibilityTraits.Caster };
            moved = true;
        }
        // (the grid sorts its items by their bounds once, when it is made)
        if (moved) tile.Patches = new VisibilityGrid(tile.Items, Terrain.Settings.TileSize / 2);
    }

    Vector3 OriginOf(Tile tile) => new(tile.Source.X * Terrain.Settings.TileSize, 0, tile.Source.Z * Terrain.Settings.TileSize);

    /// <summary>Finds the patches a view sees, at which level, and those that cast into it.</summary>
    public void Cull(in VisibilityView view)
    {
        foreach (var tile in tiles.Values) tile.Patches.Cull(view);
    }

    /// <summary>Draws what the last <see cref="Cull"/> saw. The light must be bound on <see cref="Material"/> first.</summary>
    public void Draw(Matrix view, Matrix projection, Vector3 from)
    {
        DrawnPatches = DrawnTriangles = 0;
        Begin(viewProjection, view * projection);
        eye.SetValue(from);
        foreach (int slot in MaterialSlots) gpu.SamplerStates[slot] = StaticMeshRenderer.SurfaceSampler;
        foreach (var tile in tiles.Values)
        {
            if (tile.Patches.SeenCount == 0) continue;
            Dress(tile);
            Place(tile, shader, tileOrigin);
            for (int cell = 0; cell < tile.Patches.Cells; cell++)
            {
                var found = tile.Patches.SeenIn(cell); var at = tile.Patches.LevelsIn(cell);
                for (int i = 0; i < found.Length; i++) { Patch(found[i], at[i]); DrawnPatches++; DrawnTriangles += levels[at[i]].IndexCount / 3; }
            }
        }
    }

    /// <summary>Draws the casters of the last <see cref="Cull"/> that reach the cascade being drawn, at the level they are seen at.</summary>
    public void DrawCasters(DirectionalShadowMap map)
    {
        Begin(casterMatrix, map.ViewProjection);
        foreach (var tile in tiles.Values)
        {
            bool placed = false;
            for (int cell = 0; cell < tile.Patches.Cells; cell++)
            {
                var found = tile.Patches.CastersIn(cell); var at = tile.Patches.CasterLevelsIn(cell);
                for (int i = 0; i < found.Length; i++)
                {
                    if (!map.Intersects(tile.Items[found[i]].Bounds)) continue;
                    if (!placed) Place(tile, caster, casterOrigin);
                    placed = true;
                    Patch(found[i], at[i]);
                }
            }
        }
    }

    /// <summary>Draws every patch that reaches the face of a local light being drawn.</summary>
    public void DrawCasters(LocalShadowAtlas atlas)
    {
        Begin(casterMatrix, atlas.ViewProjection);
        foreach (var tile in tiles.Values)
        {
            bool placed = false;
            for (int cell = 0; cell < tile.Patches.Cells; cell++)
            {
                if (!atlas.Intersects(tile.Patches.CellBounds(cell))) continue;
                foreach (int patch in tile.Patches.ItemsIn(cell))
                {
                    if (!atlas.Intersects(tile.Items[patch].Bounds)) continue;
                    if (!placed) Place(tile, caster, casterOrigin);
                    placed = true;
                    Patch(patch, 0);
                }
            }
        }
    }

    void Begin(EffectParameter parameter, Matrix matrix)
    {
        parameter.SetValue(matrix);
        gpu.DepthStencilState = DepthStencilState.Default; gpu.RasterizerState = RasterizerState.CullNone; gpu.BlendState = BlendState.Opaque;
    }

    void Place(Tile tile, Effect effect, EffectParameter origin)
    {
        origin.SetValue(OriginOf(tile));
        gpu.SetVertexBuffer(tile.Points);
        effect.CurrentTechnique.Passes[0].Apply();
    }

    void Patch(int patch, int level)
    {
        gpu.Indices = levels[level];
        gpu.DrawIndexedPrimitives(PrimitiveType.TriangleList, patch * points.Length, 0, points.Length, 0, levels[level].IndexCount / 3);
    }

    /// <summary>A tile's materials and the layer over it.</summary>
    void Dress(Tile tile)
    {
        var settings = Terrain.Settings;
        for (int i = 0; i < 4; i++)
        {
            int index = tile.Materials[i];
            var made = index < 0 ? null : settings.Materials[index];
            albedos[i].SetValue(Picture(made?.Albedo, TextureUse.Colour) ?? plain[Math.Max(index, 0) % plain.Length]);
            normals[i].SetValue(Picture(made?.Normal, TextureUse.Data) ?? flat);
            double repeat = 1 / Math.Max(.01, made?.Scale ?? 1), x = tile.Source.X * (double)settings.TileSize * repeat, z = tile.Source.Z * (double)settings.TileSize * repeat;
            material[i] = new Vector4((float)repeat, (float)(x - Math.Floor(x)), (float)(z - Math.Floor(z)), 0);
        }
        places.SetValue(material);
        overlayScale.SetValue(shown == null ? 0 : 1 / settings.TileSize);
        overlay.SetValue(shown == null ? flat : Cover(tile));
    }

    Texture2D Picture(string name, TextureUse use)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (textures.TryGetValue(name, out var known)) return known;
        Texture2D made = null;
        // (said once, then drawn plain)
        try { made = load(name, use); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Console.WriteLine($"terrain: {name}: {e.Message}"); }
        return textures[name] = made;
    }

    Texture2D Cover(Tile tile)
    {
        int index = Terrain.Settings.LayerIndex(shown.Settings.Name), wide = Terrain.Settings.LayerSide(index), revision = shown.Revision(tile.Source.X, tile.Source.Z);
        if (tile.Overlay != null && tile.Overlay.Width != wide) { tile.Overlay.Dispose(); tile.Overlay = null; }
        if (tile.Overlay != null && tile.OverlayRevision == revision) return tile.Overlay;
        tile.Overlay ??= new Texture2D(gpu, wide, wide);
        if (cells == null || cells.Length != wide * wide) cells = new Color[wide * wide];
        var values = tile.Source.Layers[index];
        for (int i = 0; i < cells.Length; i++) cells[i] = palette[values == null ? 0 : values[i]];
        tile.Overlay.SetData(cells);
        tile.OverlayRevision = revision;
        return tile.Overlay;
    }

    public void Dispose()
    {
        foreach (var tile in tiles.Values) tile.Dispose();
        tiles.Clear();
        foreach (var texture in textures.Values) texture?.Dispose();
        foreach (var texture in plain) texture.Dispose();
        foreach (var level in levels) level.Dispose();
        flat.Dispose();
        shader.Dispose(); caster.Dispose();
    }
}
