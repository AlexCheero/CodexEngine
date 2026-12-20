namespace CodexEngine.Runtime.Terrains;

/// <summary>
/// The collision of a <see cref="Terrain"/>: one static body for each loaded tile. <see cref="Update"/> brings the bodies in step with
/// the tiles, and costs nothing while the terrain has not changed. A simulation that must be the same to the bit on every machine
/// asks the terrain's integer query, not these.
/// </summary>
public sealed class TerrainBodies : IDisposable
{
    readonly CollisionWorld world;
    readonly Terrain terrain;
    readonly int layer;
    readonly Dictionary<(int X, int Z), (int Revision, CollisionNode Node)> bodies = new();
    readonly List<(int X, int Z)> gone = new();
    readonly Dictionary<TerrainTile, PreparedShape> offered = new(ReferenceEqualityComparer.Instance);
    int seen;

    /// <param name="layer">The collision layer the ground is in.</param>
    public TerrainBodies(CollisionWorld world, Terrain terrain, int layer)
    {
        this.world = world; this.terrain = terrain; this.layer = layer;
    }

    /// <summary>The tiles that have a body now.</summary>
    public int Count => bodies.Count;

    /// <summary>
    /// A tile's shape made ahead on a worker (<see cref="GroundDetail.Shape"/>), for the next <see cref="Update"/> to use in place of making it.
    /// It is this one's from then on. Null: there is nothing of the tile to collide with.
    /// </summary>
    public void Offer(TerrainTile tile, PreparedShape shape)
    {
        if (offered.Remove(tile, out var old)) old?.Dispose();
        offered[tile] = shape;
    }

    /// <summary>
    /// Makes the bodies of tiles that came or whose ground changed, and removes those of tiles that went. On the thread that steps
    /// the world, while nothing queries it.
    /// </summary>
    public void Update()
    {
        if (seen == terrain.Changes) return;
        seen = terrain.Changes;
        gone.Clear();
        foreach (var (at, _) in bodies) if (terrain.Tile(at.X, at.Z) == null) gone.Add(at);
        foreach (var at in gone) { bodies[at].Node?.Dispose(); bodies.Remove(at); }
        foreach (var tile in terrain.Tiles)
        {
            if (bodies.TryGetValue((tile.X, tile.Z), out var old) && old.Revision == tile.Revision) continue;
            old.Node?.Dispose();
            bodies[(tile.X, tile.Z)] = (tile.Revision, Make(tile));
        }
        LetGo();
    }

    void LetGo()
    {
        foreach (var shape in offered.Values) shape?.Dispose();
        offered.Clear();
    }

    CollisionNode Make(TerrainTile tile)
    {
        var settings = terrain.Settings;
        if (!offered.Remove(tile, out var made)) made = GroundDetail.Shape(settings, tile);
        using var shape = made;
        if (shape == null) return null;
        var node = world.CreateNode("terrain");
        node.layer = layer;
        node.position = new(tile.X * settings.TileSize, 0, tile.Z * settings.TileSize);
        node.Add(shape);
        return node;
    }

    public void Dispose()
    {
        foreach (var (_, node) in bodies.Values) node?.Dispose();
        bodies.Clear();
        LetGo();
        seen = 0;
    }
}
