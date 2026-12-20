using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Runtime.Scenes;

/// <summary>
/// The baked scenes that are open in a world, a service the first <see cref="SceneCells"/> puts there. Each scene has cells and a
/// streamer of its own and comes and goes without the others; they share the world, its collision and its <see cref="Terrain"/>,
/// where each has its own tiles (the ground is in the collision layer the first one gave). What a scene spawned says which one it is from (<see cref="FromScene.Scene"/>).
/// </summary>
public sealed class SceneSet
{
    readonly List<SceneCells> all = new();
    /// <summary>The bodies of the one ground, by the collision world they are in, and how many scenes need them.</summary>
    readonly Dictionary<CollisionWorld, (TerrainBodies Bodies, int Users)> grounds = new();

    /// <summary>The scenes, in the order they were opened.</summary>
    public IReadOnlyList<SceneCells> All => all;
    /// <summary>Another number after a scene was opened or closed, and after each cell of one that came, went or was replaced.</summary>
    public int Revision { get; internal set; }

    /// <summary>The scene by its name, or null.</summary>
    public SceneCells Find(string name) => all.Find(s => s.Scene == name);

    internal void Add(SceneCells scene) { all.Add(scene); Revision++; }
    internal void Remove(SceneCells scene) { if (all.Remove(scene)) Revision++; }

    /// <summary>Two scenes cannot both own a tile, nor be on grounds cut up differently.</summary>
    internal void CheckGround(BakedScene next)
    {
        foreach (var other in all)
        {
            if (other.Scene == next.Scene) throw new InvalidOperationException($"the scene {next.Scene} is open in this world already");
            if (next.Ground == null || other.Baked.Ground == null) continue;
            if (next.Ground != other.Baked.Ground) throw new InvalidOperationException($"the terrains of {other.Scene} and {next.Scene} have different settings: in one world they are one ground");
            foreach (string tile in next.Tiles.Keys)
                if (other.Baked.Tiles.ContainsKey(tile)) throw new InvalidOperationException($"{other.Scene} and {next.Scene} both have the terrain's tile {tile}");
        }
    }

    internal TerrainBodies Ground(CollisionWorld collision, Terrain terrain, int layer)
    {
        var (bodies, users) = grounds.GetValueOrDefault(collision);
        bodies ??= new TerrainBodies(collision, terrain, layer);
        grounds[collision] = (bodies, users + 1);
        return bodies;
    }

    internal void LetGo(CollisionWorld collision)
    {
        var (bodies, users) = grounds[collision];
        if (users > 1) { grounds[collision] = (bodies, users - 1); return; }
        grounds.Remove(collision);
        bodies.Dispose();
    }
}
