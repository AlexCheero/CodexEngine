using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Terrains;
using CodexEngine.Streaming;

namespace CodexEngine.Runtime.Scenes;

// (the engine has its own by this name)
using Quaternion = System.Numerics.Quaternion;

/// <summary>A cell of a baked scene that is loaded: what <see cref="WorldStreamer{T}"/> carries about for <see cref="SceneCells"/>.</summary>
public sealed class SceneCell
{
    internal SceneCell(CellKey key) => Key = key;
    public readonly CellKey Key;
    internal CellContents Now;
    internal CollisionNode Body;
    internal bool InWorld, Released;
    /// <summary>What is in its file, as of what was read last (a hash).</summary>
    internal string Hash;
    internal readonly List<Entity> Roots = new();

    /// <summary>What is in it to look at: drawn by <c>SceneryGatherSystem</c>.</summary>
    public ReadOnlySpan<SceneryItem> Scenery => Now.Cell.Scenery;
    /// <summary>Another number after it was replaced by another bake's (<see cref="SceneCells.Watch"/>).</summary>
    public int Revision { get; internal set; }
    /// <summary>The topmost entities it spawned, also those the game has deleted since.</summary>
    public IReadOnlyList<Entity> Spawned => Roots;
}

/// <summary>A cell's file read and made ready, on a worker.</summary>
sealed class CellContents(BakedCell cell) : IDisposable
{
    public readonly BakedCell Cell = cell;
    public PreparedShape Shape;
    public readonly List<PrefabLibrary.Reading> Prefabs = new();
    public TileSlot[] Tiles = [];
    public void Dispose() => Shape?.Dispose();
}

/// <summary>A terrain tile, read once for all the cells that lie on it.</summary>
sealed class TileSlot(int x, int z)
{
    public readonly int X = x, Z = z;
    public readonly object Gate = new();
    public TerrainTile Tile;
    public string Hash;
    /// <summary>The cells that are loaded and lie on it, and those of them that are in the world.</summary>
    public int Held, Shown;
}

/// <summary>
/// A scene baked by <see cref="SceneBake"/>, as cells for a <see cref="WorldStreamer{T}"/>: a cell that comes near adds its
/// collision, its terrain tiles and its entities to the world, and takes them out again when it goes. Its entities are made
/// by the <see cref="PrefabLibrary"/>, each with a <see cref="FromScene"/>; a game tells them by that number, the same on every run, as
/// the order cells come in differs. What the root has for the game is there from the start (<see cref="Root"/>).
/// <code>
/// var cells = new SceneCells(folder, world, prefabs, collision);
/// var streamer = new WorldStreamer&lt;SceneCell&gt;(cells, cells.Streaming(load: 300, unload: 360));
/// streamer.Update(player, velocity);      // each frame, between ticks
/// streamer.Dispose(); cells.Dispose();    // in this order
/// </code>
/// It puts itself into the world's <see cref="SceneSet"/>, for the system that draws its scenery, and a <see cref="Terrain"/> when the
/// scene has one and the world has none. A world may have several scenes, each with such a pair; the first is the world's
/// <see cref="SceneCells"/> service too. Everything but <see cref="Load"/> is for the thread that ticks the world.
/// </summary>
public sealed class SceneCells : ICellSource<SceneCell>, IDisposable
{
    readonly string folder;
    readonly EcsWorld world;
    readonly PrefabLibrary prefabs;
    readonly CollisionWorld collision;
    readonly int layer;
    readonly TerrainBodies ground;
    readonly SceneSet set;
    readonly int number;
    readonly List<SceneCell> active = new();
    readonly List<Entity> root = new();

    // Shared with the workers.
    readonly object gate = new();
    readonly HashSet<SceneCell> held = new();
    readonly Dictionary<(int X, int Z), TileSlot> tiles = new();
    readonly HashSet<string> prepared = new(StringComparer.Ordinal);
    volatile BakedScene scene;
    volatile TerrainFiles terrainFiles;

    /// <param name="folder">Where the bake wrote it.</param>
    /// <param name="prefabs">The game's prefabs, with the same choice of copied components the bake was told.</param>
    /// <param name="collision">Where its bodies go, or null for none.</param>
    /// <param name="layer">The collision layer of the scenery and the ground.</param>
    public SceneCells(string folder, EcsWorld world, PrefabLibrary prefabs, CollisionWorld collision = null, int layer = 0)
    {
        this.folder = folder; this.world = world; this.prefabs = prefabs; this.collision = collision; this.layer = layer;
        scene = BakedScene.Read(folder);
        seen = Stamp();
        number = FromScene.NumberOf(scene.Scene);
        if (!world.TryService(out set)) world.SetService(set = new SceneSet());
        set.CheckGround(scene);
        if (scene.Ground != null)
        {
            terrainFiles = new TerrainFiles(Path.Combine(folder, BakedScene.Terrain));
            if (!world.TryService(out Terrain there)) world.SetService(there = new Terrain(terrainFiles.Settings));
            Terrain = there;
            if (collision != null) ground = set.Ground(collision, there, layer);
        }
        if (!world.TryService(out SceneCells _)) world.SetService(this);
        set.Add(this);
        rootHash = scene.Root;
        if (scene.Root != null) SpawnRoot(ReadContents(BakedScene.RootFile));
    }

    public string Scene => scene.Scene;
    internal BakedScene Baked => scene;
    /// <summary>The side of a cell in metres; 0: the scene is one cell.</summary>
    public float CellSize => scene.CellSize;
    /// <summary>The ground the tiles go to, or null: the scene has none.</summary>
    public Terrain Terrain { get; }
    /// <summary>The entity the scene's root became, or a dead one: it has nothing for the game.</summary>
    public Entity Root => root.Count > 0 ? root[0] : default;
    /// <summary>The cells that are in the world, in the order they came.</summary>
    public IReadOnlyList<SceneCell> Active => active;
    /// <summary>Another number after each cell that came, went or was replaced.</summary>
    public int Revision { get; private set; }
    void Changed() { Revision++; set.Revision++; }

    /// <summary>Settings for a streamer over this scene. A scene of one cell is always near enough.</summary>
    /// <param name="budget">What <see cref="Activate"/> may spend in one update, about the entities spawned.</param>
    public StreamingSettings Streaming(float load, float unload, int budget = 200)
    {
        const float whole = 1 << 20;
        return CellSize > 0 ? new() { Levels = [new(CellSize, load, unload)], ActivationBudget = budget }
            : new() { Levels = [new(whole, load, unload)], Origin = new(-whole / 2, -whole / 2), ActivationBudget = budget };
    }

    // ---------------------------------------------------------------- reading, on the workers
    static string NameOf(CellKey key) => BakedScene.Key(key.X, key.Z);

    public bool Exists(CellKey key) => key.Level == 0 && scene.CellFiles.ContainsKey(NameOf(key));

    public SceneCell Load(CellKey key, CancellationToken cancel)
    {
        var cell = new SceneCell(key);
        cell.Now = ReadContents(BakedScene.Cells + "/" + NameOf(key) + BakedScene.CellEnding, out cell.Hash);
        lock (gate) held.Add(cell);
        return cell;
    }

    CellContents ReadContents(string file) => ReadContents(file, out _);

    CellContents ReadContents(string file, out string hash)
    {
        string path = Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));
        var bytes = BakedScene.ReadAll(path);
        hash = BakedScene.HashOf(bytes);
        return Ready(BakedCell.Parse(bytes, path));
    }

    /// <summary>All of a cell's slow work: its prefabs read, its collision built, its tiles loaded.</summary>
    CellContents Ready(BakedCell cell)
    {
        var contents = new CellContents(cell);
        try
        {
            var known = new Dictionary<string, PrefabFile>(StringComparer.Ordinal);
            foreach (ref readonly var spawn in cell.Spawns.AsSpan())
            {
                // (one is enough for all cells; the library keeps it)
                lock (gate) if (!prepared.Add(spawn.Prefab)) continue;
                try { contents.Prefabs.Add(prefabs.Read(spawn.Prefab, spawn.Made ? PrefabFile.Parse(cell.Prefabs[spawn.Prefab]) : null, known)); }
                catch { lock (gate) prepared.Remove(spawn.Prefab); throw; }
            }
            if (collision != null && cell.Indices.Length > 0) contents.Shape = PreparedShape.Mesh(cell.Positions, cell.Indices);
            contents.Tiles = Array.ConvertAll(cell.Tiles, Hold);
            return contents;
        }
        catch { LetGo(contents); throw; }
    }

    TileSlot Hold((int X, int Z) at)
    {
        TileSlot slot;
        lock (gate)
        {
            if (!tiles.TryGetValue(at, out slot)) tiles[at] = slot = new TileSlot(at.X, at.Z);
            slot.Held++;
        }
        try
        {
            lock (slot.Gate)
                if (slot.Tile == null)
                {
                    slot.Hash = scene.Tiles.GetValueOrDefault(BakedScene.Key(at.X, at.Z));
                    slot.Tile = terrainFiles.Load(at.X, at.Z);
                }
            return slot;
        }
        catch { LetGo(slot); throw; }
    }

    void LetGo(TileSlot slot) { lock (gate) if (--slot.Held == 0) tiles.Remove((slot.X, slot.Z)); }

    void LetGo(CellContents contents)
    {
        foreach (var slot in contents.Tiles) LetGo(slot);
        contents.Dispose();
        // (what was read and never taken up is read again by the next that needs it)
        lock (gate) foreach (var read in contents.Prefabs) prepared.Remove(read.Key);
    }

    // ---------------------------------------------------------------- in and out of the world
    public int Activate(CellKey key, SceneCell cell)
    {
        Put(cell);
        active.Add(cell);
        Changed();
        return 1 + cell.Roots.Count + cell.Now.Tiles.Length;
    }

    public void Deactivate(CellKey key, SceneCell cell)
    {
        Take(cell);
        active.Remove(cell);
        Changed();
        Release(cell);
    }

    public void Discard(CellKey key, SceneCell cell) { if (cell != null) Release(cell); }

    void Release(SceneCell cell)
    {
        lock (gate) { held.Remove(cell); cell.Released = true; }
        LetGo(cell.Now);
    }

    void Put(SceneCell cell)
    {
        var baked = cell.Now.Cell;
        if (cell.Now.Shape is { } shape)
        {
            cell.Body = collision.CreateNode("scene");
            cell.Body.layer = layer;
            cell.Body.position = new(baked.Corner.X, baked.Corner.Y, baked.Corner.Z);
            cell.Body.Add(shape);
            // (the body has it now)
            shape.Dispose();
            cell.Now.Shape = null;
        }
        foreach (var slot in cell.Now.Tiles) if (slot.Shown++ == 0) Show(slot);
        ground?.Update();
        Spawn(cell.Now, cell.Roots);
        cell.InWorld = true;
    }

    void Take(SceneCell cell)
    {
        cell.InWorld = false;
        Delete(cell.Roots);
        cell.Body?.Dispose();
        cell.Body = null;
        foreach (var slot in cell.Now.Tiles) if (--slot.Shown == 0) Terrain.Remove(slot.X, slot.Z);
        ground?.Update();
    }

    void Show(TileSlot slot)
    {
        try { Terrain.Add(slot.Tile); }
        // (caught between two bakes: it does not fit its neighbours until they are read anew)
        catch (InvalidDataException e) when (watching != null) { Trace.TraceWarning($"{Scene}: {e.Message}"); }
    }

    void Delete(List<Entity> roots)
    {
        // (the game may have deleted some)
        foreach (var entity in roots) if (world.IsEntityValid(entity)) world.Delete((int)(uint)entity.Val);
        roots.Clear();
    }

    void Spawn(CellContents contents, List<Entity> roots)
    {
        foreach (var read in contents.Prefabs) prefabs.Take(read);
        // (the library has them now: they stay known)
        contents.Prefabs.Clear();
        foreach (ref readonly var spawn in contents.Cell.Spawns.AsSpan())
        {
            // (read by another cell that has not come yet: then here after all)
            var prefab = spawn.Made && !prefabs.Loaded(spawn.Prefab) ? prefabs.Make(spawn.Prefab, PrefabFile.Parse(contents.Cell.Prefabs[spawn.Prefab])) : prefabs.Get(spawn.Prefab);
            int id = prefab.Spawn(world);
            world.GetOrAddComponent<WorldTransform>(id) = spawn.At;
            if (world.Have<LocalTransform>(id)) world.Get<LocalTransform>(id) = new() { Position = spawn.At.Position, Rotation = spawn.At.Rotation, Scale = spawn.At.Scale };
            Transforms.UpdateBelow(world, id);
            var parts = prefab.Spawned;
            for (int i = 0; i < parts.Length; i++) world.Add(parts[i], new FromScene { StableId = spawn.StableId(prefab.Paths[i], i == 0), Scene = number });
            roots.Add(world.GetById(id));
        }
    }

    void SpawnRoot(CellContents contents)
    {
        Spawn(contents, root);
        LetGo(contents);
    }

    // ---------------------------------------------------------------- the live link
    /// <summary>What another bake changed, read and ready.</summary>
    sealed record Change(List<(SceneCell Cell, CellContents Contents)> Cells, List<(TileSlot Slot, TerrainTile Tile)> Tiles, CellContents Root, bool NoRoot);

    readonly ConcurrentQueue<Change> changes = new();
    readonly object looking = new();
    Timer watching;
    DateTime seen;
    string rootHash;
    bool toldGround;

    DateTime Stamp() => File.GetLastWriteTimeUtc(Path.Combine(folder, BakedScene.File));

    /// <summary>
    /// From now on looks whether the scene was baked again, and reads the cells and tiles that changed. They take the old ones' place in
    /// <see cref="Update"/>: entities of such a cell are deleted and spawned anew, with what the game did to them. For
    /// working on a scene while the game runs; nothing looks unless this was called.
    /// </summary>
    /// <param name="seconds">Between one look and the next.</param>
    public void Watch(float seconds = .25f)
    {
        var every = TimeSpan.FromSeconds(seconds);
        watching ??= new Timer(_ => Look(), null, every, every);
    }

    /// <summary>Puts what changed in place of what was there, and returns how many cells that were in the world. Once a frame between ticks; nothing to do without <see cref="Watch"/>.</summary>
    public int Update()
    {
        int replaced = 0;
        while (changes.TryDequeue(out var change))
        {
            // (tiles first, all taken out before the first goes in: side by side the old and the new may not fit)
            foreach (var (slot, _) in change.Tiles) if (slot.Shown > 0) Terrain.Remove(slot.X, slot.Z);
            foreach (var (slot, tile) in change.Tiles)
            {
                lock (slot.Gate) slot.Tile = tile;
                if (slot.Shown > 0) Show(slot);
            }
            if (change.Tiles.Count > 0) ground?.Update();
            foreach (var (cell, contents) in change.Cells)
            {
                if (cell.Released) { LetGo(contents); continue; }
                bool there = cell.InWorld;
                if (there) Take(cell);
                LetGo(cell.Now);
                cell.Now = contents;
                cell.Revision++;
                if (!there) continue;
                Put(cell);
                Changed();
                replaced++;
            }
            if (change.NoRoot || change.Root != null) Delete(root);
            if (change.Root != null) SpawnRoot(change.Root);
        }
        return replaced;
    }

    /// <summary>On a thread of the pool.</summary>
    void Look()
    {
        // (the last look may still be at it)
        if (!Monitor.TryEnter(looking)) return;
        try
        {
            if (Stamp() is var stamp && stamp != seen)
            {
                var now = BakedScene.Read(folder);
                if (now.Ground != scene.Ground)
                {
                    if (!toldGround) Trace.TraceWarning($"{Scene}: the terrain's settings changed: the game has to be started again for them");
                    toldGround = true;
                }
                else if (now.Ground != null) terrainFiles = new TerrainFiles(Path.Combine(folder, BakedScene.Terrain));
                if (now.CellSize != scene.CellSize) { Trace.TraceWarning($"{Scene}: the cell size changed: the game has to be started again"); seen = stamp; return; }
                scene = now;
                seen = stamp;
            }
            var list = scene;
            SceneCell[] cells; TileSlot[] slots;
            lock (gate) { cells = held.ToArray(); slots = tiles.Values.ToArray(); }
            var change = new Change(new(), new(), null, false);
            try
            {
                if (list.Ground != null && !toldGround)
                    foreach (var slot in slots)
                        lock (slot.Gate)
                            if (slot.Tile != null && list.Tiles.TryGetValue(BakedScene.Key(slot.X, slot.Z), out string hash) && hash != slot.Hash)
                            {
                                change.Tiles.Add((slot, terrainFiles.Load(slot.X, slot.Z)));
                                slot.Hash = hash;
                            }
                foreach (var cell in cells)
                {
                    string name = NameOf(cell.Key), hash = list.CellFiles.GetValueOrDefault(name);
                    if (hash == cell.Hash) continue;
                    if (hash == null) { change.Cells.Add((cell, new CellContents(new BakedCell()))); cell.Hash = null; continue; }
                    // (a bake at work may have written the cell and not yet the list: what counts is what is in the file)
                    var contents = ReadContents(BakedScene.Cells + "/" + name + BakedScene.CellEnding, out string its);
                    if (its == cell.Hash) { LetGo(contents); continue; }
                    cell.Hash = its;
                    change.Cells.Add((cell, contents));
                }
                if (list.Root != rootHash)
                {
                    change = change with { NoRoot = list.Root == null, Root = list.Root == null ? null : ReadContents(BakedScene.RootFile) };
                    rootHash = list.Root;
                }
            }
            finally { if (change.Cells.Count + change.Tiles.Count > 0 || change.Root != null || change.NoRoot) changes.Enqueue(change); }
        }
        // (half written, or gone for a moment: the next look has it)
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Trace.TraceInformation($"{Scene}: {e.Message}"); }
        finally { Monitor.Exit(looking); }
    }

    /// <summary>After the streamer's own Dispose, which takes the cells out.</summary>
    public void Dispose()
    {
        if (watching != null)
        {
            using var done = new ManualResetEvent(false);
            if (watching.Dispose(done)) done.WaitOne();
            while (changes.TryDequeue(out var change)) { foreach (var (_, contents) in change.Cells) LetGo(contents); if (change.Root != null) LetGo(change.Root); }
        }
        Delete(root);
        if (ground != null) set.LetGo(collision);
        set.Remove(this);
    }
}
